using System;
using System.Diagnostics;
using System.Threading;

namespace Rustuya;

/// <summary>
/// Streams colors to a light in music mode, which is made for fast changes. The whole light shows one color.
/// </summary>
/// <remarks>
/// Colors are sent on a background thread, no faster than the given rate. If they come in faster, only the
/// newest is sent, so a slow light does not fall behind. Lost connections are handled: streaming goes on with
/// the newest color once the light is back.
/// </remarks>
public sealed class TuyaMusicMode : IDisposable
{
    /// <summary>The data point that the tested bulbs use.</summary>
    public const int BulbDataPoint = 28;

    /// <summary>The data point that the tested LED strip and wall washers use.</summary>
    public const int StripDataPoint = 27;

    // Gives the light time to change mode, so that it does not miss the first color.
    private static readonly TimeSpan ModeChangeTime = TimeSpan.FromMilliseconds(250);

    private readonly TuyaDevice _device;
    private readonly int _dataPoint;
    private readonly TimeSpan _interval;
    private readonly object _gate = new();
    private readonly Thread _sender;
    private TuyaColor? _next;
    private bool _disposed;

    /// <summary>Switches the light to music mode and returns at once.</summary>
    /// <param name="device">The light. It is not disposed with this object.</param>
    /// <param name="dataPoint"><see cref="BulbDataPoint"/> or <see cref="StripDataPoint"/>.</param>
    /// <param name="maxRate">The most colors to send per second, 1 to 100. README.md lists what lights can take.</param>
    public TuyaMusicMode(TuyaDevice device, int dataPoint, int maxRate)
    {
        if (maxRate is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(maxRate), maxRate, "Must be from 1 to 100.");
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _dataPoint = dataPoint;
        _interval = TimeSpan.FromSeconds(1.0 / maxRate);
        _sender = new Thread(Send) { IsBackground = true, Name = "Tuya music " + device.Id };
        _sender.Start();
    }

    /// <summary>Shows a color as soon as the rate allows. Never blocks, so it can be called from a game loop.</summary>
    public void SetColor(TuyaColor color)
    {
        lock (_gate)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(TuyaMusicMode));
            _next = color;
            Monitor.Pulse(_gate);
        }
    }

    /// <summary>
    /// Stops streaming. The light stays in music mode with its last color; use
    /// <see cref="TuyaDevice.SetColor"/> or another mode to leave it.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            Monitor.Pulse(_gate);
        }
    }

    private void Send()
    {
        var clock = Stopwatch.StartNew();
        var due = TimeSpan.Zero;
        bool modeSet = false;
        while (true)
        {
            try
            {
                if (!modeSet)
                {
                    _device.WaitConnected();
                    _device.SetValue(21, "music");
                    modeSet = true;
                    due = clock.Elapsed + ModeChangeTime;
                }
                if (!Take(clock, due, out var color))
                    return;
                if (color is not { } next)
                {
                    modeSet = false;
                    continue;
                }
                // Counting from the due time keeps the rate exact although waits run a little long.
                var now = clock.Elapsed;
                due = now - due > _interval ? now + _interval : due + _interval;
                try
                {
                    // 0 for a direct change, the color, then white brightness and temperature.
                    _device.SetValue(_dataPoint, "0" + next.ToHex() + "00000000");
                }
                catch (TuyaException)
                {
                    lock (_gate)
                        _next ??= next;
                    throw;
                }
            }
            catch (TuyaException e) when (e.Code != TuyaErrorCode.Closed)
            {
                // Not connected. The light may have restarted, so set the mode again.
                modeSet = false;
                lock (_gate)
                {
                    if (_disposed)
                        return;
                    Monitor.Wait(_gate, 100);
                }
            }
            catch (Exception e) when (e is TuyaException or ObjectDisposedException)
            {
                return; // The device was disposed.
            }
        }
    }

    /// <summary>
    /// Waits for a color and for the due time. The color is null if the connection was lost, as the light may
    /// then have restarted in another mode. Returns false once disposed.
    /// </summary>
    private bool Take(Stopwatch clock, TimeSpan due, out TuyaColor? color)
    {
        color = null;
        lock (_gate)
        {
            while (!_disposed)
            {
                if (!_device.IsConnected)
                    return true;
                var wait = due - clock.Elapsed;
                if (wait > TimeSpan.Zero)
                    Monitor.Wait(_gate, wait + TimeSpan.FromMilliseconds(1));
                else if (_next is null)
                    Monitor.Wait(_gate, 200); // Wakes up to check the connection.
                else
                {
                    color = _next;
                    _next = null;
                    return true;
                }
            }
            return false;
        }
    }
}
