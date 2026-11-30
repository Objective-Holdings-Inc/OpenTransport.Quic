using System;
using System.Collections.Generic;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.HostNameTests;

/// <summary>
/// The Linux host-name check of OpenTransport.Quic is a rewrite on <c>X509Certificate2.MatchesHostname</c>; the
/// framework's System.Net.Quic calls OpenSSL. A case passes when both libraries give the same result, and a failing
/// case names both results.
/// </summary>
[NotInParallel]
public sealed class HostNameDifferentialTests
{
    private const int TIMEOUT_MS = 60_000;

    public static IEnumerable<Func<HostNameCase>> Cases() => HostNameCases.All();

    [Test]
    [Timeout(TIMEOUT_MS)]
    [MethodDataSource(nameof(Cases))]
    public async Task OursAgreesWithSystemNetQuic(
        HostNameCase hostNameCase,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(hostNameCase);
        using X509Certificate2 certificate = Probe.CreateCertificate(hostNameCase);

        ProbeResult baseline = await Probe.RunBaselineAsync(
            certificate,
            hostNameCase.TargetHost,
            cancellationToken
        );
        ProbeResult ours = await Probe.RunOursAsync(
            certificate,
            hostNameCase.TargetHost,
            cancellationToken
        );

        Console.WriteLine(
            $"{hostNameCase.Name}\n  System.Net.Quic: {baseline}\n  OpenTransport.Quic: {ours}"
        );

        // The names are compared by the verdict (name mismatch or not) and by whether the connect worked.
        await Assert
            .That((ours.NameMismatch, ours.Handshake))
            .IsEqualTo((baseline.NameMismatch, baseline.Handshake))
            .Because(
                $"{hostNameCase.Name}: System.Net.Quic gave [{baseline}], OpenTransport.Quic gave [{ours}]"
            );
    }
}
