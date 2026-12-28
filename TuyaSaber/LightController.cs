using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Rustuya;

namespace TuyaSaber;

/// <summary>
/// One light. Puts it in music mode for a song. Afterwards it shows the menu preset, or goes back to how it was
/// if there is none. Everything that can block runs on other threads, so all methods except
/// <see cref="WaitClosed"/> are safe on the main thread.
/// </summary>
internal sealed class LightController
{
    // A restart or a next song within this time keeps the light in music mode.
    private static readonly TimeSpan RestoreDelay = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ResendInterval = TimeSpan.FromSeconds(3);

    // Power, mode, white brightness and temperature, color, and the scene of the bulbs.
    private static readonly string[] PresetDataPoints = { "20", "21", "22", "23", "24", "25" };

    private readonly TuyaDevice _device;
    private readonly Action<string> _log;
    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Thread _worker;

    // Guarded by _gate.
    private int _dataPoint;
    private int _maxRate;
    private bool _playing;
    private bool _closing;
    private JObject? _menuPreset;
    private JObject? _exitPreset;
    private JObject? _toShow;
    private string? _stripScene;
    private TimeSpan _nextStep;
    private TuyaMusicMode? _music;
    private TuyaColor _color = new(0, 0, 0);
    private TimeSpan _sentAt;

    // Set by the worker while the light is in music mode or still has to be restored.
    private volatile JObject? _before;

    // Only used by the worker.
    private bool _reported;

    public LightController(string name, TuyaDeviceOptions options, int dataPoint, int maxRate, Action<string> log)
    {
        Name = name;
        Configure(dataPoint, maxRate);
        _log = log;
        _device = new TuyaDevice(options);
        _device.MessageReceived += (_, e) => RememberScene(e.Json);
        _device.StartListening();
        _worker = new Thread(Work) { IsBackground = true, Name = "TuyaSaber " + name };
        _worker.Start();
    }

    public string Name { get; }

    /// <summary>Whether the light is reachable right now.</summary>
    public bool IsConnected
    {
        get
        {
            try
            {
                return _device.IsConnected;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }
    }

    /// <summary>Whether the light is in music mode and shows the colors it is given.</summary>
    public bool IsReady
    {
        get
        {
            lock (_gate)
                return _music is not null;
        }
    }

    /// <summary>Takes effect when the light enters music mode the next time.</summary>
    public void Configure(int dataPoint, int maxRate)
    {
        lock (_gate)
        {
            _dataPoint = dataPoint;
            _maxRate = Math.Max(1, Math.Min(100, maxRate));
        }
    }

    /// <summary>Whether the light is in use for a song or a test, so that its state is not its own.</summary>
    public bool IsBusy
    {
        get
        {
            lock (_gate)
                return _playing || _music is not null || _before is not null || _toShow is not null;
        }
    }

    /// <summary>Sets the presets, as made by <see cref="CaptureAsync"/>. Empty means none.</summary>
    public void SetPresets(string menu, string exit)
    {
        var menuPreset = ParsePreset(menu);
        var exitPreset = ParsePreset(exit);
        lock (_gate)
        {
            _menuPreset = menuPreset;
            _exitPreset = exitPreset;
        }
    }

    /// <summary>Shows a preset now, unless a song is playing.</summary>
    public void Show(string preset)
    {
        var state = ParsePreset(preset);
        lock (_gate)
        {
            if (_playing || state is null)
                return;
            _toShow = state;
            _nextStep = TimeSpan.Zero;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Reads the current state of the light for use as a preset.</summary>
    public Task<string> CaptureAsync() => Task.Run(() =>
    {
        var status = JObject.Parse(_device.GetStatus());
        var preset = new JObject();
        foreach (string dp in PresetDataPoints)
        {
            if (status[dp] is { } value)
                preset[dp] = value;
        }
        if (preset["21"] is null || (string?)preset["21"] == "music")
            throw new InvalidOperationException("The light is not in a mode that can be saved.");
        // Strips do not report their scene when asked, only when it starts.
        lock (_gate)
        {
            if ((string?)preset["21"] == "scene" && preset["25"] is null && _stripScene is not null)
                preset["51"] = _stripScene;
        }
        return preset.ToString(Formatting.None);
    });

    /// <summary>Whether a preset only says that a scene runs, but not which one.</summary>
    public static bool IsSceneUnknown(string preset)
    {
        var state = JObject.Parse(preset);
        return (string?)state["21"] == "scene" && state["25"] is null && state["51"] is null;
    }

    /// <summary>Runs on the listener thread, where an exception would end the game.</summary>
    private void RememberScene(string json)
    {
        try
        {
            var message = JObject.Parse(json);
            if (((message["dps"] ?? message["data"]?["dps"]) as JObject)?["51"] is not { } scene)
                return;
            lock (_gate)
                _stripScene = (string?)scene;
        }
        catch (Exception)
        {
            // Some lights send plain text, which has no scene in it.
        }
    }

    /// <summary>A song starts.</summary>
    public void Start()
    {
        lock (_gate)
        {
            _playing = true;
            _toShow = null;
            _color = new TuyaColor(0, 0, 0);
            _nextStep = TimeSpan.Zero;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>The song ended. The light is restored a moment later.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _playing = false;
            _nextStep = _clock.Elapsed + RestoreDelay;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Shows a color, if the light is ready. Can be called on every frame.</summary>
    public void SetColor(TuyaColor color)
    {
        lock (_gate)
        {
            bool same = color.Hue == _color.Hue && color.Saturation == _color.Saturation
                && color.Brightness == _color.Brightness;
            _color = color;
            // An unchanged color is repeated now and then, in case the light lost its connection.
            if (_music is null || !_playing || (same && _clock.Elapsed - _sentAt < ResendInterval))
                return;
            _sentAt = _clock.Elapsed;
            _music.SetColor(color);
        }
    }

    /// <summary>Disconnects, after restoring the light if a song was playing.</summary>
    /// <param name="exiting">The game exits, so show the exit preset if there is one.</param>
    public void Close(bool exiting = false)
    {
        lock (_gate)
        {
            _toShow = exiting ? _exitPreset : null;
            _playing = false;
            _closing = true;
            _nextStep = TimeSpan.Zero;
            Monitor.PulseAll(_gate);
        }
    }

    public void WaitClosed(TimeSpan timeout) => _worker.Join(timeout > TimeSpan.Zero ? timeout : TimeSpan.Zero);

    private void Work()
    {
        try
        {
            while (WaitForStep(out bool playing))
            {
                try
                {
                    if (playing)
                        EnterMusicMode();
                    else
                        Restore();
                    _reported = false;
                }
                catch (Exception e)
                {
                    if (!_reported)
                        _log($"{Name}: {e.Message} Trying again.");
                    _reported = true;
                    lock (_gate)
                    {
                        if (_closing)
                            return;
                        _nextStep = _clock.Elapsed + RetryDelay;
                    }
                }
            }
        }
        catch (Exception e)
        {
            _log($"{Name}: stopped. {e}"); // An exception that leaves a thread would end the game.
        }
        finally
        {
            _device.Dispose();
        }
    }

    /// <summary>Waits until the light has to change its mode. Returns false once closed and restored.</summary>
    private bool WaitForStep(out bool playing)
    {
        lock (_gate)
        {
            while (true)
            {
                playing = _playing;
                bool needed = _playing ? _music is null : _before is not null || _toShow is not null;
                if (!needed)
                {
                    if (_closing)
                        return false;
                    Monitor.Wait(_gate);
                    continue;
                }
                var wait = _nextStep - _clock.Elapsed;
                if (wait <= TimeSpan.Zero)
                    return true;
                Monitor.Wait(_gate, wait + TimeSpan.FromMilliseconds(1));
            }
        }
    }

    private void EnterMusicMode()
    {
        // Still set if the last restore failed; the light then still shows the last song.
        if (_before is null)
        {
            var status = JObject.Parse(_device.GetStatus());
            _before = status;
            _log($"{Name}: ready.");
        }
        if ((bool?)_before["20"] == false)
            _device.SetValue(20, true);

        lock (_gate)
        {
            var music = new TuyaMusicMode(_device, _dataPoint, _maxRate);
            _music = music;
            music.SetColor(_color);
            _sentAt = _clock.Elapsed;
        }
    }

    private void Restore()
    {
        TuyaMusicMode? music;
        JObject? target;
        lock (_gate)
        {
            if (_playing)
                return; // A song started just now.
            music = _music;
            _music = null;
            target = _toShow ?? _menuPreset ?? _before;
        }
        if (music is not null)
        {
            music.Dispose();
            Thread.Sleep(300); // Its thread may still be sending one color.
        }

        Apply(target!);
        bool closing;
        lock (_gate)
        {
            if (_toShow == target)
                _toShow = null;
            closing = _closing;
        }
        _before = null;
        if (closing)
            Thread.Sleep(300); // Commands are sent in the background, so do not disconnect at once.
    }

    private void Apply(JObject state)
    {
        if (state["24"] is { } color)
            Send(new JObject { ["24"] = color });

        string mode = (string?)state["21"] ?? "colour";
        if (mode == "music") // Left over from a crash.
            mode = state["22"] is null ? "colour" : "white";
        if (mode == "scene" && state["25"] is { } scene)
            Send(new JObject { ["25"] = scene });
        var dps = new JObject { ["21"] = mode };
        if (mode == "scene" && state["51"] is { } stripScene)
            dps["51"] = stripScene;
        // Only in white mode: these switch a bulb to white, whatever the mode says.
        if (mode == "white")
        {
            foreach (string dp in new[] { "22", "23" })
            {
                if (state[dp] is { } value)
                    dps[dp] = value;
            }
        }
        Send(dps);

        if (state["20"] is { } power)
            Send(new JObject { ["20"] = power });
    }

    private void Send(JObject dps) => _device.SetDps(dps.ToString(Formatting.None));

    private JObject? ParsePreset(string preset)
    {
        if (preset.Length == 0)
            return null;
        try
        {
            return JObject.Parse(preset);
        }
        catch (JsonException)
        {
            _log($"{Name}: a preset in the settings file is damaged and will be ignored.");
            return null;
        }
    }
}
