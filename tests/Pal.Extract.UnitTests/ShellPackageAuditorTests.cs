using System.IO.Compression;
using System.Text;
using Pal.Extract;
using Xunit;

namespace Pal.Extract.Tests;

public sealed class ShellPackageAuditorTests
{
    private const string TopDir = "godot-pal-v0.1.0-win-x64";

    private static readonly string[] CleanExportFiles =
    [
        "Pal.Game.exe",
        "Pal.Game.console.exe",
        "Pal.Game.pck",
        "README-ASSETS.txt",
        "data_Pal.Game_windows_x86_64/Pal.Game.dll",
        "data_Pal.Game_windows_x86_64/Pal.Core.dll",
        "data_Pal.Game_windows_x86_64/GodotSharp.dll",
    ];

    private static readonly string[] CleanPckPaths =
    [
        "res://project.binary",
        "res://Scenes/Main.tscn",
        "res://Scripts/GameStartup.cs",
        "res://.godot/exported/133200997/export-abc-Main.scn",
    ];

    [Fact]
    public void Clean_shell_package_with_gdpc_v3_passes_and_formats_redacted_manifest()
    {
        using var pck = BuildGdpcStream(formatVersion: 3, CleanPckPaths);
        using var zip = BuildZipStream(TopDir, CleanExportFiles, pckBytes: pck.ToArray());

        ShellPackageAuditResult result = ShellPackageAuditor.Audit(
            CleanExportFiles, pck, pck.Length, zip, TopDir);

        Assert.True(result.Passed, string.Join("; ", result.Violations));
        Assert.Empty(result.Violations);
        Assert.NotNull(result.PckManifest);
        Assert.Equal(3u, result.PckManifest!.FormatVersion);
        Assert.Equal(CleanPckPaths.Length, result.PckManifest.Entries.Count);

        string manifestText = ShellPackageAuditor.FormatPckManifest(result);
        Assert.Contains("Status: PASSED", manifestText);
        Assert.Contains("res://project.binary", manifestText);
        Assert.Contains("res://Scenes/Main.tscn", manifestText);
        Assert.DoesNotContain(":\\", manifestText);
    }

    [Theory]
    [InlineData("ZstdSharp.dll")]
    [InlineData("zstdsharp.port.DLL")]
    [InlineData("Pal.Extract.dll")]
    [InlineData("Pal.Build.dll")]
    public void OfflineAssemblies_FailShellExportAndZipAudit(string assembly)
    {
        string leak = "data_Pal.Game_windows_x86_64/" + assembly;
        string[] files = [.. CleanExportFiles, leak];
        using var pck = BuildGdpcStream(formatVersion: 3, CleanPckPaths);
        using var zip = BuildZipStream(TopDir, files, pckBytes: pck.ToArray());
        var result = ShellPackageAuditor.Audit(files, pck, pck.Length, zip, TopDir);
        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.StartsWith("Export directory contains ", StringComparison.Ordinal)
            && v.EndsWith($"'{leak}'", StringComparison.Ordinal));
        Assert.Contains(result.Violations, v => v.StartsWith("Zip archive contains ", StringComparison.Ordinal)
            && v.EndsWith($"'{TopDir}/{leak}'", StringComparison.Ordinal));
    }

    [Fact]
    public void Clean_shell_package_with_gdpc_v2_passes()
    {
        using var pck = BuildGdpcStream(formatVersion: 2, CleanPckPaths);
        using var zip = BuildZipStream(TopDir, CleanExportFiles, pckBytes: pck.ToArray());

        ShellPackageAuditResult result = ShellPackageAuditor.Audit(
            CleanExportFiles, pck, pck.Length, zip, TopDir);

        Assert.True(result.Passed, string.Join("; ", result.Violations));
        Assert.Equal(2u, result.PckManifest!.FormatVersion);
    }

    [Theory]
    [InlineData("res://Assets/World/Map-1.tres")]
    [InlineData("res://Samples/AuthoredBattle/sample.tres")]
    [InlineData("res://Editor/PackExternalAssets.tscn")]
    [InlineData("res://data/SSS.MKF")]
    [InlineData("res://dialogue/m_chs.slf")]
    [InlineData("res://text/M.MSG")]
    [InlineData("res://text/word.dat")]
    [InlineData("res://audio/bgm_01.ogg")]
    [InlineData("res://audio/sfx_01.wav")]
    [InlineData("res://video/intro.ogv")]
    public void Forbidden_entry_in_pck_fails_closed(string forbiddenPath)
    {
        string[] pckPaths = [.. CleanPckPaths, forbiddenPath];
        using var pck = BuildGdpcStream(formatVersion: 3, pckPaths);
        using var zip = BuildZipStream(TopDir, CleanExportFiles);

        ShellPackageAuditResult result = ShellPackageAuditor.Audit(
            CleanExportFiles, pck, pck.Length, zip, TopDir);

        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains(forbiddenPath, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("Assets/World/Map-1.tres")]
    [InlineData("Samples/test.tres")]
    [InlineData("Editor/tool.gd")]
    [InlineData("extra/data.mkf")]
    [InlineData("extra/bgm.ogg")]
    [InlineData("extra/sfx.wav")]
    [InlineData("extra/cutscene.ogv")]
    public void Forbidden_entry_in_export_or_zip_fails_closed(string forbiddenRelPath)
    {
        string[] exportFiles = [.. CleanExportFiles, forbiddenRelPath];
        using var pck = BuildGdpcStream(formatVersion: 3, CleanPckPaths);
        using var zip = BuildZipStream(TopDir, exportFiles);

        ShellPackageAuditResult result = ShellPackageAuditor.Audit(
            exportFiles, pck, pck.Length, zip, TopDir);

        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains(forbiddenRelPath, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Oversized_pck_at_or_above_10mb_fails_closed()
    {
        using var pck = BuildGdpcStream(formatVersion: 3, CleanPckPaths);
        using var zip = BuildZipStream(TopDir, CleanExportFiles);

        ShellPackageAuditResult result = ShellPackageAuditor.Audit(
            CleanExportFiles, pck, ShellPackageAuditor.MaxShellPckBytes, zip, TopDir);

        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains("10 MB", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("Pal.Game.exe")]
    [InlineData("Pal.Game.console.exe")]
    [InlineData("Pal.Game.pck")]
    [InlineData("README-ASSETS.txt")]
    [InlineData("data_Pal.Game_windows_x86_64/Pal.Game.dll")]
    [InlineData("data_Pal.Game_windows_x86_64/Pal.Core.dll")]
    [InlineData("data_Pal.Game_windows_x86_64/GodotSharp.dll")]
    public void Missing_required_file_fails_closed(string missingFile)
    {
        string[] incomplete = CleanExportFiles.Where(f => !string.Equals(f, missingFile, StringComparison.Ordinal)).ToArray();
        using var pck = BuildGdpcStream(formatVersion: 3, CleanPckPaths);
        using var zip = BuildZipStream(TopDir, incomplete);

        ShellPackageAuditResult result = ShellPackageAuditor.Audit(
            incomplete, pck, pck.Length, zip, TopDir);

        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains(missingFile, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Corrupt_gdpc_magic_or_encrypted_directory_fails_closed()
    {
        using var badMagic = new MemoryStream(Encoding.ASCII.GetBytes("NOPE0123456789"));
        using var zip = BuildZipStream(TopDir, CleanExportFiles);

        ShellPackageAuditResult badMagicRes = ShellPackageAuditor.Audit(
            CleanExportFiles, badMagic, badMagic.Length, zip, TopDir);
        Assert.False(badMagicRes.Passed);
        Assert.Contains(badMagicRes.Violations, v => v.Contains("GDPC", StringComparison.OrdinalIgnoreCase));

        using var encryptedPck = BuildGdpcStream(formatVersion: 3, CleanPckPaths, packFlags: 1u);
        zip.Position = 0;
        ShellPackageAuditResult encryptedRes = ShellPackageAuditor.Audit(
            CleanExportFiles, encryptedPck, encryptedPck.Length, zip, TopDir);
        Assert.False(encryptedRes.Passed);
        Assert.Contains(encryptedRes.Violations, v => v.Contains("encrypted", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Zip_with_stray_root_entry_outside_top_level_dir_fails_closed()
    {
        using var pck = BuildGdpcStream(formatVersion: 3, CleanPckPaths);
        using var zip = BuildZipStream(TopDir, CleanExportFiles, extraRawEntries: ["stray.txt"], pckBytes: pck.ToArray());

        ShellPackageAuditResult result = ShellPackageAuditor.Audit(
            CleanExportFiles, pck, pck.Length, zip, TopDir);

        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains("stray.txt", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Zip_with_mismatched_pck_size_fails_closed()
    {
        using var pck = BuildGdpcStream(formatVersion: 3, CleanPckPaths);
        using var zip = BuildZipStream(TopDir, CleanExportFiles, pckBytes: [0x01, 0x02]);

        ShellPackageAuditResult result = ShellPackageAuditor.Audit(
            CleanExportFiles, pck, pck.Length, zip, TopDir);

        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains("does not match audited export Pal.Game.pck size", StringComparison.OrdinalIgnoreCase));
    }

    private static readonly string[] EmbeddedExportFiles =
    [
        "Pal.Game.exe",
        "Pal.Game.console.exe",
        "Pal.Game.pck",
        "README-LOCAL-EMBEDDED.txt",
        "data_Pal.Game_windows_x86_64/Pal.Game.dll",
        "data_Pal.Game_windows_x86_64/Pal.Core.dll",
        "data_Pal.Game_windows_x86_64/GodotSharp.dll",
    ];

    private static readonly string[] CompleteEmbeddedPckPaths =
    [
        .. CleanPckPaths,
        "res://Assets/Dialogue/Dialogue/Font.res",
        "res://Assets/Dialogue/Dialogue/Language.zh-Hans.res",
        "res://Assets/Dialogue/Dialogue/Prompt-00.res",
        "res://Assets/Dialogue/Dialogue/Prompt-01.res",
        "res://Assets/Dialogue/Dialogue/Prompt-02.res",
        "res://Assets/World/WorldManifest.res",
        "res://Assets/Audio/PalAudioManifest.res",
        "res://Assets/Audio/Bgm/bgm_01.ogg",
        "res://Assets/Cutscenes/PalCutsceneManifest.res",
        "res://Assets/CampaignData/PalCampaignData.res",
        "res://Assets/UiSprite/Sprites/9.res",
        "res://Assets/EffectSprite/Sprites/10.res",
        "res://Assets/FireEffects/Sprites/0.res",
        "res://Assets/FighterSprites/Sprites/0.res",
        "res://Assets/EnemySprites/Sprites/0.res",
        "res://Assets/ItemBitmaps/Sprites/0.res",
    ];

    [Fact]
    public void Embedded_package_with_complete_core_assets_and_large_pck_passes_and_formats_redacted_manifest()
    {
        using var pck = BuildGdpcStream(formatVersion: 3, CompleteEmbeddedPckPaths);
        long simulatedLargePckLength = ShellPackageAuditor.MaxShellPckBytes + 1024 * 1024;
        using var zip = BuildZipStream(TopDir, EmbeddedExportFiles, pckBytes: pck.ToArray());

        // Use exact pck.Length so zip entry size matches pckByteLength; verify no 10 MB cap violation in embedded mode.
        ShellPackageAuditResult result = ShellPackageAuditor.Audit(
            EmbeddedExportFiles, pck, pck.Length, zip, TopDir, Win64PackageAuditMode.Embedded);

        Assert.True(result.Passed, string.Join("; ", result.Violations));
        Assert.Equal(Win64PackageAuditMode.Embedded, result.Mode);
        Assert.Empty(result.Violations);

        string manifestText = ShellPackageAuditor.FormatPckManifest(result);
        Assert.Contains("Mode: embedded", manifestText);
        Assert.Contains("Status: PASSED", manifestText);
        Assert.Contains("MaxAllowedBytes: unbounded", manifestText);
        Assert.Contains("res://Assets/World/WorldManifest.res", manifestText);
        Assert.DoesNotContain(":\\", manifestText);

        // Also verify oversized pckByteLength (>= 10 MB) does not trigger the shell 10 MB cap violation.
        pck.Position = 0;
        zip.Position = 0;
        ShellPackageAuditResult largeResult = ShellPackageAuditor.Audit(
            EmbeddedExportFiles, pck, simulatedLargePckLength, zip, TopDir, Win64PackageAuditMode.Embedded);
        Assert.DoesNotContain(largeResult.Violations, v => v.Contains("10 MB", StringComparison.OrdinalIgnoreCase));
    }

    private static ShellPackageAuditResult AuditEmbedded(string[] paths)
    {
        using var pck = BuildGdpcStream(formatVersion: 3, paths);
        using var zip = BuildZipStream(TopDir, EmbeddedExportFiles, pckBytes: pck.ToArray());
        return ShellPackageAuditor.Audit(EmbeddedExportFiles, pck, pck.Length, zip, TopDir, Win64PackageAuditMode.Embedded);
    }

    [Theory]
    [InlineData("Language.zh-Hans")]
    [InlineData("Prompt-00")]
    [InlineData("Prompt-01")]
    [InlineData("Prompt-02")]
    public void EmbeddedDialogueRequiresEachStartupResource(string name)
    {
        string missing = $"res://Assets/Dialogue/Dialogue/{name}.res";
        string[] others = CompleteEmbeddedPckPaths.Where(path => path != missing).ToArray();
        Assert.True(AuditEmbedded([.. others, missing[6..] + ".remap"]).Passed);
        var result = AuditEmbedded(others);
        Assert.False(result.Passed, "Win64 accepted missing startup dialogue");
        Assert.Equal($"Embedded Pal.Game.pck is missing required core modern asset: '{missing}'", Assert.Single(result.Violations));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmbeddedCannotRepairWorldPath(bool rooted)
    {
        const string world = "Assets/World/WorldManifest.res";
        string[] others = CompleteEmbeddedPckPaths.Where(path => path != "res://" + world).ToArray();
        Assert.True(AuditEmbedded([.. others, world]).Passed);
        string alias = rooted ? "/" + world : world.Replace('/', '\\');
        var result = AuditEmbedded([.. others, alias]);
        Assert.False(result.Passed, "Win64 repaired a noncanonical World path");
        Assert.Equal($"Embedded Pal.Game.pck is missing required core modern asset: 'res://{world}'", Assert.Single(result.Violations));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmbeddedResourceCaseAliases(bool remap)
    {
        var other = CompleteEmbeddedPckPaths.Where(path => !path.EndsWith(".res", StringComparison.Ordinal));
        var resources = CompleteEmbeddedPckPaths.Where(path => path.EndsWith(".res", StringComparison.Ordinal)).ToArray();
        var canonical = resources.Select(path => remap ? path + ".remap" : path);
        var aliases = resources.Select(path => path[..^4] + (remap ? ".res.REMAP" : ".RES"));
        Assert.True(AuditEmbedded([.. other, .. canonical, .. aliases]).Passed);
        Assert.True(AuditEmbedded([.. other, .. aliases, .. canonical]).Passed, "Win64 lost canonical resources after case aliases");
        var invalid = AuditEmbedded([.. other, .. aliases]);
        Assert.False(invalid.Passed);
        Assert.Equal(resources.Length, invalid.Violations.Count);
        Assert.All(invalid.Violations, violation => Assert.Contains("missing required core modern asset", violation));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmbeddedSpriteRequiresDirectChild(bool remap)
    {
        ShellPackageAuditResult Audit(string prefix) => AuditEmbedded(CompleteEmbeddedPckPaths.Select(path =>
            path.EndsWith("/Sprites/0.res", StringComparison.Ordinal)
                ? path[..^5] + prefix + "0.res" + (remap ? ".remap" : "") : path).ToArray());

        Assert.True(Audit("").Passed);
        var nested = Audit("nested/");
        Assert.False(nested.Passed, "Win64 accepted nested sprite entries");
        Assert.Equal(4, nested.Violations.Count);
        foreach (string domain in new[] { "FireEffects", "FighterSprites", "EnemySprites", "ItemBitmaps" })
            Assert.Contains(nested.Violations, message => message.Contains($"res://Assets/{domain}/Sprites/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("res://Assets/World/WorldManifest.res")]
    [InlineData("res://Assets/CampaignData/PalCampaignData.res")]
    [InlineData("res://Assets/Audio/PalAudioManifest.res")]
    [InlineData("res://Assets/UiSprite/Sprites/9.res")]
    [InlineData("res://Assets/FireEffects/Sprites/0.res")]
    public void Embedded_package_missing_core_modern_asset_fails_closed(string missingPath)
    {
        string[] incomplete = CompleteEmbeddedPckPaths
            .Where(p => !string.Equals(p, missingPath, StringComparison.Ordinal))
            .ToArray();
        using var pck = BuildGdpcStream(formatVersion: 3, incomplete);
        using var zip = BuildZipStream(TopDir, EmbeddedExportFiles, pckBytes: pck.ToArray());

        ShellPackageAuditResult result = ShellPackageAuditor.Audit(
            EmbeddedExportFiles, pck, pck.Length, zip, TopDir, Win64PackageAuditMode.Embedded);

        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains("missing required core modern asset", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("res://Assets/SSS.MKF")]
    [InlineData("res://Assets/Dialogue/m_chs.slf")]
    [InlineData("res://Assets/M.MSG")]
    [InlineData("res://Assets/word.dat")]
    [InlineData("res://Assets/CutsceneVideos/1.avi")]
    [InlineData("res://Editor/PackExternalAssets.tscn")]
    [InlineData("res://Samples/AuthoredBattle/sample.tres")]
    [InlineData("res://Assets/.stamps/world.json")]
    [InlineData("res://Assets/.gdignore")]
    [InlineData("res://Assets/cache-manifest.json")]
    public void Embedded_package_with_forbidden_raw_archive_or_metadata_fails_closed(string forbiddenPath)
    {
        string[] pckPaths = [.. CompleteEmbeddedPckPaths, forbiddenPath];
        using var pck = BuildGdpcStream(formatVersion: 3, pckPaths);
        using var zip = BuildZipStream(TopDir, EmbeddedExportFiles, pckBytes: pck.ToArray());

        ShellPackageAuditResult result = ShellPackageAuditor.Audit(
            EmbeddedExportFiles, pck, pck.Length, zip, TopDir, Win64PackageAuditMode.Embedded);

        Assert.False(result.Passed);
        Assert.Contains(result.Violations, v => v.Contains(forbiddenPath, StringComparison.OrdinalIgnoreCase));
    }

    private static MemoryStream BuildGdpcStream(uint formatVersion, IReadOnlyList<string> paths, uint packFlags = 0u) =>
        GdpcTestFixture.BuildStream(formatVersion, paths, packFlags);

    private static MemoryStream BuildZipStream(
        string topDir,
        IReadOnlyList<string> relativeFiles,
        IReadOnlyList<string>? extraRawEntries = null,
        byte[]? pckBytes = null)
    {
        var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string rel in relativeFiles)
            {
                var entry = archive.CreateEntry($"{topDir}/{rel}");
                using var s = entry.Open();
                if (pckBytes is not null && string.Equals(rel, "Pal.Game.pck", StringComparison.OrdinalIgnoreCase))
                    s.Write(pckBytes);
                else
                    s.WriteByte(0x42);
            }
            if (extraRawEntries is not null)
            {
                foreach (string raw in extraRawEntries)
                {
                    var entry = archive.CreateEntry(raw);
                    using var s = entry.Open();
                    s.WriteByte(0x42);
                }
            }
        }
        ms.Position = 0;
        return ms;
    }
}
