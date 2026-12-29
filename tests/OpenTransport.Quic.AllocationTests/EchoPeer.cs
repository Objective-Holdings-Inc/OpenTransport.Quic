// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTransport.Quic.AllocationTests;

/// <summary>
/// The server end of a stream: writes back what it reads until the client completes its writes, then completes its own. It
/// takes no cancellation token (registering one allocates on every call, which would put the cost of a caller's choice into the
/// gate), so a failed test must end it another way: disposing the peer first disposes the client stream, which aborts the
/// read of the echo, and then waits for the echo and disposes the server stream.
/// </summary>
internal sealed class EchoPeer : IAsyncDisposable
{
    private readonly Stream _server;
    private readonly Stream _client;
    private readonly Task _echo;

    internal EchoPeer(Stream server, Stream client)
    {
        _server = server;
        _client = client;
        _echo = EchoAsync(server);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _echo;
        await _server.DisposeAsync();
    }

    private static async Task EchoAsync(Stream stream)
    {
        byte[] buffer = new byte[1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, CancellationToken.None)) > 0)
        {
            await stream.WriteAsync(buffer.AsMemory(0, read), CancellationToken.None);
        }
    }
}
