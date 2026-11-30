using System.Runtime.InteropServices;

namespace OpenTransport.Quic.Interop;

/// <summary>The kind of msquic object a <see cref="MsQuicSafeHandle"/> owns.</summary>
internal enum MsQuicHandleType
{
    Configuration = 0,
    Listener = 1,
    Connection = 2,
    Stream = 3,
}

/// <summary>
/// Owns one msquic handle and the managed context object msquic calls back with. The handle has one
/// release path: <see cref="ReleaseHandle"/> closes it (msquic guarantees no further callbacks once
/// the close call returns) and then frees the context.
/// </summary>
internal sealed unsafe class MsQuicSafeHandle : SafeHandle
{
    private static readonly long[] s_openHandles = new long[
        Enum.GetValues<MsQuicHandleType>().Length
    ];

    private readonly delegate* unmanaged[Cdecl]<nint, void> _close;
    private readonly MsQuicHandleType _type;
    private GCHandle _context;

    internal MsQuicSafeHandle(
        nint handle,
        delegate* unmanaged[Cdecl]<nint, void> close,
        MsQuicHandleType type,
        GCHandle context
    )
        : base(0, ownsHandle: true)
    {
        SetHandle(handle);
        _close = close;
        _type = type;
        _context = context;
        Interlocked.Increment(ref s_openHandles[(int)type]);
    }

    /// <inheritdoc />
    public override bool IsInvalid => handle == 0;

    /// <summary>Handles of the given type that were created and not yet closed, process wide.</summary>
    internal static long OpenCount(MsQuicHandleType type) =>
        Interlocked.Read(ref s_openHandles[(int)type]);

    /// <summary>The managed context pointer to pass to msquic as the callback context.</summary>
    internal static void* ContextPointer(GCHandle context) => (void*)GCHandle.ToIntPtr(context);

    /// <inheritdoc />
    protected override bool ReleaseHandle()
    {
        _close(handle);
        if (_context.IsAllocated)
        {
            _context.Free();
        }

        Interlocked.Decrement(ref s_openHandles[(int)_type]);
        return true;
    }
}
