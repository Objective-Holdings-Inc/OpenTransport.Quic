// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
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
/// kind and a datagram in each direction), speak the draft line the client speaks, answer the SETTINGS with the codepoints of
/// that line only, and echo the draft-02 header to the clients that send it (work package Q2-2 closed the gaps the first version
/// of these tests pinned).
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
    [Arguments("chrome-all-1.json", "chrome-158", WebTransportDraft.Draft02, true)]
    [Arguments("firefox-all-1.json", "firefox-161", WebTransportDraft.Draft02, true)]
    [Arguments("rust-wtransport-all-1.json", "wtransport-0.7.2", WebTransportDraft.Draft07, false)]
    [Arguments("mac-dart-all-1.json", "dart-0.1.0", WebTransportDraft.Draft02, true)]
    [Arguments("apple2-safari-d07-1.json", "safari-27.2-d07", WebTransportDraft.Draft13, false)]
    [Arguments(
        "apple2-safari-d02+07+13-1.json",
        "safari-27.2-d02+07+13",
        WebTransportDraft.Draft13,
        false
    )]
    public async Task TheListenerAcceptsTheCapturedClient(
        string file,
        string client,
        WebTransportDraft expectedDraft,
        bool expectsDraftHeader,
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

        // The listener sends its static frame: no flow-control setting (Safari refuses them, matrix section 9) and no setting of the
        // opt-in lines 15 and 17
        await Assert
            .That(PresentWebTransportSettings(serverSettings))
            .IsEquivalentTo(SettingsOf(expectedDraft, client));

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

        // The line the client speaks is the line of the session
        await Assert.That(sessionRequest.Draft).IsEqualTo(expectedDraft);
        await Assert.That(session.Draft).IsEqualTo(expectedDraft);

        // The draft-02 reply header (matrix section 2, row 02, "Request header") goes to the clients that sent the request header
        // and to nobody else
        bool sentDraft02Header = capture.RequestFields.Any(field =>
            field.Name == "sec-webtransport-http3-draft02"
        );
        await Assert.That(sentDraft02Header).IsEqualTo(expectsDraftHeader);
        string[] replyHeaders =
        [
            .. response
                .Where(field => field.Name == "sec-webtransport-http3-draft")
                .Select(field => field.Value),
        ];
        string[] expectedReply = expectsDraftHeader ? ["draft02"] : [];
        await Assert.That(replyHeaders).IsEquivalentTo(expectedReply);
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

    internal static async Task ExerciseSessionAsync(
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

    private static readonly long[] s_webTransportSettings =
    [
        Http3SettingsIdentifier.H3Datagram,
        Http3SettingsIdentifier.H3DatagramDraft04,
        Http3SettingsIdentifier.EnableWebTransport,
        Http3SettingsIdentifier.WebTransportMaxSessionsDraft04,
        Http3SettingsIdentifier.WebTransportMaxSessionsDraft06,
        Http3SettingsIdentifier.WebTransportMaxSessionsDraft07,
        Http3SettingsIdentifier.WebTransportMaxSessions,
        Http3SettingsIdentifier.WebTransportEnabledDraft15,
        Http3SettingsIdentifier.WebTransportEnabledDraft17,
        Http3SettingsIdentifier.WebTransportInitialMaxData,
        Http3SettingsIdentifier.WebTransportInitialMaxStreamsUni,
        Http3SettingsIdentifier.WebTransportInitialMaxStreamsBidi,
    ];

    // The datagram and WebTransport settings of the settings, as "id=value"
    private static string[] PresentWebTransportSettings(Http3Settings settings) =>
        [
            .. s_webTransportSettings
                .Where(identifier => settings.Get(identifier) is not null)
                .Select(identifier => $"0x{identifier:x}={settings.Get(identifier)}"),
        ];

    // The listener sends the same static frame to every client (it has no flow-control line, so it does not wait for the SETTINGS of
    // the peer, RFC 9114 section 7.2.4.2): the union of the settings of its three default lines (02, 07, 13), which are the
    // codepoints of the captures. Each captured client accepts it by the matrix rules checked in Accepts: Chrome, Firefox and the Dart
    // client need the draft-02 enable setting and a datagram setting, Safari needs 0x33 and 0xc671706a with a value of at least 1
    // and no flow-control setting. The session-limit settings say 1 because the draft-13 line is on and flow control is not
    // implemented; 1 and 1 is what Safari is captured accepting (`apple2-safari-d07+13`). The 04 and 06 lines are opt-in because
    // their codepoints are in no capture (open point Q2-Q25).
    private static string[] SettingsOf(WebTransportDraft draft, string client) =>
        draft is WebTransportDraft.Draft02 or WebTransportDraft.Draft07 or WebTransportDraft.Draft13
            ? ["0x33=1", "0xffd277=1", "0x2b603742=1", "0xc671706a=1", "0x14e9cd29=1"]
            : throw new ArgumentOutOfRangeException(nameof(client), client, null);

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
