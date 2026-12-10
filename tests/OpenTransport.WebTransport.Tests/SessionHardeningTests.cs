#pragma warning disable CA1031, CA1305, CA1307, CA1863
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Round 2 of the security review (docs/design/webtransport-lift.md, findings B1 and N2, N3, N7, N8, N9): a session's
/// datagram queue is bounded in bytes, the end of a session and of a critical stream is strict, pooled buffers are
/// cleared, and the client validates its options before it connects.
/// </summary>
[NotInParallel]
public sealed class SessionHardeningTests
{
    private const int TimeoutMs = 120_000;
    private const int DefaultQueueBytes = 1024 * 1024;
    private const int BulkLength = 2 * 1024 * 1024;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    /// <summary>The raw client, the CONNECT stream and the accepted server session after a completed CONNECT.</summary>
    internal static async Task<(
        RawHttp3Client Raw,
        QuicStream Request,
        WebTransportSession Session
    )> OpenSessionAsync(
        LoopbackWebTransport server,
        CancellationToken cancellationToken,
        int requestStreamReceiveWindow = 64 * 1024
    )
    {
        RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken,
            requestStreamReceiveWindow: requestStreamReceiveWindow
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        QuicStream request = await raw.SendRequestAsync(
            ListenerHardeningTests.ConnectFields(),
            cancellationToken
        );
        WebTransportSessionRequest sessionRequest = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        WebTransportSession session = await sessionRequest.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await RawHttp3Client.ReadResponseAsync(request, cancellationToken);
        return (raw, request, session);
    }

    private static ValueTask WriteCapsuleAsync(
        QuicStream request,
        byte[] capsule,
        CancellationToken cancellationToken
    ) =>
        request.WriteAsync(
            Http3FrameReader.EncodeFrame(Http3FrameType.Data, capsule),
            cancellationToken
        );

    /// <summary>Reads what is queued, without waiting for more: a read that does not complete at once ends the drain.</summary>
    private static async Task<List<byte[]>> DrainAsync(WebTransportSession session)
    {
        List<byte[]> datagrams = [];
        using CancellationTokenSource stop = new();
        while (true)
        {
            ValueTask<ReadOnlyMemory<byte>> read = session.ReceiveDatagramAsync(stop.Token);
            if (!read.IsCompletedSuccessfully)
            {
                // The pending read is observed: it ends cancelled, closed (a closed session), or with a datagram that arrived in the meantime
                await stop.CancelAsync();
                try
                {
                    datagrams.Add((await read).ToArray());
                }
                catch (Exception ex)
                    when (ex is OperationCanceledException or WebTransportException)
                {
                    // Cancelled, or the session is closed and nothing more can be queued
                }

                return datagrams;
            }

            datagrams.Add(read.Result.ToArray());
        }
    }

    /// <summary>Sends count DATAGRAM capsules of the given payload length on a new session nobody reads, then returns what is queued.</summary>
    private static async Task<List<byte[]>> FloodAsync(
        int payloadLength,
        int count,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        byte[] frame = Http3FrameReader.EncodeFrame(
            Http3FrameType.Data,
            Capsule.Encode(Capsule.Datagram, new byte[payloadLength])
        );
        for (int i = 0; i < count; i++)
        {
            await request.WriteAsync(frame, cancellationToken);
        }

        await WriteCapsuleAsync(
            request,
            Capsule.Encode(Capsule.DrainWebTransportSession, []),
            cancellationToken
        );
        await session.Draining.WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        return await DrainAsync(session);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task DatagramCapsulesAreBoundedInBytes(CancellationToken cancellationToken)
    {
        // B1: 1,100 DATAGRAM capsules of 1,500 bytes (the largest the session accepts), nobody reading. The count bound
        // alone holds 1,024 of them, 1.5 MB, so the 1 MiB byte bound is what keeps the queue small. Before the byte bound
        // the same flood with 65,536 byte capsules left 67,108,864 bytes queued (the next test).
        List<byte[]> queued = await FloodAsync(1_500, 1_100, cancellationToken);
        await Assert
            .That(queued.Sum(datagram => (long)datagram.Length))
            .IsLessThanOrEqualTo(DefaultQueueBytes);
        await Assert.That(queued).IsNotEmpty();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task OversizedDatagramCapsulesAreNotQueued(CancellationToken cancellationToken)
    {
        // B1 as the review ledger gave it: 1,100 capsules of 65,536 bytes, the largest capsule the parser accepts. The
        // queue held 1,024 of them (67,108,864 bytes) before the length cap and the byte bound; now none is queued.
        List<byte[]> queued = await FloodAsync(65_536, 1_100, cancellationToken);
        await Assert.That(queued).IsEmpty();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheByteBoundDropsTheOldestDatagrams(CancellationToken cancellationToken)
    {
        // 2,000 capsules of 1,400 bytes are 2.8 MB: the 1,024 entries of the count bound alone hold 1.4 MB, over the
        // 1 MiB byte bound. The newest datagram is kept, the oldest are dropped.
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        const int Count = 2_000;
        for (int i = 0; i < Count; i++)
        {
            byte[] payload = new byte[1_400];
            BitConverter.TryWriteBytes(payload, i);
            await WriteCapsuleAsync(
                request,
                Capsule.Encode(Capsule.Datagram, payload),
                cancellationToken
            );
        }

        await WriteCapsuleAsync(
            request,
            Capsule.Encode(Capsule.DrainWebTransportSession, []),
            cancellationToken
        );
        await session.Draining.WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

        List<byte[]> queued = await DrainAsync(session);
        await Assert
            .That(queued.Sum(datagram => (long)datagram.Length))
            .IsLessThanOrEqualTo(DefaultQueueBytes);
        await Assert.That(queued).IsNotEmpty();
        await Assert.That(BitConverter.ToInt32(queued[^1])).IsEqualTo(Count - 1);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ADatagramCapsuleLongerThanAQuicDatagramIsDropped(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        await WriteCapsuleAsync(
            request,
            Capsule.Encode(Capsule.Datagram, new byte[Http3Connection.MaxDatagramLength + 1]),
            cancellationToken
        );
        await WriteCapsuleAsync(
            request,
            Capsule.Encode(Capsule.Datagram, [1, 2, 3]),
            cancellationToken
        );
        await WriteCapsuleAsync(
            request,
            Capsule.Encode(Capsule.DrainWebTransportSession, []),
            cancellationToken
        );
        await session.Draining.WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

        List<byte[]> queued = await DrainAsync(session);
        await Assert.That(queued.Count).IsEqualTo(1);
        await Assert.That(queued[0]).IsEquivalentTo(new byte[] { 1, 2, 3 });
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task SendDatagramClearsItsPooledBuffer(CancellationToken cancellationToken)
    {
        // N7: the buffer that held the application's payload goes back to the pool: the next renter must not read it
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (WebTransportSession client, WebTransportSession serverSession) = await server.ConnectAsync(
            cancellationToken
        );
        await using WebTransportSession clientSession = client;
        await using WebTransportSession acceptedSession = serverSession;

        client.SendDatagram(Enumerable.Repeat((byte)0xAA, 200).ToArray());

        byte[] rented = ArrayPool<byte>.Shared.Rent(200);
        try
        {
            await Assert.That(rented.Count(b => b == 0xAA)).IsEqualTo(0);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task DataAfterACloseCapsuleEndsTheSessionAndIsAMessageError(
        CancellationToken cancellationToken
    )
    {
        // N2: CLOSE ends the session; whatever follows it resets the CONNECT stream with H3_MESSAGE_ERROR
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        await WriteCapsuleAsync(request, Capsule.EncodeClose(1, "x"), cancellationToken);
        await session.Closed.WaitAsync(s_refusal, cancellationToken);
        await Assert.That(await session.Closed).IsEqualTo(new WebTransportCloseInfo(1, "x"));

        await WriteCapsuleAsync(request, Capsule.Encode(Capsule.Datagram, [9]), cancellationToken);
        QuicException? abort = await Assert
            .That(async () => await request.WritesClosed.WaitAsync(s_refusal, cancellationToken))
            .Throws<QuicException>();
        await Assert.That(abort!.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.MessageError);
        await Assert.That(await DrainAsync(session)).IsEmpty();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ACapsuleAfterACloseCapsuleInTheSameFrameIsAMessageError(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        await WriteCapsuleAsync(
            request,
            [.. Capsule.EncodeClose(1, "x"), .. Capsule.Encode(Capsule.Datagram, [9])],
            cancellationToken
        );

        QuicException? abort = await Assert
            .That(async () => await request.WritesClosed.WaitAsync(s_refusal, cancellationToken))
            .Throws<QuicException>();
        await Assert.That(abort!.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.MessageError);
        await Assert
            .That(await session.Closed.WaitAsync(s_refusal, cancellationToken))
            .IsEqualTo(new WebTransportCloseInfo(1, "x"));
        await Assert.That(await DrainAsync(session)).IsEmpty();
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(Http3StreamType.QPackEncoder)]
    [Arguments(Http3StreamType.QPackDecoder)]
    public async Task AFinOnAQPackStreamClosesTheConnection(
        long streamType,
        CancellationToken cancellationToken
    )
    {
        // N3: the QPACK streams are critical (RFC 9204 section 4.2)
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        QuicStream stream = await raw.OpenUnidirectionalAsync(
            new byte[] { (byte)streamType },
            cancellationToken
        );
        stream.CompleteWrites();

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert
            .That(close.ApplicationErrorCode)
            .IsEqualTo(Http3ErrorCode.ClosedCriticalStream);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(Http3StreamType.QPackEncoder)]
    [Arguments(Http3StreamType.QPackDecoder)]
    public async Task AResetOfAQPackStreamClosesTheConnection(
        long streamType,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        QuicStream stream = await raw.OpenUnidirectionalAsync(
            new byte[] { (byte)streamType },
            cancellationToken
        );

        // More than a receive window: this write can only finish after the server read the stream type, so the reset below
        // hits a stream the server identified (a reset before that is a reset of an unknown stream, which is ignored)
        await stream.WriteAsync(new byte[BulkLength], cancellationToken);
        stream.Abort(QuicAbortDirection.Write, Http3ErrorCode.NoError);

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert
            .That(close.ApplicationErrorCode)
            .IsEqualTo(Http3ErrorCode.ClosedCriticalStream);
    }

    [Test]
    [Timeout(900_000)]
    [Arguments(Http3StreamType.QPackEncoder)]
    [Arguments(Http3StreamType.QPackDecoder)]
    public async Task ZQPackResetLoopExperiment(
        long streamType,
        CancellationToken cancellationToken
    )
    {
        var report = new StringBuilder();
        var failures = 0;
        long slowest = 0;
        for (var i = 0; i < 150; i++)
        {
            while (Http3Connection.Trace.TryDequeue(out _)) { }
            var started = System.Diagnostics.Stopwatch.StartNew();
            var step = "start";
            try
            {
                await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
                await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
                    server,
                    cancellationToken
                );
                await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
                QuicStream stream = await raw.OpenUnidirectionalAsync(
                    new byte[] { (byte)streamType },
                    cancellationToken
                );
                step = "write";
                await stream.WriteAsync(new byte[BulkLength], cancellationToken);
                Http3Connection.T($"client: write of {BulkLength} completed");
                step = "abort";
                stream.Abort(QuicAbortDirection.Write, Http3ErrorCode.NoError);
                Http3Connection.T("client: abort called");
                step = "wait";
                QuicException close = await raw.WaitForCloseAsync(cancellationToken)
                    .WaitAsync(s_refusal, cancellationToken);
                Http3Connection.T($"client: closed code=0x{close.ApplicationErrorCode:X}");
                if (close.ApplicationErrorCode != Http3ErrorCode.ClosedCriticalStream)
                {
                    throw new InvalidOperationException(
                        $"wrong code 0x{close.ApplicationErrorCode:X}"
                    );
                }
            }
            catch (Exception ex)
            {
                failures++;
                report.AppendLine(
                    $"ITER {i} FAILED at step {step} after {started.ElapsedMilliseconds} ms: {ex.GetType().Name}"
                );
                foreach (var line in Http3Connection.Trace.ToArray())
                {
                    report.AppendLine("   " + line);
                }
            }

            slowest = Math.Max(slowest, started.ElapsedMilliseconds);
        }

        throw new InvalidOperationException(
            $"EXPERIMENT SUMMARY type={streamType} failures={failures}/150 slowest={slowest} ms\n{report}"
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AResetOfTheControlStreamClosesTheConnection(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // An unknown frame longer than a receive window: the write finishes only after the server read the stream type
        await raw.WriteControlFrameAsync(0x21, new byte[BulkLength], cancellationToken);
        raw.AbortControl(Http3ErrorCode.NoError);

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert
            .That(close.ApplicationErrorCode)
            .IsEqualTo(Http3ErrorCode.ClosedCriticalStream);
    }

    [Test]
    public async Task AnInvalidUtf8CloseReasonIsAMessageError()
    {
        // N9: the same code as the other malformed capsules, not H3_GENERAL_PROTOCOL_ERROR
        byte[] value = [0, 0, 0, 1, 0xFF, 0xFE];
        Http3ProtocolException? exception = await Assert
            .That(() => Capsule.DecodeClose(value))
            .Throws<Http3ProtocolException>();
        await Assert.That(exception!.ErrorCode).IsEqualTo(Http3ErrorCode.MessageError);
    }

    private static WebTransportClientOptions? Options(string name)
    {
        WebTransportClientOptions options = new();
        switch (name)
        {
            case "empty-protocol":
                options.Protocols.Add("");
                break;
            case "null-protocol":
                options.Protocols.Add(null!);
                break;
            case "long-protocol":
                options.Protocols.Add(new string('a', 257));
                break;
            case "many-protocols":
                for (int i = 0; i < 33; i++)
                {
                    options.Protocols.Add("p" + i);
                }

                break;
            case "short-hash":
                options.ServerCertificateHashes.Add(new byte[31]);
                break;
            case "null-hash":
                options.ServerCertificateHashes.Add(null!);
                break;
            case "no-pending-streams":
                options.MaxPendingIncomingStreams = 0;
                break;
            case "no-queue":
                options.ReceivedDatagramQueueCapacity = 0;
                break;
            case "no-queue-bytes":
                options.ReceivedDatagramQueueMaxBytes = 0;
                break;
            case "no-streams":
                options.MaxIncomingStreams = 0;
                break;
            case "negative-idle-timeout":
                options.IdleTimeout = TimeSpan.FromSeconds(-5);
                break;
            case "null-header-name":
                options.Headers.Add(new KeyValuePair<string, string>(null!, "1"));
                break;
            case "null-header-value":
                options.Headers.Add(new KeyValuePair<string, string>("x-a", null!));
                break;
            case "empty-header-name":
                options.Headers.Add(KeyValuePair.Create("", "1"));
                break;
            case "protocol-header":
                options.Headers.Add(KeyValuePair.Create("wt-available-protocols", "\"a\""));
                break;
            case "oversized-headers":
                for (int i = 0; i < 100; i++)
                {
                    options.Headers.Add(KeyValuePair.Create("x-" + i, new string('a', 1_000)));
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, null);
        }

        return options;
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("empty-protocol")]
    [Arguments("null-protocol")]
    [Arguments("long-protocol")]
    [Arguments("many-protocols")]
    [Arguments("short-hash")]
    [Arguments("null-hash")]
    [Arguments("no-pending-streams")]
    [Arguments("no-queue")]
    [Arguments("no-queue-bytes")]
    [Arguments("no-streams")]
    [Arguments("negative-idle-timeout")]
    [Arguments("null-header-name")]
    [Arguments("null-header-value")]
    [Arguments("empty-header-name")]
    [Arguments("protocol-header")]
    [Arguments("oversized-headers")]
    public async Task InvalidClientOptionsThrowBeforeConnecting(
        string name,
        CancellationToken cancellationToken
    )
    {
        // N8: nothing is sent and no handshake happens (the address has no listener: a connect attempt would be a
        // WebTransportException, not an ArgumentException)
        WebTransportClientOptions options = Options(name)!;
        await Assert
            .That(async () =>
                await WebTransportSession.ConnectAsync(
                    new Uri("https://127.0.0.1:1/"),
                    options,
                    cancellationToken
                )
            )
            .Throws<ArgumentException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AnInfiniteIdleTimeoutIsAccepted(CancellationToken cancellationToken)
    {
        // NB-1: the QUIC layer accepts Timeout.InfiniteTimeSpan (idle timeout off), so the options do too. Both ends are set
        // to it: the session connects and works, which it only does if the option reached the QUIC layer in a form it takes.
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { IdleTimeout = Timeout.InfiniteTimeSpan }
        );
        WebTransportClientOptions options = server.CreateClientOptions();
        options.IdleTimeout = Timeout.InfiniteTimeSpan;
        Task<WebTransportSession> connect = WebTransportSession
            .ConnectAsync(server.GetUri("/"), options, cancellationToken)
            .AsTask();
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession serverSession = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await using WebTransportSession client = await connect.WaitAsync(
            LoopbackWebTransport.Timeout,
            cancellationToken
        );

        client.SendDatagram("up"u8);
        ReadOnlyMemory<byte> received = await serverSession
            .ReceiveDatagramAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert.That(Encoding.UTF8.GetString(received.Span)).IsEqualTo("up");
        await Assert.That(client.Closed.IsCompleted).IsFalse();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task InvalidListenerOptionsThrow(CancellationToken cancellationToken)
    {
        using System.Security.Cryptography.X509Certificates.X509Certificate2 certificate =
            LoopbackCertificate.Create();
        foreach (
            WebTransportListenerOptions options in new[]
            {
                new WebTransportListenerOptions { ReceivedDatagramQueueCapacity = 0 },
                new WebTransportListenerOptions { ReceivedDatagramQueueMaxBytes = 0 },
                new WebTransportListenerOptions { MaxIncomingStreams = 0 },
                new WebTransportListenerOptions { IdleTimeout = TimeSpan.FromSeconds(-5) },
            }
        )
        {
            options.ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0);
            options.ServerCertificate = certificate;
            await Assert
                .That(async () =>
                    await WebTransportListener.ListenAsync(options, cancellationToken)
                )
                .Throws<ArgumentException>();
        }
    }
}
