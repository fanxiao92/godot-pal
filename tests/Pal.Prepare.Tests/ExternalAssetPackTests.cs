using System.Text;
using Pal.Extract.Tests;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Prepare.Tests;

/// <summary>Synthetic fixture tests for <c>Pal.Build assets pack</c>
/// and <c>res://Editor/PackExternalAssets.tscn</c>: verifies canonical <c>res://Assets/...</c>
/// domain split (<c>pal-assets.pck</c> / <c>pal-audio.pck</c>), versionless native <c>.res</c>
/// manifest embedding, metadata exclusion (<c>.gdignore</c>/<c>.stamps</c>/<c>cache-manifest.json</c>),
/// and fail-closed rejection of <c>*.import</c> residue and non-allowlisted directories.
/// Zero real copyrighted assets used.</summary>
[Collection("SharedGameProject")]
public sealed class ExternalAssetPackTests : IDisposable
{
    private readonly OwnedFixtureDirectory fixture = new();
    private string root => fixture.Root;
    private string repo => fixture.RepositoryRoot;
    private string SourceDir => Path.Combine(root, "pal-staging");
    private string OutDir => Path.Combine(root, "out");
    private string Project => Path.Combine(repo, "src", "Pal.Game");
    private static string Godot => Environment.GetEnvironmentVariable("PAL_TEST_GODOT")
        ?? throw new InvalidOperationException("Set PAL_TEST_GODOT.");

    public ExternalAssetPackTests()
    {
        try
        {
            Directory.CreateDirectory(SourceDir);
            Directory.CreateDirectory(OutDir);
        }
        catch
        {
            fixture.Dispose();
            throw;
        }
    }

    [Fact]
    public async Task Pack_all_creates_canonical_pal_domain_pcks_with_versionless_manifests_and_excludes_metadata()
    {
        WriteSyntheticStagingFixture();
        const string signature = "raw:sha256-0123456789abcdef";

        var result = await RunPackScript("--only", "all", "--prepare-signature", signature);
        Assert.True(result.ExitCode == 0, result.Text);
        Assert.Contains("PAL_PACK_EXTERNAL_ASSETS:only=all;packs=2;", result.Text);

        string assetsPck = Path.Combine(OutDir, "pal-assets.pck");
        string audioPck = Path.Combine(OutDir, "pal-audio.pck");
        Assert.True(File.Exists(assetsPck), "pal-assets.pck must be created");
        Assert.True(File.Exists(audioPck), "pal-audio.pck must be created");
        Assert.Empty(Directory.GetFiles(OutDir, "*.tmp.*.pck"));

        string[] assetsEntries = ReadGdpcEntries(assetsPck);
        Assert.Contains("res://Assets/Packs/pal-assets.manifest.res", assetsEntries);
        Assert.Contains("res://Assets/World/WorldManifest.res", assetsEntries);
        Assert.Contains("res://Assets/Dialogue/Dialogue/Font.res", assetsEntries);

        Assert.DoesNotContain(assetsEntries, e => e.Contains("/Audio/", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(assetsEntries, e => e.EndsWith(".gdignore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(assetsEntries, e => e.Contains(".stamps", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(assetsEntries, e => e.EndsWith("cache-manifest.json", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(assetsEntries, e => e.Contains("stale.manifest.tres", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(assetsEntries, e => e.Contains(".ctex", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(assetsEntries, e => e.Contains(".import", StringComparison.OrdinalIgnoreCase));

        string[] audioEntries = ReadGdpcEntries(audioPck);
        Assert.Contains("res://Assets/Packs/pal-audio.manifest.res", audioEntries);
        Assert.Contains("res://Assets/Audio/PalAudioManifest.res", audioEntries);
        Assert.Contains("res://Assets/Audio/Bgm/bgm_0001.res", audioEntries);

        Assert.DoesNotContain(audioEntries, e => e.Contains("/World/", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(audioEntries, e => e.Contains("/Dialogue/", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(audioEntries, e => e.EndsWith(".gdignore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(audioEntries, e => e.Contains(".stamps", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(audioEntries, e => e.EndsWith("cache-manifest.json", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(audioEntries, e => e.Contains(".ctex", StringComparison.OrdinalIgnoreCase));

        AssertManifest(assetsPck, "assets", signature);
        AssertManifest(audioPck, "audio", signature);

        // Verify both packs mount cleanly in headless Godot and their native .res manifests deserialize as PalAssetPackManifest.
        string verifyScript = Path.Combine(root, "verify_packs.gd");
        File.WriteAllText(verifyScript, """
extends SceneTree

func _init() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() != 3:
		printerr("expected 3 args")
		quit(1)
		return
	var assets_pck := args[0]
	var audio_pck := args[1]
	var expected_sig := args[2]
	if not ProjectSettings.load_resource_pack(assets_pck, true):
		printerr("failed to load assets pck")
		quit(1)
		return
	if not ProjectSettings.load_resource_pack(audio_pck, true):
		printerr("failed to load audio pck")
		quit(1)
		return
	var a_res := ResourceLoader.load("res://Assets/Packs/pal-assets.manifest.res", "", ResourceLoader.CACHE_MODE_IGNORE_DEEP)
	var u_res := ResourceLoader.load("res://Assets/Packs/pal-audio.manifest.res", "", ResourceLoader.CACHE_MODE_IGNORE_DEEP)
	if a_res == null or u_res == null:
		printerr("failed to load manifest resources")
		quit(1)
		return
	if a_res.get("PackKind") != "assets" or a_res.get("PrepareSignature") != expected_sig:
		printerr("assets manifest mismatch")
		quit(1)
		return
	if u_res.get("PackKind") != "audio" or u_res.get("PrepareSignature") != expected_sig:
		printerr("audio manifest mismatch")
		quit(1)
		return
	print("PAL_PACK_MOUNT_VERIFIED")
	quit(0)
""", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var mountCheck = await PrepareProcessRunner.Run(
            Godot,
            "--headless", "--audio-driver", "Dummy",
            "--path", Project,
            "--script", verifyScript,
            "--", assetsPck, audioPck, signature);
        Assert.True(mountCheck.ExitCode == 0, mountCheck.Text);
        Assert.Contains("PAL_PACK_MOUNT_VERIFIED", mountCheck.Text);
        Assert.DoesNotMatch(@"(?im)^\s*(ERROR:|SCRIPT ERROR:|Unhandled exception)", mountCheck.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditorPackRejectsLinkedSourceBeforeEnumeration(bool ancestor)
    {
        string child = Directory.CreateDirectory(Path.Combine(SourceDir, "child")).FullName;
        // A forbidden root entry proves enumeration and stops the old packer before it writes.
        File.WriteAllText(Path.Combine(ancestor ? child : SourceDir, "enumerated.txt"), "sentinel");
        string link = Path.Combine(root, "private-link");
        string output = Path.Combine(root, "not-created");
        await PrepareProcessRunner.CreateDirectoryLink(link, SourceDir);
        try
        {
            var result = await PrepareProcessRunner.Run(Godot, "--headless", "--audio-driver", "Dummy", "--path", Project,
                "res://Editor/PackExternalAssets.tscn", "--", "--source-dir", ancestor ? Path.Combine(link, "child") : link,
                "--out-dir", output, "--only", "assets", "--prepare-signature", "synthetic");
            Assert.Equal(1, result.ExitCode);
            Assert.False(Directory.Exists(output));
            Assert.False(result.Text.Contains("Forbidden non-domain file found at staging root: 'enumerated.txt'", StringComparison.Ordinal),
                "Editor pack enumerated linked source");
            Assert.Contains("External asset pack failed: Source directory links are not supported.", result.Text);
            Assert.DoesNotContain("private-link", result.Text);
            Assert.DoesNotContain(SourceDir, result.Text);
        }
        finally
        {
            try
            {
                if (new DirectoryInfo(link).LinkTarget != SourceDir) throw new IOException();
                PrepareProcessRunner.DeleteDirectoryLink(link);
            }
            catch (Exception ex) { throw new AggregateException("Failed to remove fixture directory link.", ex); }
        }
    }

    [Fact]
    public async Task Pack_only_assets_and_only_audio_emit_single_domain_pack()
    {
        WriteSyntheticStagingFixture();

        string assetsOnlyDir = Path.Combine(root, "out-assets");
        var assetsRes = await RunPackScript("--out-dir", assetsOnlyDir, "--only", "assets", "--prepare-signature", "sig-a");
        Assert.True(assetsRes.ExitCode == 0, assetsRes.Text);
        Assert.True(File.Exists(Path.Combine(assetsOnlyDir, "pal-assets.pck")));
        Assert.False(File.Exists(Path.Combine(assetsOnlyDir, "pal-audio.pck")));

        string audioOnlyDir = Path.Combine(root, "out-audio");
        var audioRes = await RunPackScript("--out-dir", audioOnlyDir, "--only", "audio", "--prepare-signature", "sig-u");
        Assert.True(audioRes.ExitCode == 0, audioRes.Text);
        Assert.False(File.Exists(Path.Combine(audioOnlyDir, "pal-assets.pck")));
        foreach (var (directory, pack, relative) in new[]
        {
            (assetsOnlyDir, "pal-assets.pck", "World/WorldManifest.res"),
            (assetsOnlyDir, "pal-assets.pck", "Dialogue/Dialogue/Font.res"),
            (audioOnlyDir, "pal-audio.pck", "Audio/PalAudioManifest.res"),
        })
        {
            using var stream = File.OpenRead(Path.Combine(directory, pack));
            var manifest = Pal.Extract.ShellPackageAuditor.ReadGdpc(stream);
            var entry = Assert.Single(manifest.Entries, item => item.Path == "res://Assets/" + relative);
            Assert.Equal(File.ReadAllBytes(Path.Combine(SourceDir, relative)),
                Pal.Extract.ShellPackageAuditor.ReadGdpcEntryBytes(stream, manifest, entry));
        }
        Assert.True(File.Exists(Path.Combine(audioOnlyDir, "pal-audio.pck")));
        AssertManifest(Path.Combine(assetsOnlyDir, "pal-assets.pck"), "assets", "sig-a");
        AssertManifest(Path.Combine(audioOnlyDir, "pal-audio.pck"), "audio", "sig-u");
    }

    private static void AssertManifest(string pack, string kind, string signature)
    {
        using var stream = File.OpenRead(pack);
        var directory = Pal.Extract.ShellPackageAuditor.ReadGdpc(stream);
        Assert.DoesNotContain(directory.Entries, e => e.Path.EndsWith(".tres", StringComparison.OrdinalIgnoreCase));
        var entry = Assert.Single(directory.Entries, e => e.Path == $"res://Assets/Packs/pal-{kind}.manifest.res");
        byte[] data = Pal.Extract.ShellPackageAuditor.ReadGdpcEntryBytes(stream, directory, entry);
        Assert.True(data.AsSpan().StartsWith("RSCC"u8));
        var manifest = Pal.Extract.GodotBinaryResourceReader.ReadPackManifest(data);
        Assert.Equal(kind, manifest.PackKind);
        Assert.Equal(signature, manifest.PrepareSignature);
        Assert.Null(manifest.AssetRoot);
        Assert.False(Pal.Extract.GodotBinaryResourceReader.Read(data).MainResource.Properties.ContainsKey("FormatVersion"));
    }

    [Theory]
    [InlineData("all", "World/nested/file.TrEs")]
    [InlineData("assets", "Audio/Packs/unused.tres")]
    [InlineData("audio", "Dialogue/.stamps/unused.TRES")]
    public async Task AnyDomainTextResourceBlocksBothOutputs(string only, string relative)
    {
        WriteSyntheticStagingFixture();
        string file = Path.Combine(SourceDir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "unused");
        string existing = Path.Combine(OutDir, "pal-assets.pck");
        File.WriteAllText(existing, "original");
        var result = await RunPackScript("--only", only, "--prepare-signature", "sig");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains(relative, result.Text);
        Assert.Contains("make assets-pack", result.Text);
        Assert.Equal("original", File.ReadAllText(existing));
        Assert.Equal(existing, Assert.Single(Directory.GetFiles(OutDir)));
    }

    [Fact]
    public async Task PackRespectsPhysicalDirectoryBoundaries()
    {
        WriteSyntheticStagingFixture();
        string sprites = Directory.CreateDirectory(Path.Combine(SourceDir, "FireEffects", "Sprites")).FullName;
        string file = Path.Combine(sprites, @"nested\0.res");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, GodotBinaryFixture.CompressedResource());
        if (OperatingSystem.IsWindows())
        {
            var result = await RunPackScript("--only", "assets", "--prepare-signature", "native");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("res://Assets/FireEffects/Sprites/nested/0.res", ReadGdpcEntries(Path.Combine(OutDir, "pal-assets.pck")));
            return;
        }

        string existing = Path.Combine(OutDir, "pal-assets.pck");
        File.WriteAllText(existing, "original");
        await Reject("all");
        File.Delete(file);
        Directory.CreateDirectory(Path.Combine(sprites, @"nested\child"));
        await Reject("audio"); // Even the unselected domain must pass preflight.

        async Task Reject(string only)
        {
            var result = await RunPackScript("--only", only, "--prepare-signature", "literal");
            Assert.Equal(1, result.ExitCode);
            Assert.Contains("Invalid prepared entry name", result.Text);
            Assert.DoesNotContain("nested", result.Text);
            Assert.Equal("original", File.ReadAllText(existing));
            Assert.Equal(existing, Assert.Single(Directory.GetFiles(OutDir)));
        }
    }

    [Fact]
    public async Task AssetsOnlyRejectsUnselectedFileLinkOrUnprivilegedFileControl()
    {
        WriteSyntheticStagingFixture();
        const string relative = "Audio/unused/deep/link.ReMaP";
        string file = Path.Combine(SourceDir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string target = Path.Combine(root, "absent");
        try { File.CreateSymbolicLink(file, target); }
        catch (Exception ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 1314)
        {
            // No symlink privilege: exercise the regular-file control, not the link case.
            File.WriteAllText(file, "control");
        }
        try
        {
            var result = await RunPackScript("--only", "assets", "--prepare-signature", "sig-link");
            Assert.Equal(1, result.ExitCode);
            Assert.Contains(relative, result.Text);
            Assert.Contains("make assets-pack", result.Text);
            Assert.Empty(Directory.GetFiles(OutDir));
        }
        finally
        {
            try { if (new FileInfo(file).LinkTarget == target) File.Delete(file); }
            catch (Exception ex) { throw new AggregateException("Failed to remove fixture file link.", ex); }
        }
    }

    [Theory]
    [InlineData("all", "Audio/Bgm/bgm_0001.res.remap")]
    [InlineData("assets", "World/WorldManifest.res.remap")]
    [InlineData("audio", "Audio/Bgm/unused.ReMaP")]
    [InlineData("assets", "Audio/Bgm/unused.remap")]
    public async Task DirectPackRejectsRemapBeforeReplacingEitherPack(string only, string relative)
    {
        WriteSyntheticStagingFixture();
        File.WriteAllText(Path.Combine(SourceDir, relative), "[remap]\n\npath=\"res://Assets/Audio/PalAudioManifest.res\"\n");
        string existing = Path.Combine(OutDir, "pal-assets.pck");
        File.WriteAllText(existing, "original");
        var result = await RunPackScript("--only", only, "--prepare-signature", "sig-remap");
        Assert.True(result.ExitCode == 1, $"Direct pack accepted remap: exit={result.ExitCode}");
        Assert.Contains(relative, result.Text);
        Assert.Contains("make assets-pack", result.Text);
        Assert.Equal("original", File.ReadAllText(existing));
        Assert.Equal(existing, Assert.Single(Directory.GetFiles(OutDir)));
    }

    [Fact]
    public async Task Pack_fails_closed_when_dot_import_residue_is_present()
    {
        WriteSyntheticStagingFixture();
        File.WriteAllText(
            Path.Combine(SourceDir, "World", "Tiles.png.import"),
            "[remap]\nimporter=\"texture\"\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var result = await RunPackScript("--only", "assets", "--prepare-signature", "sig-import-residue");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains(".import", result.Text);
        Assert.False(File.Exists(Path.Combine(OutDir, "pal-assets.pck")));
        Assert.Empty(Directory.GetFiles(OutDir, "*.tmp.*.pck"));
    }

    [Fact]
    public async Task Pack_fails_closed_when_non_allowlisted_domain_directory_is_present()
    {
        WriteSyntheticStagingFixture();
        string rogueDir = Path.Combine(SourceDir, "BattleStory", "Story");
        Directory.CreateDirectory(rogueDir);
        File.WriteAllText(
            Path.Combine(rogueDir, "Story.tres"),
            "[gd_resource type=\"Resource\" format=3]\n[resource]\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var result = await RunPackScript("--only", "assets", "--prepare-signature", "sig-rogue-dir");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("BattleStory", result.Text);
        Assert.False(File.Exists(Path.Combine(OutDir, "pal-assets.pck")));
        Assert.Empty(Directory.GetFiles(OutDir, "*.tmp.*.pck"));
    }

    private void WriteSyntheticStagingFixture()
    {
        Directory.CreateDirectory(Path.Combine(SourceDir, "World"));
        Directory.CreateDirectory(Path.Combine(SourceDir, "Dialogue", "Dialogue"));
        Directory.CreateDirectory(Path.Combine(SourceDir, "Audio", "Bgm"));
        Directory.CreateDirectory(Path.Combine(SourceDir, ".stamps"));
        Directory.CreateDirectory(Path.Combine(SourceDir, "Packs"));

        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        // These tests exercise path selection and byte preservation, not content preparation.
        static byte[] Marker(string type) => GodotBinaryFixture.WrapRscc(
            GodotBinaryFixture.BuildRsrcBytes("Resource", type, ["script"], [GodotBinaryFixture.Script(type)],
                [("", "Resource", [("script", GodotBinaryFixture.VariantObject(3, 0))])], includeRsrcMagic: false), 2, 4096);
        File.WriteAllBytes(Path.Combine(SourceDir, "World", "WorldManifest.res"), Marker("PalWorldManifest"));
        File.WriteAllBytes(Path.Combine(SourceDir, "Dialogue", "Dialogue", "Font.res"), Marker("PalDialogueFont"));
        File.WriteAllBytes(Path.Combine(SourceDir, "Audio", "PalAudioManifest.res"), Marker("PalAudioManifest"));
        File.WriteAllBytes(Path.Combine(SourceDir, "Audio", "Bgm", "bgm_0001.res"), Marker("PalRixTrack"));

        // Preparation-only metadata that MUST be skipped.
        File.WriteAllText(Path.Combine(SourceDir, ".gdignore"), string.Empty, utf8);
        File.WriteAllText(Path.Combine(SourceDir, "Audio", ".gdignore"), string.Empty, utf8);
        File.WriteAllText(Path.Combine(SourceDir, ".stamps", "world.json"), "{\"hash\":\"abc\"}\n", utf8);
        File.WriteAllText(Path.Combine(SourceDir, "cache-manifest.json"), "{\"rawHash\":\"abc\"}\n", utf8);
        File.WriteAllText(Path.Combine(SourceDir, "Packs", "stale.manifest.tres"), "stale\n", utf8);
    }

    private Task<PrepareProcessRunner.Result> RunPackScript(params string[] extraArgs)
    {
        var args = new List<string>
        {
            "assets", "pack",
            "--repo-root", repo,
            "--out", Path.Combine(root, "run"),
            "--input-dir", SourceDir,
            "--godot-path", Godot,
        };
        if (!extraArgs.Contains("--out-dir", StringComparer.OrdinalIgnoreCase))
        {
            args.Add("--out-dir");
            args.Add(OutDir);
        }
        args.AddRange(extraArgs);

        return PrepareProcessRunner.RunPalCliWithEnv(
            new Dictionary<string, string> { ["PAL_PACK_SKIP_BUILD"] = "1" },
            args.ToArray());
    }

    private static string[] ReadGdpcEntries(string pckPath)
    {
        using var fs = File.OpenRead(pckPath);
        using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: false);

        string magic = Encoding.ASCII.GetString(br.ReadBytes(4));
        Assert.Equal("GDPC", magic);

        uint formatVersion = br.ReadUInt32();
        Assert.True(formatVersion is 2 or 3 or 4, $"Unsupported GDPC format version {formatVersion}");
        _ = br.ReadUInt32(); // major
        _ = br.ReadUInt32(); // minor
        _ = br.ReadUInt32(); // patch
        uint packFlags = br.ReadUInt32();
        Assert.Equal(0u, packFlags & 1u); // directory must not be encrypted
        _ = br.ReadUInt64(); // file_base
        long dirOffset = formatVersion >= 3 ? checked((long)br.ReadUInt64()) : -1;
        fs.Seek(16 * 4, SeekOrigin.Current); // reserved[16]

        if (formatVersion >= 3)
            fs.Seek(dirOffset, SeekOrigin.Begin);

        uint fileCount = br.ReadUInt32();
        var entries = new string[fileCount];
        for (uint i = 0; i < fileCount; i++)
        {
            int pathLen = checked((int)br.ReadUInt32());
            byte[] pathBytes = br.ReadBytes(pathLen);
            string rawPath = Encoding.UTF8.GetString(pathBytes).TrimEnd('\0');
            entries[i] = rawPath.StartsWith("res://", StringComparison.Ordinal) ? rawPath : "res://" + rawPath;
            _ = br.ReadUInt64(); // offset
            _ = br.ReadUInt64(); // size
            _ = br.ReadBytes(16); // md5
            _ = br.ReadUInt32(); // flags
        }

        return entries;
    }

    public void Dispose() => fixture.Dispose();
}
