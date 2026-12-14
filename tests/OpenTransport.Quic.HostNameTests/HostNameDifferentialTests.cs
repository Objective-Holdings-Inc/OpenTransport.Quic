// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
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
/// case names both results. A case marked as intentionally stricter on this platform passes when this library refuses
/// the name and the framework accepts it; this library never accepts a name the framework refuses.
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

        // A name this library accepts is a name the framework accepts: a difference is never in the loose direction.
        if (!ours.NameMismatch)
        {
            await Assert
                .That(baseline.NameMismatch)
                .IsFalse()
                .Because(
                    $"{hostNameCase.Name}: OpenTransport.Quic accepted the name but System.Net.Quic gave [{baseline}]"
                );
        }

        if (hostNameCase.IsIntentionallyStricterHere)
        {
            // Pinned so a change in either library is noticed: the framework accepts, this library refuses.
            await Assert
                .That((baseline.NameMismatch, ours.NameMismatch))
                .IsEqualTo((false, true))
                .Because(
                    $"{hostNameCase.Name}: System.Net.Quic gave [{baseline}], OpenTransport.Quic gave [{ours}]"
                );
            return;
        }

        // Every other case: the same verdict (name mismatch or not) and the same connect result.
        await Assert
            .That((ours.NameMismatch, ours.Handshake))
            .IsEqualTo((baseline.NameMismatch, baseline.Handshake))
            .Because(
                $"{hostNameCase.Name}: System.Net.Quic gave [{baseline}], OpenTransport.Quic gave [{ours}]"
            );
    }
}
