using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Xunit;
using static Pal.Core.Tests.TriggerScriptControlFlowTests;

namespace Pal.Core.Tests;

public sealed class ScriptEquipmentHandoffTests
{
    private const int Cap = 170;
    private readonly HookFixture fixture = new();
    private readonly TriggerBattleContent content;

    public ScriptEquipmentHandoffTests()
    {
        var seed = MidbattleRoleHookTests.Content(60);
        int[] worn = [Cap, 0, 0, 0, 0, 0];
        var grid = Enumerable.Range(0, 6).Select(id => (IReadOnlyList<int>)(id == 0 ? worn : new int[6])).ToArray();
        var cap = new BattleEquipmentObject(Cap, Enumerable.Repeat(new BattleEquipmentEffect(10, 0, 0, 0, new int[9]), 6).ToArray());
        var role = seed.InitialRoles[0] with { Equipment = worn, Attack = 40, Dexterity = 100, PoisonResistance = 40 };
        content = new([role], [seed.Players[0] with { Equipment = worn, FriendDeathScript = 0 }],
            new Dictionary<int, ClassicBattleGrowthData> { [0] = seed.GrowthByRole[0] },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = [new(7, 0, 1, 0, 0, 500, 1)] },
            grid, [cap], panelDeclaredRoles: [0], allowFullRoster: true);
    }

    [Theory]
    [InlineData(0x1A, 0)]
    [InlineData(0x19, 0)]
    [InlineData(0x1A, Cap)]
    [InlineData(0x19, Cap)]
    public void Direct_head_word_write_reaches_the_next_battle_without_returning_stock(int opcode, int expected)
    {
        fixture.Commands[1] = opcode == 0x1A
            ? Command(1, opcode, $$"""{"op":"setPlayerStat","field":11,"value":{{expected}},"roleOperand":1}""")
            : Command(1, opcode, $$"""{"op":"incPlayerAttr","field":11,"delta":{{expected - Cap}},"roleOperand":1}""");
        fixture.Commands[2] = Command(2, 0, """{"op":"end","mode":"keep"}""");
        using var random = OriginalBattleRandom.FromState(12345);
        var roles = new RoleLiveState([content.InitialRole]);
        var gear = BattleEquipmentState.Initialize(content);
        var stock = new InventoryLiveState([new(Cap, 2, 0)]);
        var trigger = TriggerScriptSession.ForSharedRoles(fixture.Load(), MidbattleRoleHookTests.Language(), content,
            random, roles, inventoryLiveState: stock, equipmentState: gear);
        trigger.StartAtAddress(1, 28);
        Assert.Equal(expected, roles.GetField(0, 11));
        Assert.Equal(expected, gear.Equipment(0)[0]);
        Assert.Equal(2, stock.GetAmount(Cap));
        trigger.StartAtAddress(3, 28);
        var session = trigger.PendingBattle!.Session;
        Assert.Equal(expected == 0 ? 40 : 50, session.Current.Players[0].Attack);
        Assert.Equal(2, Assert.Single(session.State.Inventory!).Amount);
    }

    [Theory]
    [InlineData(0, ClassicBattlePhase.Selecting)]
    [InlineData(1, ClassicBattlePhase.Resolving)]
    public void Story_entry_projects_only_the_live_sleep_word(int rounds, ClassicBattlePhase phase)
    {
        using var random = OriginalBattleRandom.FromState(12345);
        var roles = new RoleLiveState([content.InitialRole]);
        Assert.True(roles.SetStatus(0, (int)BattleStatus.Sleep, rounds));
        var trigger = TriggerScriptSession.ForSharedRoles(fixture.Load(), MidbattleRoleHookTests.Language(), content,
            random, roles, equipmentState: BattleEquipmentState.Initialize(content));
        trigger.StartAtAddress(3, 28);
        var battle = trigger.PendingBattle!.Session;
        Assert.Equal(phase, battle.Current.Phase);
        Assert.Equal(rounds, battle.Current.Players[0].Statuses.ElementAtOrDefault((int)BattleStatus.Sleep));
        Assert.Equal(50, battle.Current.Players[0].Attack);
    }

    [Theory]
    [InlineData(1, Cap, 50)]
    [InlineData(2, 0, 40)]
    public void Enemy_ready_removal_survives_result_publication_and_the_next_battle(int count, int expected, int attack)
    {
        fixture.Commands[5] = Command(5, 0x20, $$"""{"op":"removeItem","itemId":170,"count":{{count}},"shortageTarget":null}""");
        fixture.Commands[6] = Command(6, 0x30, """{"op":"boostStat","field":22,"percent":50,"roleOperand":1}""");
        fixture.Commands[7] = Command(7, 0, """{"op":"end","mode":"keep"}""");
        var enemy = content.EnemyTeams[18][0] with { ReadyScript = 5 };
        var campaign = new TriggerBattleContent([content.InitialRole], content.Players, content.GrowthByRole,
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = [enemy] }, content.RoleEquipment,
            content.EquipmentObjects.Values.ToArray(), panelDeclaredRoles: [0], allowFullRoster: true);
        using var random = OriginalBattleRandom.FromState(12345);
        var roles = new RoleLiveState([content.InitialRole]);
        var gear = BattleEquipmentState.Initialize(content);
        var stock = new InventoryLiveState([new(Cap, 1, 0)]);
        var poisons = new PartyPoisonState([0], [Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()], new Dictionary<int, int>());
        var trigger = TriggerScriptSession.ForSharedRoles(fixture.Load(), MidbattleRoleHookTests.Language(), campaign,
            random, roles, inventoryLiveState: stock, equipmentState: gear, partyPoisons: poisons);
        trigger.StartAtAddress(3, 28);
        var request = trigger.PendingBattle!;
        var session = request.Session;
        Assert.Equal(50, session.Current.Players[0].Attack);
        session.SelectAttack(0, 0);
        Assert.True(session.Advance());
        var afterEnemy = session.State;
        Assert.Equal(20, BattleEquipmentState.FromSnapshot(afterEnemy.Equipment).PoisonResistanceBonus(0));
        Assert.Equal(expected, afterEnemy.Equipment.Items[0][0]);
        Assert.Equal(expected, Assert.Single(afterEnemy.Roles).Equipment[0]);
        Assert.Equal(1, stock.GetAmount(Cap));
        Assert.True(session.Advance());
        var result = Assert.IsType<BattleResult>(session.Result);
        Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
        Assert.Equal(0, BattleEquipmentState.FromSnapshot(result.State.Equipment).PoisonResistanceBonus(0));
        Assert.True(trigger.AcknowledgeBattle(request.Id, result));
        Assert.Equal(expected, roles.GetField(0, 11));
        Assert.Equal(expected, gear.Equipment(0)[0]);
        Assert.Equal(0, stock.GetAmount(Cap));
        Assert.Equal(40, gear.EffectivePoisonResistance(0, roles.GetField(0, 22)));
        trigger.StartAtAddress(3, 28);
        var next = trigger.PendingBattle!.Session;
        Assert.Equal(attack, next.Current.Players[0].Attack);
        Assert.Equal(0, BattleEquipmentState.FromSnapshot(next.State.Equipment).PoisonResistanceBonus(0));
        Assert.Equal(0, new InventoryLiveState(next.State.Inventory!).GetAmount(Cap));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mismatched_role_and_equipment_are_still_rejected_before_any_draw(bool roleWearsCap)
    {
        using var random = OriginalBattleRandom.FromState(12345);
        var roles = new RoleLiveState([content.InitialRole]);
        var gear = BattleEquipmentState.Initialize(content);
        if (roleWearsCap)
            gear = BattleEquipmentState.Initialize(Enumerable.Range(0, 6).Select(_ => (IReadOnlyList<int>)new int[6]).ToArray(), content.EquipmentObjects);
        else roles.SetField(0, 11, 0);
        var trigger = TriggerScriptSession.ForSharedRoles(fixture.Load(), MidbattleRoleHookTests.Language(), content,
            random, roles, equipmentState: gear);
        Assert.Contains("mismatched combat player", Assert.Throws<InvalidDataException>(() => trigger.StartAtAddress(3, 28)).Message);
        Assert.Null(trigger.PendingBattle);
        Assert.Equal(12345u, random.CurrentState);
    }
}
