using System.Text;
using Xunit;

namespace Pal.Extract.Tests;

public sealed class AuditApkCliTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"pal-audit-apk-cli-{Guid.NewGuid():N}");
    private readonly string apkPath;
    private readonly string manifestPath;

    public AuditApkCliTests()
    {
        Directory.CreateDirectory(root);
        apkPath = Path.Combine(root, "godot-pal-v0.1.0-android-arm64-engine.apk");
        manifestPath = Path.Combine(root, "apk-manifest.txt");
    }

    [Fact]
    public async Task Audit_apk_cli_shell_mode_exits_0_and_writes_redacted_manifest()
    {
        using (var ms = ApkTestFixture.BuildApkStream(
            ApkTestFixture.CleanShellEntries,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]))
        {
            File.WriteAllBytes(apkPath, ms.ToArray());
        }

        var result = await CliProcess.Run(
            root,
            "audit-apk",
            "--apk", apkPath,
            "--mode", "shell",
            "--manifest-out", manifestPath);

        Assert.True(result.ExitCode == 0, $"stdout={result.Stdout}\nstderr={result.Stderr}");
        Assert.Contains("APK Package Audit (shell): PASS", result.Stdout);
        Assert.True(File.Exists(manifestPath));
        string manifest = File.ReadAllText(manifestPath, Encoding.UTF8);
        Assert.Contains("Mode: shell", manifest);
        Assert.Contains("Status: PASSED", manifest);
        Assert.Contains("SigningSchemes: v2", manifest);
        Assert.DoesNotContain(root, manifest, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Audit_apk_cli_embedded_mode_exits_0_and_writes_redacted_manifest()
    {
        string[] entries = [.. ApkTestFixture.CleanShellEntries, .. ApkTestFixture.CleanEmbeddedCoreAssetEntries];
        using (var ms = ApkTestFixture.BuildApkStream(
            entries,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]))
        {
            File.WriteAllBytes(apkPath, ms.ToArray());
        }

        var result = await CliProcess.Run(
            root,
            "audit-apk",
            "--apk", apkPath,
            "--mode", "embedded",
            "--manifest-out", manifestPath);

        Assert.True(result.ExitCode == 0, $"stdout={result.Stdout}\nstderr={result.Stderr}");
        Assert.Contains("APK Package Audit (embedded): PASS", result.Stdout);
        Assert.True(File.Exists(manifestPath));
        string manifest = File.ReadAllText(manifestPath, Encoding.UTF8);
        Assert.Contains("Mode: embedded", manifest);
        Assert.Contains("Status: PASSED", manifest);
        Assert.DoesNotContain(root, manifest, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Audit_apk_cli_exits_1_when_shell_apk_contains_forbidden_asset()
    {
        string[] entries = [.. ApkTestFixture.CleanShellEntries, "assets/Assets/World/WorldManifest.tres"];
        using (var ms = ApkTestFixture.BuildApkStream(
            entries,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]))
        {
            File.WriteAllBytes(apkPath, ms.ToArray());
        }

        var result = await CliProcess.Run(
            root,
            "audit-apk",
            "--apk", apkPath,
            "--mode", "shell",
            "--manifest-out", manifestPath);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("APK Package Audit (shell): FAIL", result.Stderr);
        Assert.Contains("assets/Assets/World/WorldManifest.tres", result.Stderr);
    }

    [Fact]
    public async Task Audit_apk_cli_exits_1_when_embedded_apk_is_missing_core_assets()
    {
        using (var ms = ApkTestFixture.BuildApkStream(
            ApkTestFixture.CleanShellEntries,
            signingBlockSchemeIds: [ApkTestFixture.ApkSigSchemeV2Id]))
        {
            File.WriteAllBytes(apkPath, ms.ToArray());
        }

        var result = await CliProcess.Run(
            root,
            "audit-apk",
            "--apk", apkPath,
            "--mode", "embedded");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("APK Package Audit (embedded): FAIL", result.Stderr);
        Assert.Contains("WorldManifest.tres", result.Stderr);
    }

    [Fact]
    public async Task Audit_apk_cli_exits_2_on_missing_or_invalid_args()
    {
        var missingMode = await CliProcess.Run(root, "audit-apk", "--apk", apkPath);
        Assert.Equal(2, missingMode.ExitCode);
        Assert.Contains("Unsupported arguments for audit-apk", missingMode.Stderr);

        var invalidMode = await CliProcess.Run(root, "audit-apk", "--apk", apkPath, "--mode", "bogus");
        Assert.Equal(2, invalidMode.ExitCode);
        Assert.Contains("Unsupported arguments for audit-apk", invalidMode.Stderr);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }
}
