// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Issue #44: a listener serves the certificate its <see cref="WebTransportListenerOptions.ServerCertificateSelector"/> returns
/// for each connection, so a certificate that is renewed while the listener runs is used by the connections that start later.
/// Issue #45: mutual TLS over WebTransport: <see cref="WebTransportListenerOptions.ClientCertificateRequired"/> with
/// <see cref="WebTransportListenerOptions.ClientCertificateValidationCallback"/> on the listener and
/// <see cref="WebTransportClientOptions.ClientCertificates"/> on the client. Every certificate is made for the run and pinned by
/// its thumbprint: nothing is trusted blindly.
/// </summary>
[NotInParallel]
public sealed class CertificateOptionTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    // A client that accepts exactly the certificate of the server it is given (the pinning of the browsers)
    private static WebTransportClientOptions ClientTrusting(X509Certificate2 serverCertificate)
    {
        WebTransportClientOptions options = new();
        options.ServerCertificateHashes.Add(SHA256.HashData(serverCertificate.RawData));
        return options;
    }

    private static async Task AssertConnectFailsAsync(
        LoopbackWebTransport server,
        WebTransportClientOptions clientOptions,
        CancellationToken cancellationToken
    )
    {
        WebTransportException? exception = await Assert
            .That(async () =>
                await WebTransportSession
                    .ConnectAsync(server.GetUri("/"), clientOptions, cancellationToken)
                    .AsTask()
                    .WaitAsync(s_refusal, cancellationToken)
            )
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.ConnectionFailed);
    }

    // ---- #44: the certificate of each connection ----

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ARenewedCertificateIsServedToTheNextConnectionAndTheOpenOneKeepsItsOwn(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 first = LoopbackCertificate.Create();
        using X509Certificate2 second = LoopbackCertificate.Create();
        X509Certificate2 current = first;
        int calls = 0;
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                ServerCertificateSelector = _ =>
                {
                    Interlocked.Increment(ref calls);
                    return Volatile.Read(ref current);
                },
            }
        );

        (WebTransportSession client1, WebTransportSession server1) = await server
            .ConnectAsync(ClientTrusting(first), cancellationToken)
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession client1Scope = client1;
        await using WebTransportSession server1Scope = server1;
        await Assert.That(Volatile.Read(ref calls)).IsEqualTo(1);

        // The host replaces the certificate while the listener runs: the next connection gets the new one, the first keeps its
        Volatile.Write(ref current, second);
        (WebTransportSession client2, WebTransportSession server2) = await server
            .ConnectAsync(ClientTrusting(second), cancellationToken)
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession client2Scope = client2;
        await using WebTransportSession server2Scope = server2;
        await Assert.That(Volatile.Read(ref calls)).IsEqualTo(2);

        // A client that trusts only the old certificate is refused now, so the new connection really got the new certificate
        await AssertConnectFailsAsync(server, ClientTrusting(first), cancellationToken);

        // The connection that was open before the swap is unaffected
        client1.SendDatagram("still here"u8);
        ReadOnlyMemory<byte> received = await server1
            .ReceiveDatagramAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert.That(received.ToArray()).IsEquivalentTo("still here"u8.ToArray());
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("throws")]
    [Arguments("null")]
    public async Task ASelectorThatFailsFailsOnlyThatHandshake(
        string failure,
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        int calls = 0;
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                ServerCertificateSelector = _ =>
                {
                    if (Interlocked.Increment(ref calls) > 1)
                    {
                        return certificate;
                    }

                    return failure == "throws"
                        ? throw new InvalidOperationException("The selector fails.")
                        : null!;
                },
            }
        );

        await AssertConnectFailsAsync(server, ClientTrusting(certificate), cancellationToken);
        await FloodMeasurement.WaitForNoHandshakesAsync(
            server.Listener,
            s_refusal,
            cancellationToken
        );

        // The listener goes on: the next connection is served
        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(ClientTrusting(certificate), cancellationToken)
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;
        await Assert.That(Volatile.Read(ref calls)).IsEqualTo(2);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ExactlyOneOfTheCertificateAndTheSelectorIsRequired(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();

        await Assert
            .That(async () =>
                await WebTransportListener.ListenAsync(
                    new WebTransportListenerOptions
                    {
                        ServerCertificate = certificate,
                        ServerCertificateSelector = _ => certificate,
                    },
                    cancellationToken
                )
            )
            .Throws<ArgumentException>();
        await Assert
            .That(async () =>
                await WebTransportListener.ListenAsync(
                    new WebTransportListenerOptions(),
                    cancellationToken
                )
            )
            .Throws<ArgumentException>();
    }

    // ---- #45: mutual TLS ----

    // The callback of a listener that pins: it accepts a client certificate by its thumbprint (the pin replaces the decision about
    // the chain, which a self-signed certificate never passes) and its purpose (client authentication), refuses everything else,
    // and records what it was given
    private sealed class PinnedClients(params X509Certificate2[] pinned)
    {
        private readonly List<byte[]> _pinned = [.. pinned.Select(LoopbackCertificate.Thumbprint)];
        private readonly List<string> _presented = [];

        public IReadOnlyList<string> Presented
        {
            get
            {
                lock (_presented)
                {
                    return [.. _presented];
                }
            }
        }

        public bool Validate(
            object sender,
            X509Certificate? certificate,
            X509Chain? chain,
            SslPolicyErrors errors
        )
        {
            if (certificate is null)
            {
                return false;
            }

            lock (_presented)
            {
                _presented.Add(Convert.ToHexString(LoopbackCertificate.Thumbprint(certificate)));
            }

            bool isPinned = _pinned.Any(thumbprint =>
                CryptographicOperations.FixedTimeEquals(
                    thumbprint,
                    LoopbackCertificate.Thumbprint(certificate)
                )
            );
            bool forClients =
                certificate is X509Certificate2 { Extensions: var extensions }
                && extensions
                    .OfType<X509EnhancedKeyUsageExtension>()
                    .Any(usage =>
                        usage
                            .EnhancedKeyUsages.Cast<Oid>()
                            .Any(oid => oid.Value == LoopbackCertificate.ClientAuthenticationOid)
                    );
            return isPinned && forClients;
        }
    }

    private static Task<LoopbackWebTransport> StartMutualAsync(
        RemoteCertificateValidationCallback? validation
    ) =>
        LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                ClientCertificateRequired = true,
                ClientCertificateValidationCallback = validation,
            }
        );

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AClientWithTheCertificateTheListenerPinsIsServed(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 clientCertificate = LoopbackCertificate.CreateClient();
        PinnedClients pinned = new(clientCertificate);
        await using LoopbackWebTransport server = await StartMutualAsync(pinned.Validate);
        WebTransportClientOptions clientOptions = server.CreateClientOptions();
        clientOptions.ClientCertificates.Add(clientCertificate);

        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(clientOptions, cancellationToken)
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;

        await Assert.That(serverSession.SessionId).IsEqualTo(0);
        string thumbprint = Convert.ToHexString(LoopbackCertificate.Thumbprint(clientCertificate));
        await Assert.That(pinned.Presented).Contains(thumbprint);

        // The identity of the client is the certificate of the connection of its session, not state the callback shares
        await Assert.That(serverSession.RemoteCertificate).IsNotNull();
        await Assert
            .That(
                Convert.ToHexString(
                    LoopbackCertificate.Thumbprint(serverSession.RemoteCertificate!)
                )
            )
            .IsEqualTo(thumbprint);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("no certificate")]
    [Arguments("a certificate the listener does not pin")]
    [Arguments("a certificate for servers, pinned")]
    public async Task AClientThatTheListenerDoesNotAcceptIsRefused(
        string client,
        CancellationToken cancellationToken
    )
    {
        // The TLS alert that ends the connection of a refused client is the end of a connection, not a defect of the library: it is
        // not counted as an unexpected exception of a background task (that counter is for what no peer can make happen)
        long unexpected = 0;
        using MeterListener meters = new();
        meters.InstrumentPublished = (instrument, listener) =>
        {
            if (
                instrument.Meter.Name == WebTransportDiagnostics.MeterName
                && instrument.Name == WebTransportDiagnostics.UnexpectedExceptionsName
            )
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meters.SetMeasurementEventCallback<long>(
            (_, measurement, _, _) => Interlocked.Add(ref unexpected, measurement)
        );
        meters.Start();
        using X509Certificate2 accepted = LoopbackCertificate.CreateClient();
        using X509Certificate2 foreign = LoopbackCertificate.CreateClient();
        using X509Certificate2 serverPurpose = LoopbackCertificate.Create();

        // The server-purpose certificate is pinned too: it is refused because it is not for client authentication
        PinnedClients pinned = new(accepted, serverPurpose);
        await using LoopbackWebTransport server = await StartMutualAsync(pinned.Validate);
        WebTransportClientOptions clientOptions = server.CreateClientOptions();
        switch (client)
        {
            case "a certificate the listener does not pin":
                clientOptions.ClientCertificates.Add(foreign);
                break;
            case "a certificate for servers, pinned":
                clientOptions.ClientCertificates.Add(serverPurpose);
                break;
        }

        await AssertConnectFailsAsync(server, clientOptions, cancellationToken);
        await FloodMeasurement.WaitForNoHandshakesAsync(
            server.Listener,
            s_refusal,
            cancellationToken
        );
        await Assert.That(Interlocked.Read(ref unexpected)).IsEqualTo(0);

        // The listener goes on: the client it accepts is served after the refusals
        WebTransportClientOptions good = server.CreateClientOptions();
        good.ClientCertificates.Add(accepted);
        (WebTransportSession goodClient, WebTransportSession goodServer) = await server
            .ConnectAsync(good, cancellationToken)
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession goodClientScope = goodClient;
        await using WebTransportSession goodServerScope = goodServer;
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task WithoutACallbackTheListenerValidatesTheClientCertificateAgainstThePlatformRoots(
        CancellationToken cancellationToken
    )
    {
        // null is the validation of the platform, not "accept every certificate": a client certificate that no root of the
        // platform vouches for (all the certificates of these tests are self-signed) is refused, although it is a good
        // certificate for client authentication
        using X509Certificate2 clientCertificate = LoopbackCertificate.CreateClient();
        await using LoopbackWebTransport server = await StartMutualAsync(validation: null);
        WebTransportClientOptions clientOptions = server.CreateClientOptions();
        clientOptions.ClientCertificates.Add(clientCertificate);

        await AssertConnectFailsAsync(server, clientOptions, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheCallbackSeesAClientCertificateAgainstTheChainAndThePurposeButNotTheName(
        CancellationToken cancellationToken
    )
    {
        // A client certificate is not compared with the name of the server (it is never issued for it), on every platform, so the
        // only error of a self-signed client certificate is the chain; with no certificate there is nothing but its absence. The
        // chain is built for the purpose of client authentication: a certificate for servers is reported as not valid for that
        // usage and a certificate for clients is not. This is also what makes the refusal of the null callback a refusal for the
        // chain and not for a name
        using X509Certificate2 clientCertificate = LoopbackCertificate.CreateClient();
        using X509Certificate2 serverPurpose = LoopbackCertificate.Create();
        List<(string? Thumbprint, SslPolicyErrors Errors, X509ChainStatusFlags Status)> seen = [];
        await using LoopbackWebTransport server = await StartMutualAsync(
            (_, certificate, chain, errors) =>
            {
                X509ChainStatusFlags status = X509ChainStatusFlags.NoError;
                if (chain is not null)
                {
                    foreach (X509ChainStatus element in chain.ChainStatus)
                    {
                        status |= element.Status;
                    }
                }

                lock (seen)
                {
                    seen.Add(
                        (
                            certificate is null
                                ? null
                                : Convert.ToHexString(LoopbackCertificate.Thumbprint(certificate)),
                            errors,
                            status
                        )
                    );
                }

                return false;
            }
        );
        WebTransportClientOptions forClients = server.CreateClientOptions();
        forClients.ClientCertificates.Add(clientCertificate);
        WebTransportClientOptions forServers = server.CreateClientOptions();
        forServers.ClientCertificates.Add(serverPurpose);

        await AssertConnectFailsAsync(server, forClients, cancellationToken);
        await AssertConnectFailsAsync(server, forServers, cancellationToken);
        await AssertConnectFailsAsync(server, server.CreateClientOptions(), cancellationToken);

        (string? Thumbprint, SslPolicyErrors Errors, X509ChainStatusFlags Status)[] calls;
        lock (seen)
        {
            calls = [.. seen];
        }

        await Assert.That(calls.Length).IsEqualTo(3);
        var client = calls.Single(call =>
            call.Thumbprint
            == Convert.ToHexString(LoopbackCertificate.Thumbprint(clientCertificate))
        );
        var servers = calls.Single(call =>
            call.Thumbprint == Convert.ToHexString(LoopbackCertificate.Thumbprint(serverPurpose))
        );
        var none = calls.Single(call => call.Thumbprint is null);
        await Assert.That(client.Errors).IsEqualTo(SslPolicyErrors.RemoteCertificateChainErrors);
        await Assert.That(client.Status.HasFlag(X509ChainStatusFlags.NotValidForUsage)).IsFalse();
        await Assert.That(servers.Errors).IsEqualTo(SslPolicyErrors.RemoteCertificateChainErrors);
        await Assert.That(servers.Status.HasFlag(X509ChainStatusFlags.NotValidForUsage)).IsTrue();
        await Assert.That(none.Errors).IsEqualTo(SslPolicyErrors.RemoteCertificateNotAvailable);
    }

    // The address an Authority Information Access extension names, served by the test: it counts the connections it receives and
    // answers each, after Delay, with the certificate of the issuer (what a downloader looks for), or with 404 when it has none
    // (a downloader then caches nothing, so every fetch of it reaches this address and waits for the delay)
    private sealed class IssuerServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly byte[]? _certificate;
        private readonly TimeSpan _delay;
        private readonly List<Task> _handlers = [];
        private readonly Task _serving;
        private int _downloads;

        public IssuerServer(byte[]? certificate, TimeSpan delay)
        {
            _certificate = certificate;
            _delay = delay;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _serving = ServeAsync();
        }

        public int Port { get; }

        public int Downloads => Volatile.Read(ref _downloads);

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    TcpClient connection = await _listener.AcceptTcpClientAsync(_stop.Token);
                    Interlocked.Increment(ref _downloads);
                    lock (_handlers)
                    {
                        _handlers.Add(AnswerAsync(connection));
                    }
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                // The test is over: the count is read
            }
        }

        private async Task AnswerAsync(TcpClient connection)
        {
            using (connection)
            {
                try
                {
                    if (_delay > TimeSpan.Zero)
                    {
                        await Task.Delay(_delay, _stop.Token);
                    }

                    // The request is read before it is answered: closing a connection with unread data resets it, and a downloader
                    // that sees a reset may try again, which would add fetches that nobody made
                    NetworkStream stream = connection.GetStream();
                    byte[] request = new byte[8192];
                    int length = 0;
                    while (
                        length < request.Length
                        && !System
                            .Text.Encoding.ASCII.GetString(request, 0, length)
                            .Contains("\r\n\r\n", StringComparison.Ordinal)
                    )
                    {
                        int read = await stream.ReadAsync(request.AsMemory(length), _stop.Token);
                        if (read == 0)
                        {
                            break;
                        }

                        length += read;
                    }

                    byte[] body = _certificate ?? [];
                    byte[] header = System.Text.Encoding.ASCII.GetBytes(
                        _certificate is null
                            ? "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                            : $"HTTP/1.1 200 OK\r\nContent-Type: application/pkix-cert\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"
                    );
                    await stream.WriteAsync(header, _stop.Token);
                    await stream.WriteAsync(body, _stop.Token);
                    connection.Client.Shutdown(SocketShutdown.Send);
                }
                catch (Exception exception)
                    when (exception is OperationCanceledException or IOException or SocketException)
                {
                    // The downloader gave up or the test is over
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await _stop.CancelAsync();
                await _serving;
                Task[] handlers;
                lock (_handlers)
                {
                    handlers = [.. _handlers];
                }

                await Task.WhenAll(handlers);
            }
            finally
            {
                _listener.Dispose();
                _stop.Dispose();
            }
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheChainPolicyOfTheListenerDoesNotDownloadTheIssuerOfAClientCertificate(
        CancellationToken cancellationToken
    )
    {
        // The address of an issuer is in the certificate the client chose to send, so a server that fetched it would fetch what a
        // peer named (and a fetch is a request to an address of the peer's choice). The leaf names its issuer by an Authority
        // Information Access address that this test serves. The chain is built in this process with the policy the listener really
        // hands to the QUIC layer (the one the QUIC layer clones for each connection), so nothing else takes part: not the TLS stack
        // of a client, which on some platforms builds and downloads the chain it sends (Schannel does). It fetches nothing and
        // reports a partial chain. That this means something on a platform is shown by the control that follows this test
        // (TheChainPolicyDownloadControl...); on macOS the Apple chain builder (SecTrust) fetches no issuer whatever the policy says
        // (measured on macOS 27.2.1 by a host lead), so there this claim holds trivially and is not sensitive to the option
        using X509Certificate2 root = LoopbackCertificate.CreateAuthority("Root CA");
        using X509Certificate2 intermediate = LoopbackCertificate.CreateAuthority(
            "Intermediate CA",
            root
        );
        await using IssuerServer issuer = new(intermediate.RawData, TimeSpan.Zero);
        using X509Certificate2 clientCertificate = LoopbackCertificate.CreateClientIssuedBy(
            intermediate,
            $"http://127.0.0.1:{issuer.Port}/{Guid.NewGuid():N}/intermediate.cer"
        );
        await using LoopbackWebTransport server = await StartMutualAsync(validation: null);

        X509ChainPolicy? policy = server
            .Listener
            .ConnectionOptions
            .ServerAuthenticationOptions
            .CertificateChainPolicy;
        await Assert.That(policy).IsNotNull();
        await Assert.That(policy!.DisableCertificateDownloads).IsTrue();

        using (X509Chain chain = new() { ChainPolicy = policy.Clone() })
        {
            chain.Build(clientCertificate);
            X509ChainStatusFlags status = X509ChainStatusFlags.NoError;
            foreach (X509ChainStatus element in chain.ChainStatus)
            {
                status |= element.Status;
            }

            await Assert.That(status.HasFlag(X509ChainStatusFlags.PartialChain)).IsTrue();
        }

        await Assert.That(issuer.Downloads).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [SkipOnMacOs(
        "The Apple chain builder (SecTrust) fetches no issuer whatever the policy says (measured on macOS 27.2.1 by a host lead): there is no fetch to see, so the control cannot run."
    )]
    public async Task TheChainPolicyDownloadControlSeesAFetchWhenDownloadsAreAllowed(
        CancellationToken cancellationToken
    )
    {
        // The control of the test above: on a platform whose chain builder follows an Authority Information Access address (OpenSSL
        // on Linux, Windows), the same chain with the policy of the listener but downloads allowed does contact the address, so the
        // absence of a download in the test above is the effect of the option and not of a builder that cannot fetch. Red when this
        // platform's builder does not fetch: a finding to report, not a test to edit
        using X509Certificate2 root = LoopbackCertificate.CreateAuthority("Root CA");
        using X509Certificate2 intermediate = LoopbackCertificate.CreateAuthority(
            "Intermediate CA",
            root
        );
        await using IssuerServer issuer = new(intermediate.RawData, TimeSpan.Zero);
        using X509Certificate2 clientCertificate = LoopbackCertificate.CreateClientIssuedBy(
            intermediate,
            $"http://127.0.0.1:{issuer.Port}/{Guid.NewGuid():N}/intermediate.cer"
        );
        await using LoopbackWebTransport server = await StartMutualAsync(validation: null);

        X509ChainPolicy allowed =
            server.Listener.ConnectionOptions.ServerAuthenticationOptions.CertificateChainPolicy!.Clone();
        allowed.DisableCertificateDownloads = false;
        using (X509Chain control = new() { ChainPolicy = allowed })
        {
            control.Build(clientCertificate);
        }

        await Assert.That(issuer.Downloads).IsGreaterThanOrEqualTo(1);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheListenerFetchesNothingForAClientCertificateWhoseIssuerTheClientDidNotSend(
        CancellationToken cancellationToken
    )
    {
        // The end-to-end check that the QUIC layer applies that policy to the certificate a client really sends. The client sends
        // the leaf alone. The issuer address answers 404 after four seconds, so nothing is cached and every fetch of it waits.
        // A client whose TLS stack builds the chain it sends (Schannel, which may build it more than once) fetches before its connect
        // ends, and its connect is held for the delay. A fetch of the listener would hold the validation of the certificate, which
        // runs when the client's certificate has arrived, that is right after the client's connect: the callback of the listener
        // would start about four seconds late. So the listener's validation must start soon after the connect of the client,
        // whoever fetched; and a client that fetched nothing (Linux) must have caused no download at all. On macOS no chain builder
        // fetches (see the control of the in-process test), so there this test is not sensitive to the policy either
        TimeSpan delay = TimeSpan.FromSeconds(4);
        TimeSpan held = delay * 0.75;
        using X509Certificate2 root = LoopbackCertificate.CreateAuthority("Root CA");
        using X509Certificate2 intermediate = LoopbackCertificate.CreateAuthority(
            "Intermediate CA",
            root
        );
        await using IssuerServer issuer = new(certificate: null, delay);
        using X509Certificate2 clientCertificate = LoopbackCertificate.CreateClientIssuedBy(
            intermediate,
            $"http://127.0.0.1:{issuer.Port}/{Guid.NewGuid():N}/intermediate.cer"
        );
        Stopwatch clock = Stopwatch.StartNew();
        TaskCompletionSource<TimeSpan> validated = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        await using LoopbackWebTransport server = await StartMutualAsync(
            (_, _, _, _) =>
            {
                validated.TrySetResult(clock.Elapsed);
                return false;
            }
        );

        QuicClientConnectionOptions options = new()
        {
            RemoteEndPoint = server.Listener.LocalEndPoint,
            DefaultStreamErrorCode = 0,
            DefaultCloseErrorCode = 0,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                ApplicationProtocols = [SslApplicationProtocol.Http3],
                TargetHost = LoopbackCertificate.LoopbackName,
                ClientCertificates = new X509CertificateCollection { clientCertificate },
                RemoteCertificateValidationCallback = LoopbackCertificate.PinnedTo(
                    LoopbackCertificate.Thumbprint(server.Certificate)
                ),
            },
        };

        TimeSpan startedAt = clock.Elapsed;
        TimeSpan connectedAt;
        bool clientFetched;
        TimeSpan validationStartedAt;
        try
        {
            await using QuicConnection client = await QuicConnection
                .ConnectAsync(options, cancellationToken)
                .AsTask()
                .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
            connectedAt = clock.Elapsed;
            clientFetched = issuer.Downloads >= 1 && connectedAt - startedAt >= held;

            // Read inside the scope of the client: its disposal must not race the validation of the server
            validationStartedAt = await validated.Task.WaitAsync(
                LoopbackWebTransport.Timeout,
                cancellationToken
            );
        }
        catch (Exception exception)
            when (exception
                    is QuicException
                        or System.Security.Authentication.AuthenticationException
            )
        {
            // The server refused the certificate before the client's connect ended (a client that fetched for longer than the
            // handshake timeout allows, or a server that refused at once): the same measurements, taken now
            connectedAt = clock.Elapsed;
            clientFetched = issuer.Downloads >= 1 && connectedAt - startedAt >= held;
            validationStartedAt = await validated.Task.WaitAsync(
                LoopbackWebTransport.Timeout,
                cancellationToken
            );
        }

        await Assert.That(validationStartedAt - connectedAt).IsLessThan(held);

        // Where the client's TLS stack gives the intermediates it finds offline and fetches nothing (every backend but Schannel)
        // no download may have happened at all; a Schannel client fetches before its connect ends, which the timing above allows
        if (!OperatingSystem.IsWindows() || !clientFetched)
        {
            await Assert.That(issuer.Downloads).IsEqualTo(0);
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheOptionsAreNotReadAgainAfterTheListenerStartedAlsoWithASelector(
        CancellationToken cancellationToken
    )
    {
        // Finding F17 for the selector path: what the options of a connection are made from was copied when the listener started
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        int calls = 0;
        WebTransportListenerOptions options = new()
        {
            ServerCertificateSelector = _ =>
            {
                Interlocked.Increment(ref calls);
                return certificate;
            },
        };
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(options);

        options.ServerCertificateSelector = _ => throw new InvalidOperationException("Read again.");
        options.ClientCertificateRequired = true;
        options.HandshakeTimeout = TimeSpan.FromMilliseconds(1);

        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(ClientTrusting(certificate), cancellationToken)
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;
        await Assert.That(Volatile.Read(ref calls)).IsEqualTo(1);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AValidationCallbackWithoutRequiringClientCertificatesIsRefused(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await Assert
            .That(async () =>
                await WebTransportListener.ListenAsync(
                    new WebTransportListenerOptions
                    {
                        ServerCertificate = certificate,
                        ClientCertificateValidationCallback = new PinnedClients(
                            certificate
                        ).Validate,
                    },
                    cancellationToken
                )
            )
            .Throws<ArgumentException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AClientCertificateWithoutItsPrivateKeyIsRefusedBeforeAnythingIsSent(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 withKey = LoopbackCertificate.CreateClient();
        using X509Certificate2 publicOnly = X509CertificateLoader.LoadCertificate(withKey.RawData);
        WebTransportClientOptions options = new();
        options.ClientCertificates.Add(publicOnly);

        await Assert
            .That(async () =>
                await WebTransportSession.ConnectAsync(
                    new Uri("https://127.0.0.1:1/"),
                    options,
                    cancellationToken
                )
            )
            .Throws<ArgumentException>();
    }
}
