// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.IO;

namespace OpenTransport.Quic.Tests;

/// <summary>Finds the repository root and enumerates its tracked-style source files.</summary>
internal static class Repository
{
    private static readonly string[] s_ignoredDirectories =
    [
        "bin",
        "obj",
        "artifacts",
        ".git",
        ".worktrees",
        "node_modules",
    ];

    /// <summary>The directory that contains <c>OpenTransport.Quic.slnx</c>, found by walking up from the test binaries.</summary>
    internal static string Root { get; } = FindRoot();

    internal static string Path(params string[] parts) => System.IO.Path.Combine([Root, .. parts]);

    /// <summary>Files under <paramref name="relativeDirectory"/> with one of the extensions, skipping build output.</summary>
    internal static IEnumerable<string> Files(
        string relativeDirectory,
        params string[] extensions
    ) => Walk(Path(relativeDirectory), extensions);

    private static IEnumerable<string> Walk(string directory, string[] extensions)
    {
        foreach (string file in Directory.EnumerateFiles(directory))
        {
            if (
                Array.Exists(
                    extensions,
                    extension => file.EndsWith(extension, StringComparison.Ordinal)
                )
            )
            {
                yield return file;
            }
        }

        foreach (string child in Directory.EnumerateDirectories(directory))
        {
            if (Array.IndexOf(s_ignoredDirectories, System.IO.Path.GetFileName(child)) < 0)
            {
                foreach (string file in Walk(child, extensions))
                {
                    yield return file;
                }
            }
        }
    }

    private static string FindRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null)
        {
            if (File.Exists(System.IO.Path.Combine(directory, "OpenTransport.Quic.slnx")))
            {
                return directory;
            }

            directory = System.IO.Path.GetDirectoryName(directory);
        }

        throw new InvalidOperationException(
            "OpenTransport.Quic.slnx was not found above the test binaries."
        );
    }
}
