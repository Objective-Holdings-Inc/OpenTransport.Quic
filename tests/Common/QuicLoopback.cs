using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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

    // The server end of each handshake, by the port of its client, and what the listener reported for failed handshakes
    private readonly ConcurrentDictionary<int, TaskCompletionSource<QuicConnection>> _servers;
    private readonly ConcurrentQueue<Exception> _failures = new();

    private QuicLoopback(
        QuicListener listener,
        X509Certificate2 certificate,
        bool datagrams,
        ConcurrentDictionary<int, TaskCompletionSource<QuicConnection>> servers
    )
    {
        Listener = listener;
        _servers = servers;
        _certificate = certificate;
        _datagrams = datagrams;
    }

    public QuicListener Listener { get; }

    /// <summary>
    /// Starts a listener whose connections allow this many inbound bidirectional streams, and receive datagrams when
    /// <paramref name="datagrams"/> is set (a benchmark of the stream path leaves it off, as <c>System.Net.Quic</c> has no such option).
    /// </summary>
    public static async Task<QuicLoopback> StartAsync(
        int maxInboundStreams = 256,
        bool datagrams = true,
        int listenBacklog = 0,
        Func<ValueTask>? beforeConnectionOptions = null,
        CancellationToken cancellationToken = default
    )
    {
        X509Certificate2 certificate = LoopbackCertificate.Create();
        ConcurrentDictionary<int, TaskCompletionSource<QuicConnection>> servers = new();
        QuicListener listener = await QuicListener.ListenAsync(
            new QuicListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ApplicationProtocols = [Alpn],
                ListenBacklog = listenBacklog,
                ConnectionOptionsCallback = async (connection, _, handshake) =>
                {
                    // The token is canceled when the handshake fails, and never after one that succeeded
                    // (docs/design/accepted-differences.md). A later handshake from the same port replaces the entry.
                    var server = NewServer();
                    int port = connection.RemoteEndPoint.Port;
                    servers[port] = server;
                    handshake.UnsafeRegister(
                        _ =>
                            server.TrySetException(
                                new QuicException(
                                    QuicError.InternalError,
                                    null,
                                    $"The server's handshake with the client on port {port} failed."
                                )
                            ),
                        null
                    );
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
        return new QuicLoopback(listener, certificate, datagrams, servers);
    }

    /// <summary>
    /// Connects a client to the listener and accepts the connection: the two ends of one connection, also when calls overlap. A
    /// caller gets the failure of its own handshake only.
    /// </summary>
    public async Task<(QuicConnection Client, QuicConnection Server)> ConnectAsync(
        CancellationToken cancellationToken = default
    )
    {
        // Connect first, accept after: the listener queues the connection until it is accepted, so a refused connect leaves no
        // accept waiting.
        QuicConnection client = await QuicConnection.ConnectAsync(
            ClientOptions(),
            cancellationToken
        );
        int port = client.LocalEndPoint.Port;
        TaskCompletionSource<QuicConnection> server = _servers.GetOrAdd(port, _ => NewServer());
        bool paired = false;
        try
        {
            await AcceptUntilAsync(server.Task, cancellationToken);
            QuicConnection accepted = await server.Task;
            paired = true;
            return (client, accepted);
        }
        catch (QuicException failure) when (server.Task.IsFaulted && !_failures.IsEmpty)
        {
            throw new QuicException(
                failure.QuicError,
                null,
                $"{failure.Message} The listener reported: {string.Join(" | ", _failures)}"
            );
        }
        finally
        {
            _servers.TryRemove(KeyValuePair.Create(port, server));
            if (!paired)
            {
                await client.DisposeAsync();
            }
        }
    }

    private static TaskCompletionSource<QuicConnection> NewServer() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Accepts connections, of this or other callers, until the server end of this one is there. The accept is canceled then,
    // so none is left waiting.
    private async Task AcceptUntilAsync(
        Task<QuicConnection> own,
        CancellationToken cancellationToken
    )
    {
        using var served = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        while (!own.IsCompleted)
        {
            Task<QuicConnection> accept = Listener.AcceptConnectionAsync(served.Token).AsTask();
            if (await Task.WhenAny(accept, own) == own)
            {
                await served.CancelAsync();
            }

            await ((Task)accept).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (accept.IsCompletedSuccessfully)
            {
                QuicConnection connection = await accept;
                if (
                    !_servers
                        .GetOrAdd(connection.RemoteEndPoint.Port, _ => NewServer())
                        .TrySetResult(connection)
                )
                {
                    await connection.DisposeAsync();
                }
            }
            else if (accept.Exception?.InnerException is { } failure)
            {
                if (failure is ObjectDisposedException)
                {
                    await accept;
                }

                // The listener does not say whose handshake this was; the one that failed knows it from its token
                _failures.Enqueue(failure);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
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
        _certificate.Dispose();
    }
}
