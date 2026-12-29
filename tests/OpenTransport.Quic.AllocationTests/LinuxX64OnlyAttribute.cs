// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using TUnit.Core;

namespace OpenTransport.Quic.AllocationTests;

/// <summary>
/// Skips a gate whose limit was measured on linux-x64 only, everywhere else, and says why in the test report: a limit that
/// nobody measured on another OS must not fail a run there for a reason that is not a regression (issue OpenTransport.Quic-archive#21 is the host task
/// that measures it).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class LinuxX64OnlyAttribute()
    : SkipAttribute(
        "The limit was measured on linux-x64 only; measuring it on this platform is host task issue OpenTransport.Quic-archive#21 (docs/design/benchmarks.md, section 3)."
    )
{
    public override Task<bool> ShouldSkip(TestRegisteredContext context) =>
        Task.FromResult(
            !(
                OperatingSystem.IsLinux()
                && RuntimeInformation.ProcessArchitecture == Architecture.X64
            )
        );
}
