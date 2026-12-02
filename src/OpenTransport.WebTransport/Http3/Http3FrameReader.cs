// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/Http3/Http3FrameReader.cs.
// See THIRD-PARTY-NOTICES.md.
namespace OpenTransport.WebTransport.Http3;

// Reads the frames of a control, request or CONNECT stream (RFC 9114, section 7.1): a type, a length and a payload. What the
// reader holds for its peer is counted in the budget of the connection (review finding N1): its buffer starts small and
// grows while the peer keeps it full, and the payload of a frame is allocated by the bytes that arrived, never by the length
// the frame claims.
internal sealed class Http3FrameReader
{
    internal const int InitialBufferSize = 512;
    internal const int MaxBufferSize = 16 * 1024;
    internal const int InitialPayloadSize = 256;

    private readonly Stream _stream;
    private readonly ByteBudget? _budget;
    private readonly Lock _gate = new();
    private byte[] _buffer = new byte[InitialBufferSize];
    private int _start;
    private int _end;
    private long _reserved; // guarded by _gate: what the buffer holds in the budget
    private bool _released; // guarded by _gate

    // The connection's budget of bytes held for its peer, when the reader belongs to one
    public Http3FrameReader(Stream stream, ByteBudget? budget = null)
    {
        _stream = stream;
        _budget = budget;
        _budget?.Reserve(InitialBufferSize);
        _reserved = InitialBufferSize;
    }

    public int Buffered => _end - _start;

    // Gives back the bytes the buffer of the reader holds, when the stream it reads is done. The reader still works, with the
    // buffer it has, but it is not counted anymore and does not grow.
    public void Release()
    {
        lock (_gate)
        {
            if (_released)
                return;

            _released = true;
            _budget?.Release(_reserved);
            _reserved = 0;
        }
    }

    // Waits until at least one byte is buffered: false at the end of the stream. A caller that gives the rest of a frame a
    // deadline waits here first, so an idle stream is not a slow one.
    public ValueTask<bool> WaitForDataAsync(CancellationToken cancellationToken) =>
        EnsureAsync(1, cancellationToken);

    // Reads the type and the length of a frame when both are already buffered (a frame header is one to sixteen bytes, and
    // nearly always arrives whole): the caller then needs no deadline for it
    public bool TryReadFrameHeader(out long type, out long length)
    {
        var buffered = _buffer.AsSpan(_start, Buffered);
        if (
            VariableLengthInteger.TryRead(buffered, out type, out var typeLength)
            && VariableLengthInteger.TryRead(
                buffered[typeLength..],
                out length,
                out var lengthLength
            )
        )
        {
            _start += typeLength + lengthLength;
            return true;
        }

        type = 0;
        length = 0;
        return false;
    }

    // Returns null at the end of the stream, when it ends between two frames
    public async ValueTask<(long Type, long Length)?> ReadFrameHeaderAsync(
        CancellationToken cancellationToken
    )
    {
        if (!await EnsureAsync(1, cancellationToken).ConfigureAwait(false))
        {
            if (Buffered == 0)
                return null;

            throw new Http3ProtocolException(
                Http3ErrorCode.FrameError,
                "The stream ends inside a frame."
            );
        }

        var type = await ReadVariableLengthIntegerAsync(cancellationToken).ConfigureAwait(false);
        var length = await ReadVariableLengthIntegerAsync(cancellationToken).ConfigureAwait(false);
        return (type, length);
    }

    public async ValueTask<long> ReadVariableLengthIntegerAsync(CancellationToken cancellationToken)
    {
        if (!await EnsureAsync(1, cancellationToken).ConfigureAwait(false))
            throw new Http3ProtocolException(
                Http3ErrorCode.FrameError,
                "The stream ends inside a frame."
            );

        var length = VariableLengthInteger.GetLength(_buffer[_start]);
        if (!await EnsureAsync(length, cancellationToken).ConfigureAwait(false))
            throw new Http3ProtocolException(
                Http3ErrorCode.FrameError,
                "The stream ends inside a frame."
            );

        VariableLengthInteger.TryRead(_buffer.AsSpan(_start, length), out var value, out _);
        _start += length;
        return value;
    }

    // Reads the whole payload of a frame. The array grows as the bytes arrive (it doubles, up to the length), and what it
    // holds is reserved from the budget meanwhile: a frame that claims 64 KiB and sends nothing holds a few hundred bytes.
    public async ValueTask<byte[]> ReadPayloadAsync(
        long length,
        int maxLength,
        CancellationToken cancellationToken
    )
    {
        if (length > maxLength)
            throw new Http3ProtocolException(
                Http3ErrorCode.ExcessiveLoad,
                "The frame is too large."
            );

        var reserved = 0L;
        try
        {
            var size = (int)Math.Min(length, InitialPayloadSize);
            _budget?.Reserve(size);
            reserved = size;
            var payload = new byte[size];
            var written = 0;
            while (written < length)
            {
                if (written == payload.Length)
                {
                    var grown = (int)Math.Min(length, payload.Length * 2L);
                    _budget?.Reserve(grown - payload.Length);
                    reserved += grown - payload.Length;
                    Array.Resize(ref payload, grown);
                }

                var segment = await ReadPayloadSegmentAsync(
                        payload.Length - written,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                segment.Span.CopyTo(payload.AsSpan(written));
                written += segment.Length;
            }

            return payload;
        }
        finally
        {
            _budget?.Release(reserved);
        }
    }

    // Returns the next bytes of the current frame, at most maxLength of them, straight from the buffer of the reader: they are
    // valid until the next call on the reader
    public async ValueTask<ReadOnlyMemory<byte>> ReadPayloadSegmentAsync(
        long maxLength,
        CancellationToken cancellationToken
    )
    {
        if (Buffered == 0 && !await EnsureAsync(1, cancellationToken).ConfigureAwait(false))
            throw new Http3ProtocolException(
                Http3ErrorCode.FrameError,
                "The stream ends inside a frame."
            );

        var count = (int)Math.Min(Buffered, maxLength);
        var segment = _buffer.AsMemory(_start, count);
        _start += count;
        return segment;
    }

    public async ValueTask SkipAsync(long length, CancellationToken cancellationToken)
    {
        while (length > 0)
        {
            if (Buffered == 0 && !await EnsureAsync(1, cancellationToken).ConfigureAwait(false))
                throw new Http3ProtocolException(
                    Http3ErrorCode.FrameError,
                    "The stream ends inside a frame."
                );

            var count = (int)Math.Min(Buffered, length);
            _start += count;
            length -= count;
        }
    }

    private async ValueTask<bool> EnsureAsync(int count, CancellationToken cancellationToken)
    {
        while (Buffered < count)
        {
            if (_start > 0)
            {
                _buffer.AsSpan(_start, Buffered).CopyTo(_buffer);
                _end -= _start;
                _start = 0;
            }

            var free = _buffer.Length - _end;
            var read = await _stream
                .ReadAsync(_buffer.AsMemory(_end), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
                return false;

            _end += read;

            // A read that fills the buffer says the peer sends faster than it is consumed: the buffer doubles, if the budget allows
            if (read == free)
            {
                Grow();
            }
        }

        return true;
    }

    private void Grow()
    {
        if (_buffer.Length >= MaxBufferSize)
            return;

        var size = Math.Min(MaxBufferSize, _buffer.Length * 2);
        lock (_gate)
        {
            if (_released || (_budget is not null && !_budget.TryReserve(size - _buffer.Length)))
                return;

            _reserved += size - _buffer.Length;
        }

        var bigger = new byte[size];
        _buffer.AsSpan(_start, Buffered).CopyTo(bigger);
        _end -= _start;
        _start = 0;
        _buffer = bigger;
    }

    public static byte[] EncodeFrame(long type, ReadOnlySpan<byte> payload)
    {
        var result = new byte[
            VariableLengthInteger.GetEncodedLength(type)
                + VariableLengthInteger.GetEncodedLength(payload.Length)
                + payload.Length
        ];
        var position = VariableLengthInteger.Write(result, type);
        position += VariableLengthInteger.Write(result.AsSpan(position), payload.Length);
        payload.CopyTo(result.AsSpan(position));
        return result;
    }
}
