using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Replays what real clients sent (the capture files under <c>Captures</c>, taken by the draft capture tool of the spec
/// repository) against the listener: the captured SETTINGS payload byte for byte, then the captured CONNECT field
/// section, encoded by the lifted QPACK encoder. The listener must answer 200 and give a usable session (a stream of each
/// kind and a datagram in each direction). What the listener does not do yet is pinned as an expected gap that cites its
/// cell in <c>spec/draft-matrix.md</c>; closing a gap makes its test fail until the marker is removed (work package Q2-2).
/// </summary>
[NotInParallel]
public sealed class CaptureReplayTests
{
    private const int TimeoutMs = 120_000;

    // Each client with the rule by which it accepts the server's SETTINGS (spec/draft-matrix.md section 4 and 9). A
    // client that did not send a CONNECT to a server it refused is refused here too, so the listener's SETTINGS are
    // checked against the rule before the request is sent.
    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("chrome-all-1.json", "chrome-158")]
    [Arguments("firefox-all-1.json", "firefox-161")]
    [Arguments("rust-wtransport-all-1.json", "wtransport-0.7.2")]
    [Arguments("mac-dart-all-1.json", "dart-0.1.0")]
    [Arguments("apple2-safari-d07-1.json", "safari-27.2-d07")]
    [Arguments("apple2-safari-d02+07+13-1.json", "safari-27.2-d02+07+13")]
    public async Task TheListenerAcceptsTheCapturedClient(
        string file,
        string client,
        CancellationToken cancellationToken
    )
    {
        Capture capture = Capture.Load(file);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ConnectAsync(server, cancellationToken);

        await raw.SendSettingsAsync(capture.SettingsPayload, cancellationToken);
        Http3Settings serverSettings = await raw.ReadServerSettingsAsync(cancellationToken);

        // The client reads the server's SETTINGS before it sends a CONNECT: the listener's SETTINGS must satisfy its rule
        await Assert
            .That(Accepts(client, serverSettings, raw.Connection.DatagramSendEnabled))
            .IsTrue()
            .Because($"{client} would refuse the SETTINGS of the listener");

        QuicStream request = await raw.SendRequestAsync(capture.RequestFields, cancellationToken);
        WebTransportSessionRequest sessionRequest = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession session = await sessionRequest.AcceptAsync(
            cancellationToken: cancellationToken
        );
        List<QPackField> response = await RawHttp3Client.ReadResponseAsync(
            request,
            cancellationToken
        );

        await Assert.That(response.Single(field => field.Name == ":status").Value).IsEqualTo("200");
        await Assert.That(sessionRequest.Path).IsEqualTo("/capture");

        // The session is usable in both directions: a bidirectional and a unidirectional stream, and a datagram each way
        await ExerciseSessionAsync(raw, request.Id, session, cancellationToken);

        // The gap every draft-02 client meets: the draft-02 reply header (matrix section 2, row 02, "Request header") is
        // not sent. Chrome, Firefox and the Dart client sent the request header and connected in the captures
        // without the reply (`draft02-no-response-header`), so the session works; the header is part of that draft.
        bool sentDraft02Header = capture.RequestFields.Any(field =>
            field.Name == "sec-webtransport-http3-draft02"
        );
        bool answeredWithDraft02Header = response.Any(field =>
            field.Name == "sec-webtransport-http3-draft"
        );
        await Assert.That(answeredWithDraft02Header).IsFalse();
        if (sentDraft02Header)
        {
            await ExpectedGapAsync(
                "spec/draft-matrix.md section 2, row 02, 'Request header': the server replies sec-webtransport-http3-draft: draft02",
                async () => await Assert.That(answeredWithDraft02Header).IsTrue()
            );
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("chrome-all-1.json")]
    [Arguments("firefox-all-1.json")]
    [Arguments("rust-wtransport-all-1.json")]
    [Arguments("mac-dart-all-1.json")]
    [Arguments("apple2-safari-d07-1.json")]
    [Arguments("apple2-safari-d02+07+13-1.json")]
    public async Task ARequestIsHeldUntilTheSettingsOfTheCapturedClientArrive(
        string file,
        CancellationToken cancellationToken
    )
    {
        // spec/draft-matrix.md section 6, rule 5: "A request is not processed before the peer's SETTINGS arrive (all
        // drafts)". The request of the capture goes first; the application does not see it until the SETTINGS of the same
        // capture are in, and then it is a session like any other (finding F9; this test pinned the gap before).
        Capture capture = Capture.Load(file);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ConnectAsync(server, cancellationToken);

        QuicStream request = await raw.SendRequestAsync(capture.RequestFields, cancellationToken);
        Task<WebTransportSessionRequest> accepting = server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .Observed();

        // Nothing is handed over while the SETTINGS are missing. The request needs a few milliseconds to be read; a request
        // that was not held would be handed over in that time, and the gate below would pass it without waiting.
        await Task.WhenAny(accepting, Task.Delay(300, cancellationToken));
        await Assert.That(accepting.IsCompleted).IsFalse();

        await raw.SendSettingsAsync(capture.SettingsPayload, cancellationToken);
        WebTransportSessionRequest sessionRequest = await accepting.WaitAsync(
            LoopbackWebTransport.Timeout,
            cancellationToken
        );
        await using WebTransportSession session = await sessionRequest.AcceptAsync(
            cancellationToken: cancellationToken
        );
        List<QPackField> response = await RawHttp3Client.ReadResponseAsync(
            request,
            cancellationToken
        );

        await Assert.That(response.Single(field => field.Name == ":status").Value).IsEqualTo("200");
        await Assert.That(sessionRequest.Path).IsEqualTo("/capture");
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheDraft15ProtocolTokenIsAnsweredWith501Today(
        CancellationToken cancellationToken
    )
    {
        // spec/draft-matrix.md section 2, rows 15 to 17: the CONNECT token is `webtransport-h3`. The listener serves
        // `webtransport` only and says 501 to anything else (work package Q2-2 adds the later lines).
        Capture capture = Capture.Load("chrome-all-1.json");
        List<QPackField> fields =
        [
            .. capture.RequestFields.Select(field =>
                field.Name == ":protocol" ? new QPackField(":protocol", "webtransport-h3") : field
            ),
        ];
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ConnectAsync(server, cancellationToken);
        await raw.SendSettingsAsync(capture.SettingsPayload, cancellationToken);

        QuicStream request = await raw.SendRequestAsync(fields, cancellationToken);
        List<QPackField> response = await RawHttp3Client.ReadResponseAsync(
            request,
            cancellationToken
        );

        await Assert.That(response.Single(field => field.Name == ":status").Value).IsEqualTo("501");
        await ExpectedGapAsync(
            "spec/draft-matrix.md section 2, rows 15 to 17: ':protocol' is webtransport-h3 from draft 15 and the server speaks it",
            async () =>
                await Assert
                    .That(response.Single(field => field.Name == ":status").Value)
                    .IsEqualTo("200")
        );
    }

    private static async Task ExerciseSessionAsync(
        RawHttp3Client raw,
        long sessionId,
        WebTransportSession session,
        CancellationToken cancellationToken
    )
    {
        // A bidirectional WebTransport stream: signal 0x41, the session id, then data
        QuicStream bidirectional = await raw.Connection.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );
        await using (bidirectional)
        {
            await bidirectional.WriteAsync(
                RawHttp3Client.WebTransportStreamStart(
                    Http3FrameType.WebTransportStream,
                    sessionId,
                    "bidi-hello"u8
                ),
                completeWrites: true,
                cancellationToken
            );
            await using WebTransportStream accepted = await session
                .AcceptStreamAsync(cancellationToken)
                .AsTask()
                .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
            await Assert.That(await ReadToEndAsync(accepted)).IsEqualTo("bidi-hello");
        }

        // A unidirectional WebTransport stream: type 0x54, the session id, then data
        await using (
            QuicStream unidirectional = await raw.OpenUnidirectionalAsync(
                RawHttp3Client.WebTransportStreamStart(
                    Http3StreamType.WebTransport,
                    sessionId,
                    "uni-hello"u8
                ),
                cancellationToken
            )
        )
        {
            unidirectional.CompleteWrites();
            await using WebTransportStream accepted = await session
                .AcceptStreamAsync(cancellationToken)
                .AsTask()
                .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
            await Assert.That(await ReadToEndAsync(accepted)).IsEqualTo("uni-hello");
        }

        // A datagram client to server: the quarter stream id, then the payload
        await Assert.That(raw.Connection.DatagramSendEnabled).IsTrue();
        byte[] quarter = new byte[8];
        int quarterLength = VariableLengthInteger.Write(quarter, sessionId / 4);
        raw.Connection.SendDatagram(Concat([], quarter.AsMemory(0, quarterLength), "dg-up"u8).Span);
        ReadOnlyMemory<byte> received = await session
            .ReceiveDatagramAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert.That(Encoding.UTF8.GetString(received.Span)).IsEqualTo("dg-up");

        // and server to client
        session.SendDatagram("dg-down"u8);
        byte[] buffer = new byte[ushort.MaxValue];
        int count = await raw
            .Connection.ReceiveDatagramAsync(buffer, cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert
            .That(
                VariableLengthInteger.TryRead(
                    buffer.AsSpan(0, count),
                    out long quarterId,
                    out int read
                )
            )
            .IsTrue();
        await Assert.That(quarterId).IsEqualTo(sessionId / 4);
        await Assert.That(Encoding.UTF8.GetString(buffer, read, count - read)).IsEqualTo("dg-down");
    }

    private static Task<RawHttp3Client> ConnectAsync(
        LoopbackWebTransport server,
        CancellationToken cancellationToken
    ) =>
        RawHttp3Client.ConnectAsync(
            server.Listener.LocalEndPoint,
            System.Security.Cryptography.SHA256.HashData(server.Certificate.RawData),
            cancellationToken
        );

    // The rules are the ones of spec/draft-matrix.md sections 4 and 9 (captured) and are the same for every capture file
    // of a client. wtransport reads no server SETTINGS at all (section 3).
    private static bool Accepts(string client, Http3Settings server, bool quicDatagrams)
    {
        bool draft02 =
            server.Get(Http3SettingsIdentifier.EnableWebTransport) == 1
            && (
                server.Get(Http3SettingsIdentifier.H3Datagram) == 1
                || server.Get(Http3SettingsIdentifier.H3DatagramDraft04) == 1
            );
        bool connectProtocol = server.Get(Http3SettingsIdentifier.EnableConnectProtocol) == 1;
        return client switch
        {
            "chrome-158" => draft02,
            "firefox-161" or "dart-0.1.0" => draft02 && connectProtocol && quicDatagrams,
            "wtransport-0.7.2" => true,
            _ when client.StartsWith("safari-", StringComparison.Ordinal) => server.Get(
                Http3SettingsIdentifier.H3Datagram
            ) == 1
                && server.Get(Http3SettingsIdentifier.WebTransportMaxSessionsDraft07) >= 1
                && connectProtocol
                && server.Get(0x2B61) is null
                && server.Get(0x2B64) is null
                && server.Get(0x2B65) is null,
            _ => throw new ArgumentOutOfRangeException(nameof(client), client, null),
        };
    }

    /// <summary>
    /// Runs the assertion of the behaviour the matrix asks for and expects it to fail today: the test passes while the gap
    /// exists and fails when the gap is closed, so that the marker is removed together with the fix.
    /// </summary>
    internal static async Task ExpectedGapAsync(string matrixCell, Func<Task> desired)
    {
        try
        {
            await desired();
        }
        catch (TUnit.Assertions.Exceptions.AssertionException)
        {
            return;
        }

        throw new InvalidOperationException($"The gap is closed, remove its marker: {matrixCell}");
    }

    private static ReadOnlyMemory<byte> Concat(
        ReadOnlySpan<byte> first,
        ReadOnlyMemory<byte> second,
        ReadOnlySpan<byte> third
    )
    {
        byte[] result = new byte[first.Length + second.Length + third.Length];
        first.CopyTo(result);
        second.Span.CopyTo(result.AsSpan(first.Length));
        third.CopyTo(result.AsSpan(first.Length + second.Length));
        return result;
    }

    private static async Task<string> ReadToEndAsync(Stream stream)
    {
        using StreamReader reader = new(stream, Encoding.UTF8, leaveOpen: true);
        return await reader.ReadToEndAsync().WaitAsync(LoopbackWebTransport.Timeout);
    }

    /// <summary>The parts of a capture file the replay needs.</summary>
    internal sealed record Capture(byte[] SettingsPayload, List<QPackField> RequestFields)
    {
        internal static Capture Load(string file)
        {
            using JsonDocument document = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Captures", file))
            );
            JsonElement root = document.RootElement;
            byte[] settings = Convert.FromHexString(
                root.GetProperty("peerSettingsPayloadHex").GetString()!
            );
            List<QPackField> fields =
            [
                .. root.GetProperty("requestHeaders")
                    .EnumerateArray()
                    .Select(field => new QPackField(
                        field.GetProperty("name").GetString()!,
                        field.GetProperty("value").GetString()!
                    )),
            ];
            return new Capture(settings, fields);
        }
    }
}
