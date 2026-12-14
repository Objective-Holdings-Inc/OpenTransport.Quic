// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Quic;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic.Tests;

namespace OpenTransport.Benchmarks;

/// <summary>
/// The same rows on <c>System.Net.Quic</c> of the SDK, with the same options and the same stream work as
/// <see cref="OpenTransportQuicHarness"/>. It has no datagrams.
/// </summary>
internal sealed class SystemNetQuicHarness : IEchoHarness
{
    private static readonly SslApplicationProtocol s_alpn = new("ot-loopback");

    private readonly X509Certificate2 _certificate;
    private readonly QuicListener _listener;
    private readonly QuicConnection _client;
    private readonly QuicConnection _server;
    private readonly List<QuicStream> _clientStreams = [];
    private readonly List<Task> _servers = [];
    private readonly byte[] _send = new byte[Echo.MaxMessage];
    private readonly byte[] _receive = new byte[Echo.MaxMessage];
    private readonly byte[][] _sendMany = new byte[Echo.Streams][];
    private readonly byte[][] _receiveMany = new byte[Echo.Streams][];
    private readonly Stream[] _many = new Stream[Echo.Streams];

    private SystemNetQuicHarness(
        X509Certificate2 certificate,
        QuicListener listener,
        QuicConnection client,
        QuicConnection server
    )
    {
        _certificate = certificate;
        _listener = listener;
        _client = client;
        _server = server;
        for (int i = 0; i < Echo.Streams; i++)
        {
            _sendMany[i] = new byte[Echo.MaxMessage];
            _receiveMany[i] = new byte[Echo.MaxMessage];
        }
    }

    internal static async Task<SystemNetQuicHarness> StartAsync()
    {
        X509Certificate2 certificate = LoopbackCertificate.Create();
        QuicListener listener = await QuicListener.ListenAsync(
            new QuicListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ApplicationProtocols = [s_alpn],
                ConnectionOptionsCallback = (_, _, _) =>
                    ValueTask.FromResult(
                        new QuicServerConnectionOptions
                        {
                            DefaultStreamErrorCode = 0,
                            DefaultCloseErrorCode = 0,
                            MaxInboundBidirectionalStreams = 256,
                            ServerAuthenticationOptions = new SslServerAuthenticationOptions
                            {
                                ApplicationProtocols = [s_alpn],
                                ServerCertificate = certificate,
                            },
                        }
                    ),
            }
        );
        (QuicConnection client, QuicConnection server) = await ConnectPairAsync(
            certificate,
            listener
        );
        var harness = new SystemNetQuicHarness(certificate, listener, client, server);
        await harness.OpenStreamsAsync();
        return harness;
    }

    public async ValueTask ConnectAsync()
    {
        (QuicConnection client, QuicConnection server) = await ConnectPairAsync(
            _certificate,
            _listener
        );
        await client.DisposeAsync();
        await server.DisposeAsync();
    }

    public ValueTask EchoAsync(int size) =>
        Echo.ExchangeAsync(_clientStreams[0], _send, _receive, size);

    public ValueTask EchoManyAsync(int size) =>
        Echo.ExchangeAllAsync(_many, _sendMany, _receiveMany, size);

    public async ValueTask DisposeAsync()
    {
        // Completing the writes of the client streams ends the stream echoes
        foreach (QuicStream stream in _clientStreams)
        {
            stream.CompleteWrites();
        }

        await Task.WhenAll(_servers).ConfigureAwait(false);
        foreach (QuicStream stream in _clientStreams)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }

        await _client.DisposeAsync().ConfigureAwait(false);
        await _server.DisposeAsync().ConfigureAwait(false);
        await _listener.DisposeAsync().ConfigureAwait(false);
        _certificate.Dispose();
    }

    private static async Task<(QuicConnection Client, QuicConnection Server)> ConnectPairAsync(
        X509Certificate2 certificate,
        QuicListener listener
    )
    {
        ValueTask<QuicConnection> accept = listener.AcceptConnectionAsync();
        QuicConnection client = await QuicConnection.ConnectAsync(
            new QuicClientConnectionOptions
            {
                DefaultStreamErrorCode = 0,
                DefaultCloseErrorCode = 0,
                RemoteEndPoint = listener.LocalEndPoint,
                ClientAuthenticationOptions = new SslClientAuthenticationOptions
                {
                    ApplicationProtocols = [s_alpn],
                    TargetHost = LoopbackCertificate.LoopbackName,
                    RemoteCertificateValidationCallback = LoopbackCertificate.PinnedTo(
                        LoopbackCertificate.Thumbprint(certificate)
                    ),
                },
            }
        );
        return (client, await accept);
    }

    // The first stream, then the 100 of the concurrent rows: a stream is known to its peer when the first byte arrives, so each
    // one carries one byte that the echo returns
    private async Task OpenStreamsAsync()
    {
        for (int i = 0; i <= Echo.Streams; i++)
        {
            QuicStream stream = await _client.OpenOutboundStreamAsync(QuicStreamType.Bidirectional);
            _clientStreams.Add(stream);
            await stream.WriteAsync(_send.AsMemory(0, 1));
            QuicStream accepted = await _server.AcceptInboundStreamAsync();
            _servers.Add(ServeAndDisposeAsync(accepted));
            await stream.ReadExactlyAsync(_receive.AsMemory(0, 1));
            if (i > 0)
            {
                _many[i - 1] = stream;
            }
        }
    }

    private static async Task ServeAndDisposeAsync(QuicStream stream)
    {
        await using (stream.ConfigureAwait(false))
        {
            await Echo.ServeAsync(stream).ConfigureAwait(false);
        }
    }
}
