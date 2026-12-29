using System.Text;
using Pal.Extract;
using Xunit;

namespace Pal.Extract.Tests;

public sealed class ApkPackageAuditorTests
{
    [Fact]
    public void Clean_shell_apk_with_v2_signing_block_passes_and_formats_redacted_manifest()
    {
        using var apk = ApkTestFixture.BuildApkStream(
            ApkTestFixture.CleanShellEntries,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);

        ApkPackageAuditResult result = ApkPackageAuditor.Audit(apk, ApkAuditMode.Shell);

        Assert.True(result.Passed, string.Join("; ", result.Violations));
        Assert.Empty(result.Violations);
        Assert.Equal(ApkAuditMode.Shell, result.Mode);
        Assert.Contains("v2", result.SigningSchemes);
        Assert.Equal(ApkTestFixture.CleanShellEntries.Length, result.ApkEntries.Count);

        string manifest = ApkPackageAuditor.FormatManifest(result);
        Assert.Contains("Mode: shell", manifest);
        Assert.Contains("Status: PASSED", manifest);
        Assert.Contains("SigningSchemes: v2", manifest);
        Assert.Contains("AndroidManifest.xml", manifest);
        Assert.Contains("lib/arm64-v8a/libgodot_android.so", manifest);
        Assert.DoesNotContain(":\\", manifest);
    }

    [Theory]
    [InlineData("Shell")]
    [InlineData("Embedded")]
    public void OfflineAssemblies_FailApkAudit(string modeName)
    {
        var mode = Enum.Parse<ApkAuditMode>(modeName);
        const string leak = "assets/data_Pal.Game_android_arm64/ZstdSharp.dll";
        string[] entries = mode == ApkAuditMode.Embedded
            ? [.. ApkTestFixture.CleanShellEntries, .. ApkTestFixture.CleanEmbeddedCoreAssetEntries, leak]
            : [.. ApkTestFixture.CleanShellEntries, leak];
        using var apk = ApkTestFixture.BuildApkStream(entries, signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);
        var result = ApkPackageAuditor.Audit(apk, mode);
        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains(leak, StringComparison.Ordinal));
    }

    [Fact]
    public void Clean_shell_apk_with_v1_or_v3_signature_passes()
    {
        using var apkV1 = ApkTestFixture.BuildApkStream(
            ApkTestFixture.CleanShellEntries,
            includeV1Signature: true);
        ApkPackageAuditResult resV1 = ApkPackageAuditor.Audit(apkV1, ApkAuditMode.Shell);
        Assert.True(resV1.Passed, string.Join("; ", resV1.Violations));
        Assert.Contains("v1", resV1.SigningSchemes);

        using var apkV3 = ApkTestFixture.BuildApkStream(
            ApkTestFixture.CleanShellEntries,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV3Id]);
        ApkPackageAuditResult resV3 = ApkPackageAuditor.Audit(apkV3, ApkAuditMode.Shell);
        Assert.True(resV3.Passed, string.Join("; ", resV3.Violations));
        Assert.Contains("v3", resV3.SigningSchemes);
    }

    [Fact]
    public void Clean_shell_apk_with_clean_nested_pck_and_large_runtime_dll_passes()
    {
        using var cleanPck = GdpcTestFixture.BuildStream(
            formatVersion: 3u,
            ["res://project.binary", "res://Scenes/Main.tscn"]);
        string[] entries = [.. ApkTestFixture.CleanShellEntries, "assets/main.pck", "assets/data_Pal.Game_android_arm64/System.Private.CoreLib.dll"];
        var payloads = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["assets/main.pck"] = cleanPck.ToArray(),
            ["assets/data_Pal.Game_android_arm64/System.Private.CoreLib.dll"] = new byte[4096],
        };

        using var apk = ApkTestFixture.BuildApkStream(
            entries,
            customPayloads: payloads,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);

        // Set a small cap (2048 bytes) that is larger than the clean shell assets + nested pck,
        // but smaller than the 4096-byte .dll to confirm runtime assemblies do not trip the shell asset cap.
        ApkPackageAuditResult result = ApkPackageAuditor.Audit(apk, ApkAuditMode.Shell, maxShellAssetsBytes: 2048);

        Assert.True(result.Passed, string.Join("; ", result.Violations));
        Assert.Single(result.NestedPcks);
        Assert.NotNull(result.NestedPcks[0].Manifest);
        Assert.Equal(2, result.NestedPcks[0].Manifest!.Entries.Count);

        string manifest = ApkPackageAuditor.FormatManifest(result);
        Assert.Contains("nested-pck: assets/main.pck", manifest);
        Assert.Contains("res://Scenes/Main.tscn", manifest);
    }

    [Theory]
    [InlineData("AndroidManifest.xml")]
    [InlineData("classes.dex")]
    [InlineData("lib/arm64-v8a/libgodot_android.so")]
    [InlineData("assets/data_Pal.Game_android_arm64/Pal.Game.dll")]
    [InlineData("assets/data_Pal.Game_android_arm64/Pal.Core.dll")]
    [InlineData("assets/data_Pal.Game_android_arm64/GodotSharp.dll")]
    public void Shell_apk_missing_required_structure_fails_closed(string missingEntry)
    {
        string[] incomplete = ApkTestFixture.CleanShellEntries
            .Where(e => !string.Equals(e, missingEntry, StringComparison.Ordinal))
            .ToArray();
        using var apk = ApkTestFixture.BuildApkStream(
            incomplete,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);

        ApkPackageAuditResult result = ApkPackageAuditor.Audit(apk, ApkAuditMode.Shell);

        Assert.False(result.Passed);
        string expectedToken = Path.GetFileName(missingEntry);
        Assert.Contains(result.Violations, v => v.Contains(expectedToken, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Unsigned_or_partially_signed_apk_fails_closed()
    {
        using var unsignedApk = ApkTestFixture.BuildApkStream(ApkTestFixture.CleanShellEntries);
        ApkPackageAuditResult unsignedRes = ApkPackageAuditor.Audit(unsignedApk, ApkAuditMode.Shell);
        Assert.False(unsignedRes.Passed);
        Assert.Empty(unsignedRes.SigningSchemes);
        Assert.Contains(unsignedRes.Violations, v => v.Contains("signature", StringComparison.OrdinalIgnoreCase));

        // Partial v1 (SF without RSA/DSA/EC) must still fail closed.
        string[] partialV1Entries = [.. ApkTestFixture.CleanShellEntries, "META-INF/CERT.SF"];
        using var partialV1Apk = ApkTestFixture.BuildApkStream(partialV1Entries);
        ApkPackageAuditResult partialRes = ApkPackageAuditor.Audit(partialV1Apk, ApkAuditMode.Shell);
        Assert.False(partialRes.Passed);
        Assert.Empty(partialRes.SigningSchemes);
    }

    [Theory]
    [InlineData("assets/Assets/World/Map-1.tres")]
    [InlineData("assets/Samples/AuthoredBattle/sample.tres")]
    [InlineData("assets/Editor/PackExternalAssets.tscn")]
    [InlineData("assets/data/SSS.MKF")]
    [InlineData("assets/dialogue/m_chs.slf")]
    [InlineData("assets/text/M.MSG")]
    [InlineData("assets/text/word.dat")]
    [InlineData("assets/audio/bgm_01.ogg")]
    [InlineData("assets/audio/sfx_01.wav")]
    [InlineData("assets/video/intro.ogv")]
    [InlineData("Assets/World/Map-1.tres")]
    public void Shell_apk_with_forbidden_entry_fails_closed(string forbiddenEntry)
    {
        string[] entries = [.. ApkTestFixture.CleanShellEntries, forbiddenEntry];
        using var apk = ApkTestFixture.BuildApkStream(
            entries,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);

        ApkPackageAuditResult result = ApkPackageAuditor.Audit(apk, ApkAuditMode.Shell);

        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains(forbiddenEntry, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("res://Assets/World/Map-1.tres")]
    [InlineData("res://data/SSS.MKF")]
    [InlineData("res://audio/bgm_01.ogg")]
    public void Shell_apk_with_forbidden_entry_inside_nested_pck_fails_closed(string forbiddenPckPath)
    {
        using var badPck = GdpcTestFixture.BuildStream(
            formatVersion: 3u,
            ["res://project.binary", forbiddenPckPath]);
        string[] entries = [.. ApkTestFixture.CleanShellEntries, "assets/main.pck"];
        var payloads = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["assets/main.pck"] = badPck.ToArray(),
        };

        using var apk = ApkTestFixture.BuildApkStream(
            entries,
            customPayloads: payloads,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);

        ApkPackageAuditResult result = ApkPackageAuditor.Audit(apk, ApkAuditMode.Shell);

        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains(forbiddenPckPath, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("assets/pal-assets.pck")]
    [InlineData("assets/pal-audio.pck")]
    [InlineData("assets/pal-patch-01.pck")]
    public void Shell_apk_with_nested_external_pack_filename_fails_closed(string forbiddenPackEntry)
    {
        using var cleanPck = GdpcTestFixture.BuildStream(formatVersion: 3u, ["res://project.binary"]);
        string[] entries = [.. ApkTestFixture.CleanShellEntries, forbiddenPackEntry];
        var payloads = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [forbiddenPackEntry] = cleanPck.ToArray(),
        };

        using var apk = ApkTestFixture.BuildApkStream(
            entries,
            customPayloads: payloads,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);

        ApkPackageAuditResult result = ApkPackageAuditor.Audit(apk, ApkAuditMode.Shell);

        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains(forbiddenPackEntry, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Shell_apk_with_corrupt_or_encrypted_nested_pck_fails_closed()
    {
        string[] entries = [.. ApkTestFixture.CleanShellEntries, "assets/main.pck"];

        using var corruptApk = ApkTestFixture.BuildApkStream(
            entries,
            customPayloads: new Dictionary<string, byte[]> { ["assets/main.pck"] = Encoding.ASCII.GetBytes("NOT_GDPC_DATA") },
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);
        ApkPackageAuditResult corruptRes = ApkPackageAuditor.Audit(corruptApk, ApkAuditMode.Shell);
        Assert.False(corruptRes.Passed);
        Assert.Contains(corruptRes.Violations, v => v.Contains("GDPC", StringComparison.OrdinalIgnoreCase));

        using var encryptedPck = GdpcTestFixture.BuildStream(formatVersion: 3u, ["res://project.binary"], packFlags: 1u);
        using var encryptedApk = ApkTestFixture.BuildApkStream(
            entries,
            customPayloads: new Dictionary<string, byte[]> { ["assets/main.pck"] = encryptedPck.ToArray() },
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);
        ApkPackageAuditResult encryptedRes = ApkPackageAuditor.Audit(encryptedApk, ApkAuditMode.Shell);
        Assert.False(encryptedRes.Passed);
        Assert.Contains(encryptedRes.Violations, v => v.Contains("encrypted", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Shell_apk_exceeding_assets_size_cap_fails_closed()
    {
        string[] entries = [.. ApkTestFixture.CleanShellEntries, "assets/large_blob.bin"];
        var payloads = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["assets/large_blob.bin"] = new byte[2048],
        };

        using var apk = ApkTestFixture.BuildApkStream(
            entries,
            customPayloads: payloads,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);

        ApkPackageAuditResult result = ApkPackageAuditor.Audit(apk, ApkAuditMode.Shell, maxShellAssetsBytes: 1024);

        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains("exceeds", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Clean_embedded_apk_with_core_modern_assets_and_media_passes()
    {
        string[] entries =
        [
            .. ApkTestFixture.CleanShellEntries,
            .. ApkTestFixture.CleanEmbeddedCoreAssetEntries,
            "assets/Assets/Audio/Bgm/01.ogg",
            "assets/Assets/Audio/Sfx/01.wav",
            "assets/Assets/CutsceneVideos/3.ogv",
        ];

        using var apk = ApkTestFixture.BuildApkStream(
            entries,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);

        ApkPackageAuditResult result = ApkPackageAuditor.Audit(apk, ApkAuditMode.Embedded);

        Assert.True(result.Passed, string.Join("; ", result.Violations));
        Assert.Empty(result.Violations);
        Assert.Equal(ApkAuditMode.Embedded, result.Mode);

        string manifest = ApkPackageAuditor.FormatManifest(result);
        Assert.Contains("Mode: embedded", manifest);
        Assert.Contains("Status: PASSED", manifest);
        Assert.Contains("MaxShellAssetsBytes: unbounded", manifest);
    }

    [Fact]
    public void Clean_embedded_apk_with_remapped_res_resources_passes()
    {
        string[] remappedCore = ApkTestFixture.CleanEmbeddedCoreAssetEntries
            .Select(e => e.EndsWith(".res", StringComparison.Ordinal) ? e + ".remap" : e)
            .ToArray();
        string[] entries = [.. ApkTestFixture.CleanShellEntries, .. remappedCore];

        using var apk = ApkTestFixture.BuildApkStream(
            entries,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);

        ApkPackageAuditResult result = ApkPackageAuditor.Audit(apk, ApkAuditMode.Embedded);

        Assert.True(result.Passed, string.Join("; ", result.Violations));
    }

    private static ApkPackageAuditResult AuditEmbedded(string[] core, bool inPck, bool shortNames = false)
    {
        string prefix = shortNames ? "" : "res://";
        using var pck = GdpcTestFixture.BuildStream(3u, core.Select(path => prefix + path["assets/".Length..]).ToArray());
        const string pack = "assets/extra.pck";
        string[] entries = inPck ? [.. ApkTestFixture.CleanShellEntries, pack] : [.. ApkTestFixture.CleanShellEntries, .. core];
        using var apk = ApkTestFixture.BuildApkStream(entries,
            customPayloads: inPck ? new Dictionary<string, byte[]> { [pack] = pck.ToArray() } : null,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);
        return ApkPackageAuditor.Audit(apk, ApkAuditMode.Embedded);
    }

    [Theory]
    [InlineData("Language.zh-Hans", false)]
    [InlineData("Language.zh-Hans", true)]
    [InlineData("Prompt-00", false)]
    [InlineData("Prompt-00", true)]
    [InlineData("Prompt-01", false)]
    [InlineData("Prompt-01", true)]
    [InlineData("Prompt-02", false)]
    [InlineData("Prompt-02", true)]
    public void EmbeddedDialogueRequiresEachStartupResource(string name, bool inPck)
    {
        string missing = $"assets/Assets/Dialogue/Dialogue/{name}.res";
        string[] others = ApkTestFixture.CleanEmbeddedCoreAssetEntries.Where(path => path != missing).ToArray();
        Assert.True(AuditEmbedded([.. others, missing + ".remap"], inPck).Passed);
        var result = AuditEmbedded(others, inPck);
        Assert.False(result.Passed, "APK accepted missing startup dialogue");
        Assert.Equal($"Embedded APK is missing required core modern asset: '{missing}'", Assert.Single(result.Violations));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void EmbeddedCannotRepairWorldPath(bool rooted, bool inPck)
    {
        const string world = "Assets/World/WorldManifest.res";
        string[] others = ApkTestFixture.CleanEmbeddedCoreAssetEntries.Where(path => path != "assets/" + world).ToArray();
        Assert.True(AuditEmbedded([.. others, "assets/" + world], inPck, shortNames: true).Passed);
        string alias = rooted ? "/" + world : world.Replace('/', '\\');
        var result = AuditEmbedded([.. others, "assets/" + alias], inPck, shortNames: true);
        Assert.False(result.Passed, "APK repaired a noncanonical World path");
        Assert.Equal($"Embedded APK is missing required core modern asset: 'assets/{world}'", Assert.Single(result.Violations));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void EmbeddedResourceCaseAliases(bool remap, bool inPck)
    {
        var resources = ApkTestFixture.CleanEmbeddedCoreAssetEntries;
        var canonical = resources.Select(path => remap ? path + ".remap" : path);
        var aliases = resources.Select(path => path[..^4] + (remap ? ".res.REMAP" : ".RES"));
        Assert.True(AuditEmbedded([.. canonical, .. aliases], inPck).Passed);
        Assert.True(AuditEmbedded([.. aliases, .. canonical], inPck).Passed, "APK lost canonical resources after case aliases");
        var invalid = AuditEmbedded([.. aliases], inPck);
        Assert.False(invalid.Passed);
        Assert.Equal(resources.Length, invalid.Violations.Count);
        Assert.All(invalid.Violations, violation => Assert.Contains("missing required core modern asset", violation));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void EmbeddedSpriteRequiresDirectChild(bool remap, bool inPck)
    {
        ApkPackageAuditResult Audit(string prefix) => AuditEmbedded(ApkTestFixture.CleanEmbeddedCoreAssetEntries.Select(path =>
            path.EndsWith("/Sprites/0.res", StringComparison.Ordinal)
                ? path[..^5] + prefix + "0.res" + (remap ? ".remap" : "") : path).ToArray(), inPck);

        Assert.True(Audit("").Passed);
        var nested = Audit("nested/");
        Assert.False(nested.Passed, "APK accepted nested sprite entries");
        Assert.Equal(4, nested.Violations.Count);
        foreach (string domain in new[] { "FireEffects", "FighterSprites", "EnemySprites", "ItemBitmaps" })
            Assert.Contains(nested.Violations, message => message.Contains($"assets/Assets/{domain}/Sprites/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("assets/Assets/Dialogue/Dialogue/Font.res")]
    [InlineData("assets/Assets/World/WorldManifest.res")]
    [InlineData("assets/Assets/Audio/PalAudioManifest.res")]
    [InlineData("assets/Assets/Cutscenes/PalCutsceneManifest.res")]
    [InlineData("assets/Assets/CampaignData/PalCampaignData.res")]
    [InlineData("assets/Assets/UiSprite/Sprites/9.res")]
    [InlineData("assets/Assets/EffectSprite/Sprites/10.res")]
    [InlineData("assets/Assets/FireEffects/Sprites/0.res")]
    [InlineData("assets/Assets/FighterSprites/Sprites/0.res")]
    [InlineData("assets/Assets/EnemySprites/Sprites/0.res")]
    [InlineData("assets/Assets/ItemBitmaps/Sprites/0.res")]
    public void Embedded_apk_missing_core_modern_asset_fails_closed(string missingCoreAsset)
    {
        string[] incompleteCore = ApkTestFixture.CleanEmbeddedCoreAssetEntries
            .Where(e => !string.Equals(e, missingCoreAsset, StringComparison.Ordinal))
            .ToArray();
        string[] entries = [.. ApkTestFixture.CleanShellEntries, .. incompleteCore];

        using var apk = ApkTestFixture.BuildApkStream(
            entries,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);

        ApkPackageAuditResult result = ApkPackageAuditor.Audit(apk, ApkAuditMode.Embedded);

        Assert.False(result.Passed);
        string expectedSubstr = missingCoreAsset.Contains("/Sprites/0.res", StringComparison.Ordinal)
            ? missingCoreAsset[..^"0.res".Length]
            : missingCoreAsset;
        Assert.Contains(result.Violations, v => v.Contains(expectedSubstr, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("assets/Assets/Raw/SSS.MKF")]
    [InlineData("assets/Assets/Raw/m_chs.slf")]
    [InlineData("assets/Assets/Raw/M.MSG")]
    [InlineData("assets/Assets/Raw/word.dat")]
    [InlineData("assets/Assets/Raw/intro.avi")]
    [InlineData("assets/Assets/Raw/palette.pat")]
    [InlineData("assets/Assets/Raw/words.wor")]
    [InlineData("assets/Editor/PackExternalAssets.tscn")]
    [InlineData("assets/Samples/AuthoredBattle/sample.tres")]
    [InlineData("assets/Assets/.stamps/world.json")]
    [InlineData("assets/Assets/.gdignore")]
    [InlineData("assets/Assets/cache-manifest.json")]
    [InlineData("assets/Assets/golden-manifest.json")]
    [InlineData("assets/Assets/closure-audit.json")]
    public void Embedded_apk_with_raw_archive_or_non_prod_dir_fails_closed(string forbiddenEntry)
    {
        string[] entries =
        [
            .. ApkTestFixture.CleanShellEntries,
            .. ApkTestFixture.CleanEmbeddedCoreAssetEntries,
            forbiddenEntry,
        ];

        using var apk = ApkTestFixture.BuildApkStream(
            entries,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);

        ApkPackageAuditResult result = ApkPackageAuditor.Audit(apk, ApkAuditMode.Embedded);

        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains(forbiddenEntry, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Embedded_apk_with_raw_archive_in_nested_pck_fails_closed()
    {
        using var sneakyPck = GdpcTestFixture.BuildStream(formatVersion: 3u, ["res://Assets/Raw/DATA.MKF"]);
        string[] entries =
        [
            .. ApkTestFixture.CleanShellEntries,
            .. ApkTestFixture.CleanEmbeddedCoreAssetEntries,
            "assets/extra.pck",
        ];
        var payloads = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["assets/extra.pck"] = sneakyPck.ToArray(),
        };

        using var apk = ApkTestFixture.BuildApkStream(
            entries,
            customPayloads: payloads,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]);

        ApkPackageAuditResult result = ApkPackageAuditor.Audit(apk, ApkAuditMode.Embedded);

        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains("DATA.MKF", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Corrupt_or_empty_apk_stream_fails_closed()
    {
        using var empty = new MemoryStream();
        ApkPackageAuditResult emptyRes = ApkPackageAuditor.Audit(empty, ApkAuditMode.Shell);
        Assert.False(emptyRes.Passed);

        using var garbage = new MemoryStream(Encoding.ASCII.GetBytes("not-a-zip-archive"));
        ApkPackageAuditResult garbageRes = ApkPackageAuditor.Audit(garbage, ApkAuditMode.Shell);
        Assert.False(garbageRes.Passed);
        Assert.Contains(garbageRes.Violations, v => v.Contains("zip", StringComparison.OrdinalIgnoreCase));
    }
}
