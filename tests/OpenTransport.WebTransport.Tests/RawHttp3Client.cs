// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Security;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;
using OpenTransport.WebTransport.Http3;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// A hand-written HTTP/3 client over <see cref="QuicConnection"/>: it sends exactly the bytes a test gives it (SETTINGS,
/// request field sections, frames, stream headers), so the listener is tested against what a browser or a native client
/// puts on the wire and not against the library's own client.
/// </summary>
internal sealed class RawHttp3Client : IAsyncDisposable
{
    private readonly List<QuicStream> _streams = [];
    private QuicStream? _control;

    private RawHttp3Client(QuicConnection connection) => Connection = connection;

    internal QuicConnection Connection { get; }

    internal static async Task<RawHttp3Client> ConnectAsync(
        IPEndPoint endpoint,
        byte[] pinnedSha256,
        CancellationToken cancellationToken,
        int maxInboundUnidirectionalStreams = 16,
        int requestStreamReceiveWindow = 64 * 1024,
        int? remotelyInitiatedStreamReceiveWindow = null
    )
    {
        // What the server may send on a request stream that this client has not read (a test can keep it small), and on a stream the
        // server opens (when a test asks for it)
        QuicReceiveWindowSizes receiveWindows = new()
        {
            LocallyInitiatedBidirectionalStream = requestStreamReceiveWindow,
        };
        if (remotelyInitiatedStreamReceiveWindow is { } remote)
        {
            receiveWindows.RemotelyInitiatedBidirectionalStream = remote;
        }

        QuicConnection connection = await QuicConnection.ConnectAsync(
            new QuicClientConnectionOptions
            {
                InitialReceiveWindowSizes = receiveWindows,
                RemoteEndPoint = endpoint,
                DefaultStreamErrorCode = Http3ErrorCode.NoError,
                DefaultCloseErrorCode = Http3ErrorCode.NoError,
                DatagramReceiveEnabled = true,
                // The server opens its control and QPACK streams (the client must allow them) and may open WebTransport streams
                MaxInboundUnidirectionalStreams = maxInboundUnidirectionalStreams,
                MaxInboundBidirectionalStreams = 16,
                ClientAuthenticationOptions = new SslClientAuthenticationOptions
                {
                    ApplicationProtocols = [SslApplicationProtocol.Http3],
                    TargetHost = LoopbackCertificate.LoopbackName,
                    RemoteCertificateValidationCallback = LoopbackCertificate.PinnedTo(
                        pinnedSha256
                    ),
                },
            },
            cancellationToken
        );
        return new RawHttp3Client(connection);
    }

    /// <summary>Opens the control stream and sends the stream type and a SETTINGS frame with exactly this payload.</summary>
    internal async Task SendSettingsAsync(
        ReadOnlyMemory<byte> settingsPayload,
        CancellationToken cancellationToken
    )
    {
        _control = await Connection.OpenOutboundStreamAsync(
            QuicStreamType.Unidirectional,
            cancellationToken
        );
        byte[] frame = Http3FrameReader.EncodeFrame(Http3FrameType.Settings, settingsPayload.Span);
        byte[] bytes = new byte[1 + frame.Length];
        bytes[0] = (byte)Http3StreamType.Control;
        frame.CopyTo(bytes, 1);
        await _control.WriteAsync(bytes, cancellationToken);
    }

    /// <summary>Writes a frame on the control stream.</summary>
    internal ValueTask WriteControlFrameAsync(
        long type,
        ReadOnlySpan<byte> payload,
        CancellationToken cancellationToken
    ) =>
        (_control ?? throw new InvalidOperationException("SendSettingsAsync first")).WriteAsync(
            Http3FrameReader.EncodeFrame(type, payload),
            cancellationToken
        );

    /// <summary>Writes raw bytes on the control stream (for batched frames or headers with an unfulfilled claimed length).</summary>
    internal ValueTask WriteControlBytesAsync(
        ReadOnlyMemory<byte> bytes,
        CancellationToken cancellationToken
    ) =>
        (_control ?? throw new InvalidOperationException("SendSettingsAsync first")).WriteAsync(
            bytes,
            cancellationToken
        );

    /// <summary>Resets the write side of the control stream with an application error code.</summary>
    internal void AbortControl(long errorCode) =>
        (_control ?? throw new InvalidOperationException("SendSettingsAsync first")).Abort(
            QuicAbortDirection.Write,
            errorCode
        );

    /// <summary>Opens a unidirectional stream that starts with the given bytes.</summary>
    internal async Task<QuicStream> OpenUnidirectionalAsync(
        ReadOnlyMemory<byte> start,
        CancellationToken cancellationToken
    )
    {
        QuicStream stream = await Connection.OpenOutboundStreamAsync(
            QuicStreamType.Unidirectional,
            cancellationToken
        );
        _streams.Add(stream);
        await stream.WriteAsync(start, cancellationToken);
        return stream;
    }

    /// <summary>Opens a bidirectional stream that starts with the given bytes.</summary>
    internal async Task<QuicStream> OpenBidirectionalAsync(
        ReadOnlyMemory<byte> start,
        CancellationToken cancellationToken
    )
    {
        QuicStream stream = await Connection.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );
        _streams.Add(stream);
        await stream.WriteAsync(start, cancellationToken);
        return stream;
    }

    /// <summary>Opens the control stream and sends its stream type and the start of a frame, nothing more.</summary>
    internal async Task OpenControlStreamAsync(
        ReadOnlyMemory<byte> start,
        CancellationToken cancellationToken
    )
    {
        _control = await Connection.OpenOutboundStreamAsync(
            QuicStreamType.Unidirectional,
            cancellationToken
        );
        byte[] bytes = new byte[1 + start.Length];
        bytes[0] = (byte)Http3StreamType.Control;
        start.CopyTo(bytes.AsMemory(1));
        await _control.WriteAsync(bytes, cancellationToken);
    }

    /// <summary>Reads the SETTINGS the server sends on its control stream (the first unidirectional stream of type 0).</summary>
    internal async Task<Http3Settings> ReadServerSettingsAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            QuicStream stream = await Connection.AcceptInboundStreamAsync(cancellationToken);
            _streams.Add(stream);
            Http3FrameReader reader = new(stream);
            if (stream.Type is QuicStreamType.Unidirectional)
            {
                long type = await reader.ReadVariableLengthIntegerAsync(cancellationToken);
                if (type == Http3StreamType.Control)
                {
                    (long frameType, long length) = (
                        await reader.ReadFrameHeaderAsync(cancellationToken)
                    ).GetValueOrDefault();
                    if (frameType != Http3FrameType.Settings)
                    {
                        throw new InvalidOperationException(
                            $"The first frame of the server's control stream is 0x{frameType:X}."
                        );
                    }

                    byte[] payload = await reader.ReadPayloadAsync(
                        length,
                        Http3Connection.MaxFieldSectionSize,
                        cancellationToken
                    );
                    return Http3Settings.Parse(payload);
                }
            }
        }
    }

    /// <summary>Opens a request stream and sends one HEADERS frame with the fields, encoded by the lifted QPACK encoder.</summary>
    internal async Task<QuicStream> SendRequestAsync(
        IEnumerable<QPackField> fields,
        CancellationToken cancellationToken
    )
    {
        QuicStream stream = await Connection.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );
        _streams.Add(stream);
        byte[] frame = Http3FrameReader.EncodeFrame(
            Http3FrameType.Headers,
            QPackEncoder.Encode(fields)
        );
        await stream.WriteAsync(frame, cancellationToken);
        return stream;
    }

    /// <summary>Reads the response field section of a request stream.</summary>
    internal static Task<List<QPackField>> ReadResponseAsync(
        QuicStream stream,
        CancellationToken cancellationToken
    ) =>
        Http3Connection.ReadHeadersAsync(
            new Http3FrameReader(stream),
            firstFrameType: null,
            cancellationToken
        );

    /// <summary>The start of a WebTransport stream: the stream type or signal and the session id, both variable-length integers, then the payload.</summary>
    internal static byte[] WebTransportStreamStart(
        long typeOrSignal,
        long sessionId,
        ReadOnlySpan<byte> payload
    )
    {
        byte[] result = new byte[16 + payload.Length];
        int length = VariableLengthInteger.Write(result, typeOrSignal);
        length += VariableLengthInteger.Write(result.AsSpan(length), sessionId);
        payload.CopyTo(result.AsSpan(length));
        return result.AsMemory(0, length + payload.Length).ToArray();
    }

    /// <summary>Waits until the server closes the connection and returns the exception that says how.</summary>
    internal async Task<QuicException> WaitForCloseAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                _streams.Add(await Connection.AcceptInboundStreamAsync(cancellationToken));
            }
        }
        catch (QuicException exception)
        {
            return exception;
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (QuicStream stream in _streams)
        {
            await stream.DisposeAsync();
        }

        if (_control is not null)
        {
            await _control.DisposeAsync();
        }

        await Connection.DisposeAsync();
    }
}
