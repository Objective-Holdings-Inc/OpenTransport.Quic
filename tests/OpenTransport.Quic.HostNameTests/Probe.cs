// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Net;
using System.Net.Security;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Baseline = System.Net.Quic;
using Ours = OpenTransport.Quic;

[assembly: SupportedOSPlatform("windows")]
[assembly: SupportedOSPlatform("linux")]
[assembly: SupportedOSPlatform("macos")]

namespace OpenTransport.Quic.HostNameTests;

/// <summary>What one library did with one case.</summary>
/// <param name="PolicyErrors">The errors the validation callback was given, or <see langword="null"/> when it never ran.</param>
/// <param name="Handshake">"connected", or the type of the exception the connect threw.</param>
internal sealed record ProbeResult(SslPolicyErrors? PolicyErrors, string Handshake)
{
    /// <summary>True when the library reported the name as not matching.</summary>
    internal bool NameMismatch =>
        PolicyErrors?.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) ?? false;

    public override string ToString() =>
        $"{Handshake}, errors: {(PolicyErrors is { } errors ? errors.ToString() : "callback not called")}";
}

/// <summary>
/// Connects over loopback to a server presenting the case's certificate. The callback accepts exactly that
/// certificate (pinned by SHA-256 thumbprint, validation stays on) and records the policy errors the library computed,
/// among them the host-name verdict.
/// </summary>
internal static class Probe
{
    private static readonly System.Net.Security.SslApplicationProtocol s_alpn = new(
        "ot-quic-hostname"
    );

    internal static X509Certificate2 CreateCertificate(HostNameCase hostNameCase)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(
            $"CN={hostNameCase.SubjectCommonName}",
            key,
            HashAlgorithmName.SHA256
        );
        if (hostNameCase.DnsNames.Count + hostNameCase.IpAddresses.Count > 0)
        {
            var names = new SubjectAlternativeNameBuilder();
            foreach (string dnsName in hostNameCase.DnsNames)
            {
                names.AddDnsName(dnsName);
            }
            foreach (string ipAddress in hostNameCase.IpAddresses)
            {
                names.AddIpAddress(IPAddress.Parse(ipAddress));
            }
            request.CertificateExtensions.Add(names.Build());
        }
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true)
        );
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], true)
        );

        using X509Certificate2 created = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow.AddDays(1)
        );
        return X509CertificateLoader.LoadPkcs12(
            created.Export(X509ContentType.Pkcs12),
            null,
            X509KeyStorageFlags.Exportable
        );
    }

    internal static async Task<ProbeResult> RunOursAsync(
        X509Certificate2 certificate,
        string targetHost,
        CancellationToken cancellationToken
    )
    {
        await using Ours.QuicListener listener = await Ours.QuicListener.ListenAsync(
            new Ours.QuicListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ApplicationProtocols = [s_alpn],
                ConnectionOptionsCallback = (_, _, _) =>
                    ValueTask.FromResult(
                        new Ours.QuicServerConnectionOptions
                        {
                            DefaultStreamErrorCode = 0,
                            DefaultCloseErrorCode = 0,
                            ServerAuthenticationOptions = ServerOptions(certificate),
                        }
                    ),
            },
            cancellationToken
        );

        Task<Ours.QuicConnection> accept = listener
            .AcceptConnectionAsync(cancellationToken)
            .AsTask();
        SslPolicyErrors? seen = null;
        try
        {
            await using Ours.QuicConnection client = await Ours.QuicConnection.ConnectAsync(
                new Ours.QuicClientConnectionOptions
                {
                    DefaultStreamErrorCode = 0,
                    DefaultCloseErrorCode = 0,
                    RemoteEndPoint = listener.LocalEndPoint,
                    ClientAuthenticationOptions = ClientOptions(
                        certificate,
                        targetHost,
                        errors => seen = errors
                    ),
                },
                cancellationToken
            );
            await using Ours.QuicConnection server = await accept;
            return new ProbeResult(seen, "connected");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ProbeResult(seen, ex.GetType().Name);
        }
        finally
        {
            await ObserveAsync(accept);
        }
    }

    internal static async Task<ProbeResult> RunBaselineAsync(
        X509Certificate2 certificate,
        string targetHost,
        CancellationToken cancellationToken
    )
    {
        await using Baseline.QuicListener listener = await Baseline.QuicListener.ListenAsync(
            new Baseline.QuicListenerOptions
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ApplicationProtocols = [s_alpn],
                ConnectionOptionsCallback = (_, _, _) =>
                    ValueTask.FromResult(
                        new Baseline.QuicServerConnectionOptions
                        {
                            DefaultStreamErrorCode = 0,
                            DefaultCloseErrorCode = 0,
                            ServerAuthenticationOptions = ServerOptions(certificate),
                        }
                    ),
            },
            cancellationToken
        );

        Task<Baseline.QuicConnection> accept = listener
            .AcceptConnectionAsync(cancellationToken)
            .AsTask();
        SslPolicyErrors? seen = null;
        try
        {
            await using Baseline.QuicConnection client = await Baseline.QuicConnection.ConnectAsync(
                new Baseline.QuicClientConnectionOptions
                {
                    DefaultStreamErrorCode = 0,
                    DefaultCloseErrorCode = 0,
                    RemoteEndPoint = listener.LocalEndPoint,
                    ClientAuthenticationOptions = ClientOptions(
                        certificate,
                        targetHost,
                        errors => seen = errors
                    ),
                },
                cancellationToken
            );
            await using Baseline.QuicConnection server = await accept;
            return new ProbeResult(seen, "connected");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ProbeResult(seen, ex.GetType().Name);
        }
        finally
        {
            await ObserveAsync(accept);
        }
    }

    private static SslServerAuthenticationOptions ServerOptions(X509Certificate2 certificate) =>
        new() { ApplicationProtocols = [s_alpn], ServerCertificate = certificate };

    private static SslClientAuthenticationOptions ClientOptions(
        X509Certificate2 certificate,
        string targetHost,
        Action<SslPolicyErrors> record
    )
    {
        byte[] pinned = SHA256.HashData(certificate.RawData);
        return new SslClientAuthenticationOptions
        {
            ApplicationProtocols = [s_alpn],
            TargetHost = targetHost,
            RemoteCertificateValidationCallback = (_, presented, _, errors) =>
            {
                record(errors);
                return presented is not null
                    && CryptographicOperations.FixedTimeEquals(
                        SHA256.HashData(presented.GetRawCertData()),
                        pinned
                    );
            },
        };
    }

    /// <summary>The server side of a failed handshake faults the accept task; the probe only needs it finished.</summary>
    private static async Task ObserveAsync<T>(Task<T> accept)
        where T : IAsyncDisposable
    {
        try
        {
            await using T accepted = await accept;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The client ended the handshake; the client's result already says why.
        }
    }
}
