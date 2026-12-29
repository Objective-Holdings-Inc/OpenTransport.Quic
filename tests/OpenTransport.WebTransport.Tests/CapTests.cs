// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Finding F12: the listener, a connection and a session each have a cap, and each cap is a named refusal. Every test is an
/// abuse test over loopback: a peer that goes past the cap is refused (503 for a request, H3_EXCESSIVE_LOAD for a connection or
/// a stream) while a well-behaved client of the same listener is served.
/// </summary>
[NotInParallel]
public sealed class CapTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    private static async Task<WebTransportSessionRequest> AcceptRequestAsync(
        LoopbackWebTransport server,
        CancellationToken cancellationToken
    ) =>
        await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

    /// <summary>
    /// Waits until this many of the requests were answered, and returns the statuses with the requests nobody answered. The
    /// requests are handled concurrently, so which ones are refused is not asserted, only how many and with what. The task is
    /// observed: a caller that stops waiting for it (the test of the refusal that is a close races the read against the close)
    /// must not leave its failure to the finalizer.
    /// </summary>
    internal static Task<(List<string> Statuses, List<QuicStream> Unanswered)> ReadRefusalsAsync(
        List<QuicStream> requests,
        int expected,
        CancellationToken cancellationToken
    ) => ReadRefusalsCoreAsync(requests, expected, cancellationToken).Observed();

    private static async Task<(
        List<string> Statuses,
        List<QuicStream> Unanswered
    )> ReadRefusalsCoreAsync(
        List<QuicStream> requests,
        int expected,
        CancellationToken cancellationToken
    )
    {
        Dictionary<Task<List<QPackField>>, QuicStream> pending = requests.ToDictionary(
            request => RawHttp3Client.ReadResponseAsync(request, cancellationToken).Observed(),
            request => request
        );
        List<string> statuses = [];
        while (statuses.Count < expected)
        {
            Task<List<QPackField>> done = await Task.WhenAny(pending.Keys)
                .WaitAsync(s_refusal, cancellationToken);
            pending.Remove(done);
            statuses.Add((await done).Single(field => field.Name == ":status").Value);
        }

        return (statuses, [.. pending.Values]);
    }

    /// <summary>The session of a well-behaved client echoes a stream: the listener still serves it.</summary>
    private static async Task AssertServedAsync(
        WebTransportSession client,
        WebTransportSession serverSession,
        CancellationToken cancellationToken
    )
    {
        await using WebTransportStream opened = await client.OpenBidirectionalStreamAsync(
            cancellationToken
        );
        await opened.WriteAsync("served"u8.ToArray(), completeWrites: true, cancellationToken);
        await using WebTransportStream accepted = await serverSession
            .AcceptStreamAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        byte[] buffer = new byte[6];
        await accepted.ReadExactlyAsync(buffer, cancellationToken);
        await Assert.That(Encoding.ASCII.GetString(buffer)).IsEqualTo("served");
    }

    // A client whose handshake the listener refused when its ClientHello arrived sees the TLS alert user_canceled: null
    private static async Task<RawHttp3Client?> ConnectUnlessRefusedAsync(
        LoopbackWebTransport server,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await ListenerHardeningTests.ConnectAsync(server, cancellationToken);
        }
        catch (System.Security.Authentication.AuthenticationException)
        {
            return null;
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ConnectionsBeyondTheLimitAreRefused(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxConnections = 3 }
        );
        (WebTransportSession client, WebTransportSession serverSession) = await server.ConnectAsync(
            cancellationToken
        );
        await using WebTransportSession goodClient = client;
        await using WebTransportSession goodServer = serverSession;

        // Five more connections for the two places that are left: three are refused. A connection whose ClientHello finds the
        // limit reached is refused before its handshake (the client sees the TLS alert user_canceled, issue OpenTransport.Quic-archive#3); one whose
        // handshake was in progress when the last place was taken is closed with H3_EXCESSIVE_LOAD when it ends.
        List<RawHttp3Client> abusers = [];
        try
        {
            int refusedBeforeTheHandshake = 0;
            List<Task<QuicException>> closes = [];
            for (int i = 0; i < 5; i++)
            {
                RawHttp3Client? abuser = await ConnectUnlessRefusedAsync(server, cancellationToken);
                if (abuser is null)
                {
                    refusedBeforeTheHandshake++;
                    continue;
                }

                abusers.Add(abuser);
                try
                {
                    await abuser.SendSettingsAsync(
                        ListenerHardeningTests.s_settings,
                        cancellationToken
                    );
                }
                catch (QuicException exception)
                    when (exception.QuicError is QuicError.ConnectionAborted)
                {
                    // Closed before it could send: the refusal under test
                }
                closes.Add(abuser.WaitForCloseAsync(cancellationToken).Observed());
            }

            List<Task<QuicException>> pending = [.. closes];
            for (int closed = 0; closed < 3 - refusedBeforeTheHandshake; closed++)
            {
                Task<QuicException> done = await Task.WhenAny(pending)
                    .WaitAsync(s_refusal, cancellationToken);
                pending.Remove(done);
                await Assert
                    .That((await done).ApplicationErrorCode)
                    .IsEqualTo(Http3ErrorCode.ExcessiveLoad);
            }

            await Assert.That(pending.Count).IsEqualTo(2);
            await Assert.That(pending.Count(task => task.IsCompleted)).IsEqualTo(0);
            await AssertServedAsync(goodClient, goodServer, cancellationToken);
        }
        finally
        {
            foreach (RawHttp3Client abuser in abusers)
            {
                await abuser.DisposeAsync();
            }
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task SessionsBeyondTheAdvertisedMaximumAreAnsweredWith503(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                MaxSessionsPerConnection = 2,

                // Without the draft-13 line, which holds a connection to one session
                Drafts = [WebTransportDraft.Draft07, WebTransportDraft.Draft02],
            }
        );
        (WebTransportSession client, WebTransportSession serverSession) = await server.ConnectAsync(
            cancellationToken
        );
        await using WebTransportSession goodClient = client;
        await using WebTransportSession goodServer = serverSession;

        // The listener advertises what it enforces
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        Http3Settings advertised = await raw.ReadServerSettingsAsync(cancellationToken);
        await Assert
            .That(advertised.Get(Http3SettingsIdentifier.WebTransportMaxSessionsDraft07))
            .IsEqualTo(2);

        List<QuicStream> requests = [];
        for (int i = 0; i < 5; i++)
        {
            requests.Add(
                await raw.SendRequestAsync(
                    ListenerHardeningTests.ConnectFields(),
                    cancellationToken
                )
            );
        }

        (List<string> statuses, List<QuicStream> unanswered) = await ReadRefusalsAsync(
            requests,
            expected: 3,
            cancellationToken
        );
        await Assert.That(statuses.All(status => status == "503")).IsTrue();
        await Assert.That(unanswered.Count).IsEqualTo(2);

        // A session that ends makes room: the cap counts the sessions that are open
        WebTransportSessionRequest first = await AcceptRequestAsync(server, cancellationToken);
        await first.RejectAsync(404, cancellationToken: cancellationToken);
        QuicStream again = await raw.SendRequestAsync(
            ListenerHardeningTests.ConnectFields(),
            cancellationToken
        );
        WebTransportSessionRequest second = await AcceptRequestAsync(server, cancellationToken);
        WebTransportSessionRequest third = await AcceptRequestAsync(server, cancellationToken);
        await second.RejectAsync(404, cancellationToken: cancellationToken);
        await third.RejectAsync(404, cancellationToken: cancellationToken);
        await Assert.That(again).IsNotNull();

        // Another connection has its own sessions
        await AssertServedAsync(goodClient, goodServer, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task RequestsBeyondThePerConnectionPendingLimitAreAnsweredWith503(
        CancellationToken cancellationToken
    )
    {
        // The queue of the listener has room for 128, but one connection may have 2 of them in it: a few connections cannot
        // take every slot
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxPendingRequestsPerConnection = 2 }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        List<QuicStream> requests = [];
        for (int i = 0; i < 5; i++)
        {
            requests.Add(
                await raw.SendRequestAsync(
                    ListenerHardeningTests.ConnectFields(),
                    cancellationToken
                )
            );
        }

        (List<string> statuses, List<QuicStream> unanswered) = await ReadRefusalsAsync(
            requests,
            expected: 3,
            cancellationToken
        );
        await Assert.That(statuses.All(status => status == "503")).IsTrue();
        await Assert.That(unanswered.Count).IsEqualTo(2);

        // Another connection is served while the abuser's two requests wait
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/"), server.CreateClientOptions(), cancellationToken)
            .AsTask();
        List<WebTransportSessionRequest> accepted = [];
        for (int i = 0; i < 3; i++)
        {
            accepted.Add(await AcceptRequestAsync(server, cancellationToken));
        }

        // The raw requests are for "localhost"; the client of the library asks for the address
        WebTransportSessionRequest good = accepted.Single(request =>
            request.Authority != "localhost"
        );
        await using WebTransportSession goodServer = await good.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await using WebTransportSession goodClient = await connecting.WaitAsync(
            LoopbackWebTransport.Timeout,
            cancellationToken
        );
        foreach (WebTransportSessionRequest request in accepted.Where(request => request != good))
        {
            await request.RejectAsync(404, cancellationToken: cancellationToken);
        }

        await AssertServedAsync(goodClient, goodServer, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task RequestsThatPinMoreThanTheBudgetAreRefused(
        CancellationToken cancellationToken
    )
    {
        // Ten requests of about 40 KB of fields each, nobody accepts: the 256 KiB budget of the connection holds six at most.
        // The refusal is a 503 for a request that arrives when the queue has no room left, or H3_EXCESSIVE_LOAD for the
        // connection when its readers have none: both are named, neither is the silence of the old code.
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxConnectionMemory = 256 * 1024 }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        Task<QuicException> closed = raw.WaitForCloseAsync(cancellationToken).Observed();
        List<QuicStream> requests = [];
        try
        {
            for (int i = 0; i < 10; i++)
            {
                requests.Add(
                    await raw.SendRequestAsync(
                        [
                            .. ListenerHardeningTests.ConnectFields(),
                            new QPackField("x-padding", new string('a', 40_000)),
                        ],
                        cancellationToken
                    )
                );
            }
        }
        catch (QuicException exception) when (exception.QuicError is QuicError.ConnectionAborted)
        {
            // Closed while sending: the refusal under test
        }

        Task<(List<string> Statuses, List<QuicStream> Unanswered)> refused = ReadRefusalsAsync(
            requests,
            expected: 1,
            cancellationToken
        );
        // Either refusal is the outcome, and which one is seen first is the order of two events on the wire: the 503 of a
        // request, or the close of the connection with H3_EXCESSIVE_LOAD. A read of a response that finds the connection
        // already closed fails with ConnectionAborted: that is the second outcome seen from the read, and the close says why
        Task first = await Task.WhenAny(closed, refused).WaitAsync(s_refusal, cancellationToken);
        string? status = null;
        if (first == refused)
        {
            try
            {
                status = (await refused).Statuses.Single();
            }
            catch (QuicException exception)
                when (exception.QuicError is QuicError.ConnectionAborted)
            {
                // The connection was closed under the read: the close below says why
            }
        }

        if (status is null)
        {
            await Assert
                .That((await closed.WaitAsync(s_refusal, cancellationToken)).ApplicationErrorCode)
                .IsEqualTo(Http3ErrorCode.ExcessiveLoad);
        }
        else
        {
            await Assert.That(status).IsEqualTo("503");
        }

        await Assert.That(server.Listener.InFlightBytes).IsLessThanOrEqualTo(256 * 1024);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task APendingRequestHoldsItsFieldsInTheBudgetUntilTheApplicationTakesIt(
        CancellationToken cancellationToken
    )
    {
        // Room for one waiting request: of two requests of 40 KB, one is answered with 503, so the other one waits
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxPendingRequestsPerConnection = 1 }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        List<QPackField> fields =
        [
            .. ListenerHardeningTests.ConnectFields(),
            new QPackField("x-padding", new string('a', 40_000)),
        ];
        List<QuicStream> requests = [];
        for (int i = 0; i < 2; i++)
        {
            requests.Add(await raw.SendRequestAsync(fields, cancellationToken));
        }

        (List<string> statuses, List<QuicStream> unanswered) = await ReadRefusalsAsync(
            requests,
            expected: 1,
            cancellationToken
        );
        await Assert.That(statuses.Single()).IsEqualTo("503");
        await Assert.That(unanswered.Count).IsEqualTo(1);

        // The fields of the waiting request are in the budget, in bytes: a request that waits is memory the peer pinned (issue
        // OpenTransport.Quic-archive#6: a bound of 40,000 passed when the characters were counted instead, round 2 finding B1c). When the application
        // takes it, its fields go back (what stays is the buffers of its CONNECT stream).
        long held = Http3Connection.HeldSize(fields);
        await Assert.That(held).IsGreaterThanOrEqualTo(2 * 40_000);
        await Assert.That(server.Listener.InFlightBytes).IsGreaterThanOrEqualTo(held);
        WebTransportSessionRequest waiting = await AcceptRequestAsync(server, cancellationToken);
        // The refused request gives its reader back a moment after its answer
        await ClaimedLengthTests.WaitUntilAsync(
            () => server.Listener.InFlightBytes < 20_000,
            cancellationToken
        );
        await waiting.RejectAsync(404, cancellationToken: cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task StreamsBeyondThePerSessionLimitAreResetWithExcessiveLoad(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxStreamsPerSession = 3 }
        );
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        byte[] start = RawHttp3Client.WebTransportStreamStart(
            Http3StreamType.WebTransport,
            request.Id,
            "x"u8
        );
        List<QuicStream> streams = [];
        for (int i = 0; i < 6; i++)
        {
            streams.Add(await raw.OpenUnidirectionalAsync(start, cancellationToken));
        }

        // Three are reset with H3_EXCESSIVE_LOAD, three are held for the application
        List<Task> pending = [.. streams.Select(stream => stream.WritesClosed)];
        for (int reset = 0; reset < 3; reset++)
        {
            Task done = await Task.WhenAny(pending).WaitAsync(s_refusal, cancellationToken);
            pending.Remove(done);
            QuicException? exception = await Assert
                .That(async () => await done)
                .Throws<QuicException>();
            await Assert
                .That(exception!.ApplicationErrorCode)
                .IsEqualTo(Http3ErrorCode.ExcessiveLoad);
        }

        await Assert.That(pending.Count(task => task.IsCompleted)).IsEqualTo(0);

        // A stream the application is done with makes room for the next one
        WebTransportStream first = await session.AcceptStreamAsync(cancellationToken);
        await first.DisposeAsync();
        QuicStream next = await raw.OpenUnidirectionalAsync(start, cancellationToken);
        await using WebTransportStream second = await session.AcceptStreamAsync(cancellationToken);
        await using WebTransportStream third = await session.AcceptStreamAsync(cancellationToken);
        await using WebTransportStream fourth = await session
            .AcceptStreamAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert.That(next.WritesClosed.IsFaulted).IsFalse();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task DatagramsBeyondTheConnectionBudgetAreDropped(
        CancellationToken cancellationToken
    )
    {
        // The session queue alone would hold 1 MiB; datagrams may take half of the 256 KiB budget of the connection, and the other
        // half stays for the frames and capsules, so the flood is dropped and the session lives
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxConnectionMemory = 256 * 1024 }
        );
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        byte[] frame = Http3FrameReader.EncodeFrame(
            Http3FrameType.Data,
            Capsule.Encode(Capsule.Datagram, new byte[1_400])
        );
        for (int i = 0; i < 1_100; i++)
        {
            await request.WriteAsync(frame, cancellationToken);
        }

        await request.WriteAsync(
            Http3FrameReader.EncodeFrame(
                Http3FrameType.Data,
                Capsule.Encode(Capsule.DrainWebTransportSession, [])
            ),
            cancellationToken
        );
        await session.Draining.WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

        long held = server.Listener.InFlightBytes;
        await Assert.That(held).IsLessThanOrEqualTo(128 * 1024 + 16 * 1024);
        await Assert.That(serverSession.Closed.IsCompleted).IsFalse();

        // What is queued is what the budget allows, and reading it gives the bytes back
        long total = 0;
        int datagrams = 0;
        using CancellationTokenSource stop = new();
        while (true)
        {
            ValueTask<ReadOnlyMemory<byte>> read = serverSession.ReceiveDatagramAsync(stop.Token);
            if (!read.IsCompletedSuccessfully)
            {
                await stop.CancelAsync();
                try
                {
                    total += (await read).Length;
                    datagrams++;
                }
                catch (OperationCanceledException) { }

                break;
            }

            total += read.Result.Length;
            datagrams++;
        }

        await Assert.That(total).IsLessThanOrEqualTo(128 * 1024);
        await Assert.That(total).IsGreaterThan(0);
        // The queue is empty: reading gave back the payload and the 48 bytes of each entry, and what is left is the readers
        await Assert.That(server.Listener.InFlightBytes).IsEqualTo(held - total - 48L * datagrams);
    }
}
