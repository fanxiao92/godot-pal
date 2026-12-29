using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Xunit;
using static Pal.Core.Tests.TriggerScriptControlFlowTests;

namespace Pal.Core.Tests;

public sealed class ScriptPoisonResistanceTests
{
    [Theory]
    [InlineData(21, 41, true)]
    [InlineData(22, 60, false)]
    [InlineData(22, 61, true)]
    [InlineData(99, 41, false)]
    public void Ordinary_boost_changes_only_the_selected_register_before_the_next_poison_check(int field, int roll, bool poisoned)
    {
        var fixture = new HookFixture();
        fixture.Commands[1] = Command(1, 0x30, $$"""{"op":"boostStat","field":{{field}},"percent":50,"roleOperand":0}""");
        fixture.Commands[2] = Command(2, 0x29, """{"op":"applyPoisonToPlayer","scope":0,"objectId":10}""");
        fixture.Commands[3] = Command(3, 0, """{"op":"end","mode":"keep"}""");
        var role = MidbattleRoleHookTests.Content(60).InitialRoles[0] with { PoisonResistance = 40, FleeRate = 30 };
        var roles = new RoleLiveState([role]);
        var equipment = BattleEquipmentState.CreateEmpty();
        var poisons = new PartyPoisonState([0], [Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray()],
            new Dictionary<int, int> { [10] = 1 });
        var random = new PoisonRoll(roll);
        var script = new TriggerScriptSession(fixture.Load(), MidbattleRoleHookTests.Language(), random: random,
            roleLiveState: roles, equipmentState: equipment, partyPoisons: poisons);
        if (field == 99)
            Assert.Contains("temporary stat boost field 99", Assert.Throws<InvalidDataException>(() => script.StartAtAddress(1, 0)).Message);
        else
            script.StartAtAddress(1, 0);
        Assert.Equal(field == 99 ? 0 : 1, random.Checks);
        Assert.Equal(poisoned, poisons.IsPoisonedByKind(0, 10));
        Assert.Equal(field == 21 ? 15 : 0, equipment.FleeRateBonus(0));
        Assert.Equal(field == 22 ? 20 : 0, equipment.PoisonResistanceBonus(0));
        Assert.Equal(40, roles.Roles[0].PoisonResistance);
    }

    [Theory]
    [InlineData(21, 41, true, 0)]
    [InlineData(22, 60, false, 0)]
    [InlineData(22, 61, true, 0)]
    [InlineData(99, 41, false, 0)]
    [InlineData(22, 67, false, 7)]
    [InlineData(22, 68, true, 7)]
    public void Dying_hook_changes_the_next_enemy_strikes_item_check(int field, int roll, bool applied, int worn)
    {
        var fixture = new HookFixture();
        fixture.Commands[5] = Command(5, 0x30, $$"""{"op":"boostStat","field":{{field}},"percent":50,"roleOperand":0}""");
        fixture.Commands[6] = Command(6, 0x30, $$"""{"op":"boostStat","field":{{field}},"percent":50,"roleOperand":0}""");
        fixture.Commands[7] = Command(7, 0, """{"op":"end","mode":"keep"}""");
        fixture.Commands[1] = Command(1, 0x29, """{"op":"applyPoisonToPlayer","scope":0,"objectId":10}""");
        fixture.Commands[2] = Command(2, 0, """{"op":"end","mode":"keep"}""");
        var content = MidbattleRoleHookTests.Content(60);
        var roles = new RoleLiveState([content.InitialRoles[0], content.InitialRoles[1] with { PoisonResistance = 40 }]);
        var players = new[] { content.Players[0], content.Players[1] with { PoisonResistance = 40 } };
        var first = content.EnemyTeams[18][0];
        var second = first with { Dexterity = 400, Attack = -35, AttackEquivItem = 1, AttackEquivItemRate = 10 };
        var equipment = BattleEquipmentState.CreateEmpty();
        equipment.SetEffectRegisterField(1, 0, 22, worn);
        var random = new PoisonRoll(roll);
        var battle = ClassicBattleLifecycleSession.CreateWithCombatScripts(roles.Roles.Values.ToArray(), players,
            [first, second], content.GrowthByRole, random, equipment);
        battle.BindMagicContext(new RuntimeObjectUnionTable([new(0, ObjectUnionKind.Undetermined),
            new(1, ObjectUnionKind.Item, Item: new ItemObjectInfo(0, 0, 12, 0, 0, 0, 1))]), null);
        var hits = new List<(int Address, int Role)>();
        battle.BindCommandContext(runTriggerScript: (address, role) => { hits.Add((address, role)); return (address, true); });
        var rows = players.Select(p => new BattlePoisonRow(p.RoleId,
            Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray())).ToArray();
        var context = new BattleScriptContext(new([0, 1], 0, roles.Roles.Values.ToArray(), equipment.Capture(),
            rows, null, null, [], [], new(0, 0, false, 28, 28)));
        var script = TriggerScriptSession.ForBattleScript(fixture.Load(), MidbattleRoleHookTests.Language(), content,
            random, roles, context, 28, 28, battle, equipment: equipment);
        battle.SelectAttack(0, 0);
        battle.SelectAttack(1, 0);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(new ClassicBattleRoleHook(ClassicBattleHookKind.Dying, 1, 1, 5), script.PendingBattleHook);
        if (field == 99)
        {
            Assert.Contains("temporary stat boost field 99", Assert.Throws<InvalidDataException>(script.StartBattleHook).Message);
            Assert.Equal(0, random.Checks);
            return;
        }
        script.StartBattleHook();
        Assert.Equal(field == 21 ? 9 : 0, battle.Current.Combat.Players[1].BoostFlee);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(1, random.Checks);
        if (applied) Assert.Equal((12, 1), Assert.Single(hits));
        else Assert.Empty(hits);
        var poisons = new PartyPoisonState([1], [Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray()],
            new Dictionary<int, int> { [10] = 1 });
        new TriggerScriptSession(fixture.Load(), MidbattleRoleHookTests.Language(), random: random,
            roleLiveState: roles, equipmentState: equipment, partyPoisons: poisons).StartAtAddress(1, 1);
        Assert.Equal(2, random.Checks);
        Assert.Equal(applied, poisons.IsPoisonedByKind(1, 10));
        Assert.Equal(field == 22 ? 20 : 0, equipment.GetEffectRegisterField(1, BattleEquipmentState.SlotCount, 22));
    }

    [Theory]
    [InlineData(60, 0)]
    [InlineData(61, 1)]
    public void Battle_without_an_equipment_owner_replaces_the_local_boost(int roll, int expectedUses)
    {
        var random = new PoisonRoll(roll);
        var content = MidbattleRoleHookTests.Content(60);
        var player = content.Players[0] with { FriendDeathScript = 0, PoisonResistance = 40 };
        var enemy = content.EnemyTeams[18][0] with { AttackEquivItem = 1, AttackEquivItemRate = 10 };
        var battle = ClassicBattleSession.CreateWithCombatScripts(new([player], [enemy]), random);
        battle.BindMagicContext(new RuntimeObjectUnionTable([new(0, ObjectUnionKind.Undetermined),
            new(1, ObjectUnionKind.Item, Item: new ItemObjectInfo(0, 0, 12, 0, 0, 0, 1))]), null);
        int uses = 0;
        battle.BindCommandContext(runTriggerScript: (address, _) => { uses++; return (address, true); });
        Assert.False(battle.BoostPlayerStatByRole(0, 99, 50));
        Assert.True(battle.BoostPlayerStatByRole(0, 22, 100));
        Assert.True(battle.BoostPlayerStatByRole(0, 22, 50));
        battle.SelectAttack(0, 0);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(1, random.Checks);
        Assert.Equal(expectedUses, uses);
    }

    [Theory]
    [InlineData(3, ClassicBattlePhase.Won)]
    [InlineData(1, ClassicBattlePhase.Lost)]
    [InlineData(65535, ClassicBattlePhase.Escaped)]
    public void Settlement_removes_only_temporary_poison_resistance_after_the_last_script(int result, ClassicBattlePhase outcome)
    {
        var content = MidbattleRoleHookTests.Content(60);
        var equipment = BattleEquipmentState.CreateEmpty();
        const int extra = BattleEquipmentState.SlotCount;
        equipment.SetEffectRegisterField(1, 0, 22, 7);
        equipment.SetEffectRegisterField(1, extra, 21, 9);
        var enemy = content.EnemyTeams[18][0] with { TurnStartScript = 1, BattleEndScript = 2 };
        var battle = ClassicBattleLifecycleSession.CreateWithCombatScripts(
            [content.InitialRoles[1] with { PoisonResistance = 40 }], [content.Players[1] with { PoisonResistance = 40 }],
            [enemy], new Dictionary<int, ClassicBattleGrowthData> { [1] = content.GrowthByRole[1] },
            new PoisonRoll(60), equipment, runEnemyBattleEndScripts: true, runEnemyScript: (combat, _, _) =>
            {
                Assert.True(combat.BoostPlayerStatByRole(1, 22, 50));
                Assert.Equal(67, equipment.EffectivePoisonResistance(1, 40));
                combat.SetScriptBattleResult(result);
                return 0;
            });
        if (outcome == ClassicBattlePhase.Won)
        {
            Assert.NotNull(battle.PendingBattleEndScript);
            Assert.Equal(20, equipment.GetEffectRegisterField(1, extra, 22));
            battle.AcknowledgeBattleEndScript();
        }
        Assert.Equal(outcome, battle.Completion!.Outcome);
        Assert.Equal(40, battle.Current.Roles[1].PoisonResistance);
        Assert.Equal(9, equipment.GetEffectRegisterField(1, extra, 21));
        Assert.Equal(7, equipment.GetEffectRegisterField(1, 0, 22));
        Assert.Equal(0, equipment.GetEffectRegisterField(1, extra, 22));
    }

    private sealed class PoisonRoll(int roll) : IBattleRandom
    {
        public int Checks { get; private set; }
        public int NextInclusive(int from, int to)
        {
            if ((from, to) == (0, 1)) return 1;
            if ((from, to) != (1, 100)) return from;
            Checks++;
            return roll;
        }
        public float NextInclusive(float from, float to) => 1f;
    }
}
