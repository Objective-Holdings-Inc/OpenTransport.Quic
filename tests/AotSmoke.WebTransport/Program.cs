// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;
using OpenTransport.WebTransport;

// Publishes with Native AOT, starts a WebTransport listener and a client session over loopback, echoes a stream and a
// datagram; exit code 0 means it worked.
internal static class Program
{
    private static async Task<int> Main()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        CancellationToken cancellationToken = timeout.Token;

        if (!QuicConnection.IsSupported)
        {
            await Console.Error.WriteLineAsync("FAIL: msquic could not be loaded.");
            return 2;
        }

        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using WebTransportListener listener = await WebTransportListener.ListenAsync(
            new WebTransportListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ServerCertificate = certificate,
            },
            cancellationToken
        );

        // The server accepts the session, echoes the first stream and the first datagram
        Task<int> serverTask = EchoAsync(listener, cancellationToken);

        var options = new WebTransportClientOptions();
        options.ServerCertificateHashes.Add(SHA256.HashData(certificate.RawData));
        options.Protocols.Add("echo-v1");
        await using WebTransportSession session = await WebTransportSession.ConnectAsync(
            new Uri($"https://{IPAddress.Loopback}:{listener.LocalEndPoint.Port}/echo"),
            options,
            cancellationToken
        );
        if (session.Protocol != "echo-v1")
        {
            await Console.Error.WriteLineAsync($"FAIL: protocol {session.Protocol}");
            return 3;
        }

        byte[] request = [10, 20, 30, 40, 50];
        await using WebTransportStream stream = await session.OpenBidirectionalStreamAsync(
            cancellationToken
        );
        await stream.WriteAsync(request, completeWrites: true, cancellationToken);
        byte[] response = new byte[request.Length];
        await stream.ReadExactlyAsync(response, cancellationToken);
        if (!response.AsSpan().SequenceEqual(request))
        {
            await Console.Error.WriteLineAsync("FAIL: echoed payload mismatch");
            return 1;
        }

        await Console.Out.WriteLineAsync("OK: stream echo over loopback");

        byte[] datagram = [1, 2, 3, 4, 5, 6, 7, 8];
        session.SendDatagram(datagram);
        ReadOnlyMemory<byte> echoed = await session.ReceiveDatagramAsync(cancellationToken);
        if (!echoed.Span.SequenceEqual(datagram))
        {
            await Console.Error.WriteLineAsync("FAIL: echoed datagram mismatch");
            return 5;
        }

        await Console.Out.WriteLineAsync("OK: datagram echoed");

        await session.CloseAsync(0, "done", cancellationToken);
        int serverResult = await serverTask;
        if (serverResult != 0)
        {
            return serverResult;
        }

        await Console.Out.WriteLineAsync("OK: session closed");
        return 0;
    }

    private static async Task<int> EchoAsync(
        WebTransportListener listener,
        CancellationToken cancellationToken
    )
    {
        WebTransportSessionRequest sessionRequest = await listener.AcceptAsync(cancellationToken);
        await using WebTransportSession session = await sessionRequest.AcceptAsync(
            sessionRequest.Protocols[0],
            cancellationToken: cancellationToken
        );
        await using WebTransportStream stream = await session.AcceptStreamAsync(cancellationToken);
        await stream.CopyToAsync(stream, cancellationToken);
        stream.CompleteWrites();

        ReadOnlyMemory<byte> datagram = await session.ReceiveDatagramAsync(cancellationToken);
        session.SendDatagram(datagram.Span);

        await session.Closed;
        return 0;
    }
}
