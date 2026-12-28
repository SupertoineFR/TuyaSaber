using System;
using System.IO;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.MenuButtons;
using BeatSaberMarkupLanguage.Util;
using IPA;
using IPA.Config.Stores;
using IPA.Utilities;
using SiraUtil.Zenject;
using TuyaSaber.Menu;
using TuyaSaber.Setup;
using IPALogger = IPA.Logging.Logger;

namespace TuyaSaber;

[Plugin(RuntimeOptions.SingleStartInit)]
public class Plugin
{
    private readonly IPALogger _log;
    private readonly PluginConfig _config;
    private readonly TuyaAccount _account;
    private readonly LightRig _rig;
    private readonly MenuButton _button;
    private LightsFlowCoordinator? _menu;

    [Init]
    public Plugin(IPALogger logger, IPA.Config.Config config, Zenjector zenjector)
    {
        _log = logger;
        _config = config.Generated<PluginConfig>();
        try
        {
            NativeLibrary.Load(DataFolder);
        }
        catch (Exception e)
        {
            // The lights then show a problem in the menu, and the game goes on.
            logger.Error($"The native library could not be loaded. {e}");
        }
        var book = new DeviceBook(DataFolder, logger.Warn);
        _account = new TuyaAccount(DataFolder, book, logger.Info);
        _rig = new LightRig(_config, book, logger);
        _button = new MenuButton("TuyaSaber", "Set up your smart lights", OpenMenu);
        zenjector.Install(Location.Player, container =>
            container.BindInterfacesTo<SongLights>().AsSingle().WithArguments(_config, _rig, _log));
    }

    private static string DataFolder => Path.Combine(UnityGame.UserDataPath, "TuyaSaber");

    [OnStart]
    public void OnStart()
    {
        ChromaHook.Install(_log);
        // The menu is built again after a soft restart, so stay subscribed.
        MainMenuAwaiter.MainMenuInitializing += AddMenuButton;
        if (!_config.Enabled)
            return;
        try
        {
            _rig.Connect();
        }
        catch (Exception e)
        {
            _log.Error(e);
        }
    }

    [OnExit]
    public void OnExit()
    {
        _account.CloseSetup();
        _rig.Close();
    }

    private void AddMenuButton() => MenuButtons.Instance.RegisterButton(_button);

    private void OpenMenu()
    {
        // A soft restart destroys it.
        if (_menu == null)
        {
            _menu = BeatSaberUI.CreateFlowCoordinator<LightsFlowCoordinator>();
            _menu.Setup(_config, _rig, _account, _log);
        }
        BeatSaberUI.MainFlowCoordinator.PresentFlowCoordinator(_menu);
    }
}
