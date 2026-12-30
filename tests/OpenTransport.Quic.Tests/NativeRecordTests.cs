// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// The macOS library is taken only with the record <c>Scripts/BuildMsQuic.cs</c> wrote for it, from the source and with the
/// flags of this checkout: by <c>Scripts/FetchNative.cs --verify-staged</c> and by a build that copies it. The library here
/// is a stand-in: the check reads its bytes only.
/// </summary>
[NotInParallel]
public sealed class NativeRecordTests
{
    private const int TimeoutMs = 300_000;

    private static readonly byte[] s_library = "a stand-in for the library"u8.ToArray();

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ALibraryIsTakenWithItsRecordOnly(CancellationToken cancellationToken)
    {
        DirectoryInfo work = Directory.CreateTempSubdirectory("opentransport-record-");
        try
        {
            // A copy of what the check reads, so the test chooses the pinned hashes
            foreach (
                string file in (string[])
                    ["global.json", "Scripts/FetchNative.cs", "Scripts/BuildMsQuic.cs"]
            )
            {
                string copy = Path.Combine(work.FullName, file);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(Repository.Path(file), copy);
            }

            string pinFile = Path.Combine(work.FullName, "eng", "msquic.json");
            Directory.CreateDirectory(Path.GetDirectoryName(pinFile)!);
            await PinAsync(new string('0', 64), s_library.Length);
            string staged = Path.Combine(work.FullName, "native");
            string directory = Directory
                .CreateDirectory(Path.Combine(staged, "osx-arm64"))
                .FullName;
            string libraryFile = Path.Combine(directory, "libmsquic.dylib");
            await File.WriteAllBytesAsync(libraryFile, s_library, cancellationToken);
            await VerifyAsync(1, "no record");

            await WriteAsync(Record());
            await VerifyAsync(0, "no hash is pinned for this toolchain");

            await File.WriteAllBytesAsync(libraryFile, [.. s_library, 0], cancellationToken);
            await VerifyAsync(1, "is not the one of the record");
            await File.WriteAllBytesAsync(libraryFile, s_library, cancellationToken);

            foreach (
                string field in (string[])["msquicCommit", "quictlsCommit", "buildScriptSha256"]
            )
            {
                JsonObject record = Record();
                record[field] = new string('0', ((string)record[field]!).Length);
                await WriteAsync(record);
                await VerifyAsync(1, field);
            }

            // With a toolchain that has a pinned hash, the record alone does not vouch for another file
            JsonObject pinned = Record();
            pinned["toolchain"] = PinnedToolchain();
            await WriteAsync(pinned);
            await VerifyAsync(1, "pin for this toolchain");

            await PinAsync((string)pinned["sha256"]!, s_library.Length);
            await VerifyAsync(0, "equal to the hash pinned for this toolchain");

            await PinAsync((string)pinned["sha256"]!, s_library.Length + 1);
            await VerifyAsync(1, "pin for this toolchain");

            async Task PinAsync(string sha256, int size)
            {
                JsonNode pins = JsonNode.Parse(
                    await File.ReadAllTextAsync(
                        Repository.Path("eng", "msquic.json"),
                        cancellationToken
                    )
                )!;
                pins["macos"]!["reproducible"] = new JsonArray(
                    new JsonObject
                    {
                        ["toolchain"] = PinnedToolchain(),
                        ["sha256"] = sha256,
                        ["size"] = size,
                    }
                );
                await File.WriteAllTextAsync(pinFile, pins.ToJsonString(), cancellationToken);
            }

            async Task WriteAsync(JsonObject record) =>
                await File.WriteAllTextAsync(
                    Path.Combine(directory, "libmsquic.build.json"),
                    record.ToJsonString(),
                    cancellationToken
                );

            async Task VerifyAsync(int expected, string says)
            {
                (int exitCode, string output) = await Dotnet.RunAsync(
                    work.FullName,
                    null,
                    cancellationToken,
                    Path.Combine("Scripts", "FetchNative.cs"),
                    "--verify-staged",
                    staged
                );
                await Assert.That(exitCode).IsEqualTo(expected).Because(output);
                await Assert.That(output).Contains(says);
            }
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    /// <summary>A build that would copy the staged library beside a consumer checks it first.</summary>
    [Test]
    [Timeout(TimeoutMs)]
    public async Task ABuildCopiesTheLibraryOnlyWhenItsRecordHolds(
        CancellationToken cancellationToken
    )
    {
        DirectoryInfo work = Directory.CreateTempSubdirectory("opentransport-copy-");
        try
        {
            string directory = Directory
                .CreateDirectory(Path.Combine(work.FullName, "native", "osx-arm64"))
                .FullName;
            await File.WriteAllBytesAsync(
                Path.Combine(directory, "libmsquic.dylib"),
                s_library,
                cancellationToken
            );
            string output = Path.Combine(work.FullName, "out") + Path.DirectorySeparatorChar;
            string copied = Path.Combine(output, "libmsquic.dylib");

            JsonObject stale = Record();
            stale["msquicCommit"] = new string('0', 40);
            (int exitCode, string log) = await BuildAsync(stale);
            await Assert.That(exitCode).IsNotEqualTo(0).Because(log);
            await Assert.That(log).Contains("msquicCommit");
            await Assert.That(File.Exists(copied)).IsFalse();

            (exitCode, log) = await BuildAsync(Record());
            await Assert.That(exitCode).IsEqualTo(0).Because(log);
            await Assert.That(File.Exists(copied)).IsTrue();

            async Task<(int ExitCode, string Output)> BuildAsync(JsonObject record)
            {
                await File.WriteAllTextAsync(
                    Path.Combine(directory, "libmsquic.build.json"),
                    record.ToJsonString(),
                    cancellationToken
                );
                return await Dotnet.RunAsync(
                    Repository.Root,
                    null,
                    cancellationToken,
                    "build",
                    Repository.Path("src", "OpenTransport.Quic.Native"),
                    "-p:NativeBuildRid=osx-arm64",
                    "-p:OutDir=" + output,
                    "-p:StagedNativeDirectory="
                        + Path.Combine(work.FullName, "native")
                        + Path.DirectorySeparatorChar
                );
            }
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    private static JsonObject PinnedToolchain() => new() { ["clang"] = "a pinned toolchain" };

    private static JsonObject Record() =>
        new()
        {
            ["schema"] = 1,
            ["msquicCommit"] = NativePins
                .Root.GetProperty("msquic")
                .GetProperty("commit")
                .GetString(),
            ["quictlsCommit"] = NativePins
                .Root.GetProperty("macos")
                .GetProperty("quictlsCommit")
                .GetString(),
            ["buildScriptSha256"] = Convert.ToHexStringLower(
                SHA256.HashData(
                    Encoding.UTF8.GetBytes(
                        File.ReadAllText(Repository.Path("Scripts", "BuildMsQuic.cs"))
                            .ReplaceLineEndings("\n")
                    )
                )
            ),
            ["toolchain"] = new JsonObject { ["clang"] = "a toolchain without a pin" },
            ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(s_library)),
            ["size"] = s_library.Length,
        };
}
