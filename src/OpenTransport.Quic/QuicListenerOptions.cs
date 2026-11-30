using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Security;

namespace OpenTransport.Quic;

/// <summary>Options for <see cref="QuicListener"/>. Members mirror System.Net.Quic.</summary>
public sealed class QuicListenerOptions
{
    /// <summary>The address to listen on; port 0 picks a free port.</summary>
    public IPEndPoint ListenEndPoint { get; set; } = null!;

    /// <summary>The ALPN protocols accepted.</summary>
    [SuppressMessage(
        "Design",
        "CA1002:Do not expose generic lists",
        Justification = "Surface parity with System.Net.Quic (design lock D1)."
    )]
    [SuppressMessage(
        "Usage",
        "CA2227:Collection properties should be read only",
        Justification = "Surface parity with System.Net.Quic (design lock D1)."
    )]
    public List<SslApplicationProtocol> ApplicationProtocols { get; set; } = null!;

    /// <summary>The number of connections that may wait to be accepted.</summary>
    public int ListenBacklog { get; set; }

    /// <summary>Returns the options of each inbound connection.</summary>
    public Func<
        QuicConnection,
        SslClientHelloInfo,
        CancellationToken,
        ValueTask<QuicServerConnectionOptions>
    > ConnectionOptionsCallback { get; set; } = null!;

    internal void Validate(string argumentName)
    {
        ArgumentNullException.ThrowIfNull(ListenEndPoint, argumentName);
        ArgumentNullException.ThrowIfNull(ConnectionOptionsCallback, argumentName);
        if (ApplicationProtocols is null || ApplicationProtocols.Count == 0)
        {
            throw new ArgumentNullException(
                argumentName,
                "ApplicationProtocols must not be empty."
            );
        }

        if (ListenBacklog == 0)
        {
            ListenBacklog = QuicDefaults.DEFAULT_LISTEN_BACKLOG;
        }
    }
}
