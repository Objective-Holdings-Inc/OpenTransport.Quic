// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// OT-SES-945: <see cref="QuicConnectionOptions.SendBufferingEnabled"/> maps to msquic
/// <c>QUIC_SETTINGS.SendBufferingEnabled</c> (with <c>IsSet</c>), defaults on, and participates in the
/// configuration cache key. With buffering off, <see cref="QuicStream.WriteAsync(System.ReadOnlyMemory{byte},bool,System.Threading.CancellationToken)"/>
/// completes only on <c>SEND_COMPLETE</c> (peer acknowledgement of the held buffers).
/// </summary>
[NotInParallel]
public sealed class SendBufferingTests
{
    private const int TimeoutMs = 60_000;
    private static readonly TimeSpan s_bound = TimeSpan.FromSeconds(10);

    [Test]
    public async Task ClientOptionsDefaultSendBufferingEnabledIsTrue()
    {
        await Assert.That(new QuicClientConnectionOptions().SendBufferingEnabled).IsTrue();
        await Assert.That(new QuicServerConnectionOptions().SendBufferingEnabled).IsNull();
        await Assert.That(QuicListener.SendBufferingEnabled).IsTrue();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ConnectionSettingsReflectSendBufferingEnabled(
        CancellationToken cancellationToken
    )
    {
        // Shared certificate so CacheKey.CertificateThumbprints match; only SendBufferingEnabled differs.
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using LoopbackPair on = await LoopbackPair.CreateAsync(
            certificate,
            serverDatagramReceive: false,
            clientDatagramReceive: false,
            cancellationToken,
            serverSendBufferingEnabled: true,
            clientSendBufferingEnabled: true
        );
        await using LoopbackPair off = await LoopbackPair.CreateAsync(
            certificate,
            serverDatagramReceive: false,
            clientDatagramReceive: false,
            cancellationToken,
            serverSendBufferingEnabled: false,
            clientSendBufferingEnabled: false
        );

        await Assert.That(on.Client.GetSendBufferingEnabledSetting()).IsEqualTo((byte)1);
        await Assert.That(on.Server.GetSendBufferingEnabledSetting()).IsEqualTo((byte)1);
        await Assert.That(off.Client.GetSendBufferingEnabledSetting()).IsEqualTo((byte)0);
        await Assert.That(off.Server.GetSendBufferingEnabledSetting()).IsEqualTo((byte)0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ServerNullSendBufferingInheritsListenerDefault(
        CancellationToken cancellationToken
    )
    {
        bool previous = QuicListener.SendBufferingEnabled;
        try
        {
            QuicListener.SendBufferingEnabled = false;
            await using LoopbackPair pair = await LoopbackPair.CreateAsync(
                serverDatagramReceive: false,
                clientDatagramReceive: false,
                cancellationToken,
                serverSendBufferingEnabled: null,
                clientSendBufferingEnabled: true
            );
            await Assert.That(pair.Server.GetSendBufferingEnabledSetting()).IsEqualTo((byte)0);
            await Assert.That(pair.Client.GetSendBufferingEnabledSetting()).IsEqualTo((byte)1);
        }
        finally
        {
            QuicListener.SendBufferingEnabled = previous;
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task WriteWithBufferingOffCompletesOnlyAfterPeerReads(
        CancellationToken cancellationToken
    )
    {
        // With buffering off, msquic holds the send buffers until the peer acknowledges. A write of
        // more than the peer's stream receive window therefore stays incomplete until the peer reads.
        // OpenOutboundStreamAsync does not send a STREAM frame until the first write (no IMMEDIATE
        // start), so the write must start before AcceptInboundStreamAsync or the accept deadlocks.
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            serverDatagramReceive: false,
            clientDatagramReceive: false,
            cancellationToken,
            serverSendBufferingEnabled: false,
            clientSendBufferingEnabled: false,
            streamReceiveWindow: 4 * 1024
        );

        await using QuicStream clientStream = await pair.Client.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );

        byte[] payload = new byte[16 * 1024];
        Random.Shared.NextBytes(payload);
        Task writing = clientStream.WriteAsync(payload, cancellationToken).AsTask();

        await using QuicStream serverStream = await pair
            .Server.AcceptInboundStreamAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_bound, cancellationToken);

        await Assert.That(writing.IsCompleted).IsFalse();

        byte[] buffer = new byte[payload.Length];
        int read = 0;
        while (read < payload.Length)
        {
            int n = await serverStream.ReadAsync(buffer.AsMemory(read), cancellationToken);
            await Assert.That(n).IsGreaterThan(0);
            read += n;
        }

        await writing.WaitAsync(s_bound, cancellationToken);
        await Assert.That(buffer).IsEquivalentTo(payload);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task SharedCertificateCacheKeySeparatesSendBufferingOnly(
        CancellationToken cancellationToken
    )
    {
        // Two server connections that differ only in SendBufferingEnabled must not share a cached
        // msquic configuration: both use the same certificate thumbprint.
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using LoopbackPair bufferingOn = await CreateServerPairAsync(
            certificate,
            sendBuffering: true,
            cancellationToken
        );
        await using LoopbackPair bufferingOff = await CreateServerPairAsync(
            certificate,
            sendBuffering: false,
            cancellationToken
        );

        await Assert.That(bufferingOn.Server.GetSendBufferingEnabledSetting()).IsEqualTo((byte)1);
        await Assert.That(bufferingOff.Server.GetSendBufferingEnabledSetting()).IsEqualTo((byte)0);
    }

    private static Task<LoopbackPair> CreateServerPairAsync(
        X509Certificate2 certificate,
        bool sendBuffering,
        CancellationToken cancellationToken
    ) =>
        LoopbackPair.CreateAsync(
            certificate,
            serverDatagramReceive: false,
            clientDatagramReceive: false,
            cancellationToken,
            serverSendBufferingEnabled: sendBuffering,
            clientSendBufferingEnabled: true
        );
}
