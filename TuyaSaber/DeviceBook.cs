using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using TuyaSaber.Setup;

namespace TuyaSaber;

/// <summary>A Tuya device whose local key is known.</summary>
internal sealed class KnownDevice
{
    public string Id { get; set; } = "";
    public string Key { get; set; } = "";

    /// <summary>The name in the Tuya app.</summary>
    public string Name { get; set; } = "";

    public string Category { get; set; } = "";

    /// <summary>Only known after a scan.</summary>
    [JsonIgnore]
    public string Address { get; set; } = "";

    /// <summary>Only known after a scan.</summary>
    [JsonIgnore]
    public string Version { get; set; } = "";

    /// <summary>Tuya's category codes for lights, strips and lamps. Unknown categories pass.</summary>
    [JsonIgnore]
    public bool MayBeLight => Category is "" or "dj" or "dd" or "dc" or "xdd" or "fwd" or "fsd" or "tyndj" or "gyd";

    [JsonIgnore]
    public bool IsBulb => Category == "dj";
}

/// <summary>The names and local keys of the player's devices, as Tuya gave them. Stored encrypted.</summary>
internal sealed class DeviceBook
{
    private readonly SecretFile<List<KnownDevice>> _file;
    private readonly object _gate = new();
    private List<KnownDevice> _devices;

    public DeviceBook(string folder, Action<string> warn)
    {
        _file = new SecretFile<List<KnownDevice>>(folder, "devices.dat", warn);
        _devices = _file.Read() ?? new List<KnownDevice>();
    }

    /// <summary>Returns a copy, or null if the device is unknown.</summary>
    public KnownDevice? Find(string id)
    {
        lock (_gate)
        {
            return _devices.FirstOrDefault(d => d.Id == id) is { } device
                ? new KnownDevice { Id = device.Id, Key = device.Key, Name = device.Name, Category = device.Category }
                : null;
        }
    }

    /// <summary>The local keys by device ID.</summary>
    public IReadOnlyDictionary<string, string> Keys()
    {
        lock (_gate)
            return _devices.ToDictionary(d => d.Id, d => d.Key);
    }

    public void Replace(List<KnownDevice> devices)
    {
        lock (_gate)
        {
            _file.Write(devices);
            _devices = devices;
        }
    }
}
