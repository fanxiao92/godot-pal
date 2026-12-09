using System.Text;
using Xunit;

namespace Pal.Prepare.Tests;

/// <summary>M11-3 (#359) synthetic fixture tests for <c>scripts/Pack-ExternalAssets.ps1</c>
/// and <c>res://Editor/PackExternalAssets.tscn</c>: verifies domain split (<c>pal-assets.pck</c> /
/// <c>pal-audio.pck</c>), native <c>.tres</c> manifest embedding, <c>*.png.import</c> <c>dest_files</c>
/// <c>.ctex</c> bundling, metadata exclusion (<c>.gdignore</c>/<c>.stamps</c>/<c>cache-manifest.json</c>),
/// and fail-closed behavior on missing <c>.ctex</c>. Zero real copyrighted assets used.</summary>
public sealed class ExternalAssetPackTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pal-pack-test-" + Guid.NewGuid().ToString("N"));
    private readonly string repo;
    private string SourceDir => Path.Combine(root, "t3-source");
    private string ImportedDir => Path.Combine(root, "imported");
    private string OutDir => Path.Combine(root, "out");
    private string Project => Path.Combine(repo, "src", "Pal.Game");
    private static string Godot => Environment.GetEnvironmentVariable("PAL_TEST_GODOT")
        ?? throw new InvalidOperationException("Set PAL_TEST_GODOT.");

    public ExternalAssetPackTests()
    {
        repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "GodotPal.sln")))
            repo = Directory.GetParent(repo)!.FullName;
        Directory.CreateDirectory(SourceDir);
        Directory.CreateDirectory(ImportedDir);
        Directory.CreateDirectory(OutDir);
    }

    [Fact]
    public async Task Pack_all_creates_domain_pcks_with_manifests_ctex_and_excludes_metadata()
    {
        WriteSyntheticT3Fixture(includeCtex: true);
        const string signature = "raw:sha256-0123456789abcdef + prepare:v3-full";

        var result = await RunPackScript("-Only", "all", "-PrepareSignature", signature);
        Assert.True(result.ExitCode == 0, result.Text);
        Assert.Contains("PAL_PACK_EXTERNAL_ASSETS:only=all;packs=2;", result.Text);

        string assetsPck = Path.Combine(OutDir, "pal-assets.pck");
        string audioPck = Path.Combine(OutDir, "pal-audio.pck");
        Assert.True(File.Exists(assetsPck), "pal-assets.pck must be created");
        Assert.True(File.Exists(audioPck), "pal-audio.pck must be created");
        Assert.Empty(Directory.GetFiles(OutDir, "*.tmp.*.pck"));

        string[] assetsEntries = ReadGdpcEntries(assetsPck);
        Assert.Contains("res://Assets/T3Real/Packs/pal-assets.manifest.tres", assetsEntries);
        Assert.Contains("res://Assets/T3Real/World/WorldManifest.tres", assetsEntries);
        Assert.Contains("res://Assets/T3Real/World/Tiles.png", assetsEntries);
        Assert.Contains("res://Assets/T3Real/World/Tiles.png.import", assetsEntries);
        Assert.Contains("res://Assets/T3Real/Dialogue/Font.tres", assetsEntries);
        Assert.Contains("res://.godot/imported/Tiles.png-deadbeef01.ctex", assetsEntries);

        Assert.DoesNotContain(assetsEntries, e => e.Contains("/Audio/", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(assetsEntries, e => e.EndsWith(".gdignore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(assetsEntries, e => e.Contains(".stamps", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(assetsEntries, e => e.EndsWith("cache-manifest.json", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(assetsEntries, e => e.Contains("stale.manifest.tres", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(assetsEntries, e => e.Contains("Unreferenced.png-999999.ctex", StringComparison.OrdinalIgnoreCase));

        string[] audioEntries = ReadGdpcEntries(audioPck);
        Assert.Contains("res://Assets/T3Real/Packs/pal-audio.manifest.tres", audioEntries);
        Assert.Contains("res://Assets/T3Real/Audio/PalAudioManifest.tres", audioEntries);
        Assert.Contains("res://Assets/T3Real/Audio/Bgm/bgm_0001.res", audioEntries);

        Assert.DoesNotContain(audioEntries, e => e.Contains("/World/", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(audioEntries, e => e.Contains("/Dialogue/", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(audioEntries, e => e.EndsWith(".gdignore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(audioEntries, e => e.Contains(".stamps", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(audioEntries, e => e.EndsWith("cache-manifest.json", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(audioEntries, e => e.Contains(".ctex", StringComparison.OrdinalIgnoreCase));

        // Verify both packs mount cleanly in headless Godot and their native .tres manifests deserialize as PalAssetPackManifest.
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
	var a_res := ResourceLoader.load("res://Assets/T3Real/Packs/pal-assets.manifest.tres", "", ResourceLoader.CACHE_MODE_IGNORE_DEEP)
	var u_res := ResourceLoader.load("res://Assets/T3Real/Packs/pal-audio.manifest.tres", "", ResourceLoader.CACHE_MODE_IGNORE_DEEP)
	if a_res == null or u_res == null:
		printerr("failed to load manifest resources")
		quit(1)
		return
	if a_res.get("FormatVersion") != 2 or a_res.get("PackKind") != "assets" or a_res.get("PrepareSignature") != expected_sig:
		printerr("assets manifest mismatch")
		quit(1)
		return
	if u_res.get("FormatVersion") != 2 or u_res.get("PackKind") != "audio" or u_res.get("PrepareSignature") != expected_sig:
		printerr("audio manifest mismatch")
		quit(1)
		return
	if not FileAccess.file_exists("res://.godot/imported/Tiles.png-deadbeef01.ctex"):
		printerr("ctex missing in mounted VFS")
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

    [Fact]
    public async Task Pack_only_assets_and_only_audio_emit_single_domain_pack()
    {
        WriteSyntheticT3Fixture(includeCtex: true);

        string assetsOnlyDir = Path.Combine(root, "out-assets");
        var assetsRes = await RunPackScript("-OutDir", assetsOnlyDir, "-Only", "assets", "-PrepareSignature", "sig-a");
        Assert.True(assetsRes.ExitCode == 0, assetsRes.Text);
        Assert.True(File.Exists(Path.Combine(assetsOnlyDir, "pal-assets.pck")));
        Assert.False(File.Exists(Path.Combine(assetsOnlyDir, "pal-audio.pck")));

        string audioOnlyDir = Path.Combine(root, "out-audio");
        var audioRes = await RunPackScript("-OutDir", audioOnlyDir, "-Only", "audio", "-PrepareSignature", "sig-u");
        Assert.True(audioRes.ExitCode == 0, audioRes.Text);
        Assert.False(File.Exists(Path.Combine(audioOnlyDir, "pal-assets.pck")));
        Assert.True(File.Exists(Path.Combine(audioOnlyDir, "pal-audio.pck")));
    }

    [Fact]
    public async Task Pack_fails_closed_when_referenced_ctex_is_missing()
    {
        WriteSyntheticT3Fixture(includeCtex: false);

        var result = await RunPackScript("-Only", "assets", "-PrepareSignature", "sig-missing-ctex");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Tiles.png-deadbeef01.ctex", result.Text);
        Assert.False(File.Exists(Path.Combine(OutDir, "pal-assets.pck")));
        Assert.Empty(Directory.GetFiles(OutDir, "*.tmp.*.pck"));
    }

    [Fact]
    public async Task Pack_includes_story_packages_and_resolves_subdomain_local_ctex_without_packing_dot_godot()
    {
        WriteSyntheticT3Fixture(includeCtex: true);
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        // Add legacy/authored story packages and a Scene4 subdomain with a subdomain-local .godot/imported .ctex
        // (and deliberately omit Scene4's .ctex from ImportedDir to simulate cross-worktree packing).
        foreach (string relPath in new[]
        {
            Path.Combine("AuthoredStatic", "Scenes", "Scene.tscn"),
            Path.Combine("DynamicStatic", "Exploration.tres"),
            Path.Combine("BattleStory", "Story", "Story.tres"),
            Path.Combine("BattleStory", "Story", "Visual.tres"),
            Path.Combine("LostReloadStory", "Story", "Story.tres"),
            Path.Combine("DynamicStory", "Story", "Story.tres"),
            Path.Combine("Events", "index.json"),
            Path.Combine("Scene4", "Exploration.tres"),
            Path.Combine("Scene4", "NpcInteraction.tres"),
            Path.Combine("Scene4", "Scenes", "Scene.tscn"),
        })
        {
            string full = Path.Combine(SourceDir, relPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            string body = relPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? "{\"files\":[]}\n"
                : relPath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)
                    ? "[gd_scene format=3]\n[node name=\"Root\" type=\"Node\"]\n"
                    : "[gd_resource type=\"Resource\" format=3]\n[resource]\n";
            File.WriteAllText(full, body, utf8);
        }

        Directory.CreateDirectory(Path.Combine(SourceDir, "Scene4", "Maps"));
        Directory.CreateDirectory(Path.Combine(SourceDir, "Scene4", ".godot", "imported"));
        File.WriteAllBytes(Path.Combine(SourceDir, "Scene4", "Maps", "Preview.png"), [0x89, 0x50, 0x4E, 0x47]);
        File.WriteAllText(
            Path.Combine(SourceDir, "Scene4", "Maps", "Preview.png.import"),
            "[remap]\nimporter=\"texture\"\n\n[deps]\nsource_file=\"res://Assets/T3Real/Scene4/Maps/Preview.png\"\ndest_files=[\"res://.godot/imported/Preview.png-cafebabe02.ctex\"]\n",
            utf8);
        File.WriteAllBytes(Path.Combine(SourceDir, "Scene4", ".godot", "imported", "Preview.png-cafebabe02.ctex"), [0x47, 0x53, 0x54, 0x32]);

        const string signature = "raw:sha256-0123456789abcdef + prepare:v4-full";
        var result = await RunPackScript("-Only", "assets", "-PrepareSignature", signature);
        Assert.True(result.ExitCode == 0, result.Text);

        string assetsPck = Path.Combine(OutDir, "pal-assets.pck");
        Assert.True(File.Exists(assetsPck));
        string[] entries = ReadGdpcEntries(assetsPck);
        Assert.Contains("res://Assets/T3Real/BattleStory/Story/Story.tres", entries);
        Assert.Contains("res://Assets/T3Real/BattleStory/Story/Visual.tres", entries);
        Assert.Contains("res://Assets/T3Real/LostReloadStory/Story/Story.tres", entries);
        Assert.Contains("res://Assets/T3Real/DynamicStory/Story/Story.tres", entries);
        Assert.Contains("res://Assets/T3Real/AuthoredStatic/Scenes/Scene.tscn", entries);
        Assert.Contains("res://Assets/T3Real/DynamicStatic/Exploration.tres", entries);
        Assert.Contains("res://Assets/T3Real/Scene4/Scenes/Scene.tscn", entries);
        Assert.Contains("res://Assets/T3Real/Scene4/NpcInteraction.tres", entries);
        Assert.Contains("res://Assets/T3Real/Events/index.json", entries);
        Assert.Contains("res://.godot/imported/Preview.png-cafebabe02.ctex", entries);
        Assert.DoesNotContain(entries, e => e.Contains("Assets/T3Real/Scene4/.godot/", StringComparison.OrdinalIgnoreCase));
    }

    private void WriteSyntheticT3Fixture(bool includeCtex)
    {
        Directory.CreateDirectory(Path.Combine(SourceDir, "World"));
        Directory.CreateDirectory(Path.Combine(SourceDir, "Dialogue"));
        Directory.CreateDirectory(Path.Combine(SourceDir, "Audio", "Bgm"));
        Directory.CreateDirectory(Path.Combine(SourceDir, ".stamps"));
        Directory.CreateDirectory(Path.Combine(SourceDir, "Packs"));

        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        File.WriteAllText(Path.Combine(SourceDir, "World", "WorldManifest.tres"), "[gd_resource type=\"Resource\" format=3]\n[resource]\n", utf8);
        File.WriteAllBytes(Path.Combine(SourceDir, "World", "Tiles.png"), [0x89, 0x50, 0x4E, 0x47]);
        File.WriteAllText(
            Path.Combine(SourceDir, "World", "Tiles.png.import"),
            "[remap]\nimporter=\"texture\"\n\n[deps]\nsource_file=\"res://Assets/T3Real/World/Tiles.png\"\ndest_files=[\"res://.godot/imported/Tiles.png-deadbeef01.ctex\"]\n",
            utf8);
        File.WriteAllText(Path.Combine(SourceDir, "Dialogue", "Font.tres"), "[gd_resource type=\"Resource\" format=3]\n[resource]\n", utf8);
        File.WriteAllText(Path.Combine(SourceDir, "Audio", "PalAudioManifest.tres"), "[gd_resource type=\"Resource\" format=3]\n[resource]\n", utf8);
        File.WriteAllBytes(Path.Combine(SourceDir, "Audio", "Bgm", "bgm_0001.res"), [0x52, 0x53, 0x52, 0x43]);

        // Preparation-only metadata that MUST be skipped.
        File.WriteAllText(Path.Combine(SourceDir, ".gdignore"), string.Empty, utf8);
        File.WriteAllText(Path.Combine(SourceDir, "Audio", ".gdignore"), string.Empty, utf8);
        File.WriteAllText(Path.Combine(SourceDir, ".stamps", "world.json"), "{\"hash\":\"abc\"}\n", utf8);
        File.WriteAllText(Path.Combine(SourceDir, "cache-manifest.json"), "{\"formatVersion\":4}\n", utf8);
        File.WriteAllText(Path.Combine(SourceDir, "Packs", "stale.manifest.tres"), "stale\n", utf8);

        if (includeCtex)
            File.WriteAllBytes(Path.Combine(ImportedDir, "Tiles.png-deadbeef01.ctex"), [0x47, 0x53, 0x54, 0x32]);
        File.WriteAllBytes(Path.Combine(ImportedDir, "Unreferenced.png-999999.ctex"), [0x00, 0x01, 0x02, 0x03]);
    }

    private Task<PrepareProcessRunner.Result> RunPackScript(params string[] extraArgs)
    {
        var args = new List<string>
        {
            "-NoProfile", "-NonInteractive", "-File",
            Path.Combine(repo, "scripts", "Pack-ExternalAssets.ps1"),
            "-SourceDir", SourceDir,
            "-ImportedDir", ImportedDir,
            "-GodotPath", Godot,
        };
        if (!extraArgs.Contains("-OutDir", StringComparer.OrdinalIgnoreCase))
        {
            args.Add("-OutDir");
            args.Add(OutDir);
        }
        args.AddRange(extraArgs);

        return PrepareProcessRunner.RunWithEnv(
            "pwsh",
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

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }
}
