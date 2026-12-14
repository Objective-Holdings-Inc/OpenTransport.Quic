// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// A listener, a client connection and the accepted server connection on the loopback interface. The client pins the
/// listener's certificate by thumbprint. Datagram receive is switched per side.
/// </summary>
internal sealed class LoopbackPair : IAsyncDisposable
{
    private static readonly SslApplicationProtocol s_alpn = new("ot-quic-test");

    private readonly X509Certificate2 _certificate;

    private LoopbackPair(
        X509Certificate2 certificate,
        QuicListener listener,
        QuicConnection client,
        QuicConnection server
    )
    {
        _certificate = certificate;
        Listener = listener;
        Client = client;
        Server = server;
    }

    internal QuicListener Listener { get; }

    internal QuicConnection Client { get; }

    internal QuicConnection Server { get; }

    internal static QuicClientConnectionOptions ClientOptions(
        IPEndPoint server,
        RemoteCertificateValidationCallback validation,
        bool datagramReceive
    ) =>
        new()
        {
            DefaultStreamErrorCode = 0,
            DefaultCloseErrorCode = 0,
            DatagramReceiveEnabled = datagramReceive,
            RemoteEndPoint = server,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                ApplicationProtocols = [s_alpn],
                TargetHost = LoopbackCertificate.LoopbackName,
                RemoteCertificateValidationCallback = validation,
            },
        };

    internal static async ValueTask<QuicListener> ListenAsync(
        X509Certificate2 certificate,
        bool datagramReceive,
        CancellationToken cancellationToken,
        int datagramMaxReceiveLength = ushort.MaxValue
    ) =>
        await QuicListener.ListenAsync(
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
                            DatagramReceiveEnabled = datagramReceive,
                            DatagramMaxReceiveLength = datagramMaxReceiveLength,
                            ServerAuthenticationOptions = new SslServerAuthenticationOptions
                            {
                                ApplicationProtocols = [s_alpn],
                                ServerCertificate = certificate,
                            },
                        }
                    ),
            },
            cancellationToken
        );

    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The analyzer does not follow DisposeAsync: the connections and the listener are disposed on the failure path or handed to the pair."
    )]
    internal static async Task<LoopbackPair> CreateAsync(
        bool serverDatagramReceive,
        bool clientDatagramReceive,
        CancellationToken cancellationToken
    )
    {
        X509Certificate2 certificate = LoopbackCertificate.Create();
        QuicListener? listener = null;
        QuicConnection? client = null;
        try
        {
            listener = await ListenAsync(certificate, serverDatagramReceive, cancellationToken);
            ValueTask<QuicConnection> accept = listener.AcceptConnectionAsync(cancellationToken);
            client = await QuicConnection.ConnectAsync(
                ClientOptions(
                    listener.LocalEndPoint,
                    LoopbackCertificate.PinnedTo(LoopbackCertificate.Thumbprint(certificate)),
                    clientDatagramReceive
                ),
                cancellationToken
            );
            QuicConnection server = await accept;
            return new LoopbackPair(certificate, listener, client, server);
        }
        catch
        {
            if (client is not null)
            {
                await client.DisposeAsync();
            }

            if (listener is not null)
            {
                await listener.DisposeAsync();
            }

            certificate.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await Server.DisposeAsync();
        await Listener.DisposeAsync();
        _certificate.Dispose();
    }
}
