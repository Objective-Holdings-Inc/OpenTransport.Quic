// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// Real connections over loopback against the msquic library of the host. The server certificate is created at run
/// time and pinned by SHA-256 thumbprint in the validation callback; validation is never turned off.
/// </summary>
[NotInParallel]
public sealed class ConnectionTests
{
    private const int TIMEOUT_MS = 60_000;
    private static readonly SslApplicationProtocol s_alpn = new("ot-quic-test");

    [Test]
    public async Task MsQuicIsLoadedOnThisHost()
    {
        await Assert.That(QuicConnection.IsSupported).IsTrue();
        await Assert.That(QuicListener.IsSupported).IsTrue();
    }

    // Security review D1, m1: upstream turns key logging on by default in a Debug build, so SSLKEYLOGFILE alone made the
    // library write the traffic secrets of every connection. The tests run in the configuration the developer builds.
    [Test]
    public async Task TlsSecretLoggingIsOffByDefaultInEveryConfiguration()
    {
        await Assert.That(LocalAppContextSwitches.EnableSslKeyLogging).IsFalse();
        await Assert.That(SslKeyLogger.IsEnabled).IsFalse();
    }

    [Test]
    [Timeout(TIMEOUT_MS)]
    [SuppressMessage(
        "Security",
        "CA5398:Avoid hardcoded SslProtocols values",
        Justification = "QUIC negotiates TLS 1.3 only; the test asserts exactly that."
    )]
    public async Task BidirectionalStreamEchoesOverLoopback(CancellationToken cancellationToken)
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using QuicListener listener = await ListenAsync(certificate, cancellationToken);

        ValueTask<QuicConnection> accept = listener.AcceptConnectionAsync(cancellationToken);
        await using QuicConnection client = await QuicConnection.ConnectAsync(
            ClientOptions(
                listener.LocalEndPoint,
                LoopbackCertificate.PinnedTo(LoopbackCertificate.Thumbprint(certificate))
            ),
            cancellationToken
        );
        await using QuicConnection server = await accept;

        await Assert.That(client.NegotiatedApplicationProtocol).IsEqualTo(s_alpn);
        await Assert.That(server.NegotiatedApplicationProtocol).IsEqualTo(s_alpn);
        await Assert.That(client.SslProtocol).IsEqualTo(SslProtocols.Tls13);
        await Assert.That(client.TargetHostName).IsEqualTo(LoopbackCertificate.LoopbackName);
        await Assert.That(client.RemoteEndPoint).IsEqualTo(listener.LocalEndPoint);
        await Assert.That(server.RemoteEndPoint).IsEqualTo(client.LocalEndPoint);
        await Assert.That(client.RemoteCertificate).IsNotNull();
        await Assert
            .That(LoopbackCertificate.Thumbprint(client.RemoteCertificate!))
            .IsEquivalentTo(LoopbackCertificate.Thumbprint(certificate));

        // 300 KB crosses several flow-control updates and packets in each direction.
        byte[] payload = new byte[300 * 1024];
        RandomNumberGenerator.Fill(payload);

        await using QuicStream clientStream = await client.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );
        Task echo = EchoAsync(server, cancellationToken);
        await clientStream.WriteAsync(payload, completeWrites: true, cancellationToken);

        byte[] received = new byte[payload.Length];
        await clientStream.ReadExactlyAsync(received, cancellationToken);
        await Assert.That(received).IsEquivalentTo(payload);
        await Assert
            .That(await clientStream.ReadAsync(new byte[1], cancellationToken))
            .IsEqualTo(0);
        await echo;
    }

    [Test]
    [Timeout(TIMEOUT_MS)]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TheServedCertificateNamesTheTargetHost(
        bool forTheTarget,
        CancellationToken cancellationToken
    )
    {
        // Issue OpenTransport.Quic-archive#34: the pin of the first-party tests ignores the name check, so no handshake proved that the certificate names
        // the host the client connects to. The validation of the library reports a name mismatch on its own; a certificate for
        // another name is the control.
        using X509Certificate2 certificate = forTheTarget
            ? LoopbackCertificate.Create()
            : LoopbackCertificate.Create(["other.example"], TimeSpan.FromDays(1));
        await using QuicListener listener = await ListenAsync(certificate, cancellationToken);
        ValueTask<QuicConnection> accept = listener.AcceptConnectionAsync(cancellationToken);

        SslPolicyErrors? seen = null;
        RemoteCertificateValidationCallback pinned = LoopbackCertificate.PinnedTo(
            LoopbackCertificate.Thumbprint(certificate)
        );
        await using QuicConnection client = await QuicConnection.ConnectAsync(
            ClientOptions(
                listener.LocalEndPoint,
                (sender, certificateSeen, chain, errors) =>
                {
                    seen = errors;
                    return pinned(sender, certificateSeen, chain, errors);
                }
            ),
            cancellationToken
        );
        await using QuicConnection server = await accept;

        await Assert.That(seen).IsNotNull();
        await Assert
            .That(seen!.Value.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
            .IsEqualTo(!forTheTarget);
    }

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task ClientWithTheWrongPinnedThumbprintFailsToConnect(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using QuicListener listener = await ListenAsync(certificate, cancellationToken);
        ValueTask<QuicConnection> accept = listener.AcceptConnectionAsync(cancellationToken);

        byte[]? presentedThumbprint = null;
        RemoteCertificateValidationCallback pinned = LoopbackCertificate.PinnedTo(new byte[32]);
        QuicClientConnectionOptions options = ClientOptions(
            listener.LocalEndPoint,
            (sender, certificateSeen, chain, errors) =>
            {
                presentedThumbprint = certificateSeen is null
                    ? null
                    : LoopbackCertificate.Thumbprint(certificateSeen);
                return pinned(sender, certificateSeen, chain, errors);
            }
        );

        AuthenticationException? failure = null;
        try
        {
            await using QuicConnection connected = await QuicConnection.ConnectAsync(
                options,
                cancellationToken
            );
        }
        catch (AuthenticationException ex)
        {
            failure = ex;
        }

        await Assert.That(failure).IsNotNull();

        // The callback saw the server's real certificate and rejected it because of the pin, not for another reason.
        await Assert.That(presentedThumbprint).IsNotNull();
        await Assert
            .That(presentedThumbprint!)
            .IsEquivalentTo(LoopbackCertificate.Thumbprint(certificate));

        // The server never hands out a connection whose handshake failed: the failure surfaces from accept.
        Exception? serverFailure = null;
        try
        {
            await using QuicConnection accepted = await accept;
        }
        catch (Exception ex) when (ex is QuicException or AuthenticationException)
        {
            // msquic reports the client's TLS alert (user_canceled) as an authentication failure.
            serverFailure = ex;
        }

        await Assert.That(serverFailure).IsNotNull();
    }

    private static async Task EchoAsync(QuicConnection server, CancellationToken cancellationToken)
    {
        await using QuicStream stream = await server.AcceptInboundStreamAsync(cancellationToken);
        byte[] buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        stream.CompleteWrites();
    }

    private static async ValueTask<QuicListener> ListenAsync(
        X509Certificate2 certificate,
        CancellationToken cancellationToken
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

    private static QuicClientConnectionOptions ClientOptions(
        IPEndPoint server,
        RemoteCertificateValidationCallback validation
    ) =>
        new()
        {
            DefaultStreamErrorCode = 0,
            DefaultCloseErrorCode = 0,
            RemoteEndPoint = server,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                ApplicationProtocols = [s_alpn],
                TargetHost = LoopbackCertificate.LoopbackName,
                RemoteCertificateValidationCallback = validation,
            },
        };
}
