using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core;
using Pal.Game.Resources;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M11-1 (#357) Game integration tests verifying real PckPacker + ProjectSettings.LoadResourcePack
/// mounting, PalAssetPackManifest .tres FormatVersion=1 validation, ascending pal-patch-*.pck ordering,
/// and headless fail-closed exit (never blocking on OS.Alert).</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("Process")]
public class ExternalAssetPackMountTests
{
    [TestCase(Timeout = 20000)]
    public void Native_import_missing_output_cannot_borrow_a_consumer_file()
    {
        using var fixture = new NativeImportFixture();
        fixture.WriteConsumerStale();
        string package = fixture.Package("missing", null);
        InvalidDataException? failure = null;
        try { GameProjectMount.MountNativeImports(package); }
        catch (InvalidDataException error) { failure = error; }
        AssertThat(failure is not null).IsTrue();
        AssertThat(failure!.Message.Contains("missing from its output", StringComparison.Ordinal)).IsTrue();
        AssertThat(Godot.FileAccess.GetFileAsBytes(fixture.ResourceUri).SequenceEqual(Encoding.UTF8.GetBytes("stale"))).IsTrue();
    }

    [TestCase(Timeout = 20000)]
    public void Native_import_declared_bytes_replace_stale_without_replacing_other_pack_entries()
    {
        using var fixture = new NativeImportFixture();
        fixture.WriteConsumerStale();
        fixture.MountStalePack();
        byte[] canonical = Encoding.UTF8.GetBytes("declared canonical import");
        string package = fixture.Package("canonical", canonical);
        File.WriteAllText(Path.Combine(package, fixture.MarkerName), "unrelated replacement must not mount");
        GameProjectMount.MountNativeImports(package);
        AssertThat(Godot.FileAccess.GetFileAsBytes(fixture.ResourceUri).SequenceEqual(canonical)).IsTrue();
        AssertThat(Encoding.UTF8.GetString(Godot.FileAccess.GetFileAsBytes("res://" + fixture.MarkerName))).IsEqual("keep unrelated");
    }

    [TestCase(false, Timeout = 20000)]
    [TestCase(true, Timeout = 20000)]
    public void Native_import_duplicate_declarations_deduplicate_or_reject_conflicting_bytes(bool conflict)
    {
        using var fixture = new NativeImportFixture();
        byte[] canonical = Encoding.UTF8.GetBytes("canonical");
        string first = fixture.Package("first", canonical);
        string second = fixture.Package("second", conflict ? Encoding.UTF8.GetBytes("conflict") : canonical);
        InvalidDataException? failure = null;
        try { GameProjectMount.MountNativeImports(first, second); }
        catch (InvalidDataException error) { failure = error; }
        if (conflict)
        {
            AssertThat(failure is not null).IsTrue();
            AssertThat(failure!.Message.Contains("Conflicting native import dependency", StringComparison.Ordinal)).IsTrue();
        }
        else
        {
            AssertThat(failure).IsNull();
            AssertThat(Godot.FileAccess.GetFileAsBytes(fixture.ResourceUri).SequenceEqual(canonical)).IsTrue();
        }
    }

    [TestCase("res://.godot/imported/../escape.ctex", Timeout = 20000)]
    [TestCase("/outside/absolute.ctex", Timeout = 20000)]
    public void Native_import_paths_cannot_escape_the_declared_import_directory(string uri)
    {
        using var fixture = new NativeImportFixture();
        string package = fixture.Package("unsafe", null);
        File.WriteAllText(Path.Combine(package, "pixel.png.import"), $"[remap]\npath=\"{uri}\"\n");
        InvalidDataException? failure = null;
        try { GameProjectMount.MountNativeImports(package); }
        catch (InvalidDataException error) { failure = error; }
        AssertThat(failure is not null).IsTrue();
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
        AssertThat(result.Text.Contains("./pal.ps1 assets pack", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 20000)]
    public async Task MissingRequiredAudioPackFailsClosedWithPackNameAndHint()
    {
        using var staging = new SyntheticPackDirectoryFixture();
        staging.WritePack(
            ExternalAssetPackPolicy.AssetsPackFileName,
            formatVersion: 2,
            packKind: ExternalAssetPackPolicy.AssetsPackKind,
            prepareSignature: "sig-test");

        var result = await MainProcessTests.RunMain("--assets-pck-dir", staging.DirectoryPath);
        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text.Contains("pal-audio.pck", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("./pal.ps1 assets pack", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 25000)]
    public async Task ValidRequiredPacksAndOptionalPatchesMountAndStartCleanly()
    {
        using var staging = new SyntheticPackDirectoryFixture();
        staging.WriteValidBasePacks();
        // Optional patch without manifest -> allowed
        staging.WriteDataPackWithoutManifest("pal-patch-01-nomani.pck", "res://Assets/T3Real/Packs/patch01-marker.txt", "p1");
        // Optional patch with valid FormatVersion=2 manifest -> allowed
        staging.WritePack(
            "pal-patch-02-valid.pck",
            formatVersion: 2,
            packKind: ExternalAssetPackPolicy.PatchPackKind,
            prepareSignature: "sig-patch-02");

        using var fixture = new NativeProfileFixture();
        fixture.SavePacked();

        var result = await MainProcessTests.RunMain(
            "--assets-pck-dir", staging.DirectoryPath,
            "--m2-resources", fixture.ResourceRoot,
            "--m2-profile", fixture.Uri);

        AssertThat(result.ExitCode).IsEqual(0);
        AssertThat(result.Text.Contains("PAL_MAP_LOADED:", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("PAL_GAME_READY:Core ready", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("ERROR:", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 20000)]
    public async Task RequiredPackWithUnsupportedFormatVersionFailsClosed()
    {
        using var staging = new SyntheticPackDirectoryFixture();
        staging.WritePack(
            ExternalAssetPackPolicy.AssetsPackFileName,
            formatVersion: 1,
            packKind: ExternalAssetPackPolicy.AssetsPackKind,
            prepareSignature: "sig-v1");
        staging.WritePack(
            ExternalAssetPackPolicy.AudioPackFileName,
            formatVersion: 2,
            packKind: ExternalAssetPackPolicy.AudioPackKind,
            prepareSignature: "sig-audio");

        using var fixture = new NativeProfileFixture();
        fixture.SavePacked();

        var result = await MainProcessTests.RunMain(
            "--assets-pck-dir", staging.DirectoryPath,
            "--m2-resources", fixture.ResourceRoot,
            "--m2-profile", fixture.Uri);

        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text.Contains("pal-assets.pck", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("FormatVersion 1", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("./pal.ps1 assets pack", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 20000)]
    public async Task OptionalPatchPackWithUnsupportedFormatVersionFailsClosed()
    {
        using var staging = new SyntheticPackDirectoryFixture();
        staging.WriteValidBasePacks();
        staging.WritePack(
            "pal-patch-01-badver.pck",
            formatVersion: 99,
            packKind: ExternalAssetPackPolicy.PatchPackKind,
            prepareSignature: "sig-bad");

        using var fixture = new NativeProfileFixture();
        fixture.SavePacked();

        var result = await MainProcessTests.RunMain(
            "--assets-pck-dir", staging.DirectoryPath,
            "--m2-resources", fixture.ResourceRoot,
            "--m2-profile", fixture.Uri);

        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text.Contains("pal-patch-01-badver.pck", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("FormatVersion 99", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("./pal.ps1 assets pack", StringComparison.Ordinal)).IsTrue();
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
            formatVersion: 2,
            packKind: ExternalAssetPackPolicy.AssetsPackKind,
            prepareSignature: "sig-synthetic-e2e",
            extraFiles: new Dictionary<string, string>
            {
                [sceneUri] = "[gd_scene format=3]\n\n[node name=\"SyntheticRoot\" type=\"Node2D\"]\n",
            });
        staging.WritePackWithExtraFiles(
            ExternalAssetPackPolicy.AudioPackFileName,
            formatVersion: 2,
            packKind: ExternalAssetPackPolicy.AudioPackKind,
            prepareSignature: "sig-synthetic-e2e",
            extraFiles: new Dictionary<string, string>
            {
                [audioMarkerUri] = "[gd_resource type=\"Resource\" format=3]\n\n[resource]\n",
            });

        GameProjectMount.EnsureMounted(includeRealAssets: true, externalAssetsPackDir: staging.DirectoryPath);

        AssertThat(GameProjectMount.LastMountUsedLooseRealAssetZip).IsFalse();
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
        AssertThat(assetsManifest!.FormatVersion).IsEqual(ExternalAssetPackPolicy.SupportedFormatVersion);
        AssertThat(audioManifest!.FormatVersion).IsEqual(ExternalAssetPackPolicy.SupportedFormatVersion);
        AssertThat(assetsManifest.PackKind).IsEqual(ExternalAssetPackPolicy.AssetsPackKind);
        AssertThat(audioManifest.PackKind).IsEqual(ExternalAssetPackPolicy.AudioPackKind);

        // Verify PAL_ASSETS_PACK_DIR env var resolution in GameProjectMount
        string? prevEnv = System.Environment.GetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable);
        try
        {
            System.Environment.SetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable, staging.DirectoryPath);
            var envLoc = GameProjectMount.ResolveExternalPackLocation(explicitAssetsPackDir: null);
            AssertThat(envLoc).IsNotNull();
            AssertThat(envLoc!.Source).IsEqual(ExternalAssetPackSource.EnvironmentVariable);
            AssertThat(envLoc.LocationPath).IsEqual(staging.DirectoryPath);
        }
        finally
        {
            System.Environment.SetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable, prevEnv);
        }
    }

    [TestCase(Timeout = 25000)]
    public void GameProjectMount_FailsClosedOnMissingPackOrIncompatibleManifestVersion()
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
            formatVersion: 2,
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

        // 3. Incompatible FormatVersion = 1 via PAL_ASSETS_PACK_DIR env var
        using var badVersion = new SyntheticPackDirectoryFixture();
        badVersion.WritePack(
            ExternalAssetPackPolicy.AssetsPackFileName,
            formatVersion: 1,
            packKind: ExternalAssetPackPolicy.AssetsPackKind,
            prepareSignature: "sig-v1");
        badVersion.WritePack(
            ExternalAssetPackPolicy.AudioPackFileName,
            formatVersion: 2,
            packKind: ExternalAssetPackPolicy.AudioPackKind,
            prepareSignature: "sig-audio");

        string? prevEnv = System.Environment.GetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable);
        InvalidDataException? badVersionErr = null;
        try
        {
            System.Environment.SetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable, badVersion.DirectoryPath);
            GameProjectMount.EnsureMounted(includeRealAssets: true);
        }
        catch (InvalidDataException ex) { badVersionErr = ex; }
        finally
        {
            System.Environment.SetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable, prevEnv);
        }
        AssertThat(badVersionErr).IsNotNull();
        AssertThat(badVersionErr!.Message.Contains("FormatVersion 1", StringComparison.Ordinal)).IsTrue();
        AssertThat(badVersionErr.Message.Contains("./pal.ps1 assets pack", StringComparison.Ordinal)).IsTrue();
    }

    private sealed class NativeImportFixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "pal-native-import-test-" + Guid.NewGuid().ToString("N"));
        private readonly string fileName = "native-import-" + Guid.NewGuid().ToString("N") + ".ctex";
        private string? consumerFile;
        internal string MarkerName { get; } = "native-import-marker-" + Guid.NewGuid().ToString("N") + ".txt";
        internal string ResourceUri => "res://.godot/imported/" + fileName;

        internal string Package(string name, byte[]? bytes)
        {
            string package = Path.Combine(root, name);
            Directory.CreateDirectory(package);
            File.WriteAllText(Path.Combine(package, "pixel.png.import"), $"[remap]\npath=\"{ResourceUri}\"\n[deps]\ndest_files=[\"{ResourceUri}\"]\n");
            if (bytes is not null)
            {
                string imported = Path.Combine(package, ".godot", "imported");
                Directory.CreateDirectory(imported);
                File.WriteAllBytes(Path.Combine(imported, fileName), bytes);
            }
            return package;
        }

        internal void WriteConsumerStale()
        {
            consumerFile = Path.Combine(GameProjectMount.TestProjectRoot, ".godot", "imported", fileName);
            AssertThat(File.Exists(consumerFile)).IsFalse();
            Directory.CreateDirectory(Path.GetDirectoryName(consumerFile)!);
            File.WriteAllBytes(consumerFile, Encoding.UTF8.GetBytes("stale"));
        }

        internal void MountStalePack()
        {
            string pack = Path.Combine(Path.GetTempPath(), "pal-native-import-stale-" + Guid.NewGuid().ToString("N") + ".zip");
            using (var archive = ZipFile.Open(pack, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(archive.CreateEntry(ResourceUri["res://".Length..]).Open())) writer.Write("stale pack");
                using (var writer = new StreamWriter(archive.CreateEntry(MarkerName).Open())) writer.Write("keep unrelated");
            }
            AssertThat(ProjectSettings.LoadResourcePack(pack, replaceFiles: true)).IsTrue();
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                if (File.Exists(pack)) try { File.Delete(pack); } catch (IOException) { }
            };
        }

        public void Dispose()
        {
            if (consumerFile is not null && File.Exists(consumerFile)) File.Delete(consumerFile);
            string absolute = Path.GetFullPath(root, Path.GetTempPath());
            string expectedParent = Path.GetFullPath(Path.GetTempPath(), GameProjectMount.TestProjectRoot).TrimEnd(Path.DirectorySeparatorChar);
            if (!absolute.StartsWith(expectedParent + Path.DirectorySeparatorChar + "pal-native-import-test-", StringComparison.Ordinal))
                throw new InvalidOperationException("Synthetic native import cleanup escaped its owned directory.");
            if (Directory.Exists(absolute)) Directory.Delete(absolute, recursive: true);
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

        public void WriteValidBasePacks()
        {
            WritePack(
                ExternalAssetPackPolicy.AssetsPackFileName,
                formatVersion: 2,
                packKind: ExternalAssetPackPolicy.AssetsPackKind,
                prepareSignature: "sig-assets");
            WritePack(
                ExternalAssetPackPolicy.AudioPackFileName,
                formatVersion: 2,
                packKind: ExternalAssetPackPolicy.AudioPackKind,
                prepareSignature: "sig-audio");
        }

        public void WritePack(
            string packFileName,
            int formatVersion,
            string packKind,
            string prepareSignature,
            string? manifestResUri = null)
        {
            WritePackWithExtraFiles(packFileName, formatVersion, packKind, prepareSignature, extraFiles: null, manifestResUri: manifestResUri);
        }

        public void WritePackWithExtraFiles(
            string packFileName,
            int formatVersion,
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
                $"FormatVersion = {formatVersion}\n" +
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
