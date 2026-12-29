// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace OpenTransport.Quic;

// Loading the msquic file that OpenTransport.Quic.Native packs, on Windows and macOS. See docs/design/native-build-and-packaging.md § 5.
internal sealed unsafe partial class MsQuicApi
{
    /// <summary>The full path of the msquic file that loaded on Windows and macOS; <c>null</c> on Linux, where the system loader finds it by name.</summary>
    internal static string? LoadedLibraryPath { get; private set; }

    /// <summary>
    /// Loads the packaged library by the absolute path of the file. A search for the name msquic was not deterministic: on a framework-dependent
    /// host it found the shared framework's msquic.dll (2.5.12) instead of the packaged one beside the test binaries, because that file was in no
    /// deps.json (results/win/2026-12-01.md).
    /// </summary>
    private static bool TryLoadPackagedMsQuic(out IntPtr handle)
    {
        string fileName = OperatingSystem.IsWindows() ? WindowsLibraryName : MacOSLibraryName;
        string? packaged = FindPackagedLibrary(
            AppContext.BaseDirectory,
            GetAssemblyDirectory(),
            GetPackagedRuntimeIdentifier(),
            fileName,
            AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string
        );
        if (packaged is not null)
        {
            // A packaged file that does not load is a failure, not a reason to take another copy: the version would change silently.
            return TryLoadFromPath(packaged, out handle);
        }

        if (OperatingSystem.IsMacOS())
        {
            // macOS has no other copy: the OS library path (Homebrew, DYLD_*) is never consulted.
            // The load by absolute path guarantees that and no more. dlopen of a path that contains a slash still consults DYLD_LIBRARY_PATH
            // (and DYLD_FALLBACK_LIBRARY_PATH) with the file name unless the process is protected by the hardened runtime, so a
            // process whose environment is untrusted is not protected by this, as it is not from DYLD_INSERT_LIBRARIES.
            // [unverified: from dlopen(3) and dyld(1), not run on macOS]; see docs/macos-signing.md.
            handle = IntPtr.Zero;
            return false;
        }

        // Windows falls back to the copy in the .NET shared framework directory for an app that carries none (a framework-dependent app
        // that does not reference OpenTransport.Quic.Native), unless the app-local switch asks for the packaged file only.
        if (ShouldUseAppLocalMsQuic())
        {
            handle = IntPtr.Zero;
            return false;
        }

        return TryLoadFromPath(
            Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), Interop.Libraries.MsQuic),
            out handle
        );
    }

    /// <summary>
    /// Returns the full path of the packaged library, or <c>null</c> when no candidate exists. The candidates, in order: the application
    /// directory (a RID-specific or self-contained app, and a Native AOT executable, which has no deps.json); the directory of this assembly
    /// (an assembly loaded from elsewhere, such as a plugin); <c>runtimes/&lt;rid&gt;/native</c> below the application directory
    /// (a portable framework-dependent app, where NuGet puts the native asset); then each of the host's native search directories
    /// (<c>NATIVE_DLL_SEARCH_DIRECTORIES</c>), which is where a single-file app that extracts its native libraries has them.
    /// </summary>
    internal static string? FindPackagedLibrary(
        string baseDirectory,
        string? assemblyDirectory,
        string runtimeIdentifier,
        string fileName,
        string? nativeSearchDirectories = null
    )
    {
        string?[] candidates =
        [
            Path.Combine(baseDirectory, fileName),
            assemblyDirectory is null ? null : Path.Combine(assemblyDirectory, fileName),
            Path.Combine(baseDirectory, "runtimes", runtimeIdentifier, "native", fileName),
            .. (nativeSearchDirectories ?? string.Empty)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(directory => Path.Combine(directory, fileName)),
        ];

        foreach (string? candidate in candidates)
        {
            if (candidate is not null && File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    // The directory of this assembly, or null when it has none: Location is empty in a single-file or Native AOT app, where the
    // application directory (the first candidate) is the only place.
    [UnconditionalSuppressMessage(
        "SingleFile",
        "IL3000:Avoid accessing Assembly file path when publishing as a single file",
        Justification = "An empty Location, which is what a single-file or Native AOT app reports, yields null here and the application directory is searched anyway."
    )]
    private static string? GetAssemblyDirectory()
    {
        string location = typeof(MsQuicApi).Assembly.Location;
        return string.IsNullOrEmpty(location) ? null : Path.GetDirectoryName(location);
    }

    // The folder name NuGet uses below runtimes/, from the OS and the process architecture. RuntimeInformation.RuntimeIdentifier is AOT-safe too (it
    // printed linux-x64 under JIT and under PublishAot on Linux), but it is the identifier the runtime or the app was built for, which a runtime built
    // by someone else can make distribution- or version-specific; the pair names exactly the two folders this package has and assumes nothing about the host.
    private static string GetPackagedRuntimeIdentifier()
    {
        string architecture = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            _ => "unknown",
        };
        return (OperatingSystem.IsWindows() ? "win-" : "osx-") + architecture;
    }

    private static bool TryLoadFromPath(string path, out IntPtr handle)
    {
        if (NetEventSource.Log.IsEnabled())
        {
            NetEventSource.Info(null, $"Attempting to load MsQuic from {path}");
        }

        if (NativeLibrary.TryLoad(path, out handle))
        {
            LoadedLibraryPath = path;
            return true;
        }

        return false;
    }
}
