// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using OpenTransport.WebTransport.Http3;
using TUnit.Core;

namespace OpenTransport.Quic.AllocationTests;

/// <summary>
/// Skips a gate when a library it measures was built without optimizations. In a Debug build the state machine of every
/// <c>async</c> method is a class, so a call allocates what the compiler adds and not what the code does; the project reference
/// builds the libraries in Release, but a solution build in Debug ignores that, and the gate then says so instead of failing for
/// a reason that is not a regression.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class OptimizedLibrariesAttribute()
    : SkipAttribute(
        "A library under test was built without optimizations (a Debug solution build); build the project or the solution with --configuration Release."
    )
{
    public override Task<bool> ShouldSkip(TestRegisteredContext context) =>
        Task.FromResult(
            !(
                IsOptimized(typeof(Http3FrameReader).Assembly)
                && IsOptimized(typeof(QuicConnection).Assembly)
            )
        );

    private static bool IsOptimized(Assembly assembly) =>
        assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled != true;
}
