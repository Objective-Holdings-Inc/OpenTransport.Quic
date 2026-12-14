// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Linq;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// The datagram capability is known when <c>ConnectAsync</c> and <c>AcceptConnectionAsync</c> complete: a send right after them is
/// accepted at <see cref="QuicConnection.DatagramMaxSendLength"/>, on both sides, however busy the host is. msquic raises
/// DATAGRAM_STATE_CHANGED for the server only when a path MTU change follows the handshake, which can be after the accept returns, so the
/// library queries the state when the connection is established (docs/design/datagram-api.md § 3.3). Every test runs alone: the loops load the host.
/// </summary>
[NotInParallel]
public sealed class DatagramCapabilityTests
{
    private const int Connections = 200;
    private const int Workers = 8;
    private const int TimeoutMs = 300_000;

    /// <summary>
    /// 200 connections on each of 8 workers at once, each one sending a datagram of exactly the advertised maximum, in both directions, as the
    /// first thing after connect and accept. Any connection that is not ready, refuses the send or delivers no datagram is counted.
    /// </summary>
    [Test]
    [Timeout(TimeoutMs)]
    public async Task SendRightAfterConnectAndAcceptIsAcceptedAtTheAdvertisedMaximum(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        byte[] thumbprint = LoopbackCertificate.Thumbprint(certificate);

        Outcome[] outcomes = await Task.WhenAll(
            Enumerable
                .Range(0, Workers)
                .Select(_ =>
                    Task.Run(
                        () => RunWorkerAsync(certificate, thumbprint, cancellationToken),
                        cancellationToken
                    )
                )
        );

        int serverNotReady = outcomes.Sum(o => o.ServerNotReady);
        int clientNotReady = outcomes.Sum(o => o.ClientNotReady);
        int sendRefused = outcomes.Sum(o => o.SendRefused);
        int notDelivered = outcomes.Sum(o => o.NotDelivered);
        Console.WriteLine(
            $"capability stress: {Workers * Connections} connections, server not ready {serverNotReady}, client not ready {clientNotReady}, send refused {sendRefused}, not delivered {notDelivered}"
        );

        await Assert.That(serverNotReady).IsEqualTo(0);
        await Assert.That(clientNotReady).IsEqualTo(0);
        await Assert.That(sendRefused).IsEqualTo(0);
        await Assert.That(notDelivered).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ThePeerThatDisabledDatagramsIsKnownWhenConnectAndAcceptComplete(
        CancellationToken cancellationToken
    )
    {
        const int Rounds = 50;
        for (int i = 0; i < Rounds; i++)
        {
            // Only the server receives datagrams: the client may send and the server may not.
            await using LoopbackPair pair = await LoopbackPair.CreateAsync(
                true,
                false,
                cancellationToken
            );
            await Assert.That(pair.Client.DatagramSendEnabled).IsTrue();
            await Assert.That(pair.Client.DatagramMaxSendLength).IsGreaterThan(0);
            await Assert.That(pair.Server.DatagramSendEnabled).IsFalse();
            await Assert.That(pair.Server.DatagramMaxSendLength).IsEqualTo(0);
        }
    }

    private static async Task<Outcome> RunWorkerAsync(
        X509Certificate2 certificate,
        byte[] thumbprint,
        CancellationToken cancellationToken
    )
    {
        await using QuicListener listener = await LoopbackPair.ListenAsync(
            certificate,
            true,
            cancellationToken
        );
        RemoteCertificateValidationCallback validation = LoopbackCertificate.PinnedTo(thumbprint);
        Outcome outcome = new();
        byte[] buffer = new byte[ushort.MaxValue];

        for (int i = 0; i < Connections; i++)
        {
            ValueTask<QuicConnection> accept = listener.AcceptConnectionAsync(cancellationToken);
            await using QuicConnection client = await QuicConnection.ConnectAsync(
                LoopbackPair.ClientOptions(listener.LocalEndPoint, validation, true),
                cancellationToken
            );
            await using QuicConnection server = await accept;

            // Nothing is awaited between the accept and these reads and sends.
            bool clientReady = client.DatagramSendEnabled && client.DatagramMaxSendLength > 0;
            bool serverReady = server.DatagramSendEnabled && server.DatagramMaxSendLength > 0;
            outcome.ClientNotReady += clientReady ? 0 : 1;
            outcome.ServerNotReady += serverReady ? 0 : 1;
            if (!clientReady || !serverReady)
            {
                continue;
            }

            try
            {
                client.SendDatagram(new byte[client.DatagramMaxSendLength]);
                server.SendDatagram(new byte[server.DatagramMaxSendLength]);
            }
            catch (Exception ex)
                when (ex is ArgumentOutOfRangeException or InvalidOperationException)
            {
                outcome.SendRefused++;
                continue;
            }

            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken
            );
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                // Datagrams are unreliable and the client's first one can reach the server before the server has finished its handshake,
                // which drops it (about 1 connection in 500 on loopback; it has nothing to do with the capability). So the server's datagram
                // must arrive, and the client then sends a second one, at the same length, which proves the client's maximum end to end.
                await client.ReceiveDatagramAsync(buffer, timeout.Token);
                client.SendDatagram(new byte[client.DatagramMaxSendLength]);
                await server.ReceiveDatagramAsync(buffer, timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                outcome.NotDelivered++;
            }
        }

        return outcome;
    }

    private sealed class Outcome
    {
        internal int ClientNotReady;
        internal int ServerNotReady;
        internal int SendRefused;
        internal int NotDelivered;
    }
}
