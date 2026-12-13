// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// A hostile peer that starts QUIC handshakes and never finishes them (issue OpenTransport.Quic-archive#3). It records the ClientHello of a real QUIC
/// client once (sent to a socket that never answers), then starts one handshake per socket with it (a server tells
/// connections apart by the address and port of the peer): Initial packets of QUIC version 1 that carry the ClientHello
/// (RFC 9001 section 5). When the server asks for address validation with a Retry packet, the peer sends its Initial packets
/// again with the token, as any peer that owns its address can (RFC 9000 section 8.1.2), so the server holds the handshake.
/// After that the socket only reads, so the server waits for each handshake until its timeout, as it would for a silent peer on
/// the internet; a closed socket would answer with an ICMP port unreachable, which ends a handshake at once.
/// </summary>
internal sealed class SilentInitialPeer : IAsyncDisposable
{
    // Handshakes that wait for the first answer of the server: a burst of all of them would overflow the receive buffer of the
    // server's socket, and the datagrams the kernel drops are handshakes the server never sees
    internal const int Window = 32;

    // RFC 9000 section 14.1: a client pads its Initial datagrams to at least 1200 bytes
    private const int DatagramSize = 1200;
    private const int TagSize = 16;
    private const int PacketNumberSize = 4;

    // RFC 9002 section 6.2.2: the first probe timeout of a client, three times the initial RTT of 333 ms
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(1);

    // RFC 9001 section 5.2: the salt of the Initial secrets of QUIC version 1
    private static readonly byte[] s_initialSalt = Convert.FromHexString(
        "38762cf7f55934b34d179ae6a4c80cadccbb7f0a"
    );

    private readonly byte[] _clientHello;
    private readonly byte[] _source;
    private readonly IPEndPoint _target;
    private readonly bool _answerRetry;
    private readonly List<Socket> _sockets = [];
    private readonly List<Task> _handshakes = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _answeredSignal = new(0);
    private int _answered;
    private int _retries;

    private SilentInitialPeer(
        byte[] clientHello,
        byte[] source,
        IPEndPoint target,
        bool answerRetry
    )
    {
        _clientHello = clientHello;
        _source = source;
        _target = target;
        _answerRetry = answerRetry;
    }

    /// <summary>
    /// The number of handshakes the server has answered: with something other than a Retry (the ones it holds or refused), or,
    /// when the peer does not answer Retry packets, with its Retry.
    /// </summary>
    public int Answered => Volatile.Read(ref _answered);

    /// <summary>The number of Retry packets the server sent: its own defence against floods, which this peer answers.</summary>
    public int Retries => Volatile.Read(ref _retries);

    /// <summary>
    /// Records the ClientHello of a client, then starts <paramref name="count"/> handshakes to <paramref name="target"/> from
    /// sockets bound to <paramref name="source"/>, at most <see cref="Window"/> of them waiting for their first answer (in windows
    /// that each wait for <paramref name="settle"/> when it is given). With
    /// <paramref name="answerRetry"/> false the peer never echoes the token of a Retry: it receives the Retry and goes silent,
    /// the nearest a lab on one machine comes to a peer that spoofs its source address (a spoofer never receives the Retry; the
    /// server cannot tell the two apart, because in both it sends the Retry and gets nothing back).
    /// </summary>
    public static async Task<SilentInitialPeer> FloodAsync(
        IPEndPoint target,
        IPAddress source,
        int count,
        CancellationToken cancellationToken,
        bool answerRetry = true,
        (byte[] ClientHello, byte[] SourceId)? recorded = null,
        Func<CancellationToken, Task>? settle = null
    )
    {
        (byte[] clientHello, byte[] sourceId) =
            recorded ?? await RecordClientHelloAsync(source, cancellationToken);
        var peer = new SilentInitialPeer(clientHello, sourceId, target, answerRetry);
        try
        {
            for (int i = 0; i < count; i++)
            {
                while (i - peer.Answered >= Window)
                {
                    await peer._answeredSignal.WaitAsync(cancellationToken);
                }

                // The flood goes on in windows: when settle is given, the next window starts only when the server has answered
                // every handshake so far and settle (a wait on a state the server shows) has returned, so what the server holds
                // at any moment does not depend on how fast it runs
                if (settle is not null && i > 0 && i % Window == 0)
                {
                    await peer.WaitAnsweredAsync(cancellationToken);
                    await settle(cancellationToken);
                }

                var socket = new Socket(source.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
                peer._sockets.Add(socket);
                socket.Bind(new IPEndPoint(source, 0));
                peer._handshakes.Add(peer.HandshakeAsync(socket));
            }
        }
        catch
        {
            await peer.DisposeAsync();
            throw;
        }

        return peer;
    }

    /// <summary>Waits until the server has answered every handshake.</summary>
    public async Task WaitAnsweredAsync(CancellationToken cancellationToken)
    {
        while (Answered < _sockets.Count)
        {
            await _answeredSignal.WaitAsync(cancellationToken);
        }
    }

    // One handshake, as a client sends it until the server answers (RFC 9002 section 6.2: a client that has no answer sends its
    // Initial packets again after each probe timeout, because the server may have dropped them, as msquic does with Initial
    // packets beyond its rate of stateless operations): the ClientHello, again with the token of a Retry. Once the server has
    // answered, the socket only reads what the server sends and drops it.
    private async Task HandshakeAsync(Socket socket)
    {
        byte[] buffer = new byte[2048];
        byte[] destination = RandomNumberGenerator.GetBytes(8);
        byte[] token = [];
        long packetNumber = 0;
        try
        {
            packetNumber = await SendClientHelloAsync(socket, destination, token, packetNumber);
            Task<int> receive = socket.ReceiveAsync(buffer, SocketFlags.None, _stop.Token).AsTask();
            while (true)
            {
                if (await Task.WhenAny(receive, Task.Delay(ProbeTimeout, _stop.Token)) != receive)
                {
                    _stop.Token.ThrowIfCancellationRequested();
                    packetNumber = await SendClientHelloAsync(
                        socket,
                        destination,
                        token,
                        packetNumber
                    );
                    continue;
                }

                int length = await receive;
                if (IsRetry(buffer[0]))
                {
                    Interlocked.Increment(ref _retries);
                    if (!_answerRetry)
                    {
                        break;
                    }

                    (destination, token) = ReadRetry(buffer.AsSpan(0, length));
                    packetNumber = await SendClientHelloAsync(
                        socket,
                        destination,
                        token,
                        packetNumber
                    );
                    receive = socket.ReceiveAsync(buffer, SocketFlags.None, _stop.Token).AsTask();
                    continue;
                }

                break;
            }

            Interlocked.Increment(ref _answered);
            _answeredSignal.Release();
            while (true)
            {
                await socket.ReceiveAsync(buffer, SocketFlags.None, _stop.Token);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // The peer is disposed: its handshakes end with it
        }
    }

    // The ClientHello in CRYPTO frames, one Initial packet per datagram of exactly DatagramSize bytes, the rest PADDING; returns
    // the next packet number
    private async Task<long> SendClientHelloAsync(
        Socket socket,
        byte[] destination,
        byte[] token,
        long packetNumber
    )
    {
        int headerSize =
            1
            + 4
            + 1
            + destination.Length
            + 1
            + _source.Length
            + VarintSize(token.Length)
            + token.Length
            + 2
            + PacketNumberSize;
        int payloadSize = DatagramSize - headerSize - TagSize;
        // The CRYPTO frame: its type, and the offset and the length in two bytes each
        int chunk = payloadSize - 1 - 2 - 2;
        for (int offset = 0; offset < _clientHello.Length; offset += chunk)
        {
            int length = Math.Min(chunk, _clientHello.Length - offset);
            byte[] payload = new byte[payloadSize];
            payload[0] = 0x06;
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(1), (ushort)(0x4000 | offset));
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(3), (ushort)(0x4000 | length));
            _clientHello.AsSpan(offset, length).CopyTo(payload.AsSpan(5));
            byte[] datagram = ProtectInitial(destination, token, packetNumber++, payload);
            await socket.SendToAsync(datagram, SocketFlags.None, _target, _stop.Token);
        }

        return packetNumber;
    }

    private byte[] ProtectInitial(
        byte[] destination,
        byte[] token,
        long packetNumber,
        byte[] payload
    )
    {
        var header = new List<byte> { 0xc0 | (PacketNumberSize - 1), 0, 0, 0, 1 };
        header.Add((byte)destination.Length);
        header.AddRange(destination);
        header.Add((byte)_source.Length);
        header.AddRange(_source);
        WriteVarint(header, token.Length);
        header.AddRange(token);
        int length = PacketNumberSize + payload.Length + TagSize;
        header.Add((byte)(0x40 | (length >> 8)));
        header.Add((byte)length);
        int numberOffset = header.Count;
        for (int i = PacketNumberSize - 1; i >= 0; i--)
        {
            header.Add((byte)(packetNumber >> (8 * i)));
        }

        byte[] packet = new byte[header.Count + payload.Length + TagSize];
        header.CopyTo(packet);
        (byte[] key, byte[] iv, byte[] headerKey) = ClientInitialKeys(destination);
        using (var aead = new AesGcm(key, TagSize))
        {
            aead.Encrypt(
                Nonce(iv, packetNumber),
                payload,
                packet.AsSpan(header.Count, payload.Length),
                packet.AsSpan(packet.Length - TagSize),
                packet.AsSpan(0, header.Count)
            );
        }

        byte[] mask = HeaderMask(headerKey, packet.AsSpan(numberOffset + 4, 16));
        packet[0] ^= (byte)(mask[0] & 0x0f);
        for (int i = 0; i < PacketNumberSize; i++)
        {
            packet[numberOffset + i] ^= mask[1 + i];
        }

        return packet;
    }

    // RFC 9000 section 17.2.5: a long header packet of type 3
    private static bool IsRetry(byte first) => (first & 0xf0) == 0xf0;

    // The connection ID the server chose (the new destination) and the token; the integrity tag ends the packet
    private static (byte[] Destination, byte[] Token) ReadRetry(ReadOnlySpan<byte> packet)
    {
        int position = 5;
        position += 1 + packet[position];
        int sourceLength = packet[position++];
        byte[] destination = packet.Slice(position, sourceLength).ToArray();
        position += sourceLength;
        byte[] token = packet[position..^TagSize].ToArray();
        return (destination, token);
    }

    // A client connects to a socket that records its datagrams and never answers, until the CRYPTO frames of its Initial packets
    // hold the whole ClientHello (a TLS handshake message: type 1 byte, length 3 bytes); the source connection ID it used is
    // kept, because its transport parameters name it (RFC 9000 section 7.3)
    internal static async Task<(byte[] ClientHello, byte[] Source)> RecordClientHelloAsync(
        IPAddress source,
        CancellationToken cancellationToken
    )
    {
        using var recorder = new Socket(source.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        recorder.Bind(new IPEndPoint(source, 0));
        using var stopClient = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<QuicConnection> client = QuicConnection
            .ConnectAsync(
                new QuicClientConnectionOptions
                {
                    RemoteEndPoint = (IPEndPoint)recorder.LocalEndPoint!,
                    DefaultStreamErrorCode = 0,
                    DefaultCloseErrorCode = 0,
                    ClientAuthenticationOptions = new SslClientAuthenticationOptions
                    {
                        ApplicationProtocols = [SslApplicationProtocol.Http3],
                        TargetHost = LoopbackCertificate.LoopbackName,
                    },
                },
                stopClient.Token
            )
            .AsTask();
        var crypto = new SortedDictionary<long, byte[]>();
        byte[] sourceId = [];
        byte[]? clientHello = null;
        byte[] buffer = new byte[65536];
        while (clientHello is null)
        {
            int length = await recorder.ReceiveAsync(buffer, SocketFlags.None, cancellationToken);
            sourceId = ReadInitialPackets(buffer.AsSpan(0, length).ToArray(), crypto);
            clientHello = Assemble(crypto);
        }

        await stopClient.CancelAsync();
        try
        {
            await (await client).DisposeAsync();
        }
        catch (OperationCanceledException) when (stopClient.IsCancellationRequested)
        {
            // The client was stopped on purpose: it never had a server
        }

        return (clientHello, sourceId);
    }

    // The ClientHello when the CRYPTO data from offset 0 covers it without a gap, or null
    private static byte[]? Assemble(SortedDictionary<long, byte[]> crypto)
    {
        var stream = new List<byte>();
        foreach ((long offset, byte[] data) in crypto)
        {
            if (offset > stream.Count)
            {
                break;
            }

            stream.AddRange(data.AsSpan((int)(stream.Count - offset)));
        }

        if (stream.Count < 4)
        {
            return null;
        }

        int total = 4 + ((stream[1] << 16) | (stream[2] << 8) | stream[3]);
        return stream.Count >= total ? stream.GetRange(0, total).ToArray() : null;
    }

    // Removes the protection of each Initial packet of a client datagram and keeps the data of its CRYPTO frames by offset;
    // returns the source connection ID of the packets
    private static byte[] ReadInitialPackets(byte[] datagram, SortedDictionary<long, byte[]> crypto)
    {
        byte[] sourceId = [];
        int start = 0;
        while (start < datagram.Length)
        {
            byte first = datagram[start];
            // A long header Initial packet of version 1: form bit set, type 0
            if ((first & 0x80) == 0 || (first & 0x30) != 0)
            {
                break;
            }

            int position = start + 5;
            int destinationLength = datagram[position++];
            byte[] destination = datagram.AsSpan(position, destinationLength).ToArray();
            position += destinationLength;
            int sourceLength = datagram[position++];
            sourceId = datagram.AsSpan(position, sourceLength).ToArray();
            position += sourceLength;
            int tokenLength = checked((int)ReadVarint(datagram, ref position));
            position += tokenLength;
            int packetLength = checked((int)ReadVarint(datagram, ref position));
            int numberOffset = position - start;
            int end = position + packetLength;

            byte[] packet = datagram.AsSpan(start, end - start).ToArray();
            (byte[] key, byte[] iv, byte[] headerKey) = ClientInitialKeys(destination);
            byte[] mask = HeaderMask(headerKey, packet.AsSpan(numberOffset + 4, 16));
            packet[0] ^= (byte)(mask[0] & 0x0f);
            int numberLength = (packet[0] & 0x03) + 1;
            long packetNumber = 0;
            for (int i = 0; i < numberLength; i++)
            {
                packet[numberOffset + i] ^= mask[1 + i];
                packetNumber = (packetNumber << 8) | packet[numberOffset + i];
            }

            int payloadStart = numberOffset + numberLength;
            byte[] payload = new byte[packet.Length - payloadStart - TagSize];
            using (var aead = new AesGcm(key, TagSize))
            {
                aead.Decrypt(
                    Nonce(iv, packetNumber),
                    packet.AsSpan(payloadStart, payload.Length),
                    packet.AsSpan(packet.Length - TagSize),
                    payload,
                    packet.AsSpan(0, payloadStart)
                );
            }

            ReadCryptoFrames(payload, crypto);
            start = end;
        }

        return sourceId;
    }

    // The frames a client sends in its first Initial packets: PADDING, PING and CRYPTO (RFC 9000 section 17.2.2)
    private static void ReadCryptoFrames(byte[] payload, SortedDictionary<long, byte[]> crypto)
    {
        int position = 0;
        while (position < payload.Length)
        {
            long type = ReadVarint(payload, ref position);
            switch (type)
            {
                case 0x00:
                case 0x01:
                    break;
                case 0x06:
                    long offset = ReadVarint(payload, ref position);
                    int length = checked((int)ReadVarint(payload, ref position));
                    if (!crypto.TryGetValue(offset, out byte[]? known) || known.Length < length)
                    {
                        crypto[offset] = payload.AsSpan(position, length).ToArray();
                    }

                    position += length;
                    break;
                default:
                    throw new InvalidOperationException(
                        $"Unexpected frame type 0x{type:x} in a client Initial packet."
                    );
            }
        }
    }

    private static long ReadVarint(byte[] data, ref int position)
    {
        int length = 1 << (data[position] >> 6);
        long value = data[position] & 0x3f;
        for (int i = 1; i < length; i++)
        {
            value = (value << 8) | data[position + i];
        }

        position += length;
        return value;
    }

    private static int VarintSize(int value) => value < 64 ? 1 : 2;

    private static void WriteVarint(List<byte> destination, int value)
    {
        if (value < 64)
        {
            destination.Add((byte)value);
        }
        else
        {
            destination.Add((byte)(0x40 | (value >> 8)));
            destination.Add((byte)value);
        }
    }

    private static byte[] Nonce(byte[] iv, long packetNumber)
    {
        byte[] nonce = (byte[])iv.Clone();
        for (int i = 0; i < 8; i++)
        {
            nonce[nonce.Length - 1 - i] ^= (byte)(packetNumber >> (8 * i));
        }

        return nonce;
    }

    private static byte[] HeaderMask(byte[] headerKey, ReadOnlySpan<byte> sample)
    {
        using Aes aes = Aes.Create();
        aes.Key = headerKey;
        return aes.EncryptEcb(sample, PaddingMode.None);
    }

    private static (byte[] Key, byte[] Iv, byte[] HeaderKey) ClientInitialKeys(byte[] destination)
    {
        byte[] initial = HKDF.Extract(HashAlgorithmName.SHA256, destination, s_initialSalt);
        byte[] client = ExpandLabel(initial, "client in", 32);
        return (
            ExpandLabel(client, "quic key", 16),
            ExpandLabel(client, "quic iv", 12),
            ExpandLabel(client, "quic hp", 16)
        );
    }

    // RFC 8446 section 7.1: HKDF-Expand-Label with an empty context
    private static byte[] ExpandLabel(byte[] secret, string label, int length)
    {
        byte[] fullLabel = Encoding.ASCII.GetBytes("tls13 " + label);
        byte[] info = new byte[2 + 1 + fullLabel.Length + 1];
        BinaryPrimitives.WriteUInt16BigEndian(info, (ushort)length);
        info[2] = (byte)fullLabel.Length;
        fullLabel.CopyTo(info, 3);
        return HKDF.Expand(HashAlgorithmName.SHA256, secret, length, info);
    }

    public async ValueTask DisposeAsync()
    {
        // Every send and receive observes the token, so the handshakes end before their sockets are closed
        await _stop.CancelAsync();
        await Task.WhenAll(_handshakes);
        foreach (Socket socket in _sockets)
        {
            socket.Dispose();
        }

        _stop.Dispose();
        _answeredSignal.Dispose();
    }
}
