// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
// Re-creates the members of dotnet/runtime's PlatformDetection (src/libraries/Common/tests/TestUtilities) that the
// ported System.Net.Quic suite uses. Upstream's file probes the machine through runtime-private native shims.
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace System;

public static partial class PlatformDetection
{
    public static bool IsWindows => OperatingSystem.IsWindows();
    public static bool IsLinux => OperatingSystem.IsLinux();
    public static bool IsOSX => OperatingSystem.IsMacOS();
    public static bool IsFreeBSD => OperatingSystem.IsFreeBSD();
    public static bool IsApplePlatform26OrLater =>
        (
            IsOSX
            || OperatingSystem.IsIOS()
            || OperatingSystem.IsTvOS()
            || OperatingSystem.IsMacCatalyst()
        )
        && Environment.OSVersion.Version.Major >= 26;
    public static bool IsInAppContainer => false;
    public static bool IsFirefox => false;
    public static bool IsNotMonoRuntime => !IsMonoRuntime;
    public static bool IsMonoRuntime => Type.GetType("Mono.RuntimeStructs") is not null;
    public static bool IsArmProcess => RuntimeInformation.ProcessArchitecture == Architecture.Arm;
    public static bool IsRiscV64Process => (int)RuntimeInformation.ProcessArchitecture == 9;
    public static bool IsMultithreadingSupported => true;
    public static bool IsInHelix =>
        Environment
            .GetEnvironmentVariables()
            .Keys.Cast<string>()
            .Any(key => key.StartsWith("HELIX", StringComparison.Ordinal));

    /// <summary>OpenSSL backs the cryptography on every Unix this suite runs on.</summary>
    public static bool IsOpenSslSupported => (IsLinux && !OperatingSystem.IsAndroid()) || IsFreeBSD;

    /// <summary>True for a single-file bundle (no assembly files on disk), as upstream defines it.</summary>
    public static bool IsSingleFile =>
        string.IsNullOrEmpty(typeof(PlatformDetection).Assembly.Location);

    public static bool IsWindows10OrLater => IsWindows && Environment.OSVersion.Version.Major >= 10;

    /// <summary>
    /// TLS 1.3 needs Windows 10 build 20348 or later; every supported Unix has OpenSSL 1.1.1 or later (the .NET minimum)
    /// or the Apple stack.
    /// </summary>
    public static bool SupportsTls13 =>
        !IsWindows || Environment.OSVersion.Version >= new Version(10, 0, 20348);

    public static bool SupportsTls => SupportsTls13 || IsWindows10OrLater;

    public static bool IsDebugLibrary(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return assembly.GetCustomAttributes(typeof(DebuggableAttribute), false)
            is [DebuggableAttribute { IsJITOptimizerDisabled: true }, ..];
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1024:Use properties where appropriate",
        Justification = "The ported suite calls the upstream method."
    )]
    public static string GetDistroVersionString() =>
        $"{RuntimeInformation.OSDescription} ({RuntimeInformation.RuntimeIdentifier})";
}

public static class CoreClrConfigurationDetection
{
    public static bool IsStressTest =>
        IsEnabled("GCStress")
        || IsEnabled("JitStress")
        || IsEnabled("JitStressRegs")
        || IsEnabled("TailcallStress");

    private static bool IsEnabled(string name) =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOTNET_" + name))
        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("COMPlus_" + name));
}
