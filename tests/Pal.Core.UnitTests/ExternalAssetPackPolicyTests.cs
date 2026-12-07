using System.IO;
using Pal.Core;
using Xunit;

namespace Pal.Core.UnitTests;

public class ExternalAssetPackPolicyTests
{
    [Fact]
    public void ExtractCliOption_ParsesStandaloneAndCombinedArguments()
    {
        var empty = ExternalAssetPackPolicy.ExtractCliOption([]);
        Assert.Null(empty.AssetsPackDir);
        Assert.Empty(empty.RemainingArguments);

        var standalone = ExternalAssetPackPolicy.ExtractCliOption(["--assets-pck-dir", "D:/pal-packs"]);
        Assert.Equal("D:/pal-packs", standalone.AssetsPackDir);
        Assert.Empty(standalone.RemainingArguments);

        var combined = ExternalAssetPackPolicy.ExtractCliOption(
            ["--world-manifest", "res://Assets/T3Real/World/WorldManifest.tres", "--assets-pck-dir", "D:/pal-packs", "--title-menu"]);
        Assert.Equal("D:/pal-packs", combined.AssetsPackDir);
        Assert.Equal(
            ["--world-manifest", "res://Assets/T3Real/World/WorldManifest.tres", "--title-menu"],
            combined.RemainingArguments);
    }

    [Theory]
    [InlineData("--assets-pck-dir")]
    [InlineData("--assets-pck-dir", "")]
    [InlineData("--assets-pck-dir", "--title-menu")]
    [InlineData("--assets-pck-dir", "D:/a", "--assets-pck-dir", "D:/b")]
    public void ExtractCliOption_RejectsMissingOrDuplicateValues(params string[] args)
    {
        Assert.Throws<InvalidDataException>(() => ExternalAssetPackPolicy.ExtractCliOption(args));
    }

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(true, "D:/packs", true)]
    [InlineData(false, null, false)]
    [InlineData(false, "   ", false)]
    [InlineData(false, "D:/packs", true)]
    public void ShouldMountExternalPacks_DefaultsToTemplateOnlyWithExplicitCliOptIn(
        bool isTemplateBuild,
        string? cliDir,
        bool expected)
    {
        Assert.Equal(expected, ExternalAssetPackPolicy.ShouldMountExternalPacks(isTemplateBuild, cliDir));
    }

    [Theory]
    [InlineData(true, null, null, true)]
    [InlineData(false, null, "", false)]
    [InlineData(false, null, "   ", true)]
    [InlineData(false, null, "D:/env-packs", true)]
    [InlineData(false, "D:/cli-packs", null, true)]
    public void ShouldMountExternalPacks_SupportsExplicitEnvOptIn(
        bool isTemplateBuild,
        string? cliDir,
        string? envDir,
        bool expected)
    {
        Assert.Equal(expected, ExternalAssetPackPolicy.ShouldMountExternalPacks(isTemplateBuild, cliDir, envDir));
    }

    [Fact]
    public void ResolveTestRunnerLocation_FollowsExplicitThenEnvThenWorktreeLocalThenNull()
    {
        var fromCli = ExternalAssetPackPolicy.ResolveTestRunnerLocation(
            "D:/cli-packs", "D:/env-packs", "D:/wt/.artifacts/asset-packs", worktreeLocalHasCompleteBasePacks: true);
        Assert.NotNull(fromCli);
        Assert.Equal(ExternalAssetPackSource.CliArgument, fromCli!.Source);
        Assert.Equal("D:/cli-packs", fromCli.LocationPath);

        var fromEnv = ExternalAssetPackPolicy.ResolveTestRunnerLocation(
            null, "D:/env-packs", "D:/wt/.artifacts/asset-packs", worktreeLocalHasCompleteBasePacks: true);
        Assert.NotNull(fromEnv);
        Assert.Equal(ExternalAssetPackSource.EnvironmentVariable, fromEnv!.Source);
        Assert.Equal("D:/env-packs", fromEnv.LocationPath);

        var fromLocal = ExternalAssetPackPolicy.ResolveTestRunnerLocation(
            null, null, "D:/wt/.artifacts/asset-packs", worktreeLocalHasCompleteBasePacks: true);
        Assert.NotNull(fromLocal);
        Assert.Equal(ExternalAssetPackSource.WorktreeLocalDirectory, fromLocal!.Source);
        Assert.Equal("D:/wt/.artifacts/asset-packs", fromLocal.LocationPath);

        var fallbackNull = ExternalAssetPackPolicy.ResolveTestRunnerLocation(
            null, null, "D:/wt/.artifacts/asset-packs", worktreeLocalHasCompleteBasePacks: false);
        Assert.Null(fallbackNull);

        Assert.Throws<InvalidDataException>(() =>
            ExternalAssetPackPolicy.ResolveTestRunnerLocation("   ", null, "D:/wt/.artifacts/asset-packs", true));
        Assert.Throws<InvalidDataException>(() =>
            ExternalAssetPackPolicy.ResolveTestRunnerLocation(null, "   ", "D:/wt/.artifacts/asset-packs", true));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void ShouldShowFailureAlert_OnlyInNonHeadlessTemplateBuilds(
        bool isTemplateBuild,
        bool isHeadless,
        bool expected)
    {
        Assert.Equal(expected, ExternalAssetPackPolicy.ShouldShowFailureAlert(isTemplateBuild, isHeadless));
    }

    [Fact]
    public void ResolveLocation_FollowsStrictCliThenEnvThenExecutablePriority()
    {
        var fromCli = ExternalAssetPackPolicy.ResolveLocation("D:/cli-packs", "D:/env-packs", "D:/exe-dir");
        Assert.Equal(ExternalAssetPackSource.CliArgument, fromCli.Source);
        Assert.Equal("D:/cli-packs", fromCli.LocationPath);

        var fromEnv = ExternalAssetPackPolicy.ResolveLocation(null, "D:/env-packs", "D:/exe-dir");
        Assert.Equal(ExternalAssetPackSource.EnvironmentVariable, fromEnv.Source);
        Assert.Equal("D:/env-packs", fromEnv.LocationPath);

        var fromExeWhenEnvEmpty = ExternalAssetPackPolicy.ResolveLocation(null, "", "D:/exe-dir");
        Assert.Equal(ExternalAssetPackSource.ExecutableDirectory, fromExeWhenEnvEmpty.Source);
        Assert.Equal("D:/exe-dir", fromExeWhenEnvEmpty.LocationPath);

        var whitespaceEnvErr = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ResolveLocation(null, "   ", "D:/exe-dir"));
        Assert.Contains("PAL_ASSETS_PACK_DIR", whitespaceEnvErr.Message);
    }

    [Fact]
    public void BuildMountPlan_FailsClosedWhenExplicitCliOrEnvLocationMissingWithoutFallback()
    {
        var cliLocation = new ExternalAssetPackLocation(ExternalAssetPackSource.CliArgument, "D:/missing-cli");
        var cliError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.BuildMountPlan(cliLocation, locationExists: false, []));
        Assert.Contains("--assets-pck-dir", cliError.Message);
        Assert.Contains("D:/missing-cli", cliError.Message);
        Assert.Contains("will not fall back", cliError.Message);
        Assert.Contains("./pal.ps1 assets pack", cliError.Message);

        var envLocation = new ExternalAssetPackLocation(ExternalAssetPackSource.EnvironmentVariable, "D:/missing-env");
        var envError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.BuildMountPlan(envLocation, locationExists: false, []));
        Assert.Contains("PAL_ASSETS_PACK_DIR", envError.Message);
        Assert.Contains("D:/missing-env", envError.Message);
        Assert.Contains("will not fall back", envError.Message);
        Assert.Contains("./pal.ps1 assets pack", envError.Message);
    }

    [Theory]
    [InlineData(new string[] { }, new[] { "pal-assets.pck", "pal-audio.pck" })]
    [InlineData(new[] { "pal-assets.pck" }, new[] { "pal-audio.pck" })]
    [InlineData(new[] { "pal-audio.pck" }, new[] { "pal-assets.pck" })]
    public void BuildMountPlan_ReportsExactMissingRequiredPacks(string[] present, string[] expectedMissing)
    {
        var location = new ExternalAssetPackLocation(ExternalAssetPackSource.ExecutableDirectory, "D:/game");
        var error = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.BuildMountPlan(location, locationExists: true, present));

        foreach (string missingPack in expectedMissing)
            Assert.Contains(missingPack, error.Message);
        Assert.Contains("D:/game", error.Message);
        Assert.Contains("PAL_ASSETS_PACK_DIR", error.Message);
        Assert.Contains("--assets-pck-dir", error.Message);
        Assert.Contains("./pal.ps1 assets pack", error.Message);
    }

    [Fact]
    public void BuildMountPlan_OrdersRequiredPacksThenAscendingPatchPacks()
    {
        var location = new ExternalAssetPackLocation(ExternalAssetPackSource.ExecutableDirectory, "D:/game");
        string[] entries =
        [
            "Pal.Game.pck",
            "pal-patch-10-hotfix.pck",
            "pal-audio.pck",
            "pal-patch-.pck",
            "pal-patch-02-dialogue.pck",
            "pal-patch-01-base.pck",
            "readme.txt",
            "pal-assets.pck",
        ];

        var plan = ExternalAssetPackPolicy.BuildMountPlan(location, locationExists: true, entries);

        Assert.Equal(5, plan.Packs.Count);
        Assert.Equal("pal-assets.pck", plan.Packs[0].PackFileName);
        Assert.True(plan.Packs[0].Required);
        Assert.Equal("assets", plan.Packs[0].ExpectedPackKind);
        Assert.Equal("res://Assets/T3Real/Packs/pal-assets.manifest.tres", plan.Packs[0].ManifestUri);

        Assert.Equal("pal-audio.pck", plan.Packs[1].PackFileName);
        Assert.True(plan.Packs[1].Required);
        Assert.Equal("audio", plan.Packs[1].ExpectedPackKind);
        Assert.Equal("res://Assets/T3Real/Packs/pal-audio.manifest.tres", plan.Packs[1].ManifestUri);

        Assert.Equal("pal-patch-01-base.pck", plan.Packs[2].PackFileName);
        Assert.False(plan.Packs[2].Required);
        Assert.Equal("res://Assets/T3Real/Packs/pal-patch-01-base.manifest.tres", plan.Packs[2].ManifestUri);

        Assert.Equal("pal-patch-02-dialogue.pck", plan.Packs[3].PackFileName);
        Assert.Equal("pal-patch-10-hotfix.pck", plan.Packs[4].PackFileName);
    }

    [Fact]
    public void ValidateManifest_EnforcesFormatVersionAndRequiredPresence()
    {
        var requiredEntry = new ExternalAssetPackEntry(
            "pal-assets.pck",
            "res://Assets/T3Real/Packs/pal-assets.manifest.tres",
            Required: true,
            ExpectedPackKind: "assets");

        ExternalAssetPackPolicy.ValidateManifest(
            requiredEntry,
            new ExternalAssetPackManifestSnapshot(2, "assets", "sig-abc"),
            manifestResourceExists: true);

        var missingError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(requiredEntry, null, manifestResourceExists: false));
        Assert.Contains("pal-assets.pck", missingError.Message);
        Assert.Contains("./pal.ps1 assets pack", missingError.Message);

        var badVersionError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(
                requiredEntry,
                new ExternalAssetPackManifestSnapshot(1, "assets", "sig-abc"),
                manifestResourceExists: true));
        Assert.Contains("FormatVersion 1", badVersionError.Message);
        Assert.Contains("expected 2", badVersionError.Message);
        Assert.Contains("./pal.ps1 assets pack", badVersionError.Message);

        var badKindError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(
                requiredEntry,
                new ExternalAssetPackManifestSnapshot(2, "audio", "sig-abc"),
                manifestResourceExists: true));
        Assert.Contains("PackKind", badKindError.Message);
        Assert.Contains("./pal.ps1 assets pack", badKindError.Message);
    }

    [Fact]
    public void ValidateManifest_AllowsPatchWithoutManifestButValidatesFormatVersionWhenPresent()
    {
        var patchEntry = new ExternalAssetPackEntry(
            "pal-patch-01.pck",
            "res://Assets/T3Real/Packs/pal-patch-01.manifest.tres",
            Required: false,
            ExpectedPackKind: null);

        // Optional patch without manifest -> allowed
        ExternalAssetPackPolicy.ValidateManifest(patchEntry, null, manifestResourceExists: false);

        // Optional patch with FormatVersion = 2 -> allowed
        ExternalAssetPackPolicy.ValidateManifest(
            patchEntry,
            new ExternalAssetPackManifestSnapshot(2, "patch", "sig-patch"),
            manifestResourceExists: true);

        // Optional patch with FormatVersion != 1 -> fail-closed
        var versionError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(
                patchEntry,
                new ExternalAssetPackManifestSnapshot(99, "patch", "sig-patch"),
                manifestResourceExists: true));
        Assert.Contains("pal-patch-01.pck", versionError.Message);
        Assert.Contains("FormatVersion 99", versionError.Message);

        // Optional patch with corrupt/non-manifest resource at manifest URI -> fail-closed
        var corruptError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(patchEntry, null, manifestResourceExists: true));
        Assert.Contains("pal-patch-01.pck", corruptError.Message);
    }
}
