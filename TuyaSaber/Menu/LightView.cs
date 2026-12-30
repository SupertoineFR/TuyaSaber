using System;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Parser;
using BeatSaberMarkupLanguage.ViewControllers;
using Rustuya;
using UnityEngine;

namespace TuyaSaber.Menu;

/// <summary>The right screen: the settings of the selected light.</summary>
[ViewDefinition("TuyaSaber.Menu.LightView.bsml")]
internal sealed class LightView : BSMLAutomaticViewController
{
    private LightRig _rig = null!;
    private RigLight? _light;
    private bool _refreshing;
    private string _message = "";
    private string _status = "";
    private float _nextRefresh;

    [UIParams]
    private readonly BSMLParserParams _params = null!;

    public event Action<RigLight>? TestClicked;
    public event Action<RigLight>? RemoveClicked;

    public RigLight? Light => _light;

    public void Setup(LightRig rig) => _rig = rig;

    /// <summary>Shows a light, or a hint if it is null.</summary>
    public void Show(RigLight? light)
    {
        if (light != _light)
            _message = "";
        _light = light;
        Refresh();
    }

    /// <summary>Shows a message next to the status of this light.</summary>
    public void SetMessage(RigLight light, string message)
    {
        if (light != _light)
            return;
        _message = message;
        RefreshStatus();
    }

    protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
    {
        base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
        Refresh();
    }

    private void Update()
    {
        if (Time.unscaledTime < _nextRefresh)
            return;
        _nextRefresh = Time.unscaledTime + 1;
        RefreshStatus();
    }

    private void Refresh()
    {
        if (_params == null)
            return;
        // Showing a value makes the controls report a change, which must not be stored.
        _refreshing = true;
        try
        {
            _params.EmitEvent("refresh");
        }
        finally
        {
            _refreshing = false;
        }
        NotifyPropertyChanged(nameof(HasLight));
        NotifyPropertyChanged(nameof(NoLight));
        NotifyPropertyChanged(nameof(UsesZones));
        NotifyPropertyChanged(nameof(Title));
        NotifyPropertyChanged(nameof(RemoveQuestion));
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        string status = _light is null ? "" : LightsView.StatusOf(_light);
        if (UsesZones && ZonesNow == Zones.None)
            status += ". Shows nothing: choose a part of the stage";
        if (_message.Length > 0)
            status += ". " + _message;
        if (status == _status)
            return;
        _status = status;
        NotifyPropertyChanged(nameof(Status));
    }

    private void Change(Action<LightConfig> change)
    {
        if (_refreshing || _light is null)
            return;
        change(_light.Settings);
        _light.Light?.Configure(_light.Settings.MusicDataPoint, _light.Settings.MaxRate);
        _rig.Save();
        RefreshStatus();
    }

    private Zones ZonesNow =>
        _light is not null && Enum.TryParse(_light.Settings.Zones, true, out Zones zones) ? zones : Zones.All;

    private void ChangeZone(Zones zone, bool on)
    {
        var zones = on ? ZonesNow | zone : ZonesNow & ~zone;
        Change(s => s.Zones = zones.ToString());
    }

    [UIAction("test")]
    private void Test()
    {
        if (_light is not null)
            TestClicked?.Invoke(_light);
    }

    [UIAction("remove")]
    private void Remove()
    {
        if (_light is not null)
            RemoveClicked?.Invoke(_light);
    }

    [UIAction("percent")]
    private string Percent(float value) => $"{Mathf.RoundToInt(value * 100)}%";

    [UIAction("seconds")]
    private string Seconds(float value) => value < 0.05f ? "Off" : $"{value:0.0} s";

    [UIValue("has-light")]
    private bool HasLight => _light is not null;

    [UIValue("no-light")]
    private bool NoLight => _light is null;

    [UIValue("title")]
    private string Title => _light?.Settings.Name ?? "";

    [UIValue("status")]
    private string Status => _status;

    [UIValue("remove-question")]
    private string RemoveQuestion => $"Remove {Title}? You can add it again on the left.";

    [UIValue("use")]
    private bool Use
    {
        get => _light?.Settings.Enabled ?? false;
        set
        {
            if (_refreshing || _light is null || _light.Settings.Enabled == value)
                return;
            _light.Settings.Enabled = value;
            _rig.Reopen(_light);
            RefreshStatus();
        }
    }

    [UIValue("static")]
    private bool Static
    {
        get => _light?.Settings.Static ?? false;
        set
        {
            Change(s => s.Static = value);
            NotifyPropertyChanged(nameof(UsesZones));
        }
    }

    /// <summary>A static light follows the platform instead of the parts of the stage.</summary>
    [UIValue("uses-zones")]
    private bool UsesZones => _light is { Settings.Static: false };

    [UIValue("left")]
    private bool Left { get => (ZonesNow & Zones.Left) != 0; set => ChangeZone(Zones.Left, value); }

    [UIValue("right")]
    private bool Right { get => (ZonesNow & Zones.Right) != 0; set => ChangeZone(Zones.Right, value); }

    [UIValue("center")]
    private bool Center { get => (ZonesNow & Zones.Center) != 0; set => ChangeZone(Zones.Center, value); }

    [UIValue("rings")]
    private bool Rings { get => (ZonesNow & Zones.Rings) != 0; set => ChangeZone(Zones.Rings, value); }

    [UIValue("back")]
    private bool Back { get => (ZonesNow & Zones.Back) != 0; set => ChangeZone(Zones.Back, value); }

    [UIValue("brightness")]
    private float Brightness
    {
        get => _light?.Settings.Brightness ?? 1;
        set => Change(s => s.Brightness = value);
    }

    [UIValue("smoothing")]
    private float Smoothing
    {
        get => _light?.Settings.Smoothing ?? 0;
        set => Change(s => s.Smoothing = value);
    }

    [UIValue("bulb")]
    private bool Bulb
    {
        get => _light?.Settings.MusicDataPoint == TuyaMusicMode.BulbDataPoint;
        set
        {
            if (_refreshing || _light is null || Bulb == value)
                return;
            Change(s => LightRig.SetType(s, value));
            Refresh(); // This also changed the rate.
        }
    }

    [UIValue("rate")]
    private int Rate
    {
        get => _light?.Settings.MaxRate ?? 1;
        set => Change(s => s.MaxRate = value);
    }
}
