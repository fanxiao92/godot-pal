using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.Tests;

public sealed partial class MidbattleRoleHookTests
{
    private static void CompleteAssertRuleEnemyAction(ClassicBattleView combat, int targetIndex, int targetId, int damage)
    {
        Assert.Equal(new ClassicBattleAction(1, ClassicBattleSide.Enemy, targetId, damage, false, false)
            { ActorIndex = 0, TargetIndex = targetIndex, SecondStrike = false, CovererPartyIndex = null }, combat.LastAction);
    }

    // Verbatim numeric tuples from the old two-battle AssertRoles helper. Name
    // metadata is checked separately; no numeric field is re-derived by an oracle.
    private static void CompleteAssertRuleRows(IReadOnlyDictionary<int, BattleRoleSnapshot> roles,
        int hp0, int mp0, int hp1, int mp1, int hiddenCount, int attackCount, int healthCount,
        int coveredBy0 = 2)
    {
        Assert.Equal(new[] { 0, 1 }, roles.Keys.OrderBy(id => id));
        Assert.Equal((hp0, 200, mp0, 50), (roles[0].Hp, roles[0].MaxHp, roles[0].Mp, roles[0].MaxMp));
        Assert.Equal((hp1, 240, mp1, 240), (roles[1].Hp, roles[1].MaxHp, roles[1].Mp, roles[1].MaxMp));
        Assert.Equal((coveredBy0, 0), (roles[0].CoveredByRoleId, roles[1].CoveredByRoleId));
        foreach (int roleId in new[] { 0, 1 })
        {
            var role = roles[roleId];
            Assert.Equal(roleId, role.RoleId);
            Assert.Equal(2, role.Level);
            Assert.Equal(new BattleExperienceSnapshot(5, 2, 17), role.PrimaryExperience);
            Assert.Equal((0, 0, 0, 0, 0), (role.Attack, role.MagicPower, role.Defense, role.Dexterity, role.FleeRate));
            Assert.Equal(new int[6], role.Equipment);
            Assert.Equal(new int[32], role.Magics);
            Assert.Equal(new int[9], role.Statuses);
            Assert.Equal(7, role.HiddenExperience.Count);
            foreach (string name in new[] { "health", "magic", "attack", "magicPower", "defense", "dexterity", "flee" })
            {
                int count = roleId == 0 && name == "attack" ? attackCount
                    : roleId == 0 && name == "health" ? healthCount : hiddenCount;
                Assert.Equal(new BattleExperienceSnapshot(7, 3, count), role.HiddenExperience[name]);
            }
        }
    }

    private static void CompleteAssertRuleCombat(ClassicBattleView combat, int hp0, int hp1, int enemyHp,
        ClassicBattlePhase phase, bool selected, int attackCount = 0, int healthCount = 0)
    {
        Assert.Equal(phase, combat.Phase);
        Assert.Equal(selected ? 1 : 0, combat.Round);
        Assert.Equal(hp0, combat.PlayerHp);
        Assert.Equal(enemyHp, combat.EnemyHp);
        Assert.Equal(2, combat.Players.Count);
        Assert.Equal((0, 0, hp0), (combat.Players[0].PartyIndex, combat.Players[0].RoleId, combat.Players[0].Hp));
        Assert.Equal((1, 1, hp1), (combat.Players[1].PartyIndex, combat.Players[1].RoleId, combat.Players[1].Hp));
        Assert.Equal((40, 20, 100), (combat.Players[0].Attack, combat.Players[0].Defense, combat.Players[0].Dexterity));
        Assert.Equal((20, 0, 100), (combat.Players[1].Attack, combat.Players[1].Defense, combat.Players[1].Dexterity));
        Assert.Equal(new ClassicBattleCounts(attackCount, healthCount), combat.Counts);
        Assert.Equal(new ClassicBattleCounts(attackCount, healthCount), combat.Players[0].Counts);
        Assert.Equal(new ClassicBattleCounts(0, 0), combat.Players[1].Counts);
        Assert.All(combat.Players, player =>
        {
            Assert.Equal((0, 0, 0, 0, 0),
                (player.BoostAttack, player.BoostMagicPower, player.BoostDefense, player.BoostDexterity, player.BoostFlee));
            Assert.Equal(selected ? (int?)0 : null, player.SelectedEnemySlot);
        });
        Assert.Equal(new ClassicBattleEnemyView(0, 7, enemyHp) { ObjectId = enemyHp == 0 ? 0 : 7 }, Assert.Single(combat.Enemies));
        Assert.Equal(selected ? null : (int?)0, combat.SelectingPlayerIndex);
        Assert.Null(combat.LastFleeAttempt);
        if (selected)
            Assert.Equal(new[]
            {
                new ClassicBattleQueueEntry(ClassicBattleSide.Enemy, 0, 518),
                new ClassicBattleQueueEntry(ClassicBattleSide.Player, 0, 100),
                new ClassicBattleQueueEntry(ClassicBattleSide.Player, 1, 100)
            }, combat.ActionQueue);
        else Assert.Empty(combat.ActionQueue);
    }

    private static void CompleteAssertDeclaredWords(TriggerBattleContent content)
    {
        Assert.All(content.Players, player =>
        {
            Assert.Equal((64, 18), (player.MagicPower, player.FleeRate));
            Assert.Empty(player.Equipment);
            Assert.Empty(player.Statuses);
            Assert.Empty(player.Poisons);
            Assert.False(player.AttackAll);
        });
        Assert.Empty(content.PanelDeclaredRoles);
        Assert.Empty(content.RoleEquipment);
        Assert.Empty(content.EquipmentObjects);
        var enemy = Assert.Single(content.EnemyTeams[18]);
        Assert.Equal((7, 0, 43, 0, 500, 1),
            (enemy.Id, enemy.Level, enemy.Hp, enemy.Defense, enemy.Dexterity, enemy.PhysicalResistance));
        Assert.Equal((0, 0, 0), (enemy.TurnStartScript, enemy.ReadyScript, enemy.BattleEndScript));
        Assert.Equal((0, 0, 0, 0, 0, 0),
            (enemy.MagicId, enemy.DualMove, enemy.AttackEquivItem, enemy.AttackEquivItemRate, enemy.Experience, enemy.Cash));
        Assert.Empty(enemy.Statuses);
        Assert.Empty(enemy.Poisons);
        Assert.All(content.GrowthByRole.Values, growth =>
        {
            Assert.Equal(Enumerable.Repeat(100, 100), growth.LevelUpExperience);
            Assert.Empty(growth.LevelUpMagics);
        });
    }

    private static void CompleteRuleForeignDisplayCase()
    {
        var random = new ScriptedRandom([.. Queue3, .. EnemyHit1]);
        var rig = MappedRuleStart(CapturedKeepFixture(65535, 1).Load(), MappedContent(60, 0, 65535), random, new BattleObjectScript(65535, 1, 5));
        SelectOriginalTwoAttacks(rig);
        var hook = new ClassicBattleRoleHook(ClassicBattleHookKind.Dying, 1, 1, 5);
        Assert.Equal(hook, rig.Script.PendingBattleHook);
        SetPrivateRuleEntry(rig, 65535, 1, 31);
        rig.Script.StartBattleHook();
        var display = Assert.IsType<TriggerDialogueRequest>(rig.Script.PendingDisplay);
        var fixture = Fixture();
        fixture.Commands[1] = ProposalCommand(1, 0xffff, "showDialog", new()
            { ["messageId"] = 10, ["descriptionLineWord"] = 0 });
        fixture.Commands[2] = ProposalCommand(2, 0, "end", new() { ["mode"] = "keep" });
        var foreignRandom = new ScriptedRandom([]);
        var foreign = new TriggerScriptSession(fixture.Load(), Language(), random: foreignRandom);
        foreign.Start("hooks", "npc", 43);
        var foreignCall = foreign.CallId;
        Assert.NotEqual(Guid.Empty, foreignCall);
        var foreignDisplay = Assert.IsType<TriggerDialogueRequest>(foreign.PendingDisplay);
        Assert.NotEqual(Guid.Empty, foreignDisplay.Id);
        Assert.NotEqual(display.Id, foreignDisplay.Id);
        CompleteCapturedKeepDisplay(foreignDisplay);
        var foreignState = foreignDisplay.Display.Current;
        var waitingState = display.Display.Current;
        Assert.False(rig.Script.AcknowledgeDisplay(foreignDisplay.Id));
        Assert.Equal(waitingState, display.Display.Current);
        Assert.Equal(0, rig.Values.ObjectScripts[(65535, 1)]);
        AssertForeign();
        CompleteCapturedKeepDisplay(display);
        var completed = display.Display.Current;
        Assert.False(rig.Script.AcknowledgeDisplay(foreignDisplay.Id));
        Assert.Equal(completed, display.Display.Current);
        Assert.Equal(0, rig.Values.ObjectScripts[(65535, 1)]);
        Assert.True(rig.Script.AcknowledgeDisplay(display.Id));
        Assert.Equal(5, rig.Values.ObjectScripts[(65535, 1)]);
        SetPrivateRuleEntry(rig, 65535, 1, 0);
        Assert.False(rig.Script.AcknowledgeDisplay(foreignDisplay.Id));
        Assert.False(rig.Script.AcknowledgeDisplay(display.Id));
        Assert.Equal(0, rig.Values.ObjectScripts[(65535, 1)]);
        Assert.Equal((28, 16, 44), (rig.Script.Caller, rig.Battle.Current.Combat.Players[1].Hp,
            rig.Battle.Current.Combat.LastAction!.Damage));
        random.AssertExhausted();
        AssertForeign();

        void AssertForeign()
        {
            Assert.Same(foreignDisplay, foreign.PendingDisplay);
            Assert.Equal(foreignState, foreignDisplay.Display.Current);
            Assert.Equal(DialogueDisplayPhase.Completed, foreignDisplay.Display.Current.Phase);
            Assert.Equal(TriggerScriptPhase.WaitingForDisplay, foreign.Phase);
            Assert.Equal(foreignCall, foreign.CallId);
            Assert.Equal((43, 1), (foreign.Caller, foreign.ReturnEntry));
            Assert.Null(foreign.PendingBattle);
            Assert.Null(foreign.PendingBattleHook);
            Assert.Null(foreign.RunningBattleHook);
            foreignRandom.AssertExhausted();
        }
    }
}
