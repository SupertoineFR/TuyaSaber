using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;

namespace Rustuya;

/// <summary>A device that announced itself on the local network.</summary>
public sealed class TuyaDeviceInfo
{
    internal TuyaDeviceInfo(string id, string address, string? version, string? productKey)
    {
        Id = id;
        Address = address;
        Version = version;
        ProductKey = productKey;
    }

    /// <summary>The device id.</summary>
    public string Id { get; }

    /// <summary>The IP address.</summary>
    public string Address { get; }

    /// <summary>The protocol version, such as "3.4", if announced.</summary>
    public string? Version { get; }

    /// <summary>The product key, if announced.</summary>
    public string? ProductKey { get; }
}

/// <summary>
/// Finds Tuya devices on the local network over UDP (ports 6666, 6667 and 7000).
/// Create one and share it between all devices.
/// </summary>
public sealed class TuyaDiscovery : IDisposable
{
    /// <summary>Opens the discovery ports.</summary>
    /// <exception cref="TuyaException">The ports are in use by a program that does not share them.</exception>
    public TuyaDiscovery()
    {
        int code = Native.rustuya_discovery_new(out var handle, out var err);
        Native.Check(code, err);
        Handle = handle;
    }

    internal DiscoveryHandle Handle { get; }

    /// <summary>
    /// Probes the network, waits for <paramref name="duration"/> and returns every device seen since
    /// this object was created. Blocks for the whole duration.
    /// </summary>
    public IReadOnlyList<TuyaDeviceInfo> Scan(TimeSpan duration)
    {
        var found = new List<TuyaDeviceInfo>();
        ExceptionDispatchInfo? failure = null;
        Native.ScanCallback callback = (_, id, ip, version, productKey) =>
        {
            // An exception must not unwind through native code.
            try
            {
                found.Add(new TuyaDeviceInfo(
                    Native.ReadString(id)!, Native.ReadString(ip)!,
                    Native.ReadString(version), Native.ReadString(productKey)));
            }
            catch (Exception e)
            {
                failure = ExceptionDispatchInfo.Capture(e);
            }
        };
        int code = Native.rustuya_discovery_scan(Handle, Native.Millis(duration), callback, IntPtr.Zero, out var err);
        GC.KeepAlive(callback);
        Native.Check(code, err);
        failure?.Throw();
        return found;
    }

    /// <summary>Runs <see cref="Scan"/> on the thread pool.</summary>
    public Task<IReadOnlyList<TuyaDeviceInfo>> ScanAsync(TimeSpan duration) => Task.Run(() => Scan(duration));

    /// <summary>Closes the ports. Devices that use this object keep their current address.</summary>
    public void Dispose() => Handle.Dispose();
}
