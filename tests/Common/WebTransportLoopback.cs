// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.WebTransport;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// A WebTransport listener on the loopback interface with a self-signed certificate that clients trust by its hash, and
/// connected sessions on it. The benchmarks and the allocation tests use it, so both measure the same setup.
/// </summary>
internal sealed class WebTransportLoopback : IAsyncDisposable
{
    private readonly X509Certificate2 _certificate;
    private readonly IReadOnlyList<WebTransportDraft>? _drafts;
    private readonly int _maxStreams;

    private WebTransportLoopback(
        WebTransportListener listener,
        X509Certificate2 certificate,
        IReadOnlyList<WebTransportDraft>? drafts,
        int maxStreams
    )
    {
        Listener = listener;
        _certificate = certificate;
        _drafts = drafts;
        _maxStreams = maxStreams;
    }

    public WebTransportListener Listener { get; }

    /// <summary>
    /// Starts a listener; <paramref name="drafts"/> null keeps the default draft list of listener and clients, and
    /// <paramref name="maxStreams"/> is the number of streams a peer may open on one connection and in one session.
    /// </summary>
    public static async Task<WebTransportLoopback> StartAsync(
        IReadOnlyList<WebTransportDraft>? drafts = null,
        int maxStreams = 128,
        CancellationToken cancellationToken = default
    )
    {
        X509Certificate2 certificate = LoopbackCertificate.Create();
        var options = new WebTransportListenerOptions
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
            ServerCertificate = certificate,
            MaxIncomingStreams = maxStreams,
            MaxStreamsPerSession = maxStreams,
        };
        if (drafts is not null)
        {
            options.Drafts = drafts;
        }

        WebTransportListener listener = await WebTransportListener.ListenAsync(
            options,
            cancellationToken
        );
        return new WebTransportLoopback(listener, certificate, drafts, maxStreams);
    }

    /// <summary>Opens a session to the listener and accepts it: the two ends of one session on a new connection.</summary>
    public async Task<(WebTransportSession Client, WebTransportSession Server)> ConnectAsync(
        CancellationToken cancellationToken = default
    )
    {
        var options = new WebTransportClientOptions
        {
            MaxIncomingStreams = _maxStreams,
            MaxStreamsPerSession = _maxStreams,
        };
        options.ServerCertificateHashes.Add(SHA256.HashData(_certificate.RawData));
        if (_drafts is not null)
        {
            options.Drafts = _drafts;
        }

        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(
                new Uri($"https://{IPAddress.Loopback}:{Listener.LocalEndPoint.Port}/loopback"),
                options,
                cancellationToken
            )
            .AsTask();
        WebTransportSessionRequest request = await Listener.AcceptAsync(cancellationToken);
        WebTransportSession server = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        return (await connecting, server);
    }

    public async ValueTask DisposeAsync()
    {
        await Listener.DisposeAsync();
        _certificate.Dispose();
    }
}
