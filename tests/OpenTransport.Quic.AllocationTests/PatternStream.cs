// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTransport.Quic.AllocationTests;

/// <summary>
/// A read-only stream that serves one byte pattern over and over and always completes synchronously, so a parser reading it
/// runs on one thread and the allocations it makes are its own.
/// </summary>
internal sealed class PatternStream(byte[] pattern) : Stream
{
    private int _position;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int copied = 0;
        while (copied < buffer.Length)
        {
            int count = Math.Min(buffer.Length - copied, pattern.Length - _position);
            pattern.AsSpan(_position, count).CopyTo(buffer[copied..]);
            copied += count;
            _position = (_position + count) % pattern.Length;
        }

        return copied;
    }

    public override ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    ) => new(Read(buffer.Span));

    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();
}
