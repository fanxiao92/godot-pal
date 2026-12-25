using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Extract.Tests;

public sealed class AuditCampaignClosureCliTests : IDisposable
{
    private readonly OwnedFixtureDirectory fixture = new();
    private string root => fixture.Root;
    private readonly string rawDir;
    private readonly string preparedDir;

    private void WriteScenes(bool referenceMessage)
    {
        byte[] eventObjects = new byte[32];
        WriteWord(eventObjects, 16, 10); // wSpriteNum = 10
        byte[] scenes = new byte[3 * 8]; // 2 scenes + boundary
        WriteWord(scenes, 0, 1);         // scene 1 -> map 1
        WriteWord(scenes, 6, 0);
        WriteWord(scenes, 8, 2);         // scene 2 -> map 2
        WriteWord(scenes, 14, 1);
        WriteWord(scenes, 22, 1);
        byte[] objects = new byte[15 * 14];
        byte[] scripts = new byte[5 * 8];
        WriteWord(scripts, 0, 0x0099);   // changeSceneMap -> map 50
        WriteWord(scripts, 2, 1);
        WriteWord(scripts, 4, 50);
        WriteWord(scripts, 8, 0x0034);   // alchemy -> store 0
        if (referenceMessage)
        {
            WriteWord(scripts, 16, 0xFFFF);  // show dialogue: interior of 10..12, not a word ID
            WriteWord(scripts, 18, 11);
        }
        WriteWord(scripts, 24, 0x0043);  // set music -> BGM 1
        WriteWord(scripts, 26, 1);
        WriteWord(scripts, 32, 0x0047);  // play sound -> SFX 1
        WriteWord(scripts, 34, 1);
        MkfFixture.Write(rawDir, "SSS.MKF", eventObjects, scenes, objects, [0x01, 0x02], scripts);
    }

    public AuditCampaignClosureCliTests()
    {
        rawDir = Path.Combine(root, "secret-private-raw");
        preparedDir = Path.Combine(root, "secret-private-prepared");
        try { WriteFixture(); }
        catch
        {
            fixture.Dispose();
            throw;
        }
    }

    private void WriteFixture()
    {
        Directory.CreateDirectory(rawDir);
        Directory.CreateDirectory(preparedDir);

        // Minimal valid 2-scene SSS.MKF + DATA.MKF + all 15 WIN95 MKFs + m_chs.slf
        WriteScenes(referenceMessage: true);
        MkfFixture.Write(rawDir, "DATA.MKF", BuildMinimalDataChunks());

        // Fixed-structure PAT (9 chunks) and RNG (12 chunks)
        // Day-only PAT 0, intro 1, unreferenced 2 and ending 4 (also prepared by --scenes all).
        MkfFixture.Write(rawDir, "PAT.MKF", Enumerable.Range(0, 9).Select(i =>
            new byte[i switch { 0 => 768, 1 or 2 or 4 => 1536, _ => 0 }]).ToArray());
        MkfFixture.Write(rawDir, "RNG.MKF", Enumerable.Range(0, 12).Select(_ => Array.Empty<byte>()).ToArray());

        // 11 Large index-pool MKFs (include an unreferenced non-empty chunk at FBP #10 for sanitized stat check)
        MkfFixture.Write(rawDir, "MAP.MKF", Enumerable.Range(0, 51).Select(i => i is 1 or 2 or 50 ? new byte[] { 1 } : Array.Empty<byte>()).ToArray());
        MkfFixture.Write(rawDir, "GOP.MKF", Enumerable.Range(0, 51).Select(i => i is 1 or 2 or 50 ? new byte[] { 1 } : Array.Empty<byte>()).ToArray());
        MkfFixture.Write(rawDir, "MGO.MKF", Enumerable.Range(0, 12).Select(i => i is >= 1 and <= 6 or 10 ? new byte[] { 1 } : Array.Empty<byte>()).ToArray());
        MkfFixture.Write(rawDir, "ABC.MKF", [Array.Empty<byte>()]);
        MkfFixture.Write(rawDir, "F.MKF", Enumerable.Range(0, 13).Select(i => i is >= 0 and <= 5 or 12 ? new byte[] { 1 } : Array.Empty<byte>()).ToArray());
        MkfFixture.Write(rawDir, "FIRE.MKF", [Array.Empty<byte>()]);
        MkfFixture.Write(rawDir, "BALL.MKF", [Array.Empty<byte>()]);
        MkfFixture.Write(rawDir, "FBP.MKF", Enumerable.Range(0, 12).Select(i => i is 0 or 10 ? new byte[] { 1, 2 } : Array.Empty<byte>()).ToArray());
        MkfFixture.Write(rawDir, "RGM.MKF", [Array.Empty<byte>()]);
        MkfFixture.Write(rawDir, "MUS.MKF", [Array.Empty<byte>(), new byte[] { 1 }]);
        MkfFixture.Write(rawDir, "SOUNDS.MKF", [Array.Empty<byte>(), new byte[] { 1 }]);

        // Core WIN95 companion file
        WriteText(rawDir, "m_chs.slf", "[BEGIN MESSAGE]\n[END MESSAGE]\n");

        foreach (int m in new[] { 1, 2, 50 })
        {
            Touch(preparedDir, $"World/Maps/Map-{m}.res");
            Touch(preparedDir, $"World/Tiles/Tiles-{m}.res");
        }
        foreach (int scene in new[] { 1, 2 }) Touch(preparedDir, $"World/Scenes/Scene-{scene}.res");
        foreach (int palette in new[] { 1, 4 })
        {
            Touch(preparedDir, $"World/Palettes/Palette-{palette}.res");
            Touch(preparedDir, $"World/Palettes/Palette-{palette}-night.res");
        }
        foreach (int s in new[] { 1, 2, 3, 4, 5, 6, 10 }) Touch(preparedDir, $"World/Sprites/Sprite-{s}.res");
        Touch(preparedDir, "World/WorldManifest.res");
        Touch(preparedDir, "World/GlobalEventObjects.res");
        Touch(preparedDir, "World/EventArchive.res");
        Touch(preparedDir, "Audio/PalAudioManifest.res");
        Touch(preparedDir, "Audio/Bgm/bgm_0001.res");
        Touch(preparedDir, "Audio/Sfx/sfx_0001.res");
        Touch(preparedDir, "Cutscenes/PalCutsceneManifest.res");
        Touch(preparedDir, "World/Palettes/Palette-0.res");
        Touch(preparedDir, "Cutscenes/Fbp/fbp_0000.res");
        for (int f = 0; f < 6; f++) Touch(preparedDir, $"FighterSprites/Sprites/{f}.res");
        Touch(preparedDir, "FireEffects/Sprites/0.res");
        Touch(preparedDir, "EnemySprites/Sprites/0.res");
        Touch(preparedDir, "ItemBitmaps/Sprites/0.res");
        Touch(preparedDir, "UiSprite/Sprites/9.res");
        Touch(preparedDir, "EffectSprite/Sprites/10.res");
        Touch(preparedDir, "Dialogue/Dialogue/Font.res");
        for (int frame = 0; frame < 3; frame++) Touch(preparedDir, $"Dialogue/Dialogue/Prompt-{frame:00}.res");
        Directory.CreateDirectory(Path.Combine(preparedDir, "CampaignData"));
        File.WriteAllBytes(Path.Combine(preparedDir, "CampaignData/PalCampaignData.res"), GodotBinaryFixture.Campaign());
        File.WriteAllBytes(Path.Combine(preparedDir, "Dialogue/Dialogue/Language.zh-Hans.res"), GodotBinaryFixture.Dialogue());
    }

    [Fact]
    public async Task Audit_campaign_closure_exits_0_and_writes_sanitized_v2_json_report_on_clean_closure()
    {
        // Include DOS-exempt files to prove they are recognized as Exempt rather than Unregistered
        MkfFixture.Write(rawDir, "VOC.MKF", [1, 2]);
        WriteText(rawDir, "M.MSG", "exempt");
        WriteText(rawDir, "WORD.DAT", "exempt");
        WriteText(rawDir, "DESC.DAT", "exempt");

        string reportPath = Path.Combine(root, "report.json");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--output", reportPath);

        Assert.True(result.ExitCode == 0, $"stdout={result.Stdout}\nstderr={result.Stderr}");
        Assert.Contains("Campaign Closure Audit (v2): PASS", result.Stdout);
        Assert.True(File.Exists(reportPath));

        string rawJsonText = File.ReadAllText(reportPath);
        JsonObject json = JsonNode.Parse(rawJsonText)!.AsObject();
        Assert.Equal(2, json["formatVersion"]!.GetValue<int>());
        Assert.False(json.ContainsKey("scope"));
        Assert.True(json["passed"]!.GetValue<bool>());
        Assert.Equal(2, json["sceneCount"]!.GetValue<int>());
        Assert.Equal(0, json["totalMissing"]!.GetValue<int>());
        Assert.Equal(0, json["structuralViolationCount"]!.GetValue<int>());

        // All 15 WIN95 MKFs Ok + DOS exemptions recognized
        JsonArray registry = json["archiveRegistry"]!.AsArray();
        Assert.Equal(15, registry.Count(n => n!["kind"]!.GetValue<string>() is "FixedStructureMkf" or "IndexPoolMkf" && n["status"]!.GetValue<string>() == "Ok"));
        Assert.Contains(registry, n => n!["fileName"]!.GetValue<string>() == "voc.mkf" && n["status"]!.GetValue<string>() == "Exempt");
        Assert.Contains(registry, n => n!["fileName"]!.GetValue<string>() == "m.msg" && n["status"]!.GetValue<string>() == "Exempt");

        // All 4 fixed archives checked per chunk
        JsonArray fixedArchives = json["fixedArchives"]!.AsArray();
        Assert.Equal(4, fixedArchives.Count);
        Assert.All(fixedArchives, n => Assert.True(n!["passed"]!.GetValue<bool>()));

        // Unreferenced non-empty chunk counted as sanitized stat without failing
        JsonArray poolStats = json["indexPoolStats"]!.AsArray();
        Assert.Equal(11, poolStats.Count);
        JsonObject fbpStat = poolStats.Single(n => n!["archive"]!.GetValue<string>() == "fbp.mkf")!.AsObject();
        Assert.Equal(1, fbpStat["unreferencedNonEmptyCount"]!.GetValue<int>());

        // Strict sanitization: zero private paths in JSON or stdout
        Assert.DoesNotContain("secret-private-raw", rawJsonText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret-private-prepared", rawJsonText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret-private-raw", result.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret-private-prepared", result.Stdout, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false, "Audio/PalAudioManifest.res")]
    [InlineData(true, "Audio/PalAudioManifest.res")]
    [InlineData(false, "World/WorldManifest.res")]
    [InlineData(true, "Cutscenes/PalCutsceneManifest.res")]
    public async Task LegacyDomainManifestFailsClosureWithAllTracksPresent(bool pack, string manifest)
    {
        string path = Path.Combine(preparedDir, manifest);
        File.Move(path, Path.ChangeExtension(path, ".tres"));
        string location = pack ? PackPrepared().DirectoryPath : preparedDir;
        var available = pack ? CampaignClosureAuditor.CreatePacksAvailability(location)
            : CampaignClosureAuditor.CreatePreparedAvailability(location);
        Assert.True(available.HasAudioBgm(1));
        Assert.True(available.HasAudioSfx(1));
        string output = Path.Combine(root, "mixed.json");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir,
            pack ? "--pck-dir" : "--prepared", location, "--output", output);
        Assert.Equal(1, result.ExitCode);
        string json = File.ReadAllText(output);
        var report = JsonNode.Parse(json)!;
        Assert.False(report["passed"]!.GetValue<bool>());
        Assert.Equal(0, report["totalMissing"]!.GetValue<int>());
        string reason = AssertResourceViolations(report, manifest, pack ? Path.ChangeExtension(manifest, ".tres") : null);
        Assert.Contains("pal-assets.pck", reason);
        Assert.Contains("pal-audio.pck", reason);
        Assert.DoesNotContain(root, json + result.Stdout + result.Stderr);
        Assert.DoesNotContain("secret-private", json + result.Stdout + result.Stderr);
    }

    [Theory]
    [InlineData(false, 0, true)]
    [InlineData(true, 0, false)]
    [InlineData(false, 1, false)]
    [InlineData(false, 1, true)]
    [InlineData(false, 2, false)]
    [InlineData(false, 2, true)]
    [InlineData(true, 1, false)]
    [InlineData(true, 1, true)]
    [InlineData(true, 2, false)]
    [InlineData(true, 2, true)]
    public async Task PromptFramesCountAsOneDataChunk(bool pack, int frame, bool legacy)
    {
        string path = Path.Combine(preparedDir, $"Dialogue/Dialogue/Prompt-{frame:00}.res");
        if (legacy) File.Move(path, Path.ChangeExtension(path, ".tres"));
        else File.Delete(path);
        string output = Path.Combine(root, "prompt.json");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir,
            pack ? "--pck-dir" : "--prepared", pack ? PackPrepared().DirectoryPath : preparedDir, "--output", output);
        Assert.Equal(1, result.ExitCode);
        string json = File.ReadAllText(output);
        var report = JsonNode.Parse(json)!;
        Assert.False(report["passed"]!.GetValue<bool>());
        Assert.Equal(1, report["totalMissing"]!.GetValue<int>());
        var category = Assert.Single(report["categories"]!.AsArray(), c => c!["missing"]!.GetValue<int>() != 0)!;
        Assert.Equal("dialogPromptSprite", category["category"]!.GetValue<string>());
        Assert.Equal(1, category["required"]!.GetValue<int>());
        Assert.Equal(1, category["missing"]!.GetValue<int>());
        Assert.Equal(12, Assert.Single(category["missingIds"]!.AsArray())!.GetValue<int>());
        Assert.Contains($"Dialogue/Dialogue/Prompt-{frame:00}.res", json);
        Assert.Contains($"Dialogue/Dialogue/Prompt-{frame:00}.res", result.Stdout);
        Assert.Equal(2, result.Stdout.Split("make assets-pack").Length);
        Assert.DoesNotContain("secret-private", json + result.Stdout + result.Stderr);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task MissingPromptPathsAreExactAndHintIsUnique(bool pack, bool empty)
    {
        var data = BuildMinimalDataChunks();
        if (empty) data[12] = [];
        MkfFixture.Write(rawDir, "DATA.MKF", data);
        foreach (string name in new[] { "Prompt-01", "Prompt-02", "Font" })
            File.Delete(Path.Combine(preparedDir, $"Dialogue/Dialogue/{name}.res"));
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir,
            pack ? "--pck-dir" : "--prepared", pack ? PackPrepared().DirectoryPath : preparedDir);
        Assert.Equal(1, result.ExitCode);
        var report = JsonNode.Parse(result.Stdout)!;
        var prompt = report["categories"]!.AsArray().Single(c => c!["category"]!.GetValue<string>() == "dialogPromptSprite")!;
        Assert.Equal(empty ? 0 : 1, prompt["required"]!.GetValue<int>());
        Assert.Equal(empty ? 0 : 1, report["totalMissing"]!.GetValue<int>());
        if (empty) Assert.Empty(prompt["missingIds"]!.AsArray());
        else Assert.Equal(12, Assert.Single(prompt["missingIds"]!.AsArray())!.GetValue<int>());
        foreach (string text in new[] { result.Stdout, result.Stderr })
        {
            Assert.True(text.Contains("Dialogue/Dialogue/Prompt-01.res", StringComparison.Ordinal), "Missing exact Prompt-01 path");
            Assert.Contains("Dialogue/Dialogue/Prompt-02.res", text);
            Assert.DoesNotContain("Prompt-00", text);
            Assert.Contains("Dialogue/Dialogue/Font.res", text);
            Assert.Equal(2, text.Split("make assets-pack").Length);
            Assert.DoesNotContain("secret-private", text);
        }
    }

    [Fact]
    public async Task CombinedViolationsAndMissingIdHaveOneRebuildHint()
    {
        foreach (string name in new[] { "World/GlobalEventObjects.res", "World/EventArchive.res", "World/Maps/Map-50.res" })
            File.Delete(Path.Combine(preparedDir, name));
        string output = Path.Combine(root, "combined.json");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--output", output);
        Assert.Equal(1, result.ExitCode);
        string json = File.ReadAllText(output);
        Assert.Equal(1, JsonNode.Parse(json)!["totalMissing"]!.GetValue<int>());
        int hints = result.Stdout.Split("make assets-pack").Length - 1;
        Assert.True(hints == 1, $"Summary rebuild hints: {hints}");
        Assert.Equal(2, json.Split("make assets-pack").Length);
        Assert.DoesNotContain("secret-private", json + result.Stdout + result.Stderr);
    }

    [Theory]
    [InlineData(false, "Font.res")]
    [InlineData(true, "Font.res")]
    [InlineData(false, "Language.zh-Hans.res")]
    [InlineData(true, "Language.zh-Hans.res")]
    public async Task DialogueStartupRequiresFontAndChineseEvenWithoutMessages(bool pack, string file)
    {
        WriteScenes(referenceMessage: false);
        string relative = "Dialogue/Dialogue/" + file;
        string path = Path.Combine(preparedDir, relative);
        File.Move(path, Path.ChangeExtension(path, ".tres"));
        File.WriteAllBytes(Path.Combine(preparedDir, "Dialogue/Dialogue/Language.en.res"), GodotBinaryFixture.Dialogue("en"));
        string output = Path.Combine(root, "startup.json");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir,
            pack ? "--pck-dir" : "--prepared", pack ? PackPrepared().DirectoryPath : preparedDir, "--output", output);
        Assert.Equal(1, result.ExitCode);
        string json = File.ReadAllText(output);
        var report = JsonNode.Parse(json)!;
        Assert.False(report["passed"]!.GetValue<bool>());
        Assert.Equal(0, report["totalMissing"]!.GetValue<int>());
        AssertResourceViolations(report, relative, pack ? Path.ChangeExtension(relative, ".tres") : null);
        Assert.DoesNotContain("secret-private", json + result.Stdout + result.Stderr);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TextBgmCannotSupplyAudio(bool pack)
    {
        const string relative = "Audio/Bgm/bgm_0001.res";
        WriteText(preparedDir, relative, "[gd_resource type=\"Resource\"]");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir,
            pack ? "--pck-dir" : "--prepared", pack ? PackPrepared().DirectoryPath : preparedDir);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains(relative, result.Stderr);
        Assert.Contains("RSCC", result.Stderr);
        Assert.Contains("make assets-pack", result.Stderr);
        Assert.DoesNotContain("secret-private", result.Stdout + result.Stderr);
    }

    [Fact]
    public async Task EmptyFireArchiveStillRequiresStartupSprites()
    {
        File.Delete(Path.Combine(preparedDir, "FireEffects/Sprites/0.res"));
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir);
        Assert.Equal(1, result.ExitCode);
        AssertStartupViolation(result.Stdout, "FireEffects/Sprites/*.res");
    }

    private static string AssertResourceViolations(JsonNode report, string required, string? forbidden)
    {
        var violations = report["structuralViolations"]!.AsArray().Select(v => v!.GetValue<string>()).ToArray();
        Assert.Equal(forbidden is null ? 1 : 2, violations.Length);
        if (forbidden is not null)
        {
            string text = Assert.Single(violations, v => v.Contains("forbidden text resource", StringComparison.Ordinal));
            Assert.Contains(forbidden, text);
        }
        Assert.Equal(2, string.Join("\n", violations).Split("make assets-pack").Length);
        return Assert.Single(violations, v => v.Contains(required, StringComparison.Ordinal));
    }

    private static void AssertStartupViolation(string json, string relative, string? forbidden = null)
    {
        var report = JsonNode.Parse(json)!;
        Assert.False(report["passed"]!.GetValue<bool>());
        Assert.Equal(0, report["totalMissing"]!.GetValue<int>());
        AssertResourceViolations(report, relative, forbidden);
        Assert.DoesNotContain("secret-private", json);
    }

    [Theory]
    [InlineData(false, "World/Scenes/Scene-2.res", "missing")]
    [InlineData(true, "World/Scenes/Scene-1.res", "legacy")]
    [InlineData(false, "World/Tiles/Tiles-1.res", "legacy")]
    [InlineData(true, "World/Tiles/Tiles-50.res", "missing")]
    [InlineData(false, "World/Palettes/Palette-1-night.res", "missing")]
    [InlineData(true, "World/Palettes/Palette-4-night.res", "legacy")]
    [InlineData(true, "World/Scenes/Scene-2.res", "broken")]
    [InlineData(false, "World/Tiles/Tiles-50.res", "broken")]
    [InlineData(true, "World/Palettes/Palette-1-night.res", "broken")]
    public async Task RequiredWorldCompanion(bool pack, string relative, string defect)
    {
        string file = Path.Combine(preparedDir, relative);
        if (defect == "missing") File.Delete(file);
        else if (defect == "legacy") File.Move(file, Path.ChangeExtension(file, ".tres"));
        else File.WriteAllBytes(file, CompressedResource[..^4]);
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir,
            pack ? "--pck-dir" : "--prepared", pack ? PackPrepared().DirectoryPath : preparedDir);
        Assert.True(result.ExitCode == 1, $"World companion accepted: {relative} exit={result.ExitCode}");
        if (defect != "broken") AssertStartupViolation(result.Stdout, relative,
            pack && defect == "legacy" ? Path.ChangeExtension(relative, ".tres") : null);
        Assert.Contains(relative, result.Stderr);
        Assert.Contains("RSCC", result.Stderr);
        Assert.Equal(2, result.Stderr.Split("make assets-pack").Length);
        Assert.DoesNotContain("secret-private", result.Stdout + result.Stderr);
    }

    [Fact]
    public async Task NoCompanionsForBoundaryDayOnlyEmptyOrUnreferencedChunks()
    {
        MkfFixture.Write(rawDir, "MAP.MKF", Enumerable.Range(0, 51).Select(i => i is 1 or 2 or 49 ? new byte[1] : []).ToArray());
        File.Delete(Path.Combine(preparedDir, "World/Tiles/Tiles-50.res"));
        foreach (string unused in new[] { "Scenes/Scene-3", "Tiles/Tiles-49", "Palettes/Palette-0-night", "Palettes/Palette-2-night" })
            WriteText(preparedDir, "World/" + unused + ".res", "unused");
        foreach (var (option, location) in BothInputs())
        {
            var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, option, location);
            Assert.True(result.ExitCode == 0, result.Stderr);
            var json = JsonNode.Parse(result.Stdout)!;
            Assert.Equal(2, json["sceneCount"]!.GetValue<int>());
            var map = json["indexPoolStats"]!.AsArray().Single(x => x!["archive"]!.GetValue<string>() == "map.mkf")!;
            Assert.Equal(1, map["unreferencedNonEmptyCount"]!.GetValue<int>());
        }
    }

    [Fact]
    public async Task PreparedMapFileNameRequiresExactCase()
    {
        RenameFile("World/Maps/Map-50.res", "World/Maps/map-50.res");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(1, JsonNode.Parse(result.Stdout)!["totalMissing"]!.GetValue<int>());
        Assert.False(CampaignClosureAuditor.CreatePreparedAvailability(preparedDir).HasMap(50));
        var packed = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--pck-dir", PackPrepared().DirectoryPath);
        Assert.Equal(1, packed.ExitCode);
        Assert.Equal(1, JsonNode.Parse(packed.Stdout)!["totalMissing"]!.GetValue<int>());
    }

    private void RenameFile(string from, string to)
    {
        string temp = Path.Combine(root, "rename.tmp");
        File.Move(Path.Combine(preparedDir, from), temp);
        File.Move(temp, Path.Combine(preparedDir, to));
    }

    private (string Option, string Directory)[] BothInputs() =>
        [("--prepared", preparedDir), ("--pck-dir", PackPrepared().DirectoryPath)];

    [Theory]
    [InlineData(false, "GlobalEventObjects.res")]
    [InlineData(true, "GlobalEventObjects.res")]
    [InlineData(false, "EventArchive.res")]
    [InlineData(true, "EventArchive.res")]
    public async Task ClosureRequiresWorldStartupFile(bool pack, string file)
    {
        string relative = "World/" + file;
        File.Delete(Path.Combine(preparedDir, relative));
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir,
            pack ? "--pck-dir" : "--prepared", pack ? PackPrepared().DirectoryPath : preparedDir);
        Assert.Equal(1, result.ExitCode);
        AssertStartupViolation(result.Stdout, relative);
    }

    [Theory]
    [InlineData(false, "World/WorldManifest.res", "zstd")]
    [InlineData(true, "World/WorldManifest.res", "zstd")]
    [InlineData(false, "World/GlobalEventObjects.res", "deflate")]
    [InlineData(true, "World/GlobalEventObjects.res", "deflate")]
    [InlineData(false, "World/EventArchive.res", "short")]
    [InlineData(true, "World/EventArchive.res", "short")]
    [InlineData(false, "World/Maps/Map-50.res", "extra")]
    [InlineData(true, "World/Maps/Map-50.res", "extra")]
    public async Task ClosureRejectsBrokenBlock(bool pack, string relative, string defect)
    {
        // Two frames; keep every compressed size and the RSCC trailer intact.
        byte[] bytes = GodotBinaryFixture.WrapRscc(new byte[65], defect is "deflate" or "extra" ? 1u : 2u, 64);
        const int firstFrame = 16 + 2 * sizeof(uint);
        int secondFrame = firstFrame + BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(16));
        switch (defect)
        {
            case "zstd": bytes[firstFrame] = 0; break;
            case "deflate": bytes[secondFrame] = 0; break;
            case "short": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), 66); break;
            case "extra": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), 64); break;
            default: throw new ArgumentException(defect);
        }
        File.WriteAllBytes(Path.Combine(preparedDir, relative), bytes);
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir,
            pack ? "--pck-dir" : "--prepared", pack ? PackPrepared().DirectoryPath : preparedDir);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains(relative, result.Stderr);
        Assert.Contains(defect is "deflate" or "extra" ? "Deflate" : "Zstd", result.Stderr);
        Assert.Contains("make assets-pack", result.Stderr);
        Assert.DoesNotContain("secret-private", result.Stdout + result.Stderr);
    }

    [Fact]
    public async Task ClosureAcceptsExactBlocksWithEmptyFinalSlot()
    {
        File.WriteAllBytes(Path.Combine(preparedDir, "World/EventArchive.res"), GodotBinaryFixture.WrapRscc(new byte[128], 1, 64));
        File.WriteAllBytes(Path.Combine(preparedDir, "World/GlobalEventObjects.res"), GodotBinaryFixture.WrapRscc(new byte[128], 2, 64));
        foreach (var (option, directory) in BothInputs())
        {
            var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, option, directory);
            Assert.Equal(0, result.ExitCode);
        }
    }

    [Theory]
    [InlineData("World/WorldManifest.res", "text")]
    [InlineData("Audio/PalAudioManifest.res", "uncompressed")]
    [InlineData("Cutscenes/PalCutsceneManifest.res", "empty")]
    [InlineData("Dialogue/Dialogue/Font.res", "magic")]
    [InlineData("Dialogue/Dialogue/Prompt-02.res", "truncated")]
    [InlineData("World/Maps/Map-50.res", "uncompressed")]
    [InlineData("World/Sprites/Sprite-10.res", "text")]
    [InlineData("World/Palettes/Palette-0.res", "empty")]
    [InlineData("Audio/Sfx/sfx_0001.res", "truncated")]
    [InlineData("Cutscenes/Fbp/fbp_0000.res", "magic")]
    [InlineData("UiSprite/Sprites/9.res", "empty")]
    [InlineData("EffectSprite/Sprites/10.res", "text")]
    [InlineData("FighterSprites/Sprites/2.res", "zero-payload")]
    public async Task ClosureRequiresCompressedDomainResources(string relative, string defect)
    {
        byte[] bytes = defect switch
        {
            "text" => "[gd_resource type=\"Resource\"]"u8.ToArray(),
            "uncompressed" => GodotBinaryFixture.BuildRsrcBytes("Resource", null, [], [], [("", "Resource", [])]),
            "empty" => [],
            "magic" => "RSCC"u8.ToArray(),
            "truncated" => CompressedResource[..^4],
            "zero-payload" => GodotBinaryFixture.WrapRscc([], 2, 64),
            _ => throw new ArgumentException(defect),
        };
        File.WriteAllBytes(Path.Combine(preparedDir, relative), bytes);
        foreach (var (option, location) in BothInputs())
        {
            var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, option, location);
            Assert.Equal(1, result.ExitCode);
            Assert.Contains(relative, result.Stderr);
            Assert.Contains("RSCC", result.Stderr);
            Assert.Equal(2, result.Stderr.Split("make assets-pack").Length);
            Assert.DoesNotContain("secret-private", result.Stdout + result.Stderr);
        }
    }

    [Fact]
    public void PreparedSpritesRespectPhysicalDirectoryBoundaries()
    {
        const string directory = "FireEffects/Sprites/";
        File.Delete(Path.Combine(preparedDir, directory + "0.res"));
        Touch(preparedDir, directory + @"nested\0.res");
        if (OperatingSystem.IsWindows())
        {
            // A real subdirectory is legal but cannot supply the missing direct sprite.
            var report = CampaignClosureAuditor.Audit(rawDir, preparedDir);
            Assert.Contains(report.StructuralViolations, reason => reason.Contains(directory + "*.res", StringComparison.Ordinal));
            return;
        }

        // Unix: the only RSCC in this empty-archive domain is a single ambiguous leaf.
        var error = Assert.Throws<InvalidDataException>(() => CampaignClosureAuditor.Audit(rawDir, preparedDir));
        Assert.Contains("Invalid prepared entry name", error.Message);
        Assert.DoesNotContain("nested", error.ToString());
        Touch(preparedDir, directory + "1.res");
        var partial = CampaignClosureAuditor.CreatePreparedAvailability(preparedDir);
        Assert.True(partial.HasBattleFireEffect(1));
        Assert.False(partial.HasBattleFireEffect(0));
        File.Delete(Path.Combine(preparedDir, directory + @"nested\0.res"));
        Directory.CreateDirectory(Path.Combine(preparedDir, @"Audio/unused\nested"));
        error = Assert.Throws<InvalidDataException>(() => CampaignClosureAuditor.Audit(rawDir, preparedDir));
        Assert.DoesNotContain("nested", error.ToString());
    }

    [Theory]
    [InlineData("FireEffects")]
    [InlineData("FighterSprites")]
    [InlineData("EnemySprites")]
    [InlineData("ItemBitmaps")]
    public async Task EmptyRawChunksStillNeedDirectCompressedSprite(string domain)
    {
        if (domain == "FighterSprites")
            MkfFixture.Write(rawDir, "F.MKF", Enumerable.Range(0, 13).Select(_ => Array.Empty<byte>()).ToArray());
        string directory = domain + "/Sprites";
        Directory.Delete(Path.Combine(preparedDir, directory), recursive: true);
        Touch(preparedDir, directory + "/nested/0.res");
        WriteText(preparedDir, directory + "/0.tres", "[gd_resource]");
        WriteText(preparedDir, directory + "/1.res", "RSCC");
        foreach (var (option, location) in BothInputs())
        {
            var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, option, location);
            Assert.Equal(1, result.ExitCode);
            AssertStartupViolation(result.Stdout, directory + "/*.res", option == "--pck-dir" ? directory + "/0.tres" : null);
            Assert.Contains("RSCC", result.Stdout);
        }
    }

    [Theory]
    [InlineData(9, "UiSprite/Sprites/9.res")]
    [InlineData(10, "EffectSprite/Sprites/10.res")]
    [InlineData(12, "Dialogue/Dialogue/Prompt-01.res")]
    public async Task EmptyDataChunkDoesNotInventAnIdOrRemoveStartupRequirement(int chunk, string relative)
    {
        byte[][] chunks = BuildMinimalDataChunks();
        chunks[chunk] = [];
        MkfFixture.Write(rawDir, "DATA.MKF", chunks);
        File.Delete(Path.Combine(preparedDir, relative));
        foreach (var (option, location) in BothInputs())
        {
            var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, option, location);
            Assert.Equal(1, result.ExitCode);
            AssertStartupViolation(result.Stdout, relative[..relative.LastIndexOf('/')]);
        }
    }

    [Fact]
    public void BothIndicesUseExactDirectoryAndSemanticFileNames()
    {
        string temp = Path.Combine(root, "rename-dir");
        Directory.Move(Path.Combine(preparedDir, "World/Maps"), temp);
        Directory.Move(temp, Path.Combine(preparedDir, "World/maps"));
        RenameFile("Dialogue/Dialogue/Language.zh-Hans.res", "Dialogue/Dialogue/language.zh-Hans.res");
        WriteText(preparedDir, "Dialogue/Dialogue/language.zh-Hans.res", "invalid alias");
        Directory.Move(Path.Combine(preparedDir, "CampaignData"), temp);
        Directory.Move(temp, Path.Combine(preparedDir, "campaignData"));
        foreach (var (option, location) in BothInputs())
        {
            var violations = new List<string>();
            var available = option == "--prepared" ? CampaignClosureAuditor.CreatePreparedAvailability(location, violations)
                : CampaignClosureAuditor.CreatePacksAvailability(location, violations);
            Assert.False(available.HasMap(50));
            Assert.True(available.HasSprite(10));
            Assert.False(available.HasDialogueMessage(11));
            Assert.False(available.HasStore(0));
            Assert.Equal(2, violations.Count);
            Assert.Contains(violations, v => v.Contains("Language.zh-Hans.res", StringComparison.Ordinal));
            Assert.Contains(violations, v => v.Contains("CampaignData/PalCampaignData.res", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void PreparedDirectoryIndexRetriesAfterEnumerationFailure()
    {
        var available = CampaignClosureAuditor.CreatePreparedAvailability(preparedDir);
        string moved = preparedDir + "-offline";
        Directory.Move(preparedDir, moved);
        var error = Record.Exception(() => available.HasMap(50));
        Directory.Move(moved, preparedDir);
        Assert.True(available.HasMap(50), "Failed enumeration poisoned the prepared directory index");
        Assert.IsType<InvalidDataException>(error);
        Assert.DoesNotContain(preparedDir, error.ToString());
        Assert.Null(error.InnerException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FormalPackRejectsDuplicateOwnedResource(bool removed)
    {
        string kind = removed ? "audio" : "assets";
        string domain = removed ? "Audio" : "World";
        string uri = $"res://Assets/{domain}/sentinel make assets-pack.res";
        string alias = removed ? uri.Replace("sentinel", "Sentinel") : uri[6..];
        string directory = PackPrepared(files =>
        {
            if (files.ContainsKey($"res://Assets/Packs/pal-{kind}.manifest.res"))
            {
                files.Add(uri, CompressedResource);
                files.Add(alias, [0]);
            }
            return files;
        }).DirectoryPath;
        if (removed)
        {
            string path = Path.Combine(directory, "pal-audio.pck");
            byte[] bytes = File.ReadAllBytes(path);
            int index = bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(alias));
            Assert.True(index > 0);
            Encoding.UTF8.GetBytes(uri).CopyTo(bytes, index);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index + uri.Length + 32), 2u);
            File.WriteAllBytes(path, bytes);
        }
        Assert.True(CampaignClosureAuditor.CreatePacksAvailability(directory).HasMap(50));
        var error = Record.Exception(() => CampaignClosureAuditor.CreatePacksAvailability(directory, []));
        Assert.True(error is InvalidDataException, "Formal audit accepted duplicate owned resource");
        Assert.Contains($"pal-{kind}.pck", error.Message);
        Assert.Contains("duplicate", error.Message);
        Assert.DoesNotContain("sentinel", error.Message);
        Assert.Equal(2, error.Message.Split("make assets-pack").Length);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("rooted")]
    [InlineData("backslash")]
    public void FormalPackRequiresCanonicalResourceAndManifestPaths(string spelling)
    {
        var (directory, assets) = PackPrepared();
        foreach (string relative in new[] { "World/WorldManifest.res", "World/Maps/Map-50.res", "Packs/pal-assets.manifest.res" })
        {
            string path = "Assets/" + relative;
            Assert.True(assets.Remove("res://" + path, out var data));
            string stored = spelling switch
            {
                "rooted" => "/" + path,
                "backslash" => path.Replace('/', '\\'),
                _ => path,
            };
            assets.Add(stored, data);
        }
        WriteMinimalGdpc(Path.Combine(directory, "pal-assets.pck"), assets);
        var violations = new List<string>();
        var formal = CampaignClosureAuditor.CreatePacksAvailability(directory, violations);
        bool shortName = spelling == "short";
        Assert.False(!shortName && violations.Count == 0 && formal.HasMap(50), "Formal closure repaired noncanonical pack paths");
        Assert.Equal(shortName, formal.HasMap(50));
        Assert.Equal(shortName, CampaignClosureAuditor.CreatePacksAvailability(directory).HasMap(50));
        if (shortName) Assert.Empty(violations);
        else
        {
            Assert.Equal(2, violations.Count);
            Assert.Contains(violations, v => v.Contains("missing native manifest 'res://Assets/Packs/pal-assets.manifest.res'", StringComparison.Ordinal));
            Assert.Contains(violations, v => v.Contains("Missing required domain resource 'World/WorldManifest.res'", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartialPackRejectsDuplicateOnlyWhenQueried(bool shortFirst)
    {
        const string path = "Assets/World/Maps/Map-50.res";
        var (directory, assets) = PackPrepared();
        Assert.True(assets.Remove("res://" + path, out var data));
        assets.Add(shortFirst ? path : "res://" + path, data);
        assets.Add(shortFirst ? "res://" + path : path, data);
        WriteMinimalGdpc(Path.Combine(directory, "pal-assets.pck"), assets);
        var available = CampaignClosureAuditor.CreatePacksAvailability(directory);
        Assert.True(available.HasMap(2));
        Assert.True(available.HasAudioBgm(1));
        var error = Record.Exception(() => available.HasMap(50));
        Assert.True(error is InvalidDataException, "Partial query accepted a duplicate map key");
        Assert.Contains("pal-assets.pck: duplicate native resource key", error.Message);
        Assert.Equal(2, error.Message.Split("make assets-pack").Length);
        Assert.Null(error.InnerException);
        Assert.Throws<InvalidDataException>(() => CampaignClosureAuditor.CreatePacksAvailability(directory, []));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PackIoFailureNeverExposesHostPath(bool indexing)
    {
        string directory = PackPrepared().DirectoryPath;
        string relative = Path.GetRelativePath(Environment.CurrentDirectory, directory);
        string path = Path.Combine(directory, "pal-assets.pck");
        Exception? error;
        if (indexing)
        {
            using var locked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            error = Record.Exception(() => CampaignClosureAuditor.CreatePacksAvailability(relative));
        }
        else
        {
            var available = CampaignClosureAuditor.CreatePacksAvailability(relative);
            Assert.True(available.HasMap(2));
            File.Move(path, path + ".offline");
            error = Record.Exception(() => available.HasMap(50));
            Assert.True(available.HasMap(2));
            Assert.True(available.HasAudioBgm(1));
        }
        Assert.True(error is InvalidDataException, "Pack IO escaped the safe diagnostic boundary");
        Assert.Null(error.InnerException);
        string prefix = indexing ? "" : "Invalid RSCC resource 'World/Maps/Map-50.res': ";
        Assert.True(error.Message == prefix + "Cannot read external asset pack. Re-run `make assets-pack`.", "Unexpected pack IO diagnostic");
    }

    [Fact]
    public void NativePackProbeUsesBinaryResourceLimitOnly()
    {
        var (directory, _) = PackPrepared();
        string path = Path.Combine(directory, "pal-assets.pck");
        byte[] pack = File.ReadAllBytes(path);
        const string uri = "res://Assets/World/Maps/Map-50.res";
        int index = pack.AsSpan().IndexOf(Encoding.UTF8.GetBytes(uri));
        Assert.True(index > 0);
        // Only change the declared size. A size within the cap reaches the physical bounds check.
        const ulong limit = 128UL * 1024 * 1024;
        foreach (ulong size in new[] { limit / 2 + 1, limit, limit + 1 })
        {
            BinaryPrimitives.WriteUInt64LittleEndian(pack.AsSpan(index + uri.Length + 8), size);
            File.WriteAllBytes(path, pack);
            using var stream = new MemoryStream(pack);
            var manifest = ShellPackageAuditor.ReadGdpc(stream);
            var entry = manifest.Entries.Single(e => e.Path == uri);
            var generic = Assert.Throws<InvalidDataException>(() => ShellPackageAuditor.ReadGdpcEntryBytes(stream, manifest, entry));
            Assert.Contains("exceeds audit limit 67108864", generic.Message);
            var available = CampaignClosureAuditor.CreatePacksAvailability(directory);
            var error = Assert.Throws<InvalidDataException>(() => available.HasMap(50));
            string reason = size <= limit ? "bounds exceed stream length" : "exceeds audit limit 134217728";
            Assert.True(error.Message.Contains(reason, StringComparison.Ordinal), "Native probe used the wrong GDPC limit");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpriteProbeOmitsUnsafeNamesFromReportAndSummary(bool pack)
    {
        MkfFixture.Write(rawDir, "F.MKF", Enumerable.Range(0, 13).Select(_ => Array.Empty<byte>()).ToArray());
        string[] domains = ["FireEffects", "FighterSprites", "EnemySprites", "ItemBitmaps"];
        foreach (string domain in domains)
        {
            string directory = domain + "/Sprites";
            Directory.Delete(Path.Combine(preparedDir, directory), recursive: true);
            string name = domain switch
            {
                "FireEffects" => "sentinel make assets-pack",
                "FighterSprites" => "sentinel\u202e",
                "EnemySprites" => "sentinel\u2028",
                _ => "safe-1",
            };
            WriteText(preparedDir, directory + "/" + name + ".res", "RSCC");
        }
        string output = Path.Combine(root, "sprites.json");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir,
            pack ? "--pck-dir" : "--prepared", pack ? PackPrepared().DirectoryPath : preparedDir, "--output", output);
        Assert.Equal(1, result.ExitCode);
        string json = File.ReadAllText(output);
        foreach (string text in new[] { json, result.Stdout, result.Stderr })
            Assert.True(!text.Contains("sentinel", StringComparison.Ordinal), "Sprite probe exposed unsafe name");
        string[] reasons = JsonNode.Parse(json)!["structuralViolations"]!.AsArray().Select(v => v!.GetValue<string>()).ToArray();
        foreach (string domain in domains)
        {
            string reason = Assert.Single(reasons, r => r.Contains(domain + "/Sprites/*.res", StringComparison.Ordinal));
            Assert.Contains("no usable RSCC", reason);
            Assert.Contains(domain == "ItemBitmaps" ? "safe-1.res" : "<omitted>", reason);
            Assert.Contains("  ! VIOLATION: " + reason, result.Stdout);
        }
        Assert.Equal(2, json.Split("make assets-pack").Length);
        Assert.Equal(2, result.Stdout.Split("make assets-pack").Length);
    }

    [Fact]
    public void PreparedAvailabilityRetainsSingleArgumentContract()
    {
        var auditor = typeof(CampaignClosureAuditor);
        const string name = nameof(CampaignClosureAuditor.CreatePreparedAvailability);
        var single = auditor.GetMethod(name, [typeof(string)]);
        Assert.True(single is { IsStatic: true } && single.ReturnType == typeof(CampaignClosureAvailability), "Missing public static prepared availability overload");
        var create = single.CreateDelegate<Func<string, CampaignClosureAvailability>>();
        Assert.True(create(preparedDir).HasMap(50));
        var formal = auditor.GetMethod(name, [typeof(string), typeof(List<string>)])!;
        Assert.False(formal.GetParameters().Last().IsOptional);
        var violations = new List<string>();
        Assert.True(CampaignClosureAuditor.CreatePreparedAvailability(preparedDir, violations).HasMap(50));
        Assert.Empty(violations);
    }

    [Fact]
    public async Task FormalClosureOmitsUnsafePackNamesInAllDiagnostics()
    {
        var (directory, assets) = PackPrepared();
        assets["/Assets/Audio/sentinel.import"] = [];
        assets["res://.godot/sentinel\nentry.remap"] = [];
        assets["/Assets/Audio/song.res"] = [];
        assets["res://Assets/Audio/song.res"] = [];
        WriteMinimalGdpc(Path.Combine(directory, "pal-assets.pck"), assets);
        string output = Path.Combine(root, "entries.json");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir,
            "--pck-dir", directory, "--output", output);
        Assert.Equal(1, result.ExitCode);
        string json = File.ReadAllText(output);
        foreach (string text in new[] { json, result.Stdout, result.Stderr })
            Assert.True(!text.Contains("sentinel", StringComparison.Ordinal), "Unsafe pack name exposed by formal closure");
        string[] reasons = JsonNode.Parse(json)!["structuralViolations"]!.AsArray().Select(v => v!.GetValue<string>()).ToArray();
        Assert.Equal(2, reasons.Count(v => v.Contains("resource '<omitted>' belongs to the other base pack", StringComparison.Ordinal)));
        Assert.Equal(2, reasons.Count(v => v.Contains("forbidden Godot import artifact '<omitted>'", StringComparison.Ordinal)));
        Assert.Equal(1, reasons.Count(v => v.Contains("Forbidden resource remap '<omitted>'", StringComparison.Ordinal)));
        Assert.Equal(1, reasons.Count(v => v.Contains("res://Assets/Audio/song.res", StringComparison.Ordinal)));
        const string prefix = "  ! VIOLATION: ";
        var summary = result.Stdout.Split(Environment.NewLine).Where(line => line.StartsWith(prefix, StringComparison.Ordinal));
        Assert.True(summary.SequenceEqual(reasons.Select(reason => prefix + reason)), "Summary and report violations differ");
        Assert.Equal(2, json.Split("make assets-pack").Length);
        Assert.Equal(2, result.Stdout.Split("make assets-pack").Length);
    }

    [Theory]
    [InlineData(false, "EffectSprite/Sprites/10.res.remap")]
    [InlineData(true, "EffectSprite/Sprites/10.res.remap")]
    [InlineData(false, "Audio/unused/deep/file.ReMaP")]
    [InlineData(true, "Audio/unused/deep/file.ReMaP")]
    public async Task FormalClosureRejectsRemap(bool pack, string relative)
    {
        const string target = "EffectSprite/Sprites/10.exported.res";
        Touch(preparedDir, target);
        WriteText(preparedDir, relative, $"[remap]\n\npath=\"res://Assets/{target}\"\n");
        string location = pack ? PackPrepared().DirectoryPath : preparedDir;
        var partial = pack ? CampaignClosureAuditor.CreatePacksAvailability(location)
            : CampaignClosureAuditor.CreatePreparedAvailability(location);
        Assert.True(partial.HasBattleEffectSprite(10));

        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir,
            pack ? "--pck-dir" : "--prepared", location);
        Assert.True(result.ExitCode == 1, $"Formal closure accepted remap: exit={result.ExitCode}");
        AssertStartupViolation(result.Stdout, relative);
        Assert.Equal(2, result.Stdout.Split("make assets-pack").Length);
    }

    [Fact]
    public async Task PreparedRemapFileLinkOrUnprivilegedFileControl()
    {
        const string relative = "Audio/unused/deep/link.ReMaP";
        string path = Path.Combine(preparedDir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string target = Path.Combine(root, "absent");
        try { File.CreateSymbolicLink(path, target); }
        catch (Exception ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 1314)
        {
            // No symlink privilege: exercise the regular-file control, not the link case.
            File.WriteAllText(path, "control");
        }
        try
        {
            var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir);
            Assert.Equal(1, result.ExitCode);
            AssertStartupViolation(result.Stdout, relative);
        }
        finally
        {
            try { if (new FileInfo(path).LinkTarget == target) File.Delete(path); }
            catch (Exception ex) { throw new AggregateException("Failed to remove fixture file link.", ex); }
        }
    }

    [Theory]
    [InlineData(false, "map")]
    [InlineData(true, "map")]
    [InlineData(false, "audio")]
    [InlineData(true, "audio")]
    [InlineData(false, "language")]
    [InlineData(true, "language")]
    [InlineData(false, "campaign")]
    [InlineData(true, "campaign")]
    public void PartialQueryValidatesOnlyRequestedResource(bool pack, string damaged)
    {
        string relative = damaged switch
        {
            "map" => "World/Maps/Map-50.res",
            "audio" => "Audio/Bgm/bgm_0001.res",
            "language" => "Dialogue/Dialogue/Language.zh-Hans.res",
            "campaign" => "CampaignData/PalCampaignData.res",
            _ => throw new ArgumentException(damaged),
        };
        byte[] bytes = GodotBinaryFixture.BuildRsrcBytes("Resource", null, [], [], [("", "Resource", [])]);
        if (damaged == "audio")
        {
            bytes = GodotBinaryFixture.WrapRscc(new byte[65], 2, 64);
            bytes[16 + 2 * sizeof(uint)] = 0; // Break the first Zstd frame, not the envelope.
        }
        File.WriteAllBytes(Path.Combine(preparedDir, relative), bytes);
        CampaignClosureAvailability? projection = null;
        var creation = Record.Exception(() =>
        {
            projection = pack ? CampaignClosureAuditor.CreatePacksAvailability(PackPrepared().DirectoryPath)
                : CampaignClosureAuditor.CreatePreparedAvailability(preparedDir);
        });
        Assert.True(creation is null, creation is InvalidDataException && creation.Message.Contains(relative, StringComparison.Ordinal)
            ? $"Eager projection of {relative}" : creation?.ToString());
        var available = projection!;
        Assert.False(available.HasMap(999));
        if (damaged != "map") Assert.True(available.HasMap(50));
        if (damaged != "audio") Assert.True(available.HasAudioBgm(1));
        if (damaged != "language") Assert.True(available.HasDialogueMessage(11));
        if (damaged != "campaign") Assert.True(available.HasStore(5));
        bool Query() => damaged switch
        {
            "map" => available.HasMap(50),
            "audio" => available.HasAudioBgm(1),
            "language" => available.HasDialogueMessage(11),
            _ => available.HasStore(5),
        };
        var error = Record.Exception(() => { _ = Query(); });
        Assert.True(error is not null, $"Unchecked partial resource {relative}");
        Assert.IsType<InvalidDataException>(error);
        Assert.Contains(relative, error.Message);
        Assert.Contains(damaged == "audio" ? "Zstd" : "RSCC", error.Message);
        Assert.Equal(2, error.Message.Split("make assets-pack").Length);
        Assert.Equal(error.Message, Assert.Throws<InvalidDataException>(() => { _ = Query(); }).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartialQueriesReuseValidatedResourcesAndTypedProjections(bool pack)
    {
        string location = pack ? PackPrepared().DirectoryPath : preparedDir;
        var available = pack ? CampaignClosureAuditor.CreatePacksAvailability(location)
            : CampaignClosureAuditor.CreatePreparedAvailability(location);
        Assert.True(available.HasMap(50));
        Assert.True(available.HasStore(5));
        Assert.True(available.HasDialogueMessage(11));
        Directory.Move(location, location + "-offline");
        Assert.True(available.HasMap(50));
        Assert.True(available.HasStore(0));
        Assert.True(available.HasDialogueMessage(1));
    }

    [Fact]
    public void PartialAvailabilityNeedsOnlyTheQueriedResources()
    {
        Directory.Delete(preparedDir, recursive: true);
        Touch(preparedDir, "World/Maps/Map-50.res");
        Touch(preparedDir, "Audio/Bgm/bgm_0001.res");
        foreach (var available in new[] { CampaignClosureAuditor.CreatePreparedAvailability(preparedDir),
            CampaignClosureAuditor.CreatePacksAvailability(PackPrepared().DirectoryPath) })
        {
            Assert.True(available.HasMap(50));
            Assert.True(available.HasAudioBgm(1));
            Assert.False(available.HasMap(1));
            Assert.False(available.HasStore(0));
        }
    }

    [Theory]
    [InlineData("audio", "World/WorldManifest.res")]
    [InlineData("assets", "Audio/Bgm/bgm_0001.res")]
    public async Task ForeignDuplicateCannotOverrideCorrectPack(string kind, string relative)
    {
        string uri = "res://Assets/" + relative;
        string name = $"pal-{kind}.pck";
        var (directory, _) = PackPrepared(files =>
        {
            if (files.ContainsKey($"res://Assets/Packs/pal-{kind}.manifest.res")) files.Add(uri, CompressedResource);
            return files;
        });
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--pck-dir", directory);
        Assert.True(result.ExitCode == 1, $"Duplicate accepted: {name} exit={result.ExitCode}");
        AssertStartupViolation(result.Stdout, uri);
        Assert.Contains(name, result.Stderr);
        Assert.Equal(2, result.Stderr.Split("make assets-pack").Length);
    }

    [Fact]
    public async Task OtherPackAndUnreferencedResourcesCannotChangeClosure()
    {
        const string map = "res://Assets/World/Maps/Map-50.res";
        const string bgm = "res://Assets/Audio/Bgm/bgm_0001.res";
        const string sprite = "res://Assets/FireEffects/Sprites/0.res";
        WriteText(preparedDir, "Dialogue/Dialogue/Language.en.res", "not selected");
        WriteText(preparedDir, "World/Maps/Map-99.res", "not referenced");
        WriteText(preparedDir, "FireEffects/Sprites/-alias.res", "not selected");
        foreach (var (option, location) in BothInputs())
        {
            var pass = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, option, location);
            Assert.Equal(0, pass.ExitCode);
        }
        File.Delete(Path.Combine(preparedDir, "FireEffects/Sprites/-alias.res"));
        var (directory, _) = PackPrepared(files =>
        {
            if (files.Remove(map))
            {
                files.Remove(sprite);
                files[bgm] = CompressedResource;
            }
            else
            {
                files.Remove(bgm);
                files[map] = files[sprite] = CompressedResource;
            }
            return files;
        });
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--pck-dir", directory);
        Assert.Equal(1, result.ExitCode);
        var json = JsonNode.Parse(result.Stdout)!;
        Assert.Equal(2, json["totalMissing"]!.GetValue<int>());
        var reasons = json["structuralViolations"]!.AsArray().Select(v => v!.GetValue<string>()).ToArray();
        Assert.True(reasons.Length == 4, $"Expected three foreign entries and missing sprite, got {reasons.Length}");
        Assert.Contains(reasons, v => v.Contains("FireEffects/Sprites/*.res", StringComparison.Ordinal));
        foreach (string uri in new[] { map, sprite, bgm })
            Assert.Contains(reasons, v => v.Contains(uri, StringComparison.Ordinal)
                && v.Contains(uri == bgm ? "pal-assets.pck" : "pal-audio.pck", StringComparison.Ordinal));
        Assert.Equal(2, result.Stdout.Split("make assets-pack").Length);
        Assert.Equal(2, result.Stderr.Split("make assets-pack").Length);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("offset")]
    [InlineData("limit")]
    [InlineData("encrypted")]
    [InlineData("removed")]
    public async Task GdpcResourceProbeRespectsEntryMetadata(string defect)
    {
        var (directory, _) = PackPrepared();
        string path = Path.Combine(directory, "pal-assets.pck");
        byte[] pack = File.ReadAllBytes(path);
        const string uri = "res://Assets/World/Maps/Map-50.res";
        int index = pack.AsSpan().IndexOf(Encoding.UTF8.GetBytes(uri));
        Assert.True(index > 0);
        int metadata = index + uri.Length;
        switch (defect)
        {
            case "short": // A valid trailer is physically present but belongs outside this entry.
                BinaryPrimitives.WriteUInt64LittleEndian(pack.AsSpan(metadata + 8), (ulong)CompressedResource.Length - 4);
                break;
            case "offset":
                BinaryPrimitives.WriteUInt64LittleEndian(pack.AsSpan(metadata), ulong.MaxValue);
                break;
            case "limit":
                BinaryPrimitives.WriteUInt64LittleEndian(pack.AsSpan(metadata + 8), ulong.MaxValue);
                break;
            default:
                BinaryPrimitives.WriteUInt32LittleEndian(pack.AsSpan(metadata + 32), defect == "encrypted" ? 1u : 2u);
                break;
        }
        File.WriteAllBytes(path, pack);
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--pck-dir", directory);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("World/Maps/Map-50.res", result.Stderr);
        Assert.Contains("RSCC", result.Stderr);
        Assert.Contains("make assets-pack", result.Stderr);
        Assert.DoesNotContain(root, result.Stderr);
    }

    [Theory]
    [InlineData("signature")]
    [InlineData("rsrc")]
    [InlineData("text")]
    [InlineData("old-and-new")]
    [InlineData("unused")]
    public void FormalAuditRejectsBadManifestOrUnreferencedText(string defect)
    {
        var (directory, files) = PackPrepared();
        const string uri = "res://Assets/Packs/pal-assets.manifest.res";
        switch (defect)
        {
            case "signature": files[uri] = GodotBinaryFixture.PackManifest("assets", "private-signature"); break;
            case "rsrc": files[uri] = GodotBinaryFixture.PackManifest("assets", "raw:sha256-0123456789abcdef", compressed: false); break;
            case "text": files[uri] = "[gd_resource]"u8.ToArray(); break;
            case "old-and-new": files[uri[..^3] + "tres"] = "[gd_resource]"u8.ToArray(); break;
            case "unused": files["res://Extras/unused/hidden.TrEs"] = []; break;
        }
        WriteMinimalGdpc(Path.Combine(directory, "pal-assets.pck"), files);
        var violations = new List<string>();
        CampaignClosureAuditor.CreatePacksAvailability(directory, violations);
        string reason = Assert.Single(violations);
        Assert.Contains("pal-assets.pck", reason);
        Assert.Contains(defect switch
        {
            "signature" => "PrepareSignature",
            "old-and-new" => "pal-assets.manifest.tres",
            "unused" => "hidden.TrEs",
            _ => "RSCC",
        }, reason);
        Assert.Contains("make assets-pack", reason);
        Assert.DoesNotContain("private-signature", reason);
    }

    [Fact]
    public async Task MisCasedPackMapDoesNotSupplyId()
    {
        var (directory, assets) = PackPrepared();
        const string uri = "res://Assets/World/Maps/Map-50.res";
        assets[uri.ToLowerInvariant()] = assets[uri];
        assets.Remove(uri);
        WriteMinimalGdpc(Path.Combine(directory, "pal-assets.pck"), assets);
        string output = Path.Combine(root, "wrong-case.json");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir,
            "--pck-dir", directory, "--output", output);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(1, JsonNode.Parse(File.ReadAllText(output))!["totalMissing"]!.GetValue<int>());
        Assert.False(CampaignClosureAuditor.CreatePacksAvailability(directory).HasMap(50));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VirtualPackEntriesRequireExactCaseAndIgnoreEarlierAliases(bool keepExact)
    {
        string directory = PackPrepared(RewriteEntries).DirectoryPath;
        var violations = new List<string>();
        var projected = CampaignClosureAuditor.CreatePacksAvailability(directory, violations);
        Assert.Equal(keepExact, projected.HasAudioBgm(1));
        Assert.Equal(keepExact, projected.HasDialogueMessage(11));
        Assert.Equal(keepExact, projected.HasStore(5));
        Assert.True(projected.HasAudioSfx(1));
        Assert.True(projected.HasMap(2));
        if (keepExact) Assert.Empty(violations);
        else
        {
            Assert.Equal(5, violations.Count);
            foreach (string path in new[] { "World/WorldManifest.res", "Audio/PalAudioManifest.res",
                "Dialogue/Dialogue/Language.zh-Hans.res", "CampaignData/PalCampaignData.res", "Packs/pal-assets.manifest.res" })
                Assert.Contains(violations, reason => reason.Contains(path, StringComparison.Ordinal));
        }

        Dictionary<string, byte[]> RewriteEntries(Dictionary<string, byte[]> files)
        {
            var rewritten = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var (uri, bytes) in files)
            {
                if (uri is "res://Assets/World/WorldManifest.res" or "res://Assets/Audio/PalAudioManifest.res"
                    or "res://Assets/Dialogue/Dialogue/Language.zh-Hans.res" or "res://Assets/CampaignData/PalCampaignData.res"
                    or "res://Assets/Packs/pal-assets.manifest.res" or "res://Assets/Audio/Bgm/bgm_0001.res")
                {
                    // Place malformed aliases first: even the byte reader must select the exact entry.
                    rewritten.Add(uri.ToLowerInvariant(), [0]);
                    if (!keepExact) continue;
                }
                rewritten.Add(uri, bytes);
            }
            return rewritten;
        }
    }

    [Fact]
    public async Task Audit_campaign_closure_rejects_legacy_fighter_in_place_of_binary_resource()
    {
        string fighter = Path.Combine(preparedDir, "FighterSprites", "Sprites", "0.res");
        File.Move(fighter, Path.ChangeExtension(fighter, ".tres"));
        string report = Path.Combine(root, "legacy-fighter.json");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--output", report);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(1, JsonNode.Parse(File.ReadAllText(report))!["totalMissing"]!.GetValue<int>());
    }

    [Fact]
    public async Task Audit_campaign_closure_exits_1_and_reports_missing_when_asset_absent()
    {
        File.Delete(Path.Combine(preparedDir, "World", "Maps", "Map-50.res"));
        string reportPath = Path.Combine(root, "report-missing.json");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--output", reportPath);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("FAIL", result.Stdout);
        JsonObject json = JsonNode.Parse(File.ReadAllText(reportPath))!.AsObject();
        Assert.False(json["passed"]!.GetValue<bool>());
        Assert.Equal(1, json["totalMissing"]!.GetValue<int>());
    }

    [Fact]
    public async Task Audit_campaign_closure_fails_closed_on_unregistered_mkf_missing_mkf_corrupt_mkf_and_undeclared_fixed_chunk()
    {
        // 1. Unregistered MKF archive -> fail-closed
        MkfFixture.Write(rawDir, "ROGUE.MKF", [1, 2, 3, 4]);
        string unregisteredReport = Path.Combine(root, "report-unregistered.json");
        var unregRes = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--output", unregisteredReport);
        Assert.Equal(1, unregRes.ExitCode);
        JsonObject unregJson = JsonNode.Parse(File.ReadAllText(unregisteredReport))!.AsObject();
        Assert.False(unregJson["passed"]!.GetValue<bool>());
        Assert.Contains(unregJson["archiveRegistry"]!.AsArray(), n => n!["fileName"]!.GetValue<string>() == "rogue.mkf" && n["status"]!.GetValue<string>() == "Unregistered");
        File.Delete(Path.Combine(rawDir, "ROGUE.MKF"));

        // 2. Undeclared non-empty chunk in DATA.MKF (chunk 15) -> fail-closed
        byte[][] extraData = BuildMinimalDataChunks().Append(new byte[] { 0xDE, 0xAD }).ToArray();
        MkfFixture.Write(rawDir, "DATA.MKF", extraData);
        string extraReport = Path.Combine(root, "report-undeclared-chunk.json");
        var extraRes = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--output", extraReport);
        Assert.Equal(1, extraRes.ExitCode);
        JsonObject extraJson = JsonNode.Parse(File.ReadAllText(extraReport))!.AsObject();
        Assert.False(extraJson["passed"]!.GetValue<bool>());
        JsonObject dataFixed = extraJson["fixedArchives"]!.AsArray().Single(n => n!["archive"]!.GetValue<string>() == "data.mkf")!.AsObject();
        Assert.False(dataFixed["passed"]!.GetValue<bool>());
        Assert.Equal(15, dataFixed["undeclaredNonEmptyChunks"]!.AsArray()[0]!.GetValue<int>());
        MkfFixture.Write(rawDir, "DATA.MKF", BuildMinimalDataChunks());

        // 3. Corrupt MKF header -> fail-closed
        File.WriteAllBytes(Path.Combine(rawDir, "BALL.MKF"), [0x01, 0x02]);
        string corruptReport = Path.Combine(root, "report-corrupt.json");
        var corruptRes = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--output", corruptReport);
        Assert.Equal(1, corruptRes.ExitCode);
        JsonObject corruptJson = JsonNode.Parse(File.ReadAllText(corruptReport))!.AsObject();
        Assert.False(corruptJson["passed"]!.GetValue<bool>());
        Assert.Contains(corruptJson["archiveRegistry"]!.AsArray(), n => n!["fileName"]!.GetValue<string>() == "ball.mkf" && n["status"]!.GetValue<string>() == "Corrupt");

        // 4. Missing required MKF -> fail-closed
        File.Delete(Path.Combine(rawDir, "BALL.MKF"));
        string missingArchiveReport = Path.Combine(root, "report-missing-mkf.json");
        var missingArchRes = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--output", missingArchiveReport);
        Assert.Equal(1, missingArchRes.ExitCode);
        JsonObject missingArchJson = JsonNode.Parse(File.ReadAllText(missingArchiveReport))!.AsObject();
        Assert.False(missingArchJson["passed"]!.GetValue<bool>());
        Assert.Contains(missingArchJson["archiveRegistry"]!.AsArray(), n => n!["fileName"]!.GetValue<string>() == "ball.mkf" && n["status"]!.GetValue<string>() == "Missing");
    }

    [Fact]
    public async Task Audit_campaign_closure_rejects_retired_scope_flag_and_audits_pck_dir_directly()
    {
        var retiredScope = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--scope", "default");
        Assert.Equal(2, retiredScope.ExitCode);

        var (pckDir, assetsFiles) = PackPrepared();
        string pckReportPath = Path.Combine(root, "report-pck.json");
        var pckRes = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--pck-dir", pckDir, "--output", pckReportPath);
        Assert.True(pckRes.ExitCode == 0, $"stdout={pckRes.Stdout}\nstderr={pckRes.Stderr}");
        JsonObject pckJson = JsonNode.Parse(File.ReadAllText(pckReportPath))!.AsObject();
        Assert.True(pckJson["passed"]!.GetValue<bool>());

        // Inject .import residue into pal-assets.pck -> must fail-closed with structural violation
        assetsFiles["res://Assets/World/Tiles.png.import"] = Encoding.UTF8.GetBytes("[remap]\n");
        WriteMinimalGdpc(Path.Combine(pckDir, "pal-assets.pck"), assetsFiles);
        string pckBadReportPath = Path.Combine(root, "report-pck-bad.json");
        var pckBadRes = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--pck-dir", pckDir, "--output", pckBadReportPath);
        Assert.Equal(1, pckBadRes.ExitCode);
        JsonObject pckBadJson = JsonNode.Parse(File.ReadAllText(pckBadReportPath))!.AsObject();
        Assert.False(pckBadJson["passed"]!.GetValue<bool>());
        Assert.Contains(pckBadJson["structuralViolations"]!.AsArray(), v => v!.GetValue<string>().Contains(".import", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Binary_closure_projects_only_valid_message_intervals_and_stores(bool pack)
    {
        CampaignClosureAvailability available = pack
            ? CampaignClosureAuditor.CreatePacksAvailability(PackPrepared().DirectoryPath)
            : CampaignClosureAuditor.CreatePreparedAvailability(preparedDir);
        foreach (int id in new[] { 0, 1, 2, 10, 11, 12 }) Assert.True(available.HasDialogueMessage(id));
        foreach (int id in new[] { -1, 3, 9, 13 }) Assert.False(available.HasDialogueMessage(id));
        Assert.True(available.HasStore(0));
        Assert.True(available.HasStore(5));
        Assert.False(available.HasStore(1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Old_resources_and_export_mirrors_cannot_supply_formal_closure(bool pack)
    {
        File.Delete(Path.Combine(preparedDir, "CampaignData/PalCampaignData.res"));
        File.Delete(Path.Combine(preparedDir, "Dialogue/Dialogue/Language.zh-Hans.res"));
        File.Delete(Path.Combine(preparedDir, "World/Maps/Map-50.res"));
        WriteText(preparedDir, "CampaignData/PalCampaignData.tres", "StoreId = 0");
        WriteText(preparedDir, "Dialogue/Dialogue/Language.zh-Hans.tres", "StartMessageId = 10\nEndMessageId = 12");
        WriteText(preparedDir, "CampaignData/" + CampaignDataExporter.OutputFileName, """{"stores":[{"storeId":0}]}""");
        WriteText(preparedDir, "Dialogue/zh-Hans.json", """{"messages":[{"startMessageId":10,"endMessageId":12}]}""");
        WriteText(preparedDir, "World/maps/50/map.json", "{}");
        string report = Path.Combine(root, "missing.json");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir,
            pack ? "--pck-dir" : "--prepared", pack ? PackPrepared().DirectoryPath : preparedDir, "--output", report);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(3, JsonNode.Parse(File.ReadAllText(report))!["totalMissing"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("wrong-language", "zh-Hans")]
    [InlineData("wrong-type", "PalCampaignData")]
    [InlineData("text", "RSCC")]
    public async Task Both_closure_entries_fail_closed_on_invalid_binary_content(string defect, string diagnostic)
    {
        string path = defect == "wrong-type" ? "CampaignData/PalCampaignData.res" : "Dialogue/Dialogue/Language.zh-Hans.res";
        byte[] bytes = defect switch
        {
            "wrong-language" => GodotBinaryFixture.Dialogue("en"),
            "wrong-type" => GodotBinaryFixture.Dialogue(),
            _ => "StartMessageId = 10\nEndMessageId = 12"u8.ToArray(),
        };
        File.WriteAllBytes(Path.Combine(preparedDir, path), bytes);
        foreach (var (option, location) in BothInputs())
        {
            var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, option, location);
            Assert.Equal(1, result.ExitCode);
            Assert.Contains(diagnostic, result.Stderr);
            Assert.Contains(path, result.Stderr);
            Assert.Contains("make assets-pack", result.Stderr);
            Assert.DoesNotContain("secret-private", result.Stderr);
        }
    }

    private (string DirectoryPath, Dictionary<string, byte[]> Assets) PackPrepared(
        Func<Dictionary<string, byte[]>, Dictionary<string, byte[]>>? rewrite = null)
    {
        // Pack all preparedDir files into canonical dual .pck pair (pal-assets.pck + pal-audio.pck)
        string pckDir = Path.Combine(root, "packs");
        Directory.CreateDirectory(pckDir);
        var assetsFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["res://Assets/Packs/pal-assets.manifest.res"] = GodotBinaryFixture.PackManifest("assets", "raw:sha256-0123456789abcdef"),
        };
        var audioFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["res://Assets/Packs/pal-audio.manifest.res"] = GodotBinaryFixture.PackManifest("audio", "raw:sha256-0123456789abcdef"),
        };
        foreach (string file in Directory.EnumerateFiles(preparedDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(preparedDir, file).Replace('\\', '/');
            string uri = "res://Assets/" + rel;
            byte[] bytes = File.ReadAllBytes(file);
            if (rel.StartsWith("Audio/", StringComparison.OrdinalIgnoreCase))
                audioFiles[uri] = bytes;
            else
                assetsFiles[uri] = bytes;
        }
        if (rewrite is not null)
        {
            assetsFiles = rewrite(assetsFiles);
            audioFiles = rewrite(audioFiles);
        }
        WriteMinimalGdpc(Path.Combine(pckDir, "pal-assets.pck"), assetsFiles);
        WriteMinimalGdpc(Path.Combine(pckDir, "pal-audio.pck"), audioFiles);
        return (pckDir, assetsFiles);
    }

    private static void WriteMinimalGdpc(string path, IReadOnlyDictionary<string, byte[]> files)
    {
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: false);
        bw.Write(Encoding.ASCII.GetBytes("GDPC"));
        bw.Write(3u);
        bw.Write(4u);
        bw.Write(6u);
        bw.Write(0u);
        bw.Write(0u);
        long fileBasePos = fs.Position;
        bw.Write(0UL);
        long dirOffsetPos = fs.Position;
        bw.Write(0UL);
        bw.Write(new byte[64]);
        long fileBase = fs.Position;
        var metadata = new List<(byte[] PathBytes, ulong RelOffset, ulong Size)>();
        foreach (var kv in files)
        {
            ulong relOffset = (ulong)(fs.Position - fileBase);
            bw.Write(kv.Value);
            metadata.Add((Encoding.UTF8.GetBytes(kv.Key), relOffset, (ulong)kv.Value.Length));
        }
        long dirOffset = fs.Position;
        bw.Write((uint)metadata.Count);
        foreach (var item in metadata)
        {
            bw.Write((uint)item.PathBytes.Length);
            bw.Write(item.PathBytes);
            bw.Write(item.RelOffset);
            bw.Write(item.Size);
            bw.Write(new byte[16]);
            bw.Write(0u);
        }
        fs.Seek(fileBasePos, SeekOrigin.Begin);
        bw.Write((ulong)fileBase);
        fs.Seek(dirOffsetPos, SeekOrigin.Begin);
        bw.Write((ulong)dirOffset);
    }

    [Fact]
    public async Task Audit_campaign_closure_requires_binary_FighterSprites_and_does_not_fallback_to_deprecated_SummonSprites()
    {
        // Add a summon magic (type=9, summonEffect=2 -> F.MKF chunk 12) to DATA.MKF
        byte[] magics = new byte[2 * 32];
        WriteWord(magics, 1 * 32 + 2, 9);
        WriteWord(magics, 1 * 32 + 8, 2); // chunk 12
        byte[][] dataWithSummon = BuildMinimalDataChunks();
        dataWithSummon[4] = magics;
        MkfFixture.Write(rawDir, "DATA.MKF", dataWithSummon);

        // Place chunk 12 ONLY in deprecated SummonSprites directory -> must FAIL
        Touch(preparedDir, "SummonSprites/Sprites/12.res");
        string reportFailPath = Path.Combine(root, "report-summon-deprecated.json");
        var failResult = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--output", reportFailPath);
        Assert.Equal(1, failResult.ExitCode);
        JsonObject failJson = JsonNode.Parse(File.ReadAllText(reportFailPath))!.AsObject();
        Assert.False(failJson["passed"]!.GetValue<bool>());

        // A legacy 12.tres cannot satisfy the unified fighter domain either.
        WriteText(preparedDir, "FighterSprites/Sprites/12.tres", "[gd_resource]");
        var legacy = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir);
        Assert.Equal(1, legacy.ExitCode);
        Touch(preparedDir, "FighterSprites/Sprites/12.res");
        string reportPassPath = Path.Combine(root, "report-fighter-unified-res.json");
        var passResult = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--output", reportPassPath);
        Assert.True(passResult.ExitCode == 0, $"stdout={passResult.Stdout}\nstderr={passResult.Stderr}");
        JsonObject passJson = JsonNode.Parse(File.ReadAllText(reportPassPath))!.AsObject();
        Assert.True(passJson["passed"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Audit_campaign_closure_exits_2_on_invalid_arguments_or_scope()
    {
        var missingPrepared = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir);
        Assert.Equal(2, missingPrepared.ExitCode);

        var badScope = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--scope", "bogus");
        Assert.Equal(2, badScope.ExitCode);
    }

    private static byte[][] BuildMinimalDataChunks()
    {
        byte[] stores = new byte[18];
        byte[] enemies = new byte[70];
        byte[] teams = new byte[10];
        byte[] roles = new byte[900];
        for (int r = 0; r < 6; r++)
        {
            WriteWord(roles, (1 * 6 + r) * 2, (ushort)r);
            WriteWord(roles, (2 * 6 + r) * 2, (ushort)(r + 1));
        }
        return
        [
            stores, enemies, teams, roles, new byte[32], new byte[12], new byte[20],
            Array.Empty<byte>(), Array.Empty<byte>(), [1, 2], [1, 2, 3, 4],
            new byte[40], [1, 2], new byte[100], new byte[200]
        ];
    }

    private static readonly byte[] CompressedResource = GodotBinaryFixture.CompressedResource();

    private static void Touch(string dir, string rel)
    {
        string full = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, CompressedResource);
    }

    private static void WriteText(string dir, string rel, string content)
    {
        string full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, new UTF8Encoding(false));
    }

    private static void WriteWord(byte[] buffer, int byteOffset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(byteOffset), value);

    public void Dispose() => fixture.Dispose();
}
