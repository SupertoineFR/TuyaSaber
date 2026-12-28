using System;
using System.Collections.Generic;
using System.Linq;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components;
using BeatSaberMarkupLanguage.ViewControllers;
using HMUI;
using UnityEngine;

namespace TuyaSaber.Menu;

/// <summary>The center screen: the lights, and the settings for all of them.</summary>
[ViewDefinition("TuyaSaber.Menu.LightsView.bsml")]
internal sealed class LightsView : BSMLAutomaticViewController
{
    private PluginConfig _config = null!;
    private LightRig _rig = null!;
    private List<string> _shown = new();
    private float _nextRefresh;
    private RigLight? _selected;
    private IPA.Logging.Logger _log = null!;
    private bool _saving;
    private string _presetStatus = "Set the lights in the Tuya app, then save them here.";

    [UIComponent("list")]
    private readonly CustomListTableData _list = null!;

    public event Action<RigLight>? Selected;
    public event Action? TestAllClicked;

    public void Setup(PluginConfig config, LightRig rig, IPA.Logging.Logger log)
    {
        _log = log;
        _config = config;
        _rig = rig;
    }

    public static string StatusOf(RigLight light) =>
        !light.Settings.Enabled ? "Not used"
        : light.Problem ?? (light.Light?.IsConnected == true ? "Connected" : "Not reachable");

    /// <summary>Shows the current lights, with one of them selected.</summary>
    public void Refresh(RigLight? selected)
    {
        if (_list == null)
            return;
        _shown = Texts();
        _list.Data = _rig.Lights
            .Select(l => new CustomListTableData.CustomCellInfo(l.Settings.Name, StatusOf(l))).ToList();
        _list.TableView.ReloadDataKeepingPosition();
        int index = selected is null ? -1 : _rig.Lights.IndexOf(selected);
        if (index >= 0)
            _list.TableView.SelectCellWithIdx(index);
        else
            _list.TableView.ClearSelection();
        _selected = selected;
    }

    protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
    {
        base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
        Refresh(_selected);
    }

    private void Update()
    {
        // Lights connect in the background, so look again every second.
        if (Time.unscaledTime < _nextRefresh)
            return;
        _nextRefresh = Time.unscaledTime + 1;
        if (!Texts().SequenceEqual(_shown))
            Refresh(_selected);
    }

    private List<string> Texts() => _rig.Lights.Select(l => l.Settings.Name + "\n" + StatusOf(l)).ToList();

    [UIAction("select")]
    private void Select(TableView table, int index)
    {
        if (index < 0 || index >= _rig.Lights.Count)
            return;
        _selected = _rig.Lights[index];
        Selected?.Invoke(_selected);
    }

    [UIAction("save-menu")]
    private void SaveMenu() => Save(true);

    [UIAction("save-exit")]
    private void SaveExit() => Save(false);

    [UIAction("show-menu")]
    private void ShowMenu() => ShowPreset(true);

    [UIAction("show-exit")]
    private void ShowExit() => ShowPreset(false);

    [UIAction("clear-menu")]
    private void ClearMenu() => Clear(true);

    [UIAction("clear-exit")]
    private void ClearExit() => Clear(false);

    private async void Save(bool menu)
    {
        if (_saving)
            return;
        // During a test, the lights are not as the user set them.
        if (_rig.Lights.Any(l => l.Light?.IsBusy == true))
        {
            RefreshPresets("The lights are still busy. Try again in a moment.");
            return;
        }
        int count = _rig.Lights.Count(l => l.Light is not null);
        _saving = true;
        RefreshPresets("Reading the lights...");
        string result;
        try
        {
            var (failed, unknownScene) = await _rig.SavePreset(menu);
            result = count == 0 ? "There are no lights to save."
                : failed.Count == 0 ? $"Saved {count} lights."
                : $"Saved {count - failed.Count} of {count}. No answer from {string.Join(", ", failed)}.";
            if (unknownScene.Count > 0)
                result += $" {string.Join(", ", unknownScene)}: scene unknown. Pick it again in the app, then save.";
        }
        catch (Exception e)
        {
            _log.Error(e);
            result = "Saving failed. See the log for the reason.";
        }
        _saving = false;
        RefreshPresets(result);
    }

    private void ShowPreset(bool menu)
    {
        _rig.ShowPreset(menu);
        RefreshPresets(menu ? "Showing the menu preset." : "Showing the exit preset.");
    }

    private void Clear(bool menu)
    {
        _rig.ClearPreset(menu);
        RefreshPresets(menu ? "Cleared. The lights are left alone in the menu."
            : "Cleared. The lights are left alone when the game closes.");
    }

    private void RefreshPresets(string status)
    {
        _presetStatus = status;
        foreach (string name in new[]
            { nameof(PresetStatus), nameof(MenuText), nameof(ExitText), nameof(HasMenu), nameof(HasExit), nameof(Idle) })
            NotifyPropertyChanged(name);
    }

    [UIValue("preset-status")]
    private string PresetStatus => _presetStatus;

    [UIValue("menu-text")]
    private string MenuText => HasMenu ? "Menu: saved" : "Menu: none";

    [UIValue("exit-text")]
    private string ExitText => HasExit ? "Exit: saved" : "Exit: none";

    [UIValue("has-menu")]
    private bool HasMenu => _rig.Lights.Any(l => l.Settings.MenuPreset.Length > 0);

    [UIValue("has-exit")]
    private bool HasExit => _rig.Lights.Any(l => l.Settings.ExitPreset.Length > 0);

    [UIValue("idle")]
    private bool Idle => !_saving;

    [UIAction("test-all")]
    private void TestAll() => TestAllClicked?.Invoke();

    [UIAction("percent")]
    private string Percent(float value) => $"{Mathf.RoundToInt(value * 100)}%";

    [UIValue("enabled")]
    private bool Enabled
    {
        get => _config.Enabled;
        set => _config.Enabled = value;
    }

    [UIValue("intensity")]
    private float Intensity
    {
        get => _config.Intensity;
        set => _config.Intensity = value;
    }

    [UIValue("brightness")]
    private float Brightness
    {
        get => _config.Brightness;
        set => _config.Brightness = value;
    }
}
