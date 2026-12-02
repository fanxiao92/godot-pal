using System;
using System.IO;
using System.Text.Json;
using Godot;
using FileAccess = Godot.FileAccess;

namespace Pal.Game;

/// <summary>Desktop-layer user preferences persisted independently of player save slots
/// (M10-A11 #339 / Desktop Contract #3; shared with M10-A12 fullscreen toggle).</summary>
public sealed record DesktopSettings(
    double MasterVolume = 1.0,
    double BgmVolume = 1.0,
    double SfxVolume = 1.0,
    bool MusicMuted = false,
    bool SoundMuted = false,
    bool Fullscreen = false)
{
    public static DesktopSettings Default { get; } = new();

    public DesktopSettings Normalize() => new(
        MasterVolume: NormalizeVolume(MasterVolume),
        BgmVolume: NormalizeVolume(BgmVolume),
        SfxVolume: NormalizeVolume(SfxVolume),
        MusicMuted: MusicMuted,
        SoundMuted: SoundMuted,
        Fullscreen: Fullscreen);

    public int MasterVolumePercent => VolumeToPercent(MasterVolume);
    public int BgmVolumePercent => VolumeToPercent(BgmVolume);
    public int SfxVolumePercent => VolumeToPercent(SfxVolume);

    public static double NormalizeVolume(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) ? 1.0 : Math.Clamp(value, 0.0, 1.0);

    public static int VolumeToPercent(double volume) =>
        Math.Clamp((int)Math.Round(NormalizeVolume(volume) * 100.0, MidpointRounding.AwayFromZero), 0, 100);

    public static double PercentToVolume(int percent) =>
        Math.Clamp(percent, 0, 100) / 100.0;
}

/// <summary>Outcome of an atomic desktop-settings write: <see cref="Published"/> is true only
/// after temp write, byte-equal read-back, backup/rename publish, and published recheck all pass.</summary>
public sealed record DesktopSettingsWriteResult(bool Published, string? Reason);

/// <summary>M10-A11 (#339): Atomic <c>user://settings.json</c> persistence adapter in <c>Pal.Game</c>,
/// completely decoupled from <c>user://saves/slot*.json</c> and <c>PlayerSaveV2</c>.
/// Uses <c>temp → verify → backup/rename → verify → cleanup</c> following <see cref="PlayerSaveStorage"/>
/// so corrupt reads or failed writes preserve previous valid settings and never crash gameplay.</summary>
public sealed class DesktopSettingsStorage
{
    public const string DefaultPath = "user://settings.json";
    public const int MaxFileBytes = 64 * 1024;

    public string SettingsPath { get; }

    public static bool IsValidSettingsPath(string candidate) =>
        !string.IsNullOrEmpty(candidate)
        && candidate.StartsWith("user://", StringComparison.Ordinal)
        && candidate.Length > "user://".Length && candidate.Length <= 180
        && !candidate.EndsWith('/')
        && candidate.EndsWith(".json", StringComparison.Ordinal)
        && !candidate.Contains("..", StringComparison.Ordinal)
        && !candidate.Contains('\\')
        && candidate.IndexOf("://", 7, StringComparison.Ordinal) < 0;

    public DesktopSettingsStorage(string? settingsPath = null)
    {
        SettingsPath = string.IsNullOrEmpty(settingsPath) ? DefaultPath : settingsPath!;
        if (!IsValidSettingsPath(SettingsPath))
            throw new InvalidDataException("The desktop settings path must be one controlled relative user://*.json file.");
    }

    public bool Exists() => FileAccess.FileExists(SettingsPath);

    /// <summary>Loads desktop settings from <see cref="SettingsPath"/>, returning
    /// <paramref name="fallback"/> (or <see cref="DesktopSettings.Default"/>) when the file is
    /// missing, unreadable, over cap, or corrupt. Never throws on I/O or JSON errors.</summary>
    public DesktopSettings Load(DesktopSettings? fallback = null)
    {
        DesktopSettings safeFallback = (fallback ?? DesktopSettings.Default).Normalize();
        return TryLoad(out DesktopSettings loaded, out _) ? loaded : safeFallback;
    }

    /// <summary>Attempts to read and decode <see cref="SettingsPath"/> with a located failure reason.</summary>
    public bool TryLoad(out DesktopSettings settings, out string? reason)
    {
        settings = DesktopSettings.Default;
        if (!FileAccess.FileExists(SettingsPath))
        {
            reason = "missing";
            return false;
        }

        byte[]? bytes = ReadAllBounded(SettingsPath, out string? readReason);
        if (bytes is null)
        {
            reason = readReason ?? "read-failed";
            return false;
        }

        if (!TryDecode(bytes, out DesktopSettings decoded, out string? decodeReason))
        {
            reason = decodeReason ?? "corrupt-json";
            return false;
        }

        settings = decoded;
        reason = null;
        return true;
    }

    /// <summary>Atomically writes <paramref name="settings"/> via <c>temp → read-back verify →
    /// backup/rename publish → published verify → cleanup</c>. On any failure, preserves the previous
    /// valid settings file and returns a located failure reason without throwing.</summary>
    public DesktopSettingsWriteResult Save(DesktopSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        byte[] bytes = EncodeToUtf8(settings.Normalize());
        if (bytes.Length > MaxFileBytes)
            return new(false, "payload-over-cap");

        if (!EnsureParentDirectory())
            return new(false, "directory-create");

        string target = SettingsPath;
        string temp = target + ".tmp";
        string backup = target + ".bak";

        var writer = FileAccess.Open(temp, FileAccess.ModeFlags.Write);
        if (writer is null)
            return new(false, "temp-open");
        try { writer.StoreBuffer(bytes); }
        finally { writer.Close(); } // Deterministic flush/close without RefCounted Dispose (PAL0004).

        byte[]? written = ReadAllBounded(temp, out _);
        if (written is null)
        {
            TryRemoveOwnFile(temp);
            return new(false, "temp-readback");
        }
        if (!written.AsSpan().SequenceEqual(bytes))
        {
            TryRemoveOwnFile(temp);
            return new(false, "temp-mismatch");
        }

        bool hadTarget = FileAccess.FileExists(target);
        bool movedToBackup = false;
        if (hadTarget)
        {
            TryRemoveOwnFile(backup);
            if (!Rename(target, backup))
            {
                TryRemoveOwnFile(temp);
                return new(false, "backup-rename");
            }
            movedToBackup = true;
        }

        if (!Rename(temp, target))
        {
            if (movedToBackup && !Rename(backup, target))
                return new(false, "publish-restore-failed");
            TryRemoveOwnFile(temp);
            return new(false, "publish-rename");
        }

        byte[]? published = ReadAllBounded(target, out _);
        if (published is null || !published.AsSpan().SequenceEqual(bytes))
        {
            TryRemoveOwnFile(target);
            if (movedToBackup && !Rename(backup, target))
                return new(false, "publish-verify-restore-failed");
            return new(false, "publish-verify");
        }

        if (movedToBackup)
            TryRemoveOwnFile(backup);

        return new(true, null);
    }

    public static byte[] EncodeToUtf8(DesktopSettings settings)
    {
        DesktopSettings normalized = settings.Normalize();
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("masterVolume", Math.Round(normalized.MasterVolume, 4));
            writer.WriteNumber("bgmVolume", Math.Round(normalized.BgmVolume, 4));
            writer.WriteNumber("sfxVolume", Math.Round(normalized.SfxVolume, 4));
            writer.WriteBoolean("musicMuted", normalized.MusicMuted);
            writer.WriteBoolean("soundMuted", normalized.SoundMuted);
            writer.WriteBoolean("fullscreen", normalized.Fullscreen);
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    public static bool TryDecode(ReadOnlySpan<byte> bytes, out DesktopSettings settings, out string? reason)
    {
        settings = DesktopSettings.Default;
        if (bytes.IsEmpty || bytes.Length > MaxFileBytes)
        {
            reason = bytes.IsEmpty ? "empty-file" : "over-cap";
            return false;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(bytes.ToArray());
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                reason = "root-not-object";
                return false;
            }

            JsonElement root = doc.RootElement;
            if (!TryReadVolume(root, "masterVolume", 1.0, out double master, out reason)
                || !TryReadVolume(root, "bgmVolume", 1.0, out double bgm, out reason)
                || !TryReadVolume(root, "sfxVolume", 1.0, out double sfx, out reason)
                || !TryReadBool(root, "musicMuted", false, out bool musicMuted, out reason)
                || !TryReadBool(root, "soundMuted", false, out bool soundMuted, out reason)
                || !TryReadBool(root, "fullscreen", false, out bool fullscreen, out reason))
            {
                return false;
            }

            settings = new DesktopSettings(master, bgm, sfx, musicMuted, soundMuted, fullscreen).Normalize();
            reason = null;
            return true;
        }
        catch (JsonException)
        {
            reason = "invalid-json";
            return false;
        }
    }

    private static bool TryReadVolume(JsonElement root, string name, double defaultValue, out double value, out string? reason)
    {
        value = defaultValue;
        reason = null;
        if (!root.TryGetProperty(name, out JsonElement prop))
            return true;
        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetDouble(out double parsed)
            || double.IsNaN(parsed) || double.IsInfinity(parsed))
        {
            reason = $"invalid-{name}";
            return false;
        }
        value = Math.Clamp(parsed, 0.0, 1.0);
        return true;
    }

    private static bool TryReadBool(JsonElement root, string name, bool defaultValue, out bool value, out string? reason)
    {
        value = defaultValue;
        reason = null;
        if (!root.TryGetProperty(name, out JsonElement prop))
            return true;
        if (prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            reason = $"invalid-{name}";
            return false;
        }
        value = prop.GetBoolean();
        return true;
    }

    private bool EnsureParentDirectory()
    {
        int lastSlash = SettingsPath.LastIndexOf('/');
        if (lastSlash <= "user://".Length - 1)
            return true; // Directly under user:// root
        string dir = SettingsPath[..lastSlash];
        if (DirAccess.DirExistsAbsolute(dir))
            return true;
        _ = DirAccess.MakeDirRecursiveAbsolute(dir);
        return DirAccess.DirExistsAbsolute(dir);
    }

    private static byte[]? ReadAllBounded(string path, out string? reason)
    {
        reason = null;
        if (!FileAccess.FileExists(path))
        {
            reason = "missing";
            return null;
        }

        var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
        if (file is null)
        {
            reason = "open-failed";
            return null;
        }
        try
        {
            ulong length = file.GetLength();
            if (length > (ulong)MaxFileBytes)
            {
                reason = "over-cap";
                return null;
            }
            return length == 0 ? [] : file.GetBuffer(checked((long)length));
        }
        finally { file.Close(); }
    }

    private static void TryRemoveOwnFile(string path)
    {
        if (FileAccess.FileExists(path))
            _ = DirAccess.RemoveAbsolute(path);
    }

    private static bool Rename(string from, string to) => DirAccess.RenameAbsolute(from, to) == Error.Ok;
}
