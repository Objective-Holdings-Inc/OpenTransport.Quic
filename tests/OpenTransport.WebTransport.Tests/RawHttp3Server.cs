// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;
using OpenTransport.WebTransport.Http3;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// A QUIC listener that speaks as much HTTP/3 as a test tells it to, so the client of the library is tested against a
/// server that is silent, slow or hostile: it accepts the connection and sends exactly the bytes the test gives it.
/// </summary>
internal sealed class RawHttp3Server : IAsyncDisposable
{
    private readonly QuicListener _listener;
    private readonly X509Certificate2 _certificate;

    private RawHttp3Server(QuicListener listener, X509Certificate2 certificate)
    {
        _listener = listener;
        _certificate = certificate;
    }

    internal IPEndPoint LocalEndPoint => _listener.LocalEndPoint;

    internal byte[] CertificateThumbprint => SHA256.HashData(_certificate.RawData);

    internal static async Task<RawHttp3Server> StartAsync(
        CancellationToken cancellationToken,
        int maxInboundUnidirectionalStreams = 16,
        int? requestStreamReceiveWindow = null
    )
    {
        X509Certificate2 certificate = LoopbackCertificate.Create();
        QuicServerConnectionOptions connectionOptions = new()
        {
            // What a client may send on a request stream that this server has not read (a test can keep it small)
            InitialReceiveWindowSizes = requestStreamReceiveWindow is { } window
                ? new QuicReceiveWindowSizes { RemotelyInitiatedBidirectionalStream = window }
                : new QuicReceiveWindowSizes(),
            DatagramReceiveEnabled = true,
            MaxInboundBidirectionalStreams = 16,
            MaxInboundUnidirectionalStreams = maxInboundUnidirectionalStreams,
            DefaultCloseErrorCode = Http3ErrorCode.NoError,
            DefaultStreamErrorCode = Http3ErrorCode.NoError,
            ServerAuthenticationOptions = new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                ApplicationProtocols = [SslApplicationProtocol.Http3],
            },
        };
        QuicListener listener = await QuicListener.ListenAsync(
            new QuicListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ApplicationProtocols = [SslApplicationProtocol.Http3],
                ConnectionOptionsCallback = (_, _, _) => ValueTask.FromResult(connectionOptions),
            },
            cancellationToken
        );
        return new RawHttp3Server(listener, certificate);
    }

    internal Uri GetUri(string path) =>
        new($"https://{IPAddress.Loopback}:{LocalEndPoint.Port}{path}");

    internal WebTransportClientOptions CreateClientOptions()
    {
        WebTransportClientOptions options = new();
        options.ServerCertificateHashes.Add(SHA256.HashData(_certificate.RawData));
        return options;
    }

    internal async Task<QuicConnection> AcceptAsync(CancellationToken cancellationToken) =>
        await _listener.AcceptConnectionAsync(cancellationToken);

    /// <summary>The lines a silent server announces when a test does not say: the draft-02 line and the draft-07 line.</summary>
    internal static IReadOnlyList<WebTransportDraftProfile> DefaultLines { get; } =
    [
        .. WebTransportDraftProfiles.All.Where(line =>
            line.Draft is WebTransportDraft.Draft02 or WebTransportDraft.Draft07
        ),
    ];

    /// <summary>Opens the control stream of the server side of a connection and sends the SETTINGS a WebTransport server sends.</summary>
    internal static async Task<QuicStream> SendSettingsAsync(
        QuicConnection connection,
        CancellationToken cancellationToken,
        IReadOnlyList<WebTransportDraftProfile>? lines = null
    )
    {
        QuicStream control = await connection.OpenOutboundStreamAsync(
            QuicStreamType.Unidirectional,
            cancellationToken
        );
        byte[] settings = WebTransportDraftProfiles.EncodeSettings(
            Http3Connection.MaxFieldSectionSize,
            lines ?? DefaultLines,
            100
        );
        byte[] bytes = new byte[1 + settings.Length];
        bytes[0] = (byte)Http3StreamType.Control;
        settings.CopyTo(bytes, 1);
        await control.WriteAsync(bytes, cancellationToken);
        return control;
    }

    /// <summary>Accepts inbound streams until a bidirectional one arrives: the CONNECT request of a client.</summary>
    internal static async Task<QuicStream> AcceptRequestStreamAsync(
        QuicConnection connection,
        CancellationToken cancellationToken
    )
    {
        while (true)
        {
            QuicStream stream = await connection.AcceptInboundStreamAsync(cancellationToken);
            if (stream.Type is QuicStreamType.Bidirectional)
            {
                return stream;
            }
        }
    }

    /// <summary>Writes a frame on a control stream.</summary>
    internal static ValueTask WriteControlFrameAsync(
        QuicStream control,
        long type,
        ReadOnlySpan<byte> payload,
        CancellationToken cancellationToken
    ) => control.WriteAsync(Http3FrameReader.EncodeFrame(type, payload), cancellationToken);

    /// <summary>Reads the fields of the HEADERS frame a client sent on its request stream.</summary>
    internal static Task<List<QPackField>> ReadRequestFieldsAsync(
        QuicStream request,
        CancellationToken cancellationToken
    ) =>
        Http3Connection.ReadHeadersAsync(
            new Http3FrameReader(request),
            firstFrameType: null,
            cancellationToken
        );

    /// <summary>Answers a request with a HEADERS frame of these fields; the stream stays open.</summary>
    internal static Task RespondAsync(
        QuicStream request,
        IEnumerable<QPackField> fields,
        CancellationToken cancellationToken
    ) =>
        Http3Connection.WriteHeadersAsync(
            request,
            fields,
            completeWrites: false,
            cancellationToken
        );

    /// <summary>Waits until the peer closes the connection and returns the exception that says how.</summary>
    internal static async Task<QuicException> WaitForCloseAsync(
        QuicConnection connection,
        CancellationToken cancellationToken
    )
    {
        List<QuicStream> streams = [];
        try
        {
            while (true)
            {
                streams.Add(await connection.AcceptInboundStreamAsync(cancellationToken));
            }
        }
        catch (QuicException exception)
        {
            return exception;
        }
        finally
        {
            foreach (QuicStream stream in streams)
            {
                await stream.DisposeAsync();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _listener.DisposeAsync();
        _certificate.Dispose();
    }
}
