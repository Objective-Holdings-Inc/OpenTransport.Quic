// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Threading.Tasks;

namespace OpenTransport.Benchmarks;

/// <summary>What the rows of B0 and R1 measure on one library: every operation is one benchmark invocation.</summary>
internal interface IEchoHarness : IAsyncDisposable
{
    /// <summary>A new connection (or session on a new connection): connect, accept, then close both ends.</summary>
    ValueTask ConnectAsync();

    /// <summary>One round trip of <paramref name="size"/> bytes on one stream that stays open between invocations.</summary>
    ValueTask EchoAsync(int size);

    /// <summary>One round trip of <paramref name="size"/> bytes on each of <see cref="Echo.Streams"/> streams at the same time.</summary>
    ValueTask EchoManyAsync(int size);
}

/// <summary>A harness whose library has datagrams.</summary>
internal interface IDatagramHarness
{
    /// <summary>One datagram of <paramref name="size"/> bytes to the server and the echo of it back.</summary>
    ValueTask DatagramAsync(int size);
}
