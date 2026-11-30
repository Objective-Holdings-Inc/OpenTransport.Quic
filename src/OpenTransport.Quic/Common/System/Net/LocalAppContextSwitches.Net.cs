// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.CompilerServices;

namespace System
{
    internal static partial class LocalAppContextSwitches
    {
        private static int s_disableIPv6;
        internal static bool DisableIPv6
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => GetCachedSwitchValue("System.Net.DisableIPv6", "DOTNET_SYSTEM_NET_DISABLEIPV6", ref s_disableIPv6);
        }

        private static int s_enableSslKeyLogging;
        internal static bool EnableSslKeyLogging
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            // LIFT+: upstream defaults this to true in a Debug build, so SSLKEYLOGFILE alone made a Debug build of the
            // library write every connection's traffic secrets. Here it is off in every configuration; an application opts in
            // with the OpenTransport.Quic.EnableSslKeyLogging switch and SSLKEYLOGFILE.
            get => GetCachedSwitchValue("OpenTransport.Quic.EnableSslKeyLogging", ref s_enableSslKeyLogging);
        }
    }
}
