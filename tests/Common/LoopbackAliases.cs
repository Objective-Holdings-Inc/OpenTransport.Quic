// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Net;
using System.Net.Sockets;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// The tests that play several hosts on one machine bind the sources 127.0.0.2, 127.0.0.3, and so on. Linux and Windows answer for all
/// of 127.0.0.0/8; macOS has only 127.0.0.1 on its loopback interface unless the others are added as aliases (CONTRIBUTING.md,
/// "Loopback aliases on macOS"). This asks the operating system whether they can be bound, when each test that needs them is registered.
/// </summary>
internal static class LoopbackAliases
{
    /// <summary>Whether 127.0.0.2 up to 127.0.0.(1 + <paramref name="extraAddresses"/>) can all be bound.</summary>
    /// <param name="extraAddresses">How many addresses beside 127.0.0.1, 1 to 253.</param>
    /// <returns>False when a bind fails with <see cref="SocketError.AddressNotAvailable"/>. Any other failure is thrown.</returns>
    public static bool AreBindable(int extraAddresses)
    {
        int lastOctet = LastOctet(extraAddresses);
        for (int last = 2; last <= lastOctet; last++)
        {
            if (!IsBindable(new IPAddress([127, 0, 0, (byte)last])))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The last octet of the highest address a test needs: 1 + <paramref name="extraAddresses"/>.</summary>
    /// <param name="extraAddresses">How many addresses beside 127.0.0.1, 1 to 253.</param>
    /// <returns>The last octet, 2 to 254.</returns>
    public static int LastOctet(int extraAddresses)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(extraAddresses, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(extraAddresses, 253);
        return 1 + extraAddresses;
    }

    /// <summary>Whether a datagram socket can be bound to <paramref name="address"/> (port 0).</summary>
    /// <param name="address">The local address to try.</param>
    /// <returns>False only when the address is not one of this host (<see cref="SocketError.AddressNotAvailable"/>).</returns>
    public static bool IsBindable(IPAddress address)
    {
        using var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Bind(new IPEndPoint(address, 0));
            return true;
        }
        catch (SocketException exception)
            when (exception.SocketErrorCode == SocketError.AddressNotAvailable)
        {
            return false;
        }
    }
}
