using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core;
using Pal.Extract;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>Game integration tests verifying real PckPacker + ProjectSettings.LoadResourcePack
/// mounting under <c>res://Assets/...</c>, versionless <see cref="PalAssetPackManifest"/>
/// validation, ascending <c>pal-patch-*.pck</c> ordering, single-CLI <c>--assets-pck-dir</c>
/// fail-closed gating, and headless fail-closed exit (never blocking on OS.Alert).</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("Process")]
public class ExternalAssetPackMountTests
{
    [TestCase(Timeout = 20000)]
    public async Task UnsupportedCliArgumentFailsClosedInGameStartup()
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        campaign.BuildPckPair(staging.DirectoryPath, "sig-cli-reject");

        var result = await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath, "--title-menu", "private-argument");
        AssertThat(result.Text.Contains("private-argument", StringComparison.Ordinal)).IsFalse();
        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text.Contains("Unsupported launch arguments", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("--assets-pck-dir", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 20000)]
    public async Task MissingExplicitAssetsPckDirFailsClosedWithoutBlockingInHeadless()
    {
        string missingDir = Path.Combine(
            ProjectSettings.GlobalizePath("res://"),
            "missing-pck-dir-" + Guid.NewGuid().ToString("N"));
        AssertThat(Directory.Exists(missingDir)).IsFalse();

        var result = await MainProcessTests.RunMain("--assets-pck-dir", missingDir);
        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text.Contains("--assets-pck-dir", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("will not fall back", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("make assets-pack", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 30000)]
    public async Task ExplicitDirectoryWinsOverAnotherPlayableEnvironmentAndMissingOverridesNeverFallBack()
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        using var alternate = SyntheticCampaignFixture.Create().WithScenes(scenes =>
            scenes[0] = scenes[0] with { MapId = 2 }).Build();
        string env = Path.Combine(staging.DirectoryPath, "资源");
        string cli = Path.Combine(staging.DirectoryPath, "资源-二");
        campaign.BuildPckPair(env);
        alternate.BuildPckPair(cli);
        Task<MainProcessTests.ProcessResult> Launch(params string[] args) => MainProcessTests.Run(
            ["--headless", "--path", GameProjectMount.GameProjectRoot, "--quit-after", "4", "--", .. args],
            new Dictionary<string, string?> { [ExternalAssetPackPolicy.EnvDirVariable] = env });

        var fromEnv = await Launch();
        AssertThat(fromEnv.ExitCode).IsEqual(0);
        AssertThat(fromEnv.Text).Contains("scene=1; map=1;");
        var fromCli = await Launch("--assets-pck-dir", cli);
        AssertThat(fromCli.ExitCode).IsEqual(0);
        AssertThat(fromCli.Text).Contains("scene=1; map=2;");
        foreach (string dir in new[] { cli + "-missing", staging.DirectoryPath })
        {
            var rejected = await Launch("--assets-pck-dir", dir);
            AssertThat(rejected.ExitCode).IsEqual(1);
            AssertThat(rejected.Text).Contains("mode=pck-mount");
            AssertThat(rejected.Text).Contains(dir == staging.DirectoryPath ? "Missing required" : "does not exist");
            AssertThat(rejected.Text).Contains("will not fall back");
            AssertThat(rejected.Text.Contains("pck-mount-", StringComparison.Ordinal)).IsFalse();
            AssertThat(rejected.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
        }
    }

    [TestCase(false, Timeout = 30000)]
    [TestCase(true, Timeout = 30000)]
    public async Task BasePackRejectsRemapBeforeMount(bool embeddedOverlay)
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        var pair = campaign.BuildPckPair(staging.DirectoryPath);
        string path = embeddedOverlay ? pair.AudioPackPath : pair.AssetsPackPath;
        if (embeddedOverlay) File.Delete(pair.AssetsPackPath);
        var files = ReadPack(path);
        string uri = embeddedOverlay ? "res://Assets/Audio/PalAudioManifest.res" : "res://Assets/EffectSprite/Sprites/10.res";
        string target = uri[..^4] + ".exported.res";
        AssertThat(files[uri].AsSpan().StartsWith("RSCC"u8)).IsTrue();
        files[target] = files[uri];
        files[uri + ".remap"] = Encoding.UTF8.GetBytes($"[remap]\n\npath=\"{target}\"\n");
        Repack(path, files);

        using var project = embeddedOverlay ? SyntheticEmbeddedProjectFixture.CreateFrom(campaign) : null;
        var result = project is null
            ? await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath)
            : await project.RunHeadless("--assets-pck-dir", staging.DirectoryPath);
        AssertThat(result.ExitCode).OverrideFailureMessage($"Expected base remap rejection: exit={result.ExitCode}").IsEqual(1);
        string diagnostic = result.Text.Split('\n').Single(line => line.StartsWith("Startup failed (mode=pck-mount", StringComparison.Ordinal));
        AssertThat(diagnostic).Contains(Path.GetFileName(path));
        AssertThat(diagnostic).Contains(uri + ".remap");
        AssertThat(diagnostic.Split("make assets-pack").Length).IsEqual(2);
        AssertThat(diagnostic.Contains("pck-mount-", StringComparison.Ordinal)).IsFalse();
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 30000)]
    public async Task EmbeddedAcceptsSingleAudioOverlayButComparesTwoExternalSignatures()
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        using var project = SyntheticEmbeddedProjectFixture.CreateFrom(campaign);
        var pair = campaign.BuildPckPair(staging.DirectoryPath, "independent-audio");
        File.Delete(pair.AssetsPackPath);
        var single = await project.RunHeadless("--assets-pck-dir", staging.DirectoryPath);
        AssertThat(single.ExitCode).IsEqual(0);
        AssertThat(single.Text).Contains("PAL_GAME_READY:Core ready");
        staging.WritePack("pal-assets.pck", "assets", "other-signature");
        var mixed = await project.RunHeadless("--assets-pck-dir", staging.DirectoryPath);
        AssertThat(mixed.ExitCode).IsEqual(1);
        AssertThat(mixed.Text).Contains("mismatched PrepareSignature");
        AssertThat(mixed.Text).Contains("make assets-pack");
        AssertThat(mixed.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase("legacy", Timeout = 30000)]
    [TestCase("unused-overlay", Timeout = 30000)]
    [TestCase("missing-overlay", Timeout = 30000)]
    [TestCase("rsrc", Timeout = 30000)]
    [TestCase("legacy-patch", Timeout = 30000)]
    public async Task ManifestMustBelongToItsPackAndBeCompressed(string defect)
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        var pair = campaign.BuildPckPair(staging.DirectoryPath, "sig");
        const string uri = "res://Assets/Packs/pal-audio.manifest.res";
        var files = ReadPack(pair.AudioPackPath);
        bool overlay = defect.EndsWith("-overlay", StringComparison.Ordinal);
        using var project = overlay ? SyntheticEmbeddedProjectFixture.CreateFrom(campaign) : null;
        if (overlay) File.Delete(pair.AssetsPackPath);
        string expected = uri;
        switch (defect)
        {
            case "legacy":
                files.Remove(uri);
                expected = "res://Assets/Packs/pal-audio.manifest.tres";
                files[expected] = "[gd_resource]"u8.ToArray();
                break;
            case "unused-overlay":
                expected = "res://Assets/Audio/unused/nested/file.TrEs";
                files[expected] = [];
                break;
            case "missing-overlay":
                string embedded = Path.Combine(project!.ProjectDirectory, "Assets", "Packs");
                Directory.CreateDirectory(embedded);
                File.WriteAllBytes(Path.Combine(embedded, "pal-audio.manifest.res"), files[uri]);
                files.Remove(uri);
                break;
            case "rsrc":
                string plain = Path.Combine(staging.DirectoryPath, "plain.res");
                var resource = new PalAssetPackManifest { PackKind = "audio", PrepareSignature = "sig" };
                AssertThat(ResourceSaver.Save(resource, plain.Replace('\\', '/'))).IsEqual(Error.Ok);
                files[uri] = File.ReadAllBytes(plain);
                AssertThat(files[uri].AsSpan().StartsWith("RSRC"u8)).IsTrue();
                break;
            case "legacy-patch":
                expected = "pal-patch-01.pck";
                staging.WriteDataPackWithoutManifest(expected, "res://Assets/Packs/pal-patch-01.manifest.TrEs", "[gd_resource]");
                break;
        }
        if (defect != "legacy-patch") Repack(pair.AudioPackPath, files);
        var result = project is null
            ? await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath)
            : await project.RunHeadless("--assets-pck-dir", staging.DirectoryPath);
        AssertThat(result.ExitCode).IsEqual(1);
        string diagnostic = result.Text.Split('\n').Single(line => line.StartsWith("Startup failed (mode=pck-mount", StringComparison.Ordinal));
        AssertThat(diagnostic).Contains(expected);
        AssertThat(diagnostic.Split("make assets-pack").Length).IsEqual(2);
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(false, Timeout = 30000)]
    [TestCase(true, Timeout = 30000)]
    public async Task ForeignBaseEntryCannotOverrideOwner(bool embeddedOverlay)
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        var pair = campaign.BuildPckPair(staging.DirectoryPath);
        string path = embeddedOverlay ? pair.AssetsPackPath : pair.AudioPackPath;
        string owner = embeddedOverlay ? pair.AudioPackPath : pair.AssetsPackPath;
        string uri = embeddedOverlay ? "res://Assets/Audio/PalAudioManifest.res" : "res://Assets/World/WorldManifest.res";
        var files = ReadPack(path);
        files.Add(uri, ReadPack(owner)[uri]);
        Repack(path, files);
        if (embeddedOverlay) File.Delete(owner);
        using var project = embeddedOverlay ? SyntheticEmbeddedProjectFixture.CreateFrom(campaign) : null;
        var result = project is null
            ? await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath)
            : await project.RunHeadless("--assets-pck-dir", staging.DirectoryPath);
        AssertThat(result.ExitCode).OverrideFailureMessage($"Foreign base entry accepted: exit={result.ExitCode}").IsEqual(1);
        string diagnostic = result.Text.Split('\n').Single(line => line.StartsWith("Startup failed (mode=pck-mount", StringComparison.Ordinal));
        AssertThat(diagnostic).Contains(Path.GetFileName(path));
        AssertThat(diagnostic).Contains(uri);
        AssertThat(diagnostic.Split("make assets-pack").Length).IsEqual(2);
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 30000)]
    public async Task ValidPatchRemapSelectsAlternateWorldOverBase()
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        campaign.BuildPckPair(staging.DirectoryPath);
        using var alternate = SyntheticCampaignFixture.Create().WithScenes(scenes =>
            scenes[0] = scenes[0] with { MapId = 2 }).Build();
        using var other = new SyntheticPackDirectoryFixture();
        var files = ReadPack(alternate.BuildPckPair(other.DirectoryPath).AssetsPackPath)
            .Where(kv => kv.Key.StartsWith("res://Assets/World/", StringComparison.Ordinal))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        // Neither the manifest nor the scene at its original URI is replaced by the patch.
        foreach (string uri in new[] { "res://Assets/World/WorldManifest.res", "res://Assets/World/Scenes/Scene-1.res" })
        {
            string target = uri[..^4] + ".exported.res";
            files[target] = files[uri];
            files.Remove(uri);
            files[uri + ".remap"] = Encoding.UTF8.GetBytes($"[remap]\n\npath=\"{target}\"\n");
        }
        Repack(Path.Combine(staging.DirectoryPath, "pal-patch-01-world.pck"), files);

        var result = await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath);
        AssertThat(result.ExitCode).IsEqual(0);
        AssertThat(result.Text).Contains("scene=1; map=2;");
        AssertThat(result.Text).Contains("PAL_GAME_READY:Core ready");
    }

    [TestCase(false, Timeout = 20000)]
    [TestCase(true, Timeout = 20000)]
    public async Task UncompressedRequiredSpriteIsRejectedAfterMount(bool remappedOverlay)
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        var pair = campaign.BuildPckPair(staging.DirectoryPath);
        const string uri = "res://Assets/EffectSprite/Sprites/10.res";
        string source = campaign.EffectSpritesDirectoryUri + "/Sprites/10.res";
        var sprite = ResourceLoader.Load<PalSprite>(source, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        AssertThat(ResourceSaver.Save(sprite, source)).IsEqual(Error.Ok);
        byte[] uncompressed = File.ReadAllBytes(ProjectSettings.GlobalizePath(source));
        AssertThat(uncompressed.AsSpan().StartsWith("RSRC"u8)).IsTrue();
        AssertThat(ResourceLoader.Load<PalSprite>(source, cacheMode: ResourceLoader.CacheMode.IgnoreDeep).SpriteId).IsEqual(10);
        if (remappedOverlay)
        {
            // The original RSCC still exists in the base pack. Godot follows the overlay remap first.
            const string target = "res://Assets/EffectSprite/Sprites/10.exported.res";
            Repack(Path.Combine(staging.DirectoryPath, "pal-patch-01-sprite.pck"), new()
            {
                [uri + ".remap"] = Encoding.UTF8.GetBytes($"[remap]\n\npath=\"{target}\"\n"),
                [target] = uncompressed,
            });
        }
        else
        {
            var files = ReadPack(pair.AssetsPackPath);
            files[uri] = uncompressed;
            Repack(pair.AssetsPackPath, files);
        }

        var result = await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath);
        AssertThat(result.ExitCode).OverrideFailureMessage($"Expected RSCC rejection at {uri}, exit={result.ExitCode}").IsEqual(1);
        string diagnostic = result.Text.Split('\n').Single(line => line.StartsWith("Startup failed (mode=campaign-title", StringComparison.Ordinal));
        AssertThat(diagnostic).Contains(uri + ":");
        AssertThat(diagnostic).Contains("RSCC");
        AssertThat(diagnostic.Split("make assets-pack").Length).IsEqual(2);
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(false, Timeout = 20000)]
    [TestCase(true, Timeout = 20000)]
    public async Task SpriteDirectoryRejectsUncompressedDirectChild(bool overlay) =>
        await CheckSpriteDirectory(overlay, validSibling: false);

    [TestCase(false, Timeout = 20000)]
    [TestCase(true, Timeout = 20000)]
    public async Task SpriteDirectoryAcceptsValidDirectSiblingOrExport(bool overlay) =>
        await CheckSpriteDirectory(overlay, validSibling: true);

    private static async Task CheckSpriteDirectory(bool overlay, bool validSibling)
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        var pair = campaign.BuildPckPair(staging.DirectoryPath);
        var files = ReadPack(pair.AssetsPackPath);
        const string directory = "res://Assets/FireEffects/Sprites/";
        const string uri = directory + "0.res";
        const string target = directory + "nested/exported.res";
        byte[] compressed = files[uri];
        foreach (string name in files.Keys.Where(key => key.StartsWith(directory, StringComparison.Ordinal)).ToArray())
            files.Remove(name);
        string source = campaign.FireSpritesDirectoryUri + "/Sprites/0.res";
        var sprite = ResourceLoader.Load<PalSprite>(source, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        AssertThat(ResourceSaver.Save(sprite, source)).IsEqual(Error.Ok);
        byte[] uncompressed = File.ReadAllBytes(ProjectSettings.GlobalizePath(source));
        AssertThat(uncompressed.AsSpan().StartsWith("RSRC"u8)).IsTrue();
        // A nested RSCC never qualifies by itself. A patch can hide a valid original,
        // or supply an exported logical child without any original at that URI.
        files[directory + "nested/1.res"] = compressed;
        if (!overlay || !validSibling) files[uri] = overlay ? compressed : uncompressed;
        if (validSibling) files[directory + (overlay ? "-invalid.res" : "1.res")] = overlay ? uncompressed : compressed;
        Repack(pair.AssetsPackPath, files);
        if (overlay)
            Repack(Path.Combine(staging.DirectoryPath, "pal-patch-01-sprite.pck"), new()
            {
                [uri + ".remap"] = Encoding.UTF8.GetBytes($"[remap]\n\npath=\"{target}\"\n"),
                [target] = validSibling ? compressed : uncompressed,
            });

        var result = await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath);
        if (validSibling)
        {
            AssertThat(result.ExitCode).IsEqual(0);
            AssertThat(result.Text).Contains("PAL_GAME_READY:Core ready");
            return;
        }
        AssertThat(result.ExitCode).OverrideFailureMessage($"Fire directory accepted RSRC: exit={result.ExitCode}").IsEqual(1);
        string diagnostic = result.Text.Split('\n').Single(line => line.StartsWith("Startup failed (mode=campaign-title", StringComparison.Ordinal));
        AssertThat(diagnostic).Contains(uri);
        AssertThat(diagnostic).Contains("RSCC");
        AssertThat(diagnostic.Split("make assets-pack").Length).IsEqual(2);
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase("UiSprite/Sprites/9.res", Timeout = 20000)]
    [TestCase("EffectSprite/Sprites/10.res", Timeout = 20000)]
    public async Task MissingPackedSpriteFailsAtTheCampaignGateAfterBothManifestsPass(string relative)
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        var pair = campaign.BuildPckPair(staging.DirectoryPath);
        var files = ReadPack(pair.AssetsPackPath);
        string uri = "res://Assets/" + relative;
        AssertThat(files.Remove(uri)).IsTrue();
        Repack(pair.AssetsPackPath, files);

        var result = await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath);

        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text).Contains("mode=campaign-title");
        AssertThat(result.Text).Contains("missing: " + uri + ".");
        AssertThat(result.Text).Contains("make assets-pack");
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 20000)]
    public async Task MissingRequiredAudioPackFailsClosedWithPackNameAndHint()
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        var pair = campaign.BuildPckPair(staging.DirectoryPath);
        File.Delete(pair.AudioPackPath);

        var result = await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath);
        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text).Contains("mode=pck-mount");
        AssertThat(result.Text).Contains("Missing required external asset pack(s)");
        AssertThat(result.Text).Contains(": pal-audio.pck.");
        AssertThat(result.Text.Contains("make assets-pack", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 30000)]
    public async Task ValidRequiredPacksAndOptionalPatchesMountAndStartCleanly()
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        campaign.BuildPckPair(staging.DirectoryPath, "sig-synthetic-mount");
        // Optional patch without manifest -> allowed
        staging.WriteDataPackWithoutManifest("pal-patch-01-nomani.pck", "res://Assets/Packs/patch01-marker.tres", "[gd_resource type=\"Resource\" format=3]\n\n[resource]\n");
        // Optional patch with valid versionless manifest -> allowed
        staging.WritePack(
            "pal-patch-02-valid.pck",
            packKind: ExternalAssetPackPolicy.PatchPackKind,
            prepareSignature: "sig-patch-02");

        var result = await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath);

        AssertThat(result.ExitCode).IsEqual(0);
        AssertThat(result.Text.Contains("PAL_WORLD_MANIFEST_LOADED:", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("PAL_GAME_READY:Core ready", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("ERROR:", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 20000)]
    public async Task MatchingPackSignaturesDoNotBypassTheWorldContentIdentity()
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        var pair = campaign.BuildPckPair(staging.DirectoryPath);
        var files = ReadPack(pair.AssetsPackPath);
        const string uri = "res://Assets/World/GlobalEventObjects.res";
        using var other = SyntheticCampaignFixture.Create().WithSourceIdentity(new string('b', 64)).Build();
        files[uri] = File.ReadAllBytes(Path.Combine(other.DiskRoot, "World/GlobalEventObjects.res"));
        Repack(pair.AssetsPackPath, files);

        var result = await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath);

        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text).Contains("mode=campaign-title");
        AssertThat(result.Text).Contains(uri + ": SourceIdentity mismatch");
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 30000)]
    public async Task AudioFromAnotherPreparationCannotStartEvenWhenBothPacksAreComplete()
    {
        using var campaign = SyntheticCampaignFixture.Create().Build();
        using var selected = new SyntheticPackDirectoryFixture();
        using var other = new SyntheticPackDirectoryFixture();
        var pair = campaign.BuildPckPair(selected.DirectoryPath, "sig-selected");
        var alternate = campaign.BuildPckPair(other.DirectoryPath, "sig-other");
        File.Copy(alternate.AudioPackPath, pair.AudioPackPath, overwrite: true);

        var result = await MainProcessTests.RunMain("--assets-pck-dir", selected.DirectoryPath);

        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text).Contains("mode=pck-mount");
        AssertThat(result.Text).Contains("pal-audio.pck");
        AssertThat(result.Text).Contains("PrepareSignature");
        AssertThat(result.Text).Contains("make assets-pack");
        AssertThat(result.Text.Contains("sig-other", StringComparison.Ordinal)).IsFalse();
        AssertThat(result.Text.Contains("PAL_WORLD_MANIFEST_LOADED", StringComparison.Ordinal)).IsFalse();
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 30000)]
    public async Task AudioManifestSuppliedOnlyByTheAssetsPackCannotStandInForTheAudioPack()
    {
        using var campaign = SyntheticCampaignFixture.Create().Build();
        using var staging = new SyntheticPackDirectoryFixture();
        var pair = campaign.BuildPckPair(staging.DirectoryPath);
        var assets = ReadPack(pair.AssetsPackPath);
        var audio = ReadPack(pair.AudioPackPath);
        var uri = ExternalAssetPackPolicy.GetManifestUri(ExternalAssetPackPolicy.AudioPackFileName);
        assets.Add(uri, audio[uri]);
        audio.Remove(uri);
        Repack(pair.AssetsPackPath, assets);
        Repack(pair.AudioPackPath, audio);

        var result = await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath);

        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text).Contains("mode=pck-mount");
        AssertThat(result.Text).Contains(uri);
        AssertThat(result.Text).Contains("make assets-pack");
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    private static Dictionary<string, byte[]> ReadPack(string path)
    {
        using var stream = File.OpenRead(path);
        var manifest = ShellPackageAuditor.ReadGdpc(stream);
        return manifest.Entries.ToDictionary(entry => entry.Path,
            entry => ShellPackageAuditor.ReadGdpcEntryBytes(stream, manifest, entry));
    }

    private static void Repack(string path, Dictionary<string, byte[]> files)
    {
        var packer = new PckPacker();
        AssertThat(packer.PckStart(path)).IsEqual(Error.Ok);
        foreach (var (uri, bytes) in files)
            AssertThat(packer.AddFileFromBuffer(uri, bytes)).IsEqual(Error.Ok);
        AssertThat(packer.Flush()).IsEqual(Error.Ok);
    }

    [TestCase(Timeout = 20000)]
    public async Task RequiredPackWithMismatchedPackKindFailsClosed()
    {
        using var staging = new SyntheticPackDirectoryFixture();
        staging.WritePack(
            ExternalAssetPackPolicy.AssetsPackFileName,
            packKind: ExternalAssetPackPolicy.AudioPackKind,
            prepareSignature: "sig-bad-kind");
        staging.WritePack(
            ExternalAssetPackPolicy.AudioPackFileName,
            packKind: ExternalAssetPackPolicy.AudioPackKind,
            prepareSignature: "sig-audio");

        var result = await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath);

        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text.Contains("pal-assets.pck", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("PackKind", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("make assets-pack", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 20000)]
    public async Task OptionalPatchPackWithMismatchedPackKindFailsClosed()
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        campaign.BuildPckPair(staging.DirectoryPath, "sig-synthetic-badpatch");
        staging.WritePack(
            "pal-patch-01-badkind.pck",
            packKind: ExternalAssetPackPolicy.AssetsPackKind,
            prepareSignature: "sig-bad");

        var result = await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath);

        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text.Contains("pal-patch-01-badkind.pck", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("PackKind", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("make assets-pack", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 25000)]
    public void GameProjectMount_MountsSyntheticDualBasePcksAndLoadsSceneWithoutLooseAssets()
    {
        using var staging = new SyntheticPackDirectoryFixture();
        const string sceneUri = "res://__pal_test_synthetic_pck/SyntheticScene.tscn";
        const string audioMarkerUri = "res://__pal_test_synthetic_pck/SyntheticAudioMarker.tscn";
        string looseSceneOnDisk = Path.Combine(
            GameProjectMount.GameProjectRoot,
            "__pal_test_synthetic_pck", "SyntheticScene.tscn");
        AssertThat(File.Exists(looseSceneOnDisk)).IsFalse();

        staging.WritePackWithExtraFiles(
            ExternalAssetPackPolicy.AssetsPackFileName,
            packKind: ExternalAssetPackPolicy.AssetsPackKind,
            prepareSignature: "sig-synthetic-e2e",
            extraFiles: new Dictionary<string, string>
            {
                [sceneUri] = "[gd_scene format=3]\n\n[node name=\"SyntheticRoot\" type=\"Node2D\"]\n",
            });
        staging.WritePackWithExtraFiles(
            ExternalAssetPackPolicy.AudioPackFileName,
            packKind: ExternalAssetPackPolicy.AudioPackKind,
            prepareSignature: "sig-synthetic-e2e",
            extraFiles: new Dictionary<string, string>
            {
                [audioMarkerUri] = "[gd_scene format=3]\n\n[node name=\"AudioMarker\" type=\"Node\"]\n",
            });

        GameProjectMount.EnsureMounted(includeRealAssets: true, externalAssetsPackDir: staging.DirectoryPath);

        AssertThat(GameProjectMount.MountedExternalPackDir)
            .IsEqual(Path.TrimEndingDirectorySeparator(Path.GetFullPath(staging.DirectoryPath)));

        AssertThat(ResourceLoader.Exists(sceneUri)).IsTrue();
        var packedScene = ResourceLoader.Load<PackedScene>(sceneUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        AssertThat(packedScene).IsNotNull();
        Node instance = packedScene!.Instantiate();
        try
        {
            AssertThat(instance).IsInstanceOf<Node2D>();
            AssertThat(instance.Name.ToString()).IsEqual("SyntheticRoot");
        }
        finally
        {
            instance.Free();
        }

        AssertThat(ResourceLoader.Exists(audioMarkerUri)).IsTrue();
        var assetsManifest = ResourceLoader.Load<PalAssetPackManifest>(
            ExternalAssetPackPolicy.GetManifestUri(ExternalAssetPackPolicy.AssetsPackFileName),
            cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        var audioManifest = ResourceLoader.Load<PalAssetPackManifest>(
            ExternalAssetPackPolicy.GetManifestUri(ExternalAssetPackPolicy.AudioPackFileName),
            cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        AssertThat(assetsManifest).IsNotNull();
        AssertThat(audioManifest).IsNotNull();
        AssertThat(assetsManifest!.PackKind).IsEqual(ExternalAssetPackPolicy.AssetsPackKind);
        AssertThat(audioManifest!.PackKind).IsEqual(ExternalAssetPackPolicy.AudioPackKind);
        AssertThat(assetsManifest.PrepareSignature).IsEqual("sig-synthetic-e2e");
        AssertThat(audioManifest.PrepareSignature).IsEqual("sig-synthetic-e2e");

        // The production entry cannot establish single-source ownership over an old mount.
        using var fresh = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        campaign.BuildPckPair(fresh.DirectoryPath);
        InvalidDataException? overlap = null;
        try { ExternalAssetPackMounter.Mount(fresh.DirectoryPath, null, false, null); }
        catch (InvalidDataException error) { overlap = error; }
        AssertThat(overlap).IsNotNull();
        AssertThat(overlap!.Message).Contains("res://Assets");
        AssertThat(overlap.Message).Contains("before mounting");
        AssertThat(ResourceLoader.Exists(GameSceneConfiguration.Default.WorldManifest)).IsFalse();

        // Verify PAL_ASSETS_PACK_DIR env var resolution in GameProjectMount
        string? prevEnv = System.Environment.GetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable);
        try
        {
            System.Environment.SetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable, staging.DirectoryPath);
            var envLoc = GameProjectMount.ResolveExternalPackLocation(explicitAssetsPackDir: null);
            AssertThat(envLoc.Source).IsEqual(ExternalAssetPackSource.EnvironmentVariable);
            AssertThat(envLoc.LocationPath).IsEqual(staging.DirectoryPath);
        }
        finally
        {
            System.Environment.SetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable, prevEnv);
        }
    }

    [TestCase(Timeout = 25000)]
    public void GameProjectMount_FailsClosedOnMissingPackOrInvalidManifest()
    {
        // 1. Missing explicit directory
        string missingDir = Path.Combine(
            ProjectSettings.GlobalizePath("res://"),
            "missing-mount-dir-" + Guid.NewGuid().ToString("N"));
        InvalidDataException? missingDirErr = null;
        try
        {
            GameProjectMount.EnsureMounted(includeRealAssets: true, externalAssetsPackDir: missingDir);
        }
        catch (InvalidDataException ex) { missingDirErr = ex; }
        AssertThat(missingDirErr).IsNotNull();
        AssertThat(missingDirErr!.Message.Contains("--assets-pck-dir", StringComparison.Ordinal)).IsTrue();
        AssertThat(missingDirErr.Message.Contains("will not fall back", StringComparison.Ordinal)).IsTrue();

        // 2. Missing required pal-audio.pck
        using var missingAudio = new SyntheticPackDirectoryFixture();
        missingAudio.WritePack(
            ExternalAssetPackPolicy.AssetsPackFileName,
            packKind: ExternalAssetPackPolicy.AssetsPackKind,
            prepareSignature: "sig-missing-audio");
        InvalidDataException? missingAudioErr = null;
        try
        {
            GameProjectMount.EnsureMounted(includeRealAssets: true, externalAssetsPackDir: missingAudio.DirectoryPath);
        }
        catch (InvalidDataException ex) { missingAudioErr = ex; }
        AssertThat(missingAudioErr).IsNotNull();
        AssertThat(missingAudioErr!.Message.Contains("pal-audio.pck", StringComparison.Ordinal)).IsTrue();

        // 3. Mismatched PackKind via PAL_ASSETS_PACK_DIR env var
        using var badKind = new SyntheticPackDirectoryFixture();
        badKind.WritePack(
            ExternalAssetPackPolicy.AssetsPackFileName,
            packKind: ExternalAssetPackPolicy.AudioPackKind,
            prepareSignature: "sig-bad-kind");
        badKind.WritePack(
            ExternalAssetPackPolicy.AudioPackFileName,
            packKind: ExternalAssetPackPolicy.AudioPackKind,
            prepareSignature: "sig-audio");

        string? prevEnv = System.Environment.GetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable);
        InvalidDataException? badKindErr = null;
        try
        {
            System.Environment.SetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable, badKind.DirectoryPath);
            GameProjectMount.EnsureMounted(includeRealAssets: true);
        }
        catch (InvalidDataException ex) { badKindErr = ex; }
        finally
        {
            System.Environment.SetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable, prevEnv);
        }
        AssertThat(badKindErr).IsNotNull();
        AssertThat(badKindErr!.Message.Contains("PackKind", StringComparison.Ordinal)).IsTrue();
        AssertThat(badKindErr.Message.Contains("make assets-pack", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase(Timeout = 30000)]
    public async Task LegacyEmbeddedMarkerRequiresRebuildingAssetsAndEmbeddedPackage()
    {
        using var campaign = SyntheticCampaignFixture.Create().Build();
        using var project = SyntheticEmbeddedProjectFixture.CreateFrom(campaign);
        string marker = Path.Combine(project.ProjectDirectory, "Assets", "Audio", "PalAudioManifest.res");
        File.Move(marker, Path.ChangeExtension(marker, ".tres"));
        var result = await project.RunHeadless();
        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text).Contains("Startup failed");
        AssertThat(result.Text).Contains("Remove loose assets");
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
        AssertThat(result.Text.Contains("make assets-pack", StringComparison.Ordinal))
            .OverrideFailureMessage("Missing embedded assets rebuild hint").IsTrue();
        AssertThat(result.Text).Contains("rebuild the embedded package");
    }

    [TestCase(Timeout = 30000)]
    public async Task EmbeddedCoreAssetsStartDirectlyWithoutExternalPacks()
    {
        using var campaign = SyntheticCampaignFixture.Create().Build();
        using var embeddedProject = SyntheticEmbeddedProjectFixture.CreateFrom(campaign);

        // No CLI arg and stripped PAL_ASSETS_PACK_DIR (default directory has no packs)
        var direct = await embeddedProject.RunHeadless();
        AssertThat(direct.ExitCode).IsEqual(0);
        AssertThat(direct.Text).Contains("PAL_WORLD_MANIFEST_LOADED:");
        AssertThat(direct.Text).Contains("scene=1; map=1;");
        AssertThat(direct.Text).Contains("PAL_GAME_READY:Core ready");
        AssertThat(direct.Text.Contains("ERROR:", StringComparison.Ordinal)).IsFalse();

        // Existing empty external overlay directory is optional in embedded mode and does not block startup
        string emptyOverlayDir = Path.Combine(embeddedProject.ScratchDirectory, "empty-overlay");
        Directory.CreateDirectory(emptyOverlayDir);
        var emptyOverlay = await embeddedProject.RunHeadless("--assets-pck-dir", emptyOverlayDir);
        AssertThat(emptyOverlay.ExitCode).IsEqual(0);
        AssertThat(emptyOverlay.Text).Contains("scene=1; map=1;");
        AssertThat(emptyOverlay.Text).Contains("PAL_GAME_READY:Core ready");

        // Explicit CLI override pointing to a missing overlay directory fails closed
        string missingOverlayDir = Path.Combine(embeddedProject.ScratchDirectory, "missing-overlay");
        var missingOverlay = await embeddedProject.RunHeadless("--assets-pck-dir", missingOverlayDir);
        AssertThat(missingOverlay.ExitCode).IsEqual(1);
        AssertThat(missingOverlay.Text).Contains("--assets-pck-dir");
        AssertThat(missingOverlay.Text).Contains("will not fall back");
        AssertThat(missingOverlay.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 30000)]
    public async Task EmbeddedCoreAssetsWithRemappedMarkersStartDirectlyWithoutExternalPacks()
    {
        using var campaign = SyntheticCampaignFixture.Create().Build();
        using var embeddedProject = SyntheticEmbeddedProjectFixture.CreateFrom(campaign);

        // Simulate Godot 4 exported package where .res markers are replaced by .res.remap + remapped resource
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        foreach (string markerUri in ExternalAssetPackPolicy.EmbeddedCoreAssetMarkerUris)
        {
            string relPath = markerUri["res://".Length..].Replace('/', Path.DirectorySeparatorChar);
            string originalFile = Path.Combine(embeddedProject.ProjectDirectory, relPath);
            AssertThat(File.Exists(originalFile)).IsTrue();

            string remappedUri = markerUri[..^".res".Length] + ".exported.res";
            string remappedFile = Path.Combine(
                embeddedProject.ProjectDirectory,
                remappedUri["res://".Length..].Replace('/', Path.DirectorySeparatorChar));
            File.Move(originalFile, remappedFile);
            File.WriteAllText(
                originalFile + ".remap",
                $"[remap]\n\npath=\"{remappedUri}\"\n",
                utf8NoBom);
            AssertThat(File.Exists(originalFile)).IsFalse();
        }

        var direct = await embeddedProject.RunHeadless();
        AssertThat(direct.ExitCode).IsEqual(0);
        AssertThat(direct.Text).Contains("PAL_WORLD_MANIFEST_LOADED:");
        AssertThat(direct.Text).Contains("scene=1; map=1;");
        AssertThat(direct.Text).Contains("PAL_GAME_READY:Core ready");
        AssertThat(direct.Text.Contains("ERROR:", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 30000)]
    public async Task EmbeddedCoreAssetsApplyExternalOverlayPacksInDeterministicOrder()
    {
        using var embeddedCampaign = SyntheticCampaignFixture.Create().Build();
        using var embeddedProject = SyntheticEmbeddedProjectFixture.CreateFrom(embeddedCampaign);
        using var overlayStaging = new SyntheticPackDirectoryFixture();

        using var map2Campaign = SyntheticCampaignFixture.Create()
            .WithScenes(scenes => scenes[0] = scenes[0] with { MapId = 2 })
            .Build();
        using var map3Campaign = SyntheticCampaignFixture.Create()
            .WithScenes(scenes => scenes[0] = scenes[0] with { MapId = 3 })
            .Build();

        WriteWorldOverlayPatch(map2Campaign, Path.Combine(overlayStaging.DirectoryPath, "pal-patch-01-map2.pck"), embeddedProject.ScratchDirectory);
        var singleOverlay = await embeddedProject.RunHeadless("--assets-pck-dir", overlayStaging.DirectoryPath);
        AssertThat(singleOverlay.ExitCode).IsEqual(0);
        AssertThat(singleOverlay.Text).Contains("scene=1; map=2;");
        AssertThat(singleOverlay.Text).Contains("PAL_GAME_READY:Core ready");

        WriteWorldOverlayPatch(map3Campaign, Path.Combine(overlayStaging.DirectoryPath, "pal-patch-02-map3.pck"), embeddedProject.ScratchDirectory);
        var orderedOverlay = await embeddedProject.RunHeadless("--assets-pck-dir", overlayStaging.DirectoryPath);
        AssertThat(orderedOverlay.ExitCode).IsEqual(0);
        AssertThat(orderedOverlay.Text).Contains("scene=1; map=3;");
        AssertThat(orderedOverlay.Text).Contains("PAL_GAME_READY:Core ready");
    }

    private static void WriteWorldOverlayPatch(
        SyntheticCampaignFixture sourceCampaign,
        string outputPatchPath,
        string scratchDir)
    {
        string tempDir = Path.Combine(scratchDir, "patch-src-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var pair = sourceCampaign.BuildPckPair(tempDir, "sig-overlay-src");
        var worldFiles = ReadPack(pair.AssetsPackPath)
            .Where(kv => kv.Key.StartsWith("res://Assets/World/", StringComparison.Ordinal))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        Repack(outputPatchPath, worldFiles);
    }

    private sealed class SyntheticEmbeddedProjectFixture : IDisposable
    {
        private readonly string rootDir;

        public string ProjectDirectory { get; }
        public string ScratchDirectory { get; }

        private SyntheticEmbeddedProjectFixture(string rootDir)
        {
            this.rootDir = rootDir;
            ProjectDirectory = Path.Combine(rootDir, "project");
            ScratchDirectory = Path.Combine(rootDir, "scratch");
            Directory.CreateDirectory(ProjectDirectory);
            Directory.CreateDirectory(ScratchDirectory);
            File.WriteAllText(Path.Combine(rootDir, ".gdignore"), string.Empty, new UTF8Encoding(false));
        }

        public static SyntheticEmbeddedProjectFixture CreateFrom(SyntheticCampaignFixture campaign)
        {
            string rootDir = Path.Combine(
                ProjectSettings.GlobalizePath("res://"),
                "Assets",
                "RuntimeTests",
                "embedded-host-" + Guid.NewGuid().ToString("N"));
            var fixture = new SyntheticEmbeddedProjectFixture(rootDir);

            string gameRoot = GameProjectMount.GameProjectRoot;
            File.Copy(Path.Combine(gameRoot, "project.godot"), Path.Combine(fixture.ProjectDirectory, "project.godot"), overwrite: true);
            CopyDirectoryRecursive(Path.Combine(gameRoot, "Scenes"), Path.Combine(fixture.ProjectDirectory, "Scenes"));
            CopyDirectoryRecursive(Path.Combine(gameRoot, "Scripts"), Path.Combine(fixture.ProjectDirectory, "Scripts"));
            string monoDir = Path.Combine(gameRoot, ".godot", "mono");
            if (Directory.Exists(monoDir))
                CopyDirectoryRecursive(monoDir, Path.Combine(fixture.ProjectDirectory, ".godot", "mono"));

            string pckScratch = Path.Combine(fixture.ScratchDirectory, "base-pcks");
            Directory.CreateDirectory(pckScratch);
            var pair = campaign.BuildPckPair(pckScratch, "sig-embedded");
            foreach (string packPath in new[] { pair.AssetsPackPath, pair.AudioPackPath })
            {
                foreach ((string uri, byte[] bytes) in ReadPack(packPath))
                {
                    if (!uri.StartsWith("res://Assets/", StringComparison.Ordinal))
                        continue;
                    if (uri.StartsWith(ExternalAssetPackPolicy.ManifestDirectoryUri + "/", StringComparison.Ordinal))
                        continue;
                    string relPath = uri["res://".Length..].Replace('/', Path.DirectorySeparatorChar);
                    string targetPath = Path.Combine(fixture.ProjectDirectory, relPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                    File.WriteAllBytes(targetPath, bytes);
                }
            }

            return fixture;
        }

        public Task<MainProcessTests.ProcessResult> RunHeadless(params string[] userArgs) =>
            MainProcessTests.Run(
                ["--headless", "--path", ProjectDirectory, "--quit-after", "4", "--", .. userArgs]);

        private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
        {
            Directory.CreateDirectory(destinationDir);
            foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(sourceDir, file);
                string target = Path.Combine(destinationDir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
        }

        public void Dispose()
        {
            if (!Directory.Exists(rootDir))
                return;
            var errors = new List<Exception>();
            try { Directory.Delete(rootDir, recursive: true); }
            catch (Exception ex) { errors.Add(ex); }
            if (errors.Count > 0)
                throw new AggregateException($"Failed to clean up synthetic embedded project fixture '{rootDir}'.", errors);
        }
    }

    private sealed class SyntheticPackDirectoryFixture : IDisposable
    {
        private readonly string rootPath;
        private readonly string scratchPath;

        public string DirectoryPath => rootPath;

        public SyntheticPackDirectoryFixture()
        {
            string baseDir = Path.Combine(
                ProjectSettings.GlobalizePath("res://"),
                "Assets",
                "RuntimeTests",
                "pck-mount-" + Guid.NewGuid().ToString("N"));
            rootPath = Path.Combine(baseDir, "packs");
            scratchPath = Path.Combine(baseDir, "scratch");
            Directory.CreateDirectory(rootPath);
            Directory.CreateDirectory(scratchPath);
            File.WriteAllText(Path.Combine(baseDir, ".gdignore"), string.Empty, Encoding.UTF8);
        }

        public void WritePack(
            string packFileName,
            string packKind,
            string prepareSignature,
            string? manifestResUri = null)
        {
            WritePackWithExtraFiles(packFileName, packKind, prepareSignature, extraFiles: null, manifestResUri: manifestResUri);
        }

        public void WritePackWithExtraFiles(
            string packFileName,
            string packKind,
            string prepareSignature,
            IReadOnlyDictionary<string, string>? extraFiles,
            string? manifestResUri = null)
        {
            string targetUri = manifestResUri ?? ExternalAssetPackPolicy.GetManifestUri(packFileName);
            string source = Path.Combine(scratchPath, Guid.NewGuid().ToString("N") + ".res");
            var resource = new PalAssetPackManifest { PackKind = packKind, PrepareSignature = prepareSignature };
            AssertThat(ResourceSaver.Save(resource, source.Replace('\\', '/'), ResourceSaver.SaverFlags.Compress)).IsEqual(Error.Ok);
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            var files = new List<(string ResUri, string SourceFile)> { (targetUri, source) };
            if (extraFiles is not null)
            {
                foreach (var kv in extraFiles)
                {
                    string ext = Path.GetExtension(kv.Key);
                    string tmpFile = Path.Combine(scratchPath, Guid.NewGuid().ToString("N") + (string.IsNullOrEmpty(ext) ? ".txt" : ext));
                    File.WriteAllText(tmpFile, kv.Value, utf8NoBom);
                    files.Add((kv.Key, tmpFile));
                }
            }

            PackFiles(packFileName, files);
        }

        public void WriteDataPackWithoutManifest(string packFileName, string targetResUri, string content)
        {
            string dataFile = Path.Combine(scratchPath, Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(dataFile, content, Encoding.UTF8);
            PackFiles(packFileName, [(targetResUri, dataFile)]);
        }

        private void PackFiles(string packFileName, IReadOnlyList<(string ResUri, string SourceFile)> files)
        {
            string pckPath = Path.Combine(rootPath, packFileName);
            var packer = new PckPacker();
            Error startErr = packer.PckStart(pckPath);
            if (startErr != Error.Ok)
                throw new InvalidOperationException($"PckStart failed for {pckPath}: {startErr}");
            foreach ((string targetResUri, string sourceFile) in files)
            {
                Error addErr = packer.AddFile(targetResUri, sourceFile);
                if (addErr != Error.Ok)
                    throw new InvalidOperationException($"AddFile failed for {targetResUri}: {addErr}");
            }
            Error flushErr = packer.Flush();
            if (flushErr != Error.Ok)
                throw new InvalidOperationException($"Flush failed for {pckPath}: {flushErr}");
        }

        public void Dispose()
        {
            string parentDir = Path.GetDirectoryName(rootPath)!;
            if (!Directory.Exists(parentDir))
                return;
            var errors = new List<Exception>();
            try { Directory.Delete(parentDir, recursive: true); }
            catch (Exception ex) { errors.Add(ex); }
            if (errors.Count > 0)
                throw new AggregateException($"Failed to clean up synthetic pack fixture '{parentDir}'.", errors);
        }
    }
}
