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

    private readonly X509Certificate2? _ownedCertificate;

    private LoopbackPair(
        X509Certificate2? ownedCertificate,
        QuicListener listener,
        QuicConnection client,
        QuicConnection server
    )
    {
        _ownedCertificate = ownedCertificate;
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
        bool datagramReceive,
        bool? sendBufferingEnabled = true,
        int streamReceiveWindow = QuicDefaults.DefaultStreamMaxData
    ) =>
        new()
        {
            DefaultStreamErrorCode = 0,
            DefaultCloseErrorCode = 0,
            DatagramReceiveEnabled = datagramReceive,
            SendBufferingEnabled = sendBufferingEnabled,
            InitialReceiveWindowSizes = new QuicReceiveWindowSizes
            {
                Connection = QuicDefaults.DefaultConnectionMaxData,
                LocallyInitiatedBidirectionalStream = streamReceiveWindow,
                RemotelyInitiatedBidirectionalStream = streamReceiveWindow,
                UnidirectionalStream = streamReceiveWindow,
            },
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
        int datagramMaxReceiveLength = ushort.MaxValue,
        bool? sendBufferingEnabled = null,
        int streamReceiveWindow = QuicDefaults.DefaultStreamMaxData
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
                            SendBufferingEnabled = sendBufferingEnabled,
                            InitialReceiveWindowSizes = new QuicReceiveWindowSizes
                            {
                                Connection = QuicDefaults.DefaultConnectionMaxData,
                                LocallyInitiatedBidirectionalStream = streamReceiveWindow,
                                RemotelyInitiatedBidirectionalStream = streamReceiveWindow,
                                UnidirectionalStream = streamReceiveWindow,
                            },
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
    internal static Task<LoopbackPair> CreateAsync(
        bool serverDatagramReceive,
        bool clientDatagramReceive,
        CancellationToken cancellationToken,
        bool? serverSendBufferingEnabled = null,
        bool? clientSendBufferingEnabled = true,
        int streamReceiveWindow = QuicDefaults.DefaultStreamMaxData
    ) =>
        CreateAsync(
            LoopbackCertificate.Create(),
            ownCertificate: true,
            serverDatagramReceive,
            clientDatagramReceive,
            serverSendBufferingEnabled,
            clientSendBufferingEnabled,
            streamReceiveWindow,
            cancellationToken
        );

    /// <summary>
    /// Same as <see cref="CreateAsync(bool,bool,CancellationToken,bool?,bool?,int)"/> but reuses
    /// <paramref name="certificate"/> (caller owns disposal) so two pairs can share a thumbprint.
    /// </summary>
    internal static Task<LoopbackPair> CreateAsync(
        X509Certificate2 certificate,
        bool serverDatagramReceive,
        bool clientDatagramReceive,
        CancellationToken cancellationToken,
        bool? serverSendBufferingEnabled = null,
        bool? clientSendBufferingEnabled = true,
        int streamReceiveWindow = QuicDefaults.DefaultStreamMaxData
    ) =>
        CreateAsync(
            certificate,
            ownCertificate: false,
            serverDatagramReceive,
            clientDatagramReceive,
            serverSendBufferingEnabled,
            clientSendBufferingEnabled,
            streamReceiveWindow,
            cancellationToken
        );

    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The analyzer does not follow DisposeAsync: the connections and the listener are disposed on the failure path or handed to the pair."
    )]
    private static async Task<LoopbackPair> CreateAsync(
        X509Certificate2 certificate,
        bool ownCertificate,
        bool serverDatagramReceive,
        bool clientDatagramReceive,
        bool? serverSendBufferingEnabled,
        bool? clientSendBufferingEnabled,
        int streamReceiveWindow,
        CancellationToken cancellationToken
    )
    {
        QuicListener? listener = null;
        QuicConnection? client = null;
        try
        {
            listener = await ListenAsync(
                certificate,
                serverDatagramReceive,
                cancellationToken,
                sendBufferingEnabled: serverSendBufferingEnabled,
                streamReceiveWindow: streamReceiveWindow
            );
            ValueTask<QuicConnection> accept = listener.AcceptConnectionAsync(cancellationToken);
            client = await QuicConnection.ConnectAsync(
                ClientOptions(
                    listener.LocalEndPoint,
                    LoopbackCertificate.PinnedTo(LoopbackCertificate.Thumbprint(certificate)),
                    clientDatagramReceive,
                    clientSendBufferingEnabled,
                    streamReceiveWindow
                ),
                cancellationToken
            );
            QuicConnection server = await accept;
            return new LoopbackPair(ownCertificate ? certificate : null, listener, client, server);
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

            if (ownCertificate)
            {
                certificate.Dispose();
            }

            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await Server.DisposeAsync();
        await Listener.DisposeAsync();
        _ownedCertificate?.Dispose();
    }
}
