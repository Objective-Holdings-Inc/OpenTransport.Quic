using System;
using System.Collections.Generic;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic.Interop;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

[NotInParallel]
public sealed class ConnectionTests
{
    private const int TIMEOUT_MS = 60_000;

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task CleanShutdownLeavesNoOpenHandles(CancellationToken cancellationToken)
    {
        // Warm up so the shared msquic state exists before the baseline is taken.
        await (await LoopbackPair.CreateAsync(true, true, cancellationToken)).DisposeAsync();

        long configurations = MsQuicSafeHandle.OpenCount(MsQuicHandleType.Configuration);
        long listeners = MsQuicSafeHandle.OpenCount(MsQuicHandleType.Listener);
        long connections = MsQuicSafeHandle.OpenCount(MsQuicHandleType.Connection);
        long streams = MsQuicSafeHandle.OpenCount(MsQuicHandleType.Stream);
        ulong nativeConnections = MsQuicApi.ActiveConnectionCount;
        ulong nativeStreams = MsQuicApi.ActiveStreamCount;

        LoopbackPair pair = await LoopbackPair.CreateAsync(true, true, cancellationToken);
        await Assert
            .That(MsQuicSafeHandle.OpenCount(MsQuicHandleType.Connection))
            .IsEqualTo(connections + 2);
        await Assert.That(MsQuicApi.ActiveConnectionCount).IsEqualTo(nativeConnections + 2);

        // Datagrams in flight while the connection goes away must still release their native memory.
        for (int i = 0; i < 100; i++)
        {
            pair.Client.SendDatagram(new byte[100]);
        }

        QuicStream stream = await pair.Client.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );
        await stream.WriteAsync(new byte[] { 1 }, cancellationToken);
        QuicStream serverStream = await pair.Server.AcceptInboundStreamAsync(cancellationToken);
        await serverStream.DisposeAsync();
        await stream.DisposeAsync();
        await pair.Client.CloseAsync(7, cancellationToken);
        await pair.DisposeAsync();

        await Assert
            .That(MsQuicSafeHandle.OpenCount(MsQuicHandleType.Configuration))
            .IsEqualTo(configurations);
        await Assert
            .That(MsQuicSafeHandle.OpenCount(MsQuicHandleType.Listener))
            .IsEqualTo(listeners);
        await Assert
            .That(MsQuicSafeHandle.OpenCount(MsQuicHandleType.Connection))
            .IsEqualTo(connections);
        await Assert.That(MsQuicSafeHandle.OpenCount(MsQuicHandleType.Stream)).IsEqualTo(streams);
        await Assert.That(MsQuicApi.ActiveConnectionCount).IsEqualTo(nativeConnections);
        await Assert.That(MsQuicApi.ActiveStreamCount).IsEqualTo(nativeStreams);
        await Assert.That(QuicConnection.OutstandingDatagramSends).IsEqualTo(0L);
    }

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task ClientWithTheWrongPinnedThumbprintFailsToConnect(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using QuicListener listener = await LoopbackPair.ListenAsync(
            certificate,
            true,
            cancellationToken
        );

        long connections = MsQuicSafeHandle.OpenCount(MsQuicHandleType.Connection);
        ValueTask<QuicConnection> accept = listener.AcceptConnectionAsync(cancellationToken);

        byte[] wrong = new byte[32];
        byte[]? presentedThumbprint = null;
        RemoteCertificateValidationCallback pinned = LoopbackCertificate.PinnedTo(wrong);
        QuicClientConnectionOptions options = LoopbackPair.ClientOptions(
            listener.LocalEndPoint,
            (sender, certificateSeen, chain, errors) =>
            {
                presentedThumbprint = certificateSeen is null
                    ? null
                    : LoopbackCertificate.Thumbprint(certificateSeen);
                return pinned(sender, certificateSeen, chain, errors);
            },
            true
        );

        Exception? failure = null;
        try
        {
            await using QuicConnection connected = await QuicConnection.ConnectAsync(
                options,
                cancellationToken
            );
        }
        catch (AuthenticationException ex)
        {
            failure = ex;
        }

        await Assert.That(failure).IsNotNull();
        // The validation callback saw the server's real certificate; it was rejected because of the pin.
        await Assert.That(presentedThumbprint).IsNotNull();
        await Assert
            .That(
                presentedThumbprint!
                    .AsSpan()
                    .SequenceEqual(LoopbackCertificate.Thumbprint(certificate))
            )
            .IsTrue();

        // The server never hands out a connection whose handshake failed: the failure surfaces from accept.
        Exception? serverFailure = null;
        try
        {
            await using QuicConnection accepted = await accept;
        }
        catch (Exception ex) when (ex is QuicException or AuthenticationException)
        {
            serverFailure = ex;
        }

        Console.WriteLine($"client failure: {failure!.GetType().Name}: {failure.Message}");
        Console.WriteLine(
            $"server failure: {serverFailure?.GetType().Name}: {serverFailure?.Message}"
        );
        await Assert.That(serverFailure).IsNotNull();
        await Assert
            .That(MsQuicSafeHandle.OpenCount(MsQuicHandleType.Connection))
            .IsEqualTo(connections);
    }

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task ClientWithoutAValidationCallbackIsRefusedBeforeConnecting(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using QuicListener listener = await LoopbackPair.ListenAsync(
            certificate,
            true,
            cancellationToken
        );
        QuicClientConnectionOptions options = LoopbackPair.ClientOptions(
            listener.LocalEndPoint,
            null!,
            true
        );

        NotSupportedException? failure = null;
        try
        {
            await using QuicConnection connected = await QuicConnection.ConnectAsync(
                options,
                cancellationToken
            );
        }
        catch (NotSupportedException ex)
        {
            failure = ex;
        }

        await Assert.That(failure).IsNotNull();
    }

    [Test]
    public async Task LibraryVersionAndStatusLayout()
    {
        Version version = MsQuicApi.Instance.Version;
        Console.WriteLine($"libmsquic {version}");
        await Assert.That(version >= new Version(2, 2, 2)).IsTrue();
    }
}
