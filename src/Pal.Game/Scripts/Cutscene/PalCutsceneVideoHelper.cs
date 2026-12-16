using System;
using System.IO;
using Godot;
using Pal.Game.Resources;

namespace Pal.Game.Cutscene;

/// <summary>Optional WIN95 AVI (1..6.avi -> prepared 1..6.ogv VideoStreamTheora) runtime resolver (M9-9 #314).
/// Offline AVI->OGV transcoding lives exclusively in `make assets-prepare` (`Pal.Build assets prepare --domain cutscene-videos`).
/// Gracefully returns false whenever prepared OGV files are missing or running under --headless,
/// allowing seamless fallback to built-in RNG/FBP/Splash cutscenes.</summary>
public static class PalCutsceneVideoHelper
{
    public static readonly string[] KnownAviNames = ["1.avi", "2.avi", "3.avi", "4.avi", "5.avi", "6.avi"];

    /// <summary>Returns true when the current Godot runtime is running with the headless display server.</summary>
    public static bool IsHeadless() =>
        DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase);

    /// <summary>Attempts to resolve and load a prepared .ogv VideoStreamTheora for the given AVI name (e.g. "1.avi").
    /// Always returns false in --headless mode, when videoDirectory is unset, or when the .ogv is absent.</summary>
    public static bool TryResolveVideoStream(
        string aviName,
        string? videoDirectory,
        out string? resolvedUri,
        out VideoStreamTheora? stream)
    {
        resolvedUri = null;
        stream = null;

        if (IsHeadless() || string.IsNullOrWhiteSpace(aviName) || string.IsNullOrWhiteSpace(videoDirectory))
            return false;

        string? normalizedOgv = MapAviNameToOgvFileName(aviName);
        if (normalizedOgv is null)
            return false;

        string candidateUri = videoDirectory.TrimEnd('/') + "/" + normalizedOgv;
        try
        {
            NativeContentDependencies.ValidateUri(candidateUri);
        }
        catch (InvalidDataException)
        {
            return false;
        }

        if (!ResourceLoader.Exists(candidateUri))
            return false;

        if (ResourceLoader.Load(candidateUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) is not VideoStreamTheora loaded)
            return false;

        resolvedUri = candidateUri;
        stream = loaded;
        return true;
    }

    /// <summary>Maps an allowlisted WIN95 AVI filename ("1.avi".."6.avi", case-insensitive) to "1.ogv".."6.ogv".</summary>
    public static string? MapAviNameToOgvFileName(string aviName)
    {
        if (string.IsNullOrWhiteSpace(aviName))
            return null;
        string trimmed = Path.GetFileName(aviName.Trim());
        for (int i = 0; i < KnownAviNames.Length; i++)
        {
            if (string.Equals(trimmed, KnownAviNames[i], StringComparison.OrdinalIgnoreCase))
                return $"{i + 1}.ogv";
        }
        return null;
    }
}
