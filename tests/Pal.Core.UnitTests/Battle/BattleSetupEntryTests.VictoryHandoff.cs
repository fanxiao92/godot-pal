using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.Tests;

public sealed partial class BattleSetupEntryTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(65535)]
    public void Victory_handoff_keeps_the_main_loop_result_after_the_last_enemy_script(int? write)
    {
        var scripts = Scripts(
            Command(1, 0x1B, "changeHp", new() { ["scope"] = 1, ["amount"] = -11 }),
            Command(2, 0x1C, "changeMp", new() { ["scope"] = 1, ["amount"] = -5 }),
            write is int word ? Command(3, 0x89, "setBattleResult", new() { ["result"] = word })
                : Command(3, 0, "end", new() { ["mode"] = "keep" }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, battleEndScript: 1,
            enemy: new ClassicBattleEnemy(7, 0, 1, 0, 0, 0, 1) { Cash = 23, Experience = 17 });
        var battle = BattleSession.StartPresented(setup, data);
        battle.SelectAttack(0, 0);
        Assert.True(battle.Advance());
        var pause = Assert.IsType<BattlePause>(battle.PendingPause);
        Assert.Equal(("battleEnd", 1), (pause.Kind, pause.ScriptAddress));
        Assert.Null(battle.Result);
        Assert.Equal(ClassicBattlePhase.Won, battle.Current.Phase);
        Assert.Equal((17, 23), (battle.Settlement!.ExperienceGranted, battle.Settlement.CashGranted));
        Assert.Equal(146u, battle.State.Cash);
        var before = battle.State.Roles.Single(r => r.RoleId == 0);
        Assert.Equal((22, 100, 20), (before.PrimaryExperience.Value, before.Hp, before.Mp));
        Assert.Equal(new PoisonSlot(44, 9), battle.State.Poisons[0].Slots[15]);

        Assert.True(battle.Acknowledge(pause.Sequence));
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(write, result.ScriptResultWord);
        Assert.Equal((17, 23), (result.ExperienceGranted, result.CashGranted));
        Assert.Equal(146u, result.State.Cash);
        var after = result.State.Roles.Single(r => r.RoleId == 0);
        Assert.Equal((22, 119, 32), (after.PrimaryExperience.Value, after.Hp, after.Mp));
        Assert.Equal(new PoisonSlot(0, 0), result.State.Poisons[0].Slots[15]);
        Assert.Equal((ClassicBattlePhase.Won, 20), (result.Outcome, result.BranchAddress));
        Assert.Equal(ClassicBattlePhase.Won, battle.Current.Phase);
        Assert.False(battle.Acknowledge(pause.Sequence));
        Assert.False(battle.Advance());
        Assert.Same(result, battle.Result);
    }

    [Fact]
    public void Victory_handoff_runs_both_slots_then_publishes_the_winning_continuation_once()
    {
        var scripts = Scripts(
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = false, ["lossTarget"] = "L0004", ["fleeTarget"] = "L0006" }),
            Command(2, 0x1E, "changeCash", new() { ["amount"] = 10, ["to"] = "L0003" }),
            Command(4, 0x1E, "changeCash", new() { ["amount"] = 100, ["to"] = "L0005" }),
            Command(6, 0x1E, "changeCash", new() { ["amount"] = 200, ["to"] = "L0007" }),
            Command(8, 0x89, "setBattleResult", new() { ["result"] = 65535 }),
            Command(9, 0x1F, "addItem", new() { ["itemId"] = 30, ["count"] = 1 }),
            Command(10, 0x2D, "setStatusPlayer", new() { ["status"] = 6, ["rounds"] = 5 }),
            Command(12, 0x49, "setState", new() { ["eventObjectId"] = 2, ["state"] = 5 }),
            Command(13, 0x8A, "enableAutoBattle", new()),
            Command(14, 0x89, "setBattleResult", new() { ["result"] = 1 }));
        var live = WorldCommitFixture.Create(scripts, battleEndScripts: [8, 12]);
        using var random = live.Random;
        live.Equipment.SetEffectRegisterField(0, 6, 22, 20);
        live.Equipment.SetEffectRegisterField(5, 6, 22, 30);
        Assert.Equal(0, live.Roles.Roles[0].Statuses[(int)BattleStatus.Protect]);
        live.Trigger.StartAtAddress(1, 1);
        var request = Assert.IsType<TriggerBattleRequest>(live.Trigger.PendingBattle);
        var battle = request.Session;
        for (int target = 0; target < 2; target++)
        {
            battle.SelectAttack(0, target);
            for (int i = 0; i < 8 && battle.Current.Phase == ClassicBattlePhase.Resolving; i++)
            {
                Assert.True(battle.Advance());
                battle.AcknowledgeRoundBoundary();
            }
        }
        Assert.Equal(137u, battle.State.Cash);
        foreach (var (entry, slot) in new[] { (8, 0), (12, 1) })
        {
            var pending = Assert.IsType<BattlePause>(battle.PendingPause);
            Assert.Equal(("battleEnd", entry, slot), (pending.Kind, pending.ScriptAddress, pending.Caller));
            Assert.Null(battle.Result);
            Assert.Equal(slot == 0 ? 0 : 5, battle.State.Roles[0].Statuses[(int)BattleStatus.Protect]);
            Assert.True(battle.Acknowledge(pending.Sequence));
            Assert.False(battle.Acknowledge(pending.Sequence));
        }
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal((ClassicBattlePhase.Won, 2), (result.Outcome, result.BranchAddress));
        Assert.Equal(1, result.ScriptResultWord);
        Assert.True(result.State.Script.AutoBattle);
        Assert.Equal(123u, live.Cash.Cash);
        Assert.Equal(4, live.Inventory.GetAmount(30));
        Assert.Equal(1, live.World.AllObjects.Single(o => o.Id == 2).State);
        Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result));
        Assert.False(live.Trigger.AcknowledgeBattle(request.Id, result));
        Assert.Equal(TriggerScriptPhase.Completed, live.Trigger.Phase);
        Assert.Equal(147u, live.Cash.Cash);
        Assert.Equal(5, live.Inventory.GetAmount(30));
        Assert.Equal(5, live.World.AllObjects.Single(o => o.Id == 2).State);
        Assert.False(live.World.AutoBattle);
        Assert.Equal(0, live.Roles.Roles[0].Statuses[(int)BattleStatus.Protect]);
        Assert.Equal(0, live.Equipment.GetEffectRegisterField(0, 6, 22));
        Assert.Equal(0, live.Equipment.GetEffectRegisterField(5, 6, 22));
    }

    [Theory]
    [InlineData(false, ClassicBattlePhase.Lost, 21, 0)]
    [InlineData(true, ClassicBattlePhase.Escaped, 22, 100)]
    public void Ordinary_defeat_and_flight_skip_victory_scripts_rewards_and_half_recovery(
        bool flee, ClassicBattlePhase outcome, int branch, int hp)
    {
        var scripts = Scripts(Command(1, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0002" }));
        var (setup, data, _) = Input(scripts, battleEndScript: 1,
            enemy: new ClassicBattleEnemy(7, 0, 1, 1000, 0, flee ? 0 : 1000, 1) { Cash = 23, Experience = 17 });
        var roles = setup.State.Roles.Select(r => r with { FleeRate = 999, Defense = 0, Dexterity = flee ? 1000 : 1 }).ToArray();
        // Seed 1: after both queue draws, the single target's evade roll is 3/16 (a hit).
        using var random = new OriginalBattleRandom(1);
        var battle = BattleSession.StartPresented(setup with
        {
            RandomState = flee ? setup.RandomState : random.CurrentState,
            State = setup.State with { Roles = roles }
        }, data);
        if (flee) battle.SelectFlee(0); else battle.SelectAttack(0, 0);
        Assert.True(battle.Advance());
        Assert.Null(battle.PendingPause);
        if (!flee)
        {
            var action = Assert.Single(battle.Events, e => e.Kind == "action");
            Assert.True(action.Combat.LastAction is { Attacker: ClassicBattleSide.Enemy, Evaded: false, Damage: 100 });
            Assert.True(action.RawActionDamage >= 100);
            Assert.Equal(0, action.Combat.Players[0].Hp);
        }
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal((outcome, branch), (result.Outcome, result.BranchAddress));
        Assert.Null(result.ScriptResultWord);
        Assert.Null(result.Growth);
        Assert.Empty(result.ScriptOutcomes);
        Assert.Equal((0, 0), (result.ExperienceGranted, result.CashGranted));
        Assert.Equal(123u, result.State.Cash);
        var role = result.State.Roles.Single(r => r.RoleId == 0);
        Assert.Equal((5, hp, 20), (role.PrimaryExperience.Value, role.Hp, role.Mp));
        Assert.Equal(new PoisonSlot(0, 0), result.State.Poisons[0].Slots[15]);
    }
}
