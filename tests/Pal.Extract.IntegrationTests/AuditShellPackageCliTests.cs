using System.IO.Compression;
using System.Text;
using Xunit;

namespace Pal.Extract.Tests;

public sealed class AuditShellPackageCliTests : IDisposable
{
    private const string TopDir = "godot-pal-v0.1.0-win-x64";
    private readonly string root = Path.Combine(Path.GetTempPath(), $"pal-audit-shell-cli-{Guid.NewGuid():N}");
    private readonly string exportDir;
    private readonly string zipPath;
    private readonly string manifestPath;

    public AuditShellPackageCliTests()
    {
        exportDir = Path.Combine(root, "staging", TopDir);
        zipPath = Path.Combine(root, "godot-pal-v0.1.0-win-x64-engine.zip");
        manifestPath = Path.Combine(root, "pck-manifest.txt");
        Directory.CreateDirectory(exportDir);
    }

    [Fact]
    public async Task Audit_shell_package_cli_exits_0_and_writes_redacted_manifest_on_clean_shell()
    {
        WriteCleanShellExport(exportDir, pckPaths: ["res://project.binary", "res://Scenes/Main.tscn"]);
        ZipFile.CreateFromDirectory(Path.Combine(root, "staging"), zipPath, CompressionLevel.Fastest, includeBaseDirectory: false);

        var result = await CliProcess.Run(
            root,
            "audit-shell-package",
            "--export-dir", exportDir,
            "--zip", zipPath,
            "--top-level", TopDir,
            "--manifest-out", manifestPath);

        Assert.True(result.ExitCode == 0, $"stdout={result.Stdout}\nstderr={result.Stderr}");
        Assert.Contains("Shell Package Audit: PASS", result.Stdout);
        Assert.True(File.Exists(manifestPath));
        string manifest = File.ReadAllText(manifestPath, Encoding.UTF8);
        Assert.Contains("Status: PASSED", manifest);
        Assert.Contains("res://project.binary", manifest);
        Assert.DoesNotContain(root, manifest, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Audit_shell_package_cli_exits_1_when_pck_contains_forbidden_asset()
    {
        WriteCleanShellExport(exportDir, pckPaths: ["res://project.binary", "res://Assets/T3Real/World/Map-1.tres"]);
        ZipFile.CreateFromDirectory(Path.Combine(root, "staging"), zipPath, CompressionLevel.Fastest, includeBaseDirectory: false);

        var result = await CliProcess.Run(
            root,
            "audit-shell-package",
            "--export-dir", exportDir,
            "--zip", zipPath,
            "--top-level", TopDir,
            "--manifest-out", manifestPath);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Shell Package Audit: FAIL", result.Stderr);
        Assert.Contains("res://Assets/T3Real/World/Map-1.tres", result.Stderr);
    }

    [Fact]
    public async Task Audit_shell_package_cli_exits_2_on_missing_required_args()
    {
        var result = await CliProcess.Run(root, "audit-shell-package", "--export-dir", exportDir);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Unsupported arguments for audit-shell-package", result.Stderr);
    }

    private static void WriteCleanShellExport(string dir, IReadOnlyList<string> pckPaths)
    {
        string dataDir = Path.Combine(dir, "data_Pal.Game_windows_x86_64");
        Directory.CreateDirectory(dataDir);
        File.WriteAllBytes(Path.Combine(dir, "Pal.Game.exe"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(dir, "Pal.Game.console.exe"), [0x4D, 0x5A]);
        File.WriteAllText(Path.Combine(dir, "README-ASSETS.txt"), "Place pal-assets.pck and pal-audio.pck here.\n");
        File.WriteAllBytes(Path.Combine(dataDir, "Pal.Game.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(dataDir, "Pal.Core.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(dataDir, "GodotSharp.dll"), [0x4D, 0x5A]);

        using var fs = File.Create(Path.Combine(dir, "Pal.Game.pck"));
        GdpcTestFixture.WriteToStream(fs, formatVersion: 3u, pckPaths, entrySize: 16UL);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }
}
