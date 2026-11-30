namespace OpenTransport.Quic;

/// <summary>The directions of a stream an abort applies to.</summary>
[Flags]
public enum QuicAbortDirection
{
    /// <summary>Abort reading.</summary>
    Read = 1,

    /// <summary>Abort writing.</summary>
    Write = 2,

    /// <summary>Abort both directions.</summary>
    Both = Read | Write,
}
