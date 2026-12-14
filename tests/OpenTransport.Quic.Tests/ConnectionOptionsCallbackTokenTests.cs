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
/// The token <see cref="QuicListenerOptions.ConnectionOptionsCallback"/> receives is cancelled when the handshake of that
/// connection fails, also after the callback has returned, and is not cancelled when the handshake succeeds. A caller can count
/// the handshakes in progress with it (the WebTransport listener does, issue OpenTransport.Quic-archive#3). Upstream disposes the linked source before
/// the failure is handled, so a peer that ends a handshake left the token uncancelled (docs/design/accepted-differences.md).
/// </summary>
[NotInParallel]
public sealed class ConnectionOptionsCallbackTokenTests
{
    private const int TimeoutMs = 60_000;
    private static readonly SslApplicationProtocol s_alpn = new("ot-quic-test");
    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(10);

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheTokenIsCancelledWhenThePeerEndsTheHandshake(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using QuicListener listener = await ListenAsync(
            certificate,
            token => token.Register(() => cancelled.TrySetResult()),
            cancellationToken
        );

        await Assert
            .That(async () =>
            {
                await using QuicConnection client = await QuicConnection.ConnectAsync(
                    LoopbackPair.ClientOptions(
                        listener.LocalEndPoint,
                        LoopbackCertificate.PinnedTo(new byte[32]),
                        datagramReceive: false
                    ),
                    cancellationToken
                );
            })
            .Throws<AuthenticationException>();

        await cancelled.Task.WaitAsync(s_wait, cancellationToken);
        await Assert
            .That(async () => await listener.AcceptConnectionAsync(cancellationToken))
            .ThrowsException();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheTokenIsNotCancelledWhenTheHandshakeSucceeds(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        CancellationToken seen = default;
        await using QuicListener listener = await ListenAsync(
            certificate,
            token => seen = token,
            cancellationToken
        );
        await using QuicConnection client = await QuicConnection.ConnectAsync(
            LoopbackPair.ClientOptions(
                listener.LocalEndPoint,
                LoopbackCertificate.PinnedTo(LoopbackCertificate.Thumbprint(certificate)),
                datagramReceive: false
            ),
            cancellationToken
        );
        await using QuicConnection server = await listener.AcceptConnectionAsync(cancellationToken);

        // The connection is handed out and then closed by its peer: the handshake is over, the token stays as it was
        await client.CloseAsync(0, cancellationToken);
        await client.DisposeAsync();
        await server.DisposeAsync();
        await Assert.That(seen.CanBeCanceled).IsTrue();
        await Assert.That(seen.IsCancellationRequested).IsFalse();
    }

    private static ValueTask<QuicListener> ListenAsync(
        X509Certificate2 certificate,
        Action<CancellationToken> onCallback,
        CancellationToken cancellationToken
    ) =>
        QuicListener.ListenAsync(
            new QuicListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ApplicationProtocols = [s_alpn],
                ConnectionOptionsCallback = (_, _, token) =>
                {
                    onCallback(token);
                    return ValueTask.FromResult(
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
                    );
                },
            },
            cancellationToken
        );
}
