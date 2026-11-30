using System;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace OpenTransport.Quic.Tests;

/// <summary>Collects the datagrams a connection receives. The handler copies each one out of the callback.</summary>
internal sealed class DatagramSink
{
    private readonly Channel<byte[]> _received = Channel.CreateUnbounded<byte[]>();

    internal DatagramSink(QuicConnection connection) => connection.DatagramReceived += OnReceived;

    internal int Count { get; private set; }

    internal async ValueTask<byte[]> ReadAsync(CancellationToken cancellationToken) =>
        await _received.Reader.ReadAsync(cancellationToken);

    private void OnReceived(QuicConnection sender, ReadOnlySpan<byte> datagram)
    {
        Count++;
        _received.Writer.TryWrite(datagram.ToArray());
    }
}

/// <summary>
/// A listener, a client connection and the accepted server connection on the loopback interface, with the
/// datagram sinks attached on both sides before either side sends anything.
/// </summary>
internal sealed class LoopbackPair : IAsyncDisposable
{
    internal static readonly System.Net.Security.SslApplicationProtocol Alpn = new("ot-quic-test");

    private LoopbackPair(QuicListener listener, QuicConnection client, QuicConnection server)
    {
        Listener = listener;
        Client = client;
        Server = server;
        ClientSink = new DatagramSink(client);
        ServerSink = new DatagramSink(server);
    }

    internal QuicListener Listener { get; }

    internal QuicConnection Client { get; }

    internal QuicConnection Server { get; }

    internal DatagramSink ClientSink { get; }

    internal DatagramSink ServerSink { get; }

    internal static QuicServerConnectionOptions ServerOptions(
        X509Certificate2 certificate,
        bool datagramReceive
    ) =>
        new()
        {
            DefaultStreamErrorCode = 0,
            DefaultCloseErrorCode = 0,
            DatagramReceiveEnabled = datagramReceive,
            ServerAuthenticationOptions = new SslServerAuthenticationOptions
            {
                ApplicationProtocols = [Alpn],
                ServerCertificate = certificate,
            },
        };

    internal static QuicClientConnectionOptions ClientOptions(
        IPEndPoint server,
        RemoteCertificateValidationCallback validation,
        bool datagramReceive
    ) =>
        new()
        {
            DefaultStreamErrorCode = 0,
            DefaultCloseErrorCode = 0,
            DatagramReceiveEnabled = datagramReceive,
            RemoteEndPoint = server,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                ApplicationProtocols = [Alpn],
                TargetHost = "localhost",
                RemoteCertificateValidationCallback = validation,
            },
        };

    internal static async ValueTask<QuicListener> ListenAsync(
        X509Certificate2 certificate,
        bool serverDatagramReceive,
        CancellationToken cancellationToken
    ) =>
        await QuicListener.ListenAsync(
            new QuicListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ApplicationProtocols = [Alpn],
                ConnectionOptionsCallback = (_, _, _) =>
                    ValueTask.FromResult(ServerOptions(certificate, serverDatagramReceive)),
            },
            cancellationToken
        );

    /// <summary>
    /// Connects a client to a new listener, pinned to the listener's certificate. Both sides then exchange one
    /// byte on a stream: datagrams are unreliable, so a datagram sent before the peer attached its handler would
    /// be dropped, and this exchange proves both handlers are attached.
    /// </summary>
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The analyzer does not follow DisposeAsync: the pair is disposed in the finally block unless it is returned."
    )]
    internal static async Task<LoopbackPair> CreateAsync(
        bool serverDatagramReceive,
        bool clientDatagramReceive,
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        QuicListener listener = await ListenAsync(
            certificate,
            serverDatagramReceive,
            cancellationToken
        );
        QuicConnection? client = null;
        QuicConnection server;
        try
        {
            ValueTask<QuicConnection> accept = listener.AcceptConnectionAsync(cancellationToken);
            client = await QuicConnection.ConnectAsync(
                ClientOptions(
                    listener.LocalEndPoint,
                    LoopbackCertificate.PinnedTo(LoopbackCertificate.Thumbprint(certificate)),
                    clientDatagramReceive
                ),
                cancellationToken
            );
            server = await accept;
        }
        catch
        {
            if (client is not null)
            {
                await client.DisposeAsync();
            }

            await listener.DisposeAsync();
            throw;
        }

        LoopbackPair? pair = new(listener, client, server);
        try
        {
            await pair.ExchangeReadyByteAsync(cancellationToken);
            LoopbackPair ready = pair;
            pair = null;
            return ready;
        }
        finally
        {
            if (pair is not null)
            {
                await pair.DisposeAsync();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await Server.DisposeAsync();
        await Listener.DisposeAsync();
    }

    private async Task ExchangeReadyByteAsync(CancellationToken cancellationToken)
    {
        byte[] one = new byte[1];
        await using QuicStream clientStream = await Client.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );
        await clientStream.WriteAsync(new byte[] { 1 }, cancellationToken);
        await using QuicStream serverStream = await Server.AcceptInboundStreamAsync(
            cancellationToken
        );
        await serverStream.ReadExactlyAsync(one, cancellationToken);
        await serverStream.WriteAsync(new byte[] { 2 }, completeWrites: true, cancellationToken);
        await clientStream.ReadExactlyAsync(one, cancellationToken);
        clientStream.CompleteWrites();
        int endOfStream = await serverStream.ReadAsync(one, cancellationToken);
        if (endOfStream != 0)
        {
            throw new InvalidOperationException("The ready stream carried more than one byte.");
        }
    }
}
