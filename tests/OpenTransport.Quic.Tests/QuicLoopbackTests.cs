using System;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTransport.Quic.Tests;

/// <summary>The shared loopback helper (tests/Common) reports a refused connect as such.</summary>
public sealed class QuicLoopbackTests
{
    private const int TimeoutMs = 30_000;

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ARefusedConnectIsThrownAndLeavesNoAcceptWaiting(
        CancellationToken cancellationToken
    )
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using QuicLoopback loopback = await QuicLoopback.StartAsync(
            listenBacklog: 1,
            beforeConnectionOptions: async () =>
            {
                held.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
            },
            cancellationToken: cancellationToken
        );

        // One handshake, held in the server, fills the backlog: the connect of the helper is refused
        ValueTask<QuicConnection> first = QuicConnection.ConnectAsync(
            loopback.ClientOptions(),
            cancellationToken
        );
        await held.Task.WaitAsync(cancellationToken);

        QuicException? refusal = await Assert
            .That(() => loopback.ConnectAsync(cancellationToken))
            .Throws<QuicException>();
        await Assert.That(refusal!.QuicError).IsEqualTo(QuicError.ConnectionRefused);

        // The connection of the other client is still there to be accepted: no accept of the refused connect takes it
        release.SetResult();
        await using QuicConnection client = await first;
        await using QuicConnection server = await loopback.Listener.AcceptConnectionAsync(
            cancellationToken
        );
        await Assert.That(server.RemoteEndPoint.Port).IsEqualTo(client.LocalEndPoint.Port);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheFailedHandshakeOfOneCallerDoesNotReachTheNext(
        CancellationToken cancellationToken
    )
    {
        int handshakes = 0;
        await using QuicLoopback loopback = await QuicLoopback.StartAsync(
            beforeConnectionOptions: () =>
                Interlocked.Increment(ref handshakes) == 1
                    ? throw new InvalidOperationException("The first handshake fails.")
                    : ValueTask.CompletedTask,
            cancellationToken: cancellationToken
        );

        await Assert
            .That(() => loopback.ConnectAsync(cancellationToken))
            .Throws<AuthenticationException>();

        // The listener queued the failure of the first handshake ahead of this connection
        (QuicConnection client, QuicConnection server) = await loopback.ConnectAsync(
            cancellationToken
        );
        await client.DisposeAsync();
        await server.DisposeAsync();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheConnectionOfAnotherClientIsNotTakenForTheCallersOwn(
        CancellationToken cancellationToken
    )
    {
        await using QuicLoopback loopback = await QuicLoopback.StartAsync(
            cancellationToken: cancellationToken
        );
        // Connected first and never accepted: it is ahead of the next connection in the queue of the listener
        await using QuicConnection other = await QuicConnection.ConnectAsync(
            loopback.ClientOptions(),
            cancellationToken
        );

        (QuicConnection client, QuicConnection server) = await loopback.ConnectAsync(
            cancellationToken
        );
        await using (client)
        await using (server)
        {
            await Assert.That(server.RemoteEndPoint.Port).IsEqualTo(client.LocalEndPoint.Port);
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ACallCanceledWhileItWaitsForItsServerEndEnds(
        CancellationToken cancellationToken
    )
    {
        await using QuicLoopback loopback = await QuicLoopback.StartAsync(
            cancellationToken: cancellationToken
        );
        // Waiting before the call, so it gets the connection and the call never does
        ValueTask<QuicConnection> direct = loopback.Listener.AcceptConnectionAsync(
            cancellationToken
        );
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<(QuicConnection Client, QuicConnection Server)> connecting = loopback.ConnectAsync(
            giveUp.Token
        );
        await using QuicConnection server = await direct;

        await giveUp.CancelAsync();

        await Assert
            .That(async () => await connecting.WaitAsync(cancellationToken))
            .Throws<OperationCanceledException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheServerEndOfACallThatGaveUpIsDisposed(CancellationToken cancellationToken)
    {
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        QuicConnection? server = null;
        await using QuicLoopback loopback = await QuicLoopback.StartAsync(
            beforeHandOver: async connection =>
            {
                server = connection;
                await giveUp.CancelAsync();
            },
            cancellationToken: cancellationToken
        );

        await Assert
            .That(() => loopback.ConnectAsync(giveUp.Token))
            .Throws<OperationCanceledException>();

        await Assert
            .That(async () =>
                await server!.OpenOutboundStreamAsync(
                    QuicStreamType.Bidirectional,
                    cancellationToken
                )
            )
            .Throws<ObjectDisposedException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheServerEndsNoCallTookAreDisposedWithTheListener(
        CancellationToken cancellationToken
    )
    {
        // Disposed below; disposing a second time does nothing
        await using QuicLoopback loopback = await QuicLoopback.StartAsync(
            cancellationToken: cancellationToken
        );
        QuicClientConnectionOptions options = loopback.ClientOptions();
        // So the client can wait for a stream, which fails when the server closes the connection
        options.MaxInboundBidirectionalStreams = 1;
        await using QuicConnection other = await QuicConnection.ConnectAsync(
            options,
            cancellationToken
        );
        // Accepts the connection of the other client on the way to its own
        (QuicConnection client, QuicConnection server) = await loopback.ConnectAsync(
            cancellationToken
        );
        await client.DisposeAsync();
        await server.DisposeAsync();

        await loopback.DisposeAsync();

        QuicException? closed = await Assert
            .That(async () => await other.AcceptInboundStreamAsync(cancellationToken))
            .Throws<QuicException>();
        await Assert.That(closed!.QuicError).IsEqualTo(QuicError.ConnectionAborted);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheDeadConnectionOfAnEarlierClientOnTheSamePortIsNotHandedOut(
        CancellationToken cancellationToken
    )
    {
        await using QuicLoopback loopback = await QuicLoopback.StartAsync(
            cancellationToken: cancellationToken
        );
        QuicClientConnectionOptions options = loopback.ClientOptions();
        await using (
            QuicConnection earlier = await QuicConnection.ConnectAsync(options, cancellationToken)
        )
        {
            options = loopback.ClientOptions();
            options.LocalEndPoint = earlier.LocalEndPoint;
        }

        // The server end of the earlier client is still in the queue of the listener, ahead of this one
        (QuicConnection client, QuicConnection server) = await loopback.ConnectAsync(
            options,
            cancellationToken
        );
        await using (client)
        await using (server)
        {
            await using QuicStream sent = await client.OpenOutboundStreamAsync(
                QuicStreamType.Bidirectional,
                cancellationToken
            );
            await sent.WriteAsync(new byte[1], cancellationToken);
            await using QuicStream received = await server.AcceptInboundStreamAsync(
                cancellationToken
            );
        }
    }
}
