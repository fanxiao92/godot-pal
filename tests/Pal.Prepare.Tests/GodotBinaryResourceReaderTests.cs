using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using Pal.Core.Logging;
using Pal.Extract;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Prepare.Tests;

/// <summary>
/// Real Godot 4.7.2 integration tests for <see cref="GodotBinaryResourceReader"/>:
/// generates genuine compressed (<c>RSCC</c>) and uncompressed (<c>RSRC</c>) <c>.res</c> files
/// using headless Godot <c>ResourceSaver.save(..., FLAG_COMPRESS)</c> for <c>PalAssetPackManifest</c>,
/// <c>PalDialogueLanguage</c>, and <c>PalCampaignData</c> (including default-0 <c>StoreId</c> and
/// <c>StartMessageId</c>), and verifies both accurate typed extraction and fail-closed rejection
/// of truncated/corrupted payloads. Zero copyrighted assets used.
/// </summary>
public sealed class GodotBinaryResourceReaderTests : IDisposable
{
    private readonly OwnedFixtureDirectory _fixture = new();
    private string Project => Path.Combine(_fixture.RepositoryRoot, "src", "Pal.Game");
    private static string Godot => Environment.GetEnvironmentVariable("PAL_TEST_GODOT")
        ?? throw new InvalidOperationException("Set PAL_TEST_GODOT.");

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void Staging_RejectsSiblingWritesAndExistingOutputWithoutExposingPaths()
    {
        using var sibling = new OwnedFixtureDirectory();
        Assert.Null(typeof(OwnedFixtureDirectory).GetConstructor([typeof(string)]));
        var marker = sibling.WriteText("private-marker", "intact");
        var error = Assert.Throws<AggregateException>(() => _fixture.WriteText(marker, "overwrite"));
        var inner = Assert.IsType<IOException>(Assert.Single(error.InnerExceptions));
        Assert.DoesNotContain("private-marker", error.ToString());
        Assert.DoesNotContain(sibling.Root, error.ToString());
        Assert.DoesNotContain(_fixture.RepositoryRoot, error.Message + inner.Message);
        Assert.Throws<AggregateException>(() => _fixture.CreateDirectory("../" + Path.GetFileName(sibling.Root) + "/child"));
        Assert.Throws<AggregateException>(() => sibling.WriteText("private-marker", "overwrite"));
        Assert.Equal("intact", Encoding.UTF8.GetString(sibling.ReadBytes("private-marker")));
        Assert.False(Path.Exists(Path.Combine(sibling.Root, "child")));
    }

    private string BoundedDiagnostic(string text)
    {
        var redactor = new LogPathRedactor(worktreeRoot: _fixture.RepositoryRoot,
            homeRoot: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            caseInsensitive: OperatingSystem.IsWindows());
        string safe = redactor.RedactText(text);
        return safe.Length <= 2048 ? safe : safe[..2048] + "…";
    }

    [Fact]
    public async Task RealGodotCompressedAndUncompressedRes_AllOfflineSchemas_ParseAccuratelyAndFailClosedOnCorruption()
    {
        string outDir = _fixture.CreateDirectory("out");
        string genScript = _fixture.WriteText("generate_res_samples.gd", """
extends SceneTree

func _init() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() != 1:
		printerr("expected 1 arg: out_dir")
		quit(1)
		return
	var out_dir := args[0]

	var manifest_script = load("res://Scripts/Resources/PalAssetPackManifest.cs")
	var manifest: Resource = manifest_script.new()
	manifest.set("PackKind", "assets")
	manifest.set("PrepareSignature", "raw:sha256-0123456789abcdef-real-godot")

	var err: int = ResourceSaver.save(manifest, out_dir.path_join("manifest_compressed.res"), ResourceSaver.FLAG_COMPRESS)
	if err != OK:
		printerr("failed to save manifest_compressed.res: ", err)
		quit(2)
		return

	err = ResourceSaver.save(manifest, out_dir.path_join("manifest_uncompressed.res"), 0)
	if err != OK:
		printerr("failed to save manifest_uncompressed.res: ", err)
		quit(3)
		return

	var lang_script = load("res://Scripts/Resources/PalDialogueLanguage.cs")
	var range_script = load("res://Scripts/Resources/PalDialogueMessageRange.cs")
	var entry_script = load("res://Scripts/Resources/PalDialogueMessageEntry.cs")

	var r0: Resource = range_script.new()
	r0.set("StartMessageId", 0)
	r0.set("EndMessageId", 3)
	var e0: Resource = entry_script.new()
	e0.set("Kind", 0)
	e0.set("Text", "客栈测试对白")
	r0.get("Entries").append(e0)

	var r1: Resource = range_script.new()
	r1.set("StartMessageId", 100)
	r1.set("EndMessageId", 105)
	var e1: Resource = entry_script.new()
	e1.set("Kind", 0)
	e1.set("Text", "第二段测试文本")
	r1.get("Entries").append(e1)

	var lang: Resource = lang_script.new()
	lang.set("FormatVersion", 1)
	lang.set("Language", "zh-Hans")
	lang.set("SourceIdentity", "synthetic-rscc-test")
	lang.get("Messages").append(r0)
	lang.get("Messages").append(r1)
	var words: Dictionary = lang.get("Words")
	words[1] = "止血草"
	words[42] = "行军丹"

	err = ResourceSaver.save(lang, out_dir.path_join("dialogue_compressed.res"), ResourceSaver.FLAG_COMPRESS)
	if err != OK:
		printerr("failed to save dialogue_compressed.res: ", err)
		quit(4)
		return

	var campaign_script = load("res://Scripts/Resources/PalCampaignData.cs")
	var store_script = load("res://Scripts/Resources/PalCampaignStore.cs")

	var s0: Resource = store_script.new()
	s0.set("StoreId", 0)
	s0.set("Items", PackedInt32Array([10, 20, 30]))

	var s1: Resource = store_script.new()
	s1.set("StoreId", 7)
	s1.set("Items", PackedInt32Array([40, 50]))

	var campaign: Resource = campaign_script.new()
	campaign.set("FormatVersion", 1)
	campaign.set("Profile", "synthetic-test")
	campaign.set("SourceFiles", PackedStringArray(["SSS.MKF", "DATA.MKF"]))
	campaign.set("LevelUpExp", PackedInt32Array([0, 25, 60]))
	campaign.get("Stores").append(s0)
	campaign.get("Stores").append(s1)
	var cwords: Dictionary = campaign.get("WordsZhHans")
	cwords[1] = "止血草"

	err = ResourceSaver.save(campaign, out_dir.path_join("campaign_compressed.res"), ResourceSaver.FLAG_COMPRESS)
	if err != OK:
		printerr("failed to save campaign_compressed.res: ", err)
		quit(5)
		return

	campaign.set("Profile", "faithful-campaign")
	s0.set("Items", PackedInt32Array([0, 10, 20, 30, 40, 50, 60, 65535, 0]))
	s1.set("Items", PackedInt32Array([0, 0, 0, 0, 0, 0, 0, 0, 0]))
	err = ResourceSaver.save(campaign, out_dir.path_join("campaign_faithful.res"), 0)
	if err != OK:
		printerr("failed to save campaign_faithful.res: ", err)
		quit(6)
		return

	print("PAL_RSCC_SAMPLES_GENERATED")
	quit(0)
""");

        _fixture.RequireEmptyDirectory(outDir);
        PrepareProcessRunner.Result genResult;
        try
        {
            genResult = await PrepareProcessRunner.Run(
                Godot,
                "--headless", "--audio-driver", "Dummy",
                "--path", Project,
                "--script", genScript,
                "--", outDir);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException("Godot binary resource sample generation timed out.");
        }
        string diagnostic = $"Godot exit {genResult.ExitCode}: {BoundedDiagnostic(genResult.Text)}";
        Assert.True(genResult.ExitCode == 0, diagnostic);
        Assert.True(genResult.Text.Contains("PAL_RSCC_SAMPLES_GENERATED", StringComparison.Ordinal), diagnostic);
        Assert.False(Regex.IsMatch(genResult.Text, @"(?im)^\s*(ERROR:|SCRIPT ERROR:|Unhandled exception)"), diagnostic);

        // 1. Compressed RSCC PalAssetPackManifest
        byte[] manifestCompressed = _fixture.ReadBytes("out/manifest_compressed.res");
        Assert.Equal("RSCC", Encoding.ASCII.GetString(manifestCompressed, 0, 4));
        GodotPackManifestData parsedManifest = GodotBinaryResourceReader.ReadPackManifest(manifestCompressed);
        Assert.Equal("assets", parsedManifest.PackKind);
        Assert.Equal("raw:sha256-0123456789abcdef-real-godot", parsedManifest.PrepareSignature);
        Assert.Null(parsedManifest.AssetRoot);

        // 2. Uncompressed RSRC PalAssetPackManifest
        byte[] manifestUncompressed = _fixture.ReadBytes("out/manifest_uncompressed.res");
        Assert.Equal("RSRC", Encoding.ASCII.GetString(manifestUncompressed, 0, 4));
        GodotPackManifestData parsedUncompressed = GodotBinaryResourceReader.ReadPackManifest(manifestUncompressed);
        Assert.Equal("assets", parsedUncompressed.PackKind);
        Assert.Equal("raw:sha256-0123456789abcdef-real-godot", parsedUncompressed.PrepareSignature);
        Assert.Null(parsedUncompressed.AssetRoot);

        // 3. Compressed RSCC PalDialogueLanguage (zh-Hans, default-0 StartMessageId, Words dict)
        byte[] dialogueBytes = _fixture.ReadBytes("out/dialogue_compressed.res");
        Assert.Equal("RSCC", Encoding.ASCII.GetString(dialogueBytes, 0, 4));
        GodotDialogueLanguageData dialogue = GodotBinaryResourceReader.ReadDialogueLanguage(dialogueBytes);
        Assert.Equal(1, dialogue.FormatVersion);
        Assert.Equal("zh-Hans", dialogue.Language);
        Assert.Equal(2, dialogue.MessageRanges.Count);
        Assert.Equal(0, dialogue.MessageRanges[0].StartMessageId);
        Assert.Equal(3, dialogue.MessageRanges[0].EndMessageId);
        Assert.Equal(100, dialogue.MessageRanges[1].StartMessageId);
        Assert.Equal(105, dialogue.MessageRanges[1].EndMessageId);
        Assert.Equal("客栈测试对白", Assert.Single(dialogue.MessageRanges[0].Entries).Text);
        Assert.Equal("第二段测试文本", Assert.Single(dialogue.MessageRanges[1].Entries).Text);
        Assert.Equal("止血草", dialogue.Words[1]);
        Assert.Equal("行军丹", dialogue.Words[42]);

        // 4. Compressed RSCC PalCampaignData (default-0 StoreId + non-zero StoreId + Items)
        byte[] campaignBytes = _fixture.ReadBytes("out/campaign_compressed.res");
        Assert.Equal("RSCC", Encoding.ASCII.GetString(campaignBytes, 0, 4));
        IReadOnlyList<GodotCampaignStoreData> stores = GodotBinaryResourceReader.ReadCampaignStores(campaignBytes);
        Assert.Equal(2, stores.Count);
        Assert.Equal(0, stores[0].StoreId);
        Assert.Equal([10, 20, 30], stores[0].Items);
        Assert.Equal(7, stores[1].StoreId);
        Assert.Equal([40, 50], stores[1].Items);

        byte[] faithfulBytes = _fixture.ReadBytes("out/campaign_faithful.res");
        Assert.Equal("RSRC", Encoding.ASCII.GetString(faithfulBytes, 0, 4));
        var faithful = GodotBinaryResourceReader.ReadCampaignStores(faithfulBytes);
        Assert.Equal(2, faithful.Count);
        Assert.Equal(0, faithful[0].StoreId);
        Assert.Equal([0, 10, 20, 30, 40, 50, 60, 65535, 0], faithful[0].Items);
        Assert.Equal(new int[9], faithful[1].Items);

        // 5. Negative fail-closed checks on real Godot-generated compressed samples
        // 5a. Truncated at various points
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(manifestCompressed[..10]));
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(dialogueBytes[..(dialogueBytes.Length / 2)]));
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(campaignBytes[..^4]));

        // 5b. Corrupted compressed payload bytes (inside Zstd block, not just trailer)
        byte[] corruptedPayload = (byte[])dialogueBytes.Clone();
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(dialogueBytes.AsSpan(4)));
        uint blockSize = BinaryPrimitives.ReadUInt32LittleEndian(dialogueBytes.AsSpan(8));
        uint total = BinaryPrimitives.ReadUInt32LittleEndian(dialogueBytes.AsSpan(12));
        int firstFrame = checked(16 + 4 * ((int)(total / blockSize) + 1));
        Assert.Equal(0xFD2FB528u, BinaryPrimitives.ReadUInt32LittleEndian(dialogueBytes.AsSpan(firstFrame)));
        corruptedPayload[firstFrame] = 0;
        var corrupt = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(corruptedPayload));
        Assert.Contains("Zstd", corrupt.Message);
        Assert.Contains("block 0", corrupt.Message);

        // 5c. Corrupted trailer
        byte[] corruptedTrailer = (byte[])dialogueBytes.Clone();
        corruptedTrailer[^1] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(corruptedTrailer));

        // 5d. Corrupted magic
        byte[] badMagic = (byte[])manifestCompressed.Clone();
        badMagic[0] = (byte)'X';
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(badMagic));
    }
}
