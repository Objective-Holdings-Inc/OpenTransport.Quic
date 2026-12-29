// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;

namespace OpenTransport.Benchmarks;

/// <summary>The rows on this library: a connection pair with one echo stream, 100 echo streams and datagrams.</summary>
internal sealed class OpenTransportQuicHarness : IEchoHarness, IDatagramHarness
{
    private readonly QuicLoopback _loopback;
    private readonly QuicConnection _client;
    private readonly QuicConnection _server;
    private readonly List<QuicStream> _clientStreams = [];
    private readonly List<Task> _servers = [];
    private readonly byte[] _send = new byte[Echo.MaxMessage];
    private readonly byte[] _receive = new byte[Echo.MaxMessage];
    private readonly byte[][] _sendMany = new byte[Echo.Streams][];
    private readonly byte[][] _receiveMany = new byte[Echo.Streams][];
    private readonly Stream[] _many = new Stream[Echo.Streams];
    private readonly Task? _datagramServer;

    private OpenTransportQuicHarness(
        QuicLoopback loopback,
        QuicConnection client,
        QuicConnection server,
        bool datagrams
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

        _datagramServer = datagrams ? ServeDatagramsAsync(server) : null;
    }

    /// <summary>Starts the harness; with <paramref name="datagrams"/> off the connections do not receive datagrams, as with <c>System.Net.Quic</c>.</summary>
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The harness owns the loopback and disposes it in DisposeAsync."
    )]
    internal static async Task<OpenTransportQuicHarness> StartAsync(bool datagrams)
    {
        QuicLoopback loopback = await QuicLoopback.StartAsync(
            datagrams: datagrams,
            pairConnections: false
        );
        (QuicConnection client, QuicConnection server) = await ConnectPairAsync(loopback);
        var harness = new OpenTransportQuicHarness(loopback, client, server, datagrams);
        await harness.OpenStreamsAsync();
        if (datagrams)
        {
            await harness.WaitForDatagramSizeAsync();
        }

        return harness;
    }

    public async ValueTask ConnectAsync()
    {
        (QuicConnection client, QuicConnection server) = await ConnectPairAsync(_loopback);
        await client.DisposeAsync();
        await server.DisposeAsync();
    }

    // The same steps as in the System.Net.Quic harness; the listener is started without the pairing of QuicLoopback
    private static async Task<(QuicConnection Client, QuicConnection Server)> ConnectPairAsync(
        QuicLoopback loopback
    )
    {
        ValueTask<QuicConnection> accept = loopback.Listener.AcceptConnectionAsync();
        QuicConnection client = await QuicConnection.ConnectAsync(loopback.ClientOptions());
        return (client, await accept);
    }

    public ValueTask EchoAsync(int size) =>
        Echo.ExchangeAsync(_clientStreams[0], _send, _receive, size);

    public ValueTask EchoManyAsync(int size) =>
        Echo.ExchangeAllAsync(_many, _sendMany, _receiveMany, size);

    public async ValueTask DatagramAsync(int size)
    {
        Watchdog.Begin();
        _client.SendDatagram(_send.AsSpan(0, size));
        await _client
            .ReceiveDatagramAsync(_receive.AsMemory(0, size), CancellationToken.None)
            .ConfigureAwait(false);
        Watchdog.End();
    }

    public async ValueTask DisposeAsync()
    {
        // A one-byte datagram ends the datagram echo; completing the writes of the client streams ends the stream echoes
        if (_datagramServer is not null)
        {
            _client.SendDatagram(_send.AsSpan(0, 1));
        }

        foreach (QuicStream stream in _clientStreams)
        {
            stream.CompleteWrites();
        }

        await Task.WhenAll(_servers).ConfigureAwait(false);
        if (_datagramServer is not null)
        {
            await _datagramServer.ConfigureAwait(false);
        }

        foreach (QuicStream stream in _clientStreams)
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

    // The datagram size a peer may send grows when path MTU discovery finishes
    private async Task WaitForDatagramSizeAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (
            _client.DatagramMaxSendLength < Datagrams.Size
            || _server.DatagramMaxSendLength < Datagrams.Size
        )
        {
            await Task.Delay(10, limit.Token);
        }
    }

    // Echoes every datagram until one of a single byte arrives
    private static async Task ServeDatagramsAsync(QuicConnection connection)
    {
        byte[] buffer = new byte[Datagrams.Size];
        while (true)
        {
            int read = await connection
                .ReceiveDatagramAsync(buffer, CancellationToken.None)
                .ConfigureAwait(false);
            if (read == 1)
            {
                return;
            }

            connection.SendDatagram(buffer.AsSpan(0, read));
        }
    }
}
