// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// A <see cref="TimeProvider"/> whose time moves only when a test says so, so the deadline tests need no sleeps: a test waits
/// until the code under test has armed a timer of a known duration (<see cref="WaitForPendingTimersAsync"/>), moves the clock
/// (<see cref="Advance"/>) and observes what the code did.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    // A timer that is never armed is a failure of the code under test: the wait ends
    private static readonly TimeSpan s_armTimeout = TimeSpan.FromSeconds(10);

    private readonly object _lock = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now;
    private readonly Dictionary<TimeSpan, int> _created = [];
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ManualTimeProvider(DateTimeOffset? start = null) =>
        _now = start ?? new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow()
    {
        lock (_lock)
        {
            return _now;
        }
    }

    public override long GetTimestamp() => GetUtcNow().Ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override ITimer CreateTimer(
        TimerCallback callback,
        object? state,
        TimeSpan dueTime,
        TimeSpan period
    )
    {
        ManualTimer timer = new(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>Waits until exactly this many timers that were armed for this duration are pending.</summary>
    public Task WaitForPendingTimersAsync(
        TimeSpan dueTime,
        int count,
        CancellationToken cancellationToken
    ) => WaitUntilAsync(() => PendingTimersLocked(dueTime) == count, cancellationToken);

    /// <summary>Waits until at least this many timers were armed for this duration, pending or not.</summary>
    public Task WaitForTimersCreatedAsync(
        TimeSpan dueTime,
        int count,
        CancellationToken cancellationToken
    ) => WaitUntilAsync(() => _created.GetValueOrDefault(dueTime) >= count, cancellationToken);

    /// <summary>Waits until a timer of this duration was armed and none is pending anymore: what armed it is done.</summary>
    public Task WaitForTimersToEndAsync(TimeSpan dueTime, CancellationToken cancellationToken) =>
        WaitUntilAsync(
            () => _created.GetValueOrDefault(dueTime) > 0 && PendingTimersLocked(dueTime) == 0,
            cancellationToken
        );

    private async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                if (condition())
                {
                    return;
                }

                changed = _changed.Task;
            }

            await changed.WaitAsync(s_armTimeout, cancellationToken);
        }
    }

    private int PendingTimersLocked(TimeSpan dueTime) =>
        _timers.Count(timer => timer.IsPendingFor(dueTime));

    /// <summary>The number of pending timers armed for exactly this duration.</summary>
    public int PendingTimers(TimeSpan dueTime)
    {
        lock (_lock)
        {
            return _timers.Count(timer => timer.IsPendingFor(dueTime));
        }
    }

    /// <summary>Moves the clock and runs the timers that are due.</summary>
    public void Advance(TimeSpan delta)
    {
        List<ManualTimer> due;
        lock (_lock)
        {
            _now += delta;
            due = [.. _timers.Where(timer => timer.IsDue(_now))];
            foreach (ManualTimer timer in due)
            {
                timer.MarkFired();
            }

            Changed();
        }

        foreach (ManualTimer timer in due)
        {
            timer.Fire();
        }
    }

    // Something about the timers changed: the waiters look again (the caller holds the lock)
    private void Changed()
    {
        TaskCompletionSource changed = _changed;
        _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        changed.TrySetResult();
    }

    private sealed class ManualTimer : ITimer
    {
        private readonly ManualTimeProvider _owner;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private DateTimeOffset? _due;
        private TimeSpan _dueTime;
        private bool _disposed;

        public ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state)
        {
            _owner = owner;
            _callback = callback;
            _state = state;
        }

        public bool IsPendingFor(TimeSpan dueTime) =>
            !_disposed && _due is not null && _dueTime == dueTime;

        public bool IsDue(DateTimeOffset now) => !_disposed && _due is { } due && due <= now;

        public void MarkFired() => _due = null;

        public void Fire() => _callback(_state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_owner._lock)
            {
                if (_disposed)
                {
                    return false;
                }

                if (!_owner._timers.Contains(this))
                {
                    _owner._timers.Add(this);
                }

                _dueTime = dueTime;
                _due = dueTime == Timeout.InfiniteTimeSpan ? null : _owner._now + dueTime;
                _owner._created[dueTime] = _owner._created.GetValueOrDefault(dueTime) + 1;
                _owner.Changed();
            }

            return true;
        }

        public void Dispose()
        {
            lock (_owner._lock)
            {
                _disposed = true;
                _due = null;
                _owner._timers.Remove(this);
                _owner.Changed();
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
