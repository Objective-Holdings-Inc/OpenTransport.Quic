// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Quic;
using static Microsoft.Quic.MsQuic;

namespace OpenTransport.Quic;

internal static class MsQuicHelpers
{
    internal static bool TryParse(this EndPoint endPoint, out string? host, out IPAddress? address, out int port)
    {
        if (endPoint is DnsEndPoint dnsEndPoint)
        {
            host = IPAddress.TryParse(dnsEndPoint.Host, out address) ? null : dnsEndPoint.Host;
            port = dnsEndPoint.Port;
            return true;
        }

        if (endPoint is IPEndPoint ipEndPoint)
        {
            host = null;
            address = ipEndPoint.Address;
            port = ipEndPoint.Port;
            return true;
        }

        host = default;
        address = default;
        port = default;
        return false;
    }

    // Templates only select the address family for IPEndPoint.Create; they are never modified.
    private static readonly IPEndPoint s_ipv4Template = new IPEndPoint(IPAddress.Any, 0);
    private static readonly IPEndPoint s_ipv6Template = new IPEndPoint(IPAddress.IPv6Any, 0);

    internal static unsafe IPEndPoint QuicAddrToIPEndPoint(QuicAddr* quicAddress, AddressFamily? addressFamilyOverride = null)
    {
        // MsQuic always uses storage size as if IPv6 was used. A SocketAddress has the platform's sockaddr layout,
        // the same layout MsQuic uses, so the bytes are copied as they are.
        SocketAddress socketAddress = new SocketAddress(addressFamilyOverride ?? AddressFamily.InterNetworkV6);
        Span<byte> buffer = socketAddress.Buffer.Span;
        ReadOnlySpan<byte> native = new ReadOnlySpan<byte>(quicAddress, buffer.Length);
        if (addressFamilyOverride is null)
        {
            native.CopyTo(buffer);
        }
        else
        {
            // The first two bytes hold the address family (and the length on BSD-derived systems): keep the ones
            // the constructor wrote for the override and take the port and the address from MsQuic.
            native.Slice(2).CopyTo(buffer.Slice(2));
        }

        IPEndPoint template = socketAddress.Family == AddressFamily.InterNetwork ? s_ipv4Template : s_ipv6Template;
        return (IPEndPoint)template.Create(socketAddress);
    }

    internal static QuicAddr ToQuicAddr(this IPEndPoint ipEndPoint)
    {
        QuicAddr result = default;
        Span<byte> rawAddress = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref result, 1));
        ipEndPoint.Serialize().Buffer.Span.CopyTo(rawAddress);
        return result;
    }

    internal static unsafe T GetMsQuicParameter<T>(MsQuicSafeHandle handle, uint parameter)
        where T : unmanaged
    {
        T value;
        GetMsQuicParameter(handle, parameter, (uint)sizeof(T), (byte*)&value);
        return value;
    }
    internal static unsafe void GetMsQuicParameter(MsQuicSafeHandle handle, uint parameter, uint length, byte* value)
    {
        int status = MsQuicApi.Api.GetParam(
            handle,
            parameter,
            &length,
            value);

        if (StatusFailed(status))
        {
            ThrowHelper.ThrowMsQuicException(status, $"GetParam({handle}, {parameter}) failed");
        }
    }

    internal static unsafe void SetMsQuicParameter<T>(MsQuicSafeHandle handle, uint parameter, T value)
        where T : unmanaged
    {
        SetMsQuicParameter(handle, parameter, (uint)sizeof(T), (byte*)&value);
    }
    internal static unsafe void SetMsQuicParameter(MsQuicSafeHandle handle, uint parameter, uint length, byte* value)
    {
        int status = MsQuicApi.Api.SetParam(
            handle,
            parameter,
            length,
            value);

        if (StatusFailed(status))
        {
            ThrowHelper.ThrowMsQuicException(status, $"SetParam({handle}, {parameter}) failed");
        }
    }
}
