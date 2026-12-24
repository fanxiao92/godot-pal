using System;
using System.IO;
using Godot;
using Pal.Core.Exploration;
using Pal.Core.Settings;
using FileAccess = Godot.FileAccess;

namespace Pal.Game;

/// <summary>Application-layer user preferences persisted independently of player save slots
/// (<c>common</c> audio + <c>pc</c> fullscreen/movement + <c>mobile</c> touch/scaling sections in <c>user://settings.json</c>).</summary>
public sealed record DesktopSettings
{
    public double MasterVolume { get; init; } = 1.0;
    public double BgmVolume { get; init; } = 1.0;
    public double SfxVolume { get; init; } = 1.0;
    public bool MusicMuted { get; init; }
    public bool SoundMuted { get; init; }
    public bool Fullscreen { get; init; }
    public ExplorationMovementMode? MovementMode { get; init; }
    public MobileSettings Mobile { get; init; } = MobileSettings.Default;

    public DesktopSettings(
        double MasterVolume = 1.0,
        double BgmVolume = 1.0,
        double SfxVolume = 1.0,
        bool MusicMuted = false,
        bool SoundMuted = false,
        bool Fullscreen = false,
        MobileSettings? Mobile = null,
        ExplorationMovementMode? MovementMode = null)
    {
        this.MasterVolume = MasterVolume;
        this.BgmVolume = BgmVolume;
        this.SfxVolume = SfxVolume;
        this.MusicMuted = MusicMuted;
        this.SoundMuted = SoundMuted;
        this.Fullscreen = Fullscreen;
        this.MovementMode = MovementMode;
        this.Mobile = Mobile ?? MobileSettings.Default;
    }

    public static DesktopSettings Default { get; } = new();

    public CommonSettings Common => new(MasterVolume, BgmVolume, SfxVolume, MusicMuted, SoundMuted);
    public PcSettings Pc => new(Fullscreen, MovementMode);

    public AppSettings ToAppSettings() => new AppSettings(Common, Pc, Mobile).Normalize();

    public static DesktopSettings FromAppSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AppSettings normalized = settings.Normalize();
        return new DesktopSettings(
            MasterVolume: normalized.Common.MasterVolume,
            BgmVolume: normalized.Common.BgmVolume,
            SfxVolume: normalized.Common.SfxVolume,
            MusicMuted: normalized.Common.MusicMuted,
            SoundMuted: normalized.Common.SoundMuted,
            Fullscreen: normalized.Pc.Fullscreen,
            MovementMode: normalized.Pc.MovementMode,
            Mobile: normalized.Mobile);
    }

    public DesktopSettings Normalize() => new(
        MasterVolume: NormalizeVolume(MasterVolume),
        BgmVolume: NormalizeVolume(BgmVolume),
        SfxVolume: NormalizeVolume(SfxVolume),
        MusicMuted: MusicMuted,
        SoundMuted: SoundMuted,
        Fullscreen: Fullscreen,
        MovementMode: Pc.Normalize().MovementMode,
        Mobile: (Mobile ?? MobileSettings.Default).Normalize());

    public int MasterVolumePercent => VolumeToPercent(MasterVolume);
    public int BgmVolumePercent => VolumeToPercent(BgmVolume);
    public int SfxVolumePercent => VolumeToPercent(SfxVolume);

    public static double NormalizeVolume(double value) => CommonSettings.NormalizeVolume(value);

    public static int VolumeToPercent(double volume) => CommonSettings.VolumeToPercent(volume);

    public static double PercentToVolume(int percent) => CommonSettings.PercentToVolume(percent);
}

/// <summary>Outcome of an atomic settings write: <see cref="Published"/> is true only
/// after temp write, byte-equal read-back, backup/rename publish, and published recheck all pass.</summary>
public sealed record DesktopSettingsWriteResult(bool Published, string? Reason);

/// <summary>Atomic <c>user://settings.json</c> persistence adapter in <c>Pal.Game</c>,
/// completely decoupled from <c>user://saves/slot*.json</c> and <c>PlayerSaveV2</c>.
/// Uses <c>temp → verify → backup/rename → verify → cleanup</c> following <see cref="PlayerSaveStorage"/>
/// so corrupt reads or failed writes preserve previous valid settings and never crash gameplay.</summary>
public sealed class DesktopSettingsStorage
{
    public const string DefaultPath = "user://settings.json";
    public const int MaxFileBytes = AppSettingsJson.MaxFileBytes;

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

    /// <summary>Loads settings from <see cref="SettingsPath"/>, returning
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
        ArgumentNullException.ThrowIfNull(settings);
        return AppSettingsJson.EncodeToUtf8(settings.ToAppSettings());
    }

    public static bool TryDecode(ReadOnlySpan<byte> bytes, out DesktopSettings settings, out string? reason)
    {
        if (!AppSettingsJson.TryDecode(bytes, out AppSettings decoded, out reason))
        {
            settings = DesktopSettings.Default;
            return false;
        }

        settings = DesktopSettings.FromAppSettings(decoded);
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
