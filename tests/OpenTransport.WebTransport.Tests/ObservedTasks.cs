// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Threading.Tasks;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// A test that starts a task and ends before it completes leaves that task to fail when its connection is disposed, and nobody
/// observes the failure. The suite runs with the failure of an unobserved task exception on, so such a task is marked as
/// observed where it is started.
/// </summary>
internal static class ObservedTasks
{
    internal static Task Observed(this Task task)
    {
        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            System.Threading.CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );
        return task;
    }

    internal static Task<T> Observed<T>(this Task<T> task)
    {
        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            System.Threading.CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );
        return task;
    }
}
