using System.Buffers.Binary;
using System.Text.Json;
using Pal.Extract;
using Xunit;

namespace Pal.Prepare.Tests;

[Collection("SharedGameProject")]
public sealed class DialoguePrepareProcessTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pal-dialogue-prepare-" + Guid.NewGuid().ToString("N"));
    private readonly string repo;
    private readonly string output;
    private string Input => Path.Combine(root, "dialogue");
    private string Project => Path.Combine(repo, "src", "Pal.Game");
    private static string Godot => Environment.GetEnvironmentVariable("PAL_TEST_GODOT") ?? throw new InvalidOperationException("Set PAL_TEST_GODOT.");

    public DialoguePrepareProcessTests()
    {
        repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "GodotPal.sln"))) repo = Directory.GetParent(repo)!.FullName;
        output = Path.Combine(Project, "Assets", "PrepareTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(Input, "images"));
    }

    [Fact]
    public async Task Editor_publishes_multiple_rgm_portraits_and_verifies_all_resources()
    {
        WriteDialoguePackage([1, 59, 102], legacySingleOnly: false);
        var result = await Editor("--prepare-input", Input, "--prepare-output", output);
        Assert.True(result.ExitCode == 0, result.Text);
        Assert.Contains("PAL_PREPARE_DIALOGUE_NATIVE", result.Text);
        Assert.Equal(new[]
        {
            "Dialogue/Font.tres",
            "Dialogue/Language.en.tres",
            "Dialogue/Language.zh-Hans.tres",
            "Dialogue/Portrait-001.tres",
            "Dialogue/Portrait-059.tres",
            "Dialogue/Portrait-102.tres",
            "Dialogue/Prompt-00.tres",
            "Dialogue/Prompt-01.tres",
            "Dialogue/Prompt-02.tres",
        }, Files(output));
    }

    [Fact]
    public async Task Editor_remains_compatible_with_legacy_single_portrait_manifest()
    {
        WriteDialoguePackage([59], legacySingleOnly: true);
        var result = await Editor("--prepare-input", Input, "--prepare-output", output);
        Assert.True(result.ExitCode == 0, result.Text);
        Assert.Contains("PAL_PREPARE_DIALOGUE_NATIVE", result.Text);
        Assert.True(File.Exists(Path.Combine(output, "Dialogue", "Portrait-059.tres")));
    }

    [Fact]
    public async Task Editor_rejects_missing_declared_portrait_file()
    {
        WriteDialoguePackage([1, 59], legacySingleOnly: false);
        File.Delete(Path.Combine(Input, "images", "portrait-001.pimg"));
        var result = await Editor("--prepare-input", Input, "--prepare-output", output);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Dialogue native import failed:", result.Text);
        Assert.DoesNotContain("PAL_PREPARE_DIALOGUE_NATIVE", result.Text);
    }

    [Fact]
    public async Task Editor_preserves_unique_status_and_description_glyphs_from_the_four_class_union()
    {
        const string zh = "[BEGIN WORDS]\n36=甲\n[END WORDS]\n[BEGIN MESSAGE] 61\nA药\n[END MESSAGE] 62";
        const string en = "[BEGIN WORDS]\n36=Hero\n[END WORDS]\n[BEGIN MESSAGE] 61\nA\n[END MESSAGE] 62";
        var glyphs = DialogueLanguageExporter.CollectFourClassFontCodepoints(zh, en).Order().Select(cp => cp < 256
            ? new { codepoint = cp, source = "ISO", width = 8, height = 15, rowBytes = 1, bitmap = new string('1', 30) }
            : new { codepoint = cp, source = "Unifont", width = 16, height = 16, rowBytes = 2, bitmap = new string('2', 64) });
        WriteDialoguePackage([59], legacySingleOnly: false, glyphs: glyphs.ToArray(), chineseMessage: "A药");
        var result = await Editor("--prepare-input", Input, "--prepare-output", output);
        Assert.True(result.ExitCode == 0, result.Text);
        Assert.Contains("PAL_PREPARE_DIALOGUE_NATIVE", result.Text);
        var lines = File.ReadAllLines(Path.Combine(output, "Dialogue", "Font.tres"));
        foreach (char ch in "甲吉运A药")
            Assert.Single(lines, line => line == $"Codepoint = {(int)ch}");
    }

    private void WriteDialoguePackage(int[] portraitChunks, bool legacySingleOnly, object[]? glyphs = null, string chineseMessage = "A")
    {
        File.WriteAllText(Path.Combine(Input, "index.json"), JsonSerializer.Serialize(new
        {
            formatVersion = 1,
            defaultLanguage = "zh-Hans",
            languages = new[] { "en", "zh-Hans" },
            messageReferences = "original-start-message-id-and-span",
        }));
        foreach ((string lang, string file) in new[] { ("zh-Hans", "m_chs.slf"), ("en", "m_eng.slf") })
        {
            File.WriteAllText(Path.Combine(Input, lang + ".json"), JsonSerializer.Serialize(new
            {
                formatVersion = 1,
                language = lang,
                source = new { file, sha256 = new string('1', 64) },
                messages = new object[]
                {
                    new
                    {
                        startMessageId = 61,
                        endMessageId = 62,
                        entries = new object[] { new { kind = "text", text = lang == "zh-Hans" ? chineseMessage : "A" } },
                    },
                },
            }));
        }
        File.WriteAllText(Path.Combine(Input, "font.json"), JsonSerializer.Serialize(new
        {
            formatVersion = 1,
            source = new object[]
            {
                new { file = "ascii.h", role = "ISO", sha256 = new string('2', 64) },
                new { file = "fontglyph.h", role = "Unifont", sha256 = new string('3', 64) },
            },
            glyphs = glyphs ?? new object[]
            {
                new { codepoint = (int)'A', source = "ISO", width = 8, height = 15, rowBytes = 1, bitmap = new string('0', 30) },
            },
        }));

        foreach (int chunk in portraitChunks)
            WritePimg(Path.Combine(Input, "images", $"portrait-{chunk:D3}.pimg"), (byte)(chunk & 0xFF));
        for (int frame = 0; frame < 3; frame++)
            WritePimg(Path.Combine(Input, "images", $"prompt-0{frame}.pimg"), (byte)(frame + 1));

        object primary = new { sourceArchive = "RGM.MKF", sourceChunk = portraitChunks.Contains(59) ? 59 : portraitChunks[0], file = $"portrait-{(portraitChunks.Contains(59) ? 59 : portraitChunks[0]):D3}.pimg" };
        object manifest = legacySingleOnly
            ? new
            {
                formatVersion = 1,
                palette = "current-scene-palette",
                sources = new object[]
                {
                    new { file = "RGM.MKF", byteLength = 64, sha256 = new string('4', 64) },
                    new { file = "DATA.MKF", byteLength = 64, sha256 = new string('5', 64) },
                },
                portrait = primary,
                prompt = new { sourceArchive = "DATA.MKF", sourceChunk = 12, frames = new[] { 0, 1, 2 } },
            }
            : new
            {
                formatVersion = 1,
                palette = "current-scene-palette",
                sources = new object[]
                {
                    new { file = "RGM.MKF", byteLength = 64, sha256 = new string('4', 64) },
                    new { file = "DATA.MKF", byteLength = 64, sha256 = new string('5', 64) },
                },
                portrait = primary,
                portraits = portraitChunks.Select(chunk => new { sourceArchive = "RGM.MKF", sourceChunk = chunk, file = $"portrait-{chunk:D3}.pimg" }).ToArray(),
                prompt = new { sourceArchive = "DATA.MKF", sourceChunk = 12, frames = new[] { 0, 1, 2 } },
            };
        File.WriteAllText(Path.Combine(Input, "images", "index.json"), JsonSerializer.Serialize(manifest));
    }

    private static void WritePimg(string path, byte paletteIndex)
    {
        var bytes = new byte[18];
        "PALIMG1\0"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12, 4), 1);
        bytes[16] = paletteIndex;
        bytes[17] = 255;
        File.WriteAllBytes(path, bytes);
    }

    private Task<PrepareProcessRunner.Result> Editor(params string[] args) => PrepareProcessRunner.Run(Godot,
        ["--headless", "--path", Project, "res://Editor/PrepareDialogue.tscn", "--", .. args]);

    private static string[] Files(string directory) => Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
        if (Directory.Exists(output)) Directory.Delete(output, true);
        PrepareProcessRunner.PruneEmptyPrepareParents(Project);
    }
}
