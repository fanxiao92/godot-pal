using System.Buffers.Binary;
using System.Text;
using Pal.Extract;
using Xunit;

namespace Pal.Prepare.Tests;

// Process-level contracts for full-campaign data preparation (M10-A1):
// verifies synthetic campaign JSON -> PalCampaignData.tres round-trip and verifies existing battle slices still load.
public sealed class CampaignDataPrepareProcessTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pal-campaign-data-process-" + Guid.NewGuid().ToString("N"));
    private readonly string repo;
    private readonly string output;
    private string RawDir => Path.Combine(root, "raw");
    private string Input => Path.Combine(root, "campaign-input");
    private string Source => Path.Combine(Input, CampaignDataExporter.OutputFileName);
    private string Project => Path.Combine(repo, "src", "Pal.Game");
    private static string Godot => Environment.GetEnvironmentVariable("PAL_TEST_GODOT") ?? throw new InvalidOperationException("Set PAL_TEST_GODOT.");
    private const string Marker = "PAL_PREPARE_CAMPAIGN_DATA:PalCampaignData.tres";

    public CampaignDataPrepareProcessTests()
    {
        repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "GodotPal.sln"))) repo = Directory.GetParent(repo)!.FullName;
        output = Path.Combine(Project, "Assets", "PrepareTests", "Campaign-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(RawDir);
        WriteSyntheticRawArchives(RawDir);
        CampaignDataExporter.Export(RawDir, Input);
    }

    [Theory]
    [InlineData("wrapper")]
    [InlineData("editor")]
    public async Task Synthetic_campaign_data_roundtrips_to_native_tres_with_six_roles_alchemy_and_words(string entry)
    {
        byte[] before = File.ReadAllBytes(Source);
        var result = entry == "wrapper"
            ? await Wrapper("-InputPath", Input, "-OutputPath", output, "-GodotPath", Godot)
            : await Editor("--campaign-input", Input, "--campaign-output", output);
        Assert.True(result.ExitCode == 0, result.Text);
        Assert.Contains(Marker, result.Text);

        string destination = Path.Combine(output, "PalCampaignData.tres");
        Assert.True(File.Exists(destination));
        string tres = File.ReadAllText(destination);
        Assert.Contains("script_class=\"PalCampaignData\"", tres);
        Assert.Contains("Profile = \"faithful-campaign\"", tres);
        Assert.Contains("RoleId = 5", tres);
        Assert.Contains("AttackStrength = 222", tres);
        Assert.Contains("CollectValue = 6", tres);
        Assert.Contains("Gai Luojiao", tres);
        Assert.Single(Directory.GetFileSystemEntries(output));
        Assert.Equal(before, File.ReadAllBytes(Source));
    }

    [Fact]
    public async Task Existing_battle_slice_still_prepares_cleanly_alongside_campaign_data()
    {
        var campaignResult = await Editor("--campaign-input", Input, "--campaign-output", output);
        Assert.True(campaignResult.ExitCode == 0, campaignResult.Text);
        Assert.Contains(Marker, campaignResult.Text);

        string battleInput = Path.Combine(root, "battle-slice-in");
        string battleOutput = Path.Combine(Project, "Assets", "PrepareTests", "BattleSlice-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(battleInput);
        File.Copy(Path.Combine(repo, "tests", "Fixtures", "ModernBattleData", "battle-data.json"), Path.Combine(battleInput, "battle-data.json"));
        try
        {
            var battleResult = await PrepareProcessRunner.Run(Godot,
                ["--headless", "--path", Project, "res://Editor/PrepareBattleData.tscn", "--", "--battle-input", battleInput, "--battle-output", battleOutput]);
            Assert.True(battleResult.ExitCode == 0, battleResult.Text);
            Assert.Contains("PAL_PREPARE_BATTLE_DATA:BattleContent.tres", battleResult.Text);
            Assert.True(File.Exists(Path.Combine(battleOutput, "BattleContent.tres")));
        }
        finally
        {
            if (Directory.Exists(battleOutput)) Directory.Delete(battleOutput, true);
        }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("timeout")]
    public async Task Wrapper_rejects_invalid_arguments_with_exit_two_before_tool_resolution(string kind)
    {
        string[] args = kind switch
        {
            "missing" => ["-InputPath", Input],
            "duplicate" => ["-InputPath", Input, "-InputPath", Input, "-OutputPath", output],
            "unknown" => ["-InputPath", Input, "-OutputPath", output, "-Unknown", "value"],
            _ => ["-InputPath", Input, "-OutputPath", output, "-TimeoutSeconds", "601"]
        };
        var result = await Wrapper(args);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Prepare-CampaignData argument error:", result.Text);
        Assert.DoesNotContain(Marker, result.Text);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public async Task Editor_rejects_malformed_json_without_partial_publication()
    {
        File.WriteAllText(Source, "{");
        Directory.CreateDirectory(output);
        var result = await Editor("--campaign-input", Input, "--campaign-output", output);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Campaign data native import failed:", result.Text);
        Assert.DoesNotContain(Marker, result.Text);
        Assert.Empty(Directory.GetFileSystemEntries(output));
    }

    private Task<PrepareProcessRunner.Result> Editor(params string[] args) => PrepareProcessRunner.Run(Godot,
        ["--headless", "--path", Project, "res://Editor/PrepareCampaignData.tscn", "--", .. args]);

    private Task<PrepareProcessRunner.Result> Wrapper(params string[] args) => PrepareProcessRunner.Run("pwsh",
        ["-NoProfile", "-NonInteractive", "-File", Path.Combine(repo, "scripts", "Prepare-CampaignData.ps1"), .. args]);

    private static void WriteSyntheticRawArchives(string dir)
    {
        byte[] objects = new byte[15 * 14];
        WriteWord(objects, 7 * 7 + 0, 51);
        WriteWord(objects, 7 * 7 + 1, 250);
        WriteMkf(Path.Combine(dir, "SSS.MKF"), new byte[32], new byte[8], objects, Array.Empty<byte>(), new byte[8]);

        byte[] stores = new byte[2 * 18];
        WriteWord(stores, 0, 7);
        byte[] enemies = new byte[2 * 70];
        WriteWord(enemies, 34, 6); // collectValue
        byte[] teams = new byte[2 * 10];
        WriteWord(teams, 0, 8);
        byte[] roles = new byte[900];
        for (int r = 0; r < 6; r++)
        {
            WriteWord(roles, 18 + r, (ushort)(r + 1));
            WriteWord(roles, 66 + r, 7); // non-zero equipment
        }
        WriteWord(roles, 102 + 5, 222); // role 5 attackStrength
        byte[] magics = new byte[2 * 32];
        byte[] battleFields = new byte[2 * 12];
        byte[] levelUpMagic = new byte[2 * 20];
        byte[] battleEffectIndex = new byte[40];
        byte[] enemyPos = new byte[100];
        byte[] levelUpExp = new byte[200];
        WriteWord(levelUpExp, 99, 32000);

        WriteMkf(Path.Combine(dir, "DATA.MKF"),
            stores, enemies, teams, roles, magics, battleFields, levelUpMagic,
            Array.Empty<byte>(), Array.Empty<byte>(), Array.Empty<byte>(), Array.Empty<byte>(),
            battleEffectIndex, Array.Empty<byte>(), enemyPos, levelUpExp);

        File.WriteAllText(Path.Combine(dir, "m_chs.slf"), "[BEGIN WORDS]\n1=李逍遥\n6=盖罗娇\n[END WORDS]\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(dir, "m_eng.slf"), "[BEGIN WORDS]\n1=Li Xiaoyao\n6=Gai Luojiao\n[END WORDS]\n", new UTF8Encoding(false));
    }

    private static void WriteMkf(string path, params byte[][] chunks)
    {
        int headerSize = (chunks.Length + 1) * 4;
        int totalSize = headerSize + chunks.Sum(c => c.Length);
        byte[] bytes = new byte[totalSize];
        int offset = headerSize;
        for (int i = 0; i < chunks.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), (uint)offset);
            chunks[i].CopyTo(bytes, offset);
            offset += chunks[i].Length;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(chunks.Length * 4), (uint)offset);
        File.WriteAllBytes(path, bytes);
    }

    private static void WriteWord(byte[] buffer, int wordIndex, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(wordIndex * 2), value);

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
        if (File.Exists(output)) File.Delete(output);
        if (Directory.Exists(output)) Directory.Delete(output, true);
    }
}
