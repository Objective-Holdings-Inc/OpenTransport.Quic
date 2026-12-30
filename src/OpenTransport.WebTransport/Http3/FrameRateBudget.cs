// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenTransport.WebTransport.Http3;

/// <summary>
/// A token bucket that bounds frame processing on a long-lived HTTP/3 stream (control stream or CONNECT stream) using
/// a burst capacity and a per-second refill rate (RFC 9114 section 10.5). Bursts beyond the capacity and sustained
/// traffic above the refill rate are refused; traffic within the burst and refill rate passes.
/// </summary>
internal struct FrameRateBudget
{
    private readonly TimeProvider _timeProvider;
    private readonly long _capacity;
    private readonly long _refillBytesPerSecond;
    private long _tokens;
    private long _lastTimestamp;

    public FrameRateBudget(TimeProvider timeProvider, long capacity, long refillBytesPerSecond)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(capacity, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(refillBytesPerSecond, 0);

        _timeProvider = timeProvider;
        _capacity = capacity;
        _refillBytesPerSecond = refillBytesPerSecond;
        _tokens = capacity;
        _lastTimestamp = timeProvider.GetTimestamp();
    }

    public bool TryConsume(long payloadLength, int headerCost)
    {
        if (payloadLength < 0 || headerCost < 0 || payloadLength > _capacity - headerCost)
        {
            return false;
        }

        long cost = payloadLength + headerCost;
        Refill();
        if (cost > _tokens)
        {
            return false;
        }

        _tokens -= cost;
        return true;
    }

    private void Refill()
    {
        long now = _timeProvider.GetTimestamp();
        long elapsedTicks = now - _lastTimestamp;
        if (elapsedTicks <= 0)
        {
            return;
        }

        if (_tokens >= _capacity)
        {
            _lastTimestamp = now;
            return;
        }

        long frequency = _timeProvider.TimestampFrequency;
        long wholeSeconds = elapsedTicks / frequency;
        long remainderTicks = elapsedTicks % frequency;
        long deficit = _capacity - _tokens;

        if (wholeSeconds >= deficit / _refillBytesPerSecond + 1)
        {
            _tokens = _capacity;
            _lastTimestamp = now;
            return;
        }

        long bytesFromRemainder = (long)(
            (Int128)remainderTicks * _refillBytesPerSecond / frequency
        );
        long added = wholeSeconds * _refillBytesPerSecond + bytesFromRemainder;
        if (added <= 0)
        {
            return;
        }

        if (added >= deficit)
        {
            _tokens = _capacity;
            _lastTimestamp = now;
            return;
        }

        _tokens += added;
        long ticksUsed =
            wholeSeconds * frequency
            + (long)(
                ((Int128)bytesFromRemainder * frequency + _refillBytesPerSecond - 1)
                / _refillBytesPerSecond
            );
        _lastTimestamp += Math.Min(ticksUsed, elapsedTicks);
    }
}
