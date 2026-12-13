// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// Section G: two checkouts of this repository run their loopback listeners at once. No fixed port, no fixed certificate
/// and no process-global path may be shared between them.
/// </summary>
public sealed class LoopbackIsolationTests
{
    private const int TIMEOUT_MS = 60_000;

    // A host and a port written together, in text or URL-encoded, and the port the runbook used to pin.
    private static readonly Regex s_fixedPort = new(
        @"(?<!\d)4433(?!\d)|(?<![\d.])(?:127\.0\.0\.1|localhost|::1\]?)(?::|%3A)\d{2,5}(?!\d)",
        RegexOptions.CultureInvariant
    );

    // A bind to a literal port in code, written on one line or wrapped by the formatter (issue OpenTransport.Quic-archive#34): the listen endpoint of a
    // listener or the address a socket binds, as an IPEndPoint built or parsed with a port other than 0
    private static readonly Regex s_literalBind = new(
        @"(?:ListenEndPoint\s*=\s*|\.Bind\(\s*)(?:new\s+IPEndPoint\s*\([^;]*?,\s*[1-9][0-9]*\s*\)|IPEndPoint\.Parse\(\s*""[^""]*:[1-9][0-9]*"")",
        RegexOptions.CultureInvariant | RegexOptions.Singleline
    );

    private static readonly Regex s_fixedCertificate = new(
        @"CN=localhost|AddDnsName\(""localhost""\)|\.pfx\b|\.p12\b|\.pem\b",
        RegexOptions.CultureInvariant
    );

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task TwoListenersStartedAtOnceBindDifferentPortsAndEachUsesItsOwnCertificate(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackPair first = await LoopbackPair.CreateAsync(
            serverDatagramReceive: false,
            clientDatagramReceive: false,
            cancellationToken
        );
        await using LoopbackPair second = await LoopbackPair.CreateAsync(
            serverDatagramReceive: false,
            clientDatagramReceive: false,
            cancellationToken
        );

        await Assert.That(first.Listener.LocalEndPoint.Port).IsNotEqualTo(0);
        await Assert.That(second.Listener.LocalEndPoint.Port).IsNotEqualTo(0);
        await Assert
            .That(first.Listener.LocalEndPoint.Port)
            .IsNotEqualTo(second.Listener.LocalEndPoint.Port);

        // What a listener reports is where its own client connected, and the two certificates are different
        await Assert.That(first.Client.RemoteEndPoint).IsEqualTo(first.Listener.LocalEndPoint);
        await Assert.That(second.Client.RemoteEndPoint).IsEqualTo(second.Listener.LocalEndPoint);
        await Assert
            .That(LoopbackCertificate.Thumbprint(first.Client.RemoteCertificate!))
            .IsNotEquivalentTo(LoopbackCertificate.Thumbprint(second.Client.RemoteCertificate!));

        await EchoOnceAsync(first, cancellationToken);
        await EchoOnceAsync(second, cancellationToken);
    }

    [Test]
    public async Task NoSourceToolOrDocumentPinsAFixedPort()
    {
        List<string> offenders = [];
        foreach (string file in FirstPartyFiles())
        {
            AddLines(offenders, file, s_fixedPort);
        }

        await Assert.That(offenders).IsEmpty();
    }

    [Test]
    public async Task NoFirstPartyCodeBindsALiteralPort()
    {
        // The fixed-port scan reads the library, the tools and the documents; the tests of this repository parse ports in
        // strings (authorities, arguments) and are read for binds only
        List<string> offenders = [];
        foreach (string file in FirstPartyCode())
        {
            string text = await File.ReadAllTextAsync(file);
            foreach (Match match in s_literalBind.Matches(text))
            {
                int line = text.AsSpan(0, match.Index).Count('\n') + 1;
                offenders.Add(
                    $"{Path.GetRelativePath(Repository.Root, file)}:{line}: {match.Value}"
                );
            }
        }

        await Assert.That(offenders).IsEmpty();
    }

    [Test]
    [Arguments("ListenEndPoint = ", "new IPEndPoint(IPAddress.Loopback, 0),", false)]
    [Arguments("ListenEndPoint = ", "new IPEndPoint(arguments.Bind, arguments.Port),", false)]
    [Arguments("socket.Bind(", "new IPEndPoint(source, 0));", false)]
    [Arguments("RemoteEndPoint = ", "new IPEndPoint(IPAddress.Loopback, 1),", false)]
    [Arguments("ListenEndPoint = ", "new IPEndPoint(IPAddress.Loopback, 5000),", true)]
    [Arguments("ListenEndPoint = ", "new IPEndPoint(\n    IPAddress.Loopback,\n    5000\n),", true)]
    [Arguments("socket.Bind(", "new IPEndPoint(IPAddress.Any, 4433));", true)]
    [Arguments("ListenEndPoint = ", "IPEndPoint.Parse(\"127.0.0.1:5000\"),", true)]
    public async Task TheBindScanFindsALiteralPortAndNothingElse(
        string target,
        string endpoint,
        bool found
    )
    {
        // The code is put together here, so the source of this test is not an offender of its own scan
        await Assert.That(s_literalBind.IsMatch(target + endpoint)).IsEqualTo(found);
    }

    [Test]
    public async Task NoToolOrSourceCarriesAFixedOrCommittedCertificate()
    {
        List<string> offenders = [];
        foreach (string file in FirstPartyFiles().Where(file => !IsDocument(file)))
        {
            AddLines(offenders, file, s_fixedCertificate);
        }

        await Assert.That(offenders).IsEmpty();
        await Assert
            .That(
                Directory
                    .EnumerateFiles(Repository.Root, "*.pfx", SearchOption.AllDirectories)
                    .Where(file => !IsUnderThirdParty(file) && !IsBuildOutput(file))
            )
            .IsEmpty();
    }

    // First-party text: the library, the tools and tests of this repository, the benchmarks and the documents.
    // The recorded runs under results/ and the lifted third-party tests are evidence or upstream text and stay as they are.
    private static IEnumerable<string> FirstPartyFiles() =>
        Repository
            .Files("src", ".cs")
            .Concat(Repository.Files("bench", ".cs"))
            .Concat(Repository.Files("tests/Common", ".cs"))
            .Concat(Repository.Files("tests/BrowserInterop.Server", ".cs", ".html"))
            .Concat(Repository.Files("tests/AotSmoke", ".cs"))
            .Concat(Repository.Files("tests/AotSmoke.WebTransport", ".cs"))
            .Concat(Repository.Files("docs", ".md"))
            .Append(Repository.Path("README.md"));

    // First-party code, the tests of this repository included (not the lifted third-party tests)
    private static IEnumerable<string> FirstPartyCode() =>
        FirstPartyFiles()
            .Where(file => !IsDocument(file))
            .Concat(
                Directory
                    .EnumerateDirectories(Repository.Path("tests"), "OpenTransport.*")
                    .SelectMany(directory =>
                        Repository.Files(Path.GetRelativePath(Repository.Root, directory), ".cs")
                    )
            );

    private static bool IsDocument(string file) =>
        file.EndsWith(".md", StringComparison.Ordinal)
        || file.EndsWith(".html", StringComparison.Ordinal);

    private static bool IsUnderThirdParty(string file) =>
        file.Contains(
            $"{Path.DirectorySeparatorChar}ThirdParty{Path.DirectorySeparatorChar}",
            StringComparison.Ordinal
        );

    private static bool IsBuildOutput(string file) =>
        file.Contains(
            $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
            StringComparison.Ordinal
        )
        || file.Contains(
            $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
            StringComparison.Ordinal
        );

    private static void AddLines(List<string> offenders, string file, Regex pattern)
    {
        string[] lines = File.ReadAllLines(file);
        for (int i = 0; i < lines.Length; i++)
        {
            if (pattern.IsMatch(lines[i]))
            {
                offenders.Add(
                    $"{Path.GetRelativePath(Repository.Root, file)}:{i + 1}: {lines[i].Trim()}"
                );
            }
        }
    }

    private static async Task EchoOnceAsync(LoopbackPair pair, CancellationToken cancellationToken)
    {
        byte[] payload = [1, 2, 3, 4, 5];
        await using QuicStream clientStream = await pair.Client.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );
        await clientStream.WriteAsync(payload, completeWrites: true, cancellationToken);

        await using QuicStream serverStream = await pair.Server.AcceptInboundStreamAsync(
            cancellationToken
        );
        byte[] received = new byte[payload.Length];
        await serverStream.ReadExactlyAsync(received, cancellationToken);
        await Assert.That(received).IsEquivalentTo(payload);
        serverStream.CompleteWrites();
    }
}
