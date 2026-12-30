// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.WebTransport;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// Opens sessions to a listener and accepts them, for the loopback helpers. Unlike with QUIC, the connect cannot go first: it
/// completes only once the server answered its request. So requests are accepted beside the connects, while one is waiting,
/// and each goes to the connect that made it, told by a query of the request path that no other connect of this instance has.
/// A session is accepted with the token of its own connect. No accept is left waiting when the last connect returns or throws.
/// </summary>
internal sealed class LoopbackSessions
{
    private readonly ConcurrentDictionary<string, Pending> _pending = new(StringComparer.Ordinal);
    private readonly Func<CancellationToken, ValueTask<WebTransportSessionRequest>> _accept;
    private readonly AcceptPump _pump;
    private int _connects;

    /// <param name="listener">The listener the sessions are opened to.</param>
    /// <param name="accept">Where the requests come from: the listener, unless a test changes that.</param>
    public LoopbackSessions(
        WebTransportListener listener,
        Func<CancellationToken, ValueTask<WebTransportSessionRequest>>? accept = null
    )
    {
        _accept = accept ?? listener.AcceptAsync;
        _pump = new AcceptPump(AcceptOneAsync);
    }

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
        using var abandoned = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _pending[path] = new Pending(server, abandoned.Token);
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(target.Uri, options, abandoned.Token)
            .AsTask();
        Task loop = _pump.Join();
        bool paired = false;
        try
        {
            List<Task> waiting = [connecting, server.Task, loop];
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
            if (!paired)
            {
                await abandoned.CancelAsync();
                await ((Task)connecting).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (connecting.IsCompletedSuccessfully)
                {
                    await (await connecting).DisposeAsync();
                }

                // Either the session is here and disposed now, or whoever accepts it later finds that nobody takes it
                if (
                    !server.TrySetCanceled(CancellationToken.None)
                    && server.Task.IsCompletedSuccessfully
                )
                {
                    await (await server.Task).DisposeAsync();
                }
            }

            await _pump.LeaveAsync();
        }
    }

    // Accepts one request, of any connect, and starts the accept of its session
    private async Task AcceptOneAsync(CancellationToken stop)
    {
        WebTransportSessionRequest request = await _accept(stop);
        if (_pending.TryGetValue(request.Path, out Pending? owner))
        {
            _ = HandOverAsync(request, owner);
            return;
        }

        // The request of a connect that failed: its client is gone, so a failure to reject it tells nothing
        await request
            .RejectAsync(cancellationToken: CancellationToken.None)
            .AsTask()
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    // Beside the loop, so one session accept does not hold up the next request
    private static async Task HandOverAsync(WebTransportSessionRequest request, Pending owner)
    {
        Task<WebTransportSession> accepted = request
            .AcceptAsync(cancellationToken: owner.Token)
            .AsTask();
        await ((Task)accepted).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (!accepted.IsCompletedSuccessfully)
        {
            owner.Server.TrySetException(
                accepted.Exception?.InnerException
                    ?? new TaskCanceledException("The accept of the session was canceled.")
            );
        }
        else if (!owner.Server.TrySetResult(await accepted))
        {
            await (await accepted).DisposeAsync();
        }
    }

    private sealed record Pending(
        TaskCompletionSource<WebTransportSession> Server,
        CancellationToken Token
    );
}
