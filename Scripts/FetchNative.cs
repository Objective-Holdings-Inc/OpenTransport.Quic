#!/usr/bin/env dotnet
// Stages the native msquic binaries that OpenTransport.Quic.Native packs, from the pins in eng/msquic.json.
//   dotnet Scripts/FetchNative.cs                       Windows: fetch Microsoft's signed nupkg, verify, stage win-x64 and win-arm64
//   dotnet Scripts/FetchNative.cs --osx-dylib <path>    macOS: verify our own build against the pin, stage osx-arm64
//   dotnet Scripts/FetchNative.cs --cache <dir>         where the downloaded nupkg is kept (default artifacts/cache)
//   dotnet Scripts/FetchNative.cs --verify-staged <dir> check every file staged under <dir> against the pin; stages nothing
//                                                       (OpenTransport.Quic.Native runs this before it packs)
// The first two forms can be combined. Nothing is staged that does not match the pin. Run from anywhere inside the checkout.
// The Windows files are staged as opentransport-msquic.dll (docs/design/native-build-and-packaging.md section 3).
// Exit codes: 0 staged and verified, 1 a check failed (hash, size, signature), 2 usage or I/O error.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

string? osxDylib = null;
string? cacheOverride = null;
string? verifyStaged = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--osx-dylib" && i + 1 < args.Length)
    {
        osxDylib = args[++i];
    }
    else if (args[i] == "--verify-staged" && i + 1 < args.Length)
    {
        verifyStaged = args[++i];
    }
    else if (args[i] == "--cache" && i + 1 < args.Length)
    {
        cacheOverride = args[++i];
    }
    else
    {
        Console.Error.WriteLine(
            "usage: dotnet Scripts/FetchNative.cs [--osx-dylib <path>] [--cache <dir>] | --verify-staged <dir>"
        );
        return 2;
    }
}

string? root = FindRoot(Directory.GetCurrentDirectory());
if (root is null)
{
    Console.Error.WriteLine("eng/msquic.json not found above the current directory.");
    return 2;
}

using JsonDocument pins = JsonDocument.Parse(
    File.ReadAllText(Path.Combine(root, "eng", "msquic.json"))
);
string stage = Path.Combine(root, "artifacts", "native");

if (verifyStaged is not null)
{
    if (osxDylib is not null || cacheOverride is not null)
    {
        Console.Error.WriteLine("--verify-staged takes no other option.");
        return 2;
    }

    return VerifyStaged(pins.RootElement, verifyStaged);
}

if (osxDylib is not null)
{
    return StageMacOsDylib(pins.RootElement.GetProperty("macos"), osxDylib, stage);
}

return StageWindows(
    pins.RootElement.GetProperty("windows"),
    cacheOverride ?? Path.Combine(root, "artifacts", "cache"),
    stage
);

static string? FindRoot(string start)
{
    for (string? dir = start; dir is not null; dir = Path.GetDirectoryName(dir))
    {
        if (File.Exists(Path.Combine(dir, "eng", "msquic.json")))
        {
            return dir;
        }
    }

    return null;
}

static string Sha256Hex(string path)
{
    using FileStream stream = File.OpenRead(path);
    return Convert.ToHexStringLower(SHA256.HashData(stream));
}

static int StageWindows(JsonElement windows, string cache, string stage)
{
    JsonElement package = windows.GetProperty("package");
    string pinnedHash = package.GetProperty("sha256").GetString()!;
    Directory.CreateDirectory(cache);
    var url = new Uri(package.GetProperty("url").GetString()!);
    string id = package.GetProperty("id").GetString()!;
    string version = package.GetProperty("version").GetString()!;
    string nupkg = Path.Combine(cache, Path.GetFileName(url.AbsolutePath));

    if (File.Exists(nupkg) && Sha256Hex(nupkg) == pinnedHash)
    {
        Console.WriteLine($"cache: reusing {nupkg}");
    }
    else
    {
        if (File.Exists(nupkg))
        {
            Console.WriteLine($"cache: {nupkg} does not match the pin; downloading again");
        }

        string part = nupkg + ".part";
        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenTransport.Quic-FetchNative");
            Console.WriteLine($"download: {url}");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using HttpResponseMessage response = http.Send(
                request,
                HttpCompletionOption.ResponseHeadersRead
            );
            response.EnsureSuccessStatusCode();
            using FileStream file = File.Create(part);
            response.Content.ReadAsStream().CopyTo(file);
        }

        string downloaded = Sha256Hex(part);
        if (downloaded != pinnedHash)
        {
            File.Delete(part);
            Console.Error.WriteLine(
                $"FAIL: {id} {version} sha256 {downloaded} does not match the pin {pinnedHash}."
            );
            return 1;
        }

        File.Move(part, nupkg, overwrite: true);
    }

    Console.WriteLine($"ok: nupkg sha256 {pinnedHash}");

    // The package signature: Microsoft's author signature must be the pinned certificate, and the NuGet.org
    // repository countersignature must verify. This is online (certificate chain, revocation, timestamp);
    // when it cannot complete, the failure is reported and nothing is staged.
    int verify = RunDotnet(
        "nuget",
        "verify",
        nupkg,
        "--certificate-fingerprint",
        package.GetProperty("authorCertificateSha256").GetString()!
    );
    if (verify != 0)
    {
        Console.Error.WriteLine(
            $"FAIL: dotnet nuget verify exited {verify}; see its output above."
        );
        return 1;
    }

    Console.WriteLine("ok: dotnet nuget verify");

    using ZipArchive zip = ZipFile.OpenRead(nupkg);
    foreach (JsonProperty rid in windows.GetProperty("files").EnumerateObject())
    {
        string entryName = rid.Value.GetProperty("entry").GetString()!;
        string pinned = rid.Value.GetProperty("sha256").GetString()!;
        ZipArchiveEntry? entry = zip.GetEntry(entryName);
        if (entry is null)
        {
            Console.Error.WriteLine($"FAIL: {entryName} is not in the package.");
            return 1;
        }

        string target = Path.Combine(stage, rid.Name, "opentransport-msquic.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        entry.ExtractToFile(target, overwrite: true);
        string actual = Sha256Hex(target);
        if (actual != pinned)
        {
            File.Delete(target);
            Console.Error.WriteLine(
                $"FAIL: {entryName} sha256 {actual} does not match the pin {pinned}."
            );
            return 1;
        }

        Console.WriteLine(
            $"staged: {rid.Name} {Path.GetRelativePath(Directory.GetCurrentDirectory(), target)} sha256 {actual}"
        );
    }

    return 0;
}

static int StageMacOsDylib(JsonElement macos, string source, string stage)
{
    JsonElement pin = macos.GetProperty("files").GetProperty("osx-arm64");
    string pinnedHash = pin.GetProperty("sha256").GetString()!;
    long pinnedSize = pin.GetProperty("size").GetInt64();
    if (!File.Exists(source))
    {
        Console.Error.WriteLine($"{source} does not exist.");
        return 2;
    }

    long size = new FileInfo(source).Length;
    string actual = Sha256Hex(source);
    if (size != pinnedSize || actual != pinnedHash)
    {
        Console.Error.WriteLine(
            $"FAIL: {source} is {size} bytes, sha256 {actual}; the pin is {pinnedSize} bytes, sha256 {pinnedHash}."
        );
        return 1;
    }

    string target = Path.Combine(stage, "osx-arm64", "libmsquic.dylib");
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    File.Copy(source, target, overwrite: true);
    Console.WriteLine(
        $"staged: osx-arm64 {Path.GetRelativePath(Directory.GetCurrentDirectory(), target)} sha256 {actual} size {size}"
    );
    return 0;
}

static int VerifyStaged(JsonElement pins, string stage)
{
    int result = 0;
    foreach (string platform in new[] { "windows", "macos" })
    {
        string fileName = platform == "windows" ? "opentransport-msquic.dll" : "libmsquic.dylib";
        foreach (
            JsonProperty rid in pins.GetProperty(platform).GetProperty("files").EnumerateObject()
        )
        {
            // A file that is not staged is not packed; the pack itself decides which ones it requires.
            string staged = Path.Combine(stage, rid.Name, fileName);
            if (!File.Exists(staged))
            {
                continue;
            }

            string pinned = rid.Value.GetProperty("sha256").GetString()!;
            string actual = Sha256Hex(staged);
            if (actual != pinned)
            {
                Console.Error.WriteLine(
                    $"FAIL: {staged} sha256 {actual} does not match the pin {pinned}; stage it again."
                );
                result = 1;
            }
            else
            {
                Console.WriteLine($"ok: {rid.Name} {fileName} sha256 {actual}");
            }
        }
    }

    return result;
}

static int RunDotnet(params string[] arguments)
{
    var startInfo = new ProcessStartInfo("dotnet") { UseShellExecute = false };
    foreach (string argument in arguments)
    {
        startInfo.ArgumentList.Add(argument);
    }

    using Process process = Process.Start(startInfo)!;
    process.WaitForExit();
    return process.ExitCode;
}
