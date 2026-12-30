using System.Collections.Generic;
using System.Runtime.CompilerServices;
using IPA.Config.Stores;
using IPA.Config.Stores.Attributes;
using IPA.Config.Stores.Converters;

[assembly: InternalsVisibleTo(GeneratedStore.AssemblyVisibilityTarget)]

namespace TuyaSaber;

/// <summary>Stored in UserData\TuyaSaber.json.</summary>
internal class PluginConfig
{
    public virtual bool Enabled { get; set; } = true;

    /// <summary>0 to 1, for all lights together.</summary>
    public virtual float Brightness { get; set; } = 1f;

    /// <summary>0 shows the colors as the game has them; 1 makes them purer and the contrast stronger.</summary>
    public virtual float Intensity { get; set; } = 1f;

    /// <summary>The lights that the mod uses.</summary>
    [NonNullable]
    [UseConverter(typeof(ListConverter<LightConfig, CustomObjectConverter<LightConfig>>))]
    public virtual List<LightConfig> Lights { get; set; } = new();
}

internal class LightConfig
{
    public virtual string Name { get; set; } = "";

    public virtual string Id { get; set; } = "";

    public virtual string Address { get; set; } = "";

    public virtual string Version { get; set; } = "";

    public virtual bool Enabled { get; set; } = true;

    /// <summary>The parts of the stage to show: any of Back, Rings, Left, Right and Center, or All.</summary>
    public virtual string Zones { get; set; } = "All";

    /// <summary>Always on, in the color of the platform that the player stands on. Ignores the zones.</summary>
    public virtual bool Static { get; set; }

    /// <summary>28 for the bulbs, 27 for the strip and wall washers.</summary>
    public virtual int MusicDataPoint { get; set; } = 27;

    /// <summary>The most colors per second.</summary>
    public virtual int MaxRate { get; set; } = 4;

    /// <summary>In seconds. 0 follows every flash; higher values blend them into slow changes.</summary>
    public virtual float Smoothing { get; set; }

    /// <summary>0 to 1, for this light.</summary>
    public virtual float Brightness { get; set; } = 1f;

    /// <summary>The state of the light for the menu, as JSON data points. Empty leaves the light alone.</summary>
    public virtual string MenuPreset { get; set; } = "";

    /// <summary>The state of the light for when the game closes. Empty leaves the light alone.</summary>
    public virtual string ExitPreset { get; set; } = "";
}
