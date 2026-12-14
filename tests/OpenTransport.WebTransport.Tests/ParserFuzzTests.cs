// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// A fuzz test for each parser of network input (open point Q2-Q9): 2,000 inputs per run, each a mutation of a valid input of
/// the parser (the test vectors and the captured clients), from a fixed seed, so a failure is reproduced by its seed and
/// iteration. The properties: the parser accepts the input or refuses it with the refusal it declares and no other exception,
/// and what it allocates is bounded by the size of the input, never by what the input claims.
/// </summary>
[NotInParallel]
public sealed class ParserFuzzTests
{
    private const int Iterations = 2_000;
    private const int TimeoutMs = 120_000;

    // What a synchronous parser allocates for one input: a few dozen times its size (strings, lists, a dictionary) and a fixed cost
    private static long SyncLimit(int length) => 48L * length + 48 * 1024;

    // The frame readers are asynchronous: a Debug build allocates a state machine for each of the dozen calls per frame, a frame
    // is at least two bytes, so a frame costs at most 512 bytes per byte of input; the fixed cost is small, so that a payload
    // allocated at its claimed length (64 KiB for five bytes) is far above the limit
    private static long AsyncLimit(int length) => 512L * length + 16 * 1024;

    private static readonly string[] s_structuredFields =
    [
        "\"a\", \"b c\", \"quote\\\"backslash\\\\\"",
        "\"echo\";label=\"a,b\", \"other\"",
        "\"a\";q=1;b;c=:YWJj:;d=?1;e=3.5;f=tok;g=@1;h=%\"f%c3%bcr\"",
        "\"proto\"",
    ];

    private static readonly string[] s_authorities =
    [
        "localhost",
        "127.0.0.1:4433",
        "[::1]:4433",
        "example.com:443",
        "[2001:db8::1]",
    ];

    private static readonly string[] s_huffmanTexts =
    [
        "www.example.com",
        "no-cache",
        "custom-key",
        "webtransport",
        "Mozilla/5.0 (X11; Linux x86_64)",
    ];

    private static readonly string[] s_captures =
    [
        "chrome-all-1.json",
        "firefox-all-1.json",
        "rust-wtransport-all-1.json",
        "mac-dart-all-1.json",
        "apple2-safari-d07-1.json",
        "apple2-safari-d02+07+13-1.json",
    ];

    private static readonly long[] s_varints =
    [
        0,
        63,
        64,
        16_383,
        16_384,
        1_073_741_823,
        1_073_741_824,
        (1L << 62) - 1,
    ];

    private static readonly byte[] s_interesting = [0x00, 0xFF, 0x7F, 0x80, 0xC0, 0x3F, 0x40];

    /// <summary>Mutates a valid input: flips a bit, overwrites with the values a parser tests, truncates, inserts, duplicates a slice, deletes.</summary>
    private static byte[] Mutate(Random random, byte[] seed)
    {
        List<byte> bytes = [.. seed];
        int mutations = 1 + random.Next(4);
        for (int i = 0; i < mutations; i++)
        {
            int position = bytes.Count == 0 ? 0 : random.Next(bytes.Count);
            switch (random.Next(7))
            {
                case 0 when bytes.Count > 0:
                    bytes[position] ^= (byte)(1 << random.Next(8));
                    break;
                case 1 when bytes.Count > 0:
                    bytes[position] = (byte)random.Next(256);
                    break;
                case 2 when bytes.Count > 0:
                    bytes[position] = s_interesting[random.Next(s_interesting.Length)];
                    break;
                case 3 when bytes.Count > 0:
                    bytes.RemoveRange(position, bytes.Count - position);
                    break;
                case 4:
                    byte[] insert = new byte[1 + random.Next(8)];
                    random.NextBytes(insert);
                    bytes.InsertRange(position, insert);
                    break;
                case 5 when bytes.Count > 1:
                    int length = 1 + random.Next(Math.Min(16, bytes.Count - position));
                    bytes.InsertRange(position, bytes.GetRange(position, length));
                    break;
                case 6 when bytes.Count > 0:
                    bytes.RemoveAt(position);
                    break;
            }
        }

        return [.. bytes];
    }

    /// <summary>
    /// Runs a parser over 2,000 mutations. The parser says whether it accepted the input; a refusal is an
    /// <see cref="Http3ProtocolException"/> (what the parsers declare) or a false result, and any other exception fails the test.
    /// </summary>
    private static async Task FuzzAsync(
        string name,
        int seed,
        List<byte[]> corpus,
        Func<byte[], Task<bool>> parse,
        Func<int, long> limit
    )
    {
        // The valid inputs themselves first: they are accepted, and what they allocate is within the limit
        foreach (byte[] valid in corpus)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            try
            {
                _ = await parse(valid);
            }
            catch (Http3ProtocolException) { }

            long used = GC.GetAllocatedBytesForCurrentThread() - start;
            if (used > limit(valid.Length))
            {
                throw new InvalidOperationException(
                    $"{name}: {used} bytes allocated for {valid.Length} bytes of the valid input {Convert.ToHexString(valid)}"
                );
            }
        }

        Random random = new(seed);
        int accepted = 0;
        for (int i = 0; i < Iterations; i++)
        {
            byte[] input = Mutate(random, corpus[random.Next(corpus.Count)]);
            long before = GC.GetAllocatedBytesForCurrentThread();
            try
            {
                if (await parse(input))
                {
                    accepted++;
                }
            }
            catch (Http3ProtocolException) { }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated > limit(input.Length))
            {
                throw new InvalidOperationException(
                    $"{name}: seed {seed}, iteration {i}: {allocated} bytes allocated for {input.Length} bytes of input {Convert.ToHexString(input)}"
                );
            }
        }

        // A fuzz test that refuses everything or accepts everything tests nothing
        await Assert.That(accepted).IsGreaterThan(0).Because($"{name} accepted no mutation");
        await Assert.That(accepted).IsLessThan(Iterations).Because($"{name} refused no mutation");
    }

    private static byte[] Varint(long value)
    {
        byte[] bytes = new byte[8];
        return bytes[..VariableLengthInteger.Write(bytes, value)];
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheVariableLengthIntegerDecoderRefusesOrAcceptsAndAllocatesNothing(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await FuzzAsync(
            "varint",
            seed: 1,
            [.. s_varints.Select(Varint)],
            async input =>
            {
                // TryRead never throws: it says whether the bytes are an integer
                bool complete = VariableLengthInteger.TryRead(input, out _, out _);

                // ReadAsync on a stream that ends where the input ends: a stream that ends inside an integer is a refusal
                using MemoryStream stream = new(input);
                try
                {
                    long? value = await VariableLengthInteger.ReadAsync(
                        stream,
                        CancellationToken.None
                    );
                    return value is not null && complete;
                }
                catch (EndOfStreamException)
                {
                    return false;
                }
            },
            SyncLimit
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheFrameReaderRefusesOrAcceptsAndAllocatesByWhatArrived(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] headers = Http3FrameReader.EncodeFrame(
            Http3FrameType.Headers,
            QPackEncoder.Encode(ListenerHardeningTests.ConnectFields())
        );
        byte[] settings = Http3FrameReader.EncodeFrame(
            Http3FrameType.Settings,
            Convert.FromHexString("0643E8")
        );
        byte[] goAway = Http3FrameReader.EncodeFrame(Http3FrameType.GoAway, Varint(8));
        await FuzzAsync(
            "frame reader",
            seed: 2,
            [
                headers,
                // HEADERS that claims 64 KiB and sends nothing (review finding N1)
                [0x01, 0x80, 0x01, 0x00, 0x00],
                Http3FrameReader.EncodeFrame(Http3FrameType.Data, new byte[300]),
                [.. Http3FrameReader.EncodeFrame(0x21, new byte[40]), .. headers],
                [.. settings, .. goAway],
            ],
            async input =>
            {
                using MemoryStream stream = new(input);
                Http3FrameReader reader = new(stream, new ByteBudget(1024 * 1024));
                try
                {
                    while (await reader.ReadFrameHeaderAsync(CancellationToken.None) is { } frame)
                    {
                        // The two things a caller does with a frame: read it whole or skip it
                        if (frame.Type == Http3FrameType.Headers)
                        {
                            await reader.ReadPayloadAsync(
                                frame.Length,
                                Http3Connection.MaxFieldSectionSize,
                                CancellationToken.None
                            );
                        }
                        else
                        {
                            await reader.SkipAsync(frame.Length, CancellationToken.None);
                        }
                    }

                    return true;
                }
                finally
                {
                    reader.Release();
                }
            },
            AsyncLimit
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheHeadersReaderRefusesOrAcceptsAndAllocatesByWhatArrived(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] fields = QPackEncoder.Encode(ListenerHardeningTests.ConnectFields());
        byte[] headers = Http3FrameReader.EncodeFrame(Http3FrameType.Headers, fields);
        await FuzzAsync(
            "request headers",
            seed: 3,
            [
                headers,
                [0x01, 0x80, 0x01, 0x00, 0x00],
                [.. Http3FrameReader.EncodeFrame(0x21, new byte[100]), .. headers],
                [
                    .. Http3FrameReader.EncodeFrame(0x21, []),
                    .. Http3FrameReader.EncodeFrame(0x21, []),
                    .. headers,
                ],
            ],
            async input =>
            {
                using MemoryStream stream = new(input);
                Http3FrameReader reader = new(stream, new ByteBudget(1024 * 1024));
                try
                {
                    await Http3Connection.ReadHeadersAsync(reader, null, CancellationToken.None);
                    return true;
                }
                finally
                {
                    reader.Release();
                }
            },
            AsyncLimit
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheQPackDecoderRefusesOrAcceptsAndAllocatesByTheInput(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<byte[]> corpus =
        [
            QPackEncoder.Encode(ListenerHardeningTests.ConnectFields()),
            .. s_captures.Select(file =>
                QPackEncoder.Encode(CaptureReplayTests.Capture.Load(file).RequestFields)
            ),
            QPackEncoder.Encode([
                new QPackField("x-name", "café"),
                new QPackField("accept", "*/*"),
            ]),
            // The static table, Huffman coded strings, and a literal with a long name
            [0x00, 0x00, 0xD1, 0xC1, 0x50, 0x84, 0x1D, 0x75, 0xD0, 0x62],
            [
                0x00,
                0x00,
                0x27,
                0x03,
                0x77,
                0x77,
                0x77,
                0x0B,
                0x65,
                0x78,
                0x61,
                0x6D,
                0x70,
                0x6C,
                0x65,
                0x2E,
                0x63,
                0x6F,
                0x6D,
            ],
        ];
        await FuzzAsync(
            "QPACK",
            seed: 4,
            corpus,
            input =>
            {
                QPackDecoder.Decode(input, Http3Connection.MaxFieldSectionSize);
                return Task.FromResult(true);
            },
            SyncLimit
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheHuffmanDecoderRefusesOrAcceptsAndAllocatesByTheInput(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<byte[]> corpus = [];
        foreach (string text in s_huffmanTexts)
        {
            List<byte> encoded = [];
            Huffman.Encode(Encoding.Latin1.GetBytes(text), encoded);
            corpus.Add([.. encoded]);
        }

        await FuzzAsync(
            "Huffman",
            seed: 5,
            corpus,
            input =>
            {
                Http3ProtocolTests.HuffmanDecode(input);
                return Task.FromResult(true);
            },
            SyncLimit
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheCapsuleReaderRefusesOrAcceptsAndSkipsWithoutAllocating(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] datagram = Capsule.Encode(Capsule.Datagram, "hello"u8);
        byte[] close = Capsule.EncodeClose(7, "reason");
        byte[] drain = Capsule.Encode(Capsule.DrainWebTransportSession, []);
        byte[] unknown = Capsule.Encode(0x1234, new byte[50]);
        await FuzzAsync(
            "capsules",
            seed: 6,
            [datagram, close, drain, unknown, [.. datagram, .. unknown, .. close, .. drain]],
            input =>
            {
                List<Capsule> capsules = [];
                long skip = 0;

                // In two chunks, as a stream delivers them: what the first chunk leaves is given back with the second
                int half = input.Length / 2;
                int used = Capsule.ReadCapsules(input.AsSpan(0, half), capsules, 1024, ref skip);
                byte[] rest = [.. input.AsSpan(used, half - used), .. input.AsSpan(half)];
                Capsule.ReadCapsules(rest, capsules, 1024, ref skip);
                foreach (
                    Capsule capsule in capsules.Where(capsule =>
                        capsule.Type == Capsule.CloseWebTransportSession
                    )
                )
                {
                    Capsule.DecodeClose(capsule.Value.Span);
                }

                return Task.FromResult(true);
            },
            SyncLimit
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheSettingsParserRefusesOrAcceptsAndAllocatesByTheInput(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<byte[]> corpus =
        [
            .. s_captures.Select(file => CaptureReplayTests.Capture.Load(file).SettingsPayload),
            [
                .. WebTransportDraftProfiles
                    .EncodeSettings(
                        Http3Connection.MaxFieldSectionSize,
                        WebTransportDraftProfiles.All,
                        100
                    )
                    .Skip(2),
            ],
        ];
        await FuzzAsync(
            "SETTINGS",
            seed: 7,
            corpus,
            input =>
            {
                Http3Settings settings = Http3Settings.Parse(input);
                _ = WebTransportDraftProfiles.Announced(settings, WebTransportDraftProfiles.All);
                return Task.FromResult(true);
            },
            SyncLimit
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheStructuredFieldParserAcceptsOrRefusesAndAllocatesByTheInput(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Strings are not bytes, but their mutations are: a mutated byte is a Latin-1 character. The parser returns null
        // for a field it refuses, and declares no exception.
        await FuzzAsync(
            "structured field",
            seed: 8,
            [.. s_structuredFields.Select(Encoding.Latin1.GetBytes)],
            input =>
            {
                string value = Encoding.Latin1.GetString(input);
                bool list = StructuredFieldStrings.ParseList(value) is not null;
                bool item = StructuredFieldStrings.ParseItem(value) is not null;
                return Task.FromResult(list || item);
            },
            SyncLimit
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheAuthorityValidatorAcceptsOrRefusesAndAllocatesNothing(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await FuzzAsync(
            "authority",
            seed: 9,
            [.. s_authorities.Select(Encoding.Latin1.GetBytes)],
            input =>
                Task.FromResult(
                    Http3FieldValidation.IsValidAuthority(Encoding.Latin1.GetString(input))
                ),
            SyncLimit
        );
    }
}
