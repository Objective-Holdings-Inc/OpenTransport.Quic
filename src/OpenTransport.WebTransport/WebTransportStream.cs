// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/WebTransportStream.cs.
// See THIRD-PARTY-NOTICES.md.
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;

namespace OpenTransport.WebTransport;

/// <summary>A stream of a <see cref="WebTransportSession"/>.</summary>
/// <remarks>
/// The error codes of <see cref="Abort"/> and <see cref="WebTransportException.StreamErrorCode"/> are the 32-bit
/// application error codes of WebTransport, mapped to HTTP/3 error codes on the wire. When the session ends, its streams
/// are aborted.
/// </remarks>
public sealed class WebTransportStream : Stream
{
    private readonly QuicStream _stream;
    private readonly Lazy<Task> _readsClosed;
    private readonly Lazy<Task> _writesClosed;
    private long _bytesRead;
    private long _bytesWritten;
    private int _disposed;

    internal WebTransportStream(WebTransportSession session, QuicStream stream, bool isOutbound)
    {
        Session = session;
        _stream = stream;
        IsOutbound = isOutbound;
        _readsClosed = new Lazy<Task>(() => MapAsync(_stream.ReadsClosed));
        _writesClosed = new Lazy<Task>(() => MapAsync(_stream.WritesClosed));
    }

    /// <summary>Gets the session of the stream.</summary>
    public WebTransportSession Session { get; }

    /// <summary>Gets the QUIC stream identifier.</summary>
    public long Id => _stream.Id;

    /// <summary>Gets the type of the stream.</summary>
    public QuicStreamType Type => _stream.Type;

    /// <summary>Gets a value indicating whether this endpoint opened the stream.</summary>
    public bool IsOutbound { get; }

    /// <summary>Gets a task that completes when the reading side is closed. It faults with a <see cref="WebTransportException"/> when the reading side was aborted.</summary>
    public Task ReadsClosed => _readsClosed.Value;

    /// <summary>Gets a task that completes when the writing side is closed and the peer received all the data. It faults with a <see cref="WebTransportException"/> when the writing side was aborted.</summary>
    public Task WritesClosed => _writesClosed.Value;

    /// <summary>Gets the number of bytes the application read from the stream (the stream header is not counted).</summary>
    public long BytesRead => Interlocked.Read(ref _bytesRead);

    /// <summary>Gets the number of bytes the application wrote to the stream (the stream header is not counted).</summary>
    public long BytesWritten => Interlocked.Read(ref _bytesWritten);

    /// <summary>Gets or sets the priority of the stream, from 0 (lowest) to 255 (highest). The data of the streams with a higher priority is sent first.</summary>
    public byte Priority
    {
        get => _stream.Priority;
        set => _stream.Priority = value;
    }

    /// <inheritdoc />
    public override bool CanRead => _stream.CanRead;

    /// <inheritdoc />
    public override bool CanWrite => _stream.CanWrite;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    internal bool IsCompleted =>
        _stream.ReadsClosed.IsCompleted && _stream.WritesClosed.IsCompleted;

    /// <inheritdoc />
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "ApiDesign",
        "RS0027:API with optional parameter(s) should have the most parameters amongst its public overloads",
        Justification = "The override mirrors System.IO.Stream, whose overload set fixes the optional parameters."
    )]
    // The wrapper maps the exception of a failed read; its state machine is pooled, not allocated per read (issue OpenTransport.Quic-archive#14)
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            var read = await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            Interlocked.Add(ref _bytesRead, read);
            return read;
        }
        catch (QuicException ex)
        {
            throw MapException(ex);
        }
        catch (AuthenticationException ex)
        {
            throw MapException(ex);
        }
    }

    /// <inheritdoc />
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "ApiDesign",
        "RS0026:Do not add multiple public overloads with optional parameters",
        Justification = "The override mirrors System.IO.Stream; the three-argument overload adds completeWrites to it."
    )]
    public override ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default
    ) => WriteAsync(buffer, completeWrites: false, cancellationToken);

    /// <summary>Writes data to the stream, and optionally completes the writes.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "ApiDesign",
        "RS0026:Do not add multiple public overloads with optional parameters",
        Justification = "The overload adds completeWrites to the System.IO.Stream override of the same name."
    )]
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public async ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        bool completeWrites,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            await _stream
                .WriteAsync(buffer, completeWrites, cancellationToken)
                .ConfigureAwait(false);
            Interlocked.Add(ref _bytesWritten, buffer.Length);
        }
        catch (QuicException ex)
        {
            throw MapException(ex);
        }
        catch (AuthenticationException ex)
        {
            throw MapException(ex);
        }
    }

    /// <summary>Completes the writes: sends the end of the stream (FIN) once the pending data is sent.</summary>
    public void CompleteWrites() => _stream.CompleteWrites();

    /// <summary>Aborts one or both sides of the stream with an application error code.</summary>
    /// <param name="abortDirection">The sides to abort.</param>
    /// <param name="errorCode">The WebTransport application error code.</param>
    public void Abort(QuicAbortDirection abortDirection, uint errorCode) =>
        _stream.Abort(abortDirection, Http3ErrorCode.FromWebTransportErrorCode(errorCode));

    // The library resets a stream with an HTTP/3 error code: WT_SESSION_GONE when the session ends, H3_EXCESSIVE_LOAD when
    // the session has more streams than it allows. Also while the stream is being disposed (see DisposeAsync): the session
    // resets what that disposal still holds (OT-SES-241)
    internal void AbortWithHttp3Error(long http3ErrorCode) =>
        _stream.AbortEvenIfDisposing(QuicAbortDirection.Both, http3ErrorCode);

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc />
    public override Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        ValidateBufferArguments(buffer, offset, count);
        return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc />
    public override void Flush() { }

    /// <inheritdoc />
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        // Not for longer than CloseTimeout: the peer decides when the end of the stream comes (issue #59). The stream stays
        // registered with the session until its disposal has completed, so a close of the session in the meantime still
        // resets the bytes it holds; the disposal goes on in the background after that wait
        await Session
            .Connection.DisposeStreamAsync(_stream, whenDisposed: () => Session.RemoveStream(this))
            .ConfigureAwait(false);

        // Stream.DisposeAsync calls Dispose(true), which returns since the stream is already disposed
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private async Task MapAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (QuicException ex)
        {
            throw MapException(ex);
        }
        catch (AuthenticationException ex)
        {
            throw MapException(ex);
        }
    }

    // The connection was ended by the peer with a TLS alert (the QUIC layer reports it as an AuthenticationException)
    internal Exception MapException(AuthenticationException exception) =>
        Session.CloseException
        ?? new WebTransportException(
            WebTransportError.ConnectionFailed,
            exception.Message,
            exception
        );

    internal Exception MapException(QuicException exception)
    {
        if (
            exception.QuicError is QuicError.StreamAborted
            && exception.ApplicationErrorCode is { } code
        )
        {
            if (code == Http3ErrorCode.WebTransportSessionGone)
                return new WebTransportException(
                    WebTransportError.SessionClosed,
                    "The session of the stream is closed.",
                    exception
                );

            return new WebTransportException(
                WebTransportError.StreamAborted,
                $"The peer aborted the stream.",
                exception
            )
            {
                StreamErrorCode = Http3ErrorCode.ToWebTransportErrorCode(code),
            };
        }

        if (exception.QuicError is QuicError.OperationAborted)
            return Session.CloseException
                ?? new WebTransportException(
                    WebTransportError.OperationAborted,
                    exception.Message,
                    exception
                );

        return new WebTransportException(
            WebTransportError.ConnectionFailed,
            exception.Message,
            exception
        );
    }
}
