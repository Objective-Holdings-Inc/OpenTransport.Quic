// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
// The ported suite is compiled twice (see PortedSuite.props). This file is the only place that names the library under
// test: here the framework's System.Net.Quic, the baseline. The suite's namespace System.Net.Quic.Tests already
// resolves the library's types.

namespace System.Net.Quic.Tests;

internal static class QuicLibrary
{
    /// <summary>The assembly-qualified name of the library's internal <c>MsQuicApi</c> (read by <c>QuicTestCollection</c>).</summary>
    internal const string MsQuicApiTypeName = "System.Net.Quic.MsQuicApi, System.Net.Quic";

    /// <summary>The AppContext switch that makes the library load the msquic that ships next to the application.</summary>
    internal const string AppLocalMsQuicSwitch = "System.Net.Quic.AppLocalMsQuic";
}
