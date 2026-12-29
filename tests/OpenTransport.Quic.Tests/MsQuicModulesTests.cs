// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// An app that uses this library and the framework's <c>System.Net.Quic</c> (Kestrel, HttpClient with HTTP/3) loads msquic twice on Windows:
/// the packaged file by its full path and the shared framework's file by its own. This test starts one connection with each library in one
/// process and reports every msquic module the process holds, with path and file version, for the Windows lead
/// (docs/design/native-build-and-packaging.md § 2a, "Two msquic modules in one process"). On Linux both libraries use the same
/// system library, and the test only asserts that both work. It does not assert how many modules Windows holds: that is what the report is for.
/// </summary>
[NotInParallel]
[SupportedOSPlatform("windows")]
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("osx")]
public sealed class MsQuicModulesTests
{
    private static readonly SslApplicationProtocol s_alpn = new("ot-quic-modules");

    [Test]
    [Timeout(60_000)]
    public async Task FrameworkAndPackagedQuicWorkInOneProcess(CancellationToken cancellationToken)
    {
        if (!System.Net.Quic.QuicListener.IsSupported)
        {
            Skip.Test(
                "The framework's System.Net.Quic is not supported on this OS, so it loads no msquic of its own."
            );
        }

        using X509Certificate2 certificate = LoopbackCertificate.Create();
        byte[] thumbprint = LoopbackCertificate.Thumbprint(certificate);

        // The framework's library.
        await using System.Net.Quic.QuicListener frameworkListener =
            await System.Net.Quic.QuicListener.ListenAsync(
                new System.Net.Quic.QuicListenerOptions
                {
                    ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                    ApplicationProtocols = [s_alpn],
                    ConnectionOptionsCallback = (_, _, _) =>
                        ValueTask.FromResult(
                            new System.Net.Quic.QuicServerConnectionOptions
                            {
                                DefaultStreamErrorCode = 0,
                                DefaultCloseErrorCode = 0,
                                ServerAuthenticationOptions = new SslServerAuthenticationOptions
                                {
                                    ApplicationProtocols = [s_alpn],
                                    ServerCertificate = certificate,
                                },
                            }
                        ),
                },
                cancellationToken
            );
        ValueTask<System.Net.Quic.QuicConnection> frameworkAccept =
            frameworkListener.AcceptConnectionAsync(cancellationToken);
        await using System.Net.Quic.QuicConnection frameworkClient =
            await System.Net.Quic.QuicConnection.ConnectAsync(
                new System.Net.Quic.QuicClientConnectionOptions
                {
                    DefaultStreamErrorCode = 0,
                    DefaultCloseErrorCode = 0,
                    RemoteEndPoint = frameworkListener.LocalEndPoint,
                    ClientAuthenticationOptions = new SslClientAuthenticationOptions
                    {
                        ApplicationProtocols = [s_alpn],
                        TargetHost = LoopbackCertificate.LoopbackName,
                        RemoteCertificateValidationCallback = LoopbackCertificate.PinnedTo(
                            thumbprint
                        ),
                    },
                },
                cancellationToken
            );
        await using System.Net.Quic.QuicConnection frameworkServer = await frameworkAccept;

        // This library, with the framework's connection still open.
        await using LoopbackPair ours = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );
        ours.Client.SendDatagram([1, 2, 3]);
        byte[] buffer = new byte[16];
        await Assert
            .That(await ours.Server.ReceiveDatagramAsync(buffer, cancellationToken))
            .IsEqualTo(3);

        Console.WriteLine(
            $"MSQUIC-MODULES: this library loaded {MsQuicApi.LoadedLibraryPath ?? "(by name, system library)"}, version {MsQuicApi.Version}"
        );
        if (OperatingSystem.IsWindows())
        {
            using Process self = Process.GetCurrentProcess();
            string[] modules =
            [
                .. self
                    .Modules.Cast<ProcessModule>()
                    // The packaged file has a name of its own; the framework's is msquic.dll.
                    .Where(module =>
                        module.ModuleName.Equals("msquic.dll", StringComparison.OrdinalIgnoreCase)
                        || module.ModuleName.Equals(
                            MsQuicApi.WindowsLibraryName,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    .Select(module =>
                        $"{module.FileName} (file version {FileVersionInfo.GetVersionInfo(module.FileName).FileVersion})"
                    ),
            ];
            Console.WriteLine($"MSQUIC-MODULES: msquic modules in this process: {modules.Length}");
            foreach (string module in modules)
            {
                Console.WriteLine($"MSQUIC-MODULES:   {module}");
            }

            await Assert.That(modules.Length).IsGreaterThan(0);
            if (MsQuicApi.LoadedLibraryPath is not null)
            {
                await Assert
                    .That(
                        modules.Any(module =>
                            module.StartsWith(
                                MsQuicApi.LoadedLibraryPath,
                                StringComparison.OrdinalIgnoreCase
                            )
                        )
                    )
                    .IsTrue();
            }
        }
    }
}
