// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// Mutual TLS on the QUIC layer with the validation of the platform and no callback (issue #45). A server compares the certificate
/// of a client with a name only when it is a client (a LIFT+ change, docs/design/accepted-differences.md): the certificate of a
/// client carries no name of the server, so upstream reported RemoteCertificateNameMismatch for every one of them on Linux and
/// macOS and refused a certificate of a CA the server trusts. The CA of these tests is made for the run and trusted through the chain
/// policy of the listener (a custom root), not through the store of the machine.
/// </summary>
[NotInParallel]
public sealed class ClientCertificateValidationTests
{
    private const int TimeoutMs = 60_000;
    private static readonly SslApplicationProtocol s_alpn = new("ot-quic-test");
    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(10);

    // A listener that asks for a client certificate and has no validation callback: the validation of the platform, with the CA
    // as the one root it trusts
    private static async ValueTask<QuicListener> ListenAsync(
        X509Certificate2 serverCertificate,
        X509Certificate2 trustedCa,
        CancellationToken cancellationToken
    )
    {
        X509ChainPolicy policy = new()
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            RevocationMode = X509RevocationMode.NoCheck,
        };
        policy.CustomTrustStore.Add(trustedCa);
        return await QuicListener.ListenAsync(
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
                            ServerAuthenticationOptions = new SslServerAuthenticationOptions
                            {
                                ApplicationProtocols = [s_alpn],
                                ServerCertificate = serverCertificate,
                                ClientCertificateRequired = true,
                                CertificateChainPolicy = policy,
                            },
                        }
                    ),
            },
            cancellationToken
        );
    }

    private static QuicClientConnectionOptions ClientOptions(
        QuicListener listener,
        X509Certificate2 serverCertificate,
        X509Certificate2 clientCertificate
    )
    {
        QuicClientConnectionOptions options = LoopbackPair.ClientOptions(
            listener.LocalEndPoint,
            LoopbackCertificate.PinnedTo(LoopbackCertificate.Thumbprint(serverCertificate)),
            datagramReceive: false
        );
        // The client can accept a stream, so waiting for one ends with an exception when the server closes the connection
        options.MaxInboundBidirectionalStreams = 1;
        options.ClientAuthenticationOptions.ClientCertificates = new X509CertificateCollection
        {
            clientCertificate,
        };
        return options;
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ACertificateOfACaTheServerTrustsIsAcceptedWithoutACallback(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 serverCertificate = LoopbackCertificate.Create();
        using X509Certificate2 ca = LoopbackCertificate.CreateAuthority("Test CA");
        using X509Certificate2 clientCertificate = LoopbackCertificate.CreateClientIssuedBy(ca);
        await using QuicListener listener = await ListenAsync(
            serverCertificate,
            ca,
            cancellationToken
        );

        ValueTask<QuicConnection> accepting = listener.AcceptConnectionAsync(cancellationToken);
        await using QuicConnection client = await QuicConnection.ConnectAsync(
            ClientOptions(listener, serverCertificate, clientCertificate),
            cancellationToken
        );
        await using QuicConnection server = await accepting;

        await Assert.That(server.RemoteCertificate).IsNotNull();
        await Assert
            .That(LoopbackCertificate.Thumbprint(server.RemoteCertificate!))
            .IsEquivalentTo(LoopbackCertificate.Thumbprint(clientCertificate));
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ACertificateOfAnotherCaIsRefusedWithoutACallback(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 serverCertificate = LoopbackCertificate.Create();
        using X509Certificate2 trusted = LoopbackCertificate.CreateAuthority("Trusted CA");
        using X509Certificate2 foreign = LoopbackCertificate.CreateAuthority("Foreign CA");
        using X509Certificate2 clientCertificate = LoopbackCertificate.CreateClientIssuedBy(
            foreign
        );
        await using QuicListener listener = await ListenAsync(
            serverCertificate,
            trusted,
            cancellationToken
        );

        Task<QuicConnection> connecting = QuicConnection
            .ConnectAsync(
                ClientOptions(listener, serverCertificate, clientCertificate),
                cancellationToken
            )
            .AsTask();

        // The server refuses the handshake: its accept reports the failure
        await Assert
            .That(async () =>
                await listener
                    .AcceptConnectionAsync(cancellationToken)
                    .AsTask()
                    .WaitAsync(s_wait, cancellationToken)
            )
            .Throws<AuthenticationException>();

        // The client either fails to connect or holds a connection the server has closed: whoever uses it gets an exception
        // (not a timeout of this test)
        Exception? clientFailure = await Assert
            .That(async () =>
            {
                await using QuicConnection client = await connecting.WaitAsync(
                    s_wait,
                    cancellationToken
                );
                await client
                    .AcceptInboundStreamAsync(cancellationToken)
                    .AsTask()
                    .WaitAsync(s_wait, cancellationToken);
            })
            .ThrowsException();
        await Assert.That(clientFailure is AuthenticationException or QuicException).IsTrue();
    }
}
