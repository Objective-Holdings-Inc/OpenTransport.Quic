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
using OpenTransport.WebTransport;
using OpenTransport.WebTransport.BrowserInterop;

// A WebTransport echo server for trying a browser (or any client) by hand: docs/runbooks/browser-interop.md.
//
//   BrowserInterop.Server <port> [--bind <ip>] [--san <ip or name>]... [--drafts Draft13,Draft07,...]
//
// It listens on UDP <port>, serves a throw-away ECDSA P-256 certificate valid for 13 days (the longest the serverCertificateHashes
// option of a browser accepts is 14), echoes every bidirectional stream and every datagram, reads every unidirectional stream, and
// prints for each session the draft line it detected, the SETTINGS of the peer and the request. It ends on Ctrl+C.
//
// It listens on the loopback address unless --bind says otherwise (anyone who can reach the port can send it anything), and it
// prints what a peer sent escaped and cut (LogText).
internal static class Program
{
    private static readonly TimeSpan s_certificateValidity = TimeSpan.FromDays(13);
    private static int s_sessionCount;

    private static async Task<int> Main(string[] args)
    {
        if (!KitArguments.TryParse(args, out KitArguments? arguments, out string? error))
        {
            await Console.Error.WriteLineAsync(error);
            await Console.Error.WriteLineAsync(
                "usage: BrowserInterop.Server <port> [--bind <ip>] [--san <ip or name>]... [--drafts Draft13,Draft07,...]"
            );
            return 64;
        }

        if (!QuicConnection.IsSupported)
        {
            await Console.Error.WriteLineAsync(
                "QUIC is not available: msquic could not be loaded."
            );
            return 2;
        }

        using X509Certificate2 certificate = CreateCertificate(arguments.AlternativeNames);
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            stop.Cancel();
        };

        await using WebTransportListener listener = await WebTransportListener.ListenAsync(
            new WebTransportListenerOptions
            {
                ListenEndPoint = new IPEndPoint(arguments.Bind, arguments.Port),
                ServerCertificate = certificate,
                Drafts = arguments.Drafts,
            },
            stop.Token
        );

        if (arguments.BindIsExposed)
        {
            await Console.Error.WriteLineAsync(
                $"warning: listening on {arguments.Bind}: any host that can reach this port can open sessions. Stop the server when the run is done."
            );
        }

        if (
            arguments.Drafts.Any(draft =>
                draft is WebTransportDraft.Draft15 or WebTransportDraft.Draft17
            )
        )
        {
            await Console.Error.WriteLineAsync(
                "warning: Draft15 and Draft17 are opt-in: sends are not held to the limits a peer announces and there is no reset_stream_at (open points Q2-Q20, Q2-Q21)."
            );
        }

        string hash = Convert.ToBase64String(SHA256.HashData(certificate.RawData));
        Console.WriteLine(
            $"listening on udp {listener.LocalEndPoint} (drafts: {string.Join(", ", arguments.Drafts)})"
        );
        Console.WriteLine($"certificate valid until {certificate.NotAfter.ToUniversalTime():u}");
        Console.WriteLine($"certificate sha-256 (base64): {hash}");
        Console.WriteLine(
            $"certificate sha-256 (hex): {Convert.ToHexString(SHA256.HashData(certificate.RawData))}"
        );
        Console.WriteLine();
        await Console.Out.WriteLineAsync(
            "open interop.html (beside this program) with file://, with this query string:"
        );
        string host =
            arguments.Bind.Equals(IPAddress.Any) || arguments.Bind.Equals(IPAddress.IPv6Any)
                ? "127.0.0.1"
                : arguments.Bind.ToString();
        Console.WriteLine(
            $"  ?url={Uri.EscapeDataString($"https://{host}:{listener.LocalEndPoint.Port}/echo")}&hash={Uri.EscapeDataString(hash)}"
        );
        Console.WriteLine();

        try
        {
            while (!stop.IsCancellationRequested)
            {
                WebTransportSessionRequest request = await listener.AcceptAsync(stop.Token);
                _ = ServeAsync(request, stop.Token);
            }
        }
        catch (OperationCanceledException)
        {
            await Console.Out.WriteLineAsync("stopping");
        }

        return 0;
    }

    private static async Task ServeAsync(
        WebTransportSessionRequest request,
        CancellationToken cancellationToken
    )
    {
        int number = Interlocked.Increment(ref s_sessionCount);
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

    private static async Task EchoStreamsAsync(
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

    private static async Task EchoStreamAsync(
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

    private static async Task EchoDatagramsAsync(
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
    private static void Log(int number, string message) =>
        Console.WriteLine(
            $"{DateTimeOffset.UtcNow:HH:mm:ss.fff} #{number} {LogText.Escape(message)}"
        );

    // ECDSA P-256, valid 13 days from one hour ago, with the names the page may use. The library hands the credential to msquic as a
    // PKCS#12 blob it exports, so the key is loaded exportable.
    private static X509Certificate2 CreateCertificate(IReadOnlyList<string> alternativeNames)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        names.AddIpAddress(IPAddress.IPv6Loopback);
        foreach (string name in alternativeNames)
        {
            if (IPAddress.TryParse(name, out IPAddress? address))
            {
                names.AddIpAddress(address);
            }
            else
            {
                names.AddDnsName(name);
            }
        }

        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true)
        );
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], true)
        );
        DateTimeOffset start = DateTimeOffset.UtcNow.AddHours(-1);
        using X509Certificate2 created = request.CreateSelfSigned(
            start,
            start + s_certificateValidity
        );
        return X509CertificateLoader.LoadPkcs12(
            created.Export(X509ContentType.Pkcs12),
            null,
            X509KeyStorageFlags.Exportable
        );
    }
}
