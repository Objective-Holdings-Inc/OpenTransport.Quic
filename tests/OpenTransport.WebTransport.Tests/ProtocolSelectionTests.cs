// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Review finding N6 (draft-ietf-webtrans-http3, application protocols): the protocol the server picks is one of the protocols the
/// client offered. The server API refuses to pick another one, and the client refuses a response that does.
/// </summary>
[NotInParallel]
public sealed class ProtocolSelectionTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("c")] // not offered
    [Arguments("A")] // the comparison is exact
    [Arguments("")]
    public async Task TheServerCannotPickAProtocolTheClientDidNotOffer(
        string picked,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        WebTransportClientOptions options = server.CreateClientOptions();
        options.Protocols.Add("a");
        options.Protocols.Add("b");
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/"), options, cancellationToken)
            .AsTask();
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

        // The refused call does not use up the answer: the request can still be accepted with an offered protocol
        await Assert
            .That(async () =>
                await request.AcceptAsync(picked, cancellationToken: cancellationToken)
            )
            .Throws<ArgumentException>();
        await using WebTransportSession accepted = await request.AcceptAsync(
            "b",
            cancellationToken: cancellationToken
        );
        await using WebTransportSession session = await connecting.WaitAsync(
            LoopbackWebTransport.Timeout,
            cancellationToken
        );
        await Assert.That(session.Protocol).IsEqualTo("b");
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheServerCannotPickAProtocolWhenTheClientOfferedNone(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/"), server.CreateClientOptions(), cancellationToken)
            .AsTask();
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

        await Assert
            .That(async () => await request.AcceptAsync("x", cancellationToken: cancellationToken))
            .Throws<ArgumentException>();
        await request.RejectAsync(400, cancellationToken: cancellationToken);
        await Assert
            .That(async () => await connecting.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
    }

    /// <summary>Connects the library client with these offered protocols to a raw server that answers with these fields.</summary>
    private static async Task<WebTransportException> ConnectToAnsweringServerAsync(
        string[] offered,
        QPackField[] answer,
        CancellationToken cancellationToken
    )
    {
        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        WebTransportClientOptions options = server.CreateClientOptions();
        foreach (string protocol in offered)
        {
            options.Protocols.Add(protocol);
        }

        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/"), options, cancellationToken)
            .AsTask();
        await using QuicConnection connection = await server.AcceptAsync(cancellationToken);
        await using QuicStream control = await RawHttp3Server.SendSettingsAsync(
            connection,
            cancellationToken
        );
        await using QuicStream request = await RawHttp3Server.AcceptRequestStreamAsync(
            connection,
            cancellationToken
        );
        _ = await RawHttp3Server.ReadRequestFieldsAsync(request, cancellationToken);
        await RawHttp3Server.RespondAsync(
            request,
            [new(":status", "200"), .. answer],
            cancellationToken
        );

        WebTransportException? exception = await Assert
            .That(async () => await connecting.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        return exception!;
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("\"c\"")] // not offered
    [Arguments("c")] // not a string
    [Arguments("\"a")] // not terminated
    [Arguments("\"a\";x=")] // a parameter that is not one (finding F8)
    public async Task AResponseWithAProtocolThatWasNotOfferedIsAProtocolError(
        string value,
        CancellationToken cancellationToken
    )
    {
        WebTransportException exception = await ConnectToAnsweringServerAsync(
            ["a", "b"],
            [new QPackField("wt-protocol", value)],
            cancellationToken
        );
        await Assert.That(exception.Error).IsEqualTo(WebTransportError.ProtocolError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AResponseWithAProtocolWhenNoneWasOfferedIsAProtocolError(
        CancellationToken cancellationToken
    )
    {
        WebTransportException exception = await ConnectToAnsweringServerAsync(
            [],
            [new QPackField("wt-protocol", "\"a\"")],
            cancellationToken
        );
        await Assert.That(exception.Error).IsEqualTo(WebTransportError.ProtocolError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AResponseWithTwoProtocolsIsAProtocolError(CancellationToken cancellationToken)
    {
        WebTransportException exception = await ConnectToAnsweringServerAsync(
            ["a", "b"],
            [new QPackField("wt-protocol", "\"a\""), new QPackField("wt-protocol", "\"b\"")],
            cancellationToken
        );
        await Assert.That(exception.Error).IsEqualTo(WebTransportError.ProtocolError);
    }
}
