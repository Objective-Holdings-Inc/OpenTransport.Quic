// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path tests/Meziantou.Framework.WebTransport.Tests/WebTransportSessionTests.cs.
// See THIRD-PARTY-NOTICES.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

[NotInParallel]
public sealed class WebTransportSessionTests
{
    private const int TimeoutMs = 120_000;

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ExampleClientAndServer(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();

        // The server accepts the session and echoes the first bidirectional stream
        Task serverTask = Task.Run(
            async () =>
            {
                WebTransportSessionRequest sessionRequest = await server.Listener.AcceptAsync(
                    cancellationToken
                );
                await using WebTransportSession serverSession = await sessionRequest.AcceptAsync(
                    protocol: sessionRequest.Protocols.Count > 0
                        ? sessionRequest.Protocols[0]
                        : null,
                    cancellationToken: cancellationToken
                );
                await using WebTransportStream serverStream = await serverSession.AcceptStreamAsync(
                    cancellationToken
                );
                await serverStream.CopyToAsync(serverStream, cancellationToken);
                serverStream.CompleteWrites();
                await serverSession.Closed;
            },
            cancellationToken
        );

        WebTransportClientOptions options = server.CreateClientOptions();
        options.Protocols.Add("echo-v1");
        await using WebTransportSession session = await WebTransportSession.ConnectAsync(
            server.GetUri("/echo"),
            options,
            cancellationToken
        );
        await Assert.That(session.Protocol).IsEqualTo("echo-v1");

        await using WebTransportStream stream = await session.OpenBidirectionalStreamAsync(
            cancellationToken
        );
        await stream.WriteAsync("hello"u8.ToArray(), completeWrites: true, cancellationToken);
        await Assert.That(await ReadToEndAsync(stream)).IsEqualTo("hello");

        await session.CloseAsync(errorCode: 0, reason: "done", cancellationToken);
        await serverTask;
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ConnectRequestAndResponseHeaders(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        WebTransportClientOptions options = server.CreateClientOptions();
        options.Headers.Add(KeyValuePair.Create("origin", "https://example.com"));
        options.Headers.Add(KeyValuePair.Create("X-Custom", "value"));
        options.Protocols.Add("a");
        options.Protocols.Add("b");

        Task<WebTransportSession> connectTask = WebTransportSession
            .ConnectAsync(server.GetUri("/path?query=1"), options, cancellationToken)
            .AsTask();
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert.That(request.Path).IsEqualTo("/path?query=1");
        await Assert
            .That(request.Authority)
            .IsEqualTo($"127.0.0.1:{server.Listener.LocalEndPoint.Port}");
        await Assert.That(request.Origin).IsEqualTo("https://example.com");
        await Assert
            .That(request.Headers.Single(header => header.Key == "x-custom").Value)
            .IsEqualTo("value");
        await Assert.That(request.Protocols).IsEquivalentTo(["a", "b"]);

        await using WebTransportSession serverSession = await request.AcceptAsync(
            "b",
            [KeyValuePair.Create("x-response", "1")],
            cancellationToken
        );
        await using WebTransportSession session = await connectTask;
        await Assert.That(session.Protocol).IsEqualTo("b");
        await Assert
            .That(session.ResponseHeaders.Single(header => header.Key == "x-response").Value)
            .IsEqualTo("1");
        await Assert.That(session.SessionId).IsEqualTo(serverSession.SessionId);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ConnectRejected(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        Task<WebTransportSession> connectTask = WebTransportSession
            .ConnectAsync(
                server.GetUri("/missing"),
                server.CreateClientOptions(),
                cancellationToken
            )
            .AsTask();
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await request.RejectAsync(404, cancellationToken: cancellationToken);

        WebTransportException? exception = await Assert
            .That(async () => await connectTask)
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.SessionRejected);
        await Assert.That(exception!.StatusCode).IsEqualTo(404);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AcceptInvalidProtocolCanStillBeRejected(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        Task<WebTransportSession> connectTask = WebTransportSession
            .ConnectAsync(server.GetUri("/"), server.CreateClientOptions(), cancellationToken)
            .AsTask();
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

        // A protocol must be printable ASCII: the request is not answered by the failed AcceptAsync
        await Assert
            .That(async () =>
                await request.AcceptAsync("écho", cancellationToken: cancellationToken)
            )
            .Throws<ArgumentException>();
        await request.RejectAsync(400, cancellationToken: cancellationToken);

        WebTransportException? exception = await Assert
            .That(async () => await connectTask)
            .Throws<WebTransportException>();
        await Assert.That(exception!.StatusCode).IsEqualTo(400);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ConnectCertificateHashMismatch(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        WebTransportClientOptions options = new();
        options.ServerCertificateHashes.Add(new byte[32]);

        WebTransportException? exception = await Assert
            .That(async () =>
                await WebTransportSession.ConnectAsync(
                    server.GetUri("/"),
                    options,
                    cancellationToken
                )
            )
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.ConnectionFailed);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ConnectHostNameNotResolved(CancellationToken cancellationToken)
    {
        // .invalid never resolves (RFC 6761): the DNS failure is a connection failure, with the SocketException of the lookup inside
        WebTransportException? exception = await Assert
            .That(async () =>
                await WebTransportSession.ConnectAsync(
                    new Uri("https://does-not-exist.invalid/"),
                    cancellationToken: cancellationToken
                )
            )
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.ConnectionFailed);
        await Assert.That(exception!.InnerException).IsTypeOf<SocketException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task StreamsInBothDirections(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (WebTransportSession session, WebTransportSession serverSession) =
            await server.ConnectAsync(cancellationToken);
        await using WebTransportSession clientSession = session;
        await using WebTransportSession acceptedSession = serverSession;

        // Client to server, unidirectional
        await using (
            WebTransportStream uni = await session.OpenUnidirectionalStreamAsync(cancellationToken)
        )
        {
            await uni.WriteAsync(
                "uni from client"u8.ToArray(),
                completeWrites: true,
                cancellationToken
            );
            await using WebTransportStream received = await serverSession
                .AcceptStreamAsync(cancellationToken)
                .AsTask()
                .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
            await Assert.That(received.Type).IsEqualTo(QuicStreamType.Unidirectional);
            await Assert.That(received.IsOutbound).IsFalse();
            await Assert.That(await ReadToEndAsync(received)).IsEqualTo("uni from client");
            await Assert.That(received.BytesRead).IsEqualTo(15);
        }

        // Server to client, bidirectional
        await using WebTransportStream serverStream =
            await serverSession.OpenBidirectionalStreamAsync(cancellationToken);
        await serverStream.WriteAsync("ping"u8.ToArray(), completeWrites: true, cancellationToken);
        await using WebTransportStream clientStream = await session
            .AcceptStreamAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert.That(clientStream.Type).IsEqualTo(QuicStreamType.Bidirectional);
        await Assert.That(await ReadToEndAsync(clientStream)).IsEqualTo("ping");
        await clientStream.WriteAsync("pong"u8.ToArray(), completeWrites: true, cancellationToken);
        await Assert.That(await ReadToEndAsync(serverStream)).IsEqualTo("pong");
        await Assert.That(serverStream.BytesWritten).IsEqualTo(4);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ATlsAlertOfThePeerFailsAStreamOperationAsAFailedConnection(
        CancellationToken cancellationToken
    )
    {
        // The QUIC layer reports a connection that the peer ended with a TLS alert as an AuthenticationException, whatever the
        // operation; a stream operation reports it as the failure of the connection, with the exception as its cause
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (WebTransportSession client, WebTransportSession serverSession) = await server.ConnectAsync(
            cancellationToken
        );
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;
        await using WebTransportStream stream = await client.OpenBidirectionalStreamAsync(
            cancellationToken
        );

        AuthenticationException alert = new("The remote party sent a TLS alert.");
        WebTransportException mapped = (WebTransportException)stream.MapException(alert);

        await Assert.That(mapped.Error).IsEqualTo(WebTransportError.ConnectionFailed);
        await Assert.That(mapped.InnerException).IsSameReferenceAs(alert);
    }

    [Test]
    public async Task MapConnectFailureReportsATlsAlertAsAFailedConnectionAndKeepsTheOtherReports()
    {
        // Issue #45, found on macOS: a server that refuses the certificate of a client does so after the client considers itself
        // connected, and the alert reached the connect as an AuthenticationException from the shutdown of a stream inside a
        // callback of msquic. The connect reports it as the failure of the connection and never leaks it raw; the other
        // failures keep their reports
        AuthenticationException alert = new("The remote party sent a TLS alert 'BadCertificate'.");
        WebTransportException mapped = (WebTransportException)
            WebTransportSession.MapConnectFailure(alert);
        await Assert.That(mapped.Error).IsEqualTo(WebTransportError.ConnectionFailed);
        await Assert.That(mapped.InnerException).IsSameReferenceAs(alert);

        QuicException aborted = new(
            QuicError.ConnectionAborted,
            null,
            "The peer closed the connection."
        );
        WebTransportException quic = (WebTransportException)
            WebTransportSession.MapConnectFailure(aborted);
        await Assert.That(quic.Error).IsEqualTo(WebTransportError.ConnectionFailed);
        await Assert.That(quic.InnerException).IsSameReferenceAs(aborted);

        Http3ProtocolException malformed = new(Http3ErrorCode.MessageError, "malformed");
        WebTransportException protocol = (WebTransportException)
            WebTransportSession.MapConnectFailure(malformed);
        await Assert.That(protocol.Error).IsEqualTo(WebTransportError.ProtocolError);
        await Assert.That(protocol.InnerException).IsSameReferenceAs(malformed);

        WebTransportException rejected = new(WebTransportError.SessionRejected, "rejected");
        await Assert
            .That(WebTransportSession.MapConnectFailure(rejected))
            .IsSameReferenceAs(rejected);
        OperationCanceledException cancelled = new();
        await Assert
            .That(WebTransportSession.MapConnectFailure(cancelled))
            .IsSameReferenceAs(cancelled);

        // A defect of the library is not hidden as a failed connection
        InvalidOperationException defect = new("a defect");
        await Assert.That(WebTransportSession.MapConnectFailure(defect)).IsSameReferenceAs(defect);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task StreamAbortedWithAnApplicationErrorCode(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (WebTransportSession session, WebTransportSession serverSession) =
            await server.ConnectAsync(cancellationToken);
        await using WebTransportSession clientSession = session;
        await using WebTransportSession acceptedSession = serverSession;

        await using WebTransportStream stream = await session.OpenBidirectionalStreamAsync(
            cancellationToken
        );
        await stream.WriteAsync("x"u8.ToArray(), cancellationToken);
        await using WebTransportStream serverStream = await serverSession
            .AcceptStreamAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        serverStream.Abort(QuicAbortDirection.Write, 123456);

        WebTransportException? exception = await Assert
            .That(async () => await stream.ReadAsync(new byte[10], cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.StreamAborted);
        await Assert.That(exception!.StreamErrorCode).IsEqualTo(123456u);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task Datagrams(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (WebTransportSession session, WebTransportSession serverSession) =
            await server.ConnectAsync(cancellationToken);
        await using WebTransportSession clientSession = session;
        await using WebTransportSession acceptedSession = serverSession;

        // The QUIC layer reports the datagram capability when the connection is established: no waiting
        await Assert.That(session.MaxDatagramSize).IsGreaterThan(0);
        await Assert.That(serverSession.MaxDatagramSize).IsGreaterThan(0);
        session.SendDatagram("datagram"u8);
        ReadOnlyMemory<byte> received = await serverSession
            .ReceiveDatagramAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert.That(Encoding.UTF8.GetString(received.Span)).IsEqualTo("datagram");

        serverSession.SendDatagram(received.Span);
        ReadOnlyMemory<byte> echo = await session
            .ReceiveDatagramAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert.That(Encoding.UTF8.GetString(echo.Span)).IsEqualTo("datagram");

        WebTransportException? exception = await Assert
            .That(() => session.SendDatagram(new byte[session.MaxDatagramSize + 1]))
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.DatagramNotSent);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task CloseThePeerReceivesTheCodeAndTheReason(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (WebTransportSession session, WebTransportSession serverSession) =
            await server.ConnectAsync(cancellationToken);
        await using WebTransportSession clientSession = session;
        await using WebTransportSession acceptedSession = serverSession;

        await using WebTransportStream stream = await session.OpenBidirectionalStreamAsync(
            cancellationToken
        );
        await stream.WriteAsync("x"u8.ToArray(), cancellationToken);
        await using WebTransportStream serverStream = await serverSession
            .AcceptStreamAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

        await session.CloseAsync(7, "bye", cancellationToken);
        await Assert.That(await session.Closed).IsEqualTo(new WebTransportCloseInfo(7, "bye"));
        await Assert
            .That(
                await serverSession.Closed.WaitAsync(
                    LoopbackWebTransport.Timeout,
                    cancellationToken
                )
            )
            .IsEqualTo(new WebTransportCloseInfo(7, "bye"));

        // The streams of a closed session are aborted
        WebTransportException? exception = await Assert
            .That(async () =>
                await serverStream
                    .ReadAsync(new byte[10], cancellationToken)
                    .AsTask()
                    .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken)
            )
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.SessionClosed);
        await Assert
            .That(async () => await session.OpenBidirectionalStreamAsync(cancellationToken))
            .Throws<WebTransportException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task Drain(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (WebTransportSession session, WebTransportSession serverSession) =
            await server.ConnectAsync(cancellationToken);
        await using WebTransportSession clientSession = session;
        await using WebTransportSession acceptedSession = serverSession;

        await Assert.That(session.Draining.IsCompleted).IsFalse();
        await serverSession.DrainAsync(cancellationToken);
        await session.Draining.WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert.That(session.Closed.IsCompleted).IsFalse();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task CloseServerDisposesTheSession(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (WebTransportSession session, WebTransportSession serverSession) =
            await server.ConnectAsync(cancellationToken);
        await using WebTransportSession clientSession = session;

        await serverSession.DisposeAsync();
        await Assert
            .That(await session.Closed.WaitAsync(LoopbackWebTransport.Timeout, cancellationToken))
            .IsEqualTo(new WebTransportCloseInfo(0, ""));
    }

    private static async Task<string> ReadToEndAsync(Stream stream)
    {
        using StreamReader reader = new(stream, Encoding.UTF8, leaveOpen: true);
        return await reader.ReadToEndAsync().WaitAsync(LoopbackWebTransport.Timeout);
    }
}
