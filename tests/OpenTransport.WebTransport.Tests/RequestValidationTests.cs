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
