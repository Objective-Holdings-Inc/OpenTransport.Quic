// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path tests/Meziantou.Framework.WebTransport.Tests/LoopbackWebTransport.cs.
// See THIRD-PARTY-NOTICES.md.
using System;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;

namespace OpenTransport.WebTransport.Tests;

// A WebTransport listener on the loopback interface, with a certificate the clients trust by its hash
internal sealed class LoopbackWebTransport : IAsyncDisposable
{
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private LoopbackWebTransport(WebTransportListener listener, X509Certificate2 certificate)
    {
        Listener = listener;
        Certificate = certificate;
    }

    public WebTransportListener Listener { get; }

    public X509Certificate2 Certificate { get; }

    public static async Task<LoopbackWebTransport> StartAsync(
        WebTransportListenerOptions? options = null,
        Func<
            Func<CancellationToken, ValueTask<QuicConnection>>,
            Func<CancellationToken, ValueTask<QuicConnection>>
        >? decorateAccept = null,
        IPAddress? listenAddress = null
    )
    {
        X509Certificate2 certificate = LoopbackCertificate.Create();
        options ??= new WebTransportListenerOptions();
        // The IPv4 loopback address unless a test needs another (IPv6Any serves IPv4 clients too, as mapped addresses)
        options.ListenEndPoint = new IPEndPoint(listenAddress ?? IPAddress.Loopback, 0);
        // A listener with a certificate selector takes no fixed certificate; the one made here is then only the default of the helper
        if (options.ServerCertificateSelector is null)
        {
            options.ServerCertificate = certificate;
        }

        WebTransportListener listener = await WebTransportListener.ListenAsync(
            options,
            decorateAccept,
            CancellationToken.None
        );
        return new LoopbackWebTransport(listener, certificate);
    }

    // The address, not "localhost": the listener binds the IPv4 loopback address unless the test passes another one, and a name may resolve to ::1 first
    public Uri GetUri(string path) =>
        new($"https://{IPAddress.Loopback}:{Listener.LocalEndPoint.Port}{path}");

    public WebTransportClientOptions CreateClientOptions()
    {
        WebTransportClientOptions options = new();
        options.ServerCertificateHashes.Add(SHA256.HashData(Certificate.RawData));
        return options;
    }

    public Task<(WebTransportSession Client, WebTransportSession Server)> ConnectAsync(
        CancellationToken cancellationToken = default
    ) => ConnectAsync(CreateClientOptions(), cancellationToken);

    public async Task<(WebTransportSession Client, WebTransportSession Server)> ConnectAsync(
        WebTransportClientOptions clientOptions,
        CancellationToken cancellationToken = default
    )
    {
        Task<WebTransportSession> connectTask = WebTransportSession
            .ConnectAsync(GetUri("/"), clientOptions, cancellationToken)
            .AsTask();
        WebTransportSessionRequest request = await Listener
            .AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(Timeout, cancellationToken);
        WebTransportSession server = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        WebTransportSession client = await connectTask.WaitAsync(Timeout, cancellationToken);
        return (client, server);
    }

    public async ValueTask DisposeAsync()
    {
        await Listener.DisposeAsync();
        Certificate.Dispose();
    }
}
