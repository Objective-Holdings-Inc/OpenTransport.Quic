using System.Diagnostics.CodeAnalysis;
using System.IO;

namespace OpenTransport.Quic;

/// <summary>The exception thrown for QUIC specific failures.</summary>
[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "Surface parity with System.Net.Quic (design lock D1): its only public constructor takes the error, the application error code and the message."
)]
public sealed class QuicException : IOException
{
    /// <summary>Initializes a new instance.</summary>
    /// <param name="error">The reason.</param>
    /// <param name="applicationErrorCode">The application error code, when the peer sent one.</param>
    /// <param name="message">The message.</param>
    public QuicException(QuicError error, long? applicationErrorCode, string message)
        : this(error, applicationErrorCode, message, null) { }

    internal QuicException(
        QuicError error,
        long? applicationErrorCode,
        string message,
        Exception? innerException
    )
        : base(message, innerException)
    {
        QuicError = error;
        ApplicationErrorCode = applicationErrorCode;
    }

    /// <summary>The reason.</summary>
    public QuicError QuicError { get; }

    /// <summary>The application error code, when the peer sent one.</summary>
    public long? ApplicationErrorCode { get; }
}
