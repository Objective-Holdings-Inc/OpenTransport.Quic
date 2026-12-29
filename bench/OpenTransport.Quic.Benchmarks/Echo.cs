// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTransport.Benchmarks;

/// <summary>
/// The stream work every harness shares, written once against <see cref="Stream"/>, so the libraries differ only in what is being
/// measured: the server end of an echo stream and the client end of one round trip.
/// </summary>
internal static class Echo
{
    /// <summary>The largest message of any row (1 MiB), and the size of the buffers.</summary>
    internal const int MaxMessage = 1024 * 1024;

    /// <summary>How many streams the concurrent rows open.</summary>
    internal const int Streams = 100;

    /// <summary>Writes back what it reads until the client completes its writes, then returns.</summary>
    internal static async Task ServeAsync(Stream stream)
    {
        byte[] buffer = new byte[64 * 1024];
        int read;
        while (
            (read = await stream.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false))
            > 0
        )
        {
            await stream
                .WriteAsync(buffer.AsMemory(0, read), CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// One round trip: writes <paramref name="size"/> bytes and reads them back. The read starts first, because a message larger
    /// than the receive windows needs the reader to run while the writer is still writing.
    /// </summary>
    internal static async ValueTask ExchangeAsync(
        Stream stream,
        byte[] send,
        byte[] receive,
        int size
    )
    {
        Task reading = ReadAsync(stream, receive, size);
        await stream
            .WriteAsync(send.AsMemory(0, size), CancellationToken.None)
            .ConfigureAwait(false);
        await reading.ConfigureAwait(false);
    }

    /// <summary>One round trip on every stream at once.</summary>
    internal static async ValueTask ExchangeAllAsync(
        Stream[] streams,
        byte[][] send,
        byte[][] receive,
        int size
    )
    {
        var round = new Task[streams.Length];
        for (int i = 0; i < streams.Length; i++)
        {
            round[i] = ExchangeAsync(streams[i], send[i], receive[i], size).AsTask();
        }

        await Task.WhenAll(round).ConfigureAwait(false);
    }

    private static async Task ReadAsync(Stream stream, byte[] receive, int size) =>
        await stream
            .ReadExactlyAsync(receive.AsMemory(0, size), CancellationToken.None)
            .ConfigureAwait(false);
}
