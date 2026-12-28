using System;
using System.Collections.Generic;
using HarmonyLib;
using IPA.Loader;
using UnityEngine;

namespace TuyaSaber;

/// <summary>
/// Chroma can color every lamp on its own. It then sets the lamps directly instead of through the game's
/// <see cref="LightWithIdManager"/>, so this keeps the last color of each lamp.
/// </summary>
internal static class ChromaHook
{
    /// <summary>Only used on the main thread.</summary>
    public static Dictionary<ILightWithId, Color> Lamps { get; } = new();

    public static void Install(IPA.Logging.Logger log)
    {
        var chroma = PluginManager.GetPluginFromId("Chroma")?.Assembly;
        if (chroma is null)
            return;
        try
        {
            var method = AccessTools.Method(chroma.GetType("Chroma.Lighting.ChromaIDColorTween", true), "SetColor")
                ?? throw new MissingMethodException("ChromaIDColorTween.SetColor");
            new Harmony("TuyaSaber.Chroma").Patch(
                method, postfix: new HarmonyMethod(typeof(ChromaHook), nameof(AfterSetColor)));
            log.Info("Reading light colors from Chroma.");
        }
        catch (Exception e)
        {
            log.Error($"This version of Chroma is not supported, so most light effects will be missing. {e}");
        }
    }

    // Four underscores: Harmony's prefix of three, and the field _lightWithId.
    private static void AfterSetColor(ILightWithId ____lightWithId, Color color) => Lamps[____lightWithId] = color;
}
