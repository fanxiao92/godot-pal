using System.Text.Json.Nodes;
using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Xunit;

namespace Pal.Core.UnitTests.Battle;

public sealed class MagicCastAnimationOpcodeTests
{
    private sealed class FixedRandom : IBattleRandom
    {
        public int NextInclusive(int from, int to) => from;
        public float NextInclusive(float from, float to) => from;
    }

    private static DialogueLanguagePackage EmptyLanguage() => new("zh-Hans", []);

    private static TriggerEventCollection BuildScript(int playerOperand, bool addFollowUpCommand = false)
    {
        var cmds = new JsonArray
        {
            new JsonObject
            {
                ["label"] = "L0000", ["op"] = "raw", ["next"] = "L0001",
                ["source"] = new JsonObject { ["index"] = 0, ["opcode"] = 134, ["operands"] = new JsonArray(0, 65535, 8) }
            },
            new JsonObject
            {
                ["label"] = "L0001", ["op"] = "showMagicCastAnimation", ["playerOperand"] = playerOperand, ["next"] = "L0002",
                ["source"] = new JsonObject { ["index"] = 1, ["opcode"] = 0x0092, ["operands"] = new JsonArray(playerOperand, 0, 0) }
            }
        };
        if (addFollowUpCommand)
        {
            cmds.Add(new JsonObject
            {
                ["label"] = "L0002", ["op"] = "enableAutoBattle", ["next"] = "L0003",
                ["source"] = new JsonObject { ["index"] = 2, ["opcode"] = 0x008A, ["operands"] = new JsonArray(0, 0, 0) }
            });
            cmds.Add(new JsonObject
            {
                ["label"] = "L0003", ["op"] = "end", ["mode"] = "keep", ["next"] = null,
                ["source"] = new JsonObject { ["index"] = 3, ["opcode"] = 0, ["operands"] = new JsonArray(0, 0, 0) }
            });
        }
        else
        {
            cmds.Add(new JsonObject
            {
                ["label"] = "L0002", ["op"] = "end", ["mode"] = "keep", ["next"] = null,
                ["source"] = new JsonObject { ["index"] = 2, ["opcode"] = 0, ["operands"] = new JsonArray(0, 0, 0) }
            });
        }

        var root = new JsonObject
        {
            ["formatVersion"] = 1,
            ["profile"] = "faithful",
            ["source"] = new JsonObject
            {
                ["archive"] = "SSS.MKF",
                ["chunk"] = 4,
                ["byteOrder"] = "little",
                ["instructionCount"] = cmds.Count,
                ["byteLength"] = cmds.Count * 8,
                ["sha256"] = new string('a', 64)
            },
            ["files"] = new JsonArray("shared")
        };
        var shared = new JsonObject
        {
            ["formatVersion"] = 1,
            ["profile"] = "faithful",
            ["fileId"] = "shared",
            ["entries"] = new JsonArray(),
            ["commands"] = cmds
        };
        return TriggerEventCollection.Parse(root.ToJsonString(), new Dictionary<string, string>
        {
            ["shared"] = shared.ToJsonString()
        });
    }

    private static ClassicBattleSession CreateTwoPlayerBattle()
    {
        var p0 = new ClassicBattlePlayer(0, Hp: 100, MaxHp: 100, Attack: 30, Defense: 10, Dexterity: 20) { MagicSound = 41 };
        var p1 = new ClassicBattlePlayer(2, Hp: 100, MaxHp: 100, Attack: 25, Defense: 10, Dexterity: 25) { MagicSound = 52 };
        var e0 = new ClassicBattleEnemy(1, Level: 1, Hp: 100, Attack: 10, Defense: 5, Dexterity: 10, PhysicalResistance: 1);
        return new ClassicBattleSession(new ClassicBattleDefinition([p0, p1], [e0]), new FixedRandom());
    }

    [Fact]
    public void Opcode_0x0092_is_strict_noop_outside_battle()
    {
        var trigger = new TriggerScriptSession(BuildScript(playerOperand: 1, addFollowUpCommand: false), EmptyLanguage());

        trigger.StartAtAddress(1, caller: 0);

        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Null(trigger.PendingTransition);
    }

    [Fact]
    public void Opcode_0x0092_in_battle_validates_1_based_slot_triggers_sound_suspends_and_resumes_on_ack()
    {
        var battle = CreateTwoPlayerBattle();
        var audio = new AudioStateMachine();
        battle.AttachAudio(audio);

        var trigger = new TriggerScriptSession(BuildScript(playerOperand: 2, addFollowUpCommand: true), EmptyLanguage());
        trigger.BindBattle(battle);

        trigger.StartAtAddress(1, caller: 0);

        // Suspended waiting for host completion ack before L0002 (enableAutoBattle) runs.
        Assert.Equal(TriggerScriptPhase.WaitingForTransition, trigger.Phase);
        Assert.False(battle.Current.AutoBattle);
        Assert.Equal(0, battle.FightersUpdateCount);

        var req = trigger.PendingTransition;
        Assert.NotNull(req);
        Assert.Equal("showMagicCastAnimation", req!.Kind);
        Assert.Equal(2, req.Parameter);

        var seg = req.MagicCastSegment;
        Assert.NotNull(seg);
        Assert.True(seg!.IncludePreMagicAnim);
        Assert.Equal(1, seg.PartyIndex); // 1-based operand 2 -> 0-based party index 1
        Assert.Equal(2, seg.RoleId);     // players[1].RoleId == 2
        Assert.Equal(17, seg.PreMagicFrames);
        Assert.Equal(52, seg.PreMagicSoundId);
        Assert.Equal(6, seg.PostPreMagicPlayerFrame);
        Assert.Equal([0, 2, 4, 6, 8], seg.PartyColorShiftSteps);
        Assert.True(seg.RequiresBackupScreen);
        Assert.True(seg.RequiresUpdateFighters);
        Assert.Equal(12, seg.FadeOuterPasses);
        Assert.Equal(6, seg.FadeInterleavePhases);
        Assert.Equal(16, seg.FadeStepMs);

        // WIN95 frame-0 rgwMagicSound fired immediately onto AudioStateMachine & BattleSfxEvents.
        var sfx = battle.DrainSfxEvents();
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.PlayerMagicCast && e.SoundId == 52 && e.ActorIndex == 1);
        Assert.Contains(audio.PendingSounds, s => s.SoundId == 52);

        // Stale/wrong ack id stays suspended.
        Assert.False(trigger.AcknowledgeTransition(Guid.NewGuid()));
        Assert.Equal(TriggerScriptPhase.WaitingForTransition, trigger.Phase);

        // Matching ack marks UpdateFighters boundary and resumes to L0002 -> Completed.
        Assert.True(trigger.AcknowledgeTransition(req.Id));
        Assert.Equal(1, battle.FightersUpdateCount);
        Assert.True(battle.Current.AutoBattle);
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Null(trigger.PendingTransition);
    }

    [Fact]
    public void Opcode_0x0092_operand_zero_skips_pre_magic_anim_and_still_runs_color_shift_and_fade()
    {
        var battle = CreateTwoPlayerBattle();
        var trigger = new TriggerScriptSession(BuildScript(playerOperand: 0), EmptyLanguage());
        trigger.BindBattle(battle);

        trigger.StartAtAddress(1, caller: 0);

        Assert.Equal(TriggerScriptPhase.WaitingForTransition, trigger.Phase);
        var seg = trigger.PendingTransition?.MagicCastSegment;
        Assert.NotNull(seg);
        Assert.False(seg!.IncludePreMagicAnim);
        Assert.Null(seg.PartyIndex);
        Assert.Null(seg.RoleId);
        Assert.Equal(0, seg.PreMagicFrames);
        Assert.Equal(0, seg.PreMagicSoundId);
        Assert.Equal([0, 2, 4, 6, 8], seg.PartyColorShiftSteps);
        Assert.True(seg.RequiresUpdateFighters);
        Assert.Empty(battle.DrainSfxEvents());

        Assert.True(trigger.AcknowledgeTransition(trigger.PendingTransition!.Id));
        Assert.Equal(1, battle.FightersUpdateCount);
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
    }

    [Fact]
    public void Opcode_0x0092_rejects_out_of_range_1_based_party_slot()
    {
        var battle = CreateTwoPlayerBattle();
        var trigger = new TriggerScriptSession(BuildScript(playerOperand: 3), EmptyLanguage());
        trigger.BindBattle(battle);

        Assert.Throws<InvalidDataException>(() => trigger.StartAtAddress(1, caller: 0));
    }

    [Fact]
    public void Opcode_0x0092_reports_full_support_level()
    {
        Assert.True(TriggerScriptSession.SupportedOpcodes.TryGetValue(0x0092, out var triggerCap));
        Assert.Equal(OpcodeSupportLevel.Full, triggerCap!.Level);
        Assert.True(DynamicEventSession.SupportedOpcodes.TryGetValue(0x0092, out var autoCap));
        Assert.Equal(OpcodeSupportLevel.Full, autoCap!.Level);
    }
}
