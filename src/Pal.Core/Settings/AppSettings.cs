using System;
using Pal.Core.Exploration;

namespace Pal.Core.Settings;

/// <summary>Visibility policy for Android on-screen touch controls.</summary>
public enum TouchHudVisibility
{
    Auto,
    Hidden,
}

/// <summary>Viewport stretch mode used on Android landscape displays.</summary>
public enum MobileScaleMode
{
    Fractional,
    Integer,
}

/// <summary>Platform-independent audio preferences persisted under the <c>common</c> section.</summary>
public sealed record CommonSettings(
    double MasterVolume = 1.0,
    double BgmVolume = 1.0,
    double SfxVolume = 1.0,
    bool MusicMuted = false,
    bool SoundMuted = false)
{
    public static CommonSettings Default { get; } = new();

    public CommonSettings Normalize() => new(
        MasterVolume: NormalizeVolume(MasterVolume),
        BgmVolume: NormalizeVolume(BgmVolume),
        SfxVolume: NormalizeVolume(SfxVolume),
        MusicMuted: MusicMuted,
        SoundMuted: SoundMuted);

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

/// <summary>Desktop-specific preferences persisted under the <c>pc</c> section.</summary>
/// <param name="MovementMode">Null keeps the launch default until a player explicitly chooses a mode.</param>
public sealed record PcSettings(bool Fullscreen = false, ExplorationMovementMode? MovementMode = null)
{
    public static PcSettings Default { get; } = new();

    public void Deconstruct(out bool Fullscreen) => Fullscreen = this.Fullscreen;

    public PcSettings Normalize() => MovementMode is { } mode && !Enum.IsDefined(mode)
        ? this with { MovementMode = null } : this;
}

/// <summary>Android mobile preferences persisted under the <c>mobile</c> section.</summary>
public sealed record MobileSettings(
    TouchHudVisibility TouchHudVisibility = TouchHudVisibility.Auto,
    int TouchHudOpacity = 80,
    bool HapticsEnabled = true,
    MobileScaleMode ScaleMode = MobileScaleMode.Fractional,
    int TouchHudScalePercent = MobileSettings.DefaultTouchHudScalePercent)
{
    public const int DefaultTouchHudScalePercent = 100;

    public static MobileSettings Default { get; } = new();

    public static ReadOnlySpan<int> AllowedTouchHudOpacities => [40, 60, 80, 100];

    public static ReadOnlySpan<int> AllowedTouchHudScalePercents => [85, 100, 115, 130];

    public MobileSettings Normalize() => new(
        TouchHudVisibility: Enum.IsDefined(TouchHudVisibility) ? TouchHudVisibility : TouchHudVisibility.Auto,
        TouchHudOpacity: NormalizeTouchHudOpacity(TouchHudOpacity),
        HapticsEnabled: HapticsEnabled,
        ScaleMode: Enum.IsDefined(ScaleMode) ? ScaleMode : MobileScaleMode.Fractional,
        TouchHudScalePercent: NormalizeTouchHudScalePercent(TouchHudScalePercent));

    public static int NormalizeTouchHudOpacity(int opacity) => opacity switch
    {
        <= 50 => 40,
        <= 70 => 60,
        <= 90 => 80,
        _ => 100,
    };

    public static int NormalizeTouchHudScalePercent(int scalePercent) => scalePercent switch
    {
        <= 0 => DefaultTouchHudScalePercent,
        <= 92 => 85,
        <= 107 => 100,
        <= 122 => 115,
        _ => 130,
    };
}

/// <summary>Three-section application settings persisted in <c>user://settings.json</c>
/// independently of player save slots.</summary>
public sealed record AppSettings(
    CommonSettings Common,
    PcSettings Pc,
    MobileSettings Mobile)
{
    public static AppSettings Default { get; } = new(
        CommonSettings.Default,
        PcSettings.Default,
        MobileSettings.Default);

    public AppSettings Normalize() => new(
        Common: (Common ?? CommonSettings.Default).Normalize(),
        Pc: (Pc ?? PcSettings.Default).Normalize(),
        Mobile: (Mobile ?? MobileSettings.Default).Normalize());
}
