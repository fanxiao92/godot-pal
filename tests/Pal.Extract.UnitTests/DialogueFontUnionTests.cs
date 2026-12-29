using System.Text;
using Pal.Core.Menu;
using Pal.Extract;
using Xunit;

namespace Pal.Extract.UnitTests;

public sealed class DialogueFontUnionTests
{
    [Theory]
    [InlineData("", "吉运")]
    [InlineData("99=吉", "吉运")]
    [InlineData("60018=身法", "身法")]
    public void CollectFourClassFontCodepoints_covers_status_text_even_when_neither_language_supplies_the_label(
        string extraWord, string expectedLabel)
    {
        string zh = $"""
            [BEGIN WORDS]
            36=甲
            37=状态装备物品仙术系统金钱等级体力真气经验武术灵力防御身法运
            {extraWord}
            [END WORDS]
            [BEGIN MESSAGE] 61
            药A
            [END MESSAGE] 62
            """;
        const string en = "[BEGIN WORDS]\n36=Hero\n[END WORDS]\n[BEGIN MESSAGE] 61\nHerb\n[END MESSAGE] 62";
        Assert.Equal(extraWord == "99=吉", (zh + en).Contains('吉'));
        Assert.Equal(extraWord == "60018=身法", (zh + en).Contains("60018=", StringComparison.Ordinal));

        var union = DialogueLanguageExporter.CollectFourClassFontCodepoints(zh, en);
        foreach (char ch in "甲状态装备物品仙术系统金钱等级体力真气经验武术灵力防御身法运药A" + expectedLabel)
            Assert.Contains((int)ch, union);
    }

    [Fact]
    public void CollectFourClassFontCodepoints_unions_messages_words_printable_ascii_and_desktop_extensions()
    {
        // Unique probe characters outside printable ASCII and outside DesktopExtensionUiStrings:
        // - '俠' (U+4FE0) appears ONLY in [BEGIN MESSAGE]
        // - '劍' (U+528D) appears ONLY in [BEGIN WORDS]
        // - '仙' (U+4ED9) appears ONLY in en [BEGIN WORDS]
        string zhSlf = """
            [BEGIN WORDS]
            1=劍
            [END WORDS]
            [BEGIN MESSAGE] 61
            俠
            [END MESSAGE] 62
            """;
        string enSlf = """
            [BEGIN WORDS]
            1=仙
            [END WORDS]
            [BEGIN MESSAGE] 61
            hello
            [END MESSAGE] 62
            """;

        IReadOnlySet<int> union = DialogueLanguageExporter.CollectFourClassFontCodepoints(zhSlf, enSlf);

        // Class 1: [BEGIN MESSAGE]
        Assert.Contains('俠', union);

        // Class 2: [BEGIN WORDS] (both zh-Hans and en)
        Assert.Contains('劍', union);
        Assert.Contains('仙', union);

        // Class 3: Full printable ASCII 0x20..0x7E (95 codepoints)
        for (int cp = DesktopExtensionUiStrings.PrintableAsciiFirst; cp <= DesktopExtensionUiStrings.PrintableAsciiLast; cp++)
            Assert.Contains(cp, union);

        // Class 4: Desktop extension UI manifest (all Chinese + English runes from ExplorationSystemMenuLabels)
        foreach (DesktopExtensionUiEntry entry in DesktopExtensionUiStrings.Manifest)
        {
            foreach (Rune rune in entry.ZhHans.EnumerateRunes())
                Assert.Contains(rune.Value, union);
            foreach (Rune rune in entry.En.EnumerateRunes())
                Assert.Contains(rune.Value, union);
        }
    }

    [Fact]
    public void DesktopExtensionUiStrings_is_maintained_separately_and_covers_all_Core_system_menu_labels()
    {
        Assert.NotEmpty(DesktopExtensionUiStrings.Manifest);
        Assert.All(DesktopExtensionUiStrings.Manifest, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Key));
            Assert.True(
                entry.Scope.StartsWith("desktop-", StringComparison.Ordinal) ||
                entry.Scope.StartsWith("mobile-", StringComparison.Ordinal),
                $"Unexpected UI extension scope '{entry.Scope}'.");
            Assert.False(string.IsNullOrWhiteSpace(entry.ZhHans));
            Assert.False(string.IsNullOrWhiteSpace(entry.En));
        });

        // Verify exact coverage of ExplorationSystemMenuLabels.Chinese & English without coupling to [BEGIN WORDS]
        IReadOnlySet<int> desktopCodepoints = DesktopExtensionUiStrings.CollectDesktopExtensionCodepoints();
        var zh = ExplorationSystemMenuLabels.Chinese;
        string[] requiredLabels =
        [
            zh.MusicLabel, zh.SoundLabel, zh.MasterVolumeLabel, zh.BgmVolumeLabel, zh.SfxVolumeLabel,
            zh.OnLabel, zh.OffLabel, zh.ReturnToTitleLabel, zh.QuitGameLabel,
            zh.ClassicMovementLabel, zh.SmoothMovementLabel,
            ExplorationSystemMenuLabels.English.ClassicMovementLabel, ExplorationSystemMenuLabels.English.SmoothMovementLabel,
            "设置", "虚拟触控", "按键透明度", "按键缩放", "触觉反馈", "画面缩放", "声音开关", "主音量",
            "自动", "隐藏", "等比铺满", "整数像素", "音乐:开", "音乐:关", "音效:开", "音效:关",
            "是否退出游戏？", "无可选项", "阵亡", "防毒疯定眠封", "上页", "下页", "买", "卖"
        ];
        Assert.Contains(DesktopExtensionUiStrings.Manifest, entry =>
            entry.Key == "mobile.settings.hud_scale" && entry.ZhHans == "按键缩放");
        foreach (string label in requiredLabels)
        {
            foreach (Rune rune in label.EnumerateRunes())
                Assert.Contains(rune.Value, desktopCodepoints);
        }

        // Printable ASCII set is strictly 0x20..0x7E (95 codepoints)
        IReadOnlySet<int> ascii = DesktopExtensionUiStrings.CollectPrintableAsciiCodepoints();
        Assert.Equal(95, ascii.Count);
        Assert.DoesNotContain(0x1F, ascii);
        Assert.Contains(0x20, ascii);
        Assert.Contains(0x7E, ascii);
        Assert.DoesNotContain(0x7F, ascii);
    }

    [Fact]
    public void CollectFourClassFontCodepoints_rejects_unterminated_words_section_fail_closed()
    {
        string malformedZh = """
            [BEGIN WORDS]
            1=劍
            [BEGIN MESSAGE] 61
            text
            [END MESSAGE] 62
            """;
        string validEn = """
            [BEGIN MESSAGE] 61
            text
            [END MESSAGE] 62
            """;

        var error = Assert.Throws<InvalidDataException>(() =>
            DialogueLanguageExporter.CollectFourClassFontCodepoints(malformedZh, validEn));
        Assert.Contains("[BEGIN WORDS]", error.Message, StringComparison.Ordinal);
    }
}
