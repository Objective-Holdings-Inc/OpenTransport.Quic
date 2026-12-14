// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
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

    private QuicLoopback(QuicListener listener, X509Certificate2 certificate, bool datagrams)
    {
        Listener = listener;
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
        CancellationToken cancellationToken = default
    )
    {
        X509Certificate2 certificate = LoopbackCertificate.Create();
        QuicListener listener = await QuicListener.ListenAsync(
            new QuicListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ApplicationProtocols = [Alpn],
                ConnectionOptionsCallback = (_, _, _) =>
                    ValueTask.FromResult(
                        new QuicServerConnectionOptions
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
                        }
                    ),
            },
            cancellationToken
        );
        return new QuicLoopback(listener, certificate, datagrams);
    }

    /// <summary>Connects a client to the listener and accepts the connection: the two ends of one connection.</summary>
    public async Task<(QuicConnection Client, QuicConnection Server)> ConnectAsync(
        CancellationToken cancellationToken = default
    )
    {
        ValueTask<QuicConnection> accept = Listener.AcceptConnectionAsync(cancellationToken);
        QuicConnection client = await QuicConnection.ConnectAsync(
            new QuicClientConnectionOptions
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
            },
            cancellationToken
        );
        return (client, await accept);
    }

    public async ValueTask DisposeAsync()
    {
        await Listener.DisposeAsync();
        _certificate.Dispose();
    }
}
