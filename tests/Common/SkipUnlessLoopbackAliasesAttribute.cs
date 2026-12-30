// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Globalization;
using System.Threading.Tasks;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// For a test that binds 127.0.0.2 up to 127.0.0.(1 + n). It skips, and says why in the test report, only on macOS and only when one
/// of those addresses cannot be bound (<see cref="LoopbackAliases"/>): a test that needs a host the machine does not have must
/// report that it was not exercised, not pass by returning early and not fail on the environment. On Linux and Windows it never
/// skips: a bind that fails there is a failure of the test.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SkipUnlessLoopbackAliasesAttribute : SkipAttribute
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="extraAddresses">How many addresses beside 127.0.0.1 the test binds: 127.0.0.2 up to 127.0.0.(1 + n).</param>
    public SkipUnlessLoopbackAliasesAttribute(int extraAddresses)
        : base(SkipReason(extraAddresses)) => ExtraAddresses = extraAddresses;

    /// <summary>How many addresses beside 127.0.0.1 the test binds.</summary>
    public int ExtraAddresses { get; }

    /// <inheritdoc />
    public override Task<bool> ShouldSkip(TestRegisteredContext context) =>
        Task.FromResult(SkipsOnThisHost(ExtraAddresses));

    /// <summary>The decision of the attribute: true only on macOS, and only when 127.0.0.2 up to 127.0.0.(1 + n) cannot all be bound.</summary>
    /// <param name="extraAddresses">How many addresses beside 127.0.0.1 the test binds.</param>
    /// <returns>True when a test that binds them is reported as skipped on this host.</returns>
    public static bool SkipsOnThisHost(int extraAddresses) =>
        OperatingSystem.IsMacOS() && !LoopbackAliases.AreBindable(extraAddresses);

    private static string SkipReason(int extraAddresses) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"needs the loopback addresses 127.0.0.2 to 127.0.0.{LoopbackAliases.LastOctet(extraAddresses)}, and this macOS host cannot bind all of them (it has only 127.0.0.1 unless they are added as aliases): add them (CONTRIBUTING.md, \"Loopback aliases on macOS\") to run this test"
        );
}
