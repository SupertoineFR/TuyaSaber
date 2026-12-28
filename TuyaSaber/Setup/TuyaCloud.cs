using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace TuyaSaber.Setup;

/// <summary>The access data of the player's cloud project on the Tuya developer platform.</summary>
internal sealed class TuyaCredentials
{
    public string AccessId { get; set; } = "";
    public string Secret { get; set; } = "";
    public string Region { get; set; } = "";
}

/// <summary>Tuya refused a request.</summary>
internal sealed class TuyaCloudException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>Reads the device list from Tuya's cloud. It never changes anything there.</summary>
internal sealed class TuyaCloud
{
    /// <summary>The data centers: a short code for the settings, the name on Tuya's site, and the server.</summary>
    public static readonly (string Code, string Name, string Host)[] Regions =
    {
        ("eu", "Central Europe", "openapi.tuyaeu.com"),
        ("we", "Western Europe", "openapi-weaz.tuyaeu.com"),
        ("us", "Western America", "openapi.tuyaus.com"),
        ("ue", "Eastern America", "openapi-ueaz.tuyaus.com"),
        ("cn", "China", "openapi.tuyacn.com"),
        ("in", "India", "openapi.tuyain.com"),
        ("sg", "Singapore", "openapi-sg.iotbing.com"),
    };

    private const int RequestTimeInvalid = 1013;
    private const int MaxPages = 40; // A stop in case the server never says that the list is complete.

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    private readonly TuyaCredentials _credentials;
    private readonly string _host;
    private string _token = "";
    private long _clockOffset;

    private TuyaCloud(TuyaCredentials credentials)
    {
        _credentials = credentials;
        _host = Regions.FirstOrDefault(r => r.Code == credentials.Region).Host
            ?? throw new ArgumentException("Choose a data center.");
    }

    /// <summary>Signs in and returns all devices that have a local key.</summary>
    /// <exception cref="TuyaCloudException">Tuya refused, for example because of a wrong secret.</exception>
    /// <exception cref="HttpRequestException">Tuya could not be reached.</exception>
    public static async Task<List<KnownDevice>> GetDevicesAsync(TuyaCredentials credentials)
    {
        var cloud = new TuyaCloud(credentials);
        await cloud.SignInAsync().ConfigureAwait(false);
        var devices = await cloud.ListAsync("/v1.0/iot-01/associated-users/devices", "devices",
            new SortedDictionary<string, string>(StringComparer.Ordinal) { ["size"] = "50" }).ConfigureAwait(false);

        // Some accounts only get the keys from the list of each user.
        if (devices.Any(d => Text(d, "local_key").Length == 0))
        {
            foreach (string user in devices.Select(d => Text(d, "uid")).Where(u => u.Length > 0).Distinct().ToList())
            {
                devices.AddRange(await cloud.ListAsync("/v1.3/iot-03/devices", "list",
                    new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["page_size"] = "75", ["source_id"] = user, ["source_type"] = "tuyaUser",
                    }).ConfigureAwait(false));
            }
        }

        // Devices behind a gateway have no connection of their own.
        return devices
            .Where(d => Text(d, "id").Length > 0 && Text(d, "local_key").Length > 0 && (bool?)d["sub"] != true)
            .GroupBy(d => Text(d, "id")).Select(g => g.First())
            .Select(d => new KnownDevice
            {
                Id = Text(d, "id"), Key = Text(d, "local_key"), Name = Text(d, "name"), Category = Text(d, "category"),
            })
            .ToList();
    }

    private async Task SignInAsync()
    {
        var query = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["grant_type"] = "1" };
        JToken result;
        try
        {
            result = await GetAsync("/v1.0/token", query).ConfigureAwait(false);
        }
        catch (TuyaCloudException e) when (e.Code == RequestTimeInvalid && _clockOffset != 0)
        {
            result = await GetAsync("/v1.0/token", query).ConfigureAwait(false); // Now with Tuya's clock.
        }
        _token = (string?)result["access_token"] ?? throw new TuyaCloudException(0, "Tuya sent no access token.");
    }

    private async Task<List<JObject>> ListAsync(string path, string field, SortedDictionary<string, string> query)
    {
        var devices = new List<JObject>();
        for (int page = 0; page < MaxPages; page++)
        {
            var result = await GetAsync(path, query).ConfigureAwait(false);
            devices.AddRange((result[field] as JArray ?? new JArray()).OfType<JObject>());
            string next = (string?)result["last_row_key"] ?? "";
            if ((bool?)result["has_more"] != true || next.Length == 0)
                break;
            query["last_row_key"] = next;
        }
        return devices;
    }

    private async Task<JToken> GetAsync(string path, SortedDictionary<string, string> query)
    {
        // Tuya signs the plain query, with its names in alphabetical order.
        string plain = path + "?" + string.Join("&", query.Select(q => q.Key + "=" + q.Value));
        string escaped = path + "?" + string.Join("&", query.Select(q => q.Key + "=" + Uri.EscapeDataString(q.Value)));
        string time = (Now() + _clockOffset).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string text = _credentials.AccessId + _token + time + "GET\n" + Hash("") + "\n\n" + plain;

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + _host + escaped);
        request.Headers.Add("client_id", _credentials.AccessId);
        request.Headers.Add("sign", Sign(text));
        request.Headers.Add("t", time);
        request.Headers.Add("sign_method", "HMAC-SHA256");
        if (_token.Length > 0)
            request.Headers.Add("access_token", _token);

        using var response = await Http.SendAsync(request).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        JObject answer;
        try
        {
            answer = JObject.Parse(body);
        }
        catch (Newtonsoft.Json.JsonException)
        {
            throw new HttpRequestException($"Tuya sent an unexpected answer (HTTP {(int)response.StatusCode}).");
        }
        if ((bool?)answer["success"] == true && answer["result"] is { } result)
            return result;
        int code = (int?)answer["code"] ?? 0;
        if (code == RequestTimeInvalid && (long?)answer["t"] is { } serverTime)
            _clockOffset = serverTime - Now();
        throw new TuyaCloudException(code, (string?)answer["msg"] ?? "Unknown error");
    }

    private string Sign(string text)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_credentials.Secret));
        return Hex(hmac.ComputeHash(Encoding.UTF8.GetBytes(text))).ToUpperInvariant();
    }

    private static string Hash(string text)
    {
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
    }

    private static string Hex(byte[] data) => string.Concat(data.Select(b => b.ToString("x2")));

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static string Text(JObject device, string name) => (string?)device[name] ?? "";
}
