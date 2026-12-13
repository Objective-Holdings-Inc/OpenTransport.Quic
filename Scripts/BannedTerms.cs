#!/usr/bin/env dotnet
// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
// The repository gate for names and packages that must never ship here.
//
// 1. Banned packages (always, first): a package id that equals or starts with a banned id (commercial or community-licensed
//    test dependencies, CONTRIBUTING.md) in a tracked file, read in these forms:
//    - *.csproj, *.fsproj, *.vbproj, *.vcxproj, *.wixproj, *.sqlproj, *.proj, *.projitems, *.props and *.targets (the extension in
//      any case) are parsed as XML, the whole file, so attribute order, quote style, line breaks, a '>' inside an attribute
//      value and comments do not matter; a DTD is refused. A PackageReference, PackageVersion, GlobalPackageReference,
//      PackageDownload or DotNetCliToolReference (the name in any case, in any namespace) whose Include or Update attribute
//      names an id, alone or in a ';' list, is checked, and so is an SDK (the Sdk attribute of an element, the Name of an Sdk
//      element). A reference removed with Remove is not a dependency and is not checked. A '$(Name)' in an id is replaced by
//      the value of a property that the file defines exactly once, outside any condition, directly in a property group of the
//      project. What cannot be read fails: a file that is not well-formed XML, an id with another property, an item reference,
//      a metadata reference or a %XX escape. A property that an imported file redefines is not seen.
//    - packages.config: the id attribute of each package element.
//    - packages.lock.json, dotnet-tools.json and global.json: every JSON key (escapes decoded), which includes the packages,
//      the tools and the SDKs; a file that is not JSON fails.
//    - a *.cs file-based app: each `#:package Id@version` directive; a *.csx or *.fsx script: each `#r "nuget: Id, version"`.
//    Needs no secret.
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
using System.Xml;
using System.Xml.Linq;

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
    if (!File.Exists(name))
    {
        continue;
    }

    foreach (
        (var line, var message) in ScanPackages(name, () => File.ReadAllText(name), bannedPackages)
    )
    {
        Console.WriteLine($"{name}:{line}: {message}");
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

static bool IsProjectFile(string name)
{
    string[] extensions =
    [
        ".csproj",
        ".fsproj",
        ".vbproj",
        ".vcxproj",
        ".wixproj",
        ".sqlproj",
        ".proj",
        ".projitems",
        ".props",
        ".targets",
    ];
    return extensions.Any(extension =>
        name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
    );
}

static bool NameIs(string name, string fileName) =>
    string.Equals(Path.GetFileName(name), fileName, StringComparison.OrdinalIgnoreCase);

static bool IsJsonKeyFile(string name) =>
    NameIs(name, "packages.lock.json")
    || NameIs(name, "dotnet-tools.json")
    || NameIs(name, "global.json");

static bool IsPackageFile(string name) =>
    IsProjectFile(name)
    || IsJsonKeyFile(name)
    || NameIs(name, "packages.config")
    || name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
    || name.EndsWith(".csx", StringComparison.OrdinalIgnoreCase)
    || name.EndsWith(".fsx", StringComparison.OrdinalIgnoreCase);

// The findings of one file, each with the line it starts on: a banned package id, or a reference the gate cannot read. A file
// that is not a package file has none, and its text is not read.
static IEnumerable<(int Line, string Message)> ScanPackages(
    string name,
    Func<string> readText,
    string[] banned
)
{
    if (!IsPackageFile(name))
    {
        yield break;
    }

    foreach ((var line, var id, var problem) in References(name, readText()))
    {
        if (problem is not null)
        {
            yield return (line, problem);
        }
        else if (banned.Any(prefix => id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            yield return (line, $"banned package {id}");
        }
    }
}

// The package ids a file references, or the problem that stops the gate from reading a reference
static IEnumerable<(int Line, string Id, string? Problem)> References(string name, string text)
{
    if (IsJsonKeyFile(name))
    {
        return JsonKeys(text);
    }

    if (IsProjectFile(name) || NameIs(name, "packages.config"))
    {
        return XmlReferences(name, text);
    }

    // A file-based app (#:package Id@version) or a script (#r "nuget: Id, version")
    var directive = name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        ? @"^[ \t]*#:package[ \t]+(?<id>[^\s@]+)"
        : @"^[ \t]*#r[ \t]+""nuget:[ \t]*(?<id>[^,""\s]+)";
    return Regex
        .Matches(text, directive, RegexOptions.Multiline | RegexOptions.IgnoreCase)
        .Select(match => (LineOf(text, match.Index), match.Groups["id"].Value, (string?)null));
}

// Every key of the file, with its escapes decoded as the tools decode them: the resolved packages and the dependencies of each,
// the tools of a manifest, the SDKs of global.json. A file that is not JSON cannot be checked.
static IEnumerable<(int Line, string Id, string? Problem)> JsonKeys(string text)
{
    var bytes = System.Text.Encoding.UTF8.GetBytes(text);
    var found = new List<(int Line, string Id, string? Problem)>();
    try
    {
        var reader = new System.Text.Json.Utf8JsonReader(
            bytes,
            new System.Text.Json.JsonReaderOptions
            {
                CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            }
        );
        while (reader.Read())
        {
            if (reader.TokenType == System.Text.Json.JsonTokenType.PropertyName)
            {
                var line = bytes.AsSpan(0, (int)reader.TokenStartIndex).Count((byte)'\n') + 1;
                found.Add((line, reader.GetString()!, null));
            }
        }
    }
    catch (System.Text.Json.JsonException ex)
    {
        found.Add((1, "", $"not well-formed JSON, packages cannot be checked: {ex.Message}"));
    }

    return found;
}

static IEnumerable<(int Line, string Id, string? Problem)> XmlReferences(string name, string text)
{
    XDocument document;
    try
    {
        // A DTD is refused: an entity could hide an id from the gate
        using var reader = XmlReader.Create(
            new StringReader(text),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }
        );
        document = XDocument.Load(reader, LoadOptions.SetLineInfo);
    }
    catch (XmlException ex)
    {
        return
        [
            (ex.LineNumber, "", $"not well-formed XML, packages cannot be checked: {ex.Message}"),
        ];
    }

    if (NameIs(name, "packages.config"))
    {
        return document
            .Descendants()
            .Where(element => Is(element.Name, "package"))
            .SelectMany(element =>
                element
                    .Attributes()
                    .Where(attribute => Is(attribute.Name, "id"))
                    .Select(attribute => (Line(element), attribute.Value.Trim(), (string?)null))
            );
    }

    return ProjectReferences(document);
}

static IEnumerable<(int Line, string Id, string? Problem)> ProjectReferences(XDocument document)
{
    // The properties a '$(Name)' in an id can be resolved from: defined once in the file, outside any condition, directly in a
    // property group of the project. MSBuild takes the last definition, and a condition or a Choose decides which one is
    // the last, so a property defined twice or under a condition is left out and an id that uses it cannot be checked.
    var definitions = document
        .Descendants()
        .Where(element => element.Parent is { } parent && Is(parent.Name, "PropertyGroup"))
        .ToList();
    var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (
        var definition in definitions.Where(definition =>
            !definition.HasElements
            && definition.Attribute("Condition") is null
            && definition.Parent!.Attribute("Condition") is null
            && definition.Parent.Parent == document.Root
            && definitions.Count(other => Is(other.Name, definition.Name.LocalName)) == 1
        )
    )
    {
        properties[definition.Name.LocalName] = definition.Value.Trim();
    }

    string[] items =
    [
        "PackageReference",
        "PackageVersion",
        "GlobalPackageReference",
        "PackageDownload",
        "DotNetCliToolReference",
    ];
    foreach (var element in document.Descendants())
    {
        // An item names its package in Include or Update; an SDK (the Sdk attribute of an element, or the Name of an Sdk element)
        // is a package too, written as Id/version in a ';' list
        var isItem = items.Any(i => Is(element.Name, i));
        foreach (
            var attribute in element
                .Attributes()
                .Where(attribute =>
                    isItem && (Is(attribute.Name, "Include") || Is(attribute.Name, "Update"))
                    || Is(attribute.Name, "Sdk")
                    || Is(element.Name, "Sdk") && Is(attribute.Name, "Name")
                )
        )
        {
            var isSdk = !isItem;
            var expanded = Expand(attribute.Value, properties);
            if (expanded is null)
            {
                yield return (
                    Line(element),
                    "",
                    $"package id '{attribute.Value}' uses a property that is not defined exactly once in this file outside any condition, or an item reference, metadata reference or %XX escape: packages cannot be checked"
                );
                continue;
            }

            foreach (
                var id in expanded.Split(
                    ';',
                    StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries
                )
            )
            {
                yield return (Line(element), isSdk ? id.Split('/')[0] : id, null);
            }
        }
    }
}

// The value with each '$(Name)' replaced; null when a reference is left that the properties do not define
static string? Expand(string value, Dictionary<string, string> properties)
{
    for (var pass = 0; pass < 16; pass++)
    {
        if (!value.Contains("$(", StringComparison.Ordinal))
        {
            break;
        }

        var expanded = Regex.Replace(
            value,
            @"\$\((?<name>[^()$]+)\)",
            match =>
                properties.TryGetValue(match.Groups["name"].Value.Trim(), out var replacement)
                    ? replacement
                    : match.Value
        );
        if (expanded == value)
        {
            break;
        }

        value = expanded;
    }

    // What is left cannot be read: a property, an item or metadata reference, or a %XX escape that MSBuild decodes
    return
        value.Contains("$(", StringComparison.Ordinal)
        || value.Contains("@(", StringComparison.Ordinal)
        || Regex.IsMatch(value, "%([0-9A-Fa-f]{2}|\\()")
        ? null
        : value;
}

static bool Is(XName name, string localName) =>
    string.Equals(name.LocalName, localName, StringComparison.OrdinalIgnoreCase);

static int Line(XElement element) => ((IXmlLineInfo)element).LineNumber;

static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

// The cases of the matcher: a file name, its text and the number of banned references in it; then the files the gate cannot read
// (each is one finding of that kind and no banned one), and the line of the first finding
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
        // A '>' inside an attribute value that comes before Include (issue 20, case 1)
        (
            "a.csproj",
            "<PackageReference Condition=\"$(A) > 1\" Include=\"FluentAssertions\" />",
            1
        ),
        // PackageDownload (issue 20, case 2)
        ("a.csproj", "<PackageDownload Include=\"FluentAssertions\" Version=\"[8.0.0]\" />", 1),
        // *.proj files, in either case (issue 20, case 3)
        ("a.proj", "<PackageReference Include=\"FluentAssertions\" />", 1),
        ("Build.PROJ", "<PackageReference Include=\"FluentAssertions\" />", 1),
        // The item and attribute names in any case, and in the MSBuild namespace
        ("a.csproj", "<packagereference include=\"FluentAssertions\" />", 1),
        (
            "a.csproj",
            "<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\"><ItemGroup><PackageReference Include=\"FluentAssertions\" /></ItemGroup></Project>",
            1
        ),
        ("a.csproj", "<DotNetCliToolReference Include=\"FluentAssertions.Tool\" />", 1),
        (
            "a.csproj",
            "<Project><PackageReference Include=\"FluentAssertions\" /><PackageReference Include=\"JsonSchema.Net\" /></Project>",
            2
        ),
        // A reference in a comment is not a reference; Remove takes a package away
        (
            "a.csproj",
            "<Project><!-- <PackageReference Include=\"FluentAssertions\" /> --></Project>",
            0
        ),
        ("a.csproj", "<PackageReference Remove=\"FluentAssertions\" />", 0),
        // $(Property): resolved from the file, or unresolvable and so a failure (issue 22)
        (
            "a.props",
            "<Project><PropertyGroup><Banned>FluentAssertions</Banned></PropertyGroup><ItemGroup><PackageReference Include=\"$(banned)\" /></ItemGroup></Project>",
            1
        ),
        (
            "a.props",
            "<Project><PropertyGroup><Suffix>Analyzers</Suffix></PropertyGroup><ItemGroup><PackageReference Include=\"FluentAssertions.$(Suffix)\" /></ItemGroup></Project>",
            1
        ),
        (
            "a.props",
            "<Project><PropertyGroup><Id>TUnit</Id></PropertyGroup><ItemGroup><PackageReference Include=\"$(Id)\" /></ItemGroup></Project>",
            0
        ),
        // packages.config, the dotnet tool manifest and #r nuget (issue 22)
        (
            "packages.config",
            "<packages><package id=\"FluentAssertions\" version=\"5.10.3\" targetFramework=\"net48\" /></packages>",
            1
        ),
        ("packages.config", "<packages><package id=\"NUnit\" version=\"3.0.0\" /></packages>", 0),
        (
            ".config/dotnet-tools.json",
            "{\"version\": 1, \"tools\": {\"fluentassertions.tool\": {\"version\": \"1.0.0\"}}}",
            1
        ),
        (
            ".config/dotnet-tools.json",
            "{\"version\": 1, \"tools\": {\"csharpier\": {\"version\": \"1.3.0\"}}}",
            0
        ),
        ("Script.csx", "#r \"nuget: FluentAssertions, 8.0.0\"\nvar x = 1;\n", 1),
        ("Script.fsx", "#r \"nuget:FluentAssertions\"\n", 1),
        ("Script.csx", "#r \"nuget: TUnit, 1.90.0\"\n// #r \"nuget: FluentAssertions\"\n", 0),
        // SDKs are packages: the Sdk attribute of an element, and an Sdk element
        ("a.csproj", "<Project Sdk=\"FluentAssertions.Sdk/1.0.0\"></Project>", 1),
        ("a.csproj", "<Project><Sdk Name=\"FluentAssertions.Sdk\" /></Project>", 1),
        (
            "a.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><Import Sdk=\"Microsoft.NET.Sdk\" Project=\"Sdk.props\" /></Project>",
            0
        ),
        ("global.json", "{\"msbuild-sdks\": {\"FluentAssertions.Sdk\": \"1.0.0\"}}", 1),
        ("a.vcxproj", "<PackageReference Include=\"FluentAssertions\" />", 1),
        // A key written with an escape is the id the tools read
        (
            ".config/dotnet-tools.json",
            "{\"version\": 1, \"tools\": {\"Fluent\\u0041ssertions.Tool\": {\"version\": \"1.0.0\"}}}",
            1
        ),
        ("Script.csx", "#r \"NuGet: FluentAssertions\"\n", 1),
        // Not a package file: its text is not read
        ("notes.txt", "<PackageReference Include=\"FluentAssertions\" />", 0),
        // The other ids of the owner decision, by prefix
        ("a.csproj", "<PackageReference Include=\"JsonPointer.Net.Extras\" />", 1),
        ("a.csproj", "<PackageReference Include=\"json.more.net\" />", 1),
    ];
    // Files the gate cannot read: each is one finding that says so and none that names a package
    (string Name, string Text)[] unreadable =
    [
        ("a.csproj", "<Project><PackageReference Include=\"TUnit\"></Project>"),
        (
            "a.csproj",
            "<!DOCTYPE x [<!ENTITY e \"TUnit\">]><Project><PackageReference Include=\"&e;\" /></Project>"
        ),
        ("a.csproj", "<PackageReference Include=\"$(FromElsewhere)\" />"),
        ("a.csproj", "<PackageReference Include=\"@(Packages)\" />"),
        ("a.csproj", "<PackageReference Include=\"Fluent%41ssertions\" />"),
        ("a.csproj", "<PackageReference Include=\"%(Identity)\" />"),
        (
            "a.props",
            "<Project><PropertyGroup Condition=\"'$(X)' == 'y'\"><Id>TUnit</Id></PropertyGroup><ItemGroup><PackageReference Include=\"$(Id)\" /></ItemGroup></Project>"
        ),
        (
            "a.props",
            "<Project><PropertyGroup><Id>TUnit</Id></PropertyGroup><PropertyGroup Condition=\"'$(X)' == 'y'\"><Id>FluentAssertions</Id></PropertyGroup><ItemGroup><PackageReference Include=\"$(Id)\" /></ItemGroup></Project>"
        ),
        (
            "a.props",
            "<Project><Choose><When Condition=\"'$(X)' == 'y'\"><PropertyGroup><Id>FluentAssertions</Id></PropertyGroup></When><Otherwise><PropertyGroup><Id>TUnit</Id></PropertyGroup></Otherwise></Choose><ItemGroup><PackageReference Include=\"$(Id)\" /></ItemGroup></Project>"
        ),
        (
            "a.props",
            "<Project><PropertyGroup><B>FluentAssertions</B><A>$(B)</A><B>TUnit</B></PropertyGroup><ItemGroup><PackageReference Include=\"$(A)\" /></ItemGroup></Project>"
        ),
        (
            "a.props",
            "<Project><PropertyGroup><A>$(A)</A></PropertyGroup><ItemGroup><PackageReference Include=\"$(A)\" /></ItemGroup></Project>"
        ),
        ("packages.config", "<packages><package id=\"NUnit\"></packages>"),
        (".config/dotnet-tools.json", "{\"tools\": {"),
    ];
    // The line of the first finding
    (string Name, string Text, int Line)[] lines =
    [
        (
            "a.csproj",
            "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"FluentAssertions\" />\n  </ItemGroup>\n</Project>",
            3
        ),
        (
            ".config/dotnet-tools.json",
            "{\n  \"tools\": {\n    \"fluentassertions.tool\": {}\n  }\n}",
            3
        ),
        ("Script.csx", "var x = 1;\n#r \"nuget: FluentAssertions\"\n", 2),
    ];
    var failures = 0;
    foreach ((var name, var text, var expected) in cases)
    {
        var found = ScanPackages(name, () => text, banned).Count();
        if (found != expected)
        {
            Console.WriteLine(
                $"FAIL {name}: expected {expected}, found {found}: {text.ReplaceLineEndings(" ")}"
            );
            failures++;
        }
    }

    foreach ((var name, var text) in unreadable)
    {
        var found = ScanPackages(name, () => text, banned).ToList();
        if (
            found.Count != 1
            || found[0].Message.StartsWith("banned package", StringComparison.Ordinal)
        )
        {
            Console.WriteLine(
                $"FAIL {name}: expected one finding that the file cannot be read, found [{string.Join("; ", found.Select(f => f.Message))}]: {text.ReplaceLineEndings(" ")}"
            );
            failures++;
        }
    }

    foreach ((var name, var text, var line) in lines)
    {
        var found = ScanPackages(name, () => text, banned).ToList();
        if (found.Count != 1 || found[0].Line != line)
        {
            Console.WriteLine(
                $"FAIL {name}: expected one finding on line {line}, found [{string.Join("; ", found.Select(f => $"{f.Line}: {f.Message}"))}]"
            );
            failures++;
        }
    }

    Console.WriteLine(
        failures == 0
            ? $"self-test: {cases.Length + unreadable.Length + lines.Length} cases ok"
            : $"self-test: {failures} failed"
    );
    return failures == 0 ? 0 : 1;
}
