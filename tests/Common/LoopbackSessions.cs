using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using OpenTransport.WebTransport;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// Opens sessions to a listener and accepts them, for the loopback helpers. Unlike with QUIC, the connect cannot go first: it
/// completes only once the server answered its request. So an accept runs beside it, is withdrawn when the connect fails, and
/// hands its session to a queue rather than to its own caller, as a connect that later fails may have taken the request of
/// another one.
/// </summary>
internal sealed class LoopbackSessions(WebTransportListener listener)
{
    private readonly Channel<WebTransportSession> _accepted =
        Channel.CreateUnbounded<WebTransportSession>();

    /// <summary>
    /// The two ends of one session. A failed connect is thrown as soon as it fails; <paramref name="patience"/> bounds each
    /// wait.
    /// </summary>
    public async Task<(WebTransportSession Client, WebTransportSession Server)> ConnectAsync(
        Uri uri,
        WebTransportClientOptions options,
        TimeSpan patience,
        CancellationToken cancellationToken
    )
    {
        using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(uri, options, cancellationToken)
            .AsTask();
        Task accepting = AcceptOneAsync(withdrawn.Token, cancellationToken);
        Task first = await Task.WhenAny(connecting, accepting)
            .WaitAsync(patience, cancellationToken);
        if (first == accepting)
        {
            await accepting;
        }
        else if (!connecting.IsCompletedSuccessfully)
        {
            await withdrawn.CancelAsync();
        }

        WebTransportSession client = await connecting.WaitAsync(patience, cancellationToken);
        WebTransportSession server = await _accepted
            .Reader.ReadAsync(cancellationToken)
            .AsTask()
            .WaitAsync(patience, cancellationToken);
        return (client, server);
    }

    private async Task AcceptOneAsync(
        CancellationToken withdrawn,
        CancellationToken cancellationToken
    )
    {
        WebTransportSessionRequest request = await listener.AcceptAsync(withdrawn);
        WebTransportSession server = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await _accepted.Writer.WriteAsync(server, cancellationToken);
    }
}
