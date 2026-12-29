// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

namespace OpenTransport.Quic.AllocationTests;

/// <summary>
/// Measures managed allocations of a steady-state operation. A parser runs on one thread, so the bytes the current thread
/// allocated are exact; an operation that crosses the native callbacks of msquic allocates on other threads too, so the
/// bytes the whole process allocated are read, in a process that runs nothing else (every test of this project is
/// <c>NotInParallel</c>). The policy for the limits is in docs/design/benchmarks.md, section 3.
/// </summary>
internal static class AllocationMeter
{
    internal const int Warmup = 200;
    internal const int Iterations = 1000;

    /// <summary>Bytes the calling thread allocates per call of <paramref name="operation"/> after <see cref="Warmup"/> calls.</summary>
    internal static double PerCallOnThread(Action operation)
    {
        for (int i = 0; i < Warmup; i++)
        {
            operation();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Iterations; i++)
        {
            operation();
        }

        long after = GC.GetAllocatedBytesForCurrentThread();
        return (after - before) / (double)Iterations;
    }

    /// <summary>The bytes the whole process has allocated so far, after the heap has settled.</summary>
    internal static long ProcessBytesNow()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GC.GetTotalAllocatedBytes(precise: true);
    }

    /// <summary>
    /// Writes the measurement and checks it against its limit. A path that is allocation free has the limit 0 and is exact;
    /// any other limit is the largest value measured plus 10 percent, rounded up, or for a difference gate the limit the policy sets
    /// (the table and the policy in docs/design/benchmarks.md, section 3).
    /// </summary>
    internal static async Task CheckAsync(string path, double bytesPerOperation, double limit)
    {
        Console.WriteLine(
            $"ALLOCATION {path}: {bytesPerOperation:0.##} B per operation (limit {limit:0.##})"
        );
        await Assert.That(bytesPerOperation).IsLessThanOrEqualTo(limit);
    }
}
