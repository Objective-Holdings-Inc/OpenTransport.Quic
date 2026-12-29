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
/// Review finding N5 (RFC 9114 section 4.3.1 and 3986 section 3.2): <c>:path</c> starts with a slash, <c>:authority</c> is a host and
/// an optional port, <c>host</c> repeats nothing else than <c>:authority</c>, and a field that an application reads as a single
/// value (<c>origin</c>, <c>wt-available-protocols</c>) is not repeated. A request that breaks one is malformed.
/// </summary>
[NotInParallel]
public sealed class RequestValidationTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    private static List<QPackField> Fields(string authority, string path) =>
        [
            new(":method", "CONNECT"),
            new(":scheme", "https"),
            new(":authority", authority),
            new(":path", path),
            new(":protocol", "webtransport"),
        ];

    private static async Task AssertMalformedAsync(
        List<QPackField> fields,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        QuicStream request = await raw.SendRequestAsync(fields, cancellationToken);

        QuicException? exception = await Assert
            .That(async () =>
                await RawHttp3Client
                    .ReadResponseAsync(request, cancellationToken)
                    .WaitAsync(s_refusal, cancellationToken)
            )
            .Throws<QuicException>();
        await Assert.That(exception!.QuicError).IsEqualTo(QuicError.StreamAborted);
        await Assert.That(exception.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.MessageError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("capture")] // no leading slash
    [Arguments("?query")]
    [Arguments("http://localhost/")]
    public async Task APathWithoutALeadingSlashMakesTheRequestMalformed(
        string path,
        CancellationToken cancellationToken
    ) => await AssertMalformedAsync(Fields("localhost", path), cancellationToken);

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("bad host")]
    [Arguments("user@localhost")]
    [Arguments("localhost:99999")]
    [Arguments("localhost:")]
    [Arguments("localhost:port")]
    [Arguments("local/host")]
    [Arguments("[::1")]
    [Arguments("[::1]x")]
    [Arguments("[not-an-address]:1")]
    [Arguments("a:b:c")]
    public async Task AnAuthorityThatIsNotAHostAndAPortMakesTheRequestMalformed(
        string authority,
        CancellationToken cancellationToken
    ) => await AssertMalformedAsync(Fields(authority, "/"), cancellationToken);

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("a\u0001b")] // SOH
    [Arguments("a\u001bb")] // ESC: a terminal escape in a logged header
    [Arguments("a\u007fb")] // DEL
    [Arguments("a\u000bb")] // vertical tab
    public async Task AControlCharacterInAFieldValueMakesTheRequestMalformed(
        string value,
        CancellationToken cancellationToken
    )
    {
        // Review finding N6 (RFC 9110 section 5.5: a field value is visible characters, spaces and tabs): NUL, CR and LF were
        // refused, every other control character reached the application
        List<QPackField> fields = Fields("localhost", "/");
        fields.Add(new QPackField("origin", value));
        await AssertMalformedAsync(fields, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ATabInsideAFieldValueIsAccepted(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        List<QPackField> fields = Fields("localhost", "/");
        fields.Add(new QPackField("x-note", "a\tb"));
        _ = await raw.SendRequestAsync(fields, cancellationToken);

        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_refusal, cancellationToken);
        await Assert
            .That(request.Headers.Single(header => header.Key == "x-note").Value)
            .IsEqualTo("a\tb");
        await request.RejectAsync(404, cancellationToken: cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("a\u0080b")] // the first C1 control
    [Arguments("a\u009bb")] // CSI, an escape on a terminal that reads 8-bit controls
    [Arguments("a\u009fb")] // the last C1 control
    public async Task AC1ControlByteInAFieldValueIsAcceptedAsObsText(
        string value,
        CancellationToken cancellationToken
    )
    {
        // The bytes 0x80 to 0x9F are obs-text in RFC 9110 section 5.5 and reach the application unchanged: a host that writes
        // field values to a terminal or a log escapes them itself (docs/design/webtransport-lift.md, row N6). This pins the
        // accepted form, as the refusal of the other controls is pinned above
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        List<QPackField> fields = Fields("localhost", "/");
        fields.Add(new QPackField("x-note", value));
        _ = await raw.SendRequestAsync(fields, cancellationToken);

        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_refusal, cancellationToken);
        await Assert
            .That(request.Headers.Single(header => header.Key == "x-note").Value)
            .IsEqualTo(value);
        await request.RejectAsync(404, cancellationToken: cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("local%00host")]
    [Arguments("local%1fhost")]
    [Arguments("local%7Fhost")]
    public async Task APercentEncodedControlByteInTheHostMakesTheRequestMalformed(
        string authority,
        CancellationToken cancellationToken
    ) => await AssertMalformedAsync(Fields(authority, "/"), cancellationToken);

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("host", "other.example")] // does not match :authority
    [Arguments("origin", "https://b.example")] // repeated
    [Arguments("wt-available-protocols", "\"b\"")] // repeated
    public async Task AFieldThatMustBeSingleOrEqualToTheAuthorityMakesTheRequestMalformed(
        string name,
        string second,
        CancellationToken cancellationToken
    )
    {
        List<QPackField> fields = Fields("localhost", "/");
        if (name != "host")
        {
            fields.Add(new QPackField(name, name == "origin" ? "https://a.example" : "\"a\""));
        }
        else
        {
            fields.Add(new QPackField("host", "localhost"));
        }

        fields.Add(new QPackField(name, second));
        await AssertMalformedAsync(fields, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("localhost")]
    [Arguments("127.0.0.1:4433")]
    [Arguments("[::1]:4433")]
    [Arguments("[2001:db8::1]")]
    [Arguments("example.com:443")]
    [Arguments("xn--bcher-kva.example")]
    [Arguments("a%2Db.example")] // a percent-encoded byte that is not a control character
    public async Task AnAuthorityThatIsAHostAndAPortIsAccepted(
        string authority,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        _ = await raw.SendRequestAsync(Fields(authority, "/a/b?c=d"), cancellationToken);

        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(request.Authority).IsEqualTo(authority);
        await Assert.That(request.Path).IsEqualTo("/a/b?c=d");
        await request.RejectAsync(404, cancellationToken: cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AHostFieldThatEqualsTheAuthorityIsAccepted(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        List<QPackField> fields = Fields("localhost:4433", "/");
        fields.Add(new QPackField("host", "localhost:4433"));
        _ = await raw.SendRequestAsync(fields, cancellationToken);

        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_refusal, cancellationToken);
        await Assert
            .That(request.Headers.Single(header => header.Key == "host").Value)
            .IsEqualTo("localhost:4433");
        await request.RejectAsync(404, cancellationToken: cancellationToken);
    }
}
