#!/usr/bin/env dotnet
// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
// Builds the macOS msquic library that OpenTransport.Quic.Native packs, from the pinned source, on a Mac (arm64). Package
// consumers get it from the package, whose release pack runs this; a source checkout runs it for itself.
//   dotnet Scripts/BuildMsQuic.cs       clone, verify, build osx-arm64, check and stage under artifacts/native/osx-arm64
// Needs macOS on arm64, the Xcode command line tools, git, CMake on PATH and network access to github.com.
// The source is cloned into a new directory only this user can read; its commit and the quictls commit must be the ones
// of eng/msquic.json. The built library is checked and then staged with a record of what it was built from and with,
// which `dotnet Scripts/FetchNative.cs --verify-staged` checks again before a pack. Nothing is staged when a check fails.
// Run from anywhere inside the checkout. docs/design/native-build-and-packaging.md section 4.
// Exit codes: 0 staged, 1 a check or a build step failed, 2 usage, or the host cannot build it, 3 staged, but the work
// directory could not be removed.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// The newest minimum macOS the library may ask for: what the .NET 11 runtime itself asks for (LC_BUILD_VERSION of
// libcoreclr.dylib).
var dotnetMinimumMacOs = new Version(14, 0);

if (args.Length != 0)
{
    Console.Error.WriteLine("usage: dotnet Scripts/BuildMsQuic.cs");
    return 2;
}

// The built library is loaded into this process to ask it for its commit; DYLD_* variables can put other code there
string[] redirections =
[
    .. Environment
        .GetEnvironmentVariables()
        .Keys.Cast<string>()
        .Where(name => name.StartsWith("DYLD_", StringComparison.Ordinal))
        .Order(StringComparer.Ordinal),
];
if (redirections.Length != 0)
{
    Console.Error.WriteLine($"{string.Join(", ", redirections)} is set; unset it and run again.");
    return 2;
}

// The checkout is the one this script is in, so the script that is hashed into the record is the one that runs
string script = (string)AppContext.GetData("EntryPointFilePath")!;
string root = Path.GetDirectoryName(Path.GetDirectoryName(script))!;
if (!File.Exists(Path.Combine(root, "eng", "msquic.json")))
{
    Console.Error.WriteLine(
        $"{Path.Combine(root, "eng", "msquic.json")} not found: the script builds the checkout it is in."
    );
    return 2;
}

if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
{
    Console.Error.WriteLine("This builds the osx-arm64 library and runs only on macOS on arm64.");
    return 2;
}

// Before anything is built: a change to the file during the build must not pass as what was run
string scriptSha256 = TextSha256(script);
using JsonDocument pins = JsonDocument.Parse(
    File.ReadAllText(Path.Combine(root, "eng", "msquic.json"))
);
JsonElement msquic = pins.RootElement.GetProperty("msquic");
JsonElement macos = pins.RootElement.GetProperty("macos");
string version = msquic.GetProperty("version").GetString()!;
string tag = msquic.GetProperty("tag").GetString()!;
string commit = msquic.GetProperty("commit").GetString()!;
string repository = msquic.GetProperty("repository").GetString()!;
string quictlsCommit = macos.GetProperty("quictlsCommit").GetString()!;

string? cmake = Environment
    .GetEnvironmentVariable("PATH")!
    .Split(':', StringSplitOptions.RemoveEmptyEntries)
    .Select(directory => Path.Combine(directory, "cmake"))
    .FirstOrDefault(File.Exists);
if (cmake is null)
{
    Console.Error.WriteLine("cmake is not on PATH.");
    return 2;
}

// The same path on every run, because the build writes it into the library: two builds can only be equal from one path.
// It holds no account name. mkdir fails when it exists, so a directory another user made first is never built in.
string work = $"/private/tmp/opentransport-msquic-{version}";

// The environment of every tool is this one. From the caller it takes only the directory cmake is in, DEVELOPER_DIR
// (which Xcode tools are used; recorded) and the proxy settings. HOME is the new directory, so no user git
// configuration is read, and GIT_CONFIG_NOSYSTEM leaves out the system one.
var environment = new Dictionary<string, string>(StringComparer.Ordinal)
{
    ["PATH"] = $"/usr/bin:/bin:/usr/sbin:/sbin:{Path.GetDirectoryName(cmake)}",
    ["HOME"] = work,
    ["TMPDIR"] = work,
    ["LANG"] = "C",
    ["GIT_CONFIG_NOSYSTEM"] = "1",
    ["GIT_TERMINAL_PROMPT"] = "0",
};
foreach (
    string name in (string[])
        ["DEVELOPER_DIR", "http_proxy", "https_proxy", "HTTPS_PROXY", "no_proxy"]
)
{
    if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value)
    {
        environment[name] = value;
    }
}

try
{
    Run("/bin/mkdir", "-m", "700", work);
}
catch (InvalidDataException failure)
{
    if (!Path.Exists(work))
    {
        Console.Error.WriteLine($"FAIL: {work} cannot be made: {failure.Message}");
        return 1;
    }

    string owner = Read("/usr/bin/stat", "-f", "%Su", work);
    Console.Error.WriteLine(
        owner == Environment.UserName
            ? $"FAIL: {work} exists and is yours; if an earlier run left it, remove it and run again."
            : $"FAIL: {work} exists and belongs to {owner}. Nothing was built in it."
    );
    return 1;
}

try
{
    string source = Path.Combine(work, "src");
    Run("/usr/bin/git", "clone", "--quiet", "--depth", "1", "--branch", tag, repository, source);
    Require(
        Read("/usr/bin/git", "-C", source, "rev-parse", "HEAD") == commit,
        $"tag {tag} is not at commit {commit}"
    );

    string pinnedSubmodule = Read(
        "/usr/bin/git",
        "-C",
        source,
        "ls-tree",
        "HEAD",
        "submodules/quictls"
    );
    Require(
        pinnedSubmodule.Split([' ', '\t'])[2] == quictlsCommit,
        $"msquic {tag} does not pin quictls at {quictlsCommit}"
    );
    Run(
        "/usr/bin/git",
        "-C",
        source,
        "submodule",
        "update",
        "--quiet",
        "--init",
        "--depth",
        "1",
        "submodules/quictls"
    );
    Require(
        Read(
            "/usr/bin/git",
            "-C",
            Path.Combine(source, "submodules", "quictls"),
            "rev-parse",
            "HEAD"
        ) == quictlsCommit,
        $"the quictls checkout is not at {quictlsCommit}"
    );

    string sdk = Read("/usr/bin/xcrun", "--sdk", "macosx", "--show-sdk-path");
    string build = Path.Combine(work, "build");
    string output = Path.Combine(work, "out");
    // The flags of the library. -Wl,-S leaves the debug map out: it holds the times of the object files, which differ
    // from build to build.
    Run(
        cmake,
        "-S",
        source,
        "-B",
        build,
        "-G",
        "Unix Makefiles",
        "-DCMAKE_BUILD_TYPE=RelWithDebInfo",
        "-DCMAKE_OSX_ARCHITECTURES=arm64",
        "-DCMAKE_OSX_DEPLOYMENT_TARGET=13.0",
        $"-DCMAKE_OSX_SYSROOT={sdk}",
        "-DCMAKE_SHARED_LINKER_FLAGS=-Wl,-S",
        $"-DQUIC_OUTPUT_DIR={output}",
        "-DQUIC_LIBRARY_NAME=msquic",
        "-DQUIC_TLS_LIB=quictls",
        "-DQUIC_TELEMETRY_ASSERTS=ON",
        "-DQUIC_ENABLE_LOGGING=OFF",
        "-DQUIC_BUILD_TEST=OFF",
        "-DQUIC_BUILD_TOOLS=OFF",
        "-DQUIC_BUILD_PERF=OFF"
    );
    Run(
        cmake,
        "--build",
        build,
        "--parallel",
        Environment.ProcessorCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
    );

    string library = Path.Combine(work, "libmsquic.dylib");
    File.Copy(Path.Combine(output, "libmsquic.dylib"), library);
    Run("/usr/bin/xcrun", "install_name_tool", "-id", "@rpath/libmsquic.dylib", library);
    Run("/usr/bin/codesign", "--force", "--sign", "-", "--identifier", "libmsquic", library);

    CheckLibrary(library);

    var record = new JsonObject
    {
        ["schema"] = 1,
        ["msquicCommit"] = commit,
        ["quictlsCommit"] = quictlsCommit,
        ["buildScriptSha256"] = scriptSha256,
        ["toolchain"] = new JsonObject
        {
            ["clang"] = FirstLine(Read("/usr/bin/xcrun", "clang", "--version")),
            ["linker"] = FirstLine(ReadError("/usr/bin/xcrun", "ld", "-v")),
            ["sdk"] = Read("/usr/bin/xcrun", "--sdk", "macosx", "--show-sdk-build-version"),
            ["cmake"] = FirstLine(Read(cmake, "--version")),
        },
        // Not part of the toolchain a hash is pinned for: the versions above say what it selected
        ["developerDir"] = environment.GetValueOrDefault("DEVELOPER_DIR"),
        ["sha256"] = Sha256(library),
        ["size"] = new FileInfo(library).Length,
    };

    // A toolchain for which two builds were equal is pinned with its hash: with it, the result must be that file
    string reproduced =
        "no hash is pinned for this toolchain: accepted on the source, the flags and the checks";
    foreach (JsonElement pin in macos.GetProperty("reproducible").EnumerateArray())
    {
        if (
            JsonNode.DeepEquals(
                JsonNode.Parse(pin.GetProperty("toolchain").GetRawText()),
                record["toolchain"]
            )
        )
        {
            Require(
                pin.GetProperty("sha256").GetString() == (string?)record["sha256"]
                    && pin.GetProperty("size").GetInt64() == (long)record["size"]!,
                $"the library has sha256 {record["sha256"]} and {record["size"]} bytes, the pin for this toolchain is sha256 {pin.GetProperty("sha256")} and {pin.GetProperty("size")} bytes"
            );
            reproduced = "equal to the hash pinned for this toolchain";
        }
    }

    string stage = Path.Combine(root, "artifacts", "native", "osx-arm64");
    Directory.CreateDirectory(stage);
    File.Copy(library, Path.Combine(stage, "libmsquic.dylib"), overwrite: true);
    File.WriteAllText(
        Path.Combine(stage, "libmsquic.build.json"),
        record.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n"
    );
    Console.WriteLine($"toolchain: {record["toolchain"]!.ToJsonString()}");
    Console.WriteLine(
        $"staged: artifacts/native/osx-arm64/libmsquic.dylib sha256 {record["sha256"]} size {record["size"]}"
    );
    Console.WriteLine($"ok: {reproduced}");
}
catch (Exception failure)
    when (failure
            is InvalidDataException
                or IOException
                or UnauthorizedAccessException
                or Win32Exception
                or DllNotFoundException
                or BadImageFormatException
                or EntryPointNotFoundException
                or InvalidOperationException
    )
{
    Console.Error.WriteLine($"FAIL: {failure.Message}");
    Console.Error.WriteLine($"The build tree is left in {work}; remove it before the next run.");
    return 1;
}

try
{
    Directory.Delete(work, recursive: true);
}
catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(
        $"The library was staged, but the work directory {work} was not removed: {failure.Message}"
    );
    Console.Error.WriteLine("Remove it before the next run.");
    return 3;
}

return 0;

void CheckLibrary(string library)
{
    Require(
        Read("/usr/bin/xcrun", "lipo", "-archs", library) == "arm64",
        "the library is not built for arm64 alone"
    );

    string[] exports = Lines(Read("/usr/bin/xcrun", "nm", "-gUj", library))
        .Order(StringComparer.Ordinal)
        .ToArray();
    Require(
        exports.SequenceEqual(["_MsQuicClose", "_MsQuicOpenVersion"]),
        $"the library exports {string.Join(", ", exports)}"
    );

    // The first line of otool -L names the file and the second one the library itself
    string[] linked = Lines(Read("/usr/bin/xcrun", "otool", "-L", library))
        .Skip(1)
        .Select(line => line.Split(" (")[0].Trim())
        .ToArray();
    Require(linked[0] == "@rpath/libmsquic.dylib", $"the install name is {linked[0]}");
    foreach (string dependency in linked.Skip(1))
    {
        Require(
            dependency.StartsWith("/usr/lib/", StringComparison.Ordinal)
                || dependency.StartsWith("/System/Library/Frameworks/", StringComparison.Ordinal),
            $"the library links {dependency}"
        );
    }

    string content = Encoding.Latin1.GetString(File.ReadAllBytes(library));
    foreach (string path in (string[])["/Users/", "/home/", $"/{Environment.UserName}/"])
    {
        Require(
            !content.Contains(path, StringComparison.Ordinal),
            $"the library contains a home or account path ({path})"
        );
    }

    // OpenSSL's OPENSSLDIR, where the linked-in library looks for openssl.cnf and its certificate store: a directory only
    // root can write to. The library holds it as these whole strings.
    foreach (string path in (string[])["/private/etc/ssl", "/private/etc/ssl/cert.pem"])
    {
        Require(
            content.Contains($"\0{path}\0", StringComparison.Ordinal),
            $"the library was not configured with OPENSSLDIR /private/etc/ssl ({path} is not in it)"
        );
    }

    string minimum = Lines(Read("/usr/bin/xcrun", "otool", "-l", library))
        .Select(line => line.Trim())
        .Single(line => line.StartsWith("minos ", StringComparison.Ordinal))["minos ".Length..];
    Require(Version.Parse(minimum) <= dotnetMinimumMacOs, $"the library asks for macOS {minimum}");

    Run("/usr/bin/codesign", "--verify", "--strict", library);
    Require(
        Lines(ReadError("/usr/bin/codesign", "--display", "--verbose=2", library))
            .Contains("Signature=adhoc"),
        "the library is not signed ad hoc"
    );

    (string builtVersion, string builtCommit) = QueryLibrary(library);
    Require(builtCommit == commit, $"the library reports commit {builtCommit}");
    Require(
        builtVersion.StartsWith(version + ".", StringComparison.Ordinal),
        $"the library reports version {builtVersion}"
    );
    Console.WriteLine(
        $"ok: {minimum}+ arm64, exports and dependencies, msquic {builtVersion} at {builtCommit}"
    );
}

// Loads the library and asks it for its version and commit (QUIC_PARAM_GLOBAL_LIBRARY_VERSION and _GIT_HASH)
static (string Version, string Commit) QueryLibrary(string library)
{
    IntPtr module = NativeLibrary.Load(library);
    var open = Marshal.GetDelegateForFunctionPointer<OpenVersion>(
        NativeLibrary.GetExport(module, "MsQuicOpenVersion")
    );
    var close = Marshal.GetDelegateForFunctionPointer<CloseApi>(
        NativeLibrary.GetExport(module, "MsQuicClose")
    );
    Require(open(2, out IntPtr api) == 0, "MsQuicOpenVersion failed");
    try
    {
        // The fifth entry of QUIC_API_TABLE is GetParam
        var getParam = Marshal.GetDelegateForFunctionPointer<GetParam>(
            Marshal.ReadIntPtr(api, 4 * IntPtr.Size)
        );
        byte[] buffer = new byte[64];
        uint length = 4 * sizeof(uint);
        Require(
            getParam(IntPtr.Zero, 0x01000004, ref length, buffer) == 0,
            "the library does not report its version"
        );
        string builtVersion = string.Join(
            '.',
            Enumerable.Range(0, 4).Select(i => BitConverter.ToUInt32(buffer, 4 * i))
        );
        length = (uint)buffer.Length;
        Require(
            getParam(IntPtr.Zero, 0x01000008, ref length, buffer) == 0,
            "the library does not report its commit"
        );
        return (builtVersion, Encoding.ASCII.GetString(buffer, 0, (int)length).TrimEnd('\0'));
    }
    finally
    {
        close(api);
    }
}

static void Require(bool condition, string problem)
{
    if (!condition)
    {
        throw new InvalidDataException(problem);
    }
}

static string Sha256(string path) =>
    Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

// Of the text with LF line ends, so a checkout with CRLF gives the same hash
static string TextSha256(string path) =>
    Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(File.ReadAllText(path).ReplaceLineEndings("\n")))
    );

static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

static string FirstLine(string text) => Lines(text)[0];

void Run(string tool, params string[] arguments) => Start(tool, arguments, capture: false);

string Read(string tool, params string[] arguments) => Start(tool, arguments, capture: true).Output;

string ReadError(string tool, params string[] arguments) =>
    Start(tool, arguments, capture: true).Error;

(string Output, string Error) Start(string tool, string[] arguments, bool capture)
{
    var start = new ProcessStartInfo(tool)
    {
        RedirectStandardOutput = capture,
        RedirectStandardError = capture,
    };
    foreach (string argument in arguments)
    {
        start.ArgumentList.Add(argument);
    }

    start.Environment.Clear();
    foreach ((string name, string value) in environment)
    {
        start.Environment[name] = value;
    }

    using Process process = Process.Start(start)!;
    var error = capture ? process.StandardError.ReadToEndAsync() : null;
    string output = capture ? process.StandardOutput.ReadToEnd() : "";
    process.WaitForExit();
    string errors = error?.GetAwaiter().GetResult() ?? "";
    Require(
        process.ExitCode == 0,
        $"{Path.GetFileName(tool)} {string.Join(' ', arguments)} exited {process.ExitCode} {errors}"
    );
    return (output.Trim(), errors.Trim());
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate uint OpenVersion(uint version, out IntPtr api);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void CloseApi(IntPtr api);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate uint GetParam(IntPtr handle, uint param, ref uint length, byte[] buffer);
