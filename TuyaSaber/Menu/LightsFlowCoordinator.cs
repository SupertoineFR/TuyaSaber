using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BeatSaberMarkupLanguage;
using HMUI;
using TuyaSaber.Setup;
using UnityEngine;

namespace TuyaSaber.Menu;

/// <summary>The menu of the mod: adding on the left, the lights in the center, one light on the right.</summary>
internal sealed class LightsFlowCoordinator : FlowCoordinator
{
    private const float ConnectTime = 8;
    private const float TestTime = 4.5f;

    private readonly HashSet<RigLight> _testing = new();
    private PluginConfig _config = null!;
    private LightRig _rig = null!;
    private TuyaAccount _account = null!;
    private IPA.Logging.Logger _log = null!;
    private LightsView _lights = null!;
    private LightView _light = null!;
    private AddView _add = null!;

    public void Setup(PluginConfig config, LightRig rig, TuyaAccount account, IPA.Logging.Logger log)
    {
        _account = account;
        _config = config;
        _rig = rig;
        _log = log;
    }

    protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
    {
        _rig.Connect();
        if (firstActivation)
        {
            SetTitle("TuyaSaber");
            showBackButton = true;
            _lights = BeatSaberUI.CreateViewController<LightsView>();
            _light = BeatSaberUI.CreateViewController<LightView>();
            _add = BeatSaberUI.CreateViewController<AddView>();
            _lights.Setup(_config, _rig, _log);
            _light.Setup(_rig);
            _add.Setup(_rig, _account, _log);
            _lights.Selected += _light.Show;
            _lights.TestAllClicked += () =>
            {
                foreach (var light in _rig.Lights)
                    Test(light);
            };
            _light.TestClicked += Test;
            _light.RemoveClicked += Remove;
            _add.AccountUpdated += () => Select(_light.Light);
            _add.Added += light =>
            {
                Select(light);
                Test(light);
            };
        }
        if (addedToHierarchy)
            ProvideInitialViewControllers(_lights, _add, _light);
    }

    protected override void DidDeactivate(bool removedFromHierarchy, bool screenSystemDisabling)
    {
        StopAllCoroutines();
        foreach (var light in _testing)
            light.Light?.Stop();
        _testing.Clear();
        if (removedFromHierarchy)
            _add.Close();
    }

    protected override void BackButtonWasPressed(ViewController topViewController) =>
        BeatSaberUI.MainFlowCoordinator.DismissFlowCoordinator(this);

    private void Select(RigLight? light)
    {
        _lights.Refresh(light);
        _light.Show(light);
    }

    private void Remove(RigLight light)
    {
        _testing.Remove(light);
        _rig.Remove(light);
        Select(null);
        _add.OnRemoved(light.Settings);
    }

    private void Test(RigLight light)
    {
        if (light.Light is not null && _testing.Add(light))
            StartCoroutine(RunTest(light, light.Light));
    }

    /// <summary>Fades slowly through red, green and blue. Not a flash, for the sake of sensitive people.</summary>
    private IEnumerator RunTest(RigLight light, LightController controller)
    {
        _light.SetMessage(light, "Testing");
        controller.Start();
        float start = Time.unscaledTime;
        while (!controller.IsReady && Time.unscaledTime - start < ConnectTime && _testing.Contains(light))
            yield return null;
        bool ready = controller.IsReady;
        start = Time.unscaledTime;
        while (ready && Time.unscaledTime - start < TestTime && _testing.Contains(light) && light.Light == controller)
        {
            float time = (Time.unscaledTime - start) / TestTime;
            var color = Color.HSVToRGB(time * 0.8f, 1, 1);
            controller.SetColor(new Rgb(color.r, color.g, color.b).ToTuya(_config.Brightness * light.Settings.Brightness));
            yield return null;
        }
        controller.Stop();
        _testing.Remove(light);
        _light.SetMessage(light, ready ? "Test sent" : "The light did not answer");
    }
}
