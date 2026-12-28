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
}
