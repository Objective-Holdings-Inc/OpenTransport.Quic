using System;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;

// Publishes with Native AOT and runs the datagram round trip over loopback; exit code 0 means it worked.
internal static class Program
{
    private static readonly SslApplicationProtocol s_alpn = new("ot-quic-aot-smoke");

    private static async Task<int> Main()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        CancellationToken cancellationToken = timeout.Token;

        if (!QuicConnection.IsSupported)
        {
            await Console.Error.WriteLineAsync("FAIL: msquic could not be loaded.");
            return 2;
        }

        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using QuicListener listener = await QuicListener.ListenAsync(
            new QuicListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ApplicationProtocols = [s_alpn],
                ConnectionOptionsCallback = (_, _, _) =>
                    ValueTask.FromResult(
                        new QuicServerConnectionOptions
                        {
                            DefaultStreamErrorCode = 0,
                            DefaultCloseErrorCode = 0,
                            DatagramReceiveEnabled = true,
                            ServerAuthenticationOptions = new SslServerAuthenticationOptions
                            {
                                ApplicationProtocols = [s_alpn],
                                ServerCertificate = certificate,
                            },
                        }
                    ),
            },
            cancellationToken
        );

        ValueTask<QuicConnection> accept = listener.AcceptConnectionAsync(cancellationToken);
        await using QuicConnection client = await QuicConnection.ConnectAsync(
            new QuicClientConnectionOptions
            {
                DefaultStreamErrorCode = 0,
                DefaultCloseErrorCode = 0,
                DatagramReceiveEnabled = true,
                RemoteEndPoint = listener.LocalEndPoint,
                ClientAuthenticationOptions = new SslClientAuthenticationOptions
                {
                    ApplicationProtocols = [s_alpn],
                    TargetHost = "localhost",
                    RemoteCertificateValidationCallback = LoopbackCertificate.PinnedTo(
                        LoopbackCertificate.Thumbprint(certificate)
                    ),
                },
            },
            cancellationToken
        );
        await using QuicConnection server = await accept;

        // Attach both handlers, then prove it with a stream round trip before any datagram is sent.
        Channel<byte[]> atServer = Channel.CreateUnbounded<byte[]>();
        Channel<byte[]> atClient = Channel.CreateUnbounded<byte[]>();
        server.DatagramReceived += (_, datagram) => atServer.Writer.TryWrite(datagram.ToArray());
        client.DatagramReceived += (_, datagram) => atClient.Writer.TryWrite(datagram.ToArray());
        await using (
            QuicStream clientStream = await client.OpenOutboundStreamAsync(
                QuicStreamType.Bidirectional,
                cancellationToken
            )
        )
        {
            await clientStream.WriteAsync(
                new byte[] { 1 },
                completeWrites: true,
                cancellationToken
            );
            await using QuicStream serverStream = await server.AcceptInboundStreamAsync(
                cancellationToken
            );
            byte[] one = new byte[1];
            await serverStream.ReadExactlyAsync(one, cancellationToken);
            await serverStream.WriteAsync(
                new byte[] { 2 },
                completeWrites: true,
                cancellationToken
            );
            await clientStream.ReadExactlyAsync(one, cancellationToken);
        }

        client.SendDatagram(new byte[] { 10, 20, 30 });
        byte[] request = await atServer.Reader.ReadAsync(cancellationToken);
        server.SendDatagram(new byte[] { 40, 50 });
        byte[] response = await atClient.Reader.ReadAsync(cancellationToken);

        bool ok =
            request.AsSpan().SequenceEqual(new byte[] { 10, 20, 30 })
            && response.AsSpan().SequenceEqual(new byte[] { 40, 50 });
        await Console.Out.WriteLineAsync(
            ok ? "OK: datagram round trip over loopback" : "FAIL: datagram payload mismatch"
        );
        return ok ? 0 : 1;
    }
}
