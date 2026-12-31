// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// OT-SES-945: WebTransport listener and client <see cref="WebTransportListenerOptions.SendBufferingEnabled"/> /
/// <see cref="WebTransportClientOptions.SendBufferingEnabled"/> map through to msquic, including null inheritance
/// of <see cref="QuicListener.SendBufferingEnabled"/> and the certificate-selector path.
/// </summary>
[NotInParallel]
public sealed class SendBufferingOptionTests
{
    private const int TimeoutMs = 60_000;
    private static readonly TimeSpan s_bound = TimeSpan.FromSeconds(10);

    [Test]
    public async Task ClientOptionsDefaultSendBufferingEnabledIsTrue()
    {
        await Assert.That(new WebTransportClientOptions().SendBufferingEnabled).IsTrue();
        await Assert.That(new WebTransportListenerOptions().SendBufferingEnabled).IsNull();
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(true, (byte)1)]
    [Arguments(false, (byte)0)]
    public async Task ListenerSendBufferingEnabledMapsToConnection(
        bool enabled,
        byte expected,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { SendBufferingEnabled = enabled }
        );
        (WebTransportSession client, WebTransportSession serverSession) = await server.ConnectAsync(
            cancellationToken
        );
        await using (client)
        await using (serverSession)
        {
            await Assert
                .That(serverSession.Connection.Quic.GetSendBufferingEnabledSetting())
                .IsEqualTo(expected);
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ListenerNullSendBufferingInheritsQuicListenerDefault(
        CancellationToken cancellationToken
    )
    {
        bool previous = QuicListener.SendBufferingEnabled;
        try
        {
            QuicListener.SendBufferingEnabled = false;
            await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
                new WebTransportListenerOptions { SendBufferingEnabled = null }
            );
            (WebTransportSession client, WebTransportSession serverSession) =
                await server.ConnectAsync(cancellationToken);
            await using (client)
            await using (serverSession)
            {
                await Assert
                    .That(serverSession.Connection.Quic.GetSendBufferingEnabledSetting())
                    .IsEqualTo((byte)0);
            }
        }
        finally
        {
            QuicListener.SendBufferingEnabled = previous;
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ListenerCertificateSelectorPathHonoursSendBufferingEnabled(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                ServerCertificate = null,
                ServerCertificateSelector = _ => certificate,
                SendBufferingEnabled = false,
            }
        );
        WebTransportClientOptions clientOptions = server.CreateClientOptions();
        // Selector path: LoopbackWebTransport still holds a disposable default cert for pinning when
        // ServerCertificateSelector is set; CreateClientOptions pins that helper cert — use the selector cert hash.
        clientOptions.ServerCertificateHashes.Clear();
        clientOptions.ServerCertificateHashes.Add(
            System.Security.Cryptography.SHA256.HashData(certificate.RawData)
        );

        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(clientOptions, cancellationToken)
            .WaitAsync(s_bound, cancellationToken);
        await using (client)
        await using (serverSession)
        {
            await Assert
                .That(serverSession.Connection.Quic.GetSendBufferingEnabledSetting())
                .IsEqualTo((byte)0);
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(true, (byte)1)]
    [Arguments(false, (byte)0)]
    public async Task ClientSendBufferingEnabledMapsToConnection(
        bool enabled,
        byte expected,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        WebTransportClientOptions options = server.CreateClientOptions();
        options.SendBufferingEnabled = enabled;
        (WebTransportSession client, WebTransportSession serverSession) = await server.ConnectAsync(
            options,
            cancellationToken
        );
        await using (client)
        await using (serverSession)
        {
            await Assert
                .That(client.Connection.Quic.GetSendBufferingEnabledSetting())
                .IsEqualTo(expected);
        }
    }
}
