// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;
using OpenTransport.WebTransport.BrowserInterop;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// The browser interop server as a process-independent host (Section G): it binds the port the system gives, reports the
/// address it bound, makes its own certificate for every run, and two of them can run at once.
/// </summary>
[NotInParallel]
public sealed class KitServerTests
{
    private const int TIMEOUT_MS = 90_000;

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task ServerStartedWithPortZeroReportsANonZeroBoundAddressAClientCanConnectTo(
        CancellationToken cancellationToken
    )
    {
        await using RunningKit kit = await RunningKit.StartAsync(["0"], cancellationToken);

        await Assert.That(kit.Bound.Port).IsNotEqualTo(0);
        await Assert.That(kit.Bound.Scheme).IsEqualTo("https");
        await Assert.That(kit.Bound.Host).IsEqualTo(IPAddress.Loopback.ToString());

        // The address on the one-line machine-readable line is the address the page is told and the address that works
        await Assert.That(kit.PageUrl).IsEqualTo(kit.Bound);
        await EchoAsync(kit, cancellationToken);
    }

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task TwoServersStartedAtOnceBindDifferentPortsAndEachServesItsOwnCertificate(
        CancellationToken cancellationToken
    )
    {
        await using RunningKit first = await RunningKit.StartAsync(["0"], cancellationToken);
        await using RunningKit second = await RunningKit.StartAsync(["0"], cancellationToken);

        await Assert.That(first.Bound.Port).IsNotEqualTo(0);
        await Assert.That(second.Bound.Port).IsNotEqualTo(0);
        await Assert.That(first.Bound.Port).IsNotEqualTo(second.Bound.Port);
        await Assert.That(first.Hash).IsNotEqualTo(second.Hash);

        await EchoAsync(first, cancellationToken);
        await EchoAsync(second, cancellationToken);

        // A hash pins one run: the other server's certificate is refused, by the certificate check and for no other reason
        var crossed = new WebTransportClientOptions();
        crossed.ServerCertificateHashes.Add(Convert.FromBase64String(second.Hash));
        WebTransportException? refused = await Assert
            .That(async () =>
                await WebTransportSession.ConnectAsync(first.Bound, crossed, cancellationToken)
            )
            .Throws<WebTransportException>();
        await Assert.That(refused!.Error).IsEqualTo(WebTransportError.ConnectionFailed);
        await Assert
            .That(refused.InnerException)
            .IsTypeOf<System.Security.Authentication.AuthenticationException>();
    }

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task AStopDuringStartUpEndsTheServerQuietly(CancellationToken cancellationToken)
    {
        // Issue OpenTransport.Quic-archive#34: only the accept loop handled the stop; Ctrl+C while the server was starting (its listen, its start-up
        // lines) escaped as an unhandled OperationCanceledException
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await using var output = new StringWriter();
        await using var error = new StringWriter();

        int exitCode = await new KitServer(output, error)
            .RunAsync(["0"], stop.Token)
            .WaitAsync(cancellationToken);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(output.ToString()).Contains("stopping");
    }

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task TheCertificateCarriesTheBoundHostAndTheNamesPassedAndNotLocalhost(
        CancellationToken cancellationToken
    )
    {
        await using RunningKit kit = await RunningKit.StartAsync(
            ["0", "--san", "session-a.local", "--san", "10.9.8.7"],
            cancellationToken
        );

        // The hash of the certificate the server printed is the hash of the certificate the server serves
        using X509Certificate2 served = await kit.ServedCertificateAsync(cancellationToken);
        X509Extension extension = served.Extensions.Single(e => e.Oid?.Value == "2.5.29.17");
        var names = new X509SubjectAlternativeNameExtension(extension.RawData, extension.Critical);

        await Assert.That(names.EnumerateDnsNames().ToArray()).IsEquivalentTo(["session-a.local"]);
        await Assert
            .That(names.EnumerateIPAddresses().Select(address => address.ToString()).ToArray())
            .IsEquivalentTo([IPAddress.Loopback.ToString(), "10.9.8.7"]);
        await Assert.That(served.Subject).IsEqualTo("CN=" + IPAddress.Loopback);
        await Assert
            .That(served.NotAfter - served.NotBefore)
            .IsLessThanOrEqualTo(TimeSpan.FromDays(14));
        await Assert
            .That(kit.ValidUntilLine)
            .Contains(served.NotAfter.ToUniversalTime().ToString("u"));
    }

    [Test]
    public async Task TheBoundAddressIsWrittenInBracketsForAnIpv6Host()
    {
        KitArguments arguments = KitArguments.TryParse(
            ["0", "--bind", "::1"],
            out KitArguments? parsed,
            out _
        )
            ? parsed
            : throw new InvalidOperationException("The arguments were refused.");

        Uri address = KitServer.SessionUri(arguments.ConnectHost, 5000);

        await Assert.That(address.AbsoluteUri).IsEqualTo("https://[::1]:5000/echo");
    }

    [Test]
    [Arguments("0.0.0.0", "127.0.0.1")]
    [Arguments("::", "127.0.0.1")]
    [Arguments("192.168.1.20", "192.168.1.20")]
    [Arguments("127.0.0.1", "127.0.0.1")]
    public async Task AWildcardBindIsReachedThroughTheLoopbackAddress(string bind, string host)
    {
        await Assert
            .That(KitArguments.TryParse(["0", "--bind", bind], out KitArguments? arguments, out _))
            .IsTrue();
        await Assert.That(arguments!.ConnectHost.ToString()).IsEqualTo(host);
    }

    private static async Task EchoAsync(RunningKit kit, CancellationToken cancellationToken)
    {
        var options = new WebTransportClientOptions();
        options.ServerCertificateHashes.Add(Convert.FromBase64String(kit.Hash));
        await using WebTransportSession session = await WebTransportSession.ConnectAsync(
            kit.Bound,
            options,
            cancellationToken
        );
        byte[] request = [10, 20, 30, 40, 50];
        await using WebTransportStream stream = await session.OpenBidirectionalStreamAsync(
            cancellationToken
        );
        await stream.WriteAsync(request, completeWrites: true, cancellationToken);
        byte[] response = new byte[request.Length];
        await stream.ReadExactlyAsync(response, cancellationToken);
        await Assert.That(response).IsEquivalentTo(request);
    }

    // The server in this process, its standard output captured line by line
    private sealed class RunningKit : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop;
        private readonly Task<int> _run;
        private readonly LineSink _output;
        private readonly LineSink _error;

        private RunningKit(
            CancellationTokenSource stop,
            Task<int> run,
            LineSink output,
            LineSink error
        )
        {
            _stop = stop;
            _run = run;
            _output = output;
            _error = error;
            string[] lines = output.Lines;
            Bound = new Uri(
                lines.Single(line => line.StartsWith("bound: ", StringComparison.Ordinal))[7..]
            );
            ValidUntilLine = lines.Single(line =>
                line.StartsWith("certificate valid until ", StringComparison.Ordinal)
            );
            string query = lines
                .Single(line => line.TrimStart().StartsWith("?url=", StringComparison.Ordinal))
                .Trim();
            var parameters = HttpUtility.ParseQueryString(query);
            PageUrl = new Uri(parameters["url"]!);
            Hash = parameters["hash"]!;
        }

        internal Uri Bound { get; }

        internal Uri PageUrl { get; }

        internal string Hash { get; }

        internal string ValidUntilLine { get; }

        internal static async Task<RunningKit> StartAsync(
            string[] arguments,
            CancellationToken cancellationToken
        )
        {
            var stop = new CancellationTokenSource();
            var output = new LineSink();
            var error = new LineSink();
            try
            {
                Task<int> run = new KitServer(output, error).RunAsync(arguments, stop.Token);

                // The last line of the start-up text is the one that carries the query string of the page
                Task started = output.WaitForLineAsync(line =>
                    line.TrimStart().StartsWith("?url=", StringComparison.Ordinal)
                );
                Task finished = await Task.WhenAny(started, run).WaitAsync(cancellationToken);
                if (finished == run)
                {
                    throw new InvalidOperationException(
                        $"The server ended with {await run} before it was listening: {string.Join(" | ", error.Lines)}"
                    );
                }

                return new RunningKit(stop, run, output, error);
            }
            catch
            {
                await stop.CancelAsync();
                stop.Dispose();
                await output.DisposeAsync();
                await error.DisposeAsync();
                throw;
            }
        }

        internal async Task<X509Certificate2> ServedCertificateAsync(
            CancellationToken cancellationToken
        )
        {
            // The certificate is made by the server and is in no file: a client that pins the printed hash is given it
            var options = new WebTransportClientOptions();
            options.ServerCertificateHashes.Add(Convert.FromBase64String(Hash));
            await using WebTransportSession session = await WebTransportSession.ConnectAsync(
                Bound,
                options,
                cancellationToken
            );
            X509Certificate certificate =
                session.RemoteCertificate
                ?? throw new InvalidOperationException("The client was not given a certificate.");
            return X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _run;
            _stop.Dispose();
            await _output.DisposeAsync();
            await _error.DisposeAsync();
        }
    }

    // A TextWriter that keeps the lines written to it and lets a test wait for one of them
    private sealed class LineSink : TextWriter
    {
        private readonly Lock _gate = new();
        private readonly List<string> _lines = [];
        private readonly StringBuilder _current = new();
        private readonly List<(Func<string, bool> Match, TaskCompletionSource Done)> _waiters = [];

        public override Encoding Encoding => Encoding.UTF8;

        internal string[] Lines
        {
            get
            {
                lock (_gate)
                {
                    return [.. _lines];
                }
            }
        }

        internal Task WaitForLineAsync(Func<string, bool> match)
        {
            lock (_gate)
            {
                var done = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously
                );
                if (_lines.Any(match))
                {
                    done.SetResult();
                }
                else
                {
                    _waiters.Add((match, done));
                }

                return done.Task;
            }
        }

        public override void Write(char value)
        {
            lock (_gate)
            {
                if (value != '\n')
                {
                    if (value != '\r')
                    {
                        _current.Append(value);
                    }

                    return;
                }

                string line = _current.ToString();
                _current.Clear();
                _lines.Add(line);
                foreach (
                    (Func<string, bool> match, TaskCompletionSource done) in _waiters.ToArray()
                )
                {
                    if (match(line))
                    {
                        done.SetResult();
                        _waiters.Remove((match, done));
                    }
                }
            }
        }
    }
}
