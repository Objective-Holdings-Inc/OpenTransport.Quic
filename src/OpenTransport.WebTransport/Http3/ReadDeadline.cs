// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenTransport.WebTransport.Http3;

// A deadline for reads of peer-controlled bytes (finding F10). When the time passes on the given TimeProvider the callback
// runs: it aborts the stream with the H3 error that names the failure. The read is not cancelled by a token, because a
// cancelled QUIC read aborts the stream with the default stream error code before the right one can be set; the abort
// makes the pending read throw, and IsExpired tells the owner that it was the deadline.
//
// The deadline ends in exactly one of two ways: it expires and runs the callback, or its owner disposes it first and the
// callback never runs. IsExpired is true only for the first, so a stream that its owner handed on is never aborted by a
// deadline that ran out a moment later.
internal sealed class ReadDeadline : IDisposable
{
    private const int Active = 0;
    private const int Expired = 1;
    private const int Disposed = 2;

    private readonly CancellationTokenSource _timeout;
    private readonly CancellationTokenRegistration _registration;
    private readonly Action _onExpired;
    private int _state;

    public ReadDeadline(TimeSpan timeout, TimeProvider timeProvider, Action onExpired)
    {
        _onExpired = onExpired;
        _timeout = new CancellationTokenSource(timeout, timeProvider);
        _registration = _timeout.Token.UnsafeRegister(
            static state => ((ReadDeadline)state!).OnTimeout(),
            this
        );
    }

    public bool IsExpired => Volatile.Read(ref _state) == Expired;

    private void OnTimeout()
    {
        if (Interlocked.CompareExchange(ref _state, Expired, Active) == Active)
        {
            _onExpired();
        }
    }

    public void Dispose()
    {
        Interlocked.CompareExchange(ref _state, Disposed, Active);
        _registration.Dispose();
        _timeout.Dispose();
    }
}
