#!/usr/bin/env dotnet
// The repository gate for names and packages that must never ship here.
//
// 1. Banned packages (always, first): a tracked *.csproj, *.props, *.targets, *.fsproj, *.vbproj or packages.lock.json that
//    references a package whose id equals or starts with a banned id (commercial or community-licensed test dependencies,
//    CONTRIBUTING.md), in an Include or Update attribute (either quote style, a ';'-separated list, across lines), or a
//    tracked *.cs file with such a `#:package` directive. Needs no secret.
// 2. Banned terms: a tracked file that mentions a term (product, tenant or personal names of the organisation that sponsors
//    the repository). The terms are not stored here: they come from the OT_BANNED_TERMS environment variable (a regular
//    expression), set from the repository variable BANNED_TERMS in CI and from the maintainer's own environment locally.
//
//   dotnet Scripts/BannedTerms.cs               both checks; exit 0 clean, 1 hit, 2 usage or error (OT_BANNED_TERMS not
//                                               set: the package result is still printed, and a package hit is exit 1)
//   dotnet Scripts/BannedTerms.cs --packages    the package check only: exit 0 clean, 1 hit, 2 error
//   dotnet Scripts/BannedTerms.cs --self-test   the package matcher against its own cases: exit 0 pass, 1 fail
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

// Package ids no Objective-Holdings repository may depend on; an id that starts with one is banned too (its extensions).
// FluentAssertions: commercial or community licence. JsonSchema.Net, JsonPointer.Net, Json.More.Net: owner decision of
// 2026-12-06 (spec issue OpenTransport-archive#87), no repository uses them.
string[] bannedPackages =
[
    "FluentAssertions",
    "JsonSchema.Net",
    "JsonPointer.Net",
    "Json.More.Net",
];

var mode = args.Length switch
{
    0 => "all",
    1 when args[0] is "--packages" => "packages",
    1 when args[0] is "--self-test" => "self-test",
    _ => null,
};
if (mode is null)
{
    Console.Error.WriteLine("usage: dotnet Scripts/BannedTerms.cs [--packages | --self-test]");
    return 2;
}

if (mode == "self-test")
{
    return SelfTest(bannedPackages);
}

var names = TrackedFiles();
if (names is null)
{
    return 2;
}

var packageHits = 0;
foreach (var name in names)
{
    if (!File.Exists(name) || !IsPackageFile(name))
    {
        continue;
    }

    foreach ((var line, var id) in FindBannedPackages(name, File.ReadAllText(name), bannedPackages))
    {
        Console.WriteLine($"{name}:{line}: banned package {id}");
        packageHits++;
    }
}

Console.WriteLine(
    packageHits == 0 ? "banned-packages: ok" : $"banned-packages: {packageHits} hit(s)"
);
if (mode == "packages")
{
    return packageHits == 0 ? 0 : 1;
}

var pattern = Environment.GetEnvironmentVariable("OT_BANNED_TERMS");
if (string.IsNullOrWhiteSpace(pattern))
{
    Console.Error.WriteLine(
        "OT_BANNED_TERMS is not set; set it to a regular expression (see CONTRIBUTING.md). The term scan did not run."
    );
    return packageHits == 0 ? 2 : 1;
}

var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
var hits = 0;
foreach (var name in names)
{
    if (!File.Exists(name))
    {
        continue;
    }

    if (Array.IndexOf(File.ReadAllBytes(name), (byte)0) >= 0)
    {
        continue;
    }

    var lineNumber = 0;
    foreach (var line in File.ReadLines(name))
    {
        lineNumber++;
        if (regex.IsMatch(line))
        {
            Console.WriteLine($"{name}:{lineNumber}: banned term");
            hits++;
        }
    }
}

Console.WriteLine(hits == 0 ? "banned-terms: ok" : $"banned-terms: {hits} hit(s)");
return hits == 0 && packageHits == 0 ? 0 : 1;

// The tracked files; null (after an error message) when git cannot list them: an unlisted repository is not a clean one
static string[]? TrackedFiles()
{
    try
    {
        using var list = Process.Start(
            new ProcessStartInfo("git", "ls-files -z")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            }
        )!;
        var output = list.StandardOutput.ReadToEnd();
        var error = list.StandardError.ReadToEnd();
        list.WaitForExit();
        if (list.ExitCode != 0)
        {
            Console.Error.WriteLine($"git ls-files failed ({list.ExitCode}): {error.Trim()}");
            return null;
        }

        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }
    catch (System.ComponentModel.Win32Exception ex)
    {
        Console.Error.WriteLine($"git could not be started: {ex.Message}");
        return null;
    }
}

static bool IsPackageFile(string name)
{
    string[] extensions = [".csproj", ".props", ".targets", ".fsproj", ".vbproj", ".cs"];
    return extensions.Any(extension => name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        || string.Equals(
            Path.GetFileName(name),
            "packages.lock.json",
            StringComparison.OrdinalIgnoreCase
        );
}

// The banned package references of one file, with the line each starts on
static IEnumerable<(int Line, string Id)> FindBannedPackages(
    string name,
    string text,
    string[] banned
)
{
    IEnumerable<(int Index, string Id)> references;
    if (
        string.Equals(
            Path.GetFileName(name),
            "packages.lock.json",
            StringComparison.OrdinalIgnoreCase
        )
    )
    {
        // Every key of the lock file: the resolved packages and the dependencies of each
        references = Regex
            .Matches(text, "\"(?<id>[^\"]+)\"\\s*:")
            .Select(match => (match.Index, match.Groups["id"].Value));
    }
    else if (name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
    {
        // A file-based app: #:package Id@version
        references = Regex
            .Matches(text, @"^[ \t]*#:package[ \t]+(?<id>[^\s@]+)", RegexOptions.Multiline)
            .Select(match => (match.Index, match.Groups["id"].Value));
    }
    else
    {
        // An item of an MSBuild file, whatever its layout: the attribute may be on another line than the element, in either
        // quote style, and may list several ids separated by ';'
        references = Regex
            .Matches(
                text,
                @"<\s*(?:PackageReference|PackageVersion|GlobalPackageReference|PackageDownload)\b[^>]*?\b(?:Include|Update)\s*=\s*(?<quote>[""'])(?<ids>.*?)\k<quote>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline
            )
            .SelectMany(match =>
                match
                    .Groups["ids"]
                    .Value.Split(
                        ';',
                        StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries
                    )
                    .Select(id => (match.Index, id))
            );
    }

    foreach ((var index, var id) in references)
    {
        if (banned.Any(prefix => id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            yield return (text.AsSpan(0, index).Count('\n') + 1, id);
        }
    }
}

// The cases the reviewers asked for; each is a file name, its text and the number of banned references in it
static int SelfTest(string[] banned)
{
    (string Name, string Text, int Expected)[] cases =
    [
        ("a.csproj", "<PackageReference Include=\"FluentAssertions\" Version=\"8.0.0\" />", 1),
        (
            "a.csproj",
            "<PackageReference\n  Include=\"FluentAssertions\"\n  Version=\"8.0.0\"\n/>",
            1
        ),
        ("a.csproj", "<PackageReference Include=\"TUnit;FluentAssertions\" />", 1),
        ("a.csproj", "<PackageReference Include=\"fluentassertions.json\" />", 1),
        ("a.csproj", "<PackageReference Include='FluentAssertions' Version='8.0.0' />", 1),
        ("a.csproj", "<PackageReference Update=\"FluentAssertions\" Version=\"8.0.0\" />", 1),
        (
            "Directory.Packages.props",
            "<PackageVersion Include=\"FluentAssertions\" Version=\"8.0.0\" />",
            1
        ),
        ("Directory.Build.targets", "<GlobalPackageReference Include=\"FluentAssertions\" />", 1),
        ("a.fsproj", "<PackageReference Include=\"FluentAssertions.Analyzers\" />", 1),
        ("a.vbproj", "<PackageReference Include=\"FluentAssertions\" />", 1),
        ("packages.lock.json", "{\"net11.0\": {\"FluentAssertions\": {\"type\": \"Direct\"}}}", 1),
        ("Tool.cs", "#!/usr/bin/env dotnet\n#:package FluentAssertions@8.0.0\n", 1),
        ("a.csproj", "<PackageReference Include=\"JsonSchema.Net\" Version=\"9.0.0\" />", 1),
        ("a.csproj", "<PackageReference Include=\"jsonschema.net.generation\" />", 1),
        (
            "Directory.Packages.props",
            "<PackageVersion Include=\"JsonPointer.Net\" Version=\"6.0.0\" />",
            1
        ),
        ("packages.lock.json", "{\"net11.0\": {\"Json.More.Net\": {\"type\": \"Transitive\"}}}", 1),
        ("a.csproj", "<PackageReference Include=\"TUnit\" Version=\"1.90.0\" />", 0),
        (
            "a.csproj",
            "<!-- FluentAssertions is banned --><Compile Include=\"FluentAssertionsNotes.cs\" />",
            0
        ),
        ("Tool.cs", "// #:package FluentAssertions is not a directive here\nvar x = 1;\n", 0),
    ];
    var failures = 0;
    foreach ((var name, var text, var expected) in cases)
    {
        var found = FindBannedPackages(name, text, banned).Count();
        if (found != expected)
        {
            Console.WriteLine(
                $"FAIL {name}: expected {expected}, found {found}: {text.ReplaceLineEndings(" ")}"
            );
            failures++;
        }
    }

    Console.WriteLine(
        failures == 0 ? $"self-test: {cases.Length} cases ok" : $"self-test: {failures} failed"
    );
    return failures == 0 ? 0 : 1;
}
