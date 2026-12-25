using System;
using System.Collections.Generic;
using Pal.Game.Resources;

namespace Pal.Game.Tests.Synthetic;

/// <summary>Pure C# copyright-free bitmap font generator covering all four glyph classes
/// (ASCII letters/digits, ASCII punctuation/symbols, CJK ideographs, CJK full-width punctuation)
/// for component tests and <see cref="SyntheticCampaignFixture"/>.</summary>
public static class SyntheticFont
{
    public const string DefaultSourceIdentity = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private const string MovementGlyphs = "移动模式经典平滑";
    internal const string TitleMenuGlyphs =
        "0123456789:/ *X-()%" +
        "状态装备物品仙术系统进度读取存储保存音乐音效主返回标题退出结束游戏新的开始旧的回忆确认取消金钱" +
        "等级体力真气经验武术灵力防御身法吉运头戴身穿披挂手持脚穿佩戴是否持有价格使用一二三四五空档" +
        MovementGlyphs + "开关窗口全屏音量中文简体繁体英文李逍遥赵灵儿林月如阿奴" +
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    private static readonly string DefaultCoverageText =
        "攻击目标失误会心体力增益经验金钱升级习得逃跑失败否是持有价格状态等级真气武术灵力防御身法吉运装备头戴身穿披挂手持脚穿佩戴物品仙术系统进度读取" +
        "新游戏旧回忆离开游戏返回标题确认取消音乐音效主音量开关保存存储退出结束新的开始旧的一二三四五空档止血草鼠儿果还魂香天仙玉露李逍遥赵灵儿林月如阿奴合成测试对话欢迎来到余杭镇菜单开启调查跳过买卖上下页" +
        MovementGlyphs + "设置虚拟触控自动隐藏按键透明度觉反馈画面缩放等比铺满整数像素声" +
        "撤自动单群使用道具投掷暗器施放全队关闭总览无可选项阵亡毒疯定眠封" +
        "，。！？：；、（）《》【】“”‘’—…·　";

    public static PalDialogueFont Create(
        IEnumerable<string>? extraTexts = null,
        string sourceIdentity = DefaultSourceIdentity)
    {
        var codepoints = new SortedSet<int>();
        // Full printable ASCII (digits, uppercase/lowercase Latin, punctuation, symbols, space).
        for (int cp = 0x20; cp <= 0x7E; cp++)
            codepoints.Add(cp);

        AddText(codepoints, DefaultCoverageText);
        if (extraTexts is not null)
        {
            foreach (string text in extraTexts)
                AddText(codepoints, text);
        }

        var font = new PalDialogueFont
        {
            FormatVersion = 1,
            LineHeight = 16,
            SourceIdentity = sourceIdentity,
        };
        foreach (int cp in codepoints)
            font.Glyphs.Add(CreateGlyph(cp));
        return font;
    }

    public static PalDialogueGlyph CreateGlyph(int codepoint)
    {
        bool isHalfWidth = codepoint <= 0x7F;
        int width = isHalfWidth ? 8 : 16;
        int rowBytes = isHalfWidth ? 1 : 2;
        const int height = 16;
        var bitmap = new byte[rowBytes * height];

        if (codepoint != 0x20 && codepoint != 0x3000)
        {
            // Deterministic non-empty synthetic glyph pattern keyed by codepoint.
            for (int y = 2; y < 14; y++)
            {
                byte left = (byte)((y is 2 or 13) ? 0x7E : (0x42 | (((codepoint + y) & 0x07) << 2)));
                bitmap[y * rowBytes] = left;
                if (rowBytes == 2)
                {
                    byte right = (byte)((y is 2 or 13) ? 0x7E : (0x42 | ((((codepoint >> 3) + y) & 0x07) << 2)));
                    bitmap[y * rowBytes + 1] = right;
                }
            }
        }

        return new PalDialogueGlyph
        {
            Codepoint = codepoint,
            Width = width,
            Height = height,
            RowBytes = rowBytes,
            Bitmap = bitmap,
        };
    }

    private static void AddText(SortedSet<int> codepoints, string? text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        foreach (char ch in text)
        {
            if (ch >= 0x20)
                codepoints.Add(ch);
        }
    }
}
