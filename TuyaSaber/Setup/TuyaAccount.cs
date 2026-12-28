using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace TuyaSaber.Setup;

/// <summary>The player's Tuya account: the stored access data, and what the mod gets with it.</summary>
internal sealed class TuyaAccount
{
    private readonly SecretFile<TuyaCredentials> _file;
    private readonly Action<string> _log;
    private TuyaCredentials? _credentials;
    private SetupServer? _server;

    public TuyaAccount(string folder, DeviceBook book, Action<string> log)
    {
        Book = book;
        _log = log;
        _file = new SecretFile<TuyaCredentials>(folder, "account.dat", log);
        _credentials = _file.Read();
    }

    public DeviceBook Book { get; }

    public bool HasCredentials => _credentials is not null;

    /// <summary>Gets names and keys with the stored access data. Returns a message for the player.</summary>
    public async Task<string> UpdateAsync() =>
        _credentials is { } credentials ? (await FetchAsync(credentials).ConfigureAwait(false)).Message
            : "Connect your Tuya account first.";

    /// <summary>Starts the setup page and returns its address.</summary>
    /// <param name="onConnected">Runs on a background thread with a message for the player.</param>
    public string OpenSetup(Action<string> onConnected)
    {
        CloseSetup();
        _server = new SetupServer(() => HasCredentials, async credentials =>
        {
            var result = await FetchAsync(credentials).ConfigureAwait(false);
            if (result.Success)
            {
                _file.Write(credentials); // Only after they worked.
                _credentials = credentials;
                onConnected(result.Message);
            }
            return result;
        }, () =>
        {
            _file.Delete();
            _credentials = null;
            onConnected("The Tuya account was forgotten. Your lights keep working.");
        }, _log);
        return _server.Address;
    }

    public void CloseSetup()
    {
        _server?.Dispose();
        _server = null;
    }

    private async Task<SetupResult> FetchAsync(TuyaCredentials credentials)
    {
        try
        {
            var devices = await TuyaCloud.GetDevicesAsync(credentials).ConfigureAwait(false);
            if (devices.Count == 0)
                return new SetupResult(false, "Signed in, but this project has no devices. Link your app account to the "
                    + "project, and check that the data center matches the region of your app account.");
            Book.Replace(devices);
            int lights = devices.Count(d => d.MayBeLight);
            _log($"Tuya account: {devices.Count} devices, {lights} may be lights.");
            return new SetupResult(true, $"Got {devices.Count} devices from Tuya, {lights} of them may be lights. "
                + "Scan to find new ones.");
        }
        catch (TuyaCloudException e)
        {
            _log($"Tuya refused the request: {e.Code} {e.Message}");
            return new SetupResult(false, $"{Explain(e.Code, e.Message)} Tuya says: {e.Message} (code {e.Code}).");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            _log($"Tuya could not be reached: {(e.InnerException ?? e).Message}");
            return new SetupResult(false, "Tuya could not be reached. Check your internet connection and try again.");
        }
        catch (Exception e)
        {
            _log($"Getting the devices failed: {e}");
            return new SetupResult(false, "Something went wrong. The game's log has the details.");
        }
    }

    private static string Explain(int code, string message) => code switch
    {
        _ when message.IndexOf("data center", StringComparison.OrdinalIgnoreCase) >= 0 =>
            "This data center is not open for your project. Choose the right one, here and in the project.",
        1004 => "The Access Secret does not seem to be right.",
        1005 or 2009 => "Tuya does not know this Access ID. Check it, and the data center.",
        1013 => "The clock of your PC is wrong.",
        28841002 => "The free period of the IoT Core service has ended. Renew it on Tuya's site.",
        28841001 or 28841101 or 28841105 or 28841106 => "The project may not use a service that is needed. Authorize IoT Core for it.",
        _ => "Tuya refused the request.",
    };
}
