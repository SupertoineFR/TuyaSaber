using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace TuyaSaber.Setup;

/// <summary>What the setup page shows after a try.</summary>
internal sealed class SetupResult(bool success, string message)
{
    [JsonProperty("success")]
    public bool Success { get; } = success;

    [JsonProperty("message")]
    public string Message { get; } = message;
}

/// <summary>
/// Serves the setup page to the browser on this PC. It listens on the local address only, and answers only to
/// addresses with its random code. It stops when the page was closed, or never opened.
/// </summary>
internal sealed class SetupServer : IDisposable
{
    private static readonly TimeSpan OpenTime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SilenceTime = TimeSpan.FromMinutes(3); // The page reports every 20 seconds.
    private const int MaxBody = 4096;

    private readonly HttpListener _listener = new();
    private readonly Func<bool> _hasAccount;
    private readonly Func<TuyaCredentials, Task<SetupResult>> _connect;
    private readonly Action _forget;
    private readonly Action<string> _log;
    private readonly string _host;
    private readonly string _path;
    private readonly Timer _timer;
    private readonly SemaphoreSlim _oneTry = new(1, 1);
    private volatile bool _disposed;

    public SetupServer(
        Func<bool> hasAccount, Func<TuyaCredentials, Task<SetupResult>> connect, Action forget, Action<string> log)
    {
        _hasAccount = hasAccount;
        _connect = connect;
        _forget = forget;
        _log = log;
        _host = "127.0.0.1:" + FreePort();
        _path = "/" + RandomCode() + "/";
        _listener.Prefixes.Add("http://" + _host + "/");
        _listener.Start();
        _timer = new Timer(_ => Dispose(), null, OpenTime, Timeout.InfiniteTimeSpan);
        Task.Run(ListenAsync);
        _log("The setup page is open.");
    }

    public string Address => "http://" + _host + _path;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Dispose();
        _listener.Close();
        _log("The setup page is closed.");
    }

    private async Task ListenAsync()
    {
        while (!_disposed)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception) when (_disposed)
            {
                return;
            }
            catch (Exception e)
            {
                _log($"The setup page stopped: {e.GetType().Name}: {e.Message}");
                Dispose();
                return;
            }
            _ = Task.Run(() => AnswerAsync(context));
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        try
        {
            var request = context.Request;
            string path = request.Url.AbsolutePath;
            // The host is checked so that no website can reach this server under a name of its own.
            if (request.RemoteEndPoint is not { } from || !IPAddress.IsLoopback(from.Address)
                || request.Headers["Host"] != _host || !path.StartsWith(_path, StringComparison.Ordinal))
            {
                Send(context, 404, "text/plain", "Not found");
                return;
            }
            try
            {
                _timer.Change(SilenceTime, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            string action = path.Substring(_path.Length);
            if (request.HttpMethod == "GET" && action.Length == 0)
            {
                SendPage(context);
                return;
            }
            // Browsers name the page that a request comes from. Only this page may send one.
            if (request.HttpMethod != "POST" || request.Headers["Origin"] != "http://" + _host
                || request.ContentType?.StartsWith("application/json", StringComparison.Ordinal) != true)
            {
                Send(context, 404, "text/plain", "Not found");
                return;
            }
            switch (action)
            {
                case "alive":
                    Send(context, 200, "application/json", "{}");
                    break;
                case "connect":
                    Send(context, 200, "application/json",
                        JsonConvert.SerializeObject(await ConnectAsync(request).ConfigureAwait(false)));
                    break;
                case "forget":
                    _forget();
                    Send(context, 200, "application/json",
                        JsonConvert.SerializeObject(new SetupResult(true, "The saved access data was deleted.")));
                    break;
                default:
                    Send(context, 404, "text/plain", "Not found");
                    break;
            }
        }
        catch (Exception e)
        {
            // No message, as it could quote what the player entered.
            if (!_disposed)
                _log($"The setup page had a problem: {e.GetType().Name}.");
            try
            {
                context.Response.Abort();
            }
            catch (Exception)
            {
                // The browser is gone already.
            }
        }
    }

    private async Task<SetupResult> ConnectAsync(HttpListenerRequest request)
    {
        var body = new byte[MaxBody + 1];
        int length = 0, read;
        while (length < body.Length
            && (read = await request.InputStream.ReadAsync(body, length, body.Length - length).ConfigureAwait(false)) > 0)
            length += read;
        if (length > MaxBody)
            return new SetupResult(false, "That is too long.");

        var credentials = JsonConvert.DeserializeObject<TuyaCredentials>(Encoding.UTF8.GetString(body, 0, length))
            ?? new TuyaCredentials();
        credentials.AccessId = (credentials.AccessId ?? "").Trim();
        credentials.Secret = (credentials.Secret ?? "").Trim();
        // They go into HTTP headers, so only plain characters may pass.
        if (!IsPlain(credentials.AccessId) || !IsPlain(credentials.Secret))
            return new SetupResult(false, "Enter the Access ID and the Access Secret. They only have letters and digits.");
        if (TuyaCloud.Regions.All(r => r.Code != credentials.Region))
            return new SetupResult(false, "Choose the data center of your project.");

        if (!await _oneTry.WaitAsync(0).ConfigureAwait(false))
            return new SetupResult(false, "Still busy with the last try.");
        try
        {
            return await _connect(credentials).ConfigureAwait(false);
        }
        finally
        {
            _oneTry.Release();
        }
    }

    private static bool IsPlain(string text) =>
        text.Length is > 0 and <= 128 && text.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9');

    private void SendPage(HttpListenerContext context)
    {
        string nonce = RandomCode();
        string regions = string.Concat(TuyaCloud.Regions.Select(r => $"<option value=\"{r.Code}\">{r.Name}</option>"));
        string page = Resource("page.html")
            .Replace("{{nonce}}", nonce)
            .Replace("{{regions}}", regions)
            .Replace("{{account}}", _hasAccount() ? "saved" : "none")
            .Replace("{{instructions}}", Resource("instructions.html"));
        context.Response.Headers["Content-Security-Policy"] =
            $"default-src 'none'; style-src 'nonce-{nonce}'; script-src 'nonce-{nonce}'; connect-src 'self'; "
            + "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        Send(context, 200, "text/html", page);
    }

    private static void Send(HttpListenerContext context, int status, string type, string text)
    {
        byte[] content = Encoding.UTF8.GetBytes(text);
        var response = context.Response;
        response.StatusCode = status;
        response.ContentType = type + "; charset=utf-8";
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.ContentLength64 = content.Length;
        response.OutputStream.Write(content, 0, content.Length);
        response.Close();
    }

    private static string Resource(string name)
    {
        using var stream = typeof(SetupServer).Assembly.GetManifestResourceStream("TuyaSaber.Setup." + name)
            ?? throw new FileNotFoundException(name);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static string RandomCode()
    {
        var data = new byte[24];
        using (var random = RandomNumberGenerator.Create())
            random.GetBytes(data);
        return string.Concat(data.Select(b => b.ToString("x2")));
    }
}
