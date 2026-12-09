using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Pal.Extract.Tests;

public sealed class AuditCampaignClosureCliTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"pal-audit-closure-cli-{Guid.NewGuid():N}");
    private readonly string rawDir;
    private readonly string preparedDir;

    public AuditCampaignClosureCliTests()
    {
        rawDir = Path.Combine(root, "secret-private-raw");
        preparedDir = Path.Combine(root, "secret-private-prepared");
        Directory.CreateDirectory(rawDir);
        Directory.CreateDirectory(preparedDir);

        // Minimal valid 2-scene SSS.MKF + DATA.MKF + all 15 WIN95 MKFs + m_chs.slf
        byte[] eventObjects = new byte[32];
        WriteWord(eventObjects, 16, 10); // wSpriteNum = 10
        byte[] scenes = new byte[3 * 8]; // 2 scenes + boundary
        WriteWord(scenes, 0, 1);         // scene 1 -> map 1
        WriteWord(scenes, 6, 0);
        WriteWord(scenes, 8, 2);         // scene 2 -> map 2
        WriteWord(scenes, 14, 1);
        WriteWord(scenes, 22, 1);
        byte[] objects = new byte[15 * 14];
        byte[] scripts = new byte[2 * 8];
        WriteWord(scripts, 0, 0x0099);   // changeSceneMap -> map 50
        WriteWord(scripts, 2, 1);
        WriteWord(scripts, 4, 50);
        WriteWord(scripts, 8, 0x0034);   // alchemy -> store 0
        MkfFixture.Write(rawDir, "SSS.MKF", eventObjects, scenes, objects, [0x01, 0x02], scripts);
        MkfFixture.Write(rawDir, "DATA.MKF", BuildMinimalDataChunks());

        // Fixed-structure PAT (9 chunks) and RNG (12 chunks)
        MkfFixture.Write(rawDir, "PAT.MKF", Enumerable.Range(0, 9).Select(i => i == 0 ? new byte[] { 1, 2, 3 } : Array.Empty<byte>()).ToArray());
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
        MkfFixture.Write(rawDir, "MUS.MKF", [Array.Empty<byte>()]);
        MkfFixture.Write(rawDir, "SOUNDS.MKF", [Array.Empty<byte>()]);

        // Core WIN95 companion file
        WriteText(rawDir, "m_chs.slf", "[BEGIN MESSAGE]\n[END MESSAGE]\n");

        foreach (int m in new[] { 1, 2, 50 }) Touch(preparedDir, $"World/Maps/Map-{m}.tres");
        foreach (int s in new[] { 1, 2, 3, 4, 5, 6, 10 }) Touch(preparedDir, $"World/Sprites/Sprite-{s}.tres");
        Touch(preparedDir, "World/Palettes/Palette-0.tres");
        Touch(preparedDir, "Cutscenes/Fbp/fbp_0000.res");
        for (int f = 0; f < 6; f++) Touch(preparedDir, $"FighterSprites/Sprites/{f}.res");
        Touch(preparedDir, "UiSprite/Sprites/9.res");
        Touch(preparedDir, "EffectSprite/Sprites/10.res");
        Touch(preparedDir, "Dialogue/Dialogue/Prompt-00.tres");
        WriteText(preparedDir, "CampaignData/PalCampaignData.tres", "[gd_resource type=\"Resource\" format=3]\nStoreId = 0\n");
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
        Assert.Contains("Campaign Closure Audit (v2, scope=full): PASS", result.Stdout);
        Assert.True(File.Exists(reportPath));

        string rawJsonText = File.ReadAllText(reportPath);
        JsonObject json = JsonNode.Parse(rawJsonText)!.AsObject();
        Assert.Equal(2, json["formatVersion"]!.GetValue<int>());
        Assert.Equal("full", json["scope"]!.GetValue<string>());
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

    [Fact]
    public async Task Audit_campaign_closure_exits_1_and_reports_missing_when_asset_absent()
    {
        File.Delete(Path.Combine(preparedDir, "World", "Maps", "Map-50.tres"));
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

        // Pack all preparedDir files into canonical dual .pck pair (pal-assets.pck + pal-audio.pck)
        string pckDir = Path.Combine(root, "packs");
        Directory.CreateDirectory(pckDir);
        var assetsFiles = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["res://Assets/Pal/Packs/pal-assets.manifest.tres"] = Encoding.UTF8.GetBytes(
                "[gd_resource type=\"Resource\" script_class=\"PalAssetPackManifest\" format=3]\n[resource]\nPackKind = \"assets\"\nPrepareSignature = \"raw:sha256-0123456789abcdef\"\n"),
        };
        var audioFiles = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["res://Assets/Pal/Packs/pal-audio.manifest.tres"] = Encoding.UTF8.GetBytes(
                "[gd_resource type=\"Resource\" script_class=\"PalAssetPackManifest\" format=3]\n[resource]\nPackKind = \"audio\"\nPrepareSignature = \"raw:sha256-0123456789abcdef\"\n"),
        };
        foreach (string file in Directory.EnumerateFiles(preparedDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(preparedDir, file).Replace('\\', '/');
            string uri = "res://Assets/Pal/" + rel;
            byte[] bytes = File.ReadAllBytes(file);
            if (rel.StartsWith("Audio/", StringComparison.OrdinalIgnoreCase))
                audioFiles[uri] = bytes;
            else
                assetsFiles[uri] = bytes;
        }
        WriteMinimalGdpc(Path.Combine(pckDir, "pal-assets.pck"), assetsFiles);
        WriteMinimalGdpc(Path.Combine(pckDir, "pal-audio.pck"), audioFiles);

        string pckReportPath = Path.Combine(root, "report-pck.json");
        var pckRes = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--pck-dir", pckDir, "--output", pckReportPath);
        Assert.True(pckRes.ExitCode == 0, $"stdout={pckRes.Stdout}\nstderr={pckRes.Stderr}");
        JsonObject pckJson = JsonNode.Parse(File.ReadAllText(pckReportPath))!.AsObject();
        Assert.True(pckJson["passed"]!.GetValue<bool>());

        // Inject .import residue into pal-assets.pck -> must fail-closed with structural violation
        assetsFiles["res://Assets/Pal/World/Tiles.png.import"] = Encoding.UTF8.GetBytes("[remap]\n");
        WriteMinimalGdpc(Path.Combine(pckDir, "pal-assets.pck"), assetsFiles);
        string pckBadReportPath = Path.Combine(root, "report-pck-bad.json");
        var pckBadRes = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--pck-dir", pckDir, "--output", pckBadReportPath);
        Assert.Equal(1, pckBadRes.ExitCode);
        JsonObject pckBadJson = JsonNode.Parse(File.ReadAllText(pckBadReportPath))!.AsObject();
        Assert.False(pckBadJson["passed"]!.GetValue<bool>());
        Assert.Contains(pckBadJson["structuralViolations"]!.AsArray(), v => v!.GetValue<string>().Contains(".import", StringComparison.OrdinalIgnoreCase));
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
    public async Task Audit_campaign_closure_requires_FighterSprites_accepts_res_or_tres_and_does_not_fallback_to_deprecated_SummonSprites()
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

        // Place chunk 12 in unified FighterSprites directory (.tres) and switch 0.res -> 0.tres -> must PASS
        File.Delete(Path.Combine(preparedDir, "FighterSprites", "Sprites", "0.res"));
        Touch(preparedDir, "FighterSprites/Sprites/0.tres");
        Touch(preparedDir, "FighterSprites/Sprites/12.tres");
        string reportPassPath = Path.Combine(root, "report-fighter-unified-tres.json");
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

    private static void Touch(string dir, string rel) => WriteText(dir, rel, "stub\n");

    private static void WriteText(string dir, string rel, string content)
    {
        string full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, new UTF8Encoding(false));
    }

    private static void WriteWord(byte[] buffer, int byteOffset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(byteOffset), value);

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
