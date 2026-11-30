using System.Net.Security;
using System.Runtime.InteropServices;

namespace OpenTransport.Quic.Interop;

/// <summary>An array of <see cref="QuicBuffer"/> and the bytes they point to, in one native allocation.</summary>
internal sealed unsafe class NativeAlpnBuffers : IDisposable
{
    private byte* _block;

    internal NativeAlpnBuffers(List<SslApplicationProtocol> protocols)
    {
        Count = (uint)protocols.Count;
        nuint size = (nuint)(protocols.Count * sizeof(QuicBuffer));
        foreach (SslApplicationProtocol protocol in protocols)
        {
            size += (nuint)protocol.Protocol.Length;
        }

        _block = (byte*)NativeMemory.Alloc(size);
        Buffers = (QuicBuffer*)_block;
        byte* data = _block + (protocols.Count * sizeof(QuicBuffer));
        for (int i = 0; i < protocols.Count; i++)
        {
            ReadOnlyMemory<byte> protocol = protocols[i].Protocol;
            protocol.Span.CopyTo(new Span<byte>(data, protocol.Length));
            Buffers[i] = new QuicBuffer { Length = (uint)protocol.Length, Buffer = data };
            data += protocol.Length;
        }
    }

    internal QuicBuffer* Buffers { get; }

    internal uint Count { get; }

    public void Dispose()
    {
        NativeMemory.Free(_block);
        _block = null;
    }
}
