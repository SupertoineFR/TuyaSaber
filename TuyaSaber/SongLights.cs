using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Zenject;
using Object = UnityEngine.Object;

namespace TuyaSaber;

/// <summary>
/// Shows the stage lights during a song. It reads the colors that the game has worked out, so fades, boost
/// colors, light groups and the player's own light settings need no handling here.
/// </summary>
internal sealed class SongLights : IInitializable, ILateTickable, IDisposable
{
    // Darker colors have no clear hue.
    private const float DarkestPlatform = 0.02f;

    private readonly LightWithIdManager _manager;
    private readonly ColorManager _colors;
    private readonly IGamePause _pause;
    private readonly PluginConfig _config;
    private readonly LightRig _rig;
    private readonly IPA.Logging.Logger _log;

    private readonly StageColors _stage = new();
    private readonly Dictionary<int, Zones> _zones = new();
    private readonly HashSet<int> _chromaIds = new();
    private readonly List<Output> _outputs = new();
    private RectangleFakeGlowLightWithId? _platform;
    private Rgb _platformColor;
    private bool _active;
    private bool _paused;

    public SongLights(
        LightWithIdManager manager, ColorManager colors, IGamePause pause, PluginConfig config, LightRig rig,
        IPA.Logging.Logger log)
    {
        _manager = manager;
        _colors = colors;
        _pause = pause;
        _config = config;
        _rig = rig;
        _log = log;
    }

    public void Initialize()
    {
        if (!_config.Enabled)
            return;
        _rig.Connect();
        // The platform has no color yet, and some stages only set one with the first light event.
        _platformColor = ToRgb(_colors.ColorForType(EnvironmentColorType.Color0, false)).AtFullLevel();
        foreach (var entry in _rig.Lights)
        {
            var settings = entry.Settings;
            if (entry.Light is not { } light)
                continue;
            if (!Enum.TryParse(settings.Zones, true, out Zones zones))
            {
                _log.Warn($"{light.Name}: unknown zones \"{settings.Zones}\", using All.");
                zones = Zones.All;
            }
            var output = new Output(light, settings, zones);
            _outputs.Add(output);
            light.Start();
            if (settings.Static)
                Show(output, 0); // Otherwise it would be dark until the first frame of the song.
        }
        _pause.didPauseEvent += OnPause;
        _pause.didResumeEvent += OnResume;
        _active = true;
    }

    public void LateTick()
    {
        if (!_active || _outputs.Count == 0)
            return;
        float seconds = Time.unscaledDeltaTime;
        if (!_paused)
            ReadStage(seconds);
        foreach (var output in _outputs)
        {
            if (!_paused || output.Settings.Static)
                Show(output, seconds);
        }
    }

    private void ReadStage(float seconds)
    {
        if (_zones.Count == 0)
        {
            FindZones();
            _platform = Object.FindObjectOfType<RectangleFakeGlowLightWithId>();
        }

        _stage.Clear();
        _chromaIds.Clear();
        foreach (var lamp in ChromaHook.Lamps)
        {
            int id = lamp.Key.lightId;
            _chromaIds.Add(id);
            if (lamp.Key.isRegistered)
                Add(ZoneOf(id), lamp.Value);
        }
        foreach (var zone in _zones)
        {
            if (_chromaIds.Contains(zone.Key))
                continue;
            var color = _manager.GetColorForId(zone.Key);
            if (color != Color.clear) // Never set, so nothing uses this ID.
                Add(zone.Value, color);
        }

        _stage.Update(seconds);

        // The game never dims the platform, so only its color matters. Some stages have no platform, and maps and
        // other mods can hide it. The center lights are what it follows on most stages.
        var platform = _platform != null && _platform.isRegistered
            ? ToRgb(_platform.color) : _stage.Mix(Zones.Center);
        if (platform.Level > DarkestPlatform)
            _platformColor = platform.AtFullLevel();
    }

    private void Show(Output output, float seconds)
    {
        bool isStatic = output.Settings.Static;
        float intensity = Mathf.Clamp01(_config.Intensity);
        var target = isStatic
            ? _platformColor.Intensify(intensity, 1)
            : _stage.Mix(output.Zones).Intensify(intensity, _stage.Peak);
        float smoothing = output.Settings.Smoothing;
        float share = smoothing > 0 && !output.IsNew ? 1 - Mathf.Exp(-seconds / smoothing) : 1;
        output.IsNew = false;
        output.Color = output.Color.MoveTowards(target, share);
        // Halfway between two colors is darker than both, which would show as a dip.
        var color = isStatic ? output.Color.AtFullLevel() : output.Color;
        var shown = output.Pacer?.Next(color, seconds) ?? color;
        output.Light.SetColor(shown.ToTuya(_config.Brightness * output.Settings.Brightness));
    }

    public void Dispose()
    {
        ChromaHook.Lamps.Clear();
        if (!_active)
            return;
        _active = false;
        _pause.didPauseEvent -= OnPause;
        _pause.didResumeEvent -= OnResume;
        foreach (var output in _outputs)
            output.Light.Stop();
    }

    private static Rgb ToRgb(Color color) => new(Mathf.Max(0, color.r), Mathf.Max(0, color.g), Mathf.Max(0, color.b));

    private void Add(Zones zone, Color color) => _stage.Add(zone, color.r, color.g, color.b, color.a);

    private Zones ZoneOf(int id) => _zones.TryGetValue(id, out var zone) ? zone : Zones.Center;

    private void OnPause()
    {
        _paused = true;
        foreach (var output in _outputs)
        {
            if (output.Settings.Static)
                continue;
            output.Color = default;
            output.Pacer?.Reset();
            output.Light.SetColor(output.Color.ToTuya(0));
        }
    }

    private void OnResume() => _paused = false;

    /// <summary>Finds out which part of the stage each light ID belongs to.</summary>
    private void FindZones()
    {
        foreach (var effect in Object.FindObjectsOfType<LightSwitchEventEffect>())
            _zones[effect.lightsId] = ZoneOf(effect.eventType);

        // Newer stages have groups with names instead of event types.
        foreach (var group in Object.FindObjectsOfType<LightGroup>())
        {
            var zone = ZoneOf(group.lightGroupSO ? group.lightGroupSO.groupName + " " + group.name : group.name);
            for (int id = group.startLightId; id < group.startLightId + group.numberOfElements; id++)
            {
                if (id is >= 0 and <= LightWithIdManager.kMaxLightId && !_zones.ContainsKey(id))
                    _zones[id] = zone;
            }
        }
        if (_zones.Count == 0)
            _zones[0] = Zones.Center; // Do not search again on every frame.
        _log.Info("Light IDs per zone: " + string.Join(", ",
            _zones.GroupBy(z => z.Value).Select(g => $"{g.Key} {g.Count()}")));
    }

    private static Zones ZoneOf(BasicBeatmapEventType type) => type switch
    {
        BasicBeatmapEventType.Event0 => Zones.Back,
        BasicBeatmapEventType.Event1 => Zones.Rings,
        // 6, 7, 10 and 11 are extra left and right lights on some stages.
        BasicBeatmapEventType.Event2 or BasicBeatmapEventType.Event6 or BasicBeatmapEventType.Event10 => Zones.Left,
        BasicBeatmapEventType.Event3 or BasicBeatmapEventType.Event7 or BasicBeatmapEventType.Event11 => Zones.Right,
        _ => Zones.Center,
    };

    private static Zones ZoneOf(string groupName)
    {
        bool Has(string text) => groupName.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
        if (Has("left") != Has("right"))
            return Has("left") ? Zones.Left : Zones.Right;
        return Has("ring") ? Zones.Rings : Has("back") ? Zones.Back : Zones.Center;
    }

    private sealed class Output(LightController light, LightConfig settings, Zones zones)
    {
        public readonly LightController Light = light;
        public readonly LightConfig Settings = settings;
        public readonly Zones Zones = zones;
        public readonly SlowLightPacer? Pacer =
            settings.MaxRate is > 0 and < 15 ? new SlowLightPacer(settings.MaxRate) : null;
        public Rgb Color;
        public bool IsNew = settings.Static; // It starts with its color instead of fading in.
    }
}
