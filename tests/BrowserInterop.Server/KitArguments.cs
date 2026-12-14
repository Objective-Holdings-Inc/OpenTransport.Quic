// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Net;

namespace OpenTransport.WebTransport.BrowserInterop;

/// <summary>The command line of <c>BrowserInterop.Server</c>, parsed strictly.</summary>
internal sealed record KitArguments(
    int Port,
    IPAddress Bind,
    IReadOnlyList<string> AlternativeNames,
    IReadOnlyList<WebTransportDraft> Drafts
)
{
    /// <summary>The server listens on a loopback address unless it is told to: anyone who can reach it can send it anything.</summary>
    internal bool BindIsExposed => !IPAddress.IsLoopback(Bind);

    /// <summary>
    /// The address a client connects to: the address the server is bound to, and for a wildcard bind the loopback address
    /// (the page runs on the machine of the server unless <c>--bind</c> and <c>--san</c> name another address).
    /// </summary>
    internal IPAddress ConnectHost =>
        Bind.Equals(IPAddress.Any) || Bind.Equals(IPAddress.IPv6Any) ? IPAddress.Loopback : Bind;

    internal static bool TryParse(
        string[] args,
        [NotNullWhen(true)] out KitArguments? arguments,
        [NotNullWhen(false)] out string? error
    )
    {
        arguments = null;
        error = null;
        if (
            args.Length == 0
            || !int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            || port is < 0 or > 65535
        )
        {
            error = "the first argument is the UDP port (0 picks a free one)";
            return false;
        }

        IPAddress bind = IPAddress.Loopback;
        List<string> names = [];
        IReadOnlyList<WebTransportDraft> drafts = new WebTransportListenerOptions().Drafts;
        bool draftsGiven = false;
        for (int i = 1; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length)
            {
                error = $"{args[i]} needs a value";
                return false;
            }

            switch (args[i])
            {
                case "--bind" when IPAddress.TryParse(args[i + 1], out IPAddress? address):
                    bind = address;
                    break;
                case "--san" when args[i + 1].Length > 0:
                    names.Add(args[i + 1]);
                    break;
                case "--drafts" when !draftsGiven:
                    draftsGiven = true;
                    if (
                        !TryParseDrafts(args[i + 1], out List<WebTransportDraft>? parsed, out error)
                    )
                    {
                        return false;
                    }

                    drafts = parsed;
                    break;
                default:
                    error = $"unknown, repeated or invalid argument {args[i]} {args[i + 1]}";
                    return false;
            }
        }

        arguments = new KitArguments(port, bind, names, drafts);
        return true;
    }

    // Names only (a number is never a draft: Enum.TryParse would read "3" as Draft07), each at most once
    private static bool TryParseDrafts(
        string text,
        [NotNullWhen(true)] out List<WebTransportDraft>? drafts,
        [NotNullWhen(false)] out string? error
    )
    {
        drafts = [];
        error = null;
        string[] names = Enum.GetNames<WebTransportDraft>();
        foreach (string name in text.Split(',', StringSplitOptions.TrimEntries))
        {
            string? known = names.FirstOrDefault(candidate =>
                string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase)
            );
            if (known is null)
            {
                error = $"{name} is not a draft line ({string.Join(", ", names)})";
                drafts = null;
                return false;
            }

            WebTransportDraft draft = Enum.Parse<WebTransportDraft>(known);
            if (drafts.Contains(draft))
            {
                error = $"{known} is listed more than once";
                drafts = null;
                return false;
            }

            drafts.Add(draft);
        }

        if (drafts.Count == 0)
        {
            error = "--drafts needs at least one draft line";
            drafts = null;
            return false;
        }

        return true;
    }
}
