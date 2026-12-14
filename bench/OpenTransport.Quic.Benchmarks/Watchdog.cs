// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Diagnostics;
using System.Threading;

namespace OpenTransport.Benchmarks;

/// <summary>
/// Ends the process when a datagram operation has not completed for 30 seconds. A datagram is not retransmitted, so a lost one
/// would leave a round trip waiting forever and hang the run; a token on every call would put a registration into the
/// allocation columns of the rows. One thread looks at the start time of the operation in flight, twice a second, and an
/// operation costs two writes of a long.
/// </summary>
internal static class Watchdog
{
    private static readonly long s_limit = 30 * Stopwatch.Frequency;
    private static long s_started;
    private static int s_running;

    /// <summary>Marks the start of an operation that can be lost.</summary>
    internal static void Begin()
    {
        if (Volatile.Read(ref s_running) == 0 && Interlocked.Exchange(ref s_running, 1) == 0)
        {
            new Thread(Watch) { IsBackground = true, Name = "benchmark watchdog" }.Start();
        }

        Volatile.Write(ref s_started, Stopwatch.GetTimestamp());
    }

    /// <summary>Marks its end.</summary>
    internal static void End() => Volatile.Write(ref s_started, 0);

    private static void Watch()
    {
        while (true)
        {
            Thread.Sleep(500);
            long started = Volatile.Read(ref s_started);
            if (started != 0 && Stopwatch.GetTimestamp() - started > s_limit)
            {
                Console.Error.WriteLine(
                    "FAIL: a datagram round trip did not complete in 30 seconds (a datagram was lost); ending the run."
                );
                Environment.Exit(3);
            }
        }
    }
}
