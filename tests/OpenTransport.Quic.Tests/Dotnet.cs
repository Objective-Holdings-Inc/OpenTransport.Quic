// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTransport.Quic.Tests;

/// <summary>Runs a <c>dotnet</c> command for the tests that pack and publish.</summary>
internal static class Dotnet
{
    /// <summary>Runs the command and returns its exit code and output. <paramref name="packages"/> replaces the global package folder.</summary>
    internal static Task<(int ExitCode, string Output)> RunAsync(
        string workingDirectory,
        string? packages,
        CancellationToken cancellationToken,
        params string[] arguments
    ) =>
        RunAsync(
            workingDirectory,
            packages,
            new Dictionary<string, string>(),
            cancellationToken,
            arguments
        );

    /// <summary>The same with <paramref name="environment"/> added to the command's environment.</summary>
    internal static async Task<(int ExitCode, string Output)> RunAsync(
        string workingDirectory,
        string? packages,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken cancellationToken,
        params string[] arguments
    )
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // No build server outlives the test.
        startInfo.ArgumentList.Add("--disable-build-servers");
        if (packages is not null)
        {
            startInfo.Environment["NUGET_PACKAGES"] = packages;
        }

        foreach ((string name, string value) in environment)
        {
            startInfo.Environment[name] = value;
        }

        using Process process = Process.Start(startInfo)!;
        try
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, $"{await output}\n{await error}");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    /// <summary>Runs the command and throws with its output when it fails.</summary>
    internal static async Task RequireAsync(
        string workingDirectory,
        string? packages,
        CancellationToken cancellationToken,
        params string[] arguments
    )
    {
        (int exitCode, string output) = await RunAsync(
            workingDirectory,
            packages,
            cancellationToken,
            arguments
        );
        if (exitCode != 0)
        {
            throw new InvalidOperationException(
                $"dotnet {string.Join(' ', arguments)} exited {exitCode}:\n{output}"
            );
        }
    }
}
