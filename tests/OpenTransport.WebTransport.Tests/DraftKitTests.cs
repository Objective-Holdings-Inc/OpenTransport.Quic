// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using OpenTransport.WebTransport.BrowserInterop;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// The browser interop server (Q2-2 review, round 1, B2 and N4): it listens on loopback unless told otherwise, it prints what a peer
/// sent with the control characters escaped and the length cut, and its command line is parsed strictly.
/// </summary>
public sealed class DraftKitTests
{
    // ---- what a peer can make the terminal print ----

    [Test]
    public async Task ATerminalEscapeSequenceIsPrintedAsText()
    {
        // The review's input: the OSC sequences that set the title and write the clipboard
        string origin = "x\u001b]0;owned\u0007\u001b]52;c;AAAA\u0007";

        string printed = LogText.Value(origin);

        await Assert.That(printed).IsEqualTo("x\\x1b]0;owned\\x07\\x1b]52;c;AAAA\\x07");
        await Assert.That(printed.Any(char.IsControl)).IsFalse();
    }

    [Test]
    [Arguments("a\u001b]0;x\u0007", "a\\x1b]0;x\\x07")]
    [Arguments("line\r\nbreak", "line\\x0d\\x0abreak")]
    [Arguments("c1\u009b31m", "c1\\x9b31m")]
    [Arguments("del\u007f", "del\\x7f")]
    [Arguments("plain text é 日本", "plain text é 日本")]
    public async Task ControlCharactersAreEscaped(string text, string expected)
    {
        await Assert.That(LogText.Value(text)).IsEqualTo(expected);
        await Assert.That(LogText.Escape(text)).IsEqualTo(expected);
    }

    [Test]
    public async Task TheLineAndParagraphSeparatorsAreEscaped()
    {
        // Built from code points: a formatter may rewrite the escapes of these two in the source
        string text = "sep" + (char)0x2028 + "and" + (char)0x2029;

        await Assert.That(LogText.Value(text)).IsEqualTo("sep\\u2028and\\u2029");
    }

    [Test]
    [Arguments(0x202E, "\\u202e")] // right-to-left override: reverses what follows on the line
    [Arguments(0x202A, "\\u202a")]
    [Arguments(0x2066, "\\u2066")] // the isolates
    [Arguments(0x2069, "\\u2069")]
    [Arguments(0x200B, "\\u200b")] // zero width space
    [Arguments(0x200F, "\\u200f")] // right-to-left mark
    [Arguments(0x061C, "\\u061c")] // Arabic letter mark
    [Arguments(0xFEFF, "\\ufeff")] // zero width no-break space
    [Arguments(0x00AD, "\\u00ad")] // soft hyphen, another invisible format character
    [Arguments(0xE0041, "\\U000e0041")] // a tag character, outside the basic plane
    public async Task InvisibleAndBidirectionalFormatCharactersAreEscaped(
        int codePoint,
        string expected
    )
    {
        // Issue OpenTransport.Quic-archive#10: these characters print nothing or reorder the rest of the line, so a peer could make a log line read as
        // something else. Built from code points: a formatter may rewrite them in the source.
        string text = "a" + char.ConvertFromUtf32(codePoint) + "b";

        await Assert.That(LogText.Value(text)).IsEqualTo("a" + expected + "b");
        await Assert.That(LogText.Escape(text)).IsEqualTo("a" + expected + "b");
    }

    [Test]
    public async Task ABackslashIsEscapedSoAnEscapeCannotBeForged()
    {
        // Issue OpenTransport.Quic-archive#10: a peer that sends the four characters \x1b printed exactly like an escaped ESC
        string forged = "a\\x1bb";
        string real = "a\u001bb";

        await Assert.That(LogText.Value(forged)).IsEqualTo("a\\\\x1bb");
        await Assert.That(LogText.Value(real)).IsEqualTo("a\\x1bb");
        await Assert.That(LogText.Value(forged)).IsNotEqualTo(LogText.Value(real));
    }

    [Test]
    public async Task AValueIsCutAndNothingIsPrintedForNull()
    {
        string printed = LogText.Value(new string('a', 10_000));

        await Assert.That(printed.Length).IsLessThanOrEqualTo(LogText.MaxValueLength + 16);
        await Assert.That(printed).EndsWith("...[cut]");
        await Assert
            .That(LogText.Value(new string('a', LogText.MaxValueLength)))
            .IsEqualTo(new string('a', LogText.MaxValueLength));
        await Assert.That(LogText.Value(null)).IsEqualTo("-");

        // An escape is never cut in two
        string escaped = LogText.Value(new string('\u001b', 1000));
        await Assert.That(escaped.Length).IsLessThanOrEqualTo(LogText.MaxValueLength + 16);
        await Assert
            .That(escaped.Replace("...[cut]", "", StringComparison.Ordinal).Length % 4)
            .IsEqualTo(0);
    }

    // ---- the command line ----

    private static KitArguments Parse(params string[] args)
    {
        return KitArguments.TryParse(args, out KitArguments? parsed, out string? error)
            ? parsed
            : throw new InvalidOperationException(error);
    }

    private static string Refused(params string[] args)
    {
        if (KitArguments.TryParse(args, out _, out string? error))
        {
            throw new InvalidOperationException("The arguments were accepted.");
        }

        return error!;
    }

    [Test]
    public async Task TheServerListensOnLoopbackUnlessTold()
    {
        KitArguments defaults = Parse("4433");
        KitArguments widened = Parse("4433", "--bind", "0.0.0.0");
        KitArguments lan = Parse("4433", "--bind", "192.168.1.20", "--san", "192.168.1.20");

        await Assert.That(defaults.Bind).IsEqualTo(IPAddress.Loopback);
        await Assert.That(defaults.BindIsExposed).IsFalse();
        await Assert.That(widened.Bind).IsEqualTo(IPAddress.Any);
        await Assert.That(widened.BindIsExposed).IsTrue();
        await Assert.That(lan.BindIsExposed).IsTrue();
        await Assert.That(Parse("4433", "--bind", "::1").BindIsExposed).IsFalse();
    }

    [Test]
    public async Task TheDefaultDraftsAreTheLibraryDefaultAndTheLaterLinesAreOptIn()
    {
        await Assert
            .That(Parse("0").Drafts.SequenceEqual(new WebTransportListenerOptions().Drafts))
            .IsTrue();
        await Assert.That(Parse("0").Drafts).DoesNotContain(WebTransportDraft.Draft17);
        await Assert
            .That(Parse("0", "--drafts", "Draft17,draft02").Drafts)
            .IsEquivalentTo([WebTransportDraft.Draft17, WebTransportDraft.Draft02]);
    }

    [Test]
    [Arguments("3")] // a number is not a draft: Enum.TryParse would say Draft07
    [Arguments("99")]
    [Arguments("Draft07,Draft07")]
    [Arguments("Draft07,draft07")]
    [Arguments("Draft99")]
    [Arguments("Draft07,")]
    [Arguments("")]
    [Arguments(",")]
    public async Task InvalidDraftsAreRefusedWithAMessage(string drafts)
    {
        string error = Refused("4433", "--drafts", drafts);

        await Assert.That(error).IsNotEmpty();
    }

    [Test]
    public async Task OtherInvalidArgumentsAreRefused()
    {
        await Assert.That(Refused()).Contains("port");
        await Assert.That(Refused("x")).Contains("port");
        await Assert.That(Refused("70000")).Contains("port");
        await Assert.That(Refused("-1")).Contains("port");
        await Assert.That(Refused("4433", "--bind")).Contains("needs a value");
        await Assert.That(Refused("4433", "--bind", "not-an-address")).IsNotEmpty();
        await Assert.That(Refused("4433", "--nope", "1")).IsNotEmpty();
        await Assert
            .That(Refused("4433", "--drafts", "Draft07", "--drafts", "Draft13"))
            .IsNotEmpty();
        await Assert.That(Refused("4433", "--san", "")).IsNotEmpty();
    }
}
