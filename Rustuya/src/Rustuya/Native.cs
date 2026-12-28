using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Rustuya;

/// <summary>P/Invoke declarations for native/src/lib.rs.</summary>
internal static class Native
{
    private const string Dll = "rustuya_ffi";
    private const CallingConvention Cdecl = CallingConvention.Cdecl;

    internal const int EventNone = 0;
    internal const int EventMessage = 1;
    internal const int EventConnected = 2;
    internal const int EventDisconnected = 3;
    internal const int EventLagged = 4;

    [UnmanagedFunctionPointer(Cdecl)]
    internal delegate void ScanCallback(IntPtr ctx, IntPtr id, IntPtr ip, IntPtr version, IntPtr productKey);

    [DllImport(Dll, CallingConvention = Cdecl)]
    private static extern void rustuya_free_string(IntPtr s);

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern int rustuya_discovery_new(out DiscoveryHandle handle, out IntPtr err);

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern int rustuya_discovery_scan(
        DiscoveryHandle handle, uint timeoutMs, ScanCallback callback, IntPtr ctx, out IntPtr err);

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern void rustuya_discovery_free(IntPtr handle);

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern int rustuya_device_connect(
        byte[]? id, byte[]? localKey, byte[]? address, ushort port, byte[]? version, byte[]? deviceType,
        IntPtr discovery, out DeviceHandle handle, out IntPtr err);

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern int rustuya_device_wait_connected(DeviceHandle handle, uint timeoutMs, out IntPtr err);

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern int rustuya_device_is_connected(DeviceHandle handle);

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern int rustuya_device_get_status(
        DeviceHandle handle, uint timeoutMs, out IntPtr json, out IntPtr err);

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern int rustuya_device_set_dps(DeviceHandle handle, byte[] dpsJson, out IntPtr err);

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern int rustuya_device_next_event(
        DeviceHandle handle, uint timeoutMs, out int kind, out IntPtr text, out IntPtr err);

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern void rustuya_device_close(DeviceHandle handle);

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern void rustuya_device_free(IntPtr handle);

    /// <summary>Throws if <paramref name="code"/> is a failure, taking ownership of the message.</summary>
    internal static void Check(int code, IntPtr err)
    {
        if (code != 0)
            throw new TuyaException((TuyaErrorCode)code, TakeString(err) ?? "unknown error");
    }

    internal static uint Millis(TimeSpan time)
    {
        double ms = time.TotalMilliseconds;
        if (ms < 0 || ms > uint.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(time), time, "The timeout must be positive and finite.");
        return (uint)ms;
    }

    internal static byte[]? ToUtf8(string? s)
    {
        if (s is null)
            return null;
        if (s.IndexOf('\0') >= 0)
            throw new ArgumentException("The string must not contain NUL characters.");
        return Encoding.UTF8.GetBytes(s + "\0");
    }

    internal static string? ReadString(IntPtr p)
    {
        if (p == IntPtr.Zero)
            return null;
        int length = 0;
        while (Marshal.ReadByte(p, length) != 0)
            length++;
        var bytes = new byte[length];
        Marshal.Copy(p, bytes, 0, length);
        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Reads a string that the native side handed over, and frees it.</summary>
    internal static string? TakeString(IntPtr p)
    {
        try
        {
            return ReadString(p);
        }
        finally
        {
            rustuya_free_string(p);
        }
    }
}

internal sealed class DiscoveryHandle : SafeHandle
{
    public DiscoveryHandle() : base(IntPtr.Zero, ownsHandle: true) { }

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected override bool ReleaseHandle()
    {
        Native.rustuya_discovery_free(handle);
        return true;
    }
}

internal sealed class DeviceHandle : SafeHandle
{
    public DeviceHandle() : base(IntPtr.Zero, ownsHandle: true) { }

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected override bool ReleaseHandle()
    {
        Native.rustuya_device_free(handle);
        return true;
    }
}
