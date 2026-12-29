// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
// The upstream suite compiles the library's Strings.resx into the test assembly and reads one message from it (the
// handshake timeout text). Each test project embeds its own library's Strings.resx, so the same lookup compares the
// message each library actually throws.
using System.Globalization;
using System.Resources;

internal static class SR
{
    private static readonly ResourceManager s_resources = new(
        "System.Net.Quic.Tests.Strings",
        typeof(SR).Assembly
    );

    internal static string net_quic_handshake_timeout =>
        s_resources.GetString(nameof(net_quic_handshake_timeout), CultureInfo.CurrentUICulture)!;

    internal static string Format(string resourceFormat, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, resourceFormat, args);
}
