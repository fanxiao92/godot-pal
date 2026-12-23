using System.Text;
using System.Text.RegularExpressions;
using Pal.Build.Core;
using Xunit;

namespace Pal.Build.Tests;

public sealed class PackageWorkflowContractTests
{
    private static string ReadPackageWorkflow()
    {
        var repoRoot = RepoRootResolver.Resolve(null, AppContext.BaseDirectory);
        var workflowPath = Path.Combine(repoRoot, ".github", "workflows", "package.yml");
        Assert.True(File.Exists(workflowPath), $"Expected workflow file to exist: {workflowPath}");
        return File.ReadAllText(workflowPath, Encoding.UTF8).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static string ExtractJobSection(string yaml, string jobName)
    {
        var match = Regex.Match(
            yaml,
            $@"(?ms)^  {Regex.Escape(jobName)}:\n(.*?)(?=^  [A-Za-z0-9_-]+:\n|\z)");
        Assert.True(match.Success, $"Expected job '{jobName}:' in .github/workflows/package.yml.");
        return match.Value;
    }

    [Fact]
    public void PackageWorkflow_ContainsAndroidShellJobOnUbuntu2404_WithRequiredCachesAndToolchainSetup()
    {
        var yaml = ReadPackageWorkflow();
        var androidJob = ExtractJobSection(yaml, "package-android");

        Assert.Contains("runs-on: ubuntu-24.04", androidJob, StringComparison.Ordinal);
        Assert.Contains("global-json-file: global.json", androidJob, StringComparison.Ordinal);

        // Preinstalled JDK 17 & Android SDK reuse + Android 36 / build-tools 36.1.0 setup
        Assert.Contains("JAVA_HOME_17_X64", androidJob, StringComparison.Ordinal);
        Assert.Contains("ANDROID_HOME", androidJob, StringComparison.Ordinal);
        Assert.Contains("sdkmanager", androidJob, StringComparison.Ordinal);
        Assert.Contains("platforms;android-36", androidJob, StringComparison.Ordinal);
        Assert.Contains("build-tools;36.1.0", androidJob, StringComparison.Ordinal);

        // Required toolchain & dependency caches: NuGet, Godot Linux, Godot export templates, Gradle, Android SDK
        Assert.Contains("~/.nuget/packages", androidJob, StringComparison.Ordinal);
        Assert.Contains("godot-linux-4.7.2-stable-mono", androidJob, StringComparison.Ordinal);
        Assert.Contains("~/.local/share/godot/export_templates/4.7.2.stable.mono", androidJob, StringComparison.Ordinal);
        Assert.Contains("~/.gradle/caches", androidJob, StringComparison.Ordinal);
        Assert.Contains("~/.gradle/wrapper", androidJob, StringComparison.Ordinal);
        Assert.Contains("platforms/android-36", androidJob, StringComparison.Ordinal);
        Assert.Contains("build-tools/36.1.0", androidJob, StringComparison.Ordinal);

        // Runs android doctor + debug shell packaging + uploads APK, SHA256SUMS.txt, apk-manifest.txt
        Assert.Contains("-- android doctor", androidJob, StringComparison.Ordinal);
        Assert.Contains("-- package android", androidJob, StringComparison.Ordinal);
        Assert.Contains("--signing debug", androidJob, StringComparison.Ordinal);
        Assert.Contains("-android-arm64-engine.apk", androidJob, StringComparison.Ordinal);
        Assert.Contains("SHA256SUMS.txt", androidJob, StringComparison.Ordinal);
        Assert.Contains("apk-manifest.txt", androidJob, StringComparison.Ordinal);
    }

    [Fact]
    public void PackageWorkflow_NeverEnablesEmbedAssetsOrReleaseSigningOrSecrets()
    {
        var yaml = ReadPackageWorkflow();

        Assert.DoesNotContain("--embed-assets", yaml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("EMBED_ASSETS", yaml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("--signing release", yaml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PAL_ANDROID_KEYSTORE", yaml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secrets.", yaml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PackageWorkflow_ReleaseJobCollectsBothWin64AndAndroidShellsAndUpdatesReleaseNotes()
    {
        var yaml = ReadPackageWorkflow();
        var releaseJob = ExtractJobSection(yaml, "release");

        Assert.Contains("package-win64", releaseJob, StringComparison.Ordinal);
        Assert.Contains("package-android", releaseJob, StringComparison.Ordinal);
        Assert.Contains("needs.package-win64.outputs.artifact_name", releaseJob, StringComparison.Ordinal);
        Assert.Contains("needs.package-android.outputs.artifact_name", releaseJob, StringComparison.Ordinal);
        Assert.Contains("-win-x64-engine.zip", releaseJob, StringComparison.Ordinal);
        Assert.Contains("-android-arm64-engine.apk", releaseJob, StringComparison.Ordinal);
        Assert.Contains("SHA256SUMS.txt", releaseJob, StringComparison.Ordinal);

        // Dual-platform zero-copyright notice & Android adb push external pack instructions
        Assert.Contains("Zero-Copyright Notice", releaseJob, StringComparison.Ordinal);
        Assert.Contains("零版权声明", releaseJob, StringComparison.Ordinal);
        Assert.Contains("adb push", releaseJob, StringComparison.Ordinal);
        Assert.Contains("/storage/emulated/0/Android/data/io.github.fanxiao92.godotpal/files/packs", releaseJob, StringComparison.Ordinal);
    }
}
