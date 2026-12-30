using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Rustuya;

namespace TuyaSaber;

/// <summary>A light of the mod. <see cref="Light"/> is null if it is switched off here or has a problem.</summary>
internal sealed class RigLight(LightConfig settings)
{
    public LightConfig Settings { get; } = settings;
    public LightController? Light { get; set; }
    public string? Problem { get; set; }
}

/// <summary>All lights. They stay connected for the whole game session. Only used on the main thread.</summary>
internal sealed class LightRig(PluginConfig config, DeviceBook book, IPA.Logging.Logger log)
{
    private const int StripRate = 4;
    private const int BulbRate = 20; // The tested bulbs can take 40, but other models may be slower.

    private readonly Dictionary<string, LightConfig> _removed = new();
    private bool _connected;

    public List<RigLight> Lights { get; } = new();

    /// <summary>Starts connecting to the lights in the background, once.</summary>
    public void Connect()
    {
        if (_connected)
            return;
        _connected = true;

        foreach (var light in config.Lights.ToList())
        {
            if (book.Find(light.Id) is { Name.Length: > 0 } known)
                light.Name = known.Name;
            var entry = new RigLight(light);
            Lights.Add(entry);
            Open(entry);
            entry.Light?.Show(light.MenuPreset);
        }
        Save();
        log.Info($"Connecting to {Lights.Count(l => l.Light is not null)} of {Lights.Count} lights.");
    }

    /// <summary>Stores the settings of all lights. Call this after changing them.</summary>
    public void Save() => config.Lights = Lights.Select(l => l.Settings).ToList(); // Setting it saves the file.

    public RigLight Add(KnownDevice device)
    {
        if (_removed.TryGetValue(device.Id, out var settings))
            settings.Enabled = true; // Added again, so it gets its settings back.
        else
            settings = Defaults(device, Lights.Select(l => l.Settings));
        var light = new RigLight(settings);
        Lights.Add(light);
        Reopen(light);
        return light;
    }

    /// <summary>
    /// Takes over new names and keys from the device book. <paramref name="oldKeys"/> has the keys by ID from before.
    /// </summary>
    public void OnBookChanged(IReadOnlyDictionary<string, string> oldKeys)
    {
        foreach (var light in Lights)
        {
            if (book.Find(light.Settings.Id) is not { } device)
                continue;
            if (device.Name.Length > 0)
                light.Settings.Name = device.Name;
            if (!oldKeys.TryGetValue(device.Id, out string? key) || key != device.Key)
                Reopen(light);
        }
        Save();
    }

    /// <summary>Forgets the light. Its key stays in the device book.</summary>
    public void Remove(RigLight light)
    {
        light.Light?.Close();
        light.Light = null;
        Lights.Remove(light);
        _removed[light.Settings.Id] = light.Settings;
        Save();
    }

    /// <summary>Connects again after the address or the on/off setting changed, and saves.</summary>
    public void Reopen(RigLight light)
    {
        light.Light?.Close();
        light.Light = null;
        Open(light);
        Save();
    }

    /// <summary>
    /// Stores how the lights are right now as the menu or exit preset. Lights that do not answer keep their old
    /// preset. Returns the names of those, and of the lights whose scene could not be told.
    /// </summary>
    public async Task<(List<string> Failed, List<string> UnknownScene)> SavePreset(bool menu)
    {
        // Without ConfigureAwait, this goes on on the main thread.
        var reads = Lights.Where(l => l.Light is not null).Select(l => (Light: l, State: l.Light!.CaptureAsync())).ToList();
        var failed = new List<string>();
        var unknownScene = new List<string>();
        foreach (var (light, state) in reads)
        {
            try
            {
                string preset = await state;
                if (LightController.IsSceneUnknown(preset))
                    unknownScene.Add(light.Settings.Name);
                if (menu)
                    light.Settings.MenuPreset = preset;
                else
                    light.Settings.ExitPreset = preset;
                light.Light?.SetPresets(light.Settings.MenuPreset, light.Settings.ExitPreset);
            }
            catch (Exception e)
            {
                log.Warn($"{light.Settings.Name}: preset not saved. {e.Message}");
                failed.Add(light.Settings.Name);
            }
        }
        Save();
        return (failed, unknownScene);
    }

    public void ClearPreset(bool menu)
    {
        foreach (var light in Lights)
        {
            if (menu)
                light.Settings.MenuPreset = "";
            else
                light.Settings.ExitPreset = "";
            light.Light?.SetPresets(light.Settings.MenuPreset, light.Settings.ExitPreset);
        }
        Save();
    }

    public void ShowPreset(bool menu)
    {
        foreach (var light in Lights)
            light.Light?.Show(menu ? light.Settings.MenuPreset : light.Settings.ExitPreset);
    }

    /// <summary>Shows the exit presets or restores all lights, and disconnects. Blocks for up to 3 seconds.</summary>
    public void Close()
    {
        var open = Lights.Select(l => l.Light).OfType<LightController>().ToList();
        foreach (var light in open)
            light.Close(exiting: true);
        var clock = Stopwatch.StartNew();
        foreach (var light in open)
            light.WaitClosed(TimeSpan.FromSeconds(3) - clock.Elapsed);
        Lights.Clear();
    }

    public static void SetType(LightConfig settings, bool bulb)
    {
        settings.MusicDataPoint = bulb ? TuyaMusicMode.BulbDataPoint : TuyaMusicMode.StripDataPoint;
        settings.MaxRate = bulb ? BulbRate : StripRate;
    }

    private void Open(RigLight entry)
    {
        var settings = entry.Settings;
        entry.Problem = null;
        if (!settings.Enabled)
            return;
        if (book.Find(settings.Id) is not { } device)
        {
            entry.Problem = "Key missing, update from Tuya";
            log.Warn($"{settings.Name}: no key known. Update from Tuya in the menu.");
            return;
        }
        try
        {
            var options = new TuyaDeviceOptions(device.Id, device.Key)
            {
                Address = settings.Address,
                Version = settings.Version.Length > 0 ? settings.Version : "3.3",
            };
            entry.Light = new LightController(
                settings.Name, options, settings.MusicDataPoint, settings.MaxRate, log.Info);
            entry.Light.SetPresets(settings.MenuPreset, settings.ExitPreset);
        }
        catch (Exception e)
        {
            entry.Problem = "Could not be opened, see the log";
            log.Error($"{settings.Name}: {e.GetType().Name}: {e.Message}");
        }
    }

    private static LightConfig Defaults(KnownDevice device, IEnumerable<LightConfig> others)
    {
        var settings = new LightConfig
        {
            Name = device.Name.Length > 0 ? device.Name : "Light",
            Id = device.Id,
            Address = device.Address,
            Version = device.Version,
        };
        if (!device.IsBulb)
            return settings;
        // Two bulbs together cover the whole stage, so that every flash shows on at least one.
        int bulbs = others.Count(l => !l.Static && l.MusicDataPoint == TuyaMusicMode.BulbDataPoint);
        settings.Zones = bulbs % 2 == 0 ? "Left, Rings, Center" : "Right, Back, Center";
        settings.MusicDataPoint = TuyaMusicMode.BulbDataPoint;
        settings.MaxRate = BulbRate;
        return settings;
    }
}
