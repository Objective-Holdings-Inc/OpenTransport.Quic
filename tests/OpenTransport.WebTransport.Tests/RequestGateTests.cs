// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Finding F9: a CONNECT request is not handed to the application before the peer's SETTINGS arrived, and not at all when
/// those SETTINGS do not say that the peer speaks WebTransport (HTTP datagrams and one of the WebTransport settings). The
/// replay of the captured clients is in <see cref="CaptureReplayTests"/>.
/// </summary>
[NotInParallel]
public sealed class RequestGateTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_settings = TimeSpan.FromSeconds(11);
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ARequestOfAPeerThatNeverSendsSettingsIsNeverHandedOver(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time, SettingsTimeout = s_settings }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        // The listener arms two waits of the SETTINGS time: for the SETTINGS of the peer, and for the credit to open its own control
        // stream. The peer grants that credit, so the second ends as soon as the control stream is written and only the wait for the
        // SETTINGS of the peer stays. The state of two pending waits is therefore a moment, not a state to wait for: the test waits
        // for both to have been armed and for the credit wait to be over, and then moves the clock, so that nothing but the SETTINGS
        // deadline is due.
        await time.WaitForTimersCreatedAsync(s_settings, 2, cancellationToken);
        await time.WaitForPendingTimersAsync(s_settings, 1, cancellationToken);
        _ = await raw.SendRequestAsync(ListenerHardeningTests.ConnectFields(), cancellationToken);
        Task<WebTransportSessionRequest> accepting = server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .Observed();

        // The request needs a few milliseconds to be read: a request that was not held is handed over in that time. The
        // SETTINGS never come, the connection is closed with H3_MISSING_SETTINGS, and the application saw nothing.
        await Task.WhenAny(accepting, Task.Delay(300, cancellationToken));
        time.Advance(s_settings);
        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.MissingSettings);
        await Assert.That(accepting.IsCompleted).IsFalse();
    }

    // Each payload is SETTINGS a peer could send that do not enable WebTransport: no WebTransport setting, a WebTransport
    // setting without HTTP datagrams, HTTP datagrams without a WebTransport setting, and a WebTransport setting of 0
    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("0643E8")] // SETTINGS_MAX_FIELD_SECTION_SIZE only
    [Arguments("AB60374201")] // SETTINGS_ENABLE_WEBTRANSPORT = 1, no HTTP datagrams
    [Arguments("3301")] // SETTINGS_H3_DATAGRAM = 1, no WebTransport
    [Arguments("3301AB60374200")] // H3_DATAGRAM = 1, SETTINGS_ENABLE_WEBTRANSPORT = 0
    public async Task ARequestOfAPeerWithoutWebTransportSettingsIsAnsweredWith400(
        string settingsHex,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(Convert.FromHexString(settingsHex), cancellationToken);

        QuicStream request = await raw.SendRequestAsync(
            ListenerHardeningTests.ConnectFields(),
            cancellationToken
        );
        List<QPackField> response = await RawHttp3Client
            .ReadResponseAsync(request, cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);

        await Assert.That(response.Single(field => field.Name == ":status").Value).IsEqualTo("400");
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ASettingsFrameThatArrivesAfterTheRequestStillOpensTheGate(
        CancellationToken cancellationToken
    )
    {
        // The library client sends its SETTINGS first; a client that is slower on its control stream than on its request
        // stream is served all the same
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        QuicStream request = await raw.SendRequestAsync(
            ListenerHardeningTests.ConnectFields(),
            cancellationToken
        );
        Task<WebTransportSessionRequest> accepting = server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .Observed();
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        WebTransportSessionRequest sessionRequest = await accepting.WaitAsync(
            LoopbackWebTransport.Timeout,
            cancellationToken
        );
        await sessionRequest.RejectAsync(404, cancellationToken: cancellationToken);
        List<QPackField> response = await RawHttp3Client.ReadResponseAsync(
            request,
            cancellationToken
        );
        await Assert.That(response.Single(field => field.Name == ":status").Value).IsEqualTo("404");
    }
}
