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
