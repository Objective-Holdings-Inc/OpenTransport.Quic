// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.CompilerServices;

namespace System
{
    internal static partial class LocalAppContextSwitches
    {
        private static int s_disableConfigurationCache;
        internal static bool DisableConfigurationCache
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => GetCachedSwitchValue("OpenTransport.Quic.DisableConfigurationCache", "OPENTRANSPORT_QUIC_DISABLE_CONFIGURATION_CACHE", ref s_disableConfigurationCache);
        }

        private static int s_appLocalMsQuic;
        internal static bool AppLocalMsQuic
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => GetCachedSwitchValue("OpenTransport.Quic.AppLocalMsQuic", ref s_appLocalMsQuic);
        }

        // Process-wide: read once, when msquic is first opened (MsQuicApi.AllocateMsQuicApi). On by default: every connection is
        // answered with a Retry packet. Set to false to opt out: the library then leaves the retry memory limit of msquic untouched.
        private static int s_alwaysRetry;
        internal static bool AlwaysRetry
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => GetCachedSwitchValue("OpenTransport.Quic.AlwaysRetry", ref s_alwaysRetry, defaultValue: true);
        }
    }
}
