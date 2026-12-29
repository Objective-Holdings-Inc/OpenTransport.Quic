// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// What the flood tests measure of a listener while a flood runs: the refusals it counts, and the places of the QUIC accept
/// backlog that are taken (handshakes in progress, and results the accept loop has not read yet). The count of handshakes the
/// listener tracks is not that occupancy: a refused connection leaves it at once and can still hold its place in the backlog.
/// </summary>
internal static class FloodMeasurement
{
    /// <summary>
    /// Waits until the listener tracks no handshake. The accept loop reports a failed handshake when the QUIC listener has queued
    /// its failure; the handshake leaves the count when the cancellation of the token of its options callback has run the
    /// registration of the listener, which can still be running on the thread that cancelled the token (the timer of the
    /// handshake timeout, or the msquic thread that completes the shutdown of the connection): the count is that moment longer,
    /// and then it is gone (docs/design/accepted-differences.md).
    /// </summary>
    public static async Task WaitForNoHandshakesAsync(
        WebTransportListener listener,
        TimeSpan limit,
        CancellationToken cancellationToken
    )
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(limit);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(2));
        try
        {
            while (listener.HandshakesInFlight != 0)
            {
                await timer.WaitForNextTickAsync(deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"After {limit} the listener still tracks {listener.HandshakesInFlight} handshakes."
            );
        }
    }

    /// <summary>
    /// Waits until every place of the accept backlog that is taken is a handshake the listener tracks: the refused and failed
    /// handshakes of a flood have given theirs back (the accept loop has read their results). The flood tests send their
    /// handshakes in windows and wait here between two, so that the places they measure are those of one window and the
    /// handshakes the listener holds, whatever the speed of the host. The old order (a failed handshake disposed before its
    /// result is queued) holds a place until msquic has finished closing the connection, about 4 s for a peer that never
    /// answers the close, so it does not pass this wait within <paramref name="limit"/>.
    /// </summary>
    public static async Task WaitForRefusedPlacesGivenBackAsync(
        WebTransportListener listener,
        TimeSpan limit,
        CancellationToken cancellationToken
    )
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(limit);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(2));
        try
        {
            while (listener.BacklogPlacesInUse != listener.HandshakesInFlight)
            {
                await timer.WaitForNextTickAsync(deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"After {limit} {listener.BacklogPlacesInUse} places of the accept backlog are taken and the listener tracks "
                    + $"{listener.HandshakesInFlight} handshakes: refused handshakes still hold places."
            );
        }
    }

    /// <summary>Calls <paramref name="onRefusal"/> for each refusal of the listeners of the process with the reason <paramref name="reason"/>.</summary>
    public static MeterListener RefusalListener(string reason, Action onRefusal)
    {
        MeterListener meters = new();
        meters.InstrumentPublished = (instrument, listener) =>
        {
            if (
                instrument.Meter.Name == WebTransportDiagnostics.MeterName
                && instrument.Name == WebTransportDiagnostics.RefusalsName
            )
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meters.SetMeasurementEventCallback<long>(
            (_, _, tags, _) =>
            {
                foreach (KeyValuePair<string, object?> tag in tags)
                {
                    if (tag.Key == "reason" && tag.Value is string value && value == reason)
                    {
                        onRefusal();
                    }
                }
            }
        );
        meters.Start();
        return meters;
    }
}

/// <summary>Counts the refusals with one reason, and tells when a number of them has been reached.</summary>
internal sealed class RefusalCount : IDisposable
{
    private readonly MeterListener _meters;
    private readonly TaskCompletionSource _reached = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly long _target;
    private long _count;

    public RefusalCount(string reason, long target)
    {
        _target = target;
        _meters = FloodMeasurement.RefusalListener(
            reason,
            () =>
            {
                if (Interlocked.Increment(ref _count) >= _target)
                {
                    _reached.TrySetResult();
                }
            }
        );
    }

    public long Count => Interlocked.Read(ref _count);

    /// <summary>Completes when the number of refusals given to the constructor has been counted.</summary>
    public Task Reached => _reached.Task;

    public void Dispose() => _meters.Dispose();
}

/// <summary>Samples the places of the accept backlog a listener has taken while it runs, and keeps the highest.</summary>
internal sealed class BacklogSampler : IAsyncDisposable
{
    private readonly WebTransportListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _sampling;
    private int _peak;

    public BacklogSampler(WebTransportListener listener)
    {
        _listener = listener;
        _sampling = SampleAsync();
    }

    /// <summary>The most places of the backlog taken at one sample.</summary>
    public int Peak => Volatile.Read(ref _peak);

    private async Task SampleAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token))
            {
                int places = _listener.BacklogPlacesInUse;
                if (places > _peak)
                {
                    Volatile.Write(ref _peak, places);
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // The sampler is disposed: the measurement is over
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _sampling;
        _stop.Dispose();
    }
}
