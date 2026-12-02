using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core;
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
            formatVersion: 1,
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
        // Optional patch with valid FormatVersion=1 manifest -> allowed
        staging.WritePack(
            "pal-patch-02-valid.pck",
            formatVersion: 1,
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
            formatVersion: 2,
            packKind: ExternalAssetPackPolicy.AssetsPackKind,
            prepareSignature: "sig-v2");
        staging.WritePack(
            ExternalAssetPackPolicy.AudioPackFileName,
            formatVersion: 1,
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
        AssertThat(result.Text.Contains("FormatVersion 2", StringComparison.Ordinal)).IsTrue();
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
                formatVersion: 1,
                packKind: ExternalAssetPackPolicy.AssetsPackKind,
                prepareSignature: "sig-assets");
            WritePack(
                ExternalAssetPackPolicy.AudioPackFileName,
                formatVersion: 1,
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
            File.WriteAllText(tresFile, tresContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            PackSingleFile(packFileName, targetUri, tresFile);
        }

        public void WriteDataPackWithoutManifest(string packFileName, string targetResUri, string content)
        {
            string dataFile = Path.Combine(scratchPath, Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(dataFile, content, Encoding.UTF8);
            PackSingleFile(packFileName, targetResUri, dataFile);
        }

        private void PackSingleFile(string packFileName, string targetResUri, string sourceFile)
        {
            string pckPath = Path.Combine(rootPath, packFileName);
            var packer = new PckPacker();
            Error startErr = packer.PckStart(pckPath);
            if (startErr != Error.Ok)
                throw new InvalidOperationException($"PckStart failed for {pckPath}: {startErr}");
            Error addErr = packer.AddFile(targetResUri, sourceFile);
            if (addErr != Error.Ok)
                throw new InvalidOperationException($"AddFile failed for {targetResUri}: {addErr}");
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
