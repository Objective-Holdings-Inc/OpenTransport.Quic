// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>The answer to a refused request (RejectAsync, listener 503, and listener 400/501) is bounded: a peer that gives no credit does not hold the caller.</summary>
[NotInParallel]
public sealed class RefusalBoundTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_bound = TimeSpan.FromSeconds(10);

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ANonWebTransportRefusalWhosePeerGivesNoCreditEndsAtTheCloseTimeout(
        CancellationToken cancellationToken
    )
    {
        // Buffering off: a non-WebTransport request receives a 501 refusal on the listener. With server packets held by the relay,
        // the peer never acknowledges the refusal headers, so the write must be bounded by CloseTimeout on the listener's clock
        // and reset the stream when the bound fires.
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time, SendBufferingEnabled = false }
        );
        await using UdpRelay relay = new(server.Listener.LocalEndPoint);
        RawHttp3Client raw = await RawHttp3Client.ConnectAsync(
            relay.EndPoint,
            SHA256.HashData(server.Certificate.RawData),
            cancellationToken,
            requestStreamReceiveWindow: 128
        );
        try
        {
            await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

            // Hold server packets before sending the non-WebTransport GET so the 501 refusal cannot be acknowledged by the peer.
            relay.DropServerPackets = true;
            QuicStream request = await raw.SendRequestAsync(
                [
                    new(":method", "GET"),
                    new(":scheme", "https"),
                    new(":authority", "localhost"),
                    new(":path", "/"),
                ],
                cancellationToken
            );

            await time.WaitForPendingTimersAsync(
                    WebTransportSession.CloseTimeout,
                    1,
                    cancellationToken
                )
                .WaitAsync(s_bound, cancellationToken);

            time.Advance(WebTransportSession.CloseTimeout);

            // The stream was reset at the bound: release server datagrams and confirm the peer reads the reset with no bytes.
            relay.DropServerPackets = false;
            byte[] buffer = new byte[256];
            long received = 0;
            QuicException? reset = null;
            try
            {
                int read;
                while (
                    (
                        read = await request
                            .ReadAsync(buffer, cancellationToken)
                            .AsTask()
                            .WaitAsync(s_bound, cancellationToken)
                    ) > 0
                )
                {
                    received += read;
                }
            }
            catch (QuicException ex) when (ex.QuicError == QuicError.StreamAborted)
            {
                reset = ex;
            }

            await Assert.That(received).IsEqualTo(0L);
            await Assert.That(reset).IsNotNull();
        }
        finally
        {
            await raw.DisposeAsync();
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ARejectWhosePeerGivesNoCreditEndsAtTheCloseTimeout(
        CancellationToken cancellationToken
    )
    {
        // Buffering off: the answer is acknowledged only when the peer has it, so RejectAsync would wait for ever if the peer never
        // took it (finding S2 of PR 78). The relay holds everything the server sends until the write has been bounded, so the peer
        // has none of the answer when the bound fires. The write is bounded by CloseTimeout on the clock of the listener: at its end
        // the stream is reset, and the caller is released. The relay then releases the datagrams: the peer reads the reset with no byte
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time, SendBufferingEnabled = false }
        );
        await using UdpRelay relay = new(server.Listener.LocalEndPoint);
        RawHttp3Client raw = await RawHttp3Client.ConnectAsync(
            relay.EndPoint,
            SHA256.HashData(server.Certificate.RawData),
            cancellationToken,
            requestStreamReceiveWindow: 128
        );
        try
        {
            await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
            QuicStream request = await raw.SendRequestAsync(
                ListenerHardeningTests.ConnectFields(),
                cancellationToken
            );
            WebTransportSessionRequest sessionRequest = await server
                .Listener.AcceptAsync(cancellationToken)
                .AsTask()
                .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

            relay.DropServerPackets = true;
            Task rejecting = sessionRequest
                .RejectAsync(
                    503,
                    [new KeyValuePair<string, string>("x-padding", new string('p', 1024))],
                    cancellationToken
                )
                .AsTask()
                .Observed();
            await time.WaitForPendingTimersAsync(
                    WebTransportSession.CloseTimeout,
                    1,
                    cancellationToken
                )
                .WaitAsync(s_bound, cancellationToken);
            await Assert.That(rejecting.IsCompleted).IsFalse();

            time.Advance(WebTransportSession.CloseTimeout);
            await rejecting.WaitAsync(s_bound, cancellationToken);

            // The stream was reset at the bound: the datagrams are released, and the peer's read ends with the reset, with no byte
            // of the answer
            relay.DropServerPackets = false;
            byte[] buffer = new byte[256];
            long received = 0;
            QuicException? reset = null;
            try
            {
                int read;
                while (
                    (
                        read = await request
                            .ReadAsync(buffer, cancellationToken)
                            .AsTask()
                            .WaitAsync(s_bound, cancellationToken)
                    ) > 0
                )
                {
                    received += read;
                }
            }
            catch (QuicException ex) when (ex.QuicError == QuicError.StreamAborted)
            {
                reset = ex;
            }

            await Assert.That(received).IsEqualTo(0L);
            await Assert.That(reset).IsNotNull();
        }
        finally
        {
            await raw.DisposeAsync();
        }
    }
}
