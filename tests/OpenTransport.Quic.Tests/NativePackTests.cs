// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// Packing <c>OpenTransport.Quic.Native</c> takes only staged files that match <c>eng/msquic.json</c>: a file left by an earlier pin must not
/// reach a package. The staged directory is a copy, so the repository's own is not touched.
/// </summary>
[NotInParallel]
public sealed class NativePackTests
{
    [Test]
    [Timeout(300_000)]
    public async Task PackRefusesAStagedFileThatDiffersFromThePin(
        CancellationToken cancellationToken
    )
    {
        string[] rids =
        [
            .. NativePins
                .Root.GetProperty("windows")
                .GetProperty("files")
                .EnumerateObject()
                .Select(rid => rid.Name),
        ];
        if (!rids.All(rid => File.Exists(NativePins.StagedPath(rid, MsQuicApi.WindowsLibraryName))))
        {
            Skip.Test(
                "the Windows libraries are not staged under artifacts/native; run 'dotnet Scripts/FetchNative.cs'."
            );
        }

        DirectoryInfo work = Directory.CreateTempSubdirectory("opentransport-pack-");
        try
        {
            string staged = Path.Combine(work.FullName, "native");
            foreach (string rid in rids)
            {
                Directory.CreateDirectory(Path.Combine(staged, rid));
                File.Copy(
                    NativePins.StagedPath(rid, MsQuicApi.WindowsLibraryName),
                    Path.Combine(staged, rid, MsQuicApi.WindowsLibraryName)
                );
            }

            string[] pack =
            [
                "pack",
                Repository.Path("src", "OpenTransport.Quic.Native"),
                "-o",
                Path.Combine(work.FullName, "feed"),
                "-p:StagedNativeDirectory=" + staged + Path.DirectorySeparatorChar,
            ];
            (int exitCode, string output) = await Dotnet.RunAsync(
                Repository.Root,
                null,
                cancellationToken,
                pack
            );
            await Assert.That(exitCode).IsEqualTo(0).Because(output);

            foreach (string rid in rids)
            {
                string file = Path.Combine(staged, rid, MsQuicApi.WindowsLibraryName);
                byte[] pinned = await File.ReadAllBytesAsync(file, cancellationToken);
                byte[] stale = [.. pinned];
                stale[^1] ^= 1;
                await File.WriteAllBytesAsync(file, stale, cancellationToken);

                (exitCode, output) = await Dotnet.RunAsync(
                    Repository.Root,
                    null,
                    cancellationToken,
                    pack
                );
                await Assert.That(exitCode).IsNotEqualTo(0);
                await Assert.That(output).Contains("does not match the pin");

                await File.WriteAllBytesAsync(file, pinned, cancellationToken);
            }
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }
}
