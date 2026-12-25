using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using Pal.Extract;
using Xunit;

namespace Pal.Prepare.Tests;

// Process-level contracts for full-campaign data preparation (M10-A1):
// verifies synthetic campaign JSON -> PalCampaignData.res round-trip and verifies existing battle slices still load.
[Collection("SharedGameProject")]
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
    private const string Marker = "PAL_PREPARE_CAMPAIGN_DATA:PalCampaignData.res";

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
    public async Task Synthetic_campaign_data_roundtrips_to_compressed_res_with_six_roles_alchemy_and_words(string entry)
    {
        byte[] before = File.ReadAllBytes(Source);
        var result = entry == "wrapper"
            ? await Wrapper("--input", Input, "--output", output, "--godot-path", Godot)
            : await Editor("--campaign-input", Input, "--campaign-output", output);
        Assert.True(result.ExitCode == 0, result.Text);
        Assert.Contains(Marker, result.Text);

        string destination = Path.Combine(output, "PalCampaignData.res");
        Assert.True(File.Exists(destination));
        byte[] bytes = File.ReadAllBytes(destination);
        Assert.True(bytes.AsSpan().StartsWith("RSCC"u8));
        var stores = GodotBinaryResourceReader.ReadCampaignStores(bytes);
        Assert.Equal(0, stores[0].StoreId);
        Assert.Equal(7, stores[0].Items[0]);
        var campaign = GodotBinaryResourceReader.Read(bytes);
        Assert.True(campaign.MainResource.TryGetString("Profile", out string profile));
        Assert.Equal("faithful-campaign", profile);
        Assert.True(campaign.MainResource.Properties["Roles"].TryGetArray(out var roles));
        Assert.Equal(6, roles.Count);
        var role = Assert.Single(campaign.InternalResources, r => r.TryGetInt32("RoleId", out int id) && id == 5);
        Assert.True(role.TryGetInt32("AttackStrength", out int attack));
        Assert.Equal(222, attack);
        Assert.Contains(campaign.InternalResources, r => r.TryGetInt32("CollectValue", out int value) && value == 6);
        foreach (var (field, expected) in new[] { ("WordsEn", "Gai Luojiao"), ("WordsZhHans", "盖罗娇") })
        {
            Assert.True(campaign.MainResource.Properties[field].TryGetDictionary(out var words));
            var wordEntry = Assert.Single(words, pair => pair.Key.TryGetInt32(out int id) && id == 6);
            Assert.Equal(expected, wordEntry.Value.Value);
        }
        Assert.Single(Directory.GetFileSystemEntries(output));
        Assert.Equal(before, File.ReadAllBytes(Source));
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
            "missing" => ["--input", Input],
            "duplicate" => ["--input", Input, "--input", Input, "--output", output],
            "unknown" => ["--input", Input, "--output", output, "--unknown", "value"],
            _ => ["--input", Input, "--output", output, "--timeout-seconds", "601"]
        };
        var result = await Wrapper(args);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("argument error:", result.Text);
        Assert.DoesNotContain(Marker, result.Text);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public async Task Wrapper_keeps_a_separate_error_summary_for_each_duplicate_input_invocation()
    {
        async Task<string> RejectDuplicateInput()
        {
            var result = await Wrapper("--input", Input, "--input", Input, "--output", output, "--json");
            Assert.Equal(2, result.ExitCode);
            Assert.True(result.Text.Contains("Prepare argument error:", StringComparison.Ordinal));
            Assert.False(result.Text.Contains(Marker, StringComparison.Ordinal));
            Assert.False(Directory.Exists(output));

            const string prefix = "PAL_SUMMARY_JSON=";
            string line = result.Text.Split('\n', StringSplitOptions.TrimEntries)
                .Single(line => line.StartsWith(prefix, StringComparison.Ordinal));
            return line[prefix.Length..];
        }

        string first = await RejectDuplicateInput();
        string second = await RejectDuplicateInput();
        // Check the child-reported invocation IDs, not whether the calls landed in the same second.
        Assert.NotEqual(ReadInvocationId(first), ReadInvocationId(second));

        static Guid ReadInvocationId(string path)
        {
            Assert.True(File.Exists(path));
            var summary = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            Assert.Equal("assets prepare", summary["command"]!.GetValue<string>());
            Assert.Equal("error", summary["status"]!.GetValue<string>());
            Assert.True(Guid.TryParseExact(Path.GetFileName(Path.GetDirectoryName(path)), "N", out var id));
            return id;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Editor_rejects_missing_team_object_before_publishing_even_with_a_live_template(bool truncate)
    {
        var document = JsonNode.Parse(File.ReadAllText(Source))!.AsObject();
        var objects = document["objects"]!.AsArray();
        if (truncate)
            while (objects.Count > 8) objects.RemoveAt(objects.Count - 1);
        else
            objects.RemoveAt(8);
        File.WriteAllText(Source, document.ToJsonString());
        Directory.CreateDirectory(output);

        var result = await Editor("--campaign-input", Input, "--campaign-output", output);
        Assert.True(result.ExitCode == 1, result.Text);
        Assert.Contains("Enemy team 0 slot 0 references missing object 8.", result.Text);
        Assert.DoesNotContain(Marker, result.Text);
        Assert.Empty(Directory.GetFileSystemEntries(output));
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

    private Task<PrepareProcessRunner.Result> Wrapper(params string[] args) => PrepareProcessRunner.RunPalCli(
        ["assets", "prepare", "--domain", "campaign-data", "--repo-root", repo, .. args]);

    private static void WriteSyntheticRawArchives(string dir)
    {
        byte[] objects = new byte[15 * 14];
        WriteWord(objects, 7 * 7 + 0, 51);
        WriteWord(objects, 7 * 7 + 1, 250);
        WriteMkf(Path.Combine(dir, "SSS.MKF"), new byte[32], new byte[8], objects, Array.Empty<byte>(), new byte[8]);

        byte[] stores = new byte[2 * 18];
        WriteWord(stores, 0, 7);
        byte[] enemies = new byte[9 * 70];
        WriteWord(enemies, 11, 75); // object 8 names template 0
        WriteWord(enemies, 8 * 35 + 11, 40); // same-number template must not substitute for object 8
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
        PrepareProcessRunner.PruneEmptyPrepareParents(Project);
    }
}
