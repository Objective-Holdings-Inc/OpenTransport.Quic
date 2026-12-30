// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// The accept loop of a loopback helper: one while at least one call waits for its server end, none otherwise. It belongs to no
/// caller: a caller only waits for its own result, and canceling one does not touch what is done for the others.
/// </summary>
/// <param name="acceptOne">Accepts one item and hands it to its owner; the token is canceled when nobody waits any more.</param>
internal sealed class AcceptPump(Func<CancellationToken, Task> acceptOne)
{
    private readonly Lock _gate = new();
    private int _callers;
    private Func<Task> _stop = () => Task.CompletedTask;
    private Task _loop = Task.CompletedTask;

    /// <summary>
    /// Counts the caller in, which calls <see cref="LeaveAsync"/> when it is done. The task is the loop: it ends before that
    /// only when accepting failed for good.
    /// </summary>
    public Task Join()
    {
        lock (_gate)
        {
            if (_callers++ == 0)
            {
                Start();
            }

            return _loop;
        }
    }

    /// <summary>Counts the caller out; the last one ends the loop and waits for that, so no accept is left waiting.</summary>
    public async Task LeaveAsync()
    {
        Func<Task> stop;
        lock (_gate)
        {
            if (--_callers > 0)
            {
                return;
            }

            stop = _stop;
        }

        await stop();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The stop function of the loop disposes the source."
    )]
    private void Start()
    {
        var source = new CancellationTokenSource();
        CancellationToken token = source.Token;
        Task loop = Task.Run(
            async () =>
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    await acceptOne(token);
                }
            },
            CancellationToken.None
        );
        _loop = loop;
        _stop = async () =>
        {
            using (source)
            {
                await source.CancelAsync();
                // Ends with the cancellation; a failure of the loop went to the callers that were waiting for it
                await loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        };
    }
}
