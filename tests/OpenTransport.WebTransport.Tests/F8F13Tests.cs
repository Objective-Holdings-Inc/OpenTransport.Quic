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
/// Findings F8 (the parameters of a structured field are parsed, not skipped) and F13 (a capsule of a type nobody knows is
/// skipped whatever its size, RFC 9297 section 3.2, and is never buffered).
/// </summary>
[NotInParallel]
public sealed class F8F13Tests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    [Test]
    [Arguments("\"a\";q=1")]
    [Arguments("\"a\";b")]
    [Arguments("\"a\";b;c")]
    [Arguments("\"a\"; b=1; c=-2; d=3.5; e=\"x,y\"; f=tok; g=:YWJj:; h=?1; i=?0; j=@1659578233")]
    [Arguments("\"a\";*k=1;a-b.c_d*=2")]
    [Arguments("\"a\";d=%\"f%c3%bcr\"")]
    public async Task AParameterThatIsAStructuredFieldParameterIsAccepted(string value)
    {
        await Assert.That(StructuredFieldStrings.ParseItem(value)).IsEqualTo("a");
        await Assert
            .That(StructuredFieldStrings.ParseList(value + ", \"b\""))
            .IsEquivalentTo(["a", "b"]);
    }

    // RFC 9651 section 4.2: "a";;;== was accepted as a
    [Test]
    [Arguments("\"a\";;;==")]
    [Arguments("\"a\";=1")]
    [Arguments("\"a\";B=1")] // a key is lowercase
    [Arguments("\"a\";1k=1")]
    [Arguments("\"a\";x=")]
    [Arguments("\"a\";x=1y")]
    [Arguments("\"a\";x=1.")]
    [Arguments("\"a\";x=1.2345")] // at most three fractional digits
    [Arguments("\"a\";x=1234567890123456")] // at most 15 digits
    [Arguments("\"a\";x=\"unterminated")]
    [Arguments("\"a\";x=:not base64!:")]
    [Arguments("\"a\";x=:YWJj")]
    [Arguments("\"a\";x=?2")]
    [Arguments("\"a\";x=@")]
    [Arguments("\"a\";x=%\"bad%4\"")]
    [Arguments("\"a\";x=1;")]
    [Arguments("\"a\";x=\"v\"\"")]
    [Arguments("\"a\" ;x=1")]
    public async Task AParameterThatIsNotAStructuredFieldParameterRefusesTheField(string value)
    {
        await Assert.That(StructuredFieldStrings.ParseItem(value)).IsNull();
        await Assert.That(StructuredFieldStrings.ParseList(value + ", \"b\"")).IsNull();
        await Assert.That(StructuredFieldStrings.ParseList(value)).IsNull();
    }

    [Test]
    public async Task ASkippedCapsuleIsNeverBufferedWhateverItsSizeAndItsStateSurvivesTheChunks()
    {
        // An unknown capsule of 100,000 bytes, with a header in the first chunk and a limit of 1,024 for the capsules that are
        // read: the capsule after it is read
        byte[] unknown = Capsule.Encode(0x1234, new byte[100_000]);
        byte[] drain = Capsule.Encode(Capsule.DrainWebTransportSession, []);
        byte[] all = [.. unknown, .. drain];
        List<Capsule> capsules = [];
        long skip = 0;

        long consumed = 0;
        for (int offset = 0; offset < all.Length; offset += 4_000)
        {
            ReadOnlySpan<byte> chunk = all.AsSpan(offset, Math.Min(4_000, all.Length - offset));
            consumed += Capsule.ReadCapsules(chunk, capsules, 1_024, ref skip);
        }

        await Assert.That(consumed).IsEqualTo(all.Length);
        await Assert.That(capsules.Single().Type).IsEqualTo(Capsule.DrainWebTransportSession);
        await Assert.That(skip).IsEqualTo(0);
    }

    [Test]
    public async Task AKnownCapsuleThatIsTooLargeIsStillExcessiveLoad()
    {
        // A CLOSE capsule has a size the protocol bounds; it is not a capsule to skip
        byte[] huge = Capsule.Encode(Capsule.CloseWebTransportSession, new byte[2_000]);
        long skip = 0;
        Http3ProtocolException? exception = await Assert
            .That(() => Capsule.ReadCapsules(huge, [], 1_024, ref skip))
            .Throws<Http3ProtocolException>();
        await Assert.That(exception!.ErrorCode).IsEqualTo(Http3ErrorCode.ExcessiveLoad);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ALargeCapsuleOfAnUnknownTypeIsSkippedAndTheSessionLives(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        // 200,000 bytes of a capsule type that is not defined, in one DATA frame, then a DRAIN capsule to know it was read
        await request.WriteAsync(
            Http3FrameReader.EncodeFrame(
                Http3FrameType.Data,
                Capsule.Encode(0x1234, new byte[200_000])
            ),
            cancellationToken
        );
        await request.WriteAsync(
            Http3FrameReader.EncodeFrame(
                Http3FrameType.Data,
                Capsule.Encode(Capsule.DrainWebTransportSession, [])
            ),
            cancellationToken
        );

        await session.Draining.WaitAsync(s_refusal, cancellationToken);
        await Assert.That(session.Closed.IsCompleted).IsFalse();

        // Nothing of it is held: the connection holds its buffers and nothing more
        await Assert.That(server.Listener.InFlightBytes).IsLessThan(64 * 1024);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ACapsuleThatEndsTheStreamInsideASkippedCapsuleIsAMessageError(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        byte[] capsule = Capsule.Encode(0x1234, new byte[1_000]);
        await request.WriteAsync(
            Http3FrameReader.EncodeFrame(Http3FrameType.Data, capsule.AsSpan(0, 500)),
            completeWrites: true,
            cancellationToken
        );

        WebTransportException? exception = await Assert
            .That(async () => await session.Closed.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.ProtocolError);
    }
}
