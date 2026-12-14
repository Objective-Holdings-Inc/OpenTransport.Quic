// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// A read-only stream that serves the bytes a test gives it, then waits for more (<see cref="Feed"/>) or for the end
/// (<see cref="End"/>): the parsers are driven with exactly the bytes a hostile peer would have sent, and a test knows when the
/// parser is waiting for the next ones (<see cref="Blocked"/>).
/// </summary>
internal sealed class ScriptedStream : Stream
{
    private readonly object _lock = new();
    private readonly Queue<byte[]> _chunks = new();
    private int _offset;
    private bool _ended;
    private TaskCompletionSource? _waiter;
    private TaskCompletionSource _blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ScriptedStream(params byte[][] chunks)
    {
        foreach (byte[] chunk in chunks)
        {
            _chunks.Enqueue(chunk);
        }
    }

    /// <summary>Completes when a read found nothing to return and started to wait; it is replaced by a new task after <see cref="Feed"/>.</summary>
    public Task Blocked
    {
        get
        {
            lock (_lock)
            {
                return _blocked.Task;
            }
        }
    }

    public void Feed(byte[] bytes)
    {
        TaskCompletionSource? waiter;
        lock (_lock)
        {
            _chunks.Enqueue(bytes);
            _blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            waiter = _waiter;
            _waiter = null;
        }

        waiter?.TrySetResult();
    }

    public void End()
    {
        TaskCompletionSource? waiter;
        lock (_lock)
        {
            _ended = true;
            waiter = _waiter;
            _waiter = null;
        }

        waiter?.TrySetResult();
    }

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        while (true)
        {
            Task wait;
            lock (_lock)
            {
                if (_chunks.TryPeek(out byte[]? chunk))
                {
                    int count = Math.Min(buffer.Length, chunk.Length - _offset);
                    chunk.AsMemory(_offset, count).CopyTo(buffer);
                    _offset += count;
                    if (_offset == chunk.Length)
                    {
                        _chunks.Dequeue();
                        _offset = 0;
                    }

                    return count;
                }

                if (_ended)
                {
                    return 0;
                }

                _waiter = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously
                );
                wait = _waiter.Task;
                _blocked.TrySetResult();
            }

            await wait.WaitAsync(cancellationToken);
        }
    }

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
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();
}
