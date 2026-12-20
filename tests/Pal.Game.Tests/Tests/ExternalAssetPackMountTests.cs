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
/// mounting under <c>res://Assets/Pal/...</c>, versionless <see cref="PalAssetPackManifest"/>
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

    [TestCase("UiSprite/Sprites/9.res", Timeout = 20000)]
    [TestCase("EffectSprite/Sprites/10.res", Timeout = 20000)]
    public async Task MissingPackedSpriteFailsAtTheCampaignGateAfterBothManifestsPass(string relative)
    {
        using var staging = new SyntheticPackDirectoryFixture();
        using var campaign = SyntheticCampaignFixture.Create().Build();
        var pair = campaign.BuildPckPair(staging.DirectoryPath);
        var files = ReadPack(pair.AssetsPackPath);
        string uri = "res://Assets/Pal/" + relative;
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
        staging.WriteDataPackWithoutManifest("pal-patch-01-nomani.pck", "res://Assets/Pal/Packs/patch01-marker.txt", "p1");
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
        const string uri = "res://Assets/Pal/World/GlobalEventObjects.tres";
        files[uri] = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(files[uri])
            .Replace(campaign.SourceIdentity, new string('b', 64), StringComparison.Ordinal));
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
        const string audioMarkerUri = "res://__pal_test_synthetic_pck/SyntheticAudioMarker.tres";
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
                [audioMarkerUri] = "[gd_resource type=\"Resource\" format=3]\n\n[resource]\n",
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
        AssertThat(overlap!.Message).Contains("res://Assets/Pal");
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
            string tresFile = Path.Combine(scratchPath, Guid.NewGuid().ToString("N") + ".tres");
            string tresContent =
                "[gd_resource type=\"Resource\" script_class=\"PalAssetPackManifest\" load_steps=2 format=3]\n\n" +
                "[ext_resource type=\"Script\" path=\"res://Scripts/Resources/PalAssetPackManifest.cs\" id=\"1_script\"]\n\n" +
                "[resource]\n" +
                "script = ExtResource(\"1_script\")\n" +
                $"PackKind = \"{packKind}\"\n" +
                $"PrepareSignature = \"{prepareSignature}\"\n";
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            File.WriteAllText(tresFile, tresContent, utf8NoBom);

            var files = new List<(string ResUri, string SourceFile)> { (targetUri, tresFile) };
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
