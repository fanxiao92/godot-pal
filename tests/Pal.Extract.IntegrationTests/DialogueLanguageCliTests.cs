using System.Text.Json;
using Xunit;

namespace Pal.Extract.Tests;

public class DialogueLanguageCliTests
{
    [Fact]
    public async Task Extract_dialogue_preserves_each_language_message_range_blank_entries_and_clear_controls()
    {
        string root = Path.Combine(Path.GetTempPath(), $"pal-dialogue-{Guid.NewGuid():N}");
        string input = Path.Combine(root, "input");
        string output = Path.Combine(root, "output");
        string reference = Path.Combine(root, "reference");
        Directory.CreateDirectory(input);
        WriteReference(reference);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(input, "m_chs.slf"),
                "[BEGIN SETTING]\nUseISOFont=1\n[END SETTING]\n[BEGIN MESSAGE] 61\nline one\n\n[CLEAR MESSAGE]\nline two\n[END MESSAGE] 62\n", new System.Text.UTF8Encoding(false));
            await File.WriteAllTextAsync(Path.Combine(input, "m_eng.slf"),
                "[BEGIN MESSAGE] 61\nfirst\nsecond\n[END MESSAGE] 62\n", new System.Text.UTF8Encoding(false));
            WriteDialogueArchives(input);

            var result = await CliProcess.Run(root, ["extract-dialogue", "--input", input, "--reference", reference, "--output", output]);

            Assert.Equal(0, result.ExitCode);
            Assert.Empty(result.Stderr);
            Assert.Empty(result.Stdout);
            using var chinese = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "zh-Hans.json")));
            using var english = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "en.json")));
            Assert.Equal("zh-Hans", chinese.RootElement.GetProperty("language").GetString());
            Assert.Equal("en", english.RootElement.GetProperty("language").GetString());
            var zhBlock = Assert.Single(chinese.RootElement.GetProperty("messages").EnumerateArray());
            Assert.Equal(61, zhBlock.GetProperty("startMessageId").GetInt32());
            Assert.Equal(62, zhBlock.GetProperty("endMessageId").GetInt32());
            var entries = zhBlock.GetProperty("entries").EnumerateArray().ToArray();
            Assert.Equal(4, entries.Length);
            Assert.Equal("text", entries[0].GetProperty("kind").GetString());
            Assert.Equal("line one", entries[0].GetProperty("text").GetString());
            Assert.Equal(string.Empty, entries[1].GetProperty("text").GetString());
            Assert.Equal("clear", entries[2].GetProperty("kind").GetString());
            Assert.Equal("line two", entries[3].GetProperty("text").GetString());
            Assert.Equal(2, Assert.Single(english.RootElement.GetProperty("messages").EnumerateArray())
                .GetProperty("entries").GetArrayLength());
            Assert.Equal(18, new FileInfo(Path.Combine(output, "images", "portrait-059.pimg")).Length);
            Assert.Equal(18, new FileInfo(Path.Combine(output, "images", "prompt-00.pimg")).Length);
            Assert.Equal(18, new FileInfo(Path.Combine(output, "images", "prompt-01.pimg")).Length);
            Assert.Equal(18, new FileInfo(Path.Combine(output, "images", "prompt-02.pimg")).Length);
            using var imageIndex = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "images", "index.json")));
            Assert.Equal(new[] { 0, 1, 2 }, imageIndex.RootElement.GetProperty("prompt").GetProperty("frames").EnumerateArray().Select(value => value.GetInt32()));
            using var font = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "font.json")));
            var isoGlyph = Assert.Single(font.RootElement.GetProperty("glyphs").EnumerateArray()
                .Where(glyph => glyph.GetProperty("codepoint").GetInt32() == 'l'));
            Assert.Equal("ISO", isoGlyph.GetProperty("source").GetString());
            Assert.Equal(8, isoGlyph.GetProperty("width").GetInt32());
            Assert.Equal(15, isoGlyph.GetProperty("height").GetInt32());

            // Verify 4-class union: printable ASCII 0x20..0x7E + desktop extension UI codepoints are present
            var exportedCodepoints = font.RootElement.GetProperty("glyphs").EnumerateArray()
                .Select(glyph => glyph.GetProperty("codepoint").GetInt32())
                .ToHashSet();
            for (int cp = 0x20; cp <= 0x7E; cp++)
                Assert.Contains(cp, exportedCodepoints);
            Assert.Contains('音', exportedCodepoints);
            Assert.Contains('量', exportedCodepoints);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Extract_dialogue_rejects_missing_or_malformed_language_content_without_fallback()
    {
        string root = Path.Combine(Path.GetTempPath(), $"pal-dialogue-{Guid.NewGuid():N}");
        string input = Path.Combine(root, "input");
        string reference = Path.Combine(root, "reference");
        Directory.CreateDirectory(input);
        WriteReference(reference);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(input, "m_chs.slf"), "[BEGIN MESSAGE] 61\ntext\n[END MESSAGE] 62\n");
            WriteDialogueArchives(input);
            var missing = await CliProcess.Run(root, ["extract-dialogue", "--input", input, "--reference", reference, "--output", Path.Combine(root, "missing")]);
            Assert.Equal(1, missing.ExitCode);
            Assert.Contains("m_eng.slf", missing.Stderr);
            Assert.Empty(missing.Stdout);
            Assert.False(Directory.Exists(Path.Combine(root, "missing")));

            await File.WriteAllTextAsync(Path.Combine(input, "m_eng.slf"), "[BEGIN MESSAGE] 61\ninvalid\n[END MESSAGE] 60\n");
            var malformed = await CliProcess.Run(root, ["extract-dialogue", "--input", input, "--reference", reference, "--output", Path.Combine(root, "invalid")]);
            Assert.Equal(1, malformed.ExitCode);
            Assert.Contains("range", malformed.Stderr, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(malformed.Stdout);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Extract_dialogue_exports_all_non_empty_rgm_portraits_and_rejects_empty_or_corrupt_rgm()
    {
        string root = Path.Combine(Path.GetTempPath(), $"pal-dialogue-rgm-{Guid.NewGuid():N}");
        string input = Path.Combine(root, "input");
        string output = Path.Combine(root, "output");
        string reference = Path.Combine(root, "reference");
        Directory.CreateDirectory(input);
        WriteReference(reference);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(input, "m_chs.slf"), "[BEGIN MESSAGE] 61\nline\n[END MESSAGE] 62\n", new System.Text.UTF8Encoding(false));
            await File.WriteAllTextAsync(Path.Combine(input, "m_eng.slf"), "[BEGIN MESSAGE] 61\nline\n[END MESSAGE] 62\n", new System.Text.UTF8Encoding(false));

            // Multi-chunk RGM: empty chunk 0, valid chunks 1, 59, 102, empty chunk 103.
            var rgmChunks = Enumerable.Range(0, 104).Select(_ => Array.Empty<byte>()).ToArray();
            rgmChunks[1] = [1, 0, 1, 0, 1, 3];
            rgmChunks[59] = [1, 0, 1, 0, 1, 5];
            rgmChunks[102] = [2, 0, 1, 0, 2, 7, 9];
            MkfFixture.Write(input, "RGM.MKF", rgmChunks);
            var dataChunks = Enumerable.Range(0, 13).Select(_ => Array.Empty<byte>()).ToArray();
            dataChunks[12] = [3, 0, 3, 0, 6, 0, 1, 0, 1, 0, 1, 7, 1, 0, 1, 0, 1, 8];
            MkfFixture.Write(input, "DATA.MKF", dataChunks);

            var result = await CliProcess.Run(root, ["extract-dialogue", "--input", input, "--reference", reference, "--output", output]);
            Assert.True(result.ExitCode == 0, result.Stderr);
            Assert.True(File.Exists(Path.Combine(output, "images", "portrait-001.pimg")));
            Assert.True(File.Exists(Path.Combine(output, "images", "portrait-059.pimg")));
            Assert.True(File.Exists(Path.Combine(output, "images", "portrait-102.pimg")));
            Assert.False(File.Exists(Path.Combine(output, "images", "portrait-000.pimg")));
            Assert.False(File.Exists(Path.Combine(output, "images", "portrait-103.pimg")));

            using var imageIndex = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "images", "index.json")));
            Assert.Equal(59, imageIndex.RootElement.GetProperty("portrait").GetProperty("sourceChunk").GetInt32());
            var portraits = imageIndex.RootElement.GetProperty("portraits").EnumerateArray().ToArray();
            Assert.Equal([1, 59, 102], portraits.Select(p => p.GetProperty("sourceChunk").GetInt32()).ToArray());
            Assert.Equal(["portrait-001.pimg", "portrait-059.pimg", "portrait-102.pimg"],
                portraits.Select(p => p.GetProperty("file").GetString()!).ToArray());

            // Empty RGM (no valid portrait chunks) fails cleanly.
            MkfFixture.Write(input, "RGM.MKF", Array.Empty<byte>(), Array.Empty<byte>());
            var emptyResult = await CliProcess.Run(root, ["extract-dialogue", "--input", input, "--reference", reference, "--output", Path.Combine(root, "empty-out")]);
            Assert.Equal(1, emptyResult.ExitCode);
            Assert.Contains("RGM.MKF", emptyResult.Stderr);

            // Corrupt RGM chunk reports chunk index diagnostic.
            MkfFixture.Write(input, "RGM.MKF", Array.Empty<byte>(), new byte[] { 0xFF, 0xFF });
            var corruptResult = await CliProcess.Run(root, ["extract-dialogue", "--input", input, "--reference", reference, "--output", Path.Combine(root, "corrupt-out")]);
            Assert.Equal(1, corruptResult.ExitCode);
            Assert.Contains("RGM.MKF: chunk 1", corruptResult.Stderr);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Extract_dialogue_exports_four_class_glyph_union_including_words_section()
    {
        string root = Path.Combine(Path.GetTempPath(), $"pal-dialogue-union-{Guid.NewGuid():N}");
        string input = Path.Combine(root, "input");
        string output = Path.Combine(root, "output");
        string reference = Path.Combine(root, "reference");
        Directory.CreateDirectory(input);
        WriteReference(reference);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(input, "m_chs.slf"),
                "[BEGIN WORDS]\n10=劍\n[END WORDS]\n[BEGIN MESSAGE] 61\n俠\n[END MESSAGE] 62\n",
                new System.Text.UTF8Encoding(false));
            await File.WriteAllTextAsync(Path.Combine(input, "m_eng.slf"),
                "[BEGIN WORDS]\n10=Sword\n[END WORDS]\n[BEGIN MESSAGE] 61\nHero\n[END MESSAGE] 62\n",
                new System.Text.UTF8Encoding(false));
            WriteDialogueArchives(input);

            var result = await CliProcess.Run(root, ["extract-dialogue", "--input", input, "--reference", reference, "--output", output]);

            Assert.True(result.ExitCode == 0, result.Stderr);
            foreach (var (language, text) in new[] { ("zh-Hans", "劍"), ("en", "Sword") })
            {
                using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(output, language + ".json")));
                var word = Assert.Single(document.RootElement.GetProperty("words").EnumerateArray());
                Assert.Equal(10, word.GetProperty("id").GetInt32());
                Assert.Equal(text, word.GetProperty("text").GetString());
            }
            using var font = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "font.json")));
            var codepoints = font.RootElement.GetProperty("glyphs").EnumerateArray()
                .Select(g => g.GetProperty("codepoint").GetInt32())
                .ToHashSet();

            Assert.Contains('俠', codepoints); // [BEGIN MESSAGE]
            Assert.Contains('劍', codepoints); // [BEGIN WORDS]
            Assert.Contains('~', codepoints);  // Printable ASCII 0x7E
            Assert.Contains(' ', codepoints);  // Printable ASCII 0x20
            Assert.Contains('退', codepoints); // Desktop extension UI manifest ("退出游戏")
            Assert.Contains('返', codepoints); // Desktop extension UI manifest ("返回标题")

            // Neither vocabulary supplies menu labels. All pages validate the entry list before drawing.
            foreach (char ch in "状态装备物品仙术系统移动模式经典平滑金钱等级体力真气经验武术灵力防御身法吉运俠劍".Distinct())
            {
                Assert.True(codepoints.Contains(ch), $"Missing menu or dialogue glyph U+{(int)ch:X4}");
                var glyph = Assert.Single(font.RootElement.GetProperty("glyphs").EnumerateArray(),
                    g => g.GetProperty("codepoint").GetInt32() == ch);
                Assert.Equal("Unifont", glyph.GetProperty("source").GetString());
                Assert.Equal(16, glyph.GetProperty("width").GetInt32());
                Assert.Equal(16, glyph.GetProperty("height").GetInt32());
                Assert.Equal(2, glyph.GetProperty("rowBytes").GetInt32());
                Assert.Equal(64, glyph.GetProperty("bitmap").GetString()!.Length);
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static void WriteReference(string reference)
    {
        Directory.CreateDirectory(reference);
        string iso = string.Join(",", Enumerable.Repeat("0", 256 * 15));
        File.WriteAllText(Path.Combine(reference, "ascii.h"), $"static unsigned char iso_font[] = {{{iso}}};");
        // Minimal valid Unifont table: 1 zero row (DialogueFontExporter pads to 65536 rows) and 65536 width=32 entries.
        string widths = string.Join(",", Enumerable.Repeat("32", 65536));
        File.WriteAllText(
            Path.Combine(reference, "fontglyph.h"),
            $"static unsigned char unicode_font[65536][32] = {{{{0}}}};\nstatic unsigned char font_width[65536] = {{{widths}}};");
    }

    private static void WriteDialogueArchives(string input)
    {
        var rgmChunks = Enumerable.Range(0, 60).Select(_ => Array.Empty<byte>()).ToArray();
        rgmChunks[59] = [1, 0, 1, 0, 1, 5];
        MkfFixture.Write(input, "RGM.MKF", rgmChunks);
        var dataChunks = Enumerable.Range(0, 13).Select(_ => Array.Empty<byte>()).ToArray();
        dataChunks[12] = [3, 0, 3, 0, 6, 0, 1, 0, 1, 0, 1, 7, 1, 0, 1, 0, 1, 8];
        MkfFixture.Write(input, "DATA.MKF", dataChunks);
    }
}
