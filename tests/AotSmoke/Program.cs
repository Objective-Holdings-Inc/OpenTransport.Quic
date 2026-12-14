// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;

// Publishes with Native AOT, echoes a stream and round-trips one datagram over loopback; exit code 0 means it worked.
internal static class Program
{
    private static readonly SslApplicationProtocol s_alpn = new("ot-quic-aot-smoke");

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
        await using QuicListener listener = await QuicListener.ListenAsync(
            new QuicListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ApplicationProtocols = [s_alpn],
                ConnectionOptionsCallback = (_, _, _) =>
                    ValueTask.FromResult(
                        new QuicServerConnectionOptions
                        {
                            DefaultStreamErrorCode = 0,
                            DefaultCloseErrorCode = 0,
                            DatagramReceiveEnabled = true,
                            ServerAuthenticationOptions = new SslServerAuthenticationOptions
                            {
                                ApplicationProtocols = [s_alpn],
                                ServerCertificate = certificate,
                            },
                        }
                    ),
            },
            cancellationToken
        );

        ValueTask<QuicConnection> accept = listener.AcceptConnectionAsync(cancellationToken);
        await using QuicConnection client = await QuicConnection.ConnectAsync(
            new QuicClientConnectionOptions
            {
                DefaultStreamErrorCode = 0,
                DefaultCloseErrorCode = 0,
                DatagramReceiveEnabled = true,
                RemoteEndPoint = listener.LocalEndPoint,
                ClientAuthenticationOptions = new SslClientAuthenticationOptions
                {
                    ApplicationProtocols = [s_alpn],
                    TargetHost = LoopbackCertificate.LoopbackName,
                    RemoteCertificateValidationCallback = LoopbackCertificate.PinnedTo(
                        LoopbackCertificate.Thumbprint(certificate)
                    ),
                },
            },
            cancellationToken
        );
        await using QuicConnection server = await accept;

        byte[] request = [10, 20, 30, 40, 50];
        await using QuicStream clientStream = await client.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );
        await clientStream.WriteAsync(request, completeWrites: true, cancellationToken);

        await using QuicStream serverStream = await server.AcceptInboundStreamAsync(
            cancellationToken
        );
        byte[] received = new byte[request.Length];
        await serverStream.ReadExactlyAsync(received, cancellationToken);
        await serverStream.WriteAsync(received, completeWrites: true, cancellationToken);

        byte[] response = new byte[request.Length];
        await clientStream.ReadExactlyAsync(response, cancellationToken);

        if (!response.AsSpan().SequenceEqual(request))
        {
            await Console.Error.WriteLineAsync("FAIL: echoed payload mismatch");
            return 1;
        }

        await Console.Out.WriteLineAsync("OK: stream echo over loopback");

        // One datagram each way: the client sends, the server receives and echoes it back.
        if (!client.DatagramSendEnabled || !server.DatagramSendEnabled)
        {
            await Console.Error.WriteLineAsync("FAIL: the peers did not enable datagrams");
            return 4;
        }

        byte[] datagram = [1, 2, 3, 4, 5, 6, 7, 8];
        client.SendDatagram(datagram);
        byte[] datagramBuffer = new byte[ushort.MaxValue];
        int datagramLength = await server.ReceiveDatagramAsync(datagramBuffer, cancellationToken);
        server.SendDatagram(datagramBuffer.AsSpan(0, datagramLength));
        datagramLength = await client.ReceiveDatagramAsync(datagramBuffer, cancellationToken);

        if (!datagramBuffer.AsSpan(0, datagramLength).SequenceEqual(datagram))
        {
            await Console.Error.WriteLineAsync("FAIL: echoed datagram mismatch");
            return 5;
        }

        await Console.Out.WriteLineAsync("OK: datagram echoed");

        // A pin that does not match is refused, and the refusal carries its message from the embedded resources.
        ValueTask<QuicConnection> refused = listener.AcceptConnectionAsync(cancellationToken);
        string? message = null;
        try
        {
            await using QuicConnection unexpected = await QuicConnection.ConnectAsync(
                ClientOptions(listener, LoopbackCertificate.PinnedTo(new byte[32])),
                cancellationToken
            );
        }
        catch (AuthenticationException ex)
        {
            message = ex.Message;
        }

        try
        {
            await using QuicConnection acceptedAfterRefusal = await refused;
        }
        catch (Exception ex) when (ex is QuicException or AuthenticationException)
        {
            // The server sees the client's TLS alert instead of a connection.
        }

        if (
            string.IsNullOrEmpty(message) || message.Contains("net_quic_", StringComparison.Ordinal)
        )
        {
            await Console.Error.WriteLineAsync($"FAIL: refusal message was '{message}'");
            return 3;
        }

        await Console.Out.WriteLineAsync("OK: wrong pin refused with a resource message");
        return 0;
    }

    private static QuicClientConnectionOptions ClientOptions(
        QuicListener listener,
        RemoteCertificateValidationCallback validation
    ) =>
        new()
        {
            DefaultStreamErrorCode = 0,
            DefaultCloseErrorCode = 0,
            RemoteEndPoint = listener.LocalEndPoint,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                ApplicationProtocols = [s_alpn],
                TargetHost = LoopbackCertificate.LoopbackName,
                RemoteCertificateValidationCallback = validation,
            },
        };
}
