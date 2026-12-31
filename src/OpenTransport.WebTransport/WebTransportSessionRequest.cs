// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/WebTransportSessionRequest.cs.
// See THIRD-PARTY-NOTICES.md.
using System.Globalization;
using System.Net;
using System.Security.Authentication;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;

namespace OpenTransport.WebTransport;

/// <summary>A WebTransport CONNECT request a <see cref="WebTransportListener"/> received: accept or reject it.</summary>
public sealed class WebTransportSessionRequest
{
    private readonly WebTransportSession _session;
    private readonly QuicStream _connectStream;
    private readonly bool _echoDraftHeader;
    private int _responded;
    private int _dequeued;

    internal WebTransportSessionRequest(
        WebTransportSession session,
        QuicStream connectStream,
        IReadOnlyList<KeyValuePair<string, string>> headers,
        string authority,
        string path,
        IReadOnlyList<string> protocols,
        IPEndPoint? remoteEndPoint,
        long pendingBytes,
        bool echoDraftHeader
    )
    {
        PendingBytes = pendingBytes;
        _echoDraftHeader = echoDraftHeader;
        _session = session;
        _connectStream = connectStream;
        Headers = headers;
        Authority = authority;
        Path = path;
        Protocols = protocols;
        RemoteEndPoint = remoteEndPoint;
    }

    // The size of the fields the request holds in the budget of its connection while it waits in the queue of the listener
    internal long PendingBytes { get; }

    // The application took the request out of the queue (or the listener dropped it): the connection gets its place and its
    // bytes back, once
    internal void OnDequeued()
    {
        if (Interlocked.Exchange(ref _dequeued, 1) == 0)
        {
            _session.Connection.ReleasePendingRequest(PendingBytes);
        }
    }

    /// <summary>Gets the <c>:authority</c> of the request: the host and the port.</summary>
    public string Authority { get; }

    /// <summary>Gets the <c>:path</c> of the request: the path and the query.</summary>
    public string Path { get; }

    /// <summary>Gets the headers of the request, without the pseudo-headers.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; }

    /// <summary>Gets the value of the <c>origin</c> header, if any.</summary>
    public string? Origin => Headers.FirstOrDefault(header => header.Key == "origin").Value;

    /// <summary>Gets the application protocols the client offers (<c>wt-available-protocols</c>).</summary>
    public IReadOnlyList<string> Protocols { get; }

    /// <summary>Gets the address of the client.</summary>
    public IPEndPoint? RemoteEndPoint { get; }

    /// <summary>Gets the draft line the client speaks, detected from its SETTINGS and its request (see <see cref="WebTransportDraft"/>).</summary>
    public WebTransportDraft Draft => _session.Draft;

    /// <summary>Accepts the session with a 200 response.</summary>
    /// <param name="protocol">The application protocol picked from <see cref="Protocols"/>, sent in <c>wt-protocol</c>; <see cref="ArgumentException"/> when it is not one of them.</param>
    /// <param name="headers">Additional response headers.</param>
    /// <param name="cancellationToken">The token to cancel the operation.</param>
    public async ValueTask<WebTransportSession> AcceptAsync(
        string? protocol = null,
        IEnumerable<KeyValuePair<string, string>>? headers = null,
        CancellationToken cancellationToken = default
    )
    {
        // The protocol is one the client offered (draft-ietf-webtrans-http3, application protocol negotiation); a refused call
        // does not use up the answer
        if (protocol is not null && !Protocols.Contains(protocol, StringComparer.Ordinal))
            throw new ArgumentException(
                "The protocol is not one the client offered.",
                nameof(protocol)
            );

        // The response is built first: an invalid protocol throws while the request can still be answered
        var fields = new List<QPackField> { new(":status", "200") };

        // A client of the draft-02 line sent its request header and expects the draft header in the answer (matrix section 2, row 02)
        if (_echoDraftHeader)
        {
            fields.Add(
                new(
                    WebTransportDraftProfiles.ResponseHeaderName,
                    WebTransportDraftProfiles.ResponseHeaderValue
                )
            );
        }

        if (protocol is not null)
        {
            fields.Add(new("wt-protocol", StructuredFieldStrings.SerializeString(protocol)));
        }

        AddHeaders(fields, headers);
        if (Interlocked.Exchange(ref _responded, 1) == 1)
            throw new InvalidOperationException("The request was already answered.");

        try
        {
            await Http3Connection
                .WriteHeadersAsync(_connectStream, fields, completeWrites: false, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is QuicException or AuthenticationException)
        {
            _session.Terminate(
                closeInfo: null,
                new WebTransportException(
                    WebTransportError.SessionReset,
                    "The client abandoned the request.",
                    ex
                )
            );
            await _session.DisposeAsync().ConfigureAwait(false);
            throw new WebTransportException(
                WebTransportError.SessionReset,
                "The client abandoned the request.",
                ex
            );
        }

        _session.Start();
        return _session;
    }

    /// <summary>Rejects the session.</summary>
    /// <param name="statusCode">The HTTP status code, outside 200-299.</param>
    /// <param name="headers">Additional response headers.</param>
    /// <param name="cancellationToken">The token to cancel the operation.</param>
    public async ValueTask RejectAsync(
        int statusCode = 404,
        IEnumerable<KeyValuePair<string, string>>? headers = null,
        CancellationToken cancellationToken = default
    )
    {
        if (statusCode is < 200 or > 999 or (>= 200 and <= 299))
            throw new ArgumentOutOfRangeException(
                nameof(statusCode),
                statusCode,
                "The status code must be a final status outside 200-299."
            );

        // The response is built first: an invalid header throws while the request can still be answered
        var fields = new List<QPackField>
        {
            new(":status", statusCode.ToString(CultureInfo.InvariantCulture)),
        };
        AddHeaders(fields, headers);
        if (Interlocked.Exchange(ref _responded, 1) == 1)
            throw new InvalidOperationException("The request was already answered.");

        _session.Terminate(
            closeInfo: null,
            new WebTransportException(
                WebTransportError.SessionRejected,
                "The session was rejected."
            )
            {
                StatusCode = statusCode,
            }
        );
        try
        {
            // Bounded by CloseTimeout: a peer that gives no credit on the stream does not hold the listener's accept loop
            await _session
                .Connection.WriteRefusalAsync(_connectStream, fields, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is QuicException or AuthenticationException)
        {
            // The client is gone: the session was rejected all the same
            WebTransportDiagnostics.Dropped("reject-request");
        }

        await _session.DisposeAsync().ConfigureAwait(false);
    }

    private static void AddHeaders(
        List<QPackField> fields,
        IEnumerable<KeyValuePair<string, string>>? headers
    )
    {
        if (headers is null)
            return;

        foreach (var header in headers)
        {
            var name = Http3FieldValidation.LowercaseName(header.Key);
            Http3FieldValidation.ThrowIfInvalidOutgoing(name, header.Value, nameof(headers));
            fields.Add(new(name, header.Value));
        }
    }
}
