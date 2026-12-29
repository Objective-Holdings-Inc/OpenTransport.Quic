#!/usr/bin/env dotnet
// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
// The Native AOT gate (design lock D8) in one command: publishes the QUIC smoke, the WebTransport smoke and the
// browser interop server with PublishAot, fails on any warning, then runs the two smokes and fails on a non-zero exit.
//   dotnet Scripts/AotCheck.cs                      publish and run for the host's runtime identifier
//   dotnet Scripts/AotCheck.cs --rid <rid>          another runtime identifier (win-x64, osx-arm64, linux-x64, ...)
//   dotnet Scripts/AotCheck.cs --out <dir>          where the published trees go (default artifacts/aot-check/<rid>)
//   dotnet Scripts/AotCheck.cs --only <name>        one project: AotSmoke, AotSmoke.WebTransport, BrowserInterop.Server
//   dotnet Scripts/AotCheck.cs --keep               keep the published trees (they are removed after a PASS; after a FAIL they stay for diagnosis)
// A shared machine sets OT_BUILD_RUNNER to its build slot runner; every `dotnet` command of the publish steps then
// runs through it (the runner receives the command as its arguments). The smokes are short and run directly.
// OT_PUBLISH_ARGS holds extra arguments for every `dotnet publish`, separated by spaces (for example "-m:1 -p:TrimmerSingleWarn=false"
// on a small host); the environment is used because `dotnet` itself takes arguments such as -p: before the script sees them.
// Also checked: the library projects report IsAotCompatible, IsTrimmable and both analyzers as true.
// Exit codes: 0 everything passed, 1 a check failed (warning, publish error, smoke failure), 2 usage error, or a command
// that cannot be started or a file that cannot be read or written (the message names it).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

string? rid = null;
string? outOverride = null;
string? only = null;
bool keep = false;
string[] extra =
    Environment
        .GetEnvironmentVariable("OT_PUBLISH_ARGS")
        ?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
    ?? [];
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--rid" && i + 1 < args.Length)
    {
        rid = args[++i];
    }
    else if (args[i] == "--out" && i + 1 < args.Length)
    {
        outOverride = args[++i];
    }
    else if (args[i] == "--only" && i + 1 < args.Length)
    {
        only = args[++i];
    }
    else if (args[i] == "--keep")
    {
        keep = true;
    }
    else
    {
        Console.Error.WriteLine(
            "usage: dotnet Scripts/AotCheck.cs [--rid <rid>] [--out <dir>] [--only <project name>] [--keep]"
        );
        return 2;
    }
}

try
{
    string? root = FindRoot(Directory.GetCurrentDirectory());
    if (root is null)
    {
        Console.Error.WriteLine("OpenTransport.Quic.slnx not found above the current directory.");
        return 2;
    }

    rid ??= RuntimeInformation.RuntimeIdentifier;
    string output = Path.GetFullPath(
        outOverride ?? Path.Combine(root, "artifacts", "aot-check", rid)
    );
    string? runner = Environment.GetEnvironmentVariable("OT_BUILD_RUNNER");

    // Name, project folder, whether the published program is run afterwards.
    (string Name, string Folder, bool Run)[] publishes =
    [
        ("AotSmoke", "tests/AotSmoke", true),
        ("AotSmoke.WebTransport", "tests/AotSmoke.WebTransport", true),
        ("BrowserInterop.Server", "tests/BrowserInterop.Server", false),
    ];
    if (only is not null && Array.TrueForAll(publishes, p => p.Name != only))
    {
        Console.Error.WriteLine($"unknown project '{only}'");
        return 2;
    }

    var failures = new List<string>();
    var published = new List<string>();

    if (only is null)
    {
        foreach (
            string library in new[]
            {
                "src/OpenTransport.Quic",
                "src/OpenTransport.Quic.Native",
                "src/OpenTransport.WebTransport",
            }
        )
        {
            CheckLibraryProperties(root, library, failures);
        }
    }

    foreach ((string name, string folder, bool run) in publishes)
    {
        if (only is not null && only != name)
        {
            continue;
        }

        string target = Path.Combine(output, name);
        published.Add(target);
        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }

        Console.WriteLine($"== publish {name} ({rid})");
        // An up-to-date build prints no warnings, so the project and its references are cleaned first and every run compiles
        // and links again.
        (int cleanExit, _) = Run(
            runner,
            root,
            TimeSpan.FromMinutes(5),
            "dotnet",
            "clean",
            Path.Combine(root, folder),
            "--configuration",
            "Release",
            "--runtime",
            rid,
            "--nologo",
            "--verbosity",
            "minimal"
        );
        if (cleanExit != 0)
        {
            failures.Add($"{name}: clean exited {cleanExit}");
            continue;
        }

        string[] publish =
        [
            "dotnet",
            "publish",
            Path.Combine(root, folder),
            "--configuration",
            "Release",
            "--runtime",
            rid,
            "--output",
            target,
            "--nologo",
            "--verbosity",
            "minimal",
            "-p:PublishAot=true",
            .. extra,
        ];
        (int exit, List<string> warnings) = Run(runner, root, TimeSpan.FromMinutes(20), publish);
        if (exit != 0)
        {
            failures.Add($"{name}: publish exited {exit}");
            continue;
        }

        foreach (string warning in warnings)
        {
            failures.Add($"{name}: {warning}");
        }

        if (!run)
        {
            if (warnings.Count == 0)
            {
                Console.WriteLine($"ok: {name} published without warnings");
            }

            continue;
        }

        string executable = Path.Combine(
            target,
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? name + ".exe" : name
        );
        if (!File.Exists(executable))
        {
            failures.Add($"{name}: no executable at {executable}");
            continue;
        }

        Console.WriteLine($"== run {name}");
        (int smokeExit, List<string> smokeWarnings) = Run(
            null,
            target,
            TimeSpan.FromMinutes(2),
            executable
        );
        if (smokeExit != 0 || smokeWarnings.Count > 0)
        {
            failures.Add(
                $"{name}: the smoke exited {smokeExit} with {smokeWarnings.Count} warning line(s)"
            );
            failures.AddRange(smokeWarnings.ConvertAll(w => $"{name}: smoke output: {w}"));
        }
        else
        {
            Console.WriteLine($"ok: {name} ran");
        }
    }

    if (failures.Count > 0)
    {
        Console.Error.WriteLine();
        Console.Error.WriteLine($"FAIL: {failures.Count} problem(s)");
        foreach (string failure in failures)
        {
            Console.Error.WriteLine($"  {failure}");
        }

        return 1;
    }

    if (!keep)
    {
        foreach (string tree in published)
        {
            if (Directory.Exists(tree))
            {
                Directory.Delete(tree, recursive: true);
            }
        }
    }

    Console.WriteLine($"PASS: Native AOT gate for {rid}");
    return 0;
}
catch (Exception ex)
    when (ex
            is IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or Win32Exception
                or JsonException
    )
{
    Console.Error.WriteLine($"ERROR: {ex.GetType().Name}: {ex.Message}");
    return 2;
}

static string? FindRoot(string start)
{
    for (string? dir = start; dir is not null; dir = Path.GetDirectoryName(dir))
    {
        if (File.Exists(Path.Combine(dir, "OpenTransport.Quic.slnx")))
        {
            return dir;
        }
    }

    return null;
}

// Runs a command (through the runner when one is given), echoes its output and returns the exit code with every line
// that names a warning. The summary line "0 Warning(s)" is not one.
static (int Exit, List<string> Warnings) Run(
    string? runner,
    string workingDirectory,
    TimeSpan limit,
    params string[] command
)
{
    var start = new ProcessStartInfo(runner ?? command[0])
    {
        WorkingDirectory = workingDirectory,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    foreach (string argument in runner is null ? command[1..] : command)
    {
        start.ArgumentList.Add(argument);
    }

    var warnings = new List<string>();
    var warningPattern = new Regex(@"\bwarning\b(?!\(s\))", RegexOptions.IgnoreCase);
    void OnLine(string? line)
    {
        if (line is null)
        {
            return;
        }

        Console.WriteLine(line);
        if (warningPattern.IsMatch(line))
        {
            lock (warnings)
            {
                warnings.Add(line.Trim());
            }
        }
    }

    using var process = new Process { StartInfo = start };
    process.OutputDataReceived += (_, e) => OnLine(e.Data);
    process.ErrorDataReceived += (_, e) => OnLine(e.Data);
    process.Start();
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();
    if (!process.WaitForExit(limit))
    {
        process.Kill(entireProcessTree: true);
        process.WaitForExit();
        Console.Error.WriteLine($"timeout after {limit}: {string.Join(' ', command)}");
        return (124, warnings);
    }

    process.WaitForExit();
    return (process.ExitCode, warnings);
}

static void CheckLibraryProperties(string root, string folder, List<string> failures)
{
    string[] names =
    [
        "IsAotCompatible",
        "IsTrimmable",
        "EnableTrimAnalyzer",
        "EnableAotAnalyzer",
        "EnableSingleFileAnalyzer",
    ];
    var start = new ProcessStartInfo("dotnet")
    {
        WorkingDirectory = root,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    start.ArgumentList.Add("msbuild");
    start.ArgumentList.Add(Path.Combine(root, folder));
    start.ArgumentList.Add("-nologo");
    start.ArgumentList.Add("-getProperty:" + string.Join(',', names));
    using Process process = Process.Start(start)!;
    // Both pipes are read at once: a process that fills the one that is not being read waits for it forever
    Task<string> jsonTask = process.StandardOutput.ReadToEndAsync();
    Task<string> errorTask = process.StandardError.ReadToEndAsync();
    string json = jsonTask.GetAwaiter().GetResult();
    string error = errorTask.GetAwaiter().GetResult();
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
        failures.Add($"{folder}: msbuild property query exited {process.ExitCode}: {error}");
        return;
    }

    using JsonDocument document = JsonDocument.Parse(json);
    JsonElement properties = document.RootElement.GetProperty("Properties");
    foreach (string name in names)
    {
        string value = properties.GetProperty(name).GetString() ?? "";
        Console.WriteLine($"{folder}: {name} = {value}");
        if (!string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
        {
            failures.Add($"{folder}: {name} is '{value}', expected true");
        }
    }
}
