using System.Buffers.Binary;
using System.Text.Json;
using Pal.Extract;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Prepare.Tests;

[Collection("SharedGameProject")]
public sealed class DialoguePrepareProcessTests : IDisposable
{
    private readonly OwnedFixtureDirectory inputs = new();
    private readonly string output;
    private string Input { get; }
    private bool disposed;
    private string Project => Path.Combine(inputs.RepositoryRoot, "src", "Pal.Game");
    private static string Godot => Environment.GetEnvironmentVariable("PAL_TEST_GODOT") ?? throw new InvalidOperationException("Set PAL_TEST_GODOT.");

    public DialoguePrepareProcessTests()
    {
        try
        {
            output = Path.Combine(Project, "Assets", "PrepareTests", Guid.NewGuid().ToString("N"));
            CheckOutputParents();
            Input = inputs.CreateDirectory("dialogue");
            inputs.CreateDirectory("dialogue/images");
        }
        catch (Exception ex)
        {
            inputs.Dispose();
            throw new AggregateException("Failed to initialize dialogue fixtures.", new IOException(ex.GetType().Name));
        }
    }

    [Fact]
    public async Task Fixture_disposes_owned_dialogue_input_and_editor_output()
    {
        WriteDialoguePackage([59], legacySingleOnly: false);
        Assert.True(File.Exists(Path.Combine(Input, "images", "portrait-059.pimg")));
        var result = await Editor("--prepare-input", Input, "--prepare-output", output);
        Assert.True(result.ExitCode == 0, result.Text);
        Assert.True(File.Exists(Path.Combine(output, "Dialogue", "Portrait-059.res")));
        Dispose();
        Assert.False(Directory.Exists(inputs.Root));
        Assert.False(Directory.Exists(output));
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
            "Dialogue/Font.res",
            "Dialogue/Language.en.res",
            "Dialogue/Language.zh-Hans.res",
            "Dialogue/Portrait-001.res",
            "Dialogue/Portrait-059.res",
            "Dialogue/Portrait-102.res",
            "Dialogue/Prompt-00.res",
            "Dialogue/Prompt-01.res",
            "Dialogue/Prompt-02.res",
        }, Files(output));
        foreach (string relative in Files(output))
            Assert.True(File.ReadAllBytes(Path.Combine(output, relative)).AsSpan().StartsWith("RSCC"u8), relative);
    }

    [Fact]
    public async Task Editor_remains_compatible_with_legacy_single_portrait_manifest()
    {
        WriteDialoguePackage([59], legacySingleOnly: true);
        var result = await Editor("--prepare-input", Input, "--prepare-output", output);
        Assert.True(result.ExitCode == 0, result.Text);
        Assert.Contains("PAL_PREPARE_DIALOGUE_NATIVE", result.Text);
        Assert.True(File.Exists(Path.Combine(output, "Dialogue", "Portrait-059.res")));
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
        WriteFourClassPackage();
        var result = await Editor("--prepare-input", Input, "--prepare-output", output);
        Assert.True(result.ExitCode == 0, result.Text);
        Assert.Contains("PAL_PREPARE_DIALOGUE_NATIVE", result.Text);
        var font = GodotBinaryResourceReader.Read(File.ReadAllBytes(Path.Combine(output, "Dialogue", "Font.res")));
        foreach (char ch in "甲吉运A药")
        {
            var glyph = Assert.Single(font.InternalResources, r => r.TryGetInt32("Codepoint", out int cp) && cp == ch);
            Assert.Equal(ch < 256 ? 15 : 32, Assert.IsType<byte[]>(glyph.Properties["Bitmap"].Value).Length);
        }
        foreach (string language in new[] { "zh-Hans", "en" })
        {
            var data = GodotBinaryResourceReader.ReadDialogueLanguage(
                File.ReadAllBytes(Path.Combine(output, "Dialogue", $"Language.{language}.res")));
            Assert.Equal(language, data.Language);
            Assert.Equal(language == "zh-Hans" ? "甲" : "Hero", data.Words[36]);
            var range = Assert.Single(data.MessageRanges);
            Assert.Equal((61, 62), (range.StartMessageId, range.EndMessageId));
            Assert.Equal(language == "zh-Hans" ? "A药" : "A", Assert.Single(range.Entries).Text);
        }
    }

    [Theory]
    [InlineData(0x7532)]
    [InlineData(0x20000)]
    public async Task Editor_rejects_missing_word_only_glyph(int missing)
    {
        WriteFourClassPackage(missing);
        var result = await Editor("--prepare-input", Input, "--prepare-output", output);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"Dialogue native import failed: Dialogue font has no glyph for U+{missing:X4}.", result.Text);
        Assert.DoesNotContain("PAL_PREPARE_DIALOGUE_NATIVE", result.Text);
    }

    private void WriteFourClassPackage(int? missing = null)
    {
        string englishWord = missing == 0x20000 ? "Hero\U00020000" : "Hero";
        const string zh = "[BEGIN WORDS]\n36=甲\n[END WORDS]\n[BEGIN MESSAGE] 61\nA药\n[END MESSAGE] 62";
        string en = $"[BEGIN WORDS]\n36={englishWord}\n[END WORDS]\n[BEGIN MESSAGE] 61\nA\n[END MESSAGE] 62";
        var glyphs = DialogueLanguageExporter.CollectFourClassFontCodepoints(zh, en).Where(cp => cp != missing).Order().Select(cp => cp < 256
            ? new { codepoint = cp, source = "ISO", width = 8, height = 15, rowBytes = 1, bitmap = new string('1', 30) }
            : new { codepoint = cp, source = "Unifont", width = 16, height = 16, rowBytes = 2, bitmap = new string('2', 64) });
        WriteDialoguePackage([59], legacySingleOnly: false, glyphs: glyphs.ToArray(), chineseMessage: "A药", englishWord: englishWord);
    }

    private void WriteDialoguePackage(int[] portraitChunks, bool legacySingleOnly, object[]? glyphs = null, string chineseMessage = "A", string englishWord = "Hero")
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
            var language = JsonSerializer.SerializeToNode(new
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
            })!.AsObject();
            if (glyphs is not null)
                language["words"] = JsonSerializer.SerializeToNode(new[] { new { id = 36, text = lang == "zh-Hans" ? "甲" : englishWord } });
            File.WriteAllText(Path.Combine(Input, lang + ".json"), language.ToJsonString());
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

    private void CheckOutputParents()
    {
        string assets = Path.Combine(Project, "Assets");
        foreach (string path in new[] { Project, assets, Path.Combine(assets, "PrepareTests") })
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Unexpected dialogue output parent link.");
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        var errors = new List<Exception>();
        void Clean(string step, Action action)
        {
            try { action(); }
            catch (Exception ex) { errors.Add(new IOException($"{step}: {ex.GetType().Name}")); }
        }

        Clean("dialogue input", inputs.Dispose);
        Clean("editor output", () =>
        {
            CheckOutputParents();
            try { Directory.Delete(output, recursive: true); }
            catch (DirectoryNotFoundException) { /* The editor may have rejected the input. */ }
        });
        Clean("empty prepare parents", () =>
        {
            CheckOutputParents();
            PrepareProcessRunner.PruneEmptyPrepareParents(Project);
        });
        if (errors.Count != 0) throw new AggregateException("Failed to clean dialogue fixtures.", errors);
    }
}
