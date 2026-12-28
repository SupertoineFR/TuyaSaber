using System;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Rustuya;

/// <summary>How to reach a device.</summary>
public sealed class TuyaDeviceOptions
{
    /// <summary>Creates the options from the two values every device needs.</summary>
    public TuyaDeviceOptions(string deviceId, string localKey)
    {
        DeviceId = deviceId ?? throw new ArgumentNullException(nameof(deviceId));
        LocalKey = localKey ?? throw new ArgumentNullException(nameof(localKey));
    }

    /// <summary>The device id.</summary>
    public string DeviceId { get; }

    /// <summary>The 16-character local key. It changes when the device is paired again.</summary>
    public string LocalKey { get; }

    /// <summary>IP address or host name. Leave null to look it up, which needs a <see cref="TuyaDiscovery"/>.</summary>
    public string? Address { get; set; }

    /// <summary>
    /// Protocol version: "3.1" to "3.5". Leave null to use the one the device announces, which needs a
    /// <see cref="TuyaDiscovery"/>.
    /// </summary>
    public string? Version { get; set; }

    /// <summary>TCP port.</summary>
    public ushort Port { get; set; } = 6668;

    /// <summary>
    /// Set to true for "device22" devices, whose ids usually have 22 characters and which answer a normal
    /// status query with "data unvalid".
    /// </summary>
    public bool Device22 { get; set; }
}

/// <summary>Carries the JSON of a message that a device sent.</summary>
public sealed class TuyaMessageEventArgs : EventArgs
{
    internal TuyaMessageEventArgs(string json) => Json = json;

    /// <summary>
    /// The message as sent. Data points are under "dps", or under "data" and then "dps" on protocol 3.4 and
    /// 3.5. Some devices send plain error text, so this is not always valid JSON.
    /// </summary>
    public string Json { get; }
}

/// <summary>Tells why a connection was lost.</summary>
public sealed class TuyaDisconnectedEventArgs : EventArgs
{
    internal TuyaDisconnectedEventArgs(string? reason) => Reason = reason;

    /// <summary>The reason, if known.</summary>
    public string? Reason { get; }
}

/// <summary>
/// A connection to one Tuya device on the local network. It connects in the background and reconnects on its
/// own. All methods may be called from any thread.
/// </summary>
/// <remarks>
/// The synchronous methods block, so do not call them on a UI or game thread. The async methods run them on
/// the thread pool; await one before starting the next if the order matters.
/// </remarks>
public sealed class TuyaDevice : IDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    private readonly DeviceHandle _handle;
    private readonly object _gate = new();
    private Thread? _listener;
    private volatile bool _disposed;

    /// <summary>
    /// Starts connecting and returns at once. Use <see cref="WaitConnected"/> to find out whether it worked.
    /// </summary>
    /// <param name="options">How to reach the device.</param>
    /// <param name="discovery">
    /// Needed if the address or version is not set. Also speeds up reconnecting and follows address changes.
    /// </param>
    public TuyaDevice(TuyaDeviceOptions options, TuyaDiscovery? discovery = null)
    {
        if (options is null)
            throw new ArgumentNullException(nameof(options));
        Id = options.DeviceId;

        bool added = false;
        try
        {
            // The parameter can be null, which SafeHandle marshalling does not allow.
            discovery?.Handle.DangerousAddRef(ref added);
            int code = Native.rustuya_device_connect(
                Native.ToUtf8(options.DeviceId), Native.ToUtf8(options.LocalKey), Native.ToUtf8(options.Address),
                options.Port, Native.ToUtf8(options.Version), Native.ToUtf8(options.Device22 ? "device22" : null),
                added ? discovery!.Handle.DangerousGetHandle() : IntPtr.Zero, out _handle, out var err);
            Native.Check(code, err);
        }
        finally
        {
            if (added)
                discovery!.Handle.DangerousRelease();
        }
    }

    /// <summary>The device id.</summary>
    public string Id { get; }

    /// <summary>Whether the device is connected right now.</summary>
    public bool IsConnected => Native.rustuya_device_is_connected(_handle) != 0;

    /// <summary>The device sent a message, such as a changed data point. See <see cref="StartListening"/>.</summary>
    public event EventHandler<TuyaMessageEventArgs>? MessageReceived;

    /// <summary>The connection came up. See <see cref="StartListening"/>.</summary>
    public event EventHandler? Connected;

    /// <summary>
    /// The connection was lost, or the first attempt failed. Not repeated for further failed attempts.
    /// See <see cref="StartListening"/>.
    /// </summary>
    public event EventHandler<TuyaDisconnectedEventArgs>? Disconnected;

    /// <summary>
    /// Waits until the device is connected. On protocol 3.4 and 3.5 this also proves the local key; on older
    /// versions only <see cref="GetStatus"/> does.
    /// </summary>
    /// <exception cref="TuyaException">It did not connect in time, or the local key is wrong.</exception>
    public void WaitConnected(TimeSpan? timeout = null) =>
        Native.Check(
            Native.rustuya_device_wait_connected(_handle, Native.Millis(timeout ?? DefaultTimeout), out var err), err);

    /// <summary>Runs <see cref="WaitConnected"/> on the thread pool.</summary>
    public Task WaitConnectedAsync(TimeSpan? timeout = null) => Task.Run(() => WaitConnected(timeout));

    /// <summary>Asks the device for its data points.</summary>
    /// <returns>A JSON object keyed by data point id, such as <c>{"1":true,"2":50}</c>.</returns>
    /// <exception cref="TuyaException">The device did not answer in time, or the local key is wrong.</exception>
    public string GetStatus(TimeSpan? timeout = null)
    {
        int code = Native.rustuya_device_get_status(
            _handle, Native.Millis(timeout ?? DefaultTimeout), out var json, out var err);
        Native.Check(code, err);
        return Native.TakeString(json)!;
    }

    /// <summary>Runs <see cref="GetStatus"/> on the thread pool.</summary>
    public Task<string> GetStatusAsync(TimeSpan? timeout = null) => Task.Run(() => GetStatus(timeout));

    /// <summary>
    /// Sets several data points at once, given as a JSON object such as <c>{"1":true,"2":50}</c>. Waits up to
    /// 5 seconds for a connection, but not for the device to confirm the change.
    /// </summary>
    /// <exception cref="TuyaException">The JSON is invalid or the device is not connected.</exception>
    public void SetDps(string json)
    {
        if (json is null)
            throw new ArgumentNullException(nameof(json));
        Native.Check(Native.rustuya_device_set_dps(_handle, Native.ToUtf8(json)!, out var err), err);
    }

    /// <summary>Runs <see cref="SetDps"/> on the thread pool.</summary>
    public Task SetDpsAsync(string json) => Task.Run(() => SetDps(json));

    /// <summary>Sets a boolean data point, such as a switch. See <see cref="SetDps"/>.</summary>
    public void SetValue(int dp, bool value) => SetDps(Dp(dp, value ? "true" : "false"));

    /// <summary>Sets a numeric data point, such as a brightness. See <see cref="SetDps"/>.</summary>
    public void SetValue(int dp, long value) => SetDps(Dp(dp, value.ToString(CultureInfo.InvariantCulture)));

    /// <summary>Sets a text data point, such as a mode or color. See <see cref="SetDps"/>.</summary>
    public void SetValue(int dp, string value) => SetDps(Dp(dp, Quote(value)));

    /// <summary>Runs <see cref="SetValue(int, bool)"/> on the thread pool.</summary>
    public Task SetValueAsync(int dp, bool value) => Task.Run(() => SetValue(dp, value));

    /// <summary>Runs <see cref="SetValue(int, long)"/> on the thread pool.</summary>
    public Task SetValueAsync(int dp, long value) => Task.Run(() => SetValue(dp, value));

    /// <summary>Runs <see cref="SetValue(int, string)"/> on the thread pool.</summary>
    public Task SetValueAsync(int dp, string value) => Task.Run(() => SetValue(dp, value));

    /// <summary>Shows one color on the whole light (data points 21 and 24). See <see cref="SetDps"/>.</summary>
    public void SetColor(TuyaColor color) => SetDps("{\"21\":\"colour\",\"24\":\"" + color.ToHex() + "\"}");

    /// <summary>Runs <see cref="SetColor"/> on the thread pool.</summary>
    public Task SetColorAsync(TuyaColor color) => Task.Run(() => SetColor(color));

    /// <summary>
    /// Shows a color on some segments of an addressable light and leaves the others as they are (data point
    /// 61). The light switches to color mode by itself. See <see cref="SetDps"/>.
    /// </summary>
    /// <remarks>
    /// Some lights confirm this without supporting it, so check by eye that a light is really addressable.
    /// Lights process this slowly: about 10 calls per second is safe, and the tested strip dropped the
    /// connection at 30.
    /// </remarks>
    /// <param name="color">The color.</param>
    /// <param name="segmentCount">How many segments the light has, 1 to 127.</param>
    /// <param name="segments">The segments to change, counted from 0.</param>
    public void SetSegments(TuyaColor color, int segmentCount, params int[] segments) =>
        SetDps("{\"61\":\"" + SegmentData(color, segmentCount, segments) + "\"}");

    /// <summary>Runs <see cref="SetSegments"/> on the thread pool.</summary>
    public Task SetSegmentsAsync(TuyaColor color, int segmentCount, params int[] segments) =>
        Task.Run(() => SetSegments(color, segmentCount, segments));

    /// <summary>
    /// Starts raising the events. Attach the handlers first. They run on a background thread, one at a time;
    /// an exception that escapes one ends the process, as on any thread.
    /// </summary>
    public void StartListening()
    {
        lock (_gate)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(TuyaDevice));
            if (_listener is not null)
                return;
            _listener = new Thread(Listen) { IsBackground = true, Name = "Tuya " + Id };
            _listener.Start();
        }
    }

    private void Listen()
    {
        while (true)
        {
            int kind;
            string? text;
            try
            {
                int code = Native.rustuya_device_next_event(_handle, 1000, out kind, out var textPtr, out var err);
                Native.Check(code, err);
                text = Native.TakeString(textPtr);
            }
            catch (TuyaException e) when (e.Code == TuyaErrorCode.Closed)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            // Do not report the disconnect that Dispose causes.
            if (_disposed)
                return;

            switch (kind)
            {
                case Native.EventMessage:
                    MessageReceived?.Invoke(this, new TuyaMessageEventArgs(text!));
                    break;
                case Native.EventConnected:
                    Connected?.Invoke(this, EventArgs.Empty);
                    break;
                case Native.EventDisconnected:
                    Disconnected?.Invoke(this, new TuyaDisconnectedEventArgs(text));
                    break;
            }
        }
    }

    /// <summary>Disconnects. Calls in progress on other threads fail with <see cref="TuyaErrorCode.Closed"/>.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        Native.rustuya_device_close(_handle);
        _handle.Dispose();
    }

    private static string SegmentData(TuyaColor color, int segmentCount, int[] segments)
    {
        if (segmentCount is < 1 or > 127)
            throw new ArgumentOutOfRangeException(nameof(segmentCount), segmentCount, "Must be from 1 to 127.");
        if (segments is null)
            throw new ArgumentNullException(nameof(segments));
        if (segments.Length == 0 || segments.Length > segmentCount)
            throw new ArgumentException("Give at least one segment, and each only once.", nameof(segments));

        // The format is described in README.md under "Addressable lights".
        var data = new byte[12 + segments.Length];
        data[1] = 1;
        data[3] = (byte)segmentCount;
        data[4] = 1;
        WriteBigEndian(data, 5, color.Hue);
        WriteBigEndian(data, 7, color.Saturation);
        WriteBigEndian(data, 9, color.Brightness);
        data[11] = (byte)(0x80 | segments.Length);
        for (int i = 0; i < segments.Length; i++)
        {
            if (segments[i] < 0 || segments[i] >= segmentCount)
                throw new ArgumentOutOfRangeException(
                    nameof(segments), segments[i], $"Must be from 0 to {segmentCount - 1}.");
            data[12 + i] = (byte)segments[i];
        }
        return Convert.ToBase64String(data);
    }

    private static void WriteBigEndian(byte[] data, int offset, int value)
    {
        data[offset] = (byte)(value >> 8);
        data[offset + 1] = (byte)value;
    }

    private static string Dp(int dp, string json) =>
        "{\"" + dp.ToString(CultureInfo.InvariantCulture) + "\":" + json + "}";

    private static string Quote(string value)
    {
        if (value is null)
            throw new ArgumentNullException(nameof(value));
        var sb = new StringBuilder("\"");
        foreach (char c in value)
        {
            if (c is '"' or '\\')
                sb.Append('\\').Append(c);
            else if (c < ' ')
                sb.Append("\\u").Append(((int)c).ToString("x4"));
            else
                sb.Append(c);
        }
        return sb.Append('"').ToString();
    }
}
