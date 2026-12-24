using Xunit;
using Pal.Core.Battle;
using Pal.Core.Exploration;
using Pal.Core.Menu;
using Pal.Core.State;

namespace Pal.Core.Tests;

/// <summary>M10-A11 (#339): pure-Core unit tests for extended System Menu rows
/// (Music/Sound toggles, Master/BGM/SFX 0–100% 10% step clamping, Return to Title, Quit Game)
/// while preserving Save=0 and Load=1 invariants and default 2-row compatibility.</summary>
public sealed class ExplorationMenuSystemAudioTests
{
    [Fact]
    public void Legacy_system_labels_keep_all_custom_rows_and_default_only_the_movement_labels()
    {
        var labels = new ExplorationSystemMenuLabels(MusicLabel: "M", SoundLabel: "S", MasterVolumeLabel: "Main",
            BgmVolumeLabel: "B", SfxVolumeLabel: "FX", OnLabel: "+", OffLabel: "-", ReturnToTitleLabel: "T", QuitGameLabel: "Q");
        var (music, sound, master, bgm, sfx, on, off, title, quit) = labels;
        Assert.Equal(("M", "S", "Main", "B", "FX", "+", "-", "T", "Q"), (music, sound, master, bgm, sfx, on, off, title, quit));
        Assert.Equal(ExplorationSystemMenuLabels.Chinese.ClassicMovementLabel, labels.ClassicMovementLabel);
        Assert.Equal(ExplorationSystemMenuLabels.Chinese.SmoothMovementLabel, labels.SmoothMovementLabel);
        var (_, _, _, _, _, _, _, _, _, classic, smooth) = ExplorationSystemMenuLabels.English;
        Assert.Equal(("MOVEMENT: CLASSIC", "MOVEMENT: SMOOTH"), (classic, smooth));
    }

    [Fact]
    public void Legacy_audio_sync_normalizes_volume_without_changing_the_movement_preference()
    {
        var menu = CreateMenu(new ExplorationSystemAudioSettings(), ExplorationSystemMenuLabels.English);
        menu.SyncSystemSettings(new(), ExplorationMovementMode.Smooth);
        menu.SyncSystemAudioSettings(new(MusicMuted: true, MasterVolumePercent: 110));
        Assert.Equal(new ExplorationSystemAudioSettings(MusicMuted: true, MasterVolumePercent: 100), menu.SystemAudioSettings);
        Assert.Equal("MOVEMENT: SMOOTH", menu.SystemItemLabel(9));
        Assert.Equal(0, menu.SystemSettingsRevision);
    }

    [Fact]
    public void Extended_system_items_preserve_save_0_load_1_and_expose_all_desktop_controls()
    {
        var menu = CreateMenu(new ExplorationSystemAudioSettings(), ExplorationSystemMenuLabels.Chinese);
        Assert.True(menu.HasExtendedSystemItems);
        Assert.Equal(10, menu.SystemItemCount);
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
        Assert.Equal(ExplorationSystemItemOrigin.DesktopExtension, menu.SystemItemOrigin(9));
        Assert.Null(menu.AuthenticSystemWordIndex(9));
        EnterSystemItems(menu);
        menu.Press(ExplorationMenuKey.Up);
        Assert.Equal(9, menu.SelectedSystemItem);
        Assert.Equal("移动模式: 经典", menu.SystemItemLabel(9));
        menu.Press(ExplorationMenuKey.Confirm);
        Assert.Equal("移动模式: 平滑", menu.SystemItemLabel(9));
        menu.Press(ExplorationMenuKey.Left);
        Assert.Equal("移动模式: 经典", menu.SystemItemLabel(9));
        menu.Press(ExplorationMenuKey.Right);
        Assert.Equal("移动模式: 平滑", menu.SystemItemLabel(9));
        Assert.Equal(3, menu.SystemSettingsRevision);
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

    [Fact]
    public void System_menu_explicitly_distinguishes_authentic_word_11_15_from_desktop_extensions()
    {
        var menu = CreateMenu(new ExplorationSystemAudioSettings(), ExplorationSystemMenuLabels.Chinese);
        Assert.Equal(ExplorationSystemItemOrigin.AuthenticWordTable, menu.SystemItemOrigin(0));
        Assert.Equal(11, menu.AuthenticSystemWordIndex(0));
        Assert.Equal(ExplorationSystemItemOrigin.AuthenticWordTable, menu.SystemItemOrigin(1));
        Assert.Equal(12, menu.AuthenticSystemWordIndex(1));
        Assert.Equal(ExplorationSystemItemOrigin.AuthenticWordTable, menu.SystemItemOrigin(2));
        Assert.Equal(13, menu.AuthenticSystemWordIndex(2));
        Assert.Equal(ExplorationSystemItemOrigin.AuthenticWordTable, menu.SystemItemOrigin(3));
        Assert.Equal(14, menu.AuthenticSystemWordIndex(3));
        Assert.Equal(ExplorationSystemItemOrigin.DesktopExtension, menu.SystemItemOrigin(4));
        Assert.Null(menu.AuthenticSystemWordIndex(4));
        Assert.Equal(ExplorationSystemItemOrigin.DesktopExtension, menu.SystemItemOrigin(5));
        Assert.Null(menu.AuthenticSystemWordIndex(5));
        Assert.Equal(ExplorationSystemItemOrigin.DesktopExtension, menu.SystemItemOrigin(6));
        Assert.Null(menu.AuthenticSystemWordIndex(6));
        Assert.Equal(ExplorationSystemItemOrigin.DesktopExtension, menu.SystemItemOrigin(7));
        Assert.Null(menu.AuthenticSystemWordIndex(7));
        Assert.Equal(ExplorationSystemItemOrigin.AuthenticWordTable, menu.SystemItemOrigin(8));
        Assert.Equal(15, menu.AuthenticSystemWordIndex(8));
    }

    [Fact]
    public void EvaluateReadOnlyScriptDesc_extracts_messages_and_stops_on_mutating_opcodes_without_side_effects()
    {
        string sha = new string('a', 64);
        string indexJson = $$"""
        {
          "formatVersion": 1,
          "profile": "faithful",
          "source": { "archive": "SSS.MKF", "chunk": 4, "byteOrder": "little", "instructionCount": 8, "byteLength": 64, "sha256": "{{sha}}" },
          "files": ["desc"]
        }
        """;
        string eventsJson = """
        {
          "formatVersion": 1,
          "profile": "faithful",
          "fileId": "desc",
          "entries": [
            { "id": "herb_desc", "owner": { "type": "object", "id": 150 }, "slot": "item.wScriptDesc", "kind": "auto", "target": "L1", "sourceAddress": 1 },
            { "id": "mutating_desc", "owner": { "type": "object", "id": 151 }, "slot": "item.wScriptDesc", "kind": "auto", "target": "L4", "sourceAddress": 4 }
          ],
          "commands": [
            { "label": "L0", "op": "end", "mode": "keep", "next": "L1", "source": { "index": 0, "opcode": 0, "operands": [0, 0, 0] } },
            { "label": "L1", "op": "showDialog", "messageId": 10, "descriptionLineWord": 0, "next": "L2", "source": { "index": 1, "opcode": 65535, "operands": [10, 0, 0] } },
            { "label": "L2", "op": "showDialog", "messageId": 11, "descriptionLineWord": 0, "next": "L3", "source": { "index": 2, "opcode": 65535, "operands": [11, 0, 0] } },
            { "label": "L3", "op": "end", "mode": "keep", "next": "L4", "source": { "index": 3, "opcode": 0, "operands": [0, 0, 0] } },
            { "label": "L4", "op": "showDialog", "messageId": 12, "descriptionLineWord": 0, "next": "L5", "source": { "index": 4, "opcode": 65535, "operands": [12, 0, 0] } },
            { "label": "L5", "op": "changeHp", "scope": 0, "amount": 50, "next": "L6", "source": { "index": 5, "opcode": 27, "operands": [0, 50, 0] } },
            { "label": "L6", "op": "showDialog", "messageId": 13, "descriptionLineWord": 0, "next": "L7", "source": { "index": 6, "opcode": 65535, "operands": [13, 0, 0] } },
            { "label": "L7", "op": "end", "mode": "keep", "next": null, "source": { "index": 7, "opcode": 0, "operands": [0, 0, 0] } }
          ]
        }
        """;
        var collection = Pal.Core.Events.TriggerEventCollection.Parse(
            indexJson,
            new Dictionary<string, string> { ["desc"] = eventsJson });
        var messages = new Dictionary<int, string>
        {
            [10] = "止血草",
            [11] = "恢复少量体力",
            [12] = "前置说明",
            [13] = "不应到达",
        };

        var lines = collection.EvaluateReadOnlyScriptDesc(1, messages);
        Assert.Equal(["止血草", "恢复少量体力"], lines);

        var guarded = collection.EvaluateReadOnlyScriptDesc(4, messages);
        Assert.Equal(["前置说明"], guarded);

        Assert.Empty(collection.EvaluateReadOnlyScriptDesc(0, messages));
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
