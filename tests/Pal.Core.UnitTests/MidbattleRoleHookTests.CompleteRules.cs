// COMPLETE REPLACEMENT SUPPORT, PROPOSAL ONLY. Not compiled or run.
// Use with the complete main candidate and CompleteFormal/CompleteOracles only.
using System.Text.Json.Nodes;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.Tests;

public sealed partial class MidbattleRoleHookTests
{
    private sealed record MappedRuleRig(TriggerScriptSession Script,
        ClassicBattleLifecycleSession Battle, BattleScriptContext Values,
        RoleLiveState Roles, TriggerBattleContent Content, ScriptedRandom Random, TriggerBattleContent DeclaredContent);

    // Public rule constructors do not accept a live Name-bank reader. Project the
    // chosen CURRENT entry once into this privately owned rule start. Dynamic writes
    // during a formal battle are tested by the Session companion below, not claimed here.
    private static MappedRuleRig MappedRuleStart(TriggerEventCollection events,
        TriggerBattleContent source, ScriptedRandom random,
        params BattleObjectScript[] currentEntries)
    {
        var bank = currentEntries.ToDictionary(x => (x.ObjectId, x.SlotIndex), x => x.Entry);
        var players = source.Players.Select(player => player.NameObjectId is int name
            ? player with
            {
                FriendDeathScript = bank.GetValueOrDefault((name, 0), player.FriendDeathScript),
                DyingScript = bank.GetValueOrDefault((name, 1), player.DyingScript)
            } : player).ToArray();
        foreach (var player in players)
            if (player.NameObjectId is int name)
            {
                bank.TryAdd((name, 0), player.FriendDeathScript);
                bank.TryAdd((name, 1), player.DyingScript);
            }
        CompleteAssertDeclaredWords(source);
        var rows = source.InitialRoles.Values.Select(row =>
        {
            var player = players.Single(p => p.RoleId == row.RoleId);
            return player.NameObjectId is int name ? row with { NameWord = name } : row;
        }).ToArray();
        var content = new TriggerBattleContent(rows, players, source.GrowthByRole,
            source.EnemyTeams, source.RoleEquipment, source.EquipmentObjects.Values.ToArray(),
            source.PanelDeclaredRoles.ToArray());
        var roles = new RoleLiveState(rows);
        var equipment = BattleEquipmentState.Initialize(content);
        var party = players.Select(p => p.RoleId).ToArray();
        var values = new BattleScriptContext(new BattleStateSnapshot(party, party[0], rows,
            equipment.Capture(), party.Select(id => new BattlePoisonRow(id,
                Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())).ToArray(), null, null,
            bank.Select(x => new BattleObjectScript(x.Key.Item1, x.Key.Item2, x.Value)).ToArray(), [],
            new BattleScriptSnapshot(1, 0, false, 28, 28, [], [])));
        var battle = new ClassicBattleLifecycleSession(rows, players, content.EnemyTeams[18],
            content.GrowthByRole, random, equipment, runEnemyBattleEndScripts: true);
        var script = TriggerScriptSession.ForBattleScript(events, Language(), content, random,
            roles, values, 28, 28, battle, equipment: equipment);
        Assert.Equal(bank.OrderBy(row => row.Key), values.ObjectScripts.OrderBy(row => row.Key));
        return new(script, battle, values, roles, content, random, source);
    }

    private static TriggerBattleContent MappedContent(int hp1, int name0, int name1,
        int friend0 = 0, int dying0 = 0, int friend1 = 0, int dying1 = 0)
    {
        var source = Content(hp1);
        return new(source.InitialRoles.Values.ToArray(),
            [source.Players[0] with { NameObjectId = name0, FriendDeathScript = friend0, DyingScript = dying0 },
             source.Players[1] with { NameObjectId = name1, FriendDeathScript = friend1, DyingScript = dying1 }],
            source.GrowthByRole, source.EnemyTeams, source.RoleEquipment,
            source.EquipmentObjects.Values.ToArray(), source.PanelDeclaredRoles.ToArray());
    }

    private static void SelectOriginalTwoAttacks(MappedRuleRig rig)
    {
        rig.Battle.SelectAttack(0, 0);
        rig.Battle.SelectAttack(1, 0);
        Assert.True(rig.Battle.ResolveNextAction());
    }

    private static void SetPrivateRuleEntry(MappedRuleRig rig, int name, int slot, int entry)
    {
        var fixture = Fixture();
        fixture.Commands[1] = ProposalCommand(1, 0x90, "setObjectScript", new()
            { ["objectId"] = name, ["value"] = entry, ["slotIndex"] = slot });
        fixture.Commands[2] = ProposalCommand(2, 0, "end", new() { ["mode"] = "keep" });
        var writer = TriggerScriptSession.ForBattleScript(fixture.Load(), Language(), rig.Content,
            rig.Random, rig.Roles, rig.Values, 28, 28);
        writer.Start("hooks", "npc", 28);
        Assert.Equal(TriggerScriptPhase.Completed, writer.Phase);
        Assert.Equal(entry, rig.Values.ObjectScripts[(name, slot)]);
    }

    private void Proposed_current_dying_projection_keeps_the_original_44_damage_and_16_HP(int currentEntry)
    {
        var random = new ScriptedRandom([.. Queue3, .. EnemyHit1]);
        var rig = MappedRuleStart(Fixture().Load(),
            MappedContent(60, 0, 65535, dying1: currentEntry == 0 ? 5 : 0), random,
            new BattleObjectScript(65535, 1, currentEntry));
        SelectOriginalTwoAttacks(rig);
        Assert.Equal((16, 240), (rig.Battle.Current.Roles[1].Hp, rig.Battle.Current.Roles[1].MaxHp));
        Assert.Equal(16, rig.Battle.Current.Combat.Players[1].Hp);
        Assert.Equal(100, rig.Battle.Current.Combat.Players[0].Hp);
        Assert.Equal(44, rig.Battle.Current.Combat.LastAction!.Damage);
        CompleteAssertRuleEnemyAction(rig.Battle.Current.Combat, 1, 1, 44);
        CompleteAssertRuleRows(rig.Battle.Current.Roles, 100, 20, 16, 10, 0, 0, 0);
        Assert.Equal(ClassicBattleSide.Enemy, rig.Battle.Current.Combat.LastAction.Attacker);
        Assert.Equal(currentEntry, rig.Values.ObjectScripts[(65535, 1)]);
        Assert.Equal(28, rig.Script.Caller);
        Assert.Null(rig.Script.RunningBattleHook);
        if (currentEntry == 0)
        {
            Assert.Equal(ClassicBattlePhase.Resolving, rig.Battle.Current.Combat.Phase);
            Assert.Null(rig.Script.PendingBattleHook);
        }
        else
        {
            Assert.Equal(ClassicBattlePhase.RoleHook, rig.Battle.Current.Combat.Phase);
            Assert.Equal(new ClassicBattleRoleHook(ClassicBattleHookKind.Dying, 1, 1, 5),
                rig.Script.PendingBattleHook);
        }
        random.AssertExhausted();
    }

    private void Proposed_current_friend_projection_uses_the_actual_coverer_Name(int covererName, int currentEntry)
    {
        var random = new ScriptedRandom([.. Queue3, .. EnemyHit1]);
        var content = MappedContent(40, covererName, covererName == 0 ? 65535 : 0,
            friend0: currentEntry == 0 ? 31 : 0, friend1: currentEntry == 0 ? 31 : 0);
        var rig = MappedRuleStart(Fixture().Load(), content, random, new BattleObjectScript(covererName, 0, currentEntry));
        SelectOriginalTwoAttacks(rig);
        Assert.Equal((0, 240), (rig.Battle.Current.Roles[1].Hp, rig.Battle.Current.Roles[1].MaxHp));
        CompleteAssertRuleRows(rig.Battle.Current.Roles, 100, 20, 0, 10, 0, 0, 0);
        Assert.Equal(0, rig.Battle.Current.Combat.Players[1].Hp);
        CompleteAssertRuleEnemyAction(rig.Battle.Current.Combat, 1, 1, 40);
        Assert.Equal(100, rig.Battle.Current.Combat.Players[0].Hp);
        Assert.Equal(ClassicBattleSide.Enemy, rig.Battle.Current.Combat.LastAction!.Attacker);
        Assert.Null(rig.Battle.Completion);
        if (currentEntry == 0) Assert.Null(rig.Script.PendingBattleHook);
        else Assert.Equal(new ClassicBattleRoleHook(ClassicBattleHookKind.FriendDeath, 0, 0, 31), rig.Script.PendingBattleHook);
        Assert.Equal(currentEntry, rig.Values.ObjectScripts[(covererName, 0)]);
        random.AssertExhausted();
    }

    private void Proposed_alias_Name_zero_retains_every_original_hit_word(int targetPartyIndex,
        int expectedHp, int expectedOtherHp, int expectedDamage)
    {
        var source = MappedContent(60, 0, 0);
        if (targetPartyIndex == 0)
            source = new TriggerBattleContent(
                source.InitialRoles.Values.Select(r => r.RoleId == 0 ? r with { Hp = 40, MaxHp = 200, CoveredByRoleId = 1 } : r).ToArray(),
                source.Players.Select(p => p.RoleId == 0 ? p with { Hp = 40, MaxHp = 200, CoveredByRoleId = 1 } : p).ToArray(),
                source.GrowthByRole, source.EnemyTeams);
        var random = new ScriptedRandom([.. Queue3, .. (targetPartyIndex == 0 ? EnemyHit0 : EnemyHit1)]);
        var rig = MappedRuleStart(CapturedKeepFixture(0, 1).Load(), source, random, new BattleObjectScript(0, 1, 5));
        SelectOriginalTwoAttacks(rig);
        Assert.Equal(expectedHp, rig.Battle.Current.Roles[targetPartyIndex].Hp);
        CompleteAssertRuleRows(rig.Battle.Current.Roles, targetPartyIndex == 0 ? expectedHp : expectedOtherHp, 20, targetPartyIndex == 1 ? expectedHp : expectedOtherHp, 10, 0, 0, 0, targetPartyIndex == 0 ? 1 : 2);
        CompleteAssertRuleCombat(rig.Battle.Current.Combat, targetPartyIndex == 0 ? expectedHp : expectedOtherHp, targetPartyIndex == 1 ? expectedHp : expectedOtherHp, 43, ClassicBattlePhase.RoleHook, true);
        Assert.Equal(expectedOtherHp, rig.Battle.Current.Roles[1 - targetPartyIndex].Hp);
        var action = Assert.IsType<ClassicBattleAction>(rig.Battle.Current.Combat.LastAction);
        Assert.Equal((ClassicBattleSide.Enemy, 0, targetPartyIndex, expectedDamage),
            (action.Attacker, action.ActorIndex, action.TargetIndex, action.Damage));
        Assert.False(action.Evaded);
        Assert.Null(action.CovererPartyIndex);
        Assert.Equal(43, rig.Battle.Current.Combat.Enemies[0].Hp);
        CompleteAssertRuleEnemyAction(rig.Battle.Current.Combat, targetPartyIndex, targetPartyIndex, expectedDamage);
        Assert.Equal(new ClassicBattleRoleHook(ClassicBattleHookKind.Dying, targetPartyIndex, targetPartyIndex, 5),
            rig.Script.PendingBattleHook);
        random.AssertExhausted();
    }

    private void Proposed_captured_Name_return_keeps_the_original_private_entry(string exit,
        int nameObjectId, int targetPartyIndex)
    {
        var fixture = CapturedKeepFixture(nameObjectId, 1);
        if (exit == "pc-zero")
            fixture.Commands[7] = ProposalCommand(7, 6, "randomJump", new()
                { ["rate"] = 0, ["to"] = "L0000" });
        if (exit == "cross-file")
        {
            fixture.Index["files"] = new JsonArray("hooks", "rolehooks");
            var roleCommands = new JsonArray();
            while (fixture.Commands.Count > 5)
            {
                roleCommands.Add(fixture.Commands[5]!.DeepClone());
                fixture.Commands.RemoveAt(5);
            }
            fixture.Commands[4]!["next"] = "rolehooks#L0005";
            fixture.Files["hooks"]["entries"]![1]!["target"] = "rolehooks#L0005";
            fixture.Files["hooks"]["entries"]![2]!["target"] = "rolehooks#L001F";
            fixture.Files.Add("rolehooks", new JsonObject { ["formatVersion"] = 1, ["profile"] = "faithful",
                ["fileId"] = "rolehooks", ["entries"] = new JsonArray(), ["commands"] = roleCommands });
        }
        var content = MappedContent(60, 0, nameObjectId);
        if (targetPartyIndex == 0)
            content = new(content.InitialRoles.Values.Select(r => r.RoleId == 0
                    ? r with { Hp = 40, MaxHp = 200, CoveredByRoleId = 1 } : r).ToArray(),
                content.Players.Select(p => p.RoleId == 0
                    ? p with { Hp = 40, MaxHp = 200, CoveredByRoleId = 1 } : p).ToArray(),
                content.GrowthByRole, content.EnemyTeams);
        var hit = targetPartyIndex == 0 ? EnemyHit0 : EnemyHit1;
        var random = new ScriptedRandom(exit == "pc-zero"
            ? [.. Queue3, .. hit, I(1, 100, 1)] : [.. Queue3, .. hit]);
        var rig = MappedRuleStart(fixture.Load(), content, random, new BattleObjectScript(nameObjectId, 1, 5));
        SelectOriginalTwoAttacks(rig);
        Assert.Equal(targetPartyIndex == 0 ? (12, 60, 28) : (16, 100, 44),
            (rig.Battle.Current.Combat.Players[targetPartyIndex].Hp,
            rig.Battle.Current.Combat.Players[1 - targetPartyIndex].Hp, rig.Battle.Current.Combat.LastAction!.Damage));
        var hook = new ClassicBattleRoleHook(ClassicBattleHookKind.Dying, targetPartyIndex, targetPartyIndex, 5);
        Assert.Equal(hook, rig.Script.PendingBattleHook);
        SetPrivateRuleEntry(rig, nameObjectId, 1, 31);
        Assert.Equal(hook, rig.Script.PendingBattleHook); // detection captured X=5 before Z=31
        int parkedReturn = rig.Script.ReturnEntry;
        rig.Script.StartBattleHook();
        var display = Assert.IsType<TriggerDialogueRequest>(rig.Script.PendingDisplay);
        Assert.Equal((11, 11), (display.Content.StartMessageId, display.Content.EndMessageId));
        Assert.Equal(new TriggerPosition(exit == "cross-file" ? "rolehooks" : "hooks", "L0006", 6),
            Assert.Single(display.MessageReferences).Position);
        Assert.Equal(0, rig.Values.ObjectScripts[(nameObjectId, 1)]); // Y=0 is private while blocked
        Assert.Equal(targetPartyIndex, rig.Script.Caller);
        Assert.Equal(hook, rig.Script.RunningBattleHook);
        Assert.Equal(parkedReturn, rig.Script.ReturnEntry);
        Assert.Equal(new TriggerPosition(exit == "cross-file" ? "rolehooks" : "hooks", "L0007", 7), rig.Script.CurrentPosition);
        Assert.False(rig.Script.AcknowledgeDisplay(Guid.Empty));
        Assert.False(rig.Script.AcknowledgeDisplay(display.Id));
        CompleteCapturedKeepDisplay(display);
        Assert.Equal(0, rig.Values.ObjectScripts[(nameObjectId, 1)]);
        Assert.True(rig.Script.AcknowledgeDisplay(display.Id));
        Assert.Equal(5, rig.Values.ObjectScripts[(nameObjectId, 1)]);
        Assert.Equal(28, rig.Script.Caller);
        Assert.Equal(parkedReturn, rig.Script.ReturnEntry);
        Assert.Null(rig.Script.RunningBattleHook);
        Assert.Equal(ClassicBattlePhase.Resolving, rig.Battle.Current.Combat.Phase);
        Assert.Equal(new TriggerPosition(exit == "cross-file" ? "rolehooks" : "hooks",
            exit == "pc-zero" ? "L0000" : "L0007", exit == "pc-zero" ? 0 : 7), rig.Script.CurrentPosition);
        SetPrivateRuleEntry(rig, nameObjectId, 1, 0);
        Assert.False(rig.Script.AcknowledgeDisplay(display.Id));
        Assert.Equal(0, rig.Values.ObjectScripts[(nameObjectId, 1)]);
        random.AssertExhausted();
    }

    // Formal companion: no ScriptedRandom, no private Lifecycle, real owned result and
    // unchanged shared owners until ACK. A script hook causes the terminal outcome.


    private void Proposed_friend_keep_uses_coverer_caller_and_restores_its_captured_entry()
    {
        var random = new ScriptedRandom([.. Queue3, .. EnemyHit1]);
        var rig = MappedRuleStart(CapturedKeepFixture(0, 0).Load(), MappedContent(40, 0, 65535), random, new BattleObjectScript(0, 0, 5));
        SelectOriginalTwoAttacks(rig);
        Assert.Equal(0, rig.Battle.Current.Combat.Players[1].Hp);
        Assert.Equal(100, rig.Battle.Current.Combat.Players[0].Hp);
        var hook = new ClassicBattleRoleHook(ClassicBattleHookKind.FriendDeath, 0, 0, 5);
        Assert.Equal(hook, rig.Script.PendingBattleHook);
        SetPrivateRuleEntry(rig, 0, 0, 31);
        rig.Script.StartBattleHook();
        Assert.Equal(0, rig.Script.Caller);
        Assert.Equal(hook, rig.Script.RunningBattleHook);
        int parkedReturn = rig.Script.ReturnEntry;
        Assert.Equal(new TriggerPosition("hooks", "L0007", 7), rig.Script.CurrentPosition);
        Assert.Equal(0, rig.Values.ObjectScripts[(0, 0)]);
        var display = Assert.IsType<TriggerDialogueRequest>(rig.Script.PendingDisplay);
        Assert.Equal((11, 11), (display.Content.StartMessageId, display.Content.EndMessageId));
        Assert.False(rig.Script.AcknowledgeDisplay(display.Id));
        CompleteCapturedKeepDisplay(display);
        Assert.Equal(0, rig.Values.ObjectScripts[(0, 0)]);
        Assert.True(rig.Script.AcknowledgeDisplay(display.Id));
        Assert.Equal(5, rig.Values.ObjectScripts[(0, 0)]);
        Assert.Equal(28, rig.Script.Caller);
        Assert.Equal(parkedReturn, rig.Script.ReturnEntry);
        Assert.Equal(new TriggerPosition("hooks", "L0007", 7), rig.Script.CurrentPosition);
        Assert.Equal(ClassicBattlePhase.Resolving, rig.Battle.Current.Combat.Phase);
        SetPrivateRuleEntry(rig, 0, 0, 0);
        Assert.False(rig.Script.AcknowledgeDisplay(display.Id));
        Assert.Equal(0, rig.Values.ObjectScripts[(0, 0)]);
        random.AssertExhausted();
    }

    private void Proposed_two_rule_starts_retain_the_60_then_116_damage_oracle()
    {
        var source = MappedContent(60, 0, 65535);
        source = new(source.InitialRoles.Values.ToArray(), source.Players, source.GrowthByRole,
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>>
                { [18] = [source.EnemyTeams[18][0] with { Attack = 80 }] });
        Assert.Equal((7, 0, 43, 80, 0, 500, 1), (source.EnemyTeams[18][0].Id, source.EnemyTeams[18][0].Level, source.EnemyTeams[18][0].Hp, source.EnemyTeams[18][0].Attack, source.EnemyTeams[18][0].Defense, source.EnemyTeams[18][0].Dexterity, source.EnemyTeams[18][0].PhysicalResistance));
        var random = new ScriptedRandom([.. Queue3, .. EnemyHit1, .. Strike, .. Queue3, .. EnemyHit1]);
        var first = MappedRuleStart(Fixture().Load(), source, random,
            new(0, 0, 0), new(0, 1, 0), new(65535, 0, 0), new(65535, 1, 0));
        CompleteAssertRuleRows(first.Battle.Current.Roles, 100, 20, 60, 10, 0, 0, 0);
        CompleteAssertRuleCombat(first.Battle.Current.Combat, 100, 60, 43, ClassicBattlePhase.Selecting, false);
        SelectOriginalTwoAttacks(first);
        CompleteAssertRuleRows(first.Battle.Current.Roles, 100, 20, 0, 10, 0, 0, 0);
        CompleteAssertRuleCombat(first.Battle.Current.Combat, 100, 0, 43, ClassicBattlePhase.Resolving, true);
        CompleteAssertRuleEnemyAction(first.Battle.Current.Combat, 1, 1, 60);
        Assert.Equal(60, first.Battle.Current.Combat.LastAction!.Damage);
        Assert.Equal((100, 0), (first.Battle.Current.Combat.Players[0].Hp, first.Battle.Current.Combat.Players[1].Hp));
        Assert.True(first.Battle.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Won, first.Battle.Current.Combat.Phase);
        CompleteAssertRuleRows(first.Battle.Current.Roles, 150, 35, 120, 125, 0, 1, 2);
        CompleteAssertRuleCombat(first.Battle.Current.Combat, 100, 0, 0, ClassicBattlePhase.Won, true, 1, 2);
        Assert.Equal(new ClassicBattleAction(1, ClassicBattleSide.Player, 7, 43, false, false)
            { ActorIndex = 0, TargetIndex = 0 }, first.Battle.Current.Combat.LastAction);
        Assert.Null(first.Battle.Current.Combat.PendingRoleHook);
        Assert.Null(first.Battle.PendingBattleEndScript);
        var settlement = Assert.IsType<ClassicBattleVictorySettlement>(first.Battle.VictorySettlement);
        Assert.Equal((0, 0), (settlement.ExperienceGranted, settlement.CashGranted));
        Assert.Equal(new[] { 0, 1 }, settlement.Growth.Select(row => row.RoleId));
        Assert.All(settlement.Growth, row => { Assert.Equal((2, 2), (row.LevelBefore, row.LevelAfter)); Assert.Empty(row.LearnedMagics); });
        var settled = first.Battle.Current.Roles.Values.ToArray();
        Assert.Equal((150, 35, 120, 125), (first.Battle.Current.Roles[0].Hp, first.Battle.Current.Roles[0].Mp,
            first.Battle.Current.Roles[1].Hp, first.Battle.Current.Roles[1].Mp));
        var secondContent = new TriggerBattleContent(settled,
            source.Players.Select(p => p with { Hp = first.Battle.Current.Roles[p.RoleId].Hp,
                MaxHp = first.Battle.Current.Roles[p.RoleId].MaxHp }).ToArray(), source.GrowthByRole, source.EnemyTeams);
        var second = MappedRuleStart(Fixture().Load(), secondContent, random, new BattleObjectScript(65535, 1, 5));
        CompleteAssertRuleRows(second.Battle.Current.Roles, 150, 35, 120, 125, 0, 0, 0);
        CompleteAssertRuleCombat(second.Battle.Current.Combat, 150, 120, 43, ClassicBattlePhase.Selecting, false);
        SelectOriginalTwoAttacks(second);
        CompleteAssertRuleCombat(second.Battle.Current.Combat, 150, 4, 43, ClassicBattlePhase.RoleHook, true);
        CompleteAssertRuleRows(second.Battle.Current.Roles, 150, 35, 4, 125, 0, 0, 0);
        CompleteAssertRuleEnemyAction(second.Battle.Current.Combat, 1, 1, 116);
        Assert.Null(second.Battle.Completion);
        Assert.Null(second.Battle.VictorySettlement);
        Assert.Null(second.Battle.PendingBattleEndScript);
        Assert.Equal(new[] { (0, 0), (0, 1), (65535, 0), (65535, 1) }, second.Values.ObjectScripts.Keys.OrderBy(key => key));
        Assert.Equal(new[] { 0, 0, 0, 5 }, second.Values.ObjectScripts.OrderBy(row => row.Key).Select(row => row.Value));
        Assert.Equal(116, second.Battle.Current.Combat.LastAction!.Damage);
        Assert.Equal((150, 4), (second.Battle.Current.Combat.Players[0].Hp, second.Battle.Current.Combat.Players[1].Hp));
        Assert.Equal(new ClassicBattleRoleHook(ClassicBattleHookKind.Dying, 1, 1, 5), second.Script.PendingBattleHook);
        random.AssertExhausted();
    }

    private static JsonObject ProposalCommand(int address, int opcode, string op, JsonObject fields)
    {
        fields["label"] = $"L{address:X4}";
        fields["op"] = op;
        fields["next"] = $"L{address + 1:X4}";
        fields["source"] = new JsonObject { ["index"] = address, ["opcode"] = opcode,
            ["operands"] = new JsonArray(0, 0, 0) };
        return fields;
    }




}
