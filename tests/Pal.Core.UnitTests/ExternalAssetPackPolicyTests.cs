using System.IO;
using System.Linq;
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
            ["--unknown-flag", "value", "--assets-pck-dir", "D:/pal-packs"]);
        Assert.Equal("D:/pal-packs", combined.AssetsPackDir);
        Assert.Equal(["--unknown-flag", "value"], combined.RemainingArguments);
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
    public void ResolveLocation_FollowsUnifiedThreeTierPriority()
    {
        // Tier 1: CLI --assets-pck-dir overrides env and default
        var fromCli = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir: "D:/cli-packs",
            envAssetsPackDir: "D:/env-packs",
            isTemplateBuild: true,
            executableDir: "D:/exe-dir",
            worktreeLocalPackDir: "D:/wt/.artifacts/asset-packs");
        Assert.Equal(ExternalAssetPackSource.CliArgument, fromCli.Source);
        Assert.Equal("D:/cli-packs", fromCli.LocationPath);

        // Tier 2: PAL_ASSETS_PACK_DIR overrides default
        var fromEnv = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir: null,
            envAssetsPackDir: "D:/env-packs",
            isTemplateBuild: false,
            executableDir: "D:/exe-dir",
            worktreeLocalPackDir: "D:/wt/.artifacts/asset-packs");
        Assert.Equal(ExternalAssetPackSource.EnvironmentVariable, fromEnv.Source);
        Assert.Equal("D:/env-packs", fromEnv.LocationPath);

        // Tier 3 (template export): executable directory
        var fromExe = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir: null,
            envAssetsPackDir: "",
            isTemplateBuild: true,
            executableDir: "D:/exe-dir",
            worktreeLocalPackDir: "D:/wt/.artifacts/asset-packs");
        Assert.Equal(ExternalAssetPackSource.ExecutableDirectory, fromExe.Source);
        Assert.Equal("D:/exe-dir", fromExe.LocationPath);

        // Tier 3 (non-template / editor / dev / test runner): worktree-local .artifacts/asset-packs
        var fromWorktree = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir: null,
            envAssetsPackDir: null,
            isTemplateBuild: false,
            executableDir: "D:/exe-dir",
            worktreeLocalPackDir: "D:/wt/.artifacts/asset-packs");
        Assert.Equal(ExternalAssetPackSource.WorktreeLocalDirectory, fromWorktree.Source);
        Assert.Equal("D:/wt/.artifacts/asset-packs", fromWorktree.LocationPath);

        // Explicit whitespace CLI or env fails closed
        var whitespaceCliErr = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ResolveLocation("   ", null, isTemplateBuild: false, "D:/exe-dir", "D:/wt/.artifacts/asset-packs"));
        Assert.Contains("--assets-pck-dir", whitespaceCliErr.Message);

        var whitespaceEnvErr = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ResolveLocation(null, "   ", isTemplateBuild: true, "D:/exe-dir", "D:/wt/.artifacts/asset-packs"));
        Assert.Contains("PAL_ASSETS_PACK_DIR", whitespaceEnvErr.Message);

        // Missing default dir fails closed
        Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ResolveLocation(null, null, isTemplateBuild: true, executableDir: " ", worktreeLocalPackDir: "D:/wt/.artifacts/asset-packs"));
        Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ResolveLocation(null, null, isTemplateBuild: false, executableDir: "D:/exe-dir", worktreeLocalPackDir: null));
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
        Assert.Contains("make assets-pack", cliError.Message);

        var envLocation = new ExternalAssetPackLocation(ExternalAssetPackSource.EnvironmentVariable, "D:/missing-env");
        var envError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.BuildMountPlan(envLocation, locationExists: false, []));
        Assert.Contains("PAL_ASSETS_PACK_DIR", envError.Message);
        Assert.Contains("D:/missing-env", envError.Message);
        Assert.Contains("will not fall back", envError.Message);
        Assert.Contains("make assets-pack", envError.Message);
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
        Assert.Contains("make assets-pack", error.Message);
    }

    [Fact]
    public void BuildMountPlan_OrdersRequiredPacksThenAscendingPatchPacksWithCanonicalPalManifestUris()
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
        Assert.Equal("res://Assets/Packs/pal-assets.manifest.tres", plan.Packs[0].ManifestUri);

        Assert.Equal("pal-audio.pck", plan.Packs[1].PackFileName);
        Assert.True(plan.Packs[1].Required);
        Assert.Equal("audio", plan.Packs[1].ExpectedPackKind);
        Assert.Equal("res://Assets/Packs/pal-audio.manifest.tres", plan.Packs[1].ManifestUri);

        Assert.Equal("pal-patch-01-base.pck", plan.Packs[2].PackFileName);
        Assert.False(plan.Packs[2].Required);
        Assert.Equal("patch", plan.Packs[2].ExpectedPackKind);
        Assert.Equal("res://Assets/Packs/pal-patch-01-base.manifest.tres", plan.Packs[2].ManifestUri);

        Assert.Equal("pal-patch-02-dialogue.pck", plan.Packs[3].PackFileName);
        Assert.Equal("pal-patch-10-hotfix.pck", plan.Packs[4].PackFileName);
    }

    [Fact]
    public void ValidateManifest_EnforcesRequiredPresencePackKindAndPrepareSignatureWithoutFormatVersion()
    {
        var requiredEntry = new ExternalAssetPackEntry(
            "pal-assets.pck",
            "res://Assets/Packs/pal-assets.manifest.tres",
            Required: true,
            ExpectedPackKind: "assets");

        ExternalAssetPackPolicy.ValidateManifest(
            requiredEntry,
            new ExternalAssetPackManifestSnapshot("assets", "sig-abc"),
            manifestResourceExists: true);

        var missingError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(requiredEntry, null, manifestResourceExists: false));
        Assert.Contains("pal-assets.pck", missingError.Message);
        Assert.Contains("make assets-pack", missingError.Message);

        var badKindError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(
                requiredEntry,
                new ExternalAssetPackManifestSnapshot("audio", "sig-abc"),
                manifestResourceExists: true));
        Assert.Contains("PackKind", badKindError.Message);
        Assert.Contains("make assets-pack", badKindError.Message);

        var emptySigError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(
                requiredEntry,
                new ExternalAssetPackManifestSnapshot("assets", "   "),
                manifestResourceExists: true));
        Assert.Contains("PrepareSignature", emptySigError.Message);
        Assert.Contains("make assets-pack", emptySigError.Message);
    }

    [Fact]
    public void ValidateManifest_AllowsPatchWithoutManifestButValidatesPackKindAndSignatureWhenPresent()
    {
        var patchEntry = new ExternalAssetPackEntry(
            "pal-patch-01.pck",
            "res://Assets/Packs/pal-patch-01.manifest.tres",
            Required: false,
            ExpectedPackKind: "patch");

        // Optional patch without manifest -> allowed
        ExternalAssetPackPolicy.ValidateManifest(patchEntry, null, manifestResourceExists: false);

        // Optional patch with PackKind = "patch" -> allowed
        ExternalAssetPackPolicy.ValidateManifest(
            patchEntry,
            new ExternalAssetPackManifestSnapshot("patch", "sig-patch"),
            manifestResourceExists: true);

        // Optional patch with mismatched PackKind -> fail-closed
        var kindError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(
                patchEntry,
                new ExternalAssetPackManifestSnapshot("assets", "sig-patch"),
                manifestResourceExists: true));
        Assert.Contains("pal-patch-01.pck", kindError.Message);
        Assert.Contains("PackKind", kindError.Message);

        // Optional patch with corrupt/non-manifest resource at manifest URI -> fail-closed
        var corruptError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.ValidateManifest(patchEntry, null, manifestResourceExists: true));
        Assert.Contains("pal-patch-01.pck", corruptError.Message);
    }

    [Fact]
    public void BuildAndroidExternalPacksDir_ResolvesAppPrivateExternalStoragePacksSubdir()
    {
        Assert.Equal(
            "/storage/emulated/0/Android/data/io.github.fanxiao92.godotpal/files/packs",
            ExternalAssetPackPolicy.BuildAndroidExternalPacksDir());

        Assert.Equal(
            "/sdcard/Android/data/io.github.fanxiao92.godotpal/files/packs",
            ExternalAssetPackPolicy.BuildAndroidExternalPacksDir("/sdcard/"));
    }

    [Fact]
    public void ResolveLocation_AndroidIgnoresCliAndEnvAndResolvesFixedPacksDirectory()
    {
        var resolvedDefault = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir: "D:/cli-packs",
            envAssetsPackDir: "D:/env-packs",
            isTemplateBuild: true,
            executableDir: "D:/exe-dir",
            worktreeLocalPackDir: "D:/wt/.artifacts/asset-packs",
            isAndroid: true);
        Assert.Equal(ExternalAssetPackSource.AndroidExternalPacksDirectory, resolvedDefault.Source);
        Assert.Equal(
            "/storage/emulated/0/Android/data/io.github.fanxiao92.godotpal/files/packs",
            resolvedDefault.LocationPath);

        // Even whitespace CLI/env values are ignored on Android (zero-CLI / zero-env policy)
        var resolvedCustom = ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir: "   ",
            envAssetsPackDir: "   ",
            isTemplateBuild: false,
            executableDir: null,
            worktreeLocalPackDir: null,
            isAndroid: true,
            androidExternalPacksDir: "/sdcard/Android/data/io.github.fanxiao92.godotpal/files/packs");
        Assert.Equal(ExternalAssetPackSource.AndroidExternalPacksDirectory, resolvedCustom.Source);
        Assert.Equal(
            "/sdcard/Android/data/io.github.fanxiao92.godotpal/files/packs",
            resolvedCustom.LocationPath);

        Assert.Throws<InvalidDataException>(() => ExternalAssetPackPolicy.ResolveLocation(
            cliAssetsPackDir: null,
            envAssetsPackDir: null,
            isTemplateBuild: true,
            executableDir: null,
            worktreeLocalPackDir: null,
            isAndroid: true,
            androidExternalPacksDir: "   "));
    }

    [Fact]
    public void BuildMountPlan_AndroidShellMissingPacksUsesAndroidRemediationWithoutDesktopFlags()
    {
        var location = new ExternalAssetPackLocation(
            ExternalAssetPackSource.AndroidExternalPacksDirectory,
            "/storage/emulated/0/Android/data/io.github.fanxiao92.godotpal/files/packs");

        var error = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.BuildMountPlan(location, locationExists: false, []));

        Assert.Contains("Android external packs directory", error.Message);
        Assert.Contains("/storage/emulated/0/Android/data/io.github.fanxiao92.godotpal/files/packs", error.Message);
        Assert.Contains("adb push", error.Message);
        Assert.Contains("make assets-pack", error.Message);
        Assert.DoesNotContain("will not fall back", error.Message);
        Assert.DoesNotContain("--assets-pck-dir", error.Message);
        Assert.DoesNotContain("PAL_ASSETS_PACK_DIR", error.Message);
    }

    [Fact]
    public void BuildOverlayMountPlan_ReturnsEmptyWhenDefaultDirectoryMissingOrContainsOnlyHostPack()
    {
        var androidLocation = new ExternalAssetPackLocation(
            ExternalAssetPackSource.AndroidExternalPacksDirectory,
            "/storage/emulated/0/Android/data/io.github.fanxiao92.godotpal/files/packs");

        var missingAndroidPlan = ExternalAssetPackPolicy.BuildOverlayMountPlan(
            androidLocation,
            locationExists: false,
            []);
        Assert.Same(androidLocation, missingAndroidPlan.Location);
        Assert.Empty(missingAndroidPlan.Packs);

        var exeLocation = new ExternalAssetPackLocation(
            ExternalAssetPackSource.ExecutableDirectory,
            "D:/embedded-win64");
        var missingExePlan = ExternalAssetPackPolicy.BuildOverlayMountPlan(
            exeLocation,
            locationExists: false,
            []);
        Assert.Same(exeLocation, missingExePlan.Location);
        Assert.Empty(missingExePlan.Packs);

        var worktreeLocation = new ExternalAssetPackLocation(
            ExternalAssetPackSource.WorktreeLocalDirectory,
            "D:/wt/.artifacts/asset-packs");
        var missingWorktreePlan = ExternalAssetPackPolicy.BuildOverlayMountPlan(
            worktreeLocation,
            locationExists: false,
            []);
        Assert.Same(worktreeLocation, missingWorktreePlan.Location);
        Assert.Empty(missingWorktreePlan.Packs);

        var hostOnlyPlan = ExternalAssetPackPolicy.BuildOverlayMountPlan(
            exeLocation,
            locationExists: true,
            ["Pal.Game.pck", "pal-patch-.pck", "README.txt"]);
        Assert.Empty(hostOnlyPlan.Packs);
    }

    [Fact]
    public void BuildOverlayMountPlan_FailsClosedWhenExplicitCliOrEnvOverrideDirectoryMissing()
    {
        var cliLocation = new ExternalAssetPackLocation(ExternalAssetPackSource.CliArgument, "D:/missing-overlay-cli");
        var cliError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.BuildOverlayMountPlan(cliLocation, locationExists: false, []));
        Assert.Contains("--assets-pck-dir", cliError.Message);
        Assert.Contains("D:/missing-overlay-cli", cliError.Message);
        Assert.Contains("will not fall back", cliError.Message);

        var envLocation = new ExternalAssetPackLocation(ExternalAssetPackSource.EnvironmentVariable, "D:/missing-overlay-env");
        var envError = Assert.Throws<InvalidDataException>(
            () => ExternalAssetPackPolicy.BuildOverlayMountPlan(envLocation, locationExists: false, []));
        Assert.Contains("PAL_ASSETS_PACK_DIR", envError.Message);
        Assert.Contains("D:/missing-overlay-env", envError.Message);
        Assert.Contains("will not fall back", envError.Message);
    }

    [Fact]
    public void BuildOverlayMountPlan_OrdersOptionalOverlaysDeterministicallyAndAllowsPatchOnly()
    {
        var location = new ExternalAssetPackLocation(
            ExternalAssetPackSource.AndroidExternalPacksDirectory,
            "/storage/emulated/0/Android/data/io.github.fanxiao92.godotpal/files/packs");

        var patchOnly = ExternalAssetPackPolicy.BuildOverlayMountPlan(
            location,
            locationExists: true,
            ["pal-patch-02-fix.pck", "pal-patch-01-base.pck", "Pal.Game.pck"]);
        Assert.Equal(2, patchOnly.Packs.Count);
        Assert.Equal("pal-patch-01-base.pck", patchOnly.Packs[0].PackFileName);
        Assert.False(patchOnly.Packs[0].Required);
        Assert.Equal(ExternalAssetPackPolicy.PatchPackKind, patchOnly.Packs[0].ExpectedPackKind);
        Assert.Equal("pal-patch-02-fix.pck", patchOnly.Packs[1].PackFileName);
        Assert.False(patchOnly.Packs[1].Required);

        var fullOverlay = ExternalAssetPackPolicy.BuildOverlayMountPlan(
            location,
            locationExists: true,
            ["pal-patch-10.pck", "pal-audio.pck", "pal-patch-02.pck", "pal-assets.pck", "Pal.Game.pck"]);
        Assert.Equal(
            ["pal-assets.pck", "pal-audio.pck", "pal-patch-02.pck", "pal-patch-10.pck"],
            fullOverlay.Packs.Select(p => p.PackFileName).ToArray());
        Assert.All(fullOverlay.Packs, entry => Assert.False(entry.Required));
        Assert.Equal(ExternalAssetPackPolicy.AssetsPackKind, fullOverlay.Packs[0].ExpectedPackKind);
        Assert.Equal(ExternalAssetPackPolicy.AudioPackKind, fullOverlay.Packs[1].ExpectedPackKind);
        Assert.Equal(ExternalAssetPackPolicy.PatchPackKind, fullOverlay.Packs[2].ExpectedPackKind);
    }

    [Fact]
    public void EmbeddedCoreAssetMarkerUris_ReferenceCanonicalResAssetsManifests()
    {
        Assert.Contains("res://Assets/World/WorldManifest.tres", ExternalAssetPackPolicy.EmbeddedCoreAssetMarkerUris);
        Assert.Contains("res://Assets/CampaignData/PalCampaignData.tres", ExternalAssetPackPolicy.EmbeddedCoreAssetMarkerUris);
        Assert.Contains("res://Assets/Audio/PalAudioManifest.tres", ExternalAssetPackPolicy.EmbeddedCoreAssetMarkerUris);
        Assert.Contains("res://Assets/Cutscenes/PalCutsceneManifest.tres", ExternalAssetPackPolicy.EmbeddedCoreAssetMarkerUris);
    }
}
