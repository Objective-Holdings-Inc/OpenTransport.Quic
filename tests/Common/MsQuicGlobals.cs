// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using Microsoft.Quic;
using static Microsoft.Quic.MsQuic;

namespace OpenTransport.Quic.Tests;

/// <summary>Reads global parameters of the msquic library of this process (the null handle of GetParam), for the tests of process-wide settings.</summary>
internal static unsafe class MsQuicGlobals
{
    /// <summary>QUIC_PARAM_GLOBAL_RETRY_MEMORY_PERCENT as the library holds it now. Opens msquic when nothing has yet.</summary>
    internal static ushort RetryMemoryLimit()
    {
        ushort value = 0;
        uint size = sizeof(ushort);
        int status = MsQuicApi.Api.ApiTable->GetParam(
            null,
            QUIC_PARAM_GLOBAL_RETRY_MEMORY_PERCENT,
            &size,
            &value
        );
        if (StatusFailed(status))
        {
            throw ThrowHelper.GetExceptionForMsQuicStatus(
                status,
                message: "GetParam(QUIC_PARAM_GLOBAL_RETRY_MEMORY_PERCENT) failed"
            );
        }

        return value;
    }

    /// <summary>Sets QUIC_PARAM_GLOBAL_RETRY_MEMORY_PERCENT, as another user of the msquic module of the process could.</summary>
    internal static void SetRetryMemoryLimit(ushort value)
    {
        int status = MsQuicApi.Api.ApiTable->SetParam(
            null,
            QUIC_PARAM_GLOBAL_RETRY_MEMORY_PERCENT,
            sizeof(ushort),
            &value
        );
        if (StatusFailed(status))
        {
            throw ThrowHelper.GetExceptionForMsQuicStatus(
                status,
                message: "SetParam(QUIC_PARAM_GLOBAL_RETRY_MEMORY_PERCENT) failed"
            );
        }
    }

    /// <summary>One of the performance counters of msquic: all connections of the process since it started.</summary>
    internal static long Counter(QUIC_PERFORMANCE_COUNTERS counter)
    {
        long* counters = stackalloc long[(int)QUIC_PERFORMANCE_COUNTERS.MAX];
        uint size = (uint)QUIC_PERFORMANCE_COUNTERS.MAX * sizeof(long);
        int status = MsQuicApi.Api.ApiTable->GetParam(
            null,
            QUIC_PARAM_GLOBAL_PERF_COUNTERS,
            &size,
            counters
        );
        if (StatusFailed(status))
        {
            throw ThrowHelper.GetExceptionForMsQuicStatus(
                status,
                message: "GetParam(QUIC_PARAM_GLOBAL_PERF_COUNTERS) failed"
            );
        }

        return counters[(int)counter];
    }
}
