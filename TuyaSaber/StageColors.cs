using System;
using Rustuya;

namespace TuyaSaber;

/// <summary>Parts of the stage.</summary>
[Flags]
internal enum Zones
{
    None = 0,
    Back = 1,
    Rings = 2,
    Left = 4,
    Right = 8,
    Center = 16,
    All = Back | Rings | Left | Right | Center,
}

/// <summary>A color with brightness included: red, green and blue from 0 to 1.</summary>
internal readonly struct Rgb(float r, float g, float b)
{
    public readonly float R = r, G = g, B = b;

    public Rgb MoveTowards(Rgb target, float share) =>
        new(R + (target.R - R) * share, G + (target.G - G) * share, B + (target.B - B) * share);

    public float Level => Math.Max(R, Math.Max(G, B));

    /// <summary>The same color at full brightness. Black stays black.</summary>
    public Rgb AtFullLevel()
    {
        float max = Level;
        return max > 0 ? new Rgb(R / max, G / max, B / max) : default;
    }

    /// <summary>The largest difference in one channel.</summary>
    public float DistanceTo(Rgb other) =>
        Math.Max(Math.Abs(R - other.R), Math.Max(Math.Abs(G - other.G), Math.Abs(B - other.B)));

    /// <summary>
    /// Makes the color purer and the contrast stronger. White stays white.
    /// </summary>
    /// <param name="intensity">0 changes nothing, 1 is the full effect.</param>
    /// <param name="peak">The level that becomes full brightness.</param>
    public Rgb Intensify(float intensity, float peak)
    {
        float max = Level;
        if (!(max > 0))
            return default;
        float saturation = 1 - Math.Min(R, Math.Min(G, B)) / max;
        float pale = 1 - saturation;
        float purer = saturation + (1 - pale * pale * pale - saturation) * intensity;
        float spread = saturation > 0 ? purer / saturation : 1;
        float strong = (float)Math.Pow(Math.Min(1, max / peak), 1.3);
        float level = max + (strong - max) * intensity;
        return new Rgb(Channel(R), Channel(G), Channel(B));

        float Channel(float value) => level * Math.Max(0, 1 - (1 - value / max) * spread);
    }

    public TuyaColor ToTuya(float brightness)
    {
        float max = Math.Max(R, Math.Max(G, B));
        if (!(max > 0))
            return new TuyaColor(0, 0, 0);
        // Hue and saturation come from the color at full brightness, so that they stay exact in the dark.
        var full = TuyaColor.FromRgb(ToByte(R / max), ToByte(G / max), ToByte(B / max));
        int level = (int)Math.Round(1000 * Math.Min(1f, max * brightness));
        return new TuyaColor(full.Hue, full.Saturation, level < 10 ? 0 : level);
    }

    private static byte ToByte(float value) => (byte)Math.Round(255 * Math.Max(0f, Math.Min(1f, value)));
}

/// <summary>Sums up the many lamps of the stage into one color per zone. Has no Unity types, to be testable.</summary>
internal sealed class StageColors
{
    private const int ZoneCount = 5;

    // Faint stages are not amplified beyond this.
    private const float LowestPeak = 0.35f;

    private readonly Sum[] _sums = new Sum[ZoneCount];
    private readonly float[] _levels = new float[ZoneCount];
    private readonly float[] _usual = new float[ZoneCount];

    /// <summary>The brightest level of the last while.</summary>
    public float Peak { get; private set; } = LowestPeak;

    public void Clear() => Array.Clear(_sums, 0, ZoneCount);

    /// <summary>Adds a lamp. The game uses alpha as brightness, and values may be above 1.</summary>
    public void Add(Zones zone, float r, float g, float b, float a)
    {
        r = Math.Max(0, r);
        g = Math.Max(0, g);
        b = Math.Max(0, b);
        float max = Math.Max(r, Math.Max(g, b));
        float level = Math.Max(0, Math.Min(1, max * a));
        if (float.IsNaN(level))
            return;
        for (int i = 0; i < ZoneCount; i++)
        {
            if (((int)zone & (1 << i)) == 0)
                continue;
            ref var sum = ref _sums[i];
            sum.Count++;
            if (level <= 0)
                continue;
            float scale = level / max;
            sum.R += r * scale;
            sum.G += g * scale;
            sum.B += b * scale;
            sum.Squares += level * level;
        }
    }

    /// <summary>Call this once per frame, after all lamps were added and before <see cref="Mix"/>.</summary>
    public void Update(float seconds)
    {
        float follow = 1 - (float)Math.Exp(-seconds / 0.4);
        float peak = Peak * (float)Math.Exp(-seconds / 20);
        for (int i = 0; i < ZoneCount; i++)
        {
            ref var sum = ref _sums[i];
            // The root mean square: equal lamps keep their brightness, and a few lit lamps still show.
            _levels[i] = sum.Count == 0 ? 0 : (float)Math.Sqrt(sum.Squares / sum.Count);
            _usual[i] += (_levels[i] - _usual[i]) * follow;
            peak = Math.Max(peak, _levels[i]);
        }
        Peak = Math.Max(LowestPeak, peak);
    }

    /// <summary>
    /// The color of some zones together. The brightest zone sets the brightness. The color is mostly that of
    /// the zone with the most action: a zone that just lit up wins over one that has been on for a while.
    /// </summary>
    public Rgb Mix(Zones zones)
    {
        float r = 0, g = 0, b = 0, brightest = 0;
        for (int i = 0; i < ZoneCount; i++)
        {
            ref var sum = ref _sums[i];
            if (((int)zones & (1 << i)) == 0 || sum.Squares <= 0)
                continue;
            float level = _levels[i];
            float action = level + 2 * Math.Max(0, level - _usual[i]);
            float max = Math.Max(sum.R, Math.Max(sum.G, sum.B));
            float weight = (float)Math.Pow(action, 8) / max; // The high power avoids muddy mixes.
            r += sum.R * weight;
            g += sum.G * weight;
            b += sum.B * weight;
            brightest = Math.Max(brightest, level);
        }
        float top = Math.Max(r, Math.Max(g, b));
        if (top <= 0)
            return default;
        float factor = brightest / top;
        return new Rgb(r * factor, g * factor, b * factor);
    }

    private struct Sum
    {
        public float R, G, B, Squares;
        public int Count;
    }
}
