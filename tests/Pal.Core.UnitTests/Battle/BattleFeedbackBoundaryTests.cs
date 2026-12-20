using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.State;
using Xunit;
using static Pal.Core.Tests.TriggerScriptControlFlowTests;

namespace Pal.Core.Tests;

public sealed class BattleFeedbackBoundaryTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Cancel_at_the_pending_round_applies_before_automatic_selection_on_every_replay(bool story, bool cancel)
    {
        var (setup, data) = Input(story);
        var battle = BattleSession.StartPresented(setup, data);
        if (!story) battle.SelectAutoBattle();
        var boundary = ResolveRound(battle);
        Assert.True(battle.Current.AutoBattle);
        Assert.Empty(battle.QueryCommands(0).Options);
        Assert.Throws<InvalidOperationException>(() => battle.SelectDefend(0));
        var hash = battle.EventHash;
        if (cancel)
        {
            Assert.Null(Record.Exception(battle.DisableAutoBattle));
            battle.DisableAutoBattle();
        }
        Assert.Equal(hash, battle.EventHash);
        Assert.Same(boundary, battle.PendingPause);
        Assert.False(battle.Acknowledge(boundary.Sequence + 1));
        Assert.True(battle.Acknowledge(boundary.Sequence));
        Assert.False(battle.Acknowledge(boundary.Sequence));
        bool manual = cancel && !story;
        Assert.Equal(!manual, battle.Current.AutoBattle);
        Assert.Equal(manual ? ClassicBattlePhase.Selecting : ClassicBattlePhase.Resolving, battle.Current.Phase);
        Assert.Equal(manual ? 1 : 2, battle.Current.Round);
        if (!manual) return;
        battle.SelectDefend(0);
        Assert.True(battle.Acknowledge(ResolveRound(battle).Sequence));
        Assert.False(battle.Current.AutoBattle);
        Assert.Equal(4, battle.Events.Count(e => e.Kind == "action"));
        Assert.Single(battle.Events.SelectMany(e => e.Sounds), sound => sound.Kind == BattleSfxKind.PlayerDefend);
        battle.SelectAutoBattle();
        Assert.True(battle.Acknowledge(ResolveRound(battle).Sequence));
        Assert.True(battle.Current.AutoBattle);
        var fresh = battle.Restart();
        fresh.SelectAutoBattle();
        Assert.True(fresh.Acknowledge(ResolveRound(fresh).Sequence));
        Assert.True(fresh.Current.AutoBattle);
    }

    [Fact]
    public void Poison_display_previews_the_hit_without_changing_the_canonical_poisoned_action()
    {
        var (setup, data) = Input(false, poison: true);
        var presented = BattleSession.StartPresented(setup, data);
        var headless = BattleSession.StartHeadless(setup, data);
        foreach (var battle in new[] { presented, headless })
        {
            battle.SelectAttack(0, 0);
            Assert.True(battle.Advance());
            Assert.True(battle.Advance());
            if (battle == presented)
            {
                var pause = Assert.IsType<BattlePause>(battle.PendingPause);
                Assert.Equal(BattlePauseCategory.Display, pause.Category);
                var display = battle.Events.Last();
                Assert.Equal(93, display.State.Roles[0].Hp);
                Assert.Equal(100, display.Combat.PlayerHp);
                Assert.NotNull(display.Combat.LastAction);
                Assert.Equal(1000 - display.Combat.LastAction.Damage, display.Combat.EnemyHp);
                Assert.True(battle.Acknowledge(pause.Sequence));
                Assert.False(battle.Acknowledge(pause.Sequence));
            }
            var action = battle.Events.Last(e => e.Kind == "action");
            Assert.Equal((93, 93), (action.State.Roles[0].Hp, action.Combat.PlayerHp));
            Assert.True(battle.Acknowledge(battle.PendingPause!.Sequence));
            Assert.Equal(ClassicBattlePhase.Selecting, battle.Current.Phase);
            battle.SelectAttack(0, 0);
            Assert.True(battle.Advance());
            Assert.True(battle.Advance());
            Assert.Equal(ClassicBattlePhase.Won, battle.Result!.Outcome);
        }
        Assert.Equal(headless.EventHash, presented.EventHash);
        Assert.Equal(headless.RandomState, presented.RandomState);
        Assert.Equal(headless.Result!.State.Roles[0].Hp, presented.Result!.State.Roles[0].Hp);
        Assert.Equal(headless.Result.State.Cash, presented.Result.State.Cash);
    }

    [Fact]
    public void Killing_the_dual_mover_between_turns_skips_its_second_ready_script_and_preserves_the_survivor()
    {
        var (setup, data) = Input(false, intercept: true);
        var presented = BattleSession.StartPresented(setup, data);
        var headless = BattleSession.StartHeadless(setup, data);
        foreach (var battle in new[] { presented, headless })
        {
            battle.SelectAttack(0, 0);
            Assert.Equal(new[] { ClassicBattleSide.Enemy, ClassicBattleSide.Player, ClassicBattleSide.Enemy, ClassicBattleSide.Enemy },
                battle.Current.ActionQueue.Select(e => e.Side));
            Assert.Equal(new[] { 0, 0, 1 }, battle.Current.ActionQueue.Where(e => e.Side == ClassicBattleSide.Enemy).Select(e => e.ActorIndex));
            Assert.True(battle.Advance());
            Assert.Single(battle.Events, e => e.Script?.Op == "blowAwayEnemies");
            Assert.Equal(0, battle.Current.BlowOffset);
            Assert.True(battle.Advance());
            Assert.Equal(0, battle.Current.Enemies[0].ObjectId);
            Assert.True(battle.Advance());
            Assert.True(battle.Advance());
            Assert.True(battle.Acknowledge(battle.PendingPause!.Sequence));
            Assert.Single(battle.Events, e => e.Script?.Op == "blowAwayEnemies");
            Assert.Single(battle.Events.SelectMany(e => e.Sounds), s => s.Kind == BattleSfxKind.EnemyDeath);
            Assert.Equal(0, battle.Current.BlowOffset);
            Assert.Equal(43, battle.Current.Enemies[1].Hp);
            battle.SelectAttack(0, 1);
            Assert.True(battle.Advance());
            Assert.Equal(ClassicBattlePhase.Won, battle.Result!.Outcome);
        }
        Assert.Equal(headless.EventHash, presented.EventHash);
        Assert.Equal(headless.RandomState, presented.RandomState);
    }

    private static BattlePause ResolveRound(BattleSession battle)
    {
        Assert.True(battle.Advance());
        Assert.True(battle.Advance());
        var boundary = Assert.IsType<BattlePause>(battle.PendingPause);
        Assert.Equal(BattlePauseCategory.RoundBoundary, boundary.Category);
        return boundary;
    }

    private static (BattleSetup, BattleDataRepository) Input(bool story, bool poison = false, bool intercept = false)
    {
        var hidden = new[] { "health", "magic", "attack", "magicPower", "defense", "dexterity", "flee" }
            .ToDictionary(key => key, _ => new BattleExperienceSnapshot(0, 1, 0));
        var role = new BattleRoleSnapshot(0, 1, 100, 100, 20, 20, new(0, 1, 0), hidden,
            new int[6], new int[32], new int[9], 0, 45, 0, 100, intercept ? 112 : 5);
        var content = new TriggerBattleContent([role], [new(0, 100, 100, 45, 100, 5)],
            new Dictionary<int, ClassicBattleGrowthData> { [0] = new(Enumerable.Repeat(100, 100).ToArray(), []) },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>>
            {
                [18] = intercept
                    ? [new(7, 0, 43, 0, 0, 82, 1) { MagicId = 0xFFFF, MagicRate = 10, DualMove = 1, ReadyScript = 1 },
                       new(8, 0, 43, 0, 0, 0, 1) { MagicId = 0xFFFF, MagicRate = 10 }]
                    : [new(7, 0, 1000, 0, 0, 180, 1) { MagicId = 0xFFFF, MagicRate = 10 }]
            }, allowFullRoster: true);
        var language = new DialogueLanguagePackage("zh-Hans", [new(61, 61, [DialogueMessagePart.FromText("A")])]);
        var fixture = new EventFixture();
        fixture.Index["source"]!["instructionCount"] = 6;
        fixture.Index["source"]!["byteLength"] = 48;
        fixture.Commands.Clear();
        void Add(int opcode, string semantics, int a = 0, int b = 0)
        {
            var command = Command(fixture.Commands.Count, opcode, semantics, 5);
            command["source"]!["operands"] = new System.Text.Json.Nodes.JsonArray(a, b, 0);
            fixture.Commands.Add(command);
        }
        Add(0, """{"op":"end","mode":"keep"}""");
        if (intercept)
        {
            Add(0x6B, """{"op":"blowAwayEnemies","strength":16}""", 16);
            Add(0, """{"op":"end","mode":"keep"}""");
        }
        else
        {
            Add(0x1B, """{"op":"changeHp","scope":0,"amount":-7}""", 0, 65529);
            Add(0xFFFF, """{"op":"showDialog","messageId":61,"descriptionLineWord":0}""", 61);
        }
        Add(1, """{"op":"end","mode":"advance"}""");
        Add(0x21, """{"op":"inflictDamageToEnemy","scope":1,"damage":1000}""", 1, 1000);
        Add(0, """{"op":"end","mode":"keep"}""");
        var data = new BattleDataRepository(content, fixture.Load(), language);
        var slots = Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray();
        if (poison) slots[0] = new(44, 1);
        var state = new BattleStateSnapshot([0], 0, [role], BattleEquipmentState.CreateEmpty().Capture(),
            [new(0, slots)], [], 100, [], [], new(1, 0, story, 1, 1)) { PoisonLevels = [new(44, 4)] };
        return (new(1, data.DataVersion, new(18, false, 0, 20, 21, 22, BattleSource.Story, BattleGoal.ContinueGame), 1, state), data);
    }
}
