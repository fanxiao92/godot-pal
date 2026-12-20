using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.State;
using Xunit;
using static Pal.Core.Tests.TriggerScriptControlFlowTests;

namespace Pal.Core.Tests;

public sealed class BattleTurnStartScriptTests
{
    [Theory]
    [InlineData(1, 4, true, 107u)]
    [InlineData(1, 4, false, 147u)]
    [InlineData(0, 0, false, 100u)]
    public void Opening_runs_before_the_first_command_and_stops_at_a_terminal_result(int first, int second, bool lose, uint cash)
    {
        var battle = Start(first, second,
            (0x1E, """{"op":"changeCash","amount":7,"to":"L0002"}"""),
            lose ? (0x89, """{"op":"setBattleResult","result":1}""") : (0, Keep),
            (0, Keep),
            (0x1E, """{"op":"changeCash","amount":40,"to":"L0005"}"""),
            (0, Keep));

        Assert.Equal(0, battle.Current.Round);
        Assert.Equal(0x12345678u, battle.RandomState);
        Assert.Equal(cash, battle.State.Cash);
        Assert.DoesNotContain(battle.Events, e => e.Kind == "action");
        if (lose)
        {
            var result = Finished(battle, ClassicBattlePhase.Lost, 21);
            Assert.Equal(1, result.ScriptResultWord);
            Assert.Equal(107u, result.State.Cash);
            Assert.Equal(1, Assert.Single(result.ScriptOutcomes).ScriptAddress);
            return;
        }
        Assert.Null(battle.Result);
        battle.SelectAttack(0, 0);
        Assert.Equal(1, battle.Current.Round);
        Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);
    }

    [Theory]
    [InlineData(1000, 100u)]
    [InlineData(1001, 140u)]
    public void Opening_only_continues_the_scan_if_the_last_word_is_still_prebattle(int word, uint cash)
    {
        var battle = Start(1, 4,
            (0x89, """{"op":"setBattleResult","result":1}"""),
            (0x89, $$"""{"op":"setBattleResult","result":{{word}}}"""),
            (0, Keep),
            (0x1E, """{"op":"changeCash","amount":40,"to":"L0005"}"""),
            (0, Keep));
        Assert.Equal(word, battle.Current.ScriptBattleResult);
        Assert.Equal(cash, battle.State.Cash);
        Assert.Null(battle.Result);
        Assert.Equal(0x12345678u, battle.RandomState);
        battle.SelectAttack(0, 0);
        Assert.True(battle.Advance());
        Assert.Equal(0, battle.Current.Enemies[0].Hp);
        Assert.Equal(1, battle.Current.Enemies[1].Hp);
    }

    [Theory]
    [InlineData(false, ClassicBattlePhase.Lost, 1, 21)]
    [InlineData(true, ClassicBattlePhase.Escaped, 65535, 22)]
    public void Later_turn_runs_the_second_slot_after_loss_before_delivering_the_final_result(
        bool overwrite, ClassicBattlePhase outcome, int word, int branch)
    {
        var battle = Start(1, 4,
            (1, AdvanceEntry),
            (0x89, """{"op":"setBattleResult","result":1}"""),
            (0, Keep),
            (1, AdvanceEntry),
            (0x1E, """{"op":"changeCash","amount":40,"to":"L0006"}"""),
            overwrite ? (0x89, """{"op":"setBattleResult","result":65535}""") : (0, Keep),
            (0, Keep));

        Assert.Equal(0, battle.Current.Round);
        battle.SelectDefend(0);
        ContinueAfterActions(battle);
        Assert.Equal(140u, battle.State.Cash);
        var result = Finished(battle, outcome, branch);
        Assert.Equal(word, result.ScriptResultWord);
        Assert.Equal(new[] { (1, 0), (4, 1), (2, 0), (5, 1) },
            result.ScriptOutcomes.Select(s => (s.ScriptAddress, s.Caller)));
    }

    [Fact]
    public void Later_turn_last_slot_can_resume_after_the_first_slot_forced_a_loss()
    {
        var battle = Start(1, 4,
            (1, AdvanceEntry),
            (0x89, """{"op":"setBattleResult","result":1}"""),
            (0, Keep),
            (1, AdvanceEntry),
            (0x89, """{"op":"setBattleResult","result":1000}"""),
            (0, Keep));
        battle.SelectDefend(0);
        ContinueAfterActions(battle);
        Assert.Null(battle.Result);
        Assert.Equal(1000, battle.Current.ScriptBattleResult);
        battle.SelectAttack(0, 1);
        Assert.True(battle.Advance());
        Assert.Equal(2, battle.Current.Round);
        Assert.Equal(0, battle.Current.Enemies[1].Hp);
    }

    [Theory]
    [InlineData(false, ClassicBattlePhase.Won, 20)]
    [InlineData(true, ClassicBattlePhase.Lost, 21)]
    public void Later_turn_group_kill_keeps_the_next_hook_before_automatic_victory(
        bool overwrite, ClassicBattlePhase outcome, int branch)
    {
        var battle = Start(1, 4,
            (1, AdvanceEntry),
            (0x21, """{"op":"inflictDamageToEnemy","scope":1,"damage":1}"""),
            (0, Keep),
            (1, AdvanceEntry),
            (0x1E, """{"op":"changeCash","amount":70,"to":"L0006"}"""),
            overwrite ? (0x89, """{"op":"setBattleResult","result":1}""") : (0, Keep),
            (0, Keep));

        battle.SelectDefend(0);
        ContinueAfterActions(battle);
        Assert.All(battle.Current.Enemies, e => Assert.Equal((0, 0), (e.Hp, e.ObjectId)));
        Assert.Equal(170u, battle.State.Cash);
        var result = Finished(battle, outcome, branch);
        Assert.Equal(overwrite ? 1 : (int?)null, result.ScriptResultWord);
        Assert.Equal(new[] { (1, 0), (4, 1), (2, 0), (5, 1) },
            result.ScriptOutcomes.Select(s => (s.ScriptAddress, s.Caller)));
    }

    [Fact]
    public void Enemy_cleared_before_the_turn_scan_does_not_run_its_saved_hook()
    {
        var battle = Start(0, 1,
            (1, AdvanceEntry),
            (0x1E, """{"op":"changeCash","amount":70,"to":"L0003"}"""),
            (0, Keep));
        battle.SelectAttack(0, 1);
        ContinueAfterActions(battle);
        Assert.Equal(0, battle.Current.Enemies[1].ObjectId);
        Assert.Equal(100u, battle.State.Cash);
        battle.SelectAttack(0, 0);
        Assert.Equal(2, battle.Current.Round);
    }

    [Fact]
    public void Hiding_suppresses_the_scan_until_expiry_and_an_empty_slot_stays_skipped()
    {
        var battle = Start(0, 1, [
            (1, AdvanceEntry),
            (0x1E, """{"op":"changeCash","amount":40,"to":"L0003"}"""),
            (0x89, """{"op":"setBattleResult","result":1}"""),
            (0, Keep),
            (0x5C, """{"op":"setBattleHidingTime","units":2}"""),
            (0, Keep)], emptyFirst: true, itemScript: 5);
        battle.SelectItem(0, 50, 0);
        ContinueAfterActions(battle);
        Assert.Equal(1, battle.Current.HidingTime);
        Assert.Equal(100u, battle.State.Cash);
        battle.SelectDefend(0);
        ContinueAfterActions(battle, round: 2);
        var result = Finished(battle, ClassicBattlePhase.Lost, 21);
        Assert.Equal(140u, result.State.Cash);
        Assert.Equal(new[] { (1, 1), (5, 0), (2, 1) }, result.ScriptOutcomes.Select(s => (s.ScriptAddress, s.Caller)));
    }

    private static void ContinueAfterActions(BattleSession battle, int round = 1)
    {
        for (int i = 0; i < 3 && battle.PendingPause is null; i++) Assert.True(battle.Advance());
        var pause = Assert.IsType<BattlePause>(battle.PendingPause);
        Assert.Equal(BattlePauseCategory.RoundBoundary, pause.Category);
        Assert.Equal(round, battle.Current.Round);
        Assert.Null(battle.Result);
        Assert.Equal(100u, battle.State.Cash);
        Assert.True(battle.Acknowledge(pause.Sequence));
        Assert.False(battle.Acknowledge(pause.Sequence));
    }

    private const string AdvanceEntry = """{"op":"end","mode":"advance"}""";

    private static BattleResult Finished(BattleSession battle, ClassicBattlePhase outcome, int branch)
    {
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(branch, result.BranchAddress);
        Assert.True(battle.OwnsResult(result));
        Assert.Null(battle.Current.SelectingPlayerIndex);
        Assert.Throws<InvalidOperationException>(() => battle.SelectAttack(0, 0));
        Assert.False(battle.Advance());
        Assert.Same(result, battle.Result);
        return result;
    }

    private const string Keep = """{"op":"end","mode":"keep"}""";

    private static BattleSession Start(int first, int second, params (int Opcode, string Command)[] commands) =>
        Start(first, second, commands, emptyFirst: false, itemScript: 0);

    private static BattleSession Start(int first, int second, (int Opcode, string Command)[] commands, bool emptyFirst, int itemScript)
    {
        var fixture = new EventFixture();
        fixture.Index["source"]!["instructionCount"] = commands.Length + 1;
        fixture.Index["source"]!["byteLength"] = (commands.Length + 1) * 8;
        fixture.Commands.Clear();
        fixture.Commands.Add(Command(0, 0, Keep, commands.Length));
        for (int i = 0; i < commands.Length; i++)
            fixture.Commands.Add(Command(i + 1, commands[i].Opcode, commands[i].Command, commands.Length));

        var hidden = new[] { "health", "magic", "attack", "magicPower", "defense", "dexterity", "flee" }
            .ToDictionary(key => key, _ => new BattleExperienceSnapshot(0, 1, 0));
        var role = new BattleRoleSnapshot(0, 1, 100, 100, 20, 20, new(0, 1, 0), hidden,
            new int[6], new int[32], new int[9], 0, 100, 0, 100, 100);
        var content = new TriggerBattleContent([role], [new(0, 100, 100, 100, 100, 100)],
            new Dictionary<int, ClassicBattleGrowthData> { [0] = new(Enumerable.Repeat(100, 100).ToArray(), []) },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>>
            {
                [18] = [emptyFirst ? new ClassicBattleEnemy(0, 0, 0, 0, 0, 0, 0) { IsEmpty = true }
                    : new ClassicBattleEnemy(7, 0, 1, 1, 0, 1, 1) { TurnStartScript = first },
                    new(8, 0, 1, 1, 0, 1, 1) { TurnStartScript = second }]
            }, allowFullRoster: true);
        var objects = itemScript == 0 ? null : new RuntimeObjectUnionTable(Enumerable.Range(0, 51).Select(id => id == 50
            ? new ObjectUnionRecord(id, ObjectUnionKind.Item, Item: new(0, 0, itemScript, 0, 0, 0, 1))
            : new ObjectUnionRecord(id, ObjectUnionKind.Undetermined)).ToArray());
        var data = new BattleDataRepository(content, fixture.Load(), new DialogueLanguagePackage("zh-Hans", []), objects);
        var state = new BattleStateSnapshot([0], 0, [role], BattleEquipmentState.CreateEmpty().Capture(),
            [new(0, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())], itemScript == 0 ? [] : [new(50, 1, 0)],
            100, [], [], new(1, 0, false, 1, 1));
        return BattleSession.StartPresented(new(1, data.DataVersion,
            new(18, false, 0, 20, 21, 22, BattleSource.Story, BattleGoal.ContinueGame), 0x12345678, state), data);
    }
}
