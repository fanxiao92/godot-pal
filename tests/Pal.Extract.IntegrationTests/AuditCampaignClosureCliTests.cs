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
        rawDir = Path.Combine(root, "raw");
        preparedDir = Path.Combine(root, "prepared");
        Directory.CreateDirectory(rawDir);
        Directory.CreateDirectory(preparedDir);

        // Minimal valid 2-scene SSS.MKF + DATA.MKF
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
        MkfFixture.Write(rawDir, "SSS.MKF", eventObjects, scenes, objects, Array.Empty<byte>(), scripts);

        byte[] stores = new byte[18];
        byte[] enemies = new byte[70];
        byte[] teams = new byte[10];
        byte[] roles = new byte[900];
        for (int r = 0; r < 6; r++)
        {
            WriteWord(roles, (1 * 6 + r) * 2, (ushort)r);
            WriteWord(roles, (2 * 6 + r) * 2, (ushort)(r + 1));
        }
        byte[] magics = new byte[32];
        byte[] battleFields = new byte[12];
        byte[] levelUpMagic = new byte[20];
        byte[] battleEffectIndex = new byte[40];
        byte[] enemyPos = new byte[100];
        byte[] levelUpExp = new byte[200];
        MkfFixture.Write(rawDir, "DATA.MKF",
            stores, enemies, teams, roles, magics, battleFields, levelUpMagic,
            Array.Empty<byte>(), Array.Empty<byte>(), Array.Empty<byte>(), [1, 2, 3, 4],
            battleEffectIndex, Array.Empty<byte>(), enemyPos, levelUpExp);

        foreach (int m in new[] { 1, 2, 50 }) Touch(preparedDir, $"World/Maps/Map-{m}.tres");
        foreach (int s in new[] { 1, 2, 3, 4, 5, 6, 10 }) Touch(preparedDir, $"World/Sprites/Sprite-{s}.tres");
        Touch(preparedDir, "World/Palettes/Palette-0.tres");
        Touch(preparedDir, "Cutscenes/Fbp/fbp_0000.res");
        for (int f = 0; f < 6; f++) Touch(preparedDir, $"FighterSprites/Sprites/{f}.res");
        Touch(preparedDir, "EffectSprite/Sprites/10.res");
        WriteText(preparedDir, "CampaignData/PalCampaignData.tres", "[gd_resource type=\"Resource\" format=3]\nStoreId = 0\n");
    }

    [Fact]
    public async Task Audit_campaign_closure_exits_0_and_writes_json_report_on_clean_closure()
    {
        string reportPath = Path.Combine(root, "report.json");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--output", reportPath);

        Assert.True(result.ExitCode == 0, $"stdout={result.Stdout}\nstderr={result.Stderr}");
        Assert.Contains("Campaign Closure Audit: PASS", result.Stdout);
        Assert.True(File.Exists(reportPath));

        JsonObject json = JsonNode.Parse(File.ReadAllText(reportPath))!.AsObject();
        Assert.True(json["passed"]!.GetValue<bool>());
        Assert.Equal(2, json["sceneCount"]!.GetValue<int>());
        Assert.Equal(0, json["totalMissing"]!.GetValue<int>());
    }

    [Fact]
    public async Task Audit_campaign_closure_exits_1_and_reports_missing_when_asset_absent()
    {
        File.Delete(Path.Combine(preparedDir, "World", "Maps", "Map-50.tres"));
        string reportPath = Path.Combine(root, "report-missing.json");
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--output", reportPath);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Campaign Closure Audit: FAIL", result.Stdout);
        JsonObject json = JsonNode.Parse(File.ReadAllText(reportPath))!.AsObject();
        Assert.False(json["passed"]!.GetValue<bool>());
        Assert.Equal(1, json["totalMissing"]!.GetValue<int>());
    }

    [Fact]
    public async Task Audit_campaign_closure_requires_FighterSprites_and_does_not_fallback_to_deprecated_SummonSprites()
    {
        // Add a summon magic (type=9, summonEffect=2 -> F.MKF chunk 12) to DATA.MKF
        byte[] magics = new byte[2 * 32];
        WriteWord(magics, 1 * 32 + 2, 9);
        WriteWord(magics, 1 * 32 + 8, 2); // chunk 12
        byte[] stores = new byte[18];
        byte[] enemies = new byte[70];
        byte[] teams = new byte[10];
        byte[] roles = new byte[900];
        for (int r = 0; r < 6; r++)
        {
            WriteWord(roles, (1 * 6 + r) * 2, (ushort)r);
            WriteWord(roles, (2 * 6 + r) * 2, (ushort)(r + 1));
        }
        byte[] battleFields = new byte[12];
        byte[] levelUpMagic = new byte[20];
        byte[] battleEffectIndex = new byte[40];
        byte[] enemyPos = new byte[100];
        byte[] levelUpExp = new byte[200];
        MkfFixture.Write(rawDir, "DATA.MKF",
            stores, enemies, teams, roles, magics, battleFields, levelUpMagic,
            Array.Empty<byte>(), Array.Empty<byte>(), Array.Empty<byte>(), [1, 2, 3, 4],
            battleEffectIndex, Array.Empty<byte>(), enemyPos, levelUpExp);

        // Place chunk 12 ONLY in deprecated SummonSprites directory -> must FAIL
        Touch(preparedDir, "SummonSprites/Sprites/12.res");
        string reportFailPath = Path.Combine(root, "report-summon-deprecated.json");
        var failResult = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--output", reportFailPath);
        Assert.Equal(1, failResult.ExitCode);
        JsonObject failJson = JsonNode.Parse(File.ReadAllText(reportFailPath))!.AsObject();
        Assert.False(failJson["passed"]!.GetValue<bool>());

        // Place chunk 12 in unified FighterSprites directory (.res) -> must PASS
        Touch(preparedDir, "FighterSprites/Sprites/12.res");
        string reportPassPath = Path.Combine(root, "report-fighter-unified.json");
        var passResult = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir, "--prepared", preparedDir, "--output", reportPassPath);
        Assert.True(passResult.ExitCode == 0, $"stdout={passResult.Stdout}\nstderr={passResult.Stderr}");
        JsonObject passJson = JsonNode.Parse(File.ReadAllText(reportPassPath))!.AsObject();
        Assert.True(passJson["passed"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Audit_campaign_closure_exits_2_on_invalid_arguments()
    {
        var result = await CliProcess.Run(root, "audit-campaign-closure", "--raw", rawDir);
        Assert.Equal(2, result.ExitCode);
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
