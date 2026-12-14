// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenTransport.WebTransport.Http3;

// The bytes a connection holds for its peer at one time: frame buffers, the payload of a frame that is still arriving, the
// fields of a request nobody accepted yet, queued datagrams, the capsule that is being assembled. Every holder reserves
// before it allocates and releases when it lets go, so the sum is bounded by one number per connection whatever the peer
// sends (finding F12, review finding N1).
internal sealed class ByteBudget(long limit)
{
    private long _used;

    public long Limit { get; } = limit;

    public long Used => Volatile.Read(ref _used);

    public bool TryReserve(long bytes) => TryReserve(bytes, Limit);

    // Data that may be dropped (queued datagrams) takes at most half of the budget: a flood of them never keeps the buffers of
    // the protocol (frames, capsules, requests) from fitting, which would end the session instead of dropping a datagram
    public bool TryReserveDroppable(long bytes) => TryReserve(bytes, Limit / 2);

    private bool TryReserve(long bytes, long ceiling)
    {
        while (true)
        {
            var current = Volatile.Read(ref _used);
            var next = current + bytes;
            if (next > ceiling)
                return false;

            if (Interlocked.CompareExchange(ref _used, next, current) == current)
                return true;
        }
    }

    // The refusal of a connection that holds too much for its peer: H3_EXCESSIVE_LOAD
    public void Reserve(long bytes)
    {
        if (!TryReserve(bytes))
        {
            WebTransportDiagnostics.Refused("connection-memory");
            throw new Http3ProtocolException(
                Http3ErrorCode.ExcessiveLoad,
                "The connection holds more data for its peer than its memory budget allows."
            );
        }
    }

    public void Release(long bytes) => Interlocked.Add(ref _used, -bytes);
}
