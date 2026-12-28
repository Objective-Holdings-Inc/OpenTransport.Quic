using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.WebTransport;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// Opens sessions to a listener and accepts them, for the loopback helpers. Unlike with QUIC, the connect cannot go first: it
/// completes only once the server answered its request. So each connect accepts requests beside it until the server end of its
/// own session is there, told apart by a query of the request path that no other connect of this instance has. An accept may
/// take the request of another connect, and hands the session, or the failure to accept it, to that one. No accept is left
/// waiting when a connect returns or throws.
/// </summary>
/// <param name="listener">The listener the sessions are opened to.</param>
/// <param name="accept">Where the requests come from: the listener, unless a test puts a request of its own first.</param>
internal sealed class LoopbackSessions(
    WebTransportListener listener,
    Func<CancellationToken, ValueTask<WebTransportSessionRequest>>? accept = null
)
{
    private readonly ConcurrentDictionary<
        string,
        TaskCompletionSource<WebTransportSession>
    > _pending = new(StringComparer.Ordinal);
    private readonly Func<CancellationToken, ValueTask<WebTransportSessionRequest>> _accept =
        accept ?? listener.AcceptAsync;
    private int _connects;

    /// <summary>
    /// The client and server end of one session to <paramref name="uri"/>, which has no query of its own. A failed connect is
    /// thrown as soon as it fails; <paramref name="patience"/> bounds each wait.
    /// </summary>
    public async Task<(WebTransportSession Client, WebTransportSession Server)> ConnectAsync(
        Uri uri,
        WebTransportClientOptions options,
        TimeSpan patience,
        CancellationToken cancellationToken
    )
    {
        var target = new UriBuilder(uri) { Query = $"pair={Interlocked.Increment(ref _connects)}" };
        string path = target.Uri.PathAndQuery;
        var server = new TaskCompletionSource<WebTransportSession>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        _pending[path] = server;
        using var abandoned = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var served = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(target.Uri, options, abandoned.Token)
            .AsTask();
        Task accepting = AcceptUntilAsync(server.Task, served.Token, cancellationToken);
        bool paired = false;
        try
        {
            List<Task> waiting = [connecting, server.Task, accepting];
            while (!(connecting.IsCompletedSuccessfully && server.Task.IsCompletedSuccessfully))
            {
                Task first = await Task.WhenAny(waiting).WaitAsync(patience, cancellationToken);
                waiting.Remove(first);
                await first;
            }

            paired = true;
            return (await connecting, await server.Task);
        }
        finally
        {
            _pending.TryRemove(path, out _);
            await served.CancelAsync();
            // The accept ends with the cancellation; a failure of it was thrown above or is one of a connect that already failed
            await accepting.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!paired)
            {
                await abandoned.CancelAsync();
                await ((Task)connecting).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (connecting.IsCompletedSuccessfully)
                {
                    await (await connecting).DisposeAsync();
                }

                // Either the session is here and disposed now, or whoever accepts it later finds that nobody takes it
                if (!server.TrySetCanceled(CancellationToken.None))
                {
                    if (server.Task.IsCompletedSuccessfully)
                    {
                        await (await server.Task).DisposeAsync();
                    }
                }
            }
        }
    }

    // Accepts requests, of this or other connects, until the session of this one is there
    private async Task AcceptUntilAsync(
        Task own,
        CancellationToken served,
        CancellationToken cancellationToken
    )
    {
        while (!own.IsCompleted)
        {
            WebTransportSessionRequest request = await _accept(served);
            if (!_pending.TryGetValue(request.Path, out var owner))
            {
                // The request of a connect that failed: its client is gone, so a failure to reject it tells nothing
                await request
                    .RejectAsync(cancellationToken: cancellationToken)
                    .AsTask()
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                continue;
            }

            Task<WebTransportSession> accepted = request
                .AcceptAsync(cancellationToken: cancellationToken)
                .AsTask();
            await ((Task)accepted).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!accepted.IsCompletedSuccessfully)
            {
                owner.TrySetException(
                    accepted.Exception?.InnerException
                        ?? new TaskCanceledException("The accept of the session was canceled.")
                );
            }
            else if (!owner.TrySetResult(await accepted))
            {
                await (await accepted).DisposeAsync();
            }
        }
    }
}
