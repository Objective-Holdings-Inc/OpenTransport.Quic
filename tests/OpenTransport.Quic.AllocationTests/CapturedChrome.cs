// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.IO;
using System.Text.Json;

namespace OpenTransport.Quic.AllocationTests;

/// <summary>The SETTINGS payload and the CONNECT field section of the captured Chrome client (Captures/README in the WebTransport tests).</summary>
internal static class CapturedChrome
{
    private static readonly Lazy<(byte[] Settings, byte[] FieldSection)> s_capture = new(Load);

    /// <summary>The payload of the SETTINGS frame the browser sent.</summary>
    internal static byte[] SettingsPayload => s_capture.Value.Settings;

    /// <summary>The QPACK field section of its extended CONNECT request.</summary>
    internal static byte[] FieldSection => s_capture.Value.FieldSection;

    private static (byte[] Settings, byte[] FieldSection) Load()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Captures", "chrome-all-1.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement root = document.RootElement;
        return (
            Convert.FromHexString(root.GetProperty("peerSettingsPayloadHex").GetString()!),
            Convert.FromHexString(root.GetProperty("requestFieldSectionHex").GetString()!)
        );
    }
}
