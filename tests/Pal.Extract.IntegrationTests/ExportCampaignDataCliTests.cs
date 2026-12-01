using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Pal.Extract.Tests;

public sealed class ExportCampaignDataCliTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"pal-export-campaign-{Guid.NewGuid():N}");
    private readonly string input;
    private readonly string output;

    public ExportCampaignDataCliTests()
    {
        input = Path.Combine(root, "input");
        output = Path.Combine(root, "campaign");
        Directory.CreateDirectory(input);

        // 15 WIN95 object records (210 bytes; 210 % 14 == 0, 210 % 12 != 0 -> Win95)
        byte[] objects = new byte[15 * 14];
        WriteWord(objects, 7 * 7 + 0, 42); // item bitmap
        WriteWord(objects, 7 * 7 + 1, 150); // item price
        byte[] scripts = new byte[8];
        MkfFixture.Write(input, "SSS.MKF", new byte[32], new byte[8], objects, Array.Empty<byte>(), scripts);

        // 2 stores (including store 0 alchemy), 2 enemies, 2 teams, 6-role player-roles with role 5 non-zero equip
        byte[] stores = new byte[2 * 18];
        WriteWord(stores, 0, 7);
        byte[] enemies = new byte[2 * 70];
        WriteWord(enemies, 34, 5); // collectValue
        byte[] teams = new byte[2 * 10];
        WriteWord(teams, 0, 8);
        byte[] roles = new byte[900];
        for (int r = 0; r < 6; r++)
        {
            WriteWord(roles, 18 + r, (ushort)(r + 1)); // nameWord 1..6
            WriteWord(roles, 66 + r, 7);               // non-zero initial equipment slot 0
        }
        WriteWord(roles, 36 + 5, 18); // role 5 level = 18
        byte[] magics = new byte[2 * 32];
        byte[] battleFields = new byte[2 * 12];
        byte[] levelUpMagic = new byte[2 * 20];
        byte[] battleEffectIndex = new byte[40];
        byte[] enemyPos = new byte[100];
        byte[] levelUpExp = new byte[200];
        WriteWord(levelUpExp, 99, 32000);

        MkfFixture.Write(input, "DATA.MKF",
            stores, enemies, teams, roles, magics, battleFields, levelUpMagic,
            Array.Empty<byte>(), Array.Empty<byte>(), Array.Empty<byte>(), Array.Empty<byte>(),
            battleEffectIndex, Array.Empty<byte>(), enemyPos, levelUpExp);

        File.WriteAllText(Path.Combine(input, "m_chs.slf"), "[BEGIN WORDS]\n1=李逍遥\n6=盖罗娇\n[END WORDS]\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(input, "m_eng.slf"), "[BEGIN WORDS]\n1=Li Xiaoyao\n6=Gai Luojiao\n[END WORDS]\n", new UTF8Encoding(false));
        byte[] wordDat = new byte[10];
        Encoding.ASCII.GetBytes("Herb      ").CopyTo(wordDat, 0);
        File.WriteAllBytes(Path.Combine(input, "WORD.DAT"), wordDat);
    }

    [Fact]
    public async Task Export_campaign_data_writes_valid_campaign_json_with_six_roles_and_words()
    {
        var result = await CliProcess.Run(root, "export-campaign-data", "--input", input, "--output", output);
        Assert.True(result.ExitCode == 0, result.Stderr);
        string file = Path.Combine(output, CampaignDataExporter.OutputFileName);
        Assert.True(File.Exists(file));

        JsonObject doc = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        CampaignDataExporter.ValidateDocument(doc);
        Assert.Equal(6, doc["roles"]!.AsArray().Count);
        Assert.Equal(18, doc["roles"]![5]!["level"]!.GetValue<int>());
        Assert.Equal(7, doc["roles"]![5]!["equipment"]![0]!.GetValue<int>());
        Assert.Equal(7, doc["stores"]![0]!["items"]![0]!.GetValue<int>());
        Assert.Equal(5, doc["enemies"]![0]!["collectValue"]!.GetValue<int>());
        Assert.Equal("盖罗娇", doc["words"]!["zhHans"]![1]!["text"]!.GetValue<string>());
        Assert.Equal("Gai Luojiao", doc["words"]!["en"]![1]!["text"]!.GetValue<string>());
        Assert.Equal("Herb", doc["words"]!["wordDat"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task Export_campaign_data_rejects_invalid_args_and_nonempty_output()
    {
        var badArgs = await CliProcess.Run(root, "export-campaign-data", "--input", input);
        Assert.Equal(2, badArgs.ExitCode);

        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "keep.txt"), "keep");
        var collision = await CliProcess.Run(root, "export-campaign-data", "--input", input, "--output", output);
        Assert.Equal(1, collision.ExitCode);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(output, "keep.txt")));
    }

    private static void WriteWord(byte[] buffer, int wordIndex, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(wordIndex * 2), value);

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
