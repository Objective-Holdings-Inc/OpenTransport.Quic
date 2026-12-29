// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>A deadline ends in exactly one way: it expires and runs its callback once, or it is disposed and never runs it.</summary>
public sealed class ReadDeadlineTests
{
    [Test]
    public async Task AnExpiredDeadlineRunsItsCallbackOnceAndIsExpired()
    {
        ManualTimeProvider time = new();
        int calls = 0;
        using ReadDeadline deadline = new(
            TimeSpan.FromSeconds(5),
            time,
            () => Interlocked.Increment(ref calls)
        );

        time.Advance(TimeSpan.FromSeconds(4));
        await Assert.That(deadline.IsExpired).IsFalse();
        time.Advance(TimeSpan.FromSeconds(1));
        time.Advance(TimeSpan.FromSeconds(60));

        await Assert.That(deadline.IsExpired).IsTrue();
        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    public async Task ADisposedDeadlineNeverRunsItsCallbackAndIsNeverExpired()
    {
        ManualTimeProvider time = new();
        int calls = 0;
        ReadDeadline deadline = new(
            TimeSpan.FromSeconds(5),
            time,
            () => Interlocked.Increment(ref calls)
        );

        deadline.Dispose();
        time.Advance(TimeSpan.FromHours(1));

        await Assert.That(deadline.IsExpired).IsFalse();
        await Assert.That(calls).IsEqualTo(0);
    }

    [Test]
    public async Task ADeadlineThatExpiredStaysExpiredAfterItIsDisposed()
    {
        ManualTimeProvider time = new();
        int calls = 0;
        ReadDeadline deadline = new(
            TimeSpan.FromSeconds(5),
            time,
            () => Interlocked.Increment(ref calls)
        );

        time.Advance(TimeSpan.FromSeconds(5));
        deadline.Dispose();

        await Assert.That(deadline.IsExpired).IsTrue();
        await Assert.That(calls).IsEqualTo(1);
    }
}
