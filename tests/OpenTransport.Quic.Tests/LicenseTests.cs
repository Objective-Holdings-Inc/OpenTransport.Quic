// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// Design lock D7: every file that carries an upstream licence header is listed in THIRD-PARTY-NOTICES.md, and every
/// other source file carries our header.
/// </summary>
public sealed partial class LicenseTests
{
    private static readonly string[] s_upstreamMarkers =
    [
        "Licensed to the .NET Foundation under one or more agreements.",
        "Copyright (c) Microsoft Corporation",
        "Copied from https://github.com/dotnet/runtime",
        "Lifted from https://github.com/meziantou/Meziantou.Framework",
    ];

    private static readonly string[] s_ownedDirectories = ["src", "tests", "bench", "Scripts"];

    [Test]
    public async Task LiftedFilesAreListedInThirdPartyNotices()
    {
        string notices = await File.ReadAllTextAsync(Repository.Path("THIRD-PARTY-NOTICES.md"));
        HashSet<string> listed = ListedPaths(notices);

        List<string> unlisted = [];
        foreach (string file in SourceFiles())
        {
            if (HasUpstreamHeader(file))
            {
                string relative = Path.GetRelativePath(Repository.Root, file).Replace('\\', '/');
                if (!listed.Contains(relative))
                {
                    unlisted.Add(relative);
                }
            }
        }

        await Assert.That(unlisted).IsEmpty();
    }

    [Test]
    public async Task EveryOtherSourceFileCarriesOurHeader()
    {
        List<string> without = [];
        foreach (
            string file in s_ownedDirectories.SelectMany(directory =>
                Repository.Files(directory, ".cs")
            )
        )
        {
            if (!HasUpstreamHeader(file) && !HasOurHeader(file))
            {
                without.Add(Path.GetRelativePath(Repository.Root, file).Replace('\\', '/'));
            }
        }

        await Assert.That(without).IsEmpty();
    }

    [Test]
    public async Task EveryListedPathExists()
    {
        string notices = await File.ReadAllTextAsync(Repository.Path("THIRD-PARTY-NOTICES.md"));
        List<string> missing =
        [
            .. ListedPaths(notices).Where(path => !File.Exists(Repository.Path(path))),
        ];

        await Assert.That(missing).IsEmpty();
    }

    /// <summary>
    /// The header is a comment in the first lines of the file (the 40 lines also cover the pragma that precedes it in
    /// some lifted files). Only comment lines count, so a test that names a marker in a string is not mistaken for it.
    /// </summary>
    private static bool HasUpstreamHeader(string file) =>
        File.ReadLines(file)
            .Take(40)
            .Select(line => line.TrimStart().TrimStart('/', '#').TrimStart())
            .Any(comment =>
                s_upstreamMarkers.Any(marker =>
                    comment.StartsWith(marker, StringComparison.Ordinal)
                )
            );

    /// <summary>Our header is the SPDX line in a comment in the first lines of the file (the shebang, if any, stays first).</summary>
    private static bool HasOurHeader(string file) =>
        File.ReadLines(file)
            .Take(5)
            .Contains("// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0");

    private static IEnumerable<string> SourceFiles() =>
        Repository
            .Files("src", ".cs", ".resx")
            .Concat(Repository.Files("tests", ".cs"))
            .Append(Repository.Path(".editorconfig"));

    /// <summary>The first column of the tables: the repository path in backticks that starts a table row.</summary>
    private static HashSet<string> ListedPaths(string notices) =>
        [
            .. PathColumn()
                .Matches(notices)
                .Select(match => match.Groups["path"].Value)
                .Where(path => !path.Contains('*', StringComparison.Ordinal)),
        ];

    [GeneratedRegex(@"^\| `(?<path>[^`]+)` \|", RegexOptions.Multiline)]
    private static partial Regex PathColumn();
}
