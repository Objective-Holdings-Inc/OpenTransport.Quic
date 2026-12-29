// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// A QUIC listener of this library on the loopback interface with a pinned self-signed certificate, and connected pairs on it.
/// The benchmarks and the allocation tests use it, so both measure the same setup.
/// </summary>
internal sealed class QuicLoopback : IAsyncDisposable
{
    internal static readonly SslApplicationProtocol Alpn = new("ot-loopback");
    private readonly X509Certificate2 _certificate;
    private readonly bool _datagrams;

    // By the pairing key of the client, which is its port, the server end of its latest handshake (null: not paired)
    private readonly ConcurrentDictionary<int, ServerEnd>? _ends;

    // The server connections that were accepted and not handed to a caller: of a direct client, or of a connect that failed
    private readonly ConcurrentDictionary<QuicConnection, bool> _kept = new();
    private readonly Func<QuicConnection, ValueTask>? _beforeHandOver;
    private readonly Func<IPEndPoint, int> _pairingKey;
    private readonly AcceptPump _pump;

    private QuicLoopback(
        QuicListener listener,
        X509Certificate2 certificate,
        bool datagrams,
        ConcurrentDictionary<int, ServerEnd>? ends,
        Func<QuicConnection, ValueTask>? beforeHandOver,
        Func<IPEndPoint, int> pairingKey
    )
    {
        Listener = listener;
        _certificate = certificate;
        _datagrams = datagrams;
        _ends = ends;
        _beforeHandOver = beforeHandOver;
        _pairingKey = pairingKey;
        _pump = new AcceptPump(AcceptOneAsync);
    }

    public QuicListener Listener { get; }

    /// <summary>
    /// Starts a listener whose connections allow this many inbound bidirectional streams, and receive datagrams when
    /// <paramref name="datagrams"/> is set (a benchmark of the stream path leaves it off, as <c>System.Net.Quic</c> has no such option).
    /// Without <paramref name="pairConnections"/> the listener does nothing for <see cref="ConnectAsync"/>, which then cannot be
    /// used: a benchmark of the handshake connects and accepts itself.
    /// </summary>
    /// <param name="maxInboundStreams">The bidirectional streams a client may open.</param>
    /// <param name="datagrams">Whether both ends receive datagrams.</param>
    /// <param name="listenBacklog">The listen backlog, 0 for the default.</param>
    /// <param name="beforeConnectionOptions">Awaited in every handshake, by a test that holds or fails one.</param>
    /// <param name="beforeHandOver">Awaited with every accepted connection before its caller gets it, by a test.</param>
    /// <param name="pairConnections">Whether <see cref="ConnectAsync"/> can be used.</param>
    /// <param name="pairingKey">
    /// What tells the client of a handshake from others, its port unless a test gives several clients one key.
    /// </param>
    /// <param name="cancellationToken">Cancels the start.</param>
    public static async Task<QuicLoopback> StartAsync(
        int maxInboundStreams = 256,
        bool datagrams = true,
        int listenBacklog = 0,
        Func<ValueTask>? beforeConnectionOptions = null,
        Func<QuicConnection, ValueTask>? beforeHandOver = null,
        bool pairConnections = true,
        Func<IPEndPoint, int>? pairingKey = null,
        CancellationToken cancellationToken = default
    )
    {
        pairingKey ??= client => client.Port;
        X509Certificate2 certificate = LoopbackCertificate.Create();
        ConcurrentDictionary<int, ServerEnd>? ends = pairConnections ? new() : null;
        QuicListener listener = await QuicListener.ListenAsync(
            new QuicListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ApplicationProtocols = [Alpn],
                ListenBacklog = listenBacklog,
                ConnectionOptionsCallback = async (connection, _, handshake) =>
                {
                    if (ends is not null)
                    {
                        Expect(ends, pairingKey, connection, handshake);
                    }

                    if (beforeConnectionOptions is not null)
                    {
                        await beforeConnectionOptions();
                    }

                    return new QuicServerConnectionOptions
                    {
                        DefaultStreamErrorCode = 0,
                        DefaultCloseErrorCode = 0,
                        DatagramReceiveEnabled = datagrams,
                        MaxInboundBidirectionalStreams = maxInboundStreams,
                        ServerAuthenticationOptions = new SslServerAuthenticationOptions
                        {
                            ApplicationProtocols = [Alpn],
                            ServerCertificate = certificate,
                        },
                    };
                },
            },
            cancellationToken
        );
        return new QuicLoopback(listener, certificate, datagrams, ends, beforeHandOver, pairingKey);
    }

    /// <summary>
    /// Connects a client to the listener and accepts the connection: the two ends of one connection, also when calls overlap. A
    /// caller gets the failure of its own handshake only.
    /// </summary>
    public async Task<(QuicConnection Client, QuicConnection Server)> ConnectAsync(
        CancellationToken cancellationToken = default
    )
    {
        ConcurrentDictionary<int, ServerEnd> ends =
            _ends ?? throw new InvalidOperationException("Connections are not paired.");
        // Connect first, accept after: the listener queues the connection until it is accepted, so a refused connect leaves no
        // accept waiting.
        QuicConnection client = await QuicConnection.ConnectAsync(
            ClientOptions(),
            cancellationToken
        );
        ServerEnd? end = null;
        bool paired = false;
        try
        {
            // The handshake of this client ran the options callback before the client was connected
            end = ends[_pairingKey(client.LocalEndPoint)];
            Task loop = _pump.Join();
            try
            {
                Task first = await Task.WhenAny(end.Arrived.Task, loop)
                    .WaitAsync(cancellationToken);
                await first;
                QuicConnection server = await end.Arrived.Task;
                _kept.TryRemove(server, out _);
                paired = true;
                return (client, server);
            }
            finally
            {
                // Given up: what has arrived is disposed here, what arrives later by the loop
                if (
                    !paired
                    && !end.Arrived.TrySetCanceled(CancellationToken.None)
                    && end.Arrived.Task.IsCompletedSuccessfully
                )
                {
                    await DiscardAsync(await end.Arrived.Task);
                }

                await _pump.LeaveAsync();
            }
        }
        finally
        {
            if (!paired)
            {
                await client.DisposeAsync();
            }
        }
    }

    // Runs in the options callback of every handshake, so also for direct clients. A later handshake with the same key
    // replaces the entry. The token is canceled when the handshake fails, and never after one that succeeded
    // (docs/design/accepted-differences.md).
    private static void Expect(
        ConcurrentDictionary<int, ServerEnd> ends,
        Func<IPEndPoint, int> pairingKey,
        QuicConnection connection,
        CancellationToken handshake
    )
    {
        var end = new ServerEnd(connection);
        int port = connection.RemoteEndPoint.Port;
        ends[pairingKey(connection.RemoteEndPoint)] = end;
        handshake.UnsafeRegister(
            _ =>
                end.Arrived.TrySetException(
                    new QuicException(
                        QuicError.InternalError,
                        null,
                        $"The server's handshake with the client on port {port} failed."
                    )
                ),
            null
        );
    }

    // Accepts one connection, of any caller, and hands it to the entry of its handshake
    private async Task AcceptOneAsync(CancellationToken stop)
    {
        Task<QuicConnection> accept = Listener.AcceptConnectionAsync(stop).AsTask();
        await ((Task)accept).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (!accept.IsCompletedSuccessfully)
        {
            stop.ThrowIfCancellationRequested();
            if (accept.Exception?.InnerException is ObjectDisposedException)
            {
                await accept;
            }

            // A handshake that failed: its caller learns that from its connect or from its token
            return;
        }

        QuicConnection connection = await accept;
        _kept[connection] = true;
        if (_beforeHandOver is not null)
        {
            await _beforeHandOver(connection);
        }

        // Not the connection of the entry: a later handshake with the key replaced it. A port is used again only when the client
        // that had it is gone.
        if (
            !_ends!.TryGetValue(_pairingKey(connection.RemoteEndPoint), out ServerEnd? end)
            || end.Connection != connection
            || !end.Arrived.TrySetResult(connection)
        )
        {
            await DiscardAsync(connection);
        }
    }

    private async ValueTask DiscardAsync(QuicConnection connection)
    {
        _kept.TryRemove(connection, out _);
        await connection.DisposeAsync();
    }

    /// <summary>The options of a client of the listener.</summary>
    public QuicClientConnectionOptions ClientOptions() =>
        new()
        {
            DefaultStreamErrorCode = 0,
            DefaultCloseErrorCode = 0,
            DatagramReceiveEnabled = _datagrams,
            RemoteEndPoint = Listener.LocalEndPoint,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                ApplicationProtocols = [Alpn],
                TargetHost = LoopbackCertificate.LoopbackName,
                RemoteCertificateValidationCallback = LoopbackCertificate.PinnedTo(
                    LoopbackCertificate.Thumbprint(_certificate)
                ),
            },
        };

    public async ValueTask DisposeAsync()
    {
        await Listener.DisposeAsync();
        foreach (QuicConnection connection in _kept.Keys)
        {
            await DiscardAsync(connection);
        }

        _certificate.Dispose();
    }

    private sealed class ServerEnd(QuicConnection connection)
    {
        public QuicConnection Connection { get; } = connection;

        public TaskCompletionSource<QuicConnection> Arrived { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
