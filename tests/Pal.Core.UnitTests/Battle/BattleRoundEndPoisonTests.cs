using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.State;
using Xunit;
using static Pal.Core.Tests.TriggerScriptControlFlowTests;

namespace Pal.Core.Tests;

public sealed class BattleRoundEndPoisonTests
{
    // State 5 evades the enemy's physical attack; state 1 takes one point before the tick.
    [Theory]
    [InlineData(1, 5u, true, 0, 0)]
    [InlineData(20, 5u, true, 0, 0)]
    [InlineData(30, 5u, true, 0, 5)]
    [InlineData(1, 5u, false, 0, 1)]
    [InlineData(20, 5u, false, 0, 20)]
    [InlineData(1, 1u, false, 1, 0)]
    [InlineData(30, 1u, true, 1, 4)]
    public void Poison_uses_post_strike_hp_and_survives_action_writeback(int hp, uint randomState, bool poisoned,
        int damage, int remaining)
    {
        var battle = Start(hp, randomState, poisoned);
        battle.SelectDefend(0);
        Assert.True(battle.Advance());
        Assert.Equal((hp, hp), (battle.State.Roles[0].Hp, battle.Current.Players[0].Hp));
        Assert.True(battle.Advance());
        Assert.Equal(damage, battle.Current.LastAction!.Damage);
        if (poisoned)
        {
            // Script events sample immediately before each instruction; 0001 returns entry 3.
            var tick = battle.Events.Single(e => e.Script?.Op == "changeHp");
            var end = battle.Events.Single(e => e.Script?.ScriptAddress == 2);
            Assert.Equal(new PoisonSlot(44, 1), tick.State.Poisons[0].Slots[0]);
            Assert.Equal(new PoisonSlot(44, 3), battle.State.Poisons[0].Slots[0]);
            Assert.Equal((hp - damage, remaining), (tick.State.Roles[0].Hp, end.State.Roles[0].Hp));
        }
        else
        {
            Assert.DoesNotContain(battle.Events, e => e.Script?.Op == "changeHp");
            Assert.Equal(new PoisonSlot(0, 0), battle.State.Poisons[0].Slots[0]);
        }
        var action = battle.Events.Last(e => e.Kind == "action");
        Assert.Equal((remaining, remaining), (action.State.Roles[0].Hp, action.Combat.Players[0].Hp));
        Assert.Equal((remaining, remaining), (battle.State.Roles[0].Hp, battle.Current.Players[0].Hp));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void Lethal_poison_waits_for_the_next_turn_script_before_loss_or_selection(bool hook, bool revive)
    {
        var battle = Start(20, 5, true, hook, revive);
        battle.SelectDefend(0);
        Assert.True(battle.Advance());
        Assert.True(battle.Advance());
        Assert.Equal((0, 0), (battle.State.Roles[0].Hp, battle.Current.Players[0].Hp));
        Assert.Equal(new PoisonSlot(44, 3), battle.State.Poisons[0].Slots[0]);
        Assert.Equal((7, 1), (battle.Current.Enemies[0].ObjectId, battle.Current.Enemies[0].Hp));
        Assert.Equal(0, battle.Current.HidingTime);
        Assert.Equal(0, battle.State.Roles[0].Statuses[(int)BattleStatus.Puppet]);
        Assert.Null(battle.Current.ScriptBattleResult);
        Assert.Equal(100u, battle.State.Cash);
        Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);
        Assert.Null(battle.Result);
        var boundary = Assert.IsType<BattlePause>(battle.PendingPause);
        Assert.Equal(BattlePauseCategory.RoundBoundary, boundary.Category);
        Assert.True(battle.Acknowledge(boundary.Sequence));
        Assert.False(battle.Acknowledge(boundary.Sequence));
        if (hook)
        {
            var dialogue = Assert.IsType<BattlePause>(battle.PendingPause);
            Assert.Equal((BattlePauseCategory.Display, 6), (dialogue.Category, dialogue.ScriptAddress));
            Assert.Equal(107u, battle.State.Cash);
            Assert.Null(battle.Result);
            Assert.False(battle.Advance());
            Assert.Throws<InvalidOperationException>(() => battle.SelectAttack(0, 0));
            Assert.True(battle.Acknowledge(dialogue.Sequence));
            Assert.False(battle.Acknowledge(dialogue.Sequence));
        }
        Assert.Equal(hook ? 107u : 100u, battle.State.Cash);
        if (revive)
        {
            Assert.Equal((1, 1), (battle.State.Roles[0].Hp, battle.Current.Players[0].Hp));
            Assert.Null(battle.Result);
            battle.SelectAttack(0, 0);
            Assert.Equal(2, battle.Current.Round);
            Assert.True(battle.Advance());
            Assert.Equal(ClassicBattlePhase.Won, battle.Result!.Outcome);
        }
        else
        {
            Assert.Equal(ClassicBattlePhase.Lost, battle.Result!.Outcome);
            Assert.Equal(21, battle.Result.BranchAddress);
            Assert.Equal(0, battle.Result.State.Roles[0].Hp);
            Assert.Null(battle.Result.ScriptResultWord);
            Assert.Equal(1, battle.Current.Round);
            Assert.Throws<InvalidOperationException>(() => battle.SelectAttack(0, 0));
        }
    }

    [Theory]
    [InlineData(false, ClassicBattlePhase.Lost)]
    [InlineData(true, ClassicBattlePhase.Escaped)]
    public void Ordinary_lethal_strike_or_explicit_poison_result_does_not_open_a_rescue_turn(bool forced, ClassicBattlePhase outcome)
    {
        var battle = Start(1, forced ? 5u : 1u, true, hook: true, revive: true, forced: forced);
        battle.SelectDefend(0);
        Assert.True(battle.Advance());
        Assert.True(battle.Advance());
        Assert.Null(battle.PendingPause);
        Assert.Equal(outcome, battle.Result!.Outcome);
        Assert.Equal(forced ? 65535 : (int?)null, battle.Result.ScriptResultWord);
        Assert.Equal(100u, battle.Result.State.Cash);
        Assert.Equal(forced, battle.Events.Any(e => e.Script?.Op == "changeHp"));
        Assert.DoesNotContain(battle.Events, e => e.Script?.ScriptAddress == 5);
    }

    private const string Keep = """{"op":"end","mode":"keep"}""";
    private const string AdvanceEntry = """{"op":"end","mode":"advance"}""";

    private static BattleSession Start(int hp, uint randomState, bool poisoned, bool hook = false, bool revive = false,
        bool forced = false)
    {
        var fixture = new EventFixture();
        fixture.Index["source"]!["instructionCount"] = 9;
        fixture.Index["source"]!["byteLength"] = 72;
        fixture.Commands.Clear();
        void Add(int opcode, string semantics, int a = 0, int b = 0, int c = 0)
        {
            var command = Command(fixture.Commands.Count, opcode, semantics, 8);
            command["source"]!["operands"] = new System.Text.Json.Nodes.JsonArray(a, b, c);
            fixture.Commands.Add(command);
        }
        Add(0, Keep);
        Add(0x001B, """{"op":"changeHp","scope":0,"amount":-25}""", 0, 65511);
        if (forced) Add(0x89, """{"op":"setBattleResult","result":65535}""", 65535);
        else Add(1, AdvanceEntry);
        Add(0, Keep);
        Add(1, AdvanceEntry);
        Add(0x1E, """{"op":"changeCash","amount":7,"to":"L0006"}""", 7, 6);
        Add(0xFFFF, """{"op":"showDialog","messageId":61,"descriptionLineWord":0}""", 61);
        if (revive) Add(0x19, """{"op":"incPlayerAttr","field":9,"delta":1,"roleOperand":1}""", 9, 1, 1);
        else Add(0, Keep);
        Add(0, Keep);
        var hidden = new[] { "health", "magic", "attack", "magicPower", "defense", "dexterity", "flee" }
            .ToDictionary(key => key, _ => new BattleExperienceSnapshot(0, 1, 0));
        var role = new BattleRoleSnapshot(0, 1, hp, 100, 20, 20, new(0, 1, 0), hidden,
            new int[6], new int[32], new int[9], 0, 100, 0, 100, 100);
        var content = new TriggerBattleContent([role], [new(0, hp, 100, 100, 100, 100)],
            new Dictionary<int, ClassicBattleGrowthData> { [0] = new(Enumerable.Repeat(100, 100).ToArray(), []) },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>>
            {
                [18] = [new(7, 0, 1, 1, 0, 1, 1) { TurnStartScript = hook ? 4 : 0 }]
            }, allowFullRoster: true);
        var language = new DialogueLanguagePackage("zh-Hans", [new(61, 61, [DialogueMessagePart.FromText("A")])]);
        var data = new BattleDataRepository(content, fixture.Load(), language);
        var slots = Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray();
        if (poisoned) slots[0] = new(44, 1);
        var state = new BattleStateSnapshot([0], 0, [role], BattleEquipmentState.CreateEmpty().Capture(),
            [new(0, slots)], [], 100, [], [], new(1, 0, false, 1, 1)) { PoisonLevels = [new(44, 4)] };
        return BattleSession.StartPresented(new(1, data.DataVersion,
            new(18, false, 0, 20, 21, 22, BattleSource.Story, BattleGoal.ContinueGame), randomState, state), data);
    }
}
