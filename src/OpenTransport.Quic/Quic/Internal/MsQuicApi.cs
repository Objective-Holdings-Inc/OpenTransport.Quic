// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.Net.Sockets;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Quic;
using static Microsoft.Quic.MsQuic;
using Microsoft.Win32;

namespace OpenTransport.Quic;

internal sealed unsafe partial class MsQuicApi
{
    private static readonly Version s_minWindowsVersion = new Version(10, 0, 20145, 1000);

    private static readonly Version s_minMsQuicVersion = new Version(2, 2, 2);

    // File names of the native library; the name shown for it in diagnostics is the part without extension.
    // The packaged Windows file has a name of its own: under msquic.dll the .NET SDK replaces it at publish with the shared framework's file
    // (docs/design/native-build-and-packaging.md section 3). The framework's copy keeps the name in Interop.Libraries.MsQuic.
    internal const string WindowsLibraryName = "opentransport-msquic.dll";
    private const string MacOSLibraryName = "libmsquic.dylib";
    private const string UnixLibraryName = "libmsquic.so";
    private const string DisplayName = "msquic";

    private static readonly delegate* unmanaged[Cdecl]<uint, QUIC_API_TABLE**, int> MsQuicOpenVersion;
    private static readonly delegate* unmanaged[Cdecl]<QUIC_API_TABLE*, void> MsQuicClose;

    public MsQuicSafeHandle Registration { get; }

    public QUIC_API_TABLE* ApiTable { get; }

    private MsQuicApi(QUIC_API_TABLE* apiTable)
    {
        ApiTable = apiTable;

        fixed (byte* pAppName = "OpenTransport.Quic"u8)
        {
            var cfg = new QUIC_REGISTRATION_CONFIG
            {
                AppName = (sbyte*)pAppName,
                ExecutionProfile = QUIC_EXECUTION_PROFILE.LOW_LATENCY
            };

            QUIC_HANDLE* handle;
            ThrowHelper.ThrowIfMsQuicError(ApiTable->RegistrationOpen(&cfg, &handle), "RegistrationOpen failed");

            Registration = new MsQuicSafeHandle(handle, apiTable->RegistrationClose, SafeHandleType.Registration);
        }
    }

    private static readonly Lazy<MsQuicApi> _api = new Lazy<MsQuicApi>(AllocateMsQuicApi);
    internal static MsQuicApi Api => _api.Value;

    internal static Version? Version { get; }

    internal static bool IsQuicSupported { get; }

    internal static string MsQuicLibraryVersion { get; } = "unknown";
    internal static string? NotSupportedReason { get; }

    // Workaround for https://github.com/microsoft/msquic/issues/4132
    internal static bool SupportsAsyncCertValidation => Version > new Version(2, 4);

    internal static bool UsesSChannelBackend { get; }

    internal static bool Tls13ServerMayBeDisabled { get; }
    internal static bool Tls13ClientMayBeDisabled { get; }

#pragma warning disable CA1810 // Initialize all static fields in 'MsQuicApi' when those fields are declared and remove the explicit static constructor
    static MsQuicApi()
    {
        bool loaded = false;
        IntPtr msQuicHandle = IntPtr.Zero;
        Version = default;

        // MsQuic is using DualMode sockets and that will fail even for IPv4 if AF_INET6 is not available.
        if (!Socket.OSSupportsIPv6)
        {
            NotSupportedReason = "OS does not support dual mode sockets.";
            if (NetEventSource.Log.IsEnabled())
            {
                NetEventSource.Info(null, NotSupportedReason);
            }
            return;
        }

        loaded = TryLoadMsQuic(out msQuicHandle);

        if (!loaded)
        {
            // MsQuic library not loaded
            NotSupportedReason = $"Unable to load MsQuic library version '{s_minMsQuicVersion.Major}'.";
            if (NetEventSource.Log.IsEnabled())
            {
                NetEventSource.Info(null, NotSupportedReason);
            }
            return;
        }

        MsQuicOpenVersion = (delegate* unmanaged[Cdecl]<uint, QUIC_API_TABLE**, int>)NativeLibrary.GetExport(msQuicHandle, nameof(MsQuicOpenVersion));
        MsQuicClose = (delegate* unmanaged[Cdecl]<QUIC_API_TABLE*, void>)NativeLibrary.GetExport(msQuicHandle, nameof(MsQuicClose));

        if (!TryOpenMsQuic(out QUIC_API_TABLE* apiTable, out int openStatus))
        {
            // Too low version of the library (likely pre-2.0)
            NotSupportedReason = $"MsQuicOpenVersion for version {s_minMsQuicVersion.Major} returned {openStatus} status code.";
            if (NetEventSource.Log.IsEnabled())
            {
                NetEventSource.Info(null, NotSupportedReason);
            }
            return;
        }

        try
        {
            // Check version
            uint paramSize;
            int status;

            paramSize = 4 * sizeof(uint);
            uint* libVersion = stackalloc uint[4];
            status = apiTable->GetParam(null, QUIC_PARAM_GLOBAL_LIBRARY_VERSION, &paramSize, libVersion);
            if (StatusFailed(status))
            {
                if (NetEventSource.Log.IsEnabled())
                {
                    NetEventSource.Error(null, $"Cannot retrieve {nameof(QUIC_PARAM_GLOBAL_LIBRARY_VERSION)} from MsQuic library: '{status}'.");
                }
                return;
            }
            Version = new Version((int)libVersion[0], (int)libVersion[1], (int)libVersion[2], (int)libVersion[3]);

            paramSize = 64 * sizeof(byte);
            byte* libGitHash = stackalloc byte[64];
            status = apiTable->GetParam(null, QUIC_PARAM_GLOBAL_LIBRARY_GIT_HASH, &paramSize, libGitHash);
            if (StatusFailed(status))
            {
                if (NetEventSource.Log.IsEnabled())
                {
                    NetEventSource.Error(null, $"Cannot retrieve {nameof(QUIC_PARAM_GLOBAL_LIBRARY_GIT_HASH)} from MsQuic library: '{status}'.");
                }
                return;
            }
            string? gitHash = Utf8StringMarshaller.ConvertToManaged(libGitHash);

            MsQuicLibraryVersion = $"{DisplayName} {Version} ({gitHash})";

            if (Version < s_minMsQuicVersion)
            {
                NotSupportedReason = $"Incompatible MsQuic library version '{Version}', expecting higher than '{s_minMsQuicVersion}'.";
                if (NetEventSource.Log.IsEnabled())
                {
                    NetEventSource.Info(null, NotSupportedReason);
                }
                return;
            }

            if (NetEventSource.Log.IsEnabled())
            {
                NetEventSource.Info(null, $"Loaded MsQuic library '{MsQuicLibraryVersion}' from '{LoadedLibraryPath ?? "the system library path"}'.");
            }

            // Assume SChannel is being used on windows and query for the actual provider from the library if querying is supported
            QUIC_TLS_PROVIDER provider = OperatingSystem.IsWindows() ? QUIC_TLS_PROVIDER.SCHANNEL : QUIC_TLS_PROVIDER.OPENSSL;
            paramSize = sizeof(QUIC_TLS_PROVIDER);
            apiTable->GetParam(null, QUIC_PARAM_GLOBAL_TLS_PROVIDER, &paramSize, &provider);
            UsesSChannelBackend = provider == QUIC_TLS_PROVIDER.SCHANNEL;

            if (UsesSChannelBackend)
            {
                // Implies windows platform, check TLS1.3 availability
                if (!IsWindowsVersionSupported())
                {
                    NotSupportedReason = $"Current Windows version ({Environment.OSVersion}) is not supported by QUIC. Minimal supported version is {s_minWindowsVersion}.";
                    if (NetEventSource.Log.IsEnabled())
                    {
                        NetEventSource.Info(null, NotSupportedReason);
                    }
                    return;
                }

                Tls13ServerMayBeDisabled = IsTls13Disabled(isServer: true);
                Tls13ClientMayBeDisabled = IsTls13Disabled(isServer: false);
            }

            IsQuicSupported = true;
        }
        finally
        {
            // Gracefully close the API table to free resources. The API table will be allocated lazily again if needed
            MsQuicClose(apiTable);
        }
    }
#pragma warning restore CA1810

    // One assembly serves every OS, so the library is located per OS here (upstream picks the name per target framework).
    // Everything goes through NativeLibrary and the function pointers below: no DllImport, no reflection.
    private static bool TryLoadMsQuic(out IntPtr handle)
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            // Windows and macOS load the library that OpenTransport.Quic.Native packs, by the absolute path of the file (MsQuicApi.PackagedLibrary.cs).
            return TryLoadPackagedMsQuic(out handle);
        }

        // Other Unix systems rely on the msquic package being installed and may include the version in its name.
        return NativeLibrary.TryLoad($"{UnixLibraryName}.{s_minMsQuicVersion.Major}", typeof(MsQuicApi).Assembly, null, out handle) ||
               NativeLibrary.TryLoad(UnixLibraryName, typeof(MsQuicApi).Assembly, null, out handle);
    }

    private static MsQuicApi AllocateMsQuicApi()
    {
        Debug.Assert(IsQuicSupported);

        if (!TryOpenMsQuic(out QUIC_API_TABLE* apiTable, out int openStatus))
        {
            throw ThrowHelper.GetExceptionForMsQuicStatus(openStatus);
        }

        if (LocalAppContextSwitches.AlwaysRetry)
        {
            // msquic answers a new connection with a Retry packet while the memory held by handshakes exceeds this limit (in 1/65535 of
            // the host's memory); 0 makes it every connection. The setting is global to the msquic module of the process, so it holds
            // for every user of the module: every listener of this library, and System.Net.Quic (a Kestrel HTTP/3 listener) where it
            // loads the same libmsquic. The switch is on by default; set OpenTransport.Quic.AlwaysRetry to false to leave msquic's own limit.
            ushort retryMemoryLimit = 0;
            int status = apiTable->SetParam(null, QUIC_PARAM_GLOBAL_RETRY_MEMORY_PERCENT, sizeof(ushort), &retryMemoryLimit);
            if (StatusFailed(status))
            {
                MsQuicClose(apiTable);
                throw ThrowHelper.GetExceptionForMsQuicStatus(status, message: "SetParam(QUIC_PARAM_GLOBAL_RETRY_MEMORY_PERCENT) failed");
            }
        }

        return new MsQuicApi(apiTable);
    }

    /// <summary>
    /// OpenTransport: true when msquic answers every connection with a Retry packet right now: the switch is on (the default) and the
    /// retry memory limit of msquic still reads 0 (another user of the msquic module can set it again). A listener that relies on the
    /// Retry (the per-address cap of the WebTransport layer counts only addresses that echoed a token) refuses to start otherwise.
    /// </summary>
    internal static bool EveryConnectionIsRetried() => LocalAppContextSwitches.AlwaysRetry && ReadRetryMemoryLimit() == 0;

    private static ushort ReadRetryMemoryLimit()
    {
        ushort retryMemoryLimit = 0;
        uint size = sizeof(ushort);
        int status = Api.ApiTable->GetParam(null, QUIC_PARAM_GLOBAL_RETRY_MEMORY_PERCENT, &size, &retryMemoryLimit);
        if (StatusFailed(status))
        {
            throw ThrowHelper.GetExceptionForMsQuicStatus(status, message: "GetParam(QUIC_PARAM_GLOBAL_RETRY_MEMORY_PERCENT) failed");
        }

        return retryMemoryLimit;
    }

    private static bool TryOpenMsQuic(out QUIC_API_TABLE* apiTable, out int openStatus)
    {
        Debug.Assert(MsQuicOpenVersion != null);

        QUIC_API_TABLE* table = null;
        openStatus = MsQuicOpenVersion((uint)s_minMsQuicVersion.Major, &table);
        if (StatusFailed(openStatus))
        {
            apiTable = null;
            return false;
        }

        apiTable = table;
        return true;
    }

    private static bool IsWindowsVersionSupported() => OperatingSystem.IsWindowsVersionAtLeast(s_minWindowsVersion.Major,
        s_minWindowsVersion.Minor, s_minWindowsVersion.Build, s_minWindowsVersion.Revision);

    private static bool IsTls13Disabled(bool isServer)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        string SChannelTls13RegistryKey = isServer
            ? @"SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols\TLS 1.3\Server"
            : @"SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols\TLS 1.3\Client";

        using var regKey = Registry.LocalMachine.OpenSubKey(SChannelTls13RegistryKey);

        if (regKey is null)
        {
            return false;
        }

        if (regKey.GetValue("Enabled") is int enabled && enabled == 0)
        {
            return true;
        }

        if (regKey.GetValue("DisabledByDefault") is int disabled && disabled == 1)
        {
            return true;
        }

        return false;
    }

    private static bool ShouldUseAppLocalMsQuic() => LocalAppContextSwitches.AppLocalMsQuic;
}
