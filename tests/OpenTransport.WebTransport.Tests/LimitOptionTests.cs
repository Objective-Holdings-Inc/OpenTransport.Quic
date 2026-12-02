using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic.Tests;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// The deadlines and caps of the hardening package (docs/design/webtransport-lift.md, F10 and F12) are options with
/// validation: a value that cannot work is refused before anything is bound or sent, and an option that was copied when the
/// call started is not read again (F17).
/// </summary>
[NotInParallel]
public sealed class LimitOptionTests
{
    private const int TimeoutMs = 120_000;

    private static readonly TimeSpan[] s_invalidTimeouts =
    [
        TimeSpan.Zero,
        TimeSpan.FromSeconds(-1),
        System.Threading.Timeout.InfiniteTimeSpan,
        TimeSpan.FromHours(2),
    ];

    private static IEnumerable<(
        string Name,
        Action<WebTransportListenerOptions> Apply
    )> InvalidListenerOptions()
    {
        foreach (TimeSpan timeout in s_invalidTimeouts)
        {
            yield return ($"SettingsTimeout {timeout}", o => o.SettingsTimeout = timeout);
            yield return ($"StreamPrefaceTimeout {timeout}", o => o.StreamPrefaceTimeout = timeout);
            yield return (
                $"BufferedStreamTimeout {timeout}",
                o => o.BufferedStreamTimeout = timeout
            );
            yield return ($"CapsuleReadTimeout {timeout}", o => o.CapsuleReadTimeout = timeout);
        }

        yield return ("MaxConnections 0", o => o.MaxConnections = 0);
        yield return ("MaxSessionsPerConnection 0", o => o.MaxSessionsPerConnection = 0);
        yield return (
            "MaxSessionsPerConnection above MaxIncomingStreams",
            o =>
            {
                o.MaxIncomingStreams = 10;
                o.MaxSessionsPerConnection = 11;
            }
        );
        yield return (
            "MaxPendingRequestsPerConnection 0",
            o => o.MaxPendingRequestsPerConnection = 0
        );
        yield return ("MaxStreamsPerSession 0", o => o.MaxStreamsPerSession = 0);
        yield return (
            "ReceivedDatagramQueueMaxBytes 48 (an entry alone is 49)",
            o => o.ReceivedDatagramQueueMaxBytes = 48
        );
        yield return ("MaxConnectionMemory 1 KiB", o => o.MaxConnectionMemory = 1024);
        yield return ("TimeProvider null", o => o.TimeProvider = null!);
    }

    private static IEnumerable<(
        string Name,
        Action<WebTransportClientOptions> Apply
    )> InvalidClientOptions()
    {
        foreach (TimeSpan timeout in s_invalidTimeouts)
        {
            yield return ($"SettingsTimeout {timeout}", o => o.SettingsTimeout = timeout);
            yield return ($"StreamPrefaceTimeout {timeout}", o => o.StreamPrefaceTimeout = timeout);
            yield return (
                $"BufferedStreamTimeout {timeout}",
                o => o.BufferedStreamTimeout = timeout
            );
            yield return ($"CapsuleReadTimeout {timeout}", o => o.CapsuleReadTimeout = timeout);
        }

        yield return ("MaxStreamsPerSession 0", o => o.MaxStreamsPerSession = 0);
        yield return (
            "ReceivedDatagramQueueMaxBytes 48 (an entry alone is 49)",
            o => o.ReceivedDatagramQueueMaxBytes = 48
        );
        yield return ("MaxConnectionMemory 1 KiB", o => o.MaxConnectionMemory = 1024);
        yield return ("TimeProvider null", o => o.TimeProvider = null!);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheListenerRefusesALimitThatCannotWork(CancellationToken cancellationToken)
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        foreach (
            (string name, Action<WebTransportListenerOptions> apply) in InvalidListenerOptions()
        )
        {
            WebTransportListenerOptions options = new()
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ServerCertificate = certificate,
            };
            apply(options);

            ArgumentException? exception = await Assert
                .That(async () =>
                    await WebTransportListener.ListenAsync(options, cancellationToken)
                )
                .Throws<ArgumentException>()
                .Because(name);
            await Assert.That(exception).IsNotNull().Because(name);
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheClientRefusesALimitThatCannotWorkBeforeItConnects(
        CancellationToken cancellationToken
    )
    {
        foreach ((string name, Action<WebTransportClientOptions> apply) in InvalidClientOptions())
        {
            WebTransportClientOptions options = new();
            apply(options);

            // Port 1 refuses a connection: only a refused option can throw an ArgumentException here
            ArgumentException? exception = await Assert
                .That(async () =>
                    await WebTransportSession.ConnectAsync(
                        new Uri("https://127.0.0.1:1/"),
                        options,
                        cancellationToken
                    )
                )
                .Throws<ArgumentException>()
                .Because(name);
            await Assert.That(exception).IsNotNull().Because(name);
        }
    }

    [Test]
    public async Task TheDefaultsAreTheDocumentedOnes()
    {
        WebTransportListenerOptions listener = new();
        await Assert.That(listener.SettingsTimeout).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(listener.StreamPrefaceTimeout).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(listener.BufferedStreamTimeout).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(listener.CapsuleReadTimeout).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(listener.MaxConnections).IsEqualTo(256);
        await Assert.That(listener.MaxSessionsPerConnection).IsEqualTo(100);
        await Assert.That(listener.MaxPendingRequestsPerConnection).IsEqualTo(16);
        await Assert.That(listener.MaxStreamsPerSession).IsEqualTo(100);
        await Assert.That(listener.MaxConnectionMemory).IsEqualTo(8 * 1024 * 1024);
        await Assert.That(listener.TimeProvider).IsEqualTo(TimeProvider.System);
    }
}
