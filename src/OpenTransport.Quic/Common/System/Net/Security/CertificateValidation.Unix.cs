// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32.SafeHandles;

namespace System.Net.Security
{
    internal static class CertificateValidation
    {
        private static readonly IdnMapping s_idnMapping = new IdnMapping();

#pragma warning disable IDE0060
        internal static SslPolicyErrors BuildChainAndVerifyProperties(X509Chain chain, X509Certificate2 remoteCertificate, bool checkCertName, bool isServer, string? hostName, Span<byte> certificateBuffer)
#pragma warning restore IDE0060
        {
            SslPolicyErrors errors = chain.Build(remoteCertificate) ?
                SslPolicyErrors.None :
                SslPolicyErrors.RemoteCertificateChainErrors;

            if (!checkCertName)
            {
                return errors;
            }

            if (string.IsNullOrEmpty(hostName))
            {
                return errors | SslPolicyErrors.RemoteCertificateNameMismatch;
            }

            bool match;

            if (IPAddress.TryParse(hostName, out _))
            {
                match = remoteCertificate.MatchesHostname(hostName);
            }
            else
            {
                string matchName = s_idnMapping.GetAscii(hostName);
                match = MatchesDnsName(remoteCertificate, matchName);
            }

            return match ?
                errors :
                errors | SslPolicyErrors.RemoteCertificateNameMismatch;
        }

        // LIFT+: upstream's Linux check (OpenSSL X509_check_host with X509_CHECK_FLAG_NO_PARTIAL_WILDCARDS) accepts a
        // wildcard only in front of at least two labels, so "*.com" matches nothing. X509Certificate2.MatchesHostname
        // accepts "*." in front of any name. A wildcard "*.R" matches a host exactly when R is the host without its first
        // label, so the match is refused when the wildcard (and not an exact name) produced it and that remainder has
        // fewer than two labels. This applies to the SAN dNSName entries and to the common name alike, because both go
        // through MatchesHostname. See docs/design/accepted-differences.md.
        private static bool MatchesDnsName(X509Certificate2 certificate, string name)
        {
            if (certificate.MatchesHostname(name, allowWildcards: false))
            {
                return true;
            }

            if (!certificate.MatchesHostname(name))
            {
                return false;
            }

            ReadOnlySpan<char> labels = name;
            int firstDot = labels.IndexOf('.');
            if (firstDot < 0)
            {
                return false;
            }

            ReadOnlySpan<char> remainder = labels.Slice(firstDot + 1);
            int remainderDot = remainder.IndexOf('.');
            return remainderDot >= 0 && remainderDot < remainder.Length - 1;
        }
    }
}
