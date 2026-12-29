// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Net;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Round 1 of the review of PR OpenTransport.Quic-archive#36, security blocker 1: <see cref="WebTransportListenerOptions.MaxConnectionsPerAddress"/>
/// counted every IPv6 address on its own, so one host with an ordinary /64 had 2^64 addresses to fill the 512 places of the QUIC
/// backlog with. An IPv6 address is counted under its /64 (with its scope), an IPv4 address and an IPv4 address mapped into IPv6
/// under the IPv4 address itself.
/// </summary>
public sealed class AddressKeyTests
{
    [Test]
    [Arguments("2001:db8:1:2::1", "2001:db8:1:2::ffff")]
    [Arguments("2001:db8:1:2::1", "2001:db8:1:2:ffff:ffff:ffff:ffff")]
    [Arguments("2001:db8:1:2:abcd:1:2:3", "2001:db8:1:2::")]
    [Arguments("fe80::1%3", "fe80::2%3")]
    [Arguments("::1", "::2")]
    [Arguments("::ffff:192.0.2.1", "192.0.2.1")]
    public async Task AddressesOfOneHostShareAKey(string first, string second)
    {
        await Assert
            .That(WebTransportListener.AddressKey(IPAddress.Parse(first)))
            .IsEqualTo(WebTransportListener.AddressKey(IPAddress.Parse(second)));
    }

    [Test]
    [Arguments("2001:db8:1:2::1", "2001:db8:1:3::1")] // the next /64
    [Arguments("2001:db8:1:2::1", "2001:db8:1:1:ffff:ffff:ffff:ffff")] // the last address of the /64 before
    [Arguments("fe80::1%3", "fe80::1%4")] // one link-local prefix on two links
    [Arguments("192.0.2.1", "192.0.2.2")] // IPv4 addresses are hosts
    [Arguments("::ffff:192.0.2.1", "::ffff:192.0.2.2")]
    [Arguments("192.0.2.1", "::c000:201")] // an IPv4-compatible IPv6 address is IPv6
    public async Task AddressesOfDifferentHostsDoNot(string first, string second)
    {
        await Assert
            .That(WebTransportListener.AddressKey(IPAddress.Parse(first)))
            .IsNotEqualTo(WebTransportListener.AddressKey(IPAddress.Parse(second)));
    }

    [Test]
    public async Task TheKeyOfAnIPv6AddressIsItsPrefixWithTheScope()
    {
        IPAddress key = WebTransportListener.AddressKey(IPAddress.Parse("fe80::1234:5678%7"));
        await Assert.That(key).IsEqualTo(IPAddress.Parse("fe80::%7"));
        await Assert.That(key.ScopeId).IsEqualTo(7L);
        await Assert
            .That(WebTransportListener.AddressKey(IPAddress.Parse("::ffff:10.1.2.3")))
            .IsEqualTo(IPAddress.Parse("10.1.2.3"));
    }
}
