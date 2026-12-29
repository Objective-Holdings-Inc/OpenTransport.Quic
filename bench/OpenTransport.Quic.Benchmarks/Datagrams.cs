// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenTransport.Benchmarks;

internal static class Datagrams
{
    /// <summary>
    /// The size of the datagram of every row: 1,200 bytes, the smallest UDP payload every QUIC path carries (RFC 9000, section 14).
    /// A datagram of this size can be sent when path MTU discovery has raised the limit above its initial value, so a harness waits for that.
    /// </summary>
    internal const int Size = 1200;
}
