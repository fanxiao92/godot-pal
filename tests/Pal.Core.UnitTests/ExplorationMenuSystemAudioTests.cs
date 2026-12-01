using Xunit;
using Pal.Core.Battle;
using Pal.Core.Menu;
using Pal.Core.State;

namespace Pal.Core.Tests;

/// <summary>M10-A11 (#339): pure-Core unit tests for extended System Menu rows
/// (Music/Sound toggles, Master/BGM/SFX 0–100% 10% step clamping, Return to Title, Quit Game)
/// while preserving Save=0 and Load=1 invariants and default 2-row compatibility.</summary>
public sealed class ExplorationMenuSystemAudioTests
{
    [Fact]
    public void Extended_system_items_preserve_save_0_load_1_and_expose_all_desktop_controls()
    {
        var menu = CreateMenu(new ExplorationSystemAudioSettings(), ExplorationSystemMenuLabels.Chinese);
        Assert.True(menu.HasExtendedSystemItems);
        Assert.Equal(9, menu.SystemItemCount);
        Assert.Equal(ExplorationSystemItemKind.Save, menu.SystemItemKind(0));
        Assert.Equal(ExplorationSystemItemKind.Load, menu.SystemItemKind(1));
        Assert.Equal(ExplorationSystemItemKind.MusicToggle, menu.SystemItemKind(2));
        Assert.Equal(ExplorationSystemItemKind.SoundToggle, menu.SystemItemKind(3));
        Assert.Equal(ExplorationSystemItemKind.MasterVolume, menu.SystemItemKind(4));
        Assert.Equal(ExplorationSystemItemKind.BgmVolume, menu.SystemItemKind(5));
        Assert.Equal(ExplorationSystemItemKind.SfxVolume, menu.SystemItemKind(6));
        Assert.Equal(ExplorationSystemItemKind.ReturnToTitle, menu.SystemItemKind(7));
        Assert.Equal(ExplorationSystemItemKind.QuitGame, menu.SystemItemKind(8));

        Assert.Equal("存档", menu.SystemItemLabel(0));
        Assert.Equal("读取", menu.SystemItemLabel(1));
        Assert.Equal("音乐: 开", menu.SystemItemLabel(2));
        Assert.Equal("音效: 开", menu.SystemItemLabel(3));
        Assert.Equal("主音量: 100%", menu.SystemItemLabel(4));
        Assert.Equal("音乐音量: 100%", menu.SystemItemLabel(5));
        Assert.Equal("音效音量: 100%", menu.SystemItemLabel(6));
        Assert.Equal("返回标题", menu.SystemItemLabel(7));
        Assert.Equal("退出游戏", menu.SystemItemLabel(8));
    }

    [Fact]
    public void Music_and_sound_toggles_flip_on_left_right_and_confirm_and_bump_revision()
    {
        var menu = CreateMenu(new ExplorationSystemAudioSettings(), ExplorationSystemMenuLabels.English);
        EnterSystemItems(menu);

        // Move to MusicToggle (index 2)
        menu.Press(ExplorationMenuKey.Down);
        menu.Press(ExplorationMenuKey.Down);
        Assert.Equal(2, menu.SelectedSystemItem);
        Assert.Equal("MUSIC: ON", menu.SystemItemLabel(2));
        Assert.Equal(0, menu.SystemSettingsRevision);

        menu.Press(ExplorationMenuKey.Confirm);
        Assert.True(menu.SystemAudioSettings.MusicMuted);
        Assert.Equal("MUSIC: OFF", menu.SystemItemLabel(2));
        Assert.Equal(1, menu.SystemSettingsRevision);

        menu.Press(ExplorationMenuKey.Left);
        Assert.False(menu.SystemAudioSettings.MusicMuted);
        Assert.Equal("MUSIC: ON", menu.SystemItemLabel(2));
        Assert.Equal(2, menu.SystemSettingsRevision);

        menu.Press(ExplorationMenuKey.Right);
        Assert.True(menu.SystemAudioSettings.MusicMuted);
        Assert.Equal(3, menu.SystemSettingsRevision);

        // Move to SoundToggle (index 3)
        menu.Press(ExplorationMenuKey.Down);
        Assert.Equal(3, menu.SelectedSystemItem);
        Assert.Equal("SOUND: ON", menu.SystemItemLabel(3));

        menu.Press(ExplorationMenuKey.Confirm);
        Assert.True(menu.SystemAudioSettings.SoundMuted);
        Assert.Equal("SOUND: OFF", menu.SystemItemLabel(3));
        Assert.Equal(4, menu.SystemSettingsRevision);
    }

    [Fact]
    public void Master_bgm_and_sfx_volumes_step_by_10_percent_with_clamping_and_confirm_wrap()
    {
        var menu = CreateMenu(
            new ExplorationSystemAudioSettings(MasterVolumePercent: 100, BgmVolumePercent: 10, SfxVolumePercent: 90),
            ExplorationSystemMenuLabels.Chinese);
        EnterSystemItems(menu);

        // MasterVolume (index 4): Right at 100 clamps and does not bump revision; Left steps to 90; Confirm at 100 wraps to 0
        MoveToSystemRow(menu, 4);
        int rev = menu.SystemSettingsRevision;
        menu.Press(ExplorationMenuKey.Right);
        Assert.Equal(100, menu.SystemAudioSettings.MasterVolumePercent);
        Assert.Equal(rev, menu.SystemSettingsRevision);

        menu.Press(ExplorationMenuKey.Confirm);
        Assert.Equal(0, menu.SystemAudioSettings.MasterVolumePercent);
        Assert.Equal("主音量: 0%", menu.SystemItemLabel(4));
        Assert.Equal(rev + 1, menu.SystemSettingsRevision);

        menu.Press(ExplorationMenuKey.Left); // clamp at 0
        Assert.Equal(0, menu.SystemAudioSettings.MasterVolumePercent);
        Assert.Equal(rev + 1, menu.SystemSettingsRevision);

        menu.Press(ExplorationMenuKey.Right);
        Assert.Equal(10, menu.SystemAudioSettings.MasterVolumePercent);
        Assert.Equal("主音量: 10%", menu.SystemItemLabel(4));

        // BgmVolume (index 5): Left steps 10 -> 0 -> stays 0
        MoveToSystemRow(menu, 5);
        menu.Press(ExplorationMenuKey.Left);
        Assert.Equal(0, menu.SystemAudioSettings.BgmVolumePercent);
        Assert.Equal("音乐音量: 0%", menu.SystemItemLabel(5));
        int bgmRev = menu.SystemSettingsRevision;
        menu.Press(ExplorationMenuKey.Left);
        Assert.Equal(0, menu.SystemAudioSettings.BgmVolumePercent);
        Assert.Equal(bgmRev, menu.SystemSettingsRevision);

        // SfxVolume (index 6): Confirm steps 90 -> 100 -> 0
        MoveToSystemRow(menu, 6);
        menu.Press(ExplorationMenuKey.Confirm);
        Assert.Equal(100, menu.SystemAudioSettings.SfxVolumePercent);
        Assert.Equal("音效音量: 100%", menu.SystemItemLabel(6));
        menu.Press(ExplorationMenuKey.Confirm);
        Assert.Equal(0, menu.SystemAudioSettings.SfxVolumePercent);
        Assert.Equal("音效音量: 0%", menu.SystemItemLabel(6));
    }

    [Fact]
    public void Return_to_title_and_quit_game_raise_pending_flags_until_acknowledged()
    {
        var menu = CreateMenu(new ExplorationSystemAudioSettings(), ExplorationSystemMenuLabels.Chinese);
        EnterSystemItems(menu);

        // Save (0) and Load (1) still open SystemMenu with matching intents
        menu.Press(ExplorationMenuKey.Confirm);
        Assert.Equal(ExplorationMenuMode.SystemMenu, menu.Mode);
        Assert.Equal(ExplorationSystemIntent.Save, menu.SystemIntent);
        menu.Press(ExplorationMenuKey.Cancel);
        Assert.Equal(ExplorationMenuMode.SystemItems, menu.Mode);

        MoveToSystemRow(menu, 1);
        menu.Press(ExplorationMenuKey.Confirm);
        Assert.Equal(ExplorationMenuMode.SystemMenu, menu.Mode);
        Assert.Equal(ExplorationSystemIntent.Load, menu.SystemIntent);
        menu.Press(ExplorationMenuKey.Cancel);

        // Return to Title (index 7)
        MoveToSystemRow(menu, 7);
        Assert.False(menu.PendingReturnToTitle);
        menu.Press(ExplorationMenuKey.Confirm);
        Assert.True(menu.PendingReturnToTitle);
        menu.AcknowledgeReturnToTitle();
        Assert.False(menu.PendingReturnToTitle);

        // Quit Game (index 8)
        MoveToSystemRow(menu, 8);
        Assert.False(menu.PendingQuitGame);
        menu.Press(ExplorationMenuKey.Confirm);
        Assert.True(menu.PendingQuitGame);
        menu.AcknowledgeQuitGame();
        Assert.False(menu.PendingQuitGame);
    }

    [Fact]
    public void Default_session_without_system_settings_keeps_legacy_two_rows()
    {
        var menu = CreateMenu(systemSettings: null, systemLabels: null);
        Assert.False(menu.HasExtendedSystemItems);
        Assert.Equal(2, menu.SystemItemCount);
        Assert.Equal(ExplorationSystemItemKind.Save, menu.SystemItemKind(0));
        Assert.Equal(ExplorationSystemItemKind.Load, menu.SystemItemKind(1));
    }

    private static void EnterSystemItems(ExplorationMenuSession menu)
    {
        menu.Open();
        menu.Press(ExplorationMenuKey.Down); // System entry
        menu.Press(ExplorationMenuKey.Confirm);
        Assert.Equal(ExplorationMenuMode.SystemItems, menu.Mode);
    }

    private static void MoveToSystemRow(ExplorationMenuSession menu, int targetRow)
    {
        for (int step = 0; step < menu.SystemItemCount && menu.SelectedSystemItem != targetRow; step++)
            menu.Press(ExplorationMenuKey.Down);
        Assert.Equal(targetRow, menu.SelectedSystemItem);
    }

    private static ExplorationMenuSession CreateMenu(
        ExplorationSystemAudioSettings? systemSettings,
        ExplorationSystemMenuLabels? systemLabels)
    {
        var entries = new[]
        {
            new ExplorationMenuEntry(ExplorationMenuPage.Status, ExplorationMenuSession.StatusEntryWord),
            new ExplorationMenuEntry(ExplorationMenuPage.System, ExplorationMenuSession.SystemEntryWord),
        };
        var members = new[] { new ExplorationMenuMember(0, 60100, true, 10, 10, 10, 10, 10) };
        var role = new BattleRoleSnapshot(
            0, 1, 100, 100, 50, 50,
            new BattleExperienceSnapshot(0, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>
            {
                ["health"] = new(0, 1, 0), ["magic"] = new(0, 1, 0), ["attack"] = new(0, 1, 0),
                ["magicPower"] = new(0, 1, 0), ["defense"] = new(0, 1, 0), ["dexterity"] = new(0, 1, 0),
                ["flee"] = new(0, 1, 0),
            },
            new int[6], new int[32], new int[9], 0, 10, 10, 10, 10, 10);
        var roles = new RoleLiveState([role]);
        var equipment = BattleEquipmentState.Initialize(
            [new int[6], new int[6], new int[6], new int[6], new int[6], new int[6]],
            new Dictionary<int, BattleEquipmentObject>());
        var growth = new Dictionary<int, ClassicBattleGrowthData> { [0] = new([0, 100, 200], []) };
        var words = new Dictionary<int, string>
        {
            [ExplorationMenuSession.StatusEntryWord] = "状态",
            [ExplorationMenuSession.SystemEntryWord] = "系统",
            [ExplorationMenuSession.SaveItemWord] = "存档",
            [ExplorationMenuSession.LoadItemWord] = "读取",
            [60100] = "李逍遥",
        };
        return new ExplorationMenuSession(
            entries, members, roles, equipment, growth, words,
            systemSettings: systemSettings,
            systemLabels: systemLabels);
    }
}
