// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.

using System;
using System.Diagnostics.Tracing;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// Pins the trace text the stream layer writes when msquic raises PEER_RECEIVE_ABORTED for a stream: the stream
/// instance, then "Received event PEER_RECEIVE_ABORTED". The session tests of OpenTransport.NET count that text to know
/// when the server has processed a STOP_SENDING, so a change to this text must update them.
/// </summary>
public sealed class PeerReceiveAbortedTraceTests
{
    private const int TimeoutMs = 60_000;
    private const string SourceName = "Private.InternalDiagnostics.OpenTransport.Quic";
    private const string Marker = "Received event PEER_RECEIVE_ABORTED";

    [Test]
    [Timeout(TimeoutMs)]
    public async Task PeerReceiveAbortedIsTracedWithTheServerStreamInstance(
        CancellationToken cancellationToken
    )
    {
        using var trace = new AbortTrace();
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            false,
            false,
            cancellationToken
        );
        await using QuicStream clientStream = await pair.Client.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );
        await clientStream.WriteAsync(new byte[] { 1 }, completeWrites: false, cancellationToken);
        await using QuicStream serverStream = await pair.Server.AcceptInboundStreamAsync(
            cancellationToken
        );

        // The server's send side is open, so the client's STOP_SENDING is processed by that stream.
        trace.Watch(serverStream.ToString());
        clientStream.Abort(QuicAbortDirection.Read, 0x100);

        string text = await trace.Matched.Task.WaitAsync(cancellationToken);
        await Assert.That(text).StartsWith(serverStream.ToString());
        await Assert.That(text).Contains(Marker);
    }

    // Records the trace text of the stream instance under watch. Every other stream's events are ignored, so this test
    // does not depend on what other tests in the process raise.
    private sealed class AbortTrace : EventListener
    {
        private readonly object _gate = new();
        private string? _instance;

        internal AbortTrace()
        {
            Matched = new TaskCompletionSource<string>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
        }

        internal TaskCompletionSource<string> Matched { get; }

        internal void Watch(string instance)
        {
            lock (_gate)
            {
                _instance = instance;
            }
        }

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == SourceName)
            {
                EnableEvents(eventSource, EventLevel.Informational, EventKeywords.All);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (eventData.EventSource.Name != SourceName || eventData.Payload is null)
            {
                return;
            }

            foreach (object? item in eventData.Payload)
            {
                if (item is string text && IsWatchedAbort(text))
                {
                    Matched.TrySetResult(text);
                    return;
                }
            }
        }

        private bool IsWatchedAbort(string text)
        {
            lock (_gate)
            {
                return _instance is not null
                    && text.StartsWith(_instance, StringComparison.Ordinal)
                    && text.Contains(Marker, StringComparison.Ordinal);
            }
        }
    }
}
