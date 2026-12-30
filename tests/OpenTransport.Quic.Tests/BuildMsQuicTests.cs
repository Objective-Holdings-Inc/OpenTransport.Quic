// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// What <c>Scripts/BuildMsQuic.cs</c> refuses before it builds anything. These run on every operating system, so the
/// script is compiled where it cannot build.
/// </summary>
[NotInParallel]
public sealed class BuildMsQuicTests
{
    private const int TimeoutMs = 300_000;

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AnArgumentIsAUsageError(CancellationToken cancellationToken)
    {
        (int exitCode, string output) = await Dotnet.RunAsync(
            Repository.Root,
            null,
            cancellationToken,
            Repository.Path("Scripts", "BuildMsQuic.cs"),
            "argument"
        );
        await Assert.That(exitCode).IsEqualTo(2).Because(output);
        await Assert.That(output).Contains("usage: dotnet Scripts/BuildMsQuic.cs");
    }

    /// <summary>The check of the built library loads it into the script's own process, which DYLD_* variables redirect.</summary>
    [Test]
    [Timeout(TimeoutMs)]
    public async Task ADyldVariableIsRefused(CancellationToken cancellationToken)
    {
        (int exitCode, string output) = await Dotnet.RunAsync(
            Repository.Root,
            null,
            new Dictionary<string, string> { ["DYLD_LIBRARY_PATH"] = "/nonexistent" },
            cancellationToken,
            Repository.Path("Scripts", "BuildMsQuic.cs")
        );
        await Assert.That(exitCode).IsEqualTo(2).Because(output);
        await Assert.That(output).Contains("DYLD_LIBRARY_PATH is set");
    }

    /// <summary>The script builds the checkout it is in, not the one the caller stands in.</summary>
    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheCheckoutIsTheOneOfTheScript(CancellationToken cancellationToken)
    {
        DirectoryInfo work = Directory.CreateTempSubdirectory("opentransport-script-");
        try
        {
            string script = Path.Combine(work.FullName, "Scripts", "BuildMsQuic.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(script)!);
            File.Copy(Repository.Path("Scripts", "BuildMsQuic.cs"), script);

            (int exitCode, string output) = await Dotnet.RunAsync(
                Repository.Root,
                null,
                cancellationToken,
                script
            );
            await Assert.That(exitCode).IsEqualTo(2).Because(output);
            await Assert.That(output).Contains("the script builds the checkout it is in");
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }
}
