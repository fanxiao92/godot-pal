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
    [InlineData("res://Assets/T3Real/World/Map-1.tres")]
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
    [InlineData("Assets/T3Real/World/Map-1.tres")]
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
