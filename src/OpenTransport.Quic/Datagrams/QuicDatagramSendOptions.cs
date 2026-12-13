// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenTransport.Quic;

/// <summary>
/// Options for <see cref="QuicConnection.SendDatagram(ReadOnlySpan{byte}, QuicDatagramSendOptions)"/>.
/// </summary>
[Flags]
public enum QuicDatagramSendOptions
{
    /// <summary>
    /// No options: the datagram is queued behind the datagrams already queued.
    /// </summary>
    None = 0,

    /// <summary>
    /// The datagram is sent before datagrams that were queued without this option.
    /// It does not change how datagrams are sent relative to stream data, which datagrams always precede.
    /// </summary>
    Priority = 1,

    /// <summary>
    /// The datagram is dropped instead of queued when it cannot be sent right away, for example when the congestion window is full.
    /// A datagram dropped this way is not reported to the caller; like a lost datagram, it is simply never delivered.
    /// </summary>
    DropIfBlocked = 2,
}
