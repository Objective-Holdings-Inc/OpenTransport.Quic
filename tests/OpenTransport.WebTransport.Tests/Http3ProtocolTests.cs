// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path tests/Meziantou.Framework.WebTransport.Tests/Http3ProtocolTests.cs.
// See THIRD-PARTY-NOTICES.md.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

public sealed class Http3ProtocolTests
{
    // RFC 9000, Appendix A.1
    [Test]
    [Arguments("c2197c5eff14e88c", 151288809941952652L)]
    [Arguments("9d7f3e7d", 494878333L)]
    [Arguments("7bbd", 15293L)]
    [Arguments("25", 37L)]
    [Arguments("4025", 37L)]
    public async Task VariableLengthIntegerRead(string hex, long expected)
    {
        byte[] bytes = Convert.FromHexString(hex);
        await Assert
            .That(VariableLengthInteger.TryRead(bytes, out long value, out int length))
            .IsTrue();
        await Assert.That(value).IsEqualTo(expected);
        await Assert.That(length).IsEqualTo(bytes.Length);
    }

    [Test]
    [Arguments(0L)]
    [Arguments(63L)]
    [Arguments(64L)]
    [Arguments(16383L)]
    [Arguments(16384L)]
    [Arguments(1073741823L)]
    [Arguments(1073741824L)]
    [Arguments((1L << 62) - 1)]
    public async Task VariableLengthIntegerRoundTrip(long value)
    {
        byte[] buffer = new byte[8];
        int length = VariableLengthInteger.Write(buffer, value);
        await Assert.That(length).IsEqualTo(VariableLengthInteger.GetEncodedLength(value));
        await Assert
            .That(
                VariableLengthInteger.TryRead(
                    buffer.AsSpan(0, length),
                    out long read,
                    out int readLength
                )
            )
            .IsTrue();
        await Assert.That(read).IsEqualTo(value);
        await Assert.That(readLength).IsEqualTo(length);
        await Assert
            .That(VariableLengthInteger.TryRead(buffer.AsSpan(0, length - 1), out _, out _))
            .IsFalse();
    }

    // RFC 7541, Appendix C.4
    [Test]
    [Arguments("www.example.com", "f1e3c2e5f23a6ba0ab90f4ff")]
    [Arguments("no-cache", "a8eb10649cbf")]
    [Arguments("custom-key", "25a849e95ba97d7f")]
    [Arguments("custom-value", "25a849e95bb8e8b4bf")]
    public async Task HuffmanRoundTrip(string value, string hex)
    {
        List<byte> encoded = [];
        Huffman.Encode(Encoding.ASCII.GetBytes(value), encoded);
        await Assert.That(Convert.ToHexStringLower([.. encoded])).IsEqualTo(hex);
        await Assert
            .That(Encoding.ASCII.GetString(HuffmanDecode(Convert.FromHexString(hex))))
            .IsEqualTo(value);
    }

    internal static byte[] HuffmanDecode(byte[] encoded)
    {
        byte[] decoded = new byte[Huffman.GetMaxDecodedLength(encoded.Length)];
        return decoded[..Huffman.Decode(encoded, decoded)];
    }

    [Test]
    public async Task HuffmanAllBytes()
    {
        byte[] value = [.. Enumerable.Range(0, 256).Select(i => (byte)i)];
        List<byte> encoded = [];
        Huffman.Encode(value, encoded);
        await Assert.That(encoded).Count().IsEqualTo(Huffman.GetEncodedLength(value));
        await Assert.That(HuffmanDecode([.. encoded])).IsEquivalentTo(value);
    }

    [Test]
    [Arguments("ff")] // 8 bits of padding
    [Arguments("f1e3c2e5f23a6ba0ab90f4fe")] // padding with a 0 bit
    [Arguments("fffffffc")] // EOS (30 bits of ones)
    public async Task HuffmanInvalid(string hex)
    {
        await Assert
            .That(() => HuffmanDecode(Convert.FromHexString(hex)))
            .Throws<Http3ProtocolException>();
    }

    // RFC 9204, Appendix B.1
    [Test]
    public async Task QPackDecodeLiteralWithNameReference()
    {
        List<QPackField> fields = QPackDecoder.Decode(
            Convert.FromHexString("0000510b2f696e6465782e68746d6c"),
            1024
        );
        await Assert.That(fields).IsEquivalentTo([new QPackField(":path", "/index.html")]);
    }

    [Test]
    public async Task QPackRoundTrip()
    {
        QPackField[] fields =
        [
            new(":method", "CONNECT"), // exact match in the static table
            new(":protocol", "webtransport"),
            new(":scheme", "https"),
            new(":authority", "example.com:4433"), // name match
            new(":path", "/echo?query=1"),
            new("origin", "https://example.com"),
            new("x-custom", "value with spaces"), // literal name
            new("wt-available-protocols", "\"a\", \"b\""),
            new("empty", ""),
        ];

        byte[] encoded = QPackEncoder.Encode(fields);
        await Assert.That(encoded[2]).IsEqualTo((byte)(0xC0 | 15)); // :method CONNECT is the entry 15 of the static table
        await Assert.That(QPackDecoder.Decode(encoded, 64 * 1024)).IsEquivalentTo(fields);
    }

    [Test]
    [Arguments("0100")] // Required Insert Count 1
    [Arguments("000080")] // Indexed field line, dynamic table
    [Arguments("000010")] // Indexed field line with post-base index
    [Arguments("000040")] // Literal field line with dynamic name reference
    [Arguments("0000ff3f")] // Static index out of range (63 + 63 = 126)
    [Arguments("0000510b2f696e64")] // Truncated value
    [Arguments("0000ffffffffffffffffff7f")] // Static index whose 9th continuation byte overflows a 64-bit integer
    [Arguments("000027ffffffffffffffff7f")] // Literal name length whose 9th continuation byte overflows a 64-bit integer
    public async Task QPackInvalid(string hex)
    {
        await Assert
            .That(() => QPackDecoder.Decode(Convert.FromHexString(hex), 1024))
            .Throws<Http3ProtocolException>();
    }

    [Test]
    public async Task QPackFieldSectionTooLarge()
    {
        byte[] encoded = QPackEncoder.Encode([new QPackField("x-large", new string('a', 100))]);
        Http3ProtocolException? exception = await Assert
            .That(() => QPackDecoder.Decode(encoded, 100))
            .Throws<Http3ProtocolException>();
        await Assert.That(exception!.ErrorCode).IsEqualTo(Http3ErrorCode.ExcessiveLoad);
    }

    [Test]
    [Arguments(0u, 0x52E4A40FA8DBL)]
    [Arguments(0x1Du, 0x52E4A40FA8DBL + 0x1D)]
    [Arguments(0x1Eu, 0x52E4A40FA8DBL + 0x1F)]
    [Arguments(uint.MaxValue, 0x52E5AC983162L)]
    public async Task WebTransportErrorCodeMapping(uint errorCode, long http3ErrorCode)
    {
        await Assert
            .That(Http3ErrorCode.FromWebTransportErrorCode(errorCode))
            .IsEqualTo(http3ErrorCode);
        await Assert
            .That(Http3ErrorCode.ToWebTransportErrorCode(http3ErrorCode))
            .IsEqualTo(errorCode);
    }

    [Test]
    public async Task WebTransportErrorCodeSkipsReservedCodes()
    {
        for (uint errorCode = 0; errorCode < 1000; errorCode++)
        {
            long http3ErrorCode = Http3ErrorCode.FromWebTransportErrorCode(errorCode);
            await Assert.That((http3ErrorCode - 0x21) % 0x1F).IsNotEqualTo(0);
            await Assert
                .That(Http3ErrorCode.ToWebTransportErrorCode(http3ErrorCode))
                .IsEqualTo(errorCode);
        }

        await Assert.That(Http3ErrorCode.ToWebTransportErrorCode(0x52E4A40FA8DBL + 0x1E)).IsNull(); // reserved: 0x1f * N + 0x21
        await Assert.That(Http3ErrorCode.ToWebTransportErrorCode(Http3ErrorCode.NoError)).IsNull();
        await Assert.That(Http3ErrorCode.ToWebTransportErrorCode(0x52E5AC983163L)).IsNull();
    }

    [Test]
    public async Task StructuredFieldStringsRoundTrip()
    {
        string serialized = StructuredFieldStrings.SerializeList([
            "a",
            "b c",
            "quote\"backslash\\",
        ]);
        await Assert.That(serialized).IsEqualTo("\"a\", \"b c\", \"quote\\\"backslash\\\\\"");
        await Assert
            .That(StructuredFieldStrings.ParseList(serialized))
            .IsEquivalentTo(["a", "b c", "quote\"backslash\\"]);
        await Assert
            .That(StructuredFieldStrings.ParseItem(" \"proto\";param=1 "))
            .IsEqualTo("proto");

        // A comma or an escaped quote inside a quoted parameter value does not end the member
        await Assert
            .That(StructuredFieldStrings.ParseList("\"echo\";label=\"a,b\", \"other\""))
            .IsEquivalentTo(["echo", "other"]);
        await Assert
            .That(StructuredFieldStrings.ParseList("\"echo\";label=\"a\\\",b\";x=1, \"other\""))
            .IsEquivalentTo(["echo", "other"]);
        await Assert
            .That(StructuredFieldStrings.ParseItem("\"echo\";label=\"a,b\""))
            .IsEqualTo("echo");
        await Assert.That(StructuredFieldStrings.ParseItem("token")).IsNull();
        await Assert.That(StructuredFieldStrings.ParseList("\"a\",")).IsNull();
        await Assert.That(StructuredFieldStrings.ParseList("")!).IsEmpty();
    }

    [Test]
    public async Task CapsuleClose()
    {
        byte[] encoded = Capsule.EncodeClose(42, "bye");
        List<Capsule> capsules = [];

        // A truncated capsule is not read until it is complete
        long skip = 0;
        await Assert
            .That(
                Capsule.ReadCapsules(
                    encoded.AsSpan(0, encoded.Length - 1),
                    capsules,
                    1024,
                    ref skip
                )
            )
            .IsEqualTo(0);
        await Assert
            .That(Capsule.ReadCapsules(encoded, capsules, 1024, ref skip))
            .IsEqualTo(encoded.Length);
        Capsule capsule = capsules.Single();
        await Assert.That(capsule.Type).IsEqualTo(Capsule.CloseWebTransportSession);
        await Assert.That(Capsule.DecodeClose(capsule.Value.Span)).IsEqualTo((42u, "bye"));

        await Assert
            .That(() => Capsule.EncodeClose(0, new string('a', 1025)))
            .Throws<ArgumentException>();
        await Assert.That(() => Capsule.DecodeClose([0, 0, 0])).Throws<Http3ProtocolException>();
    }

    [Test]
    public async Task SettingsParse()
    {
        byte[] settings = WebTransportDraftProfiles.EncodeSettings(
            1000,
            [WebTransportDraftProfiles.ForDraftNumber(7)!],
            sessionLimit: 10
        );
        await Assert
            .That(VariableLengthInteger.TryRead(settings, out long type, out int typeLength))
            .IsTrue();
        await Assert.That(type).IsEqualTo(Http3FrameType.Settings);
        await Assert
            .That(
                VariableLengthInteger.TryRead(
                    settings.AsSpan(typeLength),
                    out long length,
                    out int lengthLength
                )
            )
            .IsTrue();
        Http3Settings parsed = Http3Settings.Parse(
            settings.AsSpan(typeLength + lengthLength, (int)length)
        );
        await Assert
            .That(WebTransportDraftProfiles.ForDraftNumber(7)!.IsAnnouncedBy(parsed))
            .IsTrue();
        await Assert.That(parsed.Get(Http3SettingsIdentifier.MaxFieldSectionSize)).IsEqualTo(1000);
        await Assert
            .That(parsed.Get(Http3SettingsIdentifier.WebTransportMaxSessionsDraft07))
            .IsEqualTo(10);
        await Assert.That(parsed.Get(Http3SettingsIdentifier.WebTransportMaxSessions)).IsNull();

        // Duplicate and reserved settings
        await Assert
            .That(() => Http3Settings.Parse([0x06, 0x01, 0x06, 0x02]))
            .Throws<Http3ProtocolException>();
        await Assert.That(() => Http3Settings.Parse([0x02, 0x01])).Throws<Http3ProtocolException>();

        // Boolean settings other than 0 or 1
        Http3ProtocolException? datagram = await Assert
            .That(() => Http3Settings.Parse([0x33, 0x02]))
            .Throws<Http3ProtocolException>();
        await Assert.That(datagram!.ErrorCode).IsEqualTo(Http3ErrorCode.SettingsError);
        Http3ProtocolException? connect = await Assert
            .That(() => Http3Settings.Parse([0x08, 0x02]))
            .Throws<Http3ProtocolException>();
        await Assert.That(connect!.ErrorCode).IsEqualTo(Http3ErrorCode.SettingsError);
        await Assert
            .That(
                WebTransportDraftProfiles.Announced(
                    Http3Settings.Parse([]),
                    WebTransportDraftProfiles.All
                )
            )
            .IsEmpty();
    }
}
