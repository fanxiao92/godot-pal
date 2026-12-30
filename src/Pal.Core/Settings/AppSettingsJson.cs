using System;
using System.IO;
using System.Text.Json;
using Pal.Core.Exploration;

namespace Pal.Core.Settings;

/// <summary>Pure-.NET UTF-8 JSON codec for three-section <see cref="AppSettings"/> (<c>common</c> / <c>pc</c> / <c>mobile</c>)
/// with lossless backward-compatible migration from legacy flat <c>settings.json</c> files.</summary>
public static class AppSettingsJson
{
    public const int MaxFileBytes = 64 * 1024;

    public static byte[] EncodeToUtf8(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AppSettings normalized = settings.Normalize();

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();

            writer.WriteStartObject("common");
            writer.WriteNumber("masterVolume", Math.Round(normalized.Common.MasterVolume, 4));
            writer.WriteNumber("bgmVolume", Math.Round(normalized.Common.BgmVolume, 4));
            writer.WriteNumber("sfxVolume", Math.Round(normalized.Common.SfxVolume, 4));
            writer.WriteBoolean("musicMuted", normalized.Common.MusicMuted);
            writer.WriteBoolean("soundMuted", normalized.Common.SoundMuted);
            writer.WriteEndObject();

            writer.WriteStartObject("pc");
            writer.WriteBoolean("fullscreen", normalized.Pc.Fullscreen);
            if (normalized.Pc.MovementMode is { } mode)
                writer.WriteString("movementMode", mode == ExplorationMovementMode.Smooth ? "smooth" : "classic");
            writer.WriteEndObject();

            writer.WriteStartObject("mobile");
            writer.WriteString("touchHudVisibility", FormatTouchHudVisibility(normalized.Mobile.TouchHudVisibility));
            writer.WriteNumber("touchHudOpacity", normalized.Mobile.TouchHudOpacity);
            writer.WriteNumber("touchHudScalePercent", normalized.Mobile.TouchHudScalePercent);
            writer.WriteBoolean("hapticsEnabled", normalized.Mobile.HapticsEnabled);
            writer.WriteString("scaleMode", FormatScaleMode(normalized.Mobile.ScaleMode));
            writer.WriteEndObject();

            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    public static bool TryDecode(ReadOnlySpan<byte> bytes, out AppSettings settings, out string? reason)
    {
        settings = AppSettings.Default;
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
            bool hasCommon = root.TryGetProperty("common", out JsonElement commonElem);
            bool hasPc = root.TryGetProperty("pc", out JsonElement pcElem);
            bool hasMobile = root.TryGetProperty("mobile", out JsonElement mobileElem);

            if (hasCommon || hasPc || hasMobile)
                return TryDecodeThreeSection(hasCommon, commonElem, hasPc, pcElem, hasMobile, mobileElem, out settings, out reason);

            return TryDecodeLegacyFlat(root, out settings, out reason);
        }
        catch (JsonException)
        {
            reason = "invalid-json";
            return false;
        }
    }

    private static bool TryDecodeThreeSection(
        bool hasCommon,
        JsonElement commonElem,
        bool hasPc,
        JsonElement pcElem,
        bool hasMobile,
        JsonElement mobileElem,
        out AppSettings settings,
        out string? reason)
    {
        settings = AppSettings.Default;

        CommonSettings common = CommonSettings.Default;
        if (hasCommon)
        {
            if (commonElem.ValueKind != JsonValueKind.Object)
            {
                reason = "invalid-common";
                return false;
            }
            if (!TryDecodeCommon(commonElem, out common, out reason))
                return false;
        }

        PcSettings pc = PcSettings.Default;
        if (hasPc)
        {
            if (pcElem.ValueKind != JsonValueKind.Object)
            {
                reason = "invalid-pc";
                return false;
            }
            if (!TryDecodePc(pcElem, out pc, out reason))
                return false;
        }

        MobileSettings mobile = MobileSettings.Default;
        if (hasMobile)
        {
            if (mobileElem.ValueKind != JsonValueKind.Object)
            {
                reason = "invalid-mobile";
                return false;
            }
            if (!TryDecodeMobile(mobileElem, out mobile, out reason))
                return false;
        }

        settings = new AppSettings(common, pc, mobile).Normalize();
        reason = null;
        return true;
    }

    private static bool TryDecodeLegacyFlat(JsonElement root, out AppSettings settings, out string? reason)
    {
        settings = AppSettings.Default;
        if (!TryDecodeCommon(root, out CommonSettings common, out reason)
            || !TryDecodePc(root, out PcSettings pc, out reason))
        {
            return false;
        }

        settings = new AppSettings(common, pc, MobileSettings.Default).Normalize();
        reason = null;
        return true;
    }

    private static bool TryDecodeCommon(JsonElement obj, out CommonSettings common, out string? reason)
    {
        common = CommonSettings.Default;
        if (!TryReadVolume(obj, "masterVolume", 1.0, out double master, out reason)
            || !TryReadVolume(obj, "bgmVolume", 1.0, out double bgm, out reason)
            || !TryReadVolume(obj, "sfxVolume", 1.0, out double sfx, out reason)
            || !TryReadBool(obj, "musicMuted", false, out bool musicMuted, out reason)
            || !TryReadBool(obj, "soundMuted", false, out bool soundMuted, out reason))
        {
            return false;
        }

        common = new CommonSettings(master, bgm, sfx, musicMuted, soundMuted).Normalize();
        reason = null;
        return true;
    }

    private static bool TryDecodePc(JsonElement obj, out PcSettings pc, out string? reason)
    {
        pc = PcSettings.Default;
        if (!TryReadBool(obj, "fullscreen", false, out bool fullscreen, out reason))
            return false;

        ExplorationMovementMode? mode = null;
        if (obj.TryGetProperty("movementMode", out JsonElement preference))
        {
            string? value = null;
            if (preference.ValueKind == JsonValueKind.String)
            {
                // JsonDocument accepts unpaired surrogate escapes until the string is decoded.
                try { value = preference.GetString(); }
                catch (InvalidOperationException)
                {
                    reason = "invalid-movementMode";
                    return false;
                }
            }
            mode = value switch
            {
                "smooth" => ExplorationMovementMode.Smooth,
                "classic" => ExplorationMovementMode.Classic,
                _ => null,
            };
            if (mode is null)
            {
                reason = "invalid-movementMode";
                return false;
            }
        }
        pc = new PcSettings(fullscreen, mode);
        reason = null;
        return true;
    }

    private static bool TryDecodeMobile(JsonElement obj, out MobileSettings mobile, out string? reason)
    {
        mobile = MobileSettings.Default;
        if (!TryReadTouchHudVisibility(obj, "touchHudVisibility", TouchHudVisibility.Auto, out TouchHudVisibility visibility, out reason)
            || !TryReadInt(obj, "touchHudOpacity", 80, out int opacity, out reason)
            || !TryReadInt(obj, "touchHudScalePercent", MobileSettings.DefaultTouchHudScalePercent, out int hudScalePercent, out reason)
            || !TryReadBool(obj, "hapticsEnabled", true, out bool hapticsEnabled, out reason)
            || !TryReadScaleMode(obj, "scaleMode", MobileScaleMode.Fractional, out MobileScaleMode scaleMode, out reason))
        {
            return false;
        }

        mobile = new MobileSettings(visibility, opacity, hapticsEnabled, scaleMode, hudScalePercent).Normalize();
        reason = null;
        return true;
    }

    private static bool TryReadVolume(JsonElement obj, string name, double defaultValue, out double value, out string? reason)
    {
        value = defaultValue;
        reason = null;
        if (!obj.TryGetProperty(name, out JsonElement prop))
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

    private static bool TryReadBool(JsonElement obj, string name, bool defaultValue, out bool value, out string? reason)
    {
        value = defaultValue;
        reason = null;
        if (!obj.TryGetProperty(name, out JsonElement prop))
            return true;
        if (prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            reason = $"invalid-{name}";
            return false;
        }
        value = prop.GetBoolean();
        return true;
    }

    private static bool TryReadInt(JsonElement obj, string name, int defaultValue, out int value, out string? reason)
    {
        value = defaultValue;
        reason = null;
        if (!obj.TryGetProperty(name, out JsonElement prop))
            return true;
        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out int parsed))
        {
            reason = $"invalid-{name}";
            return false;
        }
        value = parsed;
        return true;
    }

    private static bool TryReadTouchHudVisibility(JsonElement obj, string name, TouchHudVisibility defaultValue, out TouchHudVisibility value, out string? reason)
    {
        value = defaultValue;
        reason = null;
        if (!obj.TryGetProperty(name, out JsonElement prop))
            return true;
        if (prop.ValueKind != JsonValueKind.String)
        {
            reason = $"invalid-{name}";
            return false;
        }

        switch (prop.GetString())
        {
            case "auto":
                value = TouchHudVisibility.Auto;
                return true;
            case "hidden":
                value = TouchHudVisibility.Hidden;
                return true;
            default:
                reason = $"invalid-{name}";
                return false;
        }
    }

    private static bool TryReadScaleMode(JsonElement obj, string name, MobileScaleMode defaultValue, out MobileScaleMode value, out string? reason)
    {
        value = defaultValue;
        reason = null;
        if (!obj.TryGetProperty(name, out JsonElement prop))
            return true;
        if (prop.ValueKind != JsonValueKind.String)
        {
            reason = $"invalid-{name}";
            return false;
        }

        switch (prop.GetString())
        {
            case "fractional":
                value = MobileScaleMode.Fractional;
                return true;
            case "integer":
                value = MobileScaleMode.Integer;
                return true;
            default:
                reason = $"invalid-{name}";
                return false;
        }
    }

    private static string FormatTouchHudVisibility(TouchHudVisibility value) => value switch
    {
        TouchHudVisibility.Hidden => "hidden",
        _ => "auto",
    };

    private static string FormatScaleMode(MobileScaleMode value) => value switch
    {
        MobileScaleMode.Integer => "integer",
        _ => "fractional",
    };
}
