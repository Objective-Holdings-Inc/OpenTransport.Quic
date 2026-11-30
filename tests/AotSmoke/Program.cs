using System;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;

// Publishes with Native AOT and echoes a stream over loopback; exit code 0 means it worked.
// The datagram step returns in slice D1.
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

        byte[] request = [10, 20, 30, 40, 50];
        await using QuicStream clientStream = await client.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );
        await clientStream.WriteAsync(request, completeWrites: true, cancellationToken);

        await using QuicStream serverStream = await server.AcceptInboundStreamAsync(
            cancellationToken
        );
        byte[] received = new byte[request.Length];
        await serverStream.ReadExactlyAsync(received, cancellationToken);
        await serverStream.WriteAsync(received, completeWrites: true, cancellationToken);

        byte[] response = new byte[request.Length];
        await clientStream.ReadExactlyAsync(response, cancellationToken);

        if (!response.AsSpan().SequenceEqual(request))
        {
            await Console.Error.WriteLineAsync("FAIL: echoed payload mismatch");
            return 1;
        }

        await Console.Out.WriteLineAsync("OK: stream echo over loopback");

        // A pin that does not match is refused, and the refusal carries its message from the embedded resources.
        ValueTask<QuicConnection> refused = listener.AcceptConnectionAsync(cancellationToken);
        string? message = null;
        try
        {
            await using QuicConnection unexpected = await QuicConnection.ConnectAsync(
                ClientOptions(listener, LoopbackCertificate.PinnedTo(new byte[32])),
                cancellationToken
            );
        }
        catch (AuthenticationException ex)
        {
            message = ex.Message;
        }

        try
        {
            await using QuicConnection acceptedAfterRefusal = await refused;
        }
        catch (Exception ex) when (ex is QuicException or AuthenticationException)
        {
            // The server sees the client's TLS alert instead of a connection.
        }

        if (
            string.IsNullOrEmpty(message) || message.Contains("net_quic_", StringComparison.Ordinal)
        )
        {
            await Console.Error.WriteLineAsync($"FAIL: refusal message was '{message}'");
            return 3;
        }

        await Console.Out.WriteLineAsync("OK: wrong pin refused with a resource message");
        return 0;
    }

    private static QuicClientConnectionOptions ClientOptions(
        QuicListener listener,
        RemoteCertificateValidationCallback validation
    ) =>
        new()
        {
            DefaultStreamErrorCode = 0,
            DefaultCloseErrorCode = 0,
            RemoteEndPoint = listener.LocalEndPoint,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                ApplicationProtocols = [s_alpn],
                TargetHost = "localhost",
                RemoteCertificateValidationCallback = validation,
            },
        };
}
