// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// Design lock D3 and the packaged native libraries. The Windows files are staged by <c>Scripts/FetchNative.cs</c>, the macOS
/// one is built and staged by <c>Scripts/BuildMsQuic.cs</c>; a test that needs a staged file is skipped, with the command to
/// run, when there is none.
/// </summary>
public sealed partial class NativeAssetTests
{
    private const uint CpuTypeArm64 = 0x0100000C;

    [Test]
    public async Task PinFileIsConsistent()
    {
        JsonElement root = NativePins.Root;
        JsonElement msquic = root.GetProperty("msquic");
        string version = msquic.GetProperty("version").GetString()!;
        JsonElement package = root.GetProperty("windows").GetProperty("package");
        JsonElement macos = root.GetProperty("macos");
        string notices = await File.ReadAllTextAsync(Repository.Path("THIRD-PARTY-NOTICES.md"));

        List<string> problems = [];
        void Check(bool condition, string message)
        {
            if (!condition)
            {
                problems.Add(message);
            }
        }

        Check(
            msquic.GetProperty("tag").GetString() == "v" + version,
            "msquic tag is not v<version>"
        );
        Check(
            Commit().IsMatch(msquic.GetProperty("commit").GetString()!),
            "msquic commit is not a 40 digit hash"
        );
        Check(
            package.GetProperty("version").GetString() == version,
            "the Windows package version differs from the msquic version"
        );
        Check(
            package
                .GetProperty("nuspecVersion")
                .GetString()!
                .StartsWith(version + "+", StringComparison.Ordinal),
            "the package nuspec version does not start with the msquic version"
        );
        Check(
            Sha256Digest().IsMatch(package.GetProperty("sha256").GetString()!),
            "the package sha256 is not 64 lower-case hex digits"
        );
        Check(
            Regex.IsMatch(
                package.GetProperty("authorCertificateSha256").GetString()!,
                "^[0-9A-F]{64}$"
            ),
            "the author certificate sha256 is not 64 upper-case hex digits"
        );
        Check(
            Commit().IsMatch(macos.GetProperty("quictlsCommit").GetString()!),
            "the quictls commit is not a 40 digit hash"
        );

        List<string> hashes = [];
        foreach (
            JsonProperty rid in root.GetProperty("windows").GetProperty("files").EnumerateObject()
        )
        {
            string sha256 = rid.Value.GetProperty("sha256").GetString()!;
            hashes.Add(sha256);
            Check(
                Sha256Digest().IsMatch(sha256),
                $"{rid.Name}: sha256 is not 64 lower-case hex digits"
            );
            Check(
                rid.Value.GetProperty("fileVersion")
                    .GetString()!
                    .StartsWith(version + ".", StringComparison.Ordinal),
                $"{rid.Name}: file version does not start with the msquic version"
            );
            Check(
                rid.Value.GetProperty("entry")
                    .GetString()!
                    .EndsWith("/msquic.dll", StringComparison.Ordinal),
                $"{rid.Name}: entry is not an msquic.dll"
            );
            Check(
                rid.Value.GetProperty("machine").GetString() == MachineName(rid.Name),
                $"{rid.Name}: machine does not match the runtime identifier"
            );
        }

        foreach (JsonElement pin in macos.GetProperty("reproducible").EnumerateArray())
        {
            string sha256 = pin.GetProperty("sha256").GetString()!;
            hashes.Add(sha256);
            Check(
                Sha256Digest().IsMatch(sha256),
                "osx-arm64: sha256 is not 64 lower-case hex digits"
            );
            Check(pin.GetProperty("size").GetInt64() > 0, "osx-arm64: size is not positive");
            foreach (string tool in (string[])["clang", "linker", "sdk", "cmake"])
            {
                Check(
                    !string.IsNullOrEmpty(
                        pin.GetProperty("toolchain").GetProperty(tool).GetString()
                    ),
                    $"osx-arm64: a pinned hash does not name its {tool}"
                );
            }
        }

        // The notices name what the package redistributes, so they must carry the same pins.
        foreach (
            string pinned in hashes
                .Append(msquic.GetProperty("commit").GetString()!)
                .Append(macos.GetProperty("quictlsCommit").GetString()!)
        )
        {
            Check(
                notices.Contains(pinned, StringComparison.Ordinal),
                $"THIRD-PARTY-NOTICES.md does not mention {pinned}"
            );
        }

        await Assert.That(problems).IsEmpty();
    }

    [Test]
    public async Task WindowsAssetsMatchThePins()
    {
        List<string> problems = [];
        int staged = 0;
        foreach (
            JsonProperty rid in NativePins
                .Root.GetProperty("windows")
                .GetProperty("files")
                .EnumerateObject()
        )
        {
            string path = NativePins.StagedPath(rid.Name, MsQuicApi.WindowsLibraryName);
            if (!File.Exists(path))
            {
                continue;
            }

            staged++;
            byte[] image = await File.ReadAllBytesAsync(path);
            string sha256 = NativePins.Sha256(path);
            if (sha256 != rid.Value.GetProperty("sha256").GetString())
            {
                problems.Add($"{rid.Name}: sha256 {sha256} differs from the pin");
            }

            Machine machine = PeFile.ReadMachine(image);
            if (machine != (rid.Name == "win-x64" ? Machine.Amd64 : Machine.Arm64))
            {
                problems.Add($"{rid.Name}: the file is built for {machine}");
            }

            string fileVersion = PeFile.ReadFileVersion(image);
            if (fileVersion != rid.Value.GetProperty("fileVersion").GetString())
            {
                problems.Add($"{rid.Name}: file version {fileVersion} differs from the pin");
            }
        }

        if (staged == 0)
        {
            Skip.Test(
                "no Windows opentransport-msquic.dll is staged under artifacts/native; run 'dotnet Scripts/FetchNative.cs'."
            );
        }

        await Assert.That(problems).IsEmpty();
    }

    /// <summary>Design lock D3: the macOS library links no OpenSSL, exports only the msquic entry points, and is one architecture.</summary>
    [Test]
    public async Task MacOsAssetIsSelfContained()
    {
        string path = NativePins.StagedPath("osx-arm64", "libmsquic.dylib");
        if (!File.Exists(path))
        {
            Skip.Test(
                "no macOS libmsquic.dylib is staged under artifacts/native; run 'dotnet Scripts/BuildMsQuic.cs'."
            );
        }

        List<string> problems = SelfContainmentProblems(
            MachOFile.Parse(await File.ReadAllBytesAsync(path))
        );
        // NativeRecordTests covers what the check refuses; this is the staged file and its own record
        JsonElement record = JsonElement.Parse(
            await File.ReadAllTextAsync(Path.ChangeExtension(path, ".build.json"))
        );
        if (NativePins.Sha256(path) != record.GetProperty("sha256").GetString())
        {
            problems.Add("sha256 differs from the build record");
        }

        if (
            record.GetProperty("msquicCommit").GetString()
            != NativePins.Root.GetProperty("msquic").GetProperty("commit").GetString()
        )
        {
            problems.Add("the build record names another msquic commit than the pin");
        }

        await Assert.That(problems).IsEmpty();
    }

    /// <summary>The D3 check itself is exercised on small Mach-O files built here, because the real library exists only on the Mac host.</summary>
    [Test]
    public async Task MachOGuardAcceptsAndRefusesWhatItShould()
    {
        string[] system =
        [
            "/usr/lib/libSystem.B.dylib",
            "/System/Library/Frameworks/Security.framework/Versions/A/Security",
        ];
        string[] entryPoints = ["_MsQuicOpenVersion", "_MsQuicClose"];

        await Assert
            .That(
                SelfContainmentProblems(
                    MachOFile.Parse(BuildDylib(CpuTypeArm64, system, entryPoints))
                )
            )
            .IsEmpty();

        List<string> withOpenSsl = SelfContainmentProblems(
            MachOFile.Parse(
                BuildDylib(
                    CpuTypeArm64,
                    [.. system, "/usr/local/opt/openssl@3/lib/libcrypto.3.dylib"],
                    entryPoints
                )
            )
        );
        await Assert.That(withOpenSsl.Count).IsGreaterThan(0);

        List<string> withExtraExport = SelfContainmentProblems(
            MachOFile.Parse(BuildDylib(CpuTypeArm64, system, [.. entryPoints, "_SSL_new"]))
        );
        await Assert.That(withExtraExport.Count).IsGreaterThan(0);

        List<string> wrongArchitecture = SelfContainmentProblems(
            MachOFile.Parse(BuildDylib(0x01000007, system, entryPoints))
        );
        await Assert.That(wrongArchitecture.Count).IsGreaterThan(0);

        byte[] fat = [0xCA, 0xFE, 0xBA, 0xBE, 0, 0, 0, 2, .. new byte[64]];
        await Assert.That(SelfContainmentProblems(MachOFile.Parse(fat)).Count).IsGreaterThan(0);
    }

    /// <summary>
    /// On a host that loads the packaged library (Windows, macOS) the library that loaded is the pinned msquic, and it is the file beside the
    /// test binaries: a framework-dependent test host must not take the shared framework's copy (Windows run of 2026-12-01 loaded 2.5.12).
    /// </summary>
    [Test]
    public async Task PackagedMsQuicIsLoaded()
    {
        string? name =
            OperatingSystem.IsWindows() ? MsQuicApi.WindowsLibraryName
            : OperatingSystem.IsMacOS() ? "libmsquic.dylib"
            : null;
        if (name is null)
        {
            Skip.Test("Linux uses the system libmsquic; nothing is packaged for it.");
        }

        string packaged = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, name!));
        if (!File.Exists(packaged))
        {
            Skip.Test(
                $"{name} is not beside the test binaries; stage it (Scripts/FetchNative.cs on Windows, Scripts/BuildMsQuic.cs on macOS) and build again."
            );
        }

        await Assert.That(MsQuicApi.IsQuicSupported).IsTrue();

        // The loaded file is the packaged one, by full path (a different file with the right version would still be wrong).
        await Assert.That(MsQuicApi.LoadedLibraryPath).IsNotNull();
        await Assert
            .That(
                string.Equals(
                    MsQuicApi.LoadedLibraryPath,
                    packaged,
                    OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal
                )
            )
            .IsTrue();
        await Assert
            .That(MsQuicApi.Version!.ToString(3))
            .IsEqualTo(NativePins.Root.GetProperty("msquic").GetProperty("version").GetString());

        if (OperatingSystem.IsWindows())
        {
            using Process self = Process.GetCurrentProcess();
            string[] loaded =
            [
                .. self
                    .Modules.Cast<ProcessModule>()
                    .Where(module =>
                        string.Equals(module.ModuleName, name, StringComparison.OrdinalIgnoreCase)
                    )
                    .Select(module => module.FileName),
            ];
            await Assert.That(loaded.Length).IsEqualTo(1);
            await Assert
                .That(
                    string.Equals(
                        Path.GetFullPath(loaded[0]),
                        Path.GetFullPath(packaged),
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                .IsTrue();
        }
    }

    /// <summary>
    /// The loader's candidate order, with no native library involved (so it runs on every OS): the application directory, the directory of the
    /// assembly, <c>runtimes/&lt;rid&gt;/native</c> below the application directory, then the host's native search directories (where a single-file
    /// app that extracts its native libraries has them); nothing else, and a file under another RID is not a candidate.
    /// </summary>
    [Test]
    public async Task LoaderProbesTheApplicationThenAssemblyThenRuntimesThenHostDirectories()
    {
        const string LibraryFile = MsQuicApi.WindowsLibraryName;
        string root = Path.Combine(
            AppContext.BaseDirectory,
            "loader-order-" + Guid.NewGuid().ToString("N")
        );
        string app = Path.Combine(root, "app");
        string assembly = Path.Combine(root, "plugin");
        string inApp = Path.Combine(app, LibraryFile);
        string inAssembly = Path.Combine(assembly, LibraryFile);
        string inRuntimes = Path.Combine(app, "runtimes", "win-x64", "native", LibraryFile);
        string inOtherRid = Path.Combine(app, "runtimes", "win-arm64", "native", LibraryFile);

        static void Create(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
        }

        try
        {
            Directory.CreateDirectory(app);
            Directory.CreateDirectory(assembly);
            await Assert
                .That(MsQuicApi.FindPackagedLibrary(app, assembly, "win-x64", LibraryFile))
                .IsNull();

            // A file of another RID is not a candidate.
            Create(inOtherRid);
            await Assert
                .That(MsQuicApi.FindPackagedLibrary(app, assembly, "win-x64", LibraryFile))
                .IsNull();

            // Only the portable layout: runtimes/<rid>/native.
            Create(inRuntimes);
            await Assert
                .That(MsQuicApi.FindPackagedLibrary(app, assembly, "win-x64", LibraryFile))
                .IsEqualTo(inRuntimes);
            await Assert
                .That(MsQuicApi.FindPackagedLibrary(app, assembly, "win-arm64", LibraryFile))
                .IsEqualTo(inOtherRid);

            // The assembly directory comes before runtimes/<rid>/native, and a missing assembly directory is skipped.
            Create(inAssembly);
            await Assert
                .That(MsQuicApi.FindPackagedLibrary(app, assembly, "win-x64", LibraryFile))
                .IsEqualTo(inAssembly);
            await Assert
                .That(MsQuicApi.FindPackagedLibrary(app, null, "win-x64", LibraryFile))
                .IsEqualTo(inRuntimes);

            // The application directory comes first.
            Create(inApp);
            await Assert
                .That(MsQuicApi.FindPackagedLibrary(app, assembly, "win-x64", LibraryFile))
                .IsEqualTo(inApp);
            await Assert
                .That(MsQuicApi.FindPackagedLibrary(app, null, "win-x64", LibraryFile))
                .IsEqualTo(inApp);

            // The host's native search directories come last, in their order: a single-file app with self-extraction has the file only there.
            string extraction = Path.Combine(root, "extraction");
            string inExtraction = Path.Combine(extraction, LibraryFile);
            Create(inExtraction);
            string hostDirectories = string.Join(
                Path.PathSeparator,
                Path.Combine(root, "empty"),
                extraction + Path.DirectorySeparatorChar,
                assembly
            );
            string empty = Path.Combine(root, "empty");
            await Assert
                .That(
                    MsQuicApi.FindPackagedLibrary(
                        empty,
                        null,
                        "win-x64",
                        LibraryFile,
                        hostDirectories
                    )
                )
                .IsEqualTo(inExtraction);
            await Assert
                .That(
                    MsQuicApi.FindPackagedLibrary(
                        app,
                        null,
                        "win-x64",
                        LibraryFile,
                        hostDirectories
                    )
                )
                .IsEqualTo(inApp);

            // The result is a full path even when the directory is given relative to the current directory.
            await Assert
                .That(
                    MsQuicApi.FindPackagedLibrary(
                        Path.GetRelativePath(Environment.CurrentDirectory, app),
                        null,
                        "win-x64",
                        LibraryFile
                    )
                )
                .IsEqualTo(inApp);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string MachineName(string rid) => rid == "win-x64" ? "x64" : "arm64";

    private static List<string> SelfContainmentProblems(MachOFile file)
    {
        List<string> problems = [];
        if (!file.IsSingleArchitecture)
        {
            problems.Add(
                "not a thin 64-bit Mach-O file (a universal file has more than one architecture)"
            );
            return problems;
        }

        if (file.CpuType != CpuTypeArm64)
        {
            problems.Add($"cpu type 0x{file.CpuType:X} is not arm64");
        }

        foreach (string dependency in file.Dependencies)
        {
            if (
                dependency.Contains("libssl", StringComparison.OrdinalIgnoreCase)
                || dependency.Contains("libcrypto", StringComparison.OrdinalIgnoreCase)
            )
            {
                problems.Add($"links {dependency}");
            }
            else if (
                !dependency.StartsWith("/usr/lib/", StringComparison.Ordinal)
                && !dependency.StartsWith("/System/Library/", StringComparison.Ordinal)
            )
            {
                problems.Add($"links {dependency}, which is not a system library");
            }
        }

        string[] exports = [.. file.Exports.Order(StringComparer.Ordinal)];
        if (!exports.SequenceEqual(["_MsQuicClose", "_MsQuicOpenVersion"]))
        {
            problems.Add(
                $"exports [{string.Join(", ", exports)}] instead of _MsQuicClose and _MsQuicOpenVersion"
            );
        }

        return problems;
    }

    /// <summary>A minimal thin Mach-O dylib: header, install name, one load command per dependency, symbol tables (one local, then the exports).</summary>
    private static byte[] BuildDylib(uint cpuType, string[] dependencies, string[] exports)
    {
        const int headerSize = 32;
        const uint lcIdDylib = 0xD;
        const uint lcLoadDylib = 0xC;
        const int symtabSize = 24;
        const int dysymtabSize = 80;
        string[] symbolNames = ["_local_helper", .. exports];

        List<byte[]> commands = [DylibCommand(lcIdDylib, "@rpath/libmsquic.dylib")];
        commands.AddRange(dependencies.Select(dependency => DylibCommand(lcLoadDylib, dependency)));

        // String table: a leading NUL, then each name and its NUL.
        MemoryStream strings = new();
        strings.WriteByte(0);
        List<int> nameIndexes = [];
        foreach (string symbol in symbolNames)
        {
            nameIndexes.Add((int)strings.Length);
            strings.Write(Encoding.UTF8.GetBytes(symbol + "\0"));
        }

        int commandsSize = commands.Sum(command => command.Length) + symtabSize + dysymtabSize;
        int symbolOffset = headerSize + commandsSize;
        int stringOffset = symbolOffset + (symbolNames.Length * 16);

        byte[] symtab = new byte[symtabSize];
        Write(symtab, 0, 0x2u);
        Write(symtab, 4, (uint)symtabSize);
        Write(symtab, 8, (uint)symbolOffset);
        Write(symtab, 12, (uint)symbolNames.Length);
        Write(symtab, 16, (uint)stringOffset);
        Write(symtab, 20, (uint)strings.Length);

        byte[] dysymtab = new byte[dysymtabSize];
        Write(dysymtab, 0, 0xBu);
        Write(dysymtab, 4, (uint)dysymtabSize);
        Write(dysymtab, 8, 0u); // first local symbol
        Write(dysymtab, 12, 1u); // one local symbol
        Write(dysymtab, 16, 1u); // first external defined symbol
        Write(dysymtab, 20, (uint)exports.Length);

        byte[] header = new byte[headerSize];
        Write(header, 0, 0xFEEDFACFu);
        Write(header, 4, cpuType);
        Write(header, 12, 6u); // MH_DYLIB
        Write(header, 16, (uint)(commands.Count + 2));
        Write(header, 20, (uint)commandsSize);

        MemoryStream file = new();
        file.Write(header);
        foreach (byte[] command in commands)
        {
            file.Write(command);
        }

        file.Write(symtab);
        file.Write(dysymtab);
        foreach (int index in nameIndexes)
        {
            byte[] nlist = new byte[16];
            Write(nlist, 0, (uint)index);
            nlist[4] = 0x0F; // N_SECT | N_EXT
            file.Write(nlist);
        }

        file.Write(strings.ToArray());
        return file.ToArray();
    }

    private static byte[] DylibCommand(uint kind, string name)
    {
        const int nameOffset = 24;
        byte[] command = new byte[(nameOffset + name.Length + 1 + 7) & ~7];
        Write(command, 0, kind);
        Write(command, 4, (uint)command.Length);
        Write(command, 8, nameOffset);
        Encoding.UTF8.GetBytes(name).CopyTo(command, nameOffset);
        return command;
    }

    private static void Write(byte[] buffer, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset), value);

    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex Commit();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Digest();
}
