// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Threading.Tasks;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Skips a test on macOS and says why in the test report: a test whose subject does not exist there (the Apple chain builder
/// fetches no issuer) must report that it was not exercised, not pass by returning early.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SkipOnMacOsAttribute(string reason) : SkipAttribute(reason)
{
    public override Task<bool> ShouldSkip(TestRegisteredContext context) =>
        Task.FromResult(OperatingSystem.IsMacOS());
}
