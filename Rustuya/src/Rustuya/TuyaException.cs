using System;

namespace Rustuya;

/// <summary>What went wrong. The values match the status codes in native/src/lib.rs.</summary>
public enum TuyaErrorCode
{
    /// <summary>A parameter or the device configuration is invalid.</summary>
    InvalidArgument = 1,
    /// <summary>
    /// The device could not be reached or did not answer in time. Many devices stay silent when the local key
    /// or protocol version is wrong, so check those too.
    /// </summary>
    Timeout = 2,
    /// <summary>A message could not be decrypted: usually a wrong local key or protocol version.</summary>
    Authentication = 3,
    /// <summary>The device was disposed.</summary>
    Closed = 4,
    /// <summary>A network or socket error.</summary>
    Io = 5,
    /// <summary>The device sent something unexpected.</summary>
    Protocol = 6,
    /// <summary>A bug in the native library.</summary>
    Internal = 7,
}

/// <summary>An error reported by rustuya.</summary>
public sealed class TuyaException : Exception
{
    /// <summary>Creates the exception.</summary>
    public TuyaException(TuyaErrorCode code, string message) : base(message) => Code = code;

    /// <summary>What went wrong.</summary>
    public TuyaErrorCode Code { get; }
}
