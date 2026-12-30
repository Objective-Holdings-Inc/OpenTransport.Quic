// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// What an application that restores the packed <c>OpenTransport.Quic.Native</c> publishes for Windows. The .NET SDK resolves a package file
/// and a runtime file of the same name by file version, and a Linux SDK reads the version of Microsoft's msquic.dll as 0.0.0.0, so under the
/// name msquic.dll the shared framework's older copy replaced the packaged one (docs/design/native-build-and-packaging.md § 3). Each publish
/// must hold the pinned file under the name the loader asks for.
/// </summary>
[NotInParallel]
public sealed class PackagedPublishTests
{
    private static readonly string[] s_windowsRids = ["win-x64", "win-arm64"];

    [Test]
    [Timeout(600_000)]
    public async Task EveryKindOfWindowsPublishHoldsThePinnedLibrary(
        CancellationToken cancellationToken
    )
    {
        if (
            !s_windowsRids.All(rid =>
                File.Exists(NativePins.StagedPath(rid, MsQuicApi.WindowsLibraryName))
            )
        )
        {
            Skip.Test(
                "the Windows libraries are not staged under artifacts/native; run 'dotnet Scripts/FetchNative.cs'."
            );
        }

        DirectoryInfo work = Directory.CreateTempSubdirectory("opentransport-publish-");
        try
        {
            string consumer = await CreateConsumerAsync(work.FullName, cancellationToken);
            List<string> problems = [];
            foreach (string rid in s_windowsRids)
            {
                string selfContained = await PublishAsync(
                    consumer,
                    "self-contained-" + rid,
                    cancellationToken,
                    "-r",
                    rid,
                    "--self-contained",
                    "true"
                );
                Check(problems, selfContained, MsQuicApi.WindowsLibraryName, rid);

                string frameworkDependent = await PublishAsync(
                    consumer,
                    "framework-dependent-" + rid,
                    cancellationToken,
                    "-r",
                    rid,
                    "--self-contained",
                    "false"
                );
                Check(problems, frameworkDependent, MsQuicApi.WindowsLibraryName, rid);
            }

            string portable = await PublishAsync(consumer, "portable", cancellationToken);
            foreach (string rid in s_windowsRids)
            {
                Check(
                    problems,
                    portable,
                    Path.Combine("runtimes", rid, "native", MsQuicApi.WindowsLibraryName),
                    rid
                );
            }

            await Assert.That(problems).IsEmpty();
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    private static void Check(List<string> problems, string publish, string file, string rid)
    {
        string path = Path.Combine(publish, file);
        string publishName = Path.GetFileName(publish);
        if (!File.Exists(path))
        {
            problems.Add($"{publishName}: {file} is not published");
            return;
        }

        string pinned = NativePins
            .Root.GetProperty("windows")
            .GetProperty("files")
            .GetProperty(rid)
            .GetProperty("sha256")
            .GetString()!;
        string actual = NativePins.Sha256(path);
        if (actual != pinned)
        {
            problems.Add($"{publishName}: {file} has sha256 {actual}, the pin is {pinned}");
        }
    }

    // Packs the Native package into a feed of its own and writes an application outside the repository that references it, with a package
    // folder of its own (the global one is only a fallback, so nothing of this test stays in it). Returns the application's directory.
    private static async Task<string> CreateConsumerAsync(
        string work,
        CancellationToken cancellationToken
    )
    {
        string feed = Path.Combine(work, "feed");
        string version = "0.0.0-publishtest." + Guid.NewGuid().ToString("N");
        await Dotnet.RequireAsync(
            Repository.Root,
            null,
            cancellationToken,
            "pack",
            Repository.Path("src", "OpenTransport.Quic.Native"),
            "-o",
            feed,
            "-p:Version=" + version
        );

        string consumer = Directory.CreateDirectory(Path.Combine(work, "consumer")).FullName;
        File.Copy(Repository.Path("global.json"), Path.Combine(consumer, "global.json"));
        string globalPackages =
            Environment.GetEnvironmentVariable("NUGET_PACKAGES")
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".nuget",
                "packages"
            );
        await File.WriteAllTextAsync(
            Path.Combine(consumer, "NuGet.config"),
            $"""
            <configuration>
              <packageSources>
                <clear />
                <add key="local" value="{feed}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <fallbackPackageFolders>
                <add key="global" value="{globalPackages}" />
              </fallbackPackageFolders>
            </configuration>
            """,
            cancellationToken
        );
        await File.WriteAllTextAsync(
            Path.Combine(consumer, "Consumer.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="OpenTransport.Quic.Native" Version="{version}" />
              </ItemGroup>
            </Project>
            """,
            cancellationToken
        );
        await File.WriteAllTextAsync(
            Path.Combine(consumer, "Program.cs"),
            "System.Console.WriteLine();",
            cancellationToken
        );
        return consumer;
    }

    private static async Task<string> PublishAsync(
        string consumer,
        string name,
        CancellationToken cancellationToken,
        params string[] arguments
    )
    {
        string output = Path.Combine(consumer, "publish", name);
        await Dotnet.RequireAsync(
            consumer,
            Path.Combine(Path.GetDirectoryName(consumer)!, "packages"),
            cancellationToken,
            ["publish", "-o", output, .. arguments]
        );
        return output;
    }
}
