using System;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic.Tests;

namespace OpenTransport.WebTransport.Tests;

// The shared loopback helpers (tests/Common/LoopbackSessions.cs) report a failed connect as such
public sealed class LoopbackSessionsTests
{
    private const int TimeoutMs = 60_000;

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ARefusedConnectIsThrownAndLeavesNoAcceptWaiting(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        WebTransportClientOptions distrusting = new();
        distrusting.ServerCertificateHashes.Add(new byte[SHA256.HashSizeInBytes]);

        // The client refuses the certificate, so no request reaches the server: the failure of the connect must not be replaced
        // by the timeout of the accept
        await Assert
            .That(() => server.ConnectAsync(distrusting, cancellationToken))
            .Throws<WebTransportException>();

        // The next request goes to whoever accepts next, not to an accept left over from the refused connect
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/"), server.CreateClientOptions(), cancellationToken)
            .AsTask();
        WebTransportSessionRequest request = await server.Listener.AcceptAsync(cancellationToken);
        await using WebTransportSession accepted = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await using WebTransportSession client = await connecting;
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AnAcceptTakenByAFailingConnectStillServesTheOtherCaller(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using WebTransportListener listener = await WebTransportListener.ListenAsync(
            new WebTransportListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ServerCertificate = certificate,
            },
            cancellationToken
        );
        var sessions = new LoopbackSessions(listener);
        WebTransportClientOptions options = new();
        options.ServerCertificateHashes.Add(SHA256.HashData(certificate.RawData));

        // A server that never answers: this connect fails only when the test ends it, and its accept, the first one waiting on
        // the listener, is the one that gets the request of the second connect
        using var silent = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Dgram,
            ProtocolType.Udp
        );
        silent.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<(WebTransportSession Client, WebTransportSession Server)> failing =
            sessions.ConnectAsync(
                new Uri($"https://{silent.LocalEndPoint}/"),
                options,
                Timeout.InfiniteTimeSpan,
                end.Token
            );

        (WebTransportSession client, WebTransportSession server) = await sessions.ConnectAsync(
            new Uri($"https://{listener.LocalEndPoint}/"),
            options,
            Timeout.InfiniteTimeSpan,
            cancellationToken
        );
        await using (client)
        await using (server)
        {
            await end.CancelAsync();
            await Assert.That(async () => await failing).Throws<OperationCanceledException>();
        }
    }
}
