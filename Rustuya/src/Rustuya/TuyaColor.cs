using System;

namespace Rustuya;

/// <summary>A color as Tuya lights use it.</summary>
public readonly struct TuyaColor
{
    /// <summary>Creates a color.</summary>
    /// <param name="hue">0 to 360: 0 is red, 120 green, 240 blue.</param>
    /// <param name="saturation">0 (white) to 1000 (full color).</param>
    /// <param name="brightness">0 to 1000.</param>
    public TuyaColor(int hue, int saturation = 1000, int brightness = 1000)
    {
        Hue = InRange(hue, 360, nameof(hue));
        Saturation = InRange(saturation, 1000, nameof(saturation));
        Brightness = InRange(brightness, 1000, nameof(brightness));
    }

    /// <summary>0 to 360.</summary>
    public int Hue { get; }

    /// <summary>0 to 1000.</summary>
    public int Saturation { get; }

    /// <summary>0 to 1000.</summary>
    public int Brightness { get; }

    /// <summary>Converts from red, green and blue.</summary>
    public static TuyaColor FromRgb(byte red, byte green, byte blue)
    {
        int max = Math.Max(red, Math.Max(green, blue));
        int range = max - Math.Min(red, Math.Min(green, blue));
        double hue = 0;
        if (range > 0)
        {
            if (max == red)
                hue = 60.0 * (green - blue) / range;
            else if (max == green)
                hue = 120 + 60.0 * (blue - red) / range;
            else
                hue = 240 + 60.0 * (red - green) / range;
            if (hue < 0)
                hue += 360;
        }
        double saturation = max == 0 ? 0 : 1000.0 * range / max;
        return new TuyaColor(
            (int)Math.Round(hue), (int)Math.Round(saturation), (int)Math.Round(1000.0 * max / 255));
    }

    /// <summary>Four hex digits each for hue, saturation and brightness.</summary>
    internal string ToHex() => Hue.ToString("x4") + Saturation.ToString("x4") + Brightness.ToString("x4");

    private static int InRange(int value, int max, string name) =>
        value >= 0 && value <= max
            ? value
            : throw new ArgumentOutOfRangeException(name, value, $"Must be from 0 to {max}.");
}
