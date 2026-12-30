// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Diagnostics.Metrics;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTransport.WebTransport.Tests;

// The gauge "msquic.stream.allocated" of the meter of the QUIC layer, read on demand
internal sealed class StreamGauge : IDisposable
{
    private const string MeterName = "Private.InternalDiagnostics.OpenTransport.Quic.MsQuic";
    private const string InstrumentName = "msquic.stream.allocated";

    private readonly MeterListener _meters = new();
    private long _value;
    private bool _found;

    public StreamGauge()
    {
        _meters.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == MeterName && instrument.Name == InstrumentName)
            {
                _found = true;
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _meters.SetMeasurementEventCallback<long>(
            (_, measurement, _, _) => Volatile.Write(ref _value, measurement)
        );
        _meters.Start();
    }

    public long Read()
    {
        if (!_found)
        {
            throw new InvalidOperationException(
                $"The meter {MeterName} has no instrument {InstrumentName}."
            );
        }

        _meters.RecordObservableInstruments();
        return Volatile.Read(ref _value);
    }

    // msquic's counters are read at most every 50 ms, so the gauge is polled a little slower than that
    public async Task WaitForAtMostAsync(
        long expected,
        TimeSpan limit,
        CancellationToken cancellationToken
    )
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(limit);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(60));
        try
        {
            while (Read() > expected)
            {
                await timer.WaitForNextTickAsync(deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            long now = Read();
            throw new TimeoutException(
                $"After {limit} msquic still has {now} streams allocated, {now - expected} more than at the start."
            );
        }
    }

    public void Dispose() => _meters.Dispose();
}
