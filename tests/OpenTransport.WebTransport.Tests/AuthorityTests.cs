// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// What the client makes of the host of its URL: the address it connects to and the <c>:authority</c> of its request
/// (OpenTransport.NET#298).
/// </summary>
[NotInParallel]
public sealed class AuthorityTests
{
    private const int TimeoutMs = 120_000;

    // A regression guard: the client bracketed an IPv6 literal before OpenTransport.NET#298 too
    [Test]
    [Timeout(TimeoutMs)]
    public async Task AnIPv6LiteralIsBracketedInTheAuthority(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            listenAddress: IPAddress.IPv6Loopback
        );
        int port = server.Listener.LocalEndPoint.Port;

        await AssertAuthorityAsync(
            server,
            new Uri($"https://[::1]:{port}/"),
            $"[::1]:{port}",
            cancellationToken
        );
    }

    // The host is U+FF4C followed by "ocalhost", whose IDN form is "localhost". A resolver does not know the written form,
    // so the session opens only when the client connects to the IDN form and names it in the request. The listener takes
    // IPv4 and IPv6, because "localhost" may resolve to either first.
    [Test]
    [Timeout(TimeoutMs)]
    public async Task AnInternationalNameIsSentInItsIdnForm(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            listenAddress: IPAddress.IPv6Any
        );
        int port = server.Listener.LocalEndPoint.Port;

        await AssertAuthorityAsync(
            server,
            new Uri($"https://\uff4cocalhost:{port}/"),
            $"localhost:{port}",
            cancellationToken
        );
    }

    // RFC 3986 section 3.2.2 has no zone identifier in a host, and RFC 9844 obsoletes the syntax of RFC 6874. U+2100 maps
    // to "a/c" under IDNA, which no host holds, and Uri.IdnHost keeps a host whose label starts with "-" as it is written:
    // neither has an IDN form. The unspecified address is not a destination (RFC 1122 section 3.2.1.3, RFC 4291 section
    // 2.5.2); U+FF10 is a full-width zero.
    [Test]
    [Arguments("https://[fe80::1%eth0]:1/", "zone identifier")]
    [Arguments("https://[fe80::1%3]:1/", "zone identifier")]
    [Arguments("https://[fe80::1%25eth0]:1/", "zone identifier")]
    [Arguments("https://a\u2100b.example:1/", "no IDN form")]
    [Arguments("https://-\u00e9.example:1/", "no IDN form")]
    [Arguments("https://0.0.0.0:1/", "wildcard address")]
    [Arguments("https://[::]:1/", "wildcard address")]
    [Arguments("https://[::ffff:0.0.0.0]:1/", "wildcard address")]
    [Arguments("https://\uff10.0.0.0:1/", "wildcard address")]
    [Timeout(TimeoutMs)]
    public async Task AHostThatCannotBeConnectedIsRefused(
        string target,
        string reason,
        CancellationToken cancellationToken
    )
    {
        ArgumentException? exception = await Assert
            .That(async () =>
                await WebTransportSession.ConnectAsync(
                    new Uri(target),
                    cancellationToken: cancellationToken
                )
            )
            .Throws<ArgumentException>();
        await Assert.That(exception!.ParamName).IsEqualTo("uri");
        await Assert.That(exception.Message).Contains(reason);
    }

    private static async Task AssertAuthorityAsync(
        LoopbackWebTransport server,
        Uri uri,
        string authority,
        CancellationToken cancellationToken
    )
    {
        Task<WebTransportSession> connectTask = WebTransportSession
            .ConnectAsync(uri, server.CreateClientOptions(), cancellationToken)
            .AsTask();
        Task<WebTransportSessionRequest> acceptTask = server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask();

        // A connect that fails before a request arrives ends the test with its own exception
        if (await Task.WhenAny(connectTask, acceptTask) == connectTask)
            await connectTask;

        WebTransportSessionRequest request = await acceptTask.WaitAsync(
            LoopbackWebTransport.Timeout,
            cancellationToken
        );
        await Assert.That(request.Authority).IsEqualTo(authority);

        await using WebTransportSession serverSession = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await using WebTransportSession session = await connectTask;
    }
}
