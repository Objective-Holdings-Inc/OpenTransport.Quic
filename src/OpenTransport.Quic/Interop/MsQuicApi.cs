using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace OpenTransport.Quic.Interop;

/// <summary>
/// The process-wide msquic API: the loaded library, its function table and the one registration
/// every object of this library is created under. It lives until the process ends.
/// </summary>
internal sealed unsafe class MsQuicApi
{
    private static readonly Lazy<MsQuicApi> s_instance = new(Open);

    private MsQuicApi(QuicApiTable* table, Version version)
    {
        Table = table;
        Version = version;
    }

    /// <summary>The single instance. Throws <see cref="PlatformNotSupportedException"/> when msquic cannot be loaded.</summary>
    internal static MsQuicApi Instance => s_instance.Value;

    /// <summary>The function table.</summary>
    internal QuicApiTable* Table { get; }

    /// <summary>The msquic library version, for example 2.6.4.</summary>
    internal Version Version { get; }

    /// <summary>The shared registration handle.</summary>
    internal nint Registration { get; private set; }

    /// <summary>Number of connection handles msquic reports as currently allocated, process wide.</summary>
    internal static ulong ActiveConnectionCount =>
        ReadPerfCounter(MsQuicConstants.PERF_COUNTER_CONN_ACTIVE);

    /// <summary>Number of stream handles msquic reports as currently allocated, process wide.</summary>
    internal static ulong ActiveStreamCount =>
        ReadPerfCounter(MsQuicConstants.PERF_COUNTER_STRM_ACTIVE);

    private static ulong ReadPerfCounter(int index)
    {
        QuicApiTable* table = Instance.Table;
        ulong* counters = stackalloc ulong[MsQuicConstants.PERF_COUNTER_MAX + 8];
        uint length = (MsQuicConstants.PERF_COUNTER_MAX + 8) * sizeof(ulong);
        ThrowIfFailed(
            table->GetParam(0, MsQuicConstants.PARAM_GLOBAL_PERF_COUNTERS, &length, counters),
            "GetParam(PERF_COUNTERS)"
        );
        return counters[index];
    }

    private static MsQuicApi Open()
    {
        nint library = LoadLibrary();
        var openVersion = (delegate* unmanaged[Cdecl]<uint, void**, int>)
            NativeLibrary.GetExport(library, "MsQuicOpenVersion");

        void* tablePointer = null;
        ThrowIfFailed(openVersion(MsQuicConstants.API_VERSION, &tablePointer), "MsQuicOpenVersion");
        var table = (QuicApiTable*)tablePointer;

        uint* versionParts = stackalloc uint[4];
        uint length = 4 * sizeof(uint);
        ThrowIfFailed(
            table->GetParam(0, MsQuicConstants.PARAM_GLOBAL_LIBRARY_VERSION, &length, versionParts),
            "GetParam(LIBRARY_VERSION)"
        );
        var api = new MsQuicApi(
            table,
            new Version(
                (int)versionParts[0],
                (int)versionParts[1],
                (int)versionParts[2],
                (int)versionParts[3]
            )
        );

        ReadOnlySpan<byte> appName = "OpenTransport.Quic\0"u8;
        fixed (byte* appNamePointer = appName)
        {
            var config = new QuicRegistrationConfig
            {
                AppName = appNamePointer,
                ExecutionProfile = 0,
            };
            nint registration;
            ThrowIfFailed(table->RegistrationOpen(&config, &registration), "RegistrationOpen");
            api.Registration = registration;
        }

        return api;
    }

    private static nint LoadLibrary()
    {
        string[] names =
            OperatingSystem.IsWindows() ? ["msquic.dll"]
            : OperatingSystem.IsMacOS() ? ["libmsquic.2.dylib", "libmsquic.dylib"]
            : ["libmsquic.so.2", "libmsquic.so"];
        foreach (string name in names)
        {
            if (NativeLibrary.TryLoad(name, out nint handle))
            {
                return handle;
            }
        }

        throw new PlatformNotSupportedException(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Unable to load msquic (tried {string.Join(", ", names)})."
            )
        );
    }

    /// <summary>Throws a <see cref="QuicException"/> for a failed msquic status.</summary>
    internal static void ThrowIfFailed(int status, string operation)
    {
        if (MsQuicStatus.Failed(status))
        {
            throw QuicStatusMapper.CreateException(status, operation);
        }
    }

    /// <summary>Converts an <see cref="IPEndPoint"/> to a native address.</summary>
    internal static QuicAddr ToQuicAddr(IPEndPoint endPoint)
    {
        QuicAddr address = default;
        Span<byte> bytes = MemoryMarshal.AsBytes(new Span<QuicAddr>(ref address));
        bool isIPv4 = endPoint.AddressFamily == AddressFamily.InterNetwork;
        BitConverter.TryWriteBytes(
            bytes,
            (ushort)(
                isIPv4 ? MsQuicConstants.ADDRESS_FAMILY_INET : MsQuicConstants.ADDRESS_FAMILY_INET6
            )
        );
        // sin_port and sin6_port are in network byte order at offset 2.
        bytes[2] = (byte)(endPoint.Port >> 8);
        bytes[3] = (byte)endPoint.Port;
        if (isIPv4)
        {
            endPoint.Address.TryWriteBytes(bytes[4..], out _);
        }
        else
        {
            endPoint.Address.TryWriteBytes(bytes[8..], out _);
            BitConverter.TryWriteBytes(bytes[24..], (uint)endPoint.Address.ScopeId);
        }

        return address;
    }

    /// <summary>Converts a native address to an <see cref="IPEndPoint"/>.</summary>
    internal static IPEndPoint ToIPEndPoint(QuicAddr* address)
    {
        ReadOnlySpan<byte> bytes = new(address, QuicAddr.SIZE);
        int port = (bytes[2] << 8) | bytes[3];
        return BitConverter.ToUInt16(bytes) == MsQuicConstants.ADDRESS_FAMILY_INET
            ? new IPEndPoint(new IPAddress(bytes.Slice(4, 4)), port)
            : new IPEndPoint(
                new IPAddress(bytes.Slice(8, 16), BitConverter.ToUInt32(bytes[24..])),
                port
            );
    }
}
