using System;
using System.Threading.Tasks;
using OpenTransport.Quic.Interop;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>Pins the hand-written native layouts to the sizes and offsets the C declarations in msquic.h have on x64 Linux.</summary>
public sealed class NativeLayoutTests
{
    private static readonly int[] s_sizes = [16, 28, 144, 56, 24, 16, 31];
    private static readonly int[] s_settingsOffsets = [8, 40, 92, 106, 112, 120, 128];
    private static readonly int[] s_eventOffsets = [8, 2, 8, 16, 28, 64];

    [Test]
    public async Task StructSizesMatchTheCDeclarations()
    {
        await Assert.That(LayoutProbe.Sizes()).IsEquivalentTo(s_sizes);
    }

    [Test]
    public async Task SettingsFieldOffsetsMatchTheCDeclaration()
    {
        await Assert.That(LayoutProbe.SettingsOffsets()).IsEquivalentTo(s_settingsOffsets);
    }

    [Test]
    public async Task EventPayloadOffsetsMatchTheCDeclarations()
    {
        await Assert.That(LayoutProbe.EventOffsets()).IsEquivalentTo(s_eventOffsets);
    }

    [Test]
    public async Task PublicDatagramStatesMapOneToOneOntoMsQuicStates()
    {
        foreach ((int publicState, int nativeState) in LayoutProbe.StatePairs())
        {
            await Assert.That(publicState).IsEqualTo(nativeState);
        }
    }
}

internal static unsafe class LayoutProbe
{
    internal static (int Public, int Native)[] StatePairs() =>
        [
            ((int)QuicDatagramSendState.Unknown, (int)NativeDatagramSendState.Unknown),
            ((int)QuicDatagramSendState.Sent, (int)NativeDatagramSendState.Sent),
            ((int)QuicDatagramSendState.LostSuspect, (int)NativeDatagramSendState.LostSuspect),
            ((int)QuicDatagramSendState.Lost, (int)NativeDatagramSendState.LostDiscarded),
            ((int)QuicDatagramSendState.Acknowledged, (int)NativeDatagramSendState.Acknowledged),
            (
                (int)QuicDatagramSendState.AcknowledgedSpurious,
                (int)NativeDatagramSendState.AcknowledgedSpurious
            ),
            ((int)QuicDatagramSendState.Canceled, (int)NativeDatagramSendState.Canceled),
        ];

    internal static int[] Sizes() =>
        [
            sizeof(QuicBuffer),
            sizeof(QuicAddr),
            sizeof(QuicSettings),
            sizeof(QuicCredentialConfig),
            sizeof(QuicCertificatePkcs12),
            sizeof(QuicRegistrationConfig),
            sizeof(QuicApiTable) / IntPtr.Size,
        ];

    internal static int[] SettingsOffsets()
    {
        QuicSettings settings = default;
        byte* start = (byte*)&settings;
        return
        [
            (int)((byte*)&settings.MaxBytesPerKey - start),
            (int)((byte*)&settings.TlsClientMaxSendBuffer - start),
            (int)((byte*)&settings.CongestionControlAlgorithm - start),
            (int)((byte*)&settings.BoolFlags - start),
            (int)((byte*)&settings.DestCidUpdateIdleTimeoutMs - start),
            (int)((byte*)&settings.Flags - start),
            (int)((byte*)&settings.StreamRecvWindowBidiLocalDefault - start),
        ];
    }

    internal static int[] EventOffsets()
    {
        StreamStartCompleteData start = default;
        DatagramStateChangedData state = default;
        DatagramSendStateChangedData sendState = default;
        PeerCertificateReceivedData certificate = default;
        StreamReceiveData receive = default;
        QuicNewConnectionInfo info = default;
        return
        [
            (int)((byte*)&start.Id - (byte*)&start),
            (int)((byte*)&state.MaxSendLength - (byte*)&state),
            (int)((byte*)&sendState.State - (byte*)&sendState),
            (int)((byte*)&certificate.Chain - (byte*)&certificate),
            (int)((byte*)&receive.Flags - (byte*)&receive),
            (int)((byte*)&info.ServerName - (byte*)&info),
        ];
    }
}
