// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;
using OpenTransport.WebTransport;

namespace OpenTransport.WebTransport.BrowserInterop;

// A WebTransport echo server for trying a browser (or any client) by hand: docs/runbooks/browser-interop.md.
//
//   BrowserInterop.Server <port> [--bind <ip>] [--san <ip or name>]... [--drafts Draft13,Draft07,...]
//
// It listens on UDP <port> (0 picks a free one; two servers started at once get different ports), serves a throw-away ECDSA P-256
// certificate made at every start in memory (never a file or a store) for the address it is reached at and the --san names, valid
// for 13 days (the longest the serverCertificateHashes option of a browser accepts is 14), echoes every bidirectional stream and
// every datagram, reads every unidirectional stream, and prints for each session the draft line it detected, the SETTINGS of the
// peer and the request. It prints the address it bound as one line, `bound: <uri>`, and the query string of the page. It ends when
// the token it is given is cancelled (Ctrl+C in the program).
//
// It listens on the loopback address unless --bind says otherwise (anyone who can reach the port can send it anything), and it
// prints what a peer sent escaped and cut (LogText).
internal sealed class KitServer(TextWriter output, TextWriter error)
{
    private static readonly TimeSpan s_certificateValidity = TimeSpan.FromDays(13);
    private int _sessionCount;

    /// <summary>The address a client reaches the session on at <paramref name="host"/> and <paramref name="port"/>.</summary>
    internal static Uri SessionUri(IPAddress host, int port) =>
        new UriBuilder(Uri.UriSchemeHttps, host.ToString(), port, "/echo").Uri;

    internal async Task<int> RunAsync(string[] args, CancellationToken stop)
    {
        if (!KitArguments.TryParse(args, out KitArguments? arguments, out string? parseError))
        {
            await error.WriteLineAsync(parseError, stop);
            await error.WriteLineAsync(
                "usage: BrowserInterop.Server <port> [--bind <ip>] [--san <ip or name>]... [--drafts Draft13,Draft07,...]",
                stop
            );
            return 64;
        }

        if (!QuicConnection.IsSupported)
        {
            await error.WriteLineAsync("QUIC is not available: msquic could not be loaded.", stop);
            return 2;
        }

        using X509Certificate2 certificate = LoopbackCertificate.Create(
            [arguments.ConnectHost.ToString(), .. arguments.AlternativeNames],
            s_certificateValidity
        );

        // The stop (Ctrl+C) can come at any await from the listen on: while starting, printing the start-up lines or accepting
        try
        {
            await using WebTransportListener listener = await WebTransportListener.ListenAsync(
                new WebTransportListenerOptions
                {
                    ListenEndPoint = new IPEndPoint(arguments.Bind, arguments.Port),
                    ServerCertificate = certificate,
                    Drafts = arguments.Drafts,
                },
                stop
            );

            if (arguments.BindIsExposed)
            {
                await error.WriteLineAsync(
                    $"warning: listening on {arguments.Bind}: any host that can reach this port can open sessions. Stop the server when the run is done.",
                    stop
                );
            }

            if (
                arguments.Drafts.Any(draft =>
                    draft is WebTransportDraft.Draft15 or WebTransportDraft.Draft17
                )
            )
            {
                await error.WriteLineAsync(
                    "warning: Draft15 and Draft17 are opt-in: sends are not held to the limits a peer announces and there is no reset_stream_at (open points Q2-Q20, Q2-Q21).",
                    stop
                );
            }

            Uri bound = SessionUri(arguments.ConnectHost, listener.LocalEndPoint.Port);
            string hash = Convert.ToBase64String(SHA256.HashData(certificate.RawData));
            await output.WriteLineAsync(
                $"listening on udp {listener.LocalEndPoint} (drafts: {string.Join(", ", arguments.Drafts)})",
                stop
            );
            await output.WriteLineAsync($"bound: {bound.AbsoluteUri}", stop);
            await output.WriteLineAsync(
                $"certificate valid until {certificate.NotAfter.ToUniversalTime():u}",
                stop
            );
            await output.WriteLineAsync($"certificate sha-256 (base64): {hash}", stop);
            await output.WriteLineAsync(
                $"certificate sha-256 (hex): {Convert.ToHexString(SHA256.HashData(certificate.RawData))}",
                stop
            );
            await output.WriteLineAsync(stop);
            await output.WriteLineAsync(
                "open interop.html (beside this program) with file://, with this query string:",
                stop
            );
            await output.WriteLineAsync(
                $"  ?url={Uri.EscapeDataString(bound.AbsoluteUri)}&hash={Uri.EscapeDataString(hash)}",
                stop
            );
            await output.WriteLineAsync(stop);

            while (!stop.IsCancellationRequested)
            {
                WebTransportSessionRequest request = await listener.AcceptAsync(stop);
                _ = ServeAsync(request, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            await output.WriteLineAsync("stopping", CancellationToken.None);
        }

        return 0;
    }

    private async Task ServeAsync(
        WebTransportSessionRequest request,
        CancellationToken cancellationToken
    )
    {
        int number = Interlocked.Increment(ref _sessionCount);
        try
        {
            string? chosen = request.Protocols.Count > 0 ? request.Protocols[0] : null;
            await using WebTransportSession session = await request.AcceptAsync(
                chosen,
                cancellationToken: cancellationToken
            );
            Log(
                number,
                $"accepted {request.RemoteEndPoint} path={LogText.Value(request.Path)} origin={LogText.Value(request.Origin)} draft={session.Draft}"
            );
            Log(
                number,
                $"offered protocols=[{string.Join(", ", request.Protocols.Select(LogText.Value))}] chosen={LogText.Value(chosen)}"
            );
            Log(
                number,
                "peer settings: "
                    + string.Join(
                        " ",
                        session.PeerSettings.Select(setting =>
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"0x{setting.Key:x}={setting.Value}"
                            )
                        )
                    )
            );
            Log(
                number,
                "request headers: "
                    + string.Join(
                        "; ",
                        request.Headers.Select(header =>
                            $"{LogText.Value(header.Key)}: {LogText.Value(header.Value)}"
                        )
                    )
            );

            Task datagrams = EchoDatagramsAsync(number, session, cancellationToken);
            Task streams = EchoStreamsAsync(number, session, cancellationToken);
            WebTransportCloseInfo closed = await session.Closed.WaitAsync(cancellationToken);
            Log(
                number,
                $"closed code={closed.ErrorCode} reason=\"{LogText.Value(closed.Reason)}\""
            );
            await Task.WhenAll(datagrams, streams);
        }
        catch (Exception ex)
            when (ex
                    is WebTransportException
                        or OperationCanceledException
                        or ObjectDisposedException
            )
        {
            Log(number, $"ended: {ex.GetType().Name}: {LogText.Value(ex.Message)}");
        }
    }

    private async Task EchoStreamsAsync(
        int number,
        WebTransportSession session,
        CancellationToken cancellationToken
    )
    {
        try
        {
            while (true)
            {
                WebTransportStream stream = await session.AcceptStreamAsync(cancellationToken);
                _ = EchoStreamAsync(number, stream, cancellationToken);
            }
        }
        catch (Exception ex)
            when (ex
                    is WebTransportException
                        or OperationCanceledException
                        or ObjectDisposedException
            )
        {
            // The session ended
        }
    }

    private async Task EchoStreamAsync(
        int number,
        WebTransportStream stream,
        CancellationToken cancellationToken
    )
    {
        await using (stream)
        {
            try
            {
                if (stream.CanWrite)
                {
                    await stream.CopyToAsync(stream, cancellationToken);
                    stream.CompleteWrites();
                    Log(
                        number,
                        $"bidirectional stream {stream.Id}: echoed {stream.BytesRead} bytes"
                    );
                }
                else
                {
                    await stream.CopyToAsync(Stream.Null, cancellationToken);
                    Log(
                        number,
                        $"unidirectional stream {stream.Id}: read {stream.BytesRead} bytes"
                    );
                }
            }
            catch (Exception ex)
                when (ex is WebTransportException or OperationCanceledException or IOException)
            {
                Log(
                    number,
                    $"stream {stream.Id}: {ex.GetType().Name}: {LogText.Value(ex.Message)}"
                );
            }
        }
    }

    private async Task EchoDatagramsAsync(
        int number,
        WebTransportSession session,
        CancellationToken cancellationToken
    )
    {
        int count = 0;
        try
        {
            while (true)
            {
                ReadOnlyMemory<byte> datagram = await session.ReceiveDatagramAsync(
                    cancellationToken
                );
                session.SendDatagram(datagram.Span);
                Log(number, $"datagram {++count}: echoed {datagram.Length} bytes");
            }
        }
        catch (Exception ex)
            when (ex
                    is WebTransportException
                        or OperationCanceledException
                        or ObjectDisposedException
            )
        {
            // The session ended
        }
    }

    // Every value of a peer is escaped and cut where it is put in the message; the line is escaped once more as a safety net
    private void Log(int number, string message) =>
        output.WriteLine(
            $"{DateTimeOffset.UtcNow:HH:mm:ss.fff} #{number} {LogText.Escape(message)}"
        );
}
