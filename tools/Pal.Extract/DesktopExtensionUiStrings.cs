using System;
using System.Collections.Generic;
using System.Text;
using Pal.Core.Menu;

namespace Pal.Extract;

/// <summary>One explicitly declared desktop-extension UI string entry, maintained separately
/// from the original WIN95 <c>[BEGIN WORDS]</c> vocabulary so faithful-port words and desktop
/// extensions never mix in code or font coverage audits (#415 / M14-4).</summary>
public sealed record DesktopExtensionUiEntry(
    string Key,
    string Scope,
    string ZhHans,
    string En);

/// <summary>Explicit manifest of desktop-extension UI strings (system menu audio/title/quit rows
/// and desktop save/status labels) plus the printable ASCII (<c>0x20..0x7E</c>) codepoint range
/// used by <see cref="DialogueLanguageExporter"/> when exporting the 4-class bitmap font union.</summary>
public static class DesktopExtensionUiStrings
{
    public const int PrintableAsciiFirst = 0x20;
    public const int PrintableAsciiLast = 0x7E;
    public const int PrintableAsciiCount = PrintableAsciiLast - PrintableAsciiFirst + 1;

    /// <summary>Desktop-only UI strings maintained separately from original <c>[BEGIN WORDS]</c>.
    /// System menu rows are sourced directly from <see cref="ExplorationSystemMenuLabels"/>.</summary>
    public static IReadOnlyList<DesktopExtensionUiEntry> Manifest { get; } = BuildManifest();

    private static IReadOnlyList<DesktopExtensionUiEntry> BuildManifest()
    {
        var zh = ExplorationSystemMenuLabels.Chinese;
        var en = ExplorationSystemMenuLabels.English;

        return
        [
            // M10-A11 desktop System Menu extensions (distinct from original WORD 11..15)
            new("system.music", "desktop-system-menu", zh.MusicLabel, en.MusicLabel),
            new("system.sound", "desktop-system-menu", zh.SoundLabel, en.SoundLabel),
            new("system.master_volume", "desktop-system-menu", zh.MasterVolumeLabel, en.MasterVolumeLabel),
            new("system.bgm_volume", "desktop-system-menu", zh.BgmVolumeLabel, en.BgmVolumeLabel),
            new("system.sfx_volume", "desktop-system-menu", zh.SfxVolumeLabel, en.SfxVolumeLabel),
            new("system.on", "desktop-system-menu", zh.OnLabel, en.OnLabel),
            new("system.off", "desktop-system-menu", zh.OffLabel, en.OffLabel),
            new("system.return_to_title", "desktop-system-menu", zh.ReturnToTitleLabel, en.ReturnToTitleLabel),
            new("system.quit_game", "desktop-system-menu", zh.QuitGameLabel, en.QuitGameLabel),
            new("system.movement_classic", "desktop-system-menu", zh.ClassicMovementLabel, en.ClassicMovementLabel),
            new("system.movement_smooth", "desktop-system-menu", zh.SmoothMovementLabel, en.SmoothMovementLabel),

            // NativeCampaignData supplies these defaults when a campaign omits the corresponding
            // words. PalMenuView validates all entry labels even on the status and inventory pages.
            new("menu.status", "desktop-menu", "状态", "STATUS"),
            new("menu.equipment", "desktop-menu", "装备", "EQUIP"),
            new("menu.items", "desktop-menu", "物品", "ITEM"),
            new("menu.magic", "desktop-menu", "仙术", "MAGIC"),
            new("menu.system", "desktop-menu", "系统", "SYSTEM"),
            new("menu.cash", "desktop-menu", "金钱", "CASH"),
            new("status.level", "desktop-status", "等级", "LV"),
            new("status.hp", "desktop-status", "体力", "HP"),
            new("status.mp", "desktop-status", "真气", "MP"),
            new("status.experience", "desktop-status", "经验", "EXP"),
            new("status.attack", "desktop-status", "武术", "ATK"),
            new("status.magic_power", "desktop-status", "灵力", "MAG"),
            new("status.defense", "desktop-status", "防御", "DEF"),
            new("status.dexterity", "desktop-status", "身法", "DEX"),
            new("status.flee_rate", "desktop-status", "吉运", "FLEE"),

            // Desktop title/save status indicators
            new("title.slot_prefix", "desktop-title-status", "进度", "SLOT"),
            new("title.slot_occupied", "desktop-title-status", "有存档", "SAVED"),
            new("title.slot_empty", "desktop-title-status", "空", "EMPTY"),
            new("title.load_failed", "desktop-title-status", "读取失败", "LOAD FAILED"),

            // Mobile settings panel (#668 / #707)
            new("mobile.settings.title", "mobile-settings", "设置", "SETTINGS"),
            new("mobile.settings.touch_hud", "mobile-settings", "虚拟触控", "TOUCH HUD"),
            new("mobile.settings.touch_auto", "mobile-settings", "自动", "AUTO"),
            new("mobile.settings.touch_hidden", "mobile-settings", "隐藏", "HIDDEN"),
            new("mobile.settings.opacity", "mobile-settings", "按键透明度", "OPACITY"),
            new("mobile.settings.hud_scale", "mobile-settings", "按键缩放", "HUD SCALE"),
            new("mobile.settings.haptics", "mobile-settings", "触觉反馈", "HAPTICS"),
            new("mobile.settings.scale_mode", "mobile-settings", "画面缩放", "SCALING"),
            new("mobile.settings.scale_fractional", "mobile-settings", "等比铺满", "FILL"),
            new("mobile.settings.scale_integer", "mobile-settings", "整数像素", "INTEGER"),
            new("mobile.settings.audio_toggle", "mobile-settings", "声音开关", "AUDIO"),
            new("mobile.settings.music_on", "mobile-settings", "音乐:开", "MUSIC:ON"),
            new("mobile.settings.music_off", "mobile-settings", "音乐:关", "MUSIC:OFF"),
            new("mobile.settings.sound_on", "mobile-settings", "音效:开", "SOUND:ON"),
            new("mobile.settings.sound_off", "mobile-settings", "音效:关", "SOUND:OFF"),
            new("mobile.settings.master_volume", "mobile-settings", "主音量", "MASTER"),

            // Mobile exit confirmation dialog (#669)
            new("mobile.exit.prompt", "mobile-exit", "是否退出游戏？", "QUIT GAME?"),
            new("mobile.exit.yes", "mobile-exit", "是", "YES"),
            new("mobile.exit.no", "mobile-exit", "否", "NO"),

            // Mobile battle HUD and direct-touch controls (#665 / #666)
            new("mobile.battle.no_options", "mobile-battle", "无可选项", "NO OPTIONS"),
            new("mobile.battle.dead", "mobile-battle", "阵亡", "DEAD"),
            new("mobile.battle.status_tags", "mobile-battle", "防毒疯定眠封", "DEF PSN CNF PAR SLP SIL"),
            new("mobile.touch.page_prev", "mobile-touch", "上页", "PG-"),
            new("mobile.touch.page_next", "mobile-touch", "下页", "PG+"),
            new("mobile.touch.buy", "mobile-touch", "买", "BUY"),
            new("mobile.touch.sell", "mobile-touch", "卖", "SELL"),
        ];
    }

    /// <summary>Collects all distinct Unicode scalar values across the desktop-extension UI manifest.</summary>
    public static IReadOnlySet<int> CollectDesktopExtensionCodepoints()
    {
        var codepoints = new HashSet<int>();
        foreach (DesktopExtensionUiEntry entry in Manifest)
        {
            AddRunes(codepoints, entry.ZhHans);
            AddRunes(codepoints, entry.En);
        }
        return codepoints;
    }

    /// <summary>Collects all 95 printable ASCII codepoints (<c>0x20..0x7E</c>).</summary>
    public static IReadOnlySet<int> CollectPrintableAsciiCodepoints()
    {
        var codepoints = new HashSet<int>(PrintableAsciiCount);
        for (int cp = PrintableAsciiFirst; cp <= PrintableAsciiLast; cp++)
            codepoints.Add(cp);
        return codepoints;
    }

    internal static void AddRunes(ISet<int> target, string text)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(text);
        foreach (Rune rune in text.EnumerateRunes())
            target.Add(rune.Value);
    }
}
