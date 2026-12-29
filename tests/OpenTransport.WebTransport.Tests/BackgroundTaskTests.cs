// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.IO;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Findings F14, N10 and F19: every task nobody awaits observes and reports its exception, the failure of one handshake does
/// not end the accept loop of the listener, and no task exception is left unobserved (the test collects the ones that the
/// finalizer would report, after a forced garbage collection).
/// </summary>
[NotInParallel]
public sealed class BackgroundTaskTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    /// <summary>Collects the task exceptions that nobody observed while it is alive.</summary>
    internal sealed class UnobservedExceptions : IDisposable
    {
        private readonly object _lock = new();
        private readonly List<Exception> _exceptions = [];

        public UnobservedExceptions()
        {
            // What earlier tests left behind is reported now, not during this scenario
            CollectGarbage();
            TaskScheduler.UnobservedTaskException += OnUnobserved;
        }

        public IReadOnlyList<Exception> Collect()
        {
            CollectGarbage();
            lock (_lock)
            {
                return [.. _exceptions];
            }
        }

        public void Dispose() => TaskScheduler.UnobservedTaskException -= OnUnobserved;

        private void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            lock (_lock)
            {
                _exceptions.Add(e.Exception);
            }

            e.SetObserved();
        }

        private static void CollectGarbage()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AFailedHandshakeDoesNotEndTheAcceptLoopOfTheListener(
        CancellationToken cancellationToken
    )
    {
        // A client that refuses the certificate of the server fails its handshake on the server too, and the QUIC listener
        // hands that failure to AcceptConnectionAsync: the accept loop of the WebTransport listener used to end with it
        using UnobservedExceptions unobserved = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();

        await Assert
            .That(async () =>
                await RawHttp3Client.ConnectAsync(
                    server.Listener.LocalEndPoint,
                    new byte[32],
                    cancellationToken
                )
            )
            .Throws<System.Security.Authentication.AuthenticationException>();

        // The listener serves the next client
        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;

        await Assert.That(unobserved.Collect()).IsEmpty();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ABackgroundTaskThatThrowsClosesTheConnectionWithInternalErrorAndIsReported(
        CancellationToken cancellationToken
    )
    {
        // The callback of the connection throws what no peer input can make it throw: it is the unexpected exception of a
        // background task. It is counted, kept as the reason the connection closed, and answered with H3_INTERNAL_ERROR.
        using UnobservedExceptions unobserved = new();
        long counted = 0;
        using MeterListener meters = new();
        meters.InstrumentPublished = (instrument, listener) =>
        {
            if (
                instrument.Meter.Name == WebTransportDiagnostics.MeterName
                && instrument.Name == WebTransportDiagnostics.UnexpectedExceptionsName
            )
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meters.SetMeasurementEventCallback<long>(
            (_, measurement, _, _) => Interlocked.Add(ref counted, measurement)
        );
        meters.Start();

        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        await using RawHttp3Client raw = await RawHttp3Client.ConnectAsync(
            server.LocalEndPoint,
            server.CertificateThumbprint,
            cancellationToken
        );
        await using QuicConnection quic = await server.AcceptAsync(cancellationToken);
        Http3Limits limits = Http3Limits.Create(
            TimeProvider.System,
            Http3Limits.DefaultSettingsTimeout,
            Http3Limits.DefaultStreamPrefaceTimeout,
            Http3Limits.DefaultBufferedStreamTimeout,
            Http3Limits.DefaultCapsuleReadTimeout,
            Http3Limits.DefaultNoSessionTimeout,
            100,
            16,
            100,
            Http3Limits.DefaultMaxConnectionMemory,
            WebTransportDraftProfiles.All
        );
        await using Http3Connection connection = new(
            quic,
            limits,
            (_, _, _, _, _) => throw new InvalidOperationException("boom")
        );

        // A server connection answers the SETTINGS of the peer, so StartAsync returns once they arrived
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        await connection.StartAsync(cancellationToken);
        _ = await raw.SendRequestAsync(ListenerHardeningTests.ConnectFields(), cancellationToken);

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.InternalError);
        await Assert.That(connection.CloseException).IsNotNull();
        await Assert.That(connection.CloseException!.InnerException!.Message).IsEqualTo("boom");
        meters.RecordObservableInstruments();
        await Assert.That(Interlocked.Read(ref counted)).IsEqualTo(1);
        await Assert.That(unobserved.Collect()).IsEmpty();
    }

    [Test]
    public async Task TheEndOfAConnectionIsNotADefectOfTheLibrary()
    {
        // What the code that uses a connection does not count as an unexpected exception: a TLS alert of the peer included
        Exception[] ends =
        [
            new AuthenticationException("The remote party sent a TLS alert."),
            new OperationCanceledException(),
            new ObjectDisposedException("connection"),
            new QuicException(QuicError.ConnectionAborted, null, "The peer closed the connection."),
        ];
        foreach (Exception end in ends)
        {
            await Assert.That(Http3Connection.IsConnectionEnd(end)).IsTrue();
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AReadOfRefusalsThatFailsAndIsNotAwaitedIsNotLeftUnobserved(
        CancellationToken cancellationToken
    )
    {
        // Issue #29, RequestsThatPinMoreThanTheBudgetAreRefused: when the close of the connection is seen first, the read of the
        // refusals is not awaited, and it fails with the close. Here the client disposed the request stream (with its connection)
        // before the read starts, so the read fails at once (ObjectDisposedException, where the test of the refusal sees a
        // QuicException), and the caller drops the task: nothing is reported. That the read failed is asserted, so the test
        // cannot pass for the reason that there was nothing to report
        using UnobservedExceptions unobserved = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(server, cancellationToken);
        QuicStream request;
        try
        {
            await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
            request = await raw.SendRequestAsync(
                ListenerHardeningTests.ConnectFields(),
                cancellationToken
            );
        }
        finally
        {
            await raw.DisposeAsync();
        }

        bool readFailed = await ReadRefusalsAndDropAsync(request, cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);

        await Assert.That(readFailed).IsTrue();
        await Assert.That(unobserved.Collect()).IsEmpty();
    }

    // Starts the read of the refusals, waits for its end without observing its failure (IsFaulted does not read the
    // exception), and keeps no reference to the task
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<bool> ReadRefusalsAndDropAsync(
        QuicStream request,
        CancellationToken cancellationToken
    ) =>
        CapTests
            .ReadRefusalsAsync([request], expected: 1, cancellationToken)
            .ContinueWith(
                static completed => completed.IsFaulted,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );

    [Test]
    public async Task AnythingElseIsADefectOfTheLibrary()
    {
        Exception[] defects =
        [
            new InvalidOperationException(),
            new ArgumentException("argument"),
            new FormatException(),
            new EndOfStreamException(),
        ];
        foreach (Exception defect in defects)
        {
            await Assert.That(Http3Connection.IsConnectionEnd(defect)).IsFalse();
        }
    }
}
