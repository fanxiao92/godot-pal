using System;
using System.Text;
using System.Text.Json;
using Pal.Core.Settings;
using Xunit;

namespace Pal.Core.UnitTests.Settings;

public sealed class AppSettingsJsonTests
{
    [Fact]
    public void EncodeToUtf8_writes_three_section_schema_with_exact_keys_and_defaults()
    {
        byte[] utf8 = AppSettingsJson.EncodeToUtf8(AppSettings.Default);

        using JsonDocument doc = JsonDocument.Parse(utf8);
        JsonElement root = doc.RootElement;

        JsonElement common = root.GetProperty("common");
        Assert.Equal(1.0, common.GetProperty("masterVolume").GetDouble(), 4);
        Assert.Equal(1.0, common.GetProperty("bgmVolume").GetDouble(), 4);
        Assert.Equal(1.0, common.GetProperty("sfxVolume").GetDouble(), 4);
        Assert.False(common.GetProperty("musicMuted").GetBoolean());
        Assert.False(common.GetProperty("soundMuted").GetBoolean());

        JsonElement pc = root.GetProperty("pc");
        Assert.False(pc.GetProperty("fullscreen").GetBoolean());

        JsonElement mobile = root.GetProperty("mobile");
        Assert.Equal("auto", mobile.GetProperty("touchHudVisibility").GetString());
        Assert.Equal(80, mobile.GetProperty("touchHudOpacity").GetInt32());
        Assert.Equal(100, mobile.GetProperty("touchHudScalePercent").GetInt32());
        Assert.True(mobile.GetProperty("hapticsEnabled").GetBoolean());
        Assert.Equal("fractional", mobile.GetProperty("scaleMode").GetString());
    }

    [Theory]
    [InlineData("smooth")]
    [InlineData("classic")]
    [InlineData(null)]
    public void Pc_movement_preference_round_trips_without_inventing_a_choice_for_old_settings(string? mode)
    {
        string field = mode is null ? "" : $",\"movementMode\":\"{mode}\"";
        string json = $$$"""{"pc":{"fullscreen":true{{{field}}}},"common":{"bgmVolume":0.375}}""";
        Assert.True(AppSettingsJson.TryDecode(Encoding.UTF8.GetBytes(json), out var settings, out var reason), reason);
        settings.Pc.Deconstruct(out bool fullscreen);
        Assert.True(fullscreen);
        using var result = JsonDocument.Parse(AppSettingsJson.EncodeToUtf8(settings));
        var pc = result.RootElement.GetProperty("pc");
        Assert.True(pc.GetProperty("fullscreen").GetBoolean());
        Assert.Equal(0.375, result.RootElement.GetProperty("common").GetProperty("bgmVolume").GetDouble());
        Assert.Equal(mode is not null, pc.TryGetProperty("movementMode", out var preference));
        if (mode is not null) Assert.Equal(mode, preference.GetString());
    }

    [Theory]
    [InlineData("""{"pc":{"movementMode":"\uD800"}}""")]
    [InlineData("""{"pc":{"movementMode":"\uDC00"}}""")]
    [InlineData("""{"pc":{"movementMode":"unknown"}}""")]
    [InlineData("""{"pc":{"movementMode":1}}""")]
    [InlineData("""{"pc":{"movementMode":null}}""")]
    public void TryDecode_rejects_damaged_movement_preference(string json)
    {
        Assert.False(AppSettingsJson.TryDecode(Encoding.UTF8.GetBytes(json), out var settings, out var reason));
        Assert.Equal("invalid-movementMode", reason);
        Assert.Equal(AppSettings.Default, settings);
    }

    [Fact]
    public void RoundTrip_preserves_custom_common_pc_and_mobile_sections()
    {
        var original = new AppSettings(
            Common: new CommonSettings(
                MasterVolume: 0.7,
                BgmVolume: 0.5,
                SfxVolume: 0.25,
                MusicMuted: true,
                SoundMuted: false),
            Pc: new PcSettings(Fullscreen: true),
            Mobile: new MobileSettings(
                TouchHudVisibility: TouchHudVisibility.Hidden,
                TouchHudOpacity: 60,
                HapticsEnabled: false,
                ScaleMode: MobileScaleMode.Integer));

        byte[] utf8 = AppSettingsJson.EncodeToUtf8(original);
        bool ok = AppSettingsJson.TryDecode(utf8, out AppSettings decoded, out string? reason);

        Assert.True(ok);
        Assert.Null(reason);
        Assert.Equal(original, decoded);
    }

    [Fact]
    public void TryDecode_migrates_legacy_flat_json_losslessly_with_safe_mobile_defaults()
    {
        const string legacyFlat = """
            {
              "masterVolume": 0.6,
              "bgmVolume": 0.4,
              "sfxVolume": 0.25,
              "musicMuted": true,
              "soundMuted": false,
              "fullscreen": true
            }
            """;

        bool ok = AppSettingsJson.TryDecode(Encoding.UTF8.GetBytes(legacyFlat), out AppSettings decoded, out string? reason);

        Assert.True(ok);
        Assert.Null(reason);
        Assert.Equal(new CommonSettings(0.6, 0.4, 0.25, MusicMuted: true, SoundMuted: false), decoded.Common);
        Assert.Equal(new PcSettings(Fullscreen: true), decoded.Pc);
        Assert.Equal(MobileSettings.Default, decoded.Mobile);
        Assert.Equal(TouchHudVisibility.Auto, decoded.Mobile.TouchHudVisibility);
        Assert.Equal(80, decoded.Mobile.TouchHudOpacity);
        Assert.True(decoded.Mobile.HapticsEnabled);
        Assert.Equal(MobileScaleMode.Fractional, decoded.Mobile.ScaleMode);
    }

    [Fact]
    public void TryDecode_three_section_fills_missing_sections_and_fields_with_defaults()
    {
        const string partialThreeSection = """
            {
              "common": { "masterVolume": 0.8 },
              "mobile": { "scaleMode": "integer" }
            }
            """;

        bool ok = AppSettingsJson.TryDecode(Encoding.UTF8.GetBytes(partialThreeSection), out AppSettings decoded, out string? reason);

        Assert.True(ok);
        Assert.Null(reason);
        Assert.Equal(new CommonSettings(0.8, 1.0, 1.0, false, false), decoded.Common);
        Assert.Equal(PcSettings.Default, decoded.Pc);
        Assert.Equal(new MobileSettings(TouchHudVisibility.Auto, 80, true, MobileScaleMode.Integer), decoded.Mobile);
    }

    [Theory]
    [InlineData("", "empty-file")]
    [InlineData("{not json", "invalid-json")]
    [InlineData("[]", "root-not-object")]
    [InlineData("""{"common": "bad"}""", "invalid-common")]
    [InlineData("""{"pc": 123}""", "invalid-pc")]
    [InlineData("""{"mobile": []}""", "invalid-mobile")]
    [InlineData("""{"common": {"bgmVolume": "0.5"}}""", "invalid-bgmVolume")]
    [InlineData("""{"pc": {"fullscreen": "yes"}}""", "invalid-fullscreen")]
    [InlineData("""{"mobile": {"touchHudVisibility": "always"}}""", "invalid-touchHudVisibility")]
    [InlineData("""{"mobile": {"touchHudOpacity": "80"}}""", "invalid-touchHudOpacity")]
    [InlineData("""{"mobile": {"touchHudOpacity": 80.5}}""", "invalid-touchHudOpacity")]
    [InlineData("""{"mobile": {"hapticsEnabled": 1}}""", "invalid-hapticsEnabled")]
    [InlineData("""{"mobile": {"scaleMode": "stretch"}}""", "invalid-scaleMode")]
    [InlineData("""{"bgmVolume": "0.4"}""", "invalid-bgmVolume")]
    public void TryDecode_rejects_corrupt_or_invalid_inputs_and_falls_back_to_default(string json, string expectedReason)
    {
        bool ok = AppSettingsJson.TryDecode(Encoding.UTF8.GetBytes(json), out AppSettings decoded, out string? reason);

        Assert.False(ok);
        Assert.Equal(expectedReason, reason);
        Assert.Equal(AppSettings.Default, decoded);
    }

    [Fact]
    public void TryDecode_rejects_payload_over_cap()
    {
        byte[] oversized = new byte[AppSettingsJson.MaxFileBytes + 1];
        Array.Fill(oversized, (byte)' ');

        bool ok = AppSettingsJson.TryDecode(oversized, out AppSettings decoded, out string? reason);

        Assert.False(ok);
        Assert.Equal("over-cap", reason);
        Assert.Equal(AppSettings.Default, decoded);
    }

    [Theory]
    [InlineData(10, 40)]
    [InlineData(40, 40)]
    [InlineData(50, 40)]
    [InlineData(51, 60)]
    [InlineData(60, 60)]
    [InlineData(75, 80)]
    [InlineData(80, 80)]
    [InlineData(95, 100)]
    [InlineData(150, 100)]
    public void Normalize_clamps_volumes_and_snaps_touch_hud_opacity_to_valid_steps(int rawOpacity, int expectedOpacity)
    {
        var raw = new AppSettings(
            Common: new CommonSettings(MasterVolume: 1.5, BgmVolume: -0.2, SfxVolume: double.NaN),
            Pc: new PcSettings(Fullscreen: false),
            Mobile: new MobileSettings(TouchHudOpacity: rawOpacity));

        AppSettings normalized = raw.Normalize();

        Assert.Equal(1.0, normalized.Common.MasterVolume);
        Assert.Equal(0.0, normalized.Common.BgmVolume);
        Assert.Equal(1.0, normalized.Common.SfxVolume);
        Assert.Equal(expectedOpacity, normalized.Mobile.TouchHudOpacity);
    }

    [Theory]
    [InlineData(85)]
    [InlineData(100)]
    [InlineData(115)]
    [InlineData(130)]
    public void RoundTrip_preserves_all_allowed_touch_hud_scale_percents(int scalePercent)
    {
        var original = AppSettings.Default with
        {
            Mobile = MobileSettings.Default with { TouchHudScalePercent = scalePercent },
        };

        byte[] utf8 = AppSettingsJson.EncodeToUtf8(original);
        bool ok = AppSettingsJson.TryDecode(utf8, out AppSettings decoded, out string? reason);

        Assert.True(ok, reason);
        Assert.Null(reason);
        Assert.Equal(scalePercent, decoded.Mobile.TouchHudScalePercent);
        Assert.Equal(original, decoded);
    }

    [Fact]
    public void TryDecode_legacy_three_section_without_touch_hud_scale_percent_falls_back_to_100()
    {
        const string legacyThreeSection = """
            {
              "common": { "masterVolume": 0.9 },
              "pc": { "fullscreen": false },
              "mobile": {
                "touchHudVisibility": "auto",
                "touchHudOpacity": 80,
                "hapticsEnabled": true,
                "scaleMode": "fractional"
              }
            }
            """;

        bool ok = AppSettingsJson.TryDecode(Encoding.UTF8.GetBytes(legacyThreeSection), out AppSettings decoded, out string? reason);

        Assert.True(ok, reason);
        Assert.Null(reason);
        Assert.Equal(100, decoded.Mobile.TouchHudScalePercent);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(-10, 100)]
    [InlineData(50, 85)]
    [InlineData(85, 85)]
    [InlineData(92, 85)]
    [InlineData(93, 100)]
    [InlineData(100, 100)]
    [InlineData(107, 100)]
    [InlineData(108, 115)]
    [InlineData(115, 115)]
    [InlineData(122, 115)]
    [InlineData(123, 130)]
    [InlineData(130, 130)]
    [InlineData(999, 130)]
    public void Normalize_and_TryDecode_normalize_invalid_or_off_step_touch_hud_scale_percent(int rawScalePercent, int expectedScalePercent)
    {
        var raw = AppSettings.Default with
        {
            Mobile = MobileSettings.Default with { TouchHudScalePercent = rawScalePercent },
        };
        Assert.Equal(expectedScalePercent, raw.Normalize().Mobile.TouchHudScalePercent);

        string json = $"{{\"mobile\":{{\"touchHudScalePercent\":{rawScalePercent}}}}}";
        bool ok = AppSettingsJson.TryDecode(Encoding.UTF8.GetBytes(json), out AppSettings decoded, out string? reason);
        Assert.True(ok, reason);
        Assert.Null(reason);
        Assert.Equal(expectedScalePercent, decoded.Mobile.TouchHudScalePercent);
    }

    [Theory]
    [InlineData("""{"mobile": {"touchHudScalePercent": "115"}}""")]
    [InlineData("""{"mobile": {"touchHudScalePercent": 115.5}}""")]
    [InlineData("""{"mobile": {"touchHudScalePercent": null}}""")]
    public void TryDecode_rejects_non_integer_touch_hud_scale_percent_and_falls_back_to_default(string json)
    {
        bool ok = AppSettingsJson.TryDecode(Encoding.UTF8.GetBytes(json), out AppSettings decoded, out string? reason);

        Assert.False(ok);
        Assert.Equal("invalid-touchHudScalePercent", reason);
        Assert.Equal(AppSettings.Default, decoded);
        Assert.Equal(100, decoded.Mobile.TouchHudScalePercent);
    }
}
