// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Net;
using System.Threading.Tasks;
using OpenTransport.Quic.Tests;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// The probe behind <see cref="SkipUnlessLoopbackAliasesAttribute"/> (issue #61): a test that needs 127.0.0.2 and up is skipped on
/// a macOS host without the aliases, and nowhere else.
/// </summary>
public sealed class LoopbackAliasesTests
{
    [Test]
    public async Task TheLoopbackAddressOfEveryHostCanBeBound()
    {
        await Assert.That(LoopbackAliases.IsBindable(IPAddress.Loopback)).IsTrue();
    }

    [Test]
    public async Task AnAddressNoInterfaceOwnsCannotBeBound()
    {
        // 192.0.2.0/24 is TEST-NET-1 (RFC 5737): documentation addresses that no interface carries
        await Assert.That(LoopbackAliases.IsBindable(IPAddress.Parse("192.0.2.1"))).IsFalse();
    }

    [Test]
    [SkipOnMacOs(
        "macOS has only 127.0.0.1 on lo0 unless the aliases are added: what it answers is the subject of the skip, not of this test"
    )]
    public async Task OnLinuxAndWindowsTheAddressesOfTheAdmissionTestsCanBeBound()
    {
        // The premise of the attribute: where it must not skip, the bind succeeds. 32 is the most any test needs (127.0.0.33)
        await Assert.That(LoopbackAliases.AreBindable(32)).IsTrue();
    }

    [Test]
    [SkipOnMacOs(
        "macOS has only 127.0.0.1 on lo0 unless the aliases are added: whether the attribute skips there is the subject of the skip, not of this test"
    )]
    public async Task TheAttributeNeverSkipsTheAdmissionTestsOnLinuxAndWindows()
    {
        // 1, 31 and 32 are the counts the nine tests carry: a test that is skipped on a host that can run it is a hole in the gate
        await Assert.That(SkipUnlessLoopbackAliasesAttribute.SkipsOnThisHost(1)).IsFalse();
        await Assert.That(SkipUnlessLoopbackAliasesAttribute.SkipsOnThisHost(31)).IsFalse();
        await Assert.That(SkipUnlessLoopbackAliasesAttribute.SkipsOnThisHost(32)).IsFalse();
    }

    [Test]
    [Arguments(0)]
    [Arguments(254)]
    public async Task ACountOfAddressesThatIsNoLastOctetIsRefused(int extraAddresses)
    {
        await Assert
            .That(() => LoopbackAliases.AreBindable(extraAddresses))
            .Throws<ArgumentOutOfRangeException>();
    }
}
