// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.WebTransport.Http3;
using TUnit.Core;

namespace OpenTransport.Quic.AllocationTests;

/// <summary>
/// Allocation gates of the parsers of network input, measured on the calling thread after a warm-up. The limits are in
/// <see cref="AllocationBudgets"/>; a path that is allocation free is held to exactly 0 bytes.
/// </summary>
[NotInParallel]
[OptimizedLibraries]
public sealed class ParserAllocationTests
{
    [Test]
    public async Task VariableLengthIntegerReadAndWriteAllocateNothing()
    {
        byte[] encoded = new byte[8];
        double perCall = AllocationMeter.PerCallOnThread(() =>
        {
            VariableLengthInteger.Write(encoded, 494_878_333);
            VariableLengthInteger.TryRead(encoded, out _, out _);
        });
        await AllocationMeter.CheckAsync(
            "variable-length integer write and read",
            perCall,
            AllocationBudgets.VariableLengthInteger
        );
    }

    [Test]
    public async Task ADataFrameIsParsedFromTheBufferWithoutAllocating()
    {
        // One DATA frame of 1,000 bytes, served over and over: a header read and the payload read as buffer segments
        byte[] frame = Http3FrameReader.EncodeFrame(Http3FrameType.Data, new byte[1000]);
        var reader = new Http3FrameReader(new PatternStream(frame));
        double perCall = AllocationMeter.PerCallOnThread(() => ParseDataFrame(reader));
        await AllocationMeter.CheckAsync(
            "DATA frame header and payload segments",
            perCall,
            AllocationBudgets.DataFrame
        );
    }

    [Test]
    public async Task AFrameHeaderThatIsBufferedIsReadWithoutAllocating()
    {
        byte[] frame = Http3FrameReader.EncodeFrame(Http3FrameType.Data, new byte[1000]);
        var reader = new Http3FrameReader(new PatternStream(frame));
        double perCall = AllocationMeter.PerCallOnThread(() =>
        {
            // A frame header can straddle the end of the buffer; then more bytes are read and the header is read again
            long length;
            while (!reader.TryReadFrameHeader(out _, out length))
            {
                Completed(reader.WaitForDataAsync(CancellationToken.None));
            }

            Completed(reader.SkipAsync(length, CancellationToken.None));
        });
        await AllocationMeter.CheckAsync(
            "buffered frame header and skip",
            perCall,
            AllocationBudgets.BufferedFrameHeader
        );
    }

    [Test]
    public async Task TheHeadersPayloadOfTheCapturedRequestIsReadIntoOneArray()
    {
        byte[] frame = Http3FrameReader.EncodeFrame(
            Http3FrameType.Headers,
            CapturedChrome.FieldSection
        );
        var reader = new Http3FrameReader(new PatternStream(frame));
        double perCall = AllocationMeter.PerCallOnThread(() =>
        {
            (long Type, long Length)? header = Completed(
                reader.ReadFrameHeaderAsync(CancellationToken.None)
            );
            Completed(
                reader.ReadPayloadAsync(header!.Value.Length, 16 * 1024, CancellationToken.None)
            );
        });
        await AllocationMeter.CheckAsync(
            "HEADERS frame header and payload array",
            perCall,
            AllocationBudgets.HeadersFramePayload
        );
    }

    [Test]
    public async Task TheSettingsOfTheCapturedBrowserAreParsedIntoOneObject()
    {
        byte[] payload = CapturedChrome.SettingsPayload;
        double perCall = AllocationMeter.PerCallOnThread(() => Http3Settings.Parse(payload));
        await AllocationMeter.CheckAsync(
            "SETTINGS parse of the captured browser payload",
            perCall,
            AllocationBudgets.SettingsParse
        );
    }

    [Test]
    public async Task TheCapturedConnectFieldSectionIsDecoded()
    {
        byte[] fieldSection = CapturedChrome.FieldSection;
        double perCall = AllocationMeter.PerCallOnThread(() =>
            QPackDecoder.Decode(fieldSection, maxFieldSectionSize: 16 * 1024)
        );
        await AllocationMeter.CheckAsync(
            "QPACK decode of the captured CONNECT field section",
            perCall,
            AllocationBudgets.QPackDecodeConnect
        );
    }

    [Test]
    public async Task ADatagramCapsuleIsParsedIntoOneCopyOfItsValue()
    {
        // One DATAGRAM capsule of 1,200 bytes; the list is reused, as a connection reuses its own
        byte[] capsule = Capsule.Encode(Capsule.Datagram, new byte[1200]);
        var capsules = new List<Capsule>(1);
        double perCall = AllocationMeter.PerCallOnThread(() =>
        {
            capsules.Clear();
            long skipRemaining = 0;
            Capsule.ReadCapsules(capsule, capsules, 64 * 1024, ref skipRemaining);
        });
        await AllocationMeter.CheckAsync(
            "DATAGRAM capsule of 1,200 bytes",
            perCall,
            AllocationBudgets.DatagramCapsule
        );
    }

    [Test]
    public async Task AnUnknownCapsuleIsSkippedWithoutAllocating()
    {
        byte[] capsule = Capsule.Encode(0x1234, new byte[1200]);
        var capsules = new List<Capsule>(1);
        double perCall = AllocationMeter.PerCallOnThread(() =>
        {
            capsules.Clear();
            long skipRemaining = 0;
            Capsule.ReadCapsules(capsule, capsules, 64 * 1024, ref skipRemaining);
        });
        await AllocationMeter.CheckAsync(
            "unknown capsule of 1,200 bytes",
            perCall,
            AllocationBudgets.UnknownCapsule
        );
    }

    [Test]
    public async Task ACloseCapsuleIsDecodedIntoItsReasonString()
    {
        byte[] value = new byte[4 + 5];
        BinaryPrimitives.WriteUInt32BigEndian(value, 7);
        "going"u8.CopyTo(value.AsSpan(4));
        double perCall = AllocationMeter.PerCallOnThread(() => Capsule.DecodeClose(value));
        await AllocationMeter.CheckAsync(
            "CLOSE_WEBTRANSPORT_SESSION decode",
            perCall,
            AllocationBudgets.CloseCapsule
        );
    }

    // The parsers are asynchronous but the stream serves its bytes at once, so every call completes before it returns
    private static T Completed<T>(ValueTask<T> task) =>
        task.IsCompletedSuccessfully
            ? task.Result
            : throw new InvalidOperationException("The call did not complete synchronously.");

    private static void Completed(ValueTask task)
    {
        if (!task.IsCompletedSuccessfully)
        {
            throw new InvalidOperationException("The call did not complete synchronously.");
        }

        task.GetAwaiter().GetResult();
    }

    private static void ParseDataFrame(Http3FrameReader reader)
    {
        (long Type, long Length)? header = Completed(
            reader.ReadFrameHeaderAsync(CancellationToken.None)
        );
        long remaining = header!.Value.Length;
        while (remaining > 0)
        {
            ReadOnlyMemory<byte> segment = Completed(
                reader.ReadPayloadSegmentAsync(remaining, CancellationToken.None)
            );
            remaining -= segment.Length;
        }
    }
}
