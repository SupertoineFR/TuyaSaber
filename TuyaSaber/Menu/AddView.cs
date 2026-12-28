using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components;
using BeatSaberMarkupLanguage.ViewControllers;
using HMUI;
using IPA.Utilities.Async;
using Rustuya;
using TuyaSaber.Setup;

namespace TuyaSaber.Menu;

/// <summary>The left screen: finds lights on the network and adds them.</summary>
[ViewDefinition("TuyaSaber.Menu.AddView.bsml")]
internal sealed class AddView : BSMLAutomaticViewController
{
    private static readonly TimeSpan ScanTime = TimeSpan.FromSeconds(10);

    private LightRig _rig = null!;
    private TuyaAccount _account = null!;
    private IPA.Logging.Logger _log = null!;
    private TuyaDiscovery? _discovery;
    private readonly Dictionary<string, KnownDevice> _removed = new();
    private List<KnownDevice> _found = new();
    private KnownDevice? _selected;
    private bool _scanning;
    private bool _updating;
    private string _status = "";

    [UIComponent("list")]
    private readonly CustomListTableData _list = null!;

    public event Action<RigLight>? Added;
    public event Action? AccountUpdated;

    public void Setup(LightRig rig, TuyaAccount account, IPA.Logging.Logger log)
    {
        _rig = rig;
        _account = account;
        _log = log;
    }

    /// <summary>Offers a removed light again. A scan can miss it, as lights stay silent for a while after use.</summary>
    public void OnRemoved(LightConfig light)
    {
        if (_account.Book.Find(light.Id) is not { } device)
            return;
        device.Name = light.Name;
        device.Address = light.Address;
        device.Version = light.Version;
        _removed[device.Id] = device;
        _found.RemoveAll(d => d.Id == device.Id);
        _found.Insert(0, device);
        ShowList();
        SetStatus($"Removed {light.Name}. Add it here to undo.");
    }

    /// <summary>Frees the network ports. A scan in progress is ignored.</summary>
    public void Close()
    {
        var discovery = _discovery;
        _discovery = null;
        _scanning = false;
        if (discovery is not null)
            Task.Run(discovery.Dispose);
        NotifyPropertyChanged(nameof(CanScan));
    }

    protected override void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
    {
        base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
        if (firstActivation)
            SetStatus(_account.HasCredentials
                ? "Scan to find the lights on your network."
                : "First connect your Tuya account. The steps open in the browser on your PC.");
    }

    [UIAction("update")]
    private async void UpdateFromTuya()
    {
        if (!_account.HasCredentials)
        {
            OpenSetup();
            return;
        }
        if (_updating)
            return;
        _updating = true;
        NotifyPropertyChanged(nameof(CanUpdate));
        SetStatus("Asking Tuya for your devices...");
        var oldKeys = _account.Book.Keys();
        string result = await _account.UpdateAsync();
        await UnityMainThreadTaskScheduler.Factory.StartNew(() =>
        {
            _updating = false;
            NotifyPropertyChanged(nameof(CanUpdate));
            OnAccountUpdated(oldKeys, result);
        });
    }

    [UIAction("account")]
    private void OpenSetup()
    {
        try
        {
            var oldKeys = _account.Book.Keys();
            string address = _account.OpenSetup(result =>
                UnityMainThreadTaskScheduler.Factory.StartNew(() => OnAccountUpdated(oldKeys, result)));
            UnityEngine.Application.OpenURL(address);
            SetStatus("Go on in the browser on your PC. This menu can stay open.");
        }
        catch (Exception e)
        {
            _log.Error($"The setup page could not be opened. {e.GetType().Name}: {e.Message}");
            SetStatus("The setup page could not be opened. See the log for the reason.");
        }
    }

    private void OnAccountUpdated(IReadOnlyDictionary<string, string> oldKeys, string result)
    {
        _rig.OnBookChanged(oldKeys);
        SetStatus(result);
        NotifyPropertyChanged(nameof(UpdateText));
        AccountUpdated?.Invoke();
    }

    [UIAction("scan")]
    private async void Scan()
    {
        if (_scanning)
            return;
        _scanning = true;
        NotifyPropertyChanged(nameof(CanScan));
        SetStatus($"Scanning for {ScanTime.TotalSeconds:0} seconds...");
        TuyaDiscovery? discovery = null;
        try
        {
            // Kept until the menu closes: each scan also returns what the earlier ones found.
            discovery = _discovery ??= new TuyaDiscovery();
            var devices = await discovery.ScanAsync(ScanTime);
            // Unity's objects may only be used on the main thread.
            await UnityMainThreadTaskScheduler.Factory.StartNew(() =>
            {
                if (_discovery == discovery)
                    ShowFound(devices);
            });
        }
        catch (Exception e)
        {
            await UnityMainThreadTaskScheduler.Factory.StartNew(() =>
            {
                _log.Error($"Scan failed: {e.GetType().Name}: {e.Message}");
                if (_discovery == discovery)
                    SetStatus("The scan failed. See the log for the reason.");
            });
        }
        await UnityMainThreadTaskScheduler.Factory.StartNew(() =>
        {
            if (_discovery != discovery)
                return; // The menu was closed, and maybe opened again.
            _scanning = false;
            NotifyPropertyChanged(nameof(CanScan));
        });
    }

    private void ShowFound(IReadOnlyList<TuyaDeviceInfo> devices)
    {
        int withoutKey = 0, moved = 0;
        _found = new List<KnownDevice>();
        foreach (var info in devices)
        {
            var used = _rig.Lights.FirstOrDefault(l => l.Settings.Id == info.Id);
            if (used is not null)
            {
                if (used.Settings.Address == info.Address)
                    continue;
                used.Settings.Address = info.Address;
                _rig.Reopen(used);
                moved++;
            }
            else if (_account.Book.Find(info.Id) is not { } device)
                withoutKey++;
            else if (device.MayBeLight)
            {
                device.Address = info.Address;
                device.Version = info.Version ?? device.Version;
                _found.Add(device);
            }
        }
        _found.AddRange(_removed.Values.Where(r =>
            _found.All(d => d.Id != r.Id) && _rig.Lights.All(l => l.Settings.Id != r.Id)));
        _found = _found.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
        ShowList();

        string status = _found.Count switch
        {
            0 => "No new lights found. Some answer late, so scan again.",
            1 => "Found 1 new light.",
            _ => $"Found {_found.Count} new lights.",
        };
        if (withoutKey > 0)
            status += $" {withoutKey} more without a key: update from Tuya.";
        if (moved > 0)
            status += $" Updated the address of {moved}.";
        SetStatus(status);
        _log.Info($"Scan: {devices.Count} devices, {_found.Count} new lights, {withoutKey} without a key, {moved} moved.");
    }

    private void ShowList()
    {
        _selected = null;
        NotifyPropertyChanged(nameof(CanAdd));
        if (_list == null)
            return;
        _list.Data = _found.Select(d => new CustomListTableData.CustomCellInfo(d.Name, d.Address)).ToList();
        _list.TableView.ReloadData();
        _list.TableView.ClearSelection();
    }

    [UIAction("select")]
    private void Select(TableView table, int index)
    {
        _selected = index >= 0 && index < _found.Count ? _found[index] : null;
        NotifyPropertyChanged(nameof(CanAdd));
    }

    [UIAction("add")]
    private void Add()
    {
        if (_selected is not { } device)
            return;
        _found.Remove(device);
        _removed.Remove(device.Id);
        ShowList();
        var light = _rig.Add(device);
        SetStatus($"Added {light.Settings.Name}. The test shows which one it is.");
        Added?.Invoke(light);
    }

    private void SetStatus(string status)
    {
        _status = status;
        NotifyPropertyChanged(nameof(Status));
    }

    [UIValue("status")]
    private string Status => _status;

    [UIValue("can-update")]
    private bool CanUpdate => !_updating;

    [UIValue("update-text")]
    private string UpdateText => _account.HasCredentials ? "Update from Tuya" : "Connect to Tuya";

    [UIValue("can-scan")]
    private bool CanScan => !_scanning;

    [UIValue("can-add")]
    private bool CanAdd => _selected is not null;
}
