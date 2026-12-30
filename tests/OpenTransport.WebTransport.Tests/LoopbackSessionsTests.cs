// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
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
        await using WebTransportListener listener = await ListenAsync(
            certificate,
            cancellationToken
        );
        var sessions = new LoopbackSessions(listener);
        WebTransportClientOptions options = Trusting(certificate);

        // This connect fails only when the test ends it, and its accept, the first one waiting on the listener, is the one that
        // gets the request of the second connect
        using Socket silent = Silent();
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

            // Neither call left an accept waiting that would take this request
            await ConnectAndAcceptAsync(listener, options, cancellationToken);
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task CancelingAConnectDoesNotFailAnotherOne(CancellationToken cancellationToken)
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using WebTransportListener listener = await ListenAsync(
            certificate,
            cancellationToken
        );
        WebTransportClientOptions options = Trusting(certificate);
        using Socket silent = Silent();
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // The first connect is canceled right when the request of the second one has arrived
        var sessions = new LoopbackSessions(
            listener,
            async token =>
            {
                WebTransportSessionRequest request = await listener.AcceptAsync(token);
                await giveUp.CancelAsync();
                return request;
            }
        );
        Task<(WebTransportSession Client, WebTransportSession Server)> canceled =
            sessions.ConnectAsync(
                new Uri($"https://{silent.LocalEndPoint}/"),
                options,
                Timeout.InfiniteTimeSpan,
                giveUp.Token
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
            await Assert.That(async () => await canceled).Throws<OperationCanceledException>();
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AConnectThatRunsOutOfPatienceLeavesNoAcceptWaiting(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using WebTransportListener listener = await ListenAsync(
            certificate,
            cancellationToken
        );
        WebTransportClientOptions options = Trusting(certificate);
        using Socket silent = Silent();

        await Assert
            .That(() =>
                new LoopbackSessions(listener).ConnectAsync(
                    new Uri($"https://{silent.LocalEndPoint}/"),
                    options,
                    TimeSpan.FromMilliseconds(100),
                    cancellationToken
                )
            )
            .Throws<TimeoutException>();

        await ConnectAndAcceptAsync(listener, options, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheRequestOfAnotherConnectIsNotTakenForTheCallersOwn(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using WebTransportListener listener = await ListenAsync(
            certificate,
            cancellationToken
        );
        WebTransportClientOptions options = Trusting(certificate);

        // As left behind by a connect that failed after its request arrived: the caller is given it first
        Task<WebTransportSession> stale = WebTransportSession
            .ConnectAsync(
                new Uri($"https://{listener.LocalEndPoint}/stale"),
                options,
                cancellationToken
            )
            .AsTask();
        WebTransportSessionRequest? left = await listener.AcceptAsync(cancellationToken);
        var sessions = new LoopbackSessions(
            listener,
            token =>
                Interlocked.Exchange(ref left, null) is { } first
                    ? ValueTask.FromResult(first)
                    : listener.AcceptAsync(token)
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
            // It is rejected, not handed to the caller as the server end of its session
            await Assert.That(async () => await stale).Throws<WebTransportException>();
        }
    }

    private static async Task<WebTransportListener> ListenAsync(
        X509Certificate2 certificate,
        CancellationToken cancellationToken
    ) =>
        await WebTransportListener.ListenAsync(
            new WebTransportListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ServerCertificate = certificate,
            },
            cancellationToken
        );

    private static WebTransportClientOptions Trusting(X509Certificate2 certificate)
    {
        WebTransportClientOptions options = new();
        options.ServerCertificateHashes.Add(SHA256.HashData(certificate.RawData));
        return options;
    }

    // A server that never answers
    private static Socket Silent()
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return socket;
    }

    // A connect that the test accepts itself: it completes only if nothing else takes its request
    private static async Task ConnectAndAcceptAsync(
        WebTransportListener listener,
        WebTransportClientOptions options,
        CancellationToken cancellationToken
    )
    {
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(new Uri($"https://{listener.LocalEndPoint}/"), options, cancellationToken)
            .AsTask();
        WebTransportSessionRequest request = await listener.AcceptAsync(cancellationToken);
        await using WebTransportSession server = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await using WebTransportSession client = await connecting;
    }
}
