// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic.Tests;
using OpenTransport.WebTransport;

namespace OpenTransport.Benchmarks;

/// <summary>
/// The rows on the WebTransport layer: the same stream work as <see cref="OpenTransportQuicHarness"/> on the streams of one
/// session, and datagrams of the session. A connection of this layer carries one session, so <see cref="ConnectAsync"/> measures
/// the session on a new connection.
/// </summary>
internal sealed class WebTransportHarness : IEchoHarness, IDatagramHarness
{
    private readonly WebTransportLoopback _loopback;
    private readonly WebTransportSession _client;
    private readonly WebTransportSession _server;
    private readonly List<WebTransportStream> _clientStreams = [];
    private readonly List<Task> _servers = [];
    private readonly byte[] _send = new byte[Echo.MaxMessage];
    private readonly byte[] _receive = new byte[Echo.MaxMessage];
    private readonly byte[][] _sendMany = new byte[Echo.Streams][];
    private readonly byte[][] _receiveMany = new byte[Echo.Streams][];
    private readonly Stream[] _many = new Stream[Echo.Streams];
    private readonly Task _datagramServer;

    private WebTransportHarness(
        WebTransportLoopback loopback,
        WebTransportSession client,
        WebTransportSession server
    )
    {
        _loopback = loopback;
        _client = client;
        _server = server;
        for (int i = 0; i < Echo.Streams; i++)
        {
            _sendMany[i] = new byte[Echo.MaxMessage];
            _receiveMany[i] = new byte[Echo.MaxMessage];
        }

        _datagramServer = ServeDatagramsAsync(server);
    }

    internal static async Task<WebTransportHarness> StartAsync()
    {
        WebTransportLoopback loopback = await WebTransportLoopback.StartAsync();
        (WebTransportSession client, WebTransportSession server) = await loopback.ConnectAsync();
        var harness = new WebTransportHarness(loopback, client, server);
        await harness.OpenStreamsAsync();
        await harness.WaitForDatagramSizeAsync();
        return harness;
    }

    public async ValueTask ConnectAsync()
    {
        (WebTransportSession client, WebTransportSession server) = await _loopback.ConnectAsync();
        await client.DisposeAsync();
        await server.DisposeAsync();
    }

    public ValueTask EchoAsync(int size) =>
        Echo.ExchangeAsync(_clientStreams[0], _send, _receive, size);

    public ValueTask EchoManyAsync(int size) =>
        Echo.ExchangeAllAsync(_many, _sendMany, _receiveMany, size);

    public async ValueTask DatagramAsync(int size)
    {
        Watchdog.Begin();
        _client.SendDatagram(_send.AsSpan(0, size));
        await _client.ReceiveDatagramAsync(CancellationToken.None).ConfigureAwait(false);
        Watchdog.End();
    }

    public async ValueTask DisposeAsync()
    {
        // A one-byte datagram ends the datagram echo; completing the writes of the client streams ends the stream echoes
        _client.SendDatagram(_send.AsSpan(0, 1));
        foreach (WebTransportStream stream in _clientStreams)
        {
            stream.CompleteWrites();
        }

        await Task.WhenAll(_servers).ConfigureAwait(false);
        await _datagramServer.ConfigureAwait(false);
        foreach (WebTransportStream stream in _clientStreams)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }

        await _client.DisposeAsync().ConfigureAwait(false);
        await _server.DisposeAsync().ConfigureAwait(false);
        await _loopback.DisposeAsync().ConfigureAwait(false);
    }

    // The first stream, then the 100 of the concurrent rows: a stream is known to its peer when the first byte arrives, so each
    // one carries one byte that the echo returns
    private async Task OpenStreamsAsync()
    {
        for (int i = 0; i <= Echo.Streams; i++)
        {
            WebTransportStream stream = await _client.OpenBidirectionalStreamAsync();
            _clientStreams.Add(stream);
            await stream.WriteAsync(_send.AsMemory(0, 1));
            WebTransportStream accepted = await _server.AcceptStreamAsync();
            _servers.Add(ServeAndDisposeAsync(accepted));
            await stream.ReadExactlyAsync(_receive.AsMemory(0, 1));
            if (i > 0)
            {
                _many[i - 1] = stream;
            }
        }
    }

    private static async Task ServeAndDisposeAsync(WebTransportStream stream)
    {
        await using (stream.ConfigureAwait(false))
        {
            await Echo.ServeAsync(stream).ConfigureAwait(false);
        }
    }

    // The datagram size a peer may send grows when path MTU discovery finishes
    private async Task WaitForDatagramSizeAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (_client.MaxDatagramSize < Datagrams.Size || _server.MaxDatagramSize < Datagrams.Size)
        {
            await Task.Delay(10, limit.Token);
        }
    }

    // Echoes every datagram until one of a single byte arrives
    private static async Task ServeDatagramsAsync(WebTransportSession session)
    {
        while (true)
        {
            ReadOnlyMemory<byte> datagram = await session
                .ReceiveDatagramAsync(CancellationToken.None)
                .ConfigureAwait(false);
            if (datagram.Length == 1)
            {
                return;
            }

            session.SendDatagram(datagram.Span);
        }
    }
}
