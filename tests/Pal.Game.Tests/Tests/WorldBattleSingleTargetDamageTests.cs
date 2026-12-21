using System;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Game.Battle;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class WorldBattleSingleTargetDamageTests
{
    [TestCase(false, false, Timeout = 20000)]
    [TestCase(true, false, Timeout = 20000)]
    [TestCase(false, true, Timeout = 20000)]
    [TestCase(true, true, Timeout = 20000)]
    public async Task Last_hit_delivers_death_before_clear_with_or_without_a_victory_script(bool dual, bool hook)
    {
        using var fixture = Campaign(dual, hook);
        using var host = Start(fixture);
        var main = host.Main;
        await EnterBattle(host);
        var trigger = main.Dynamic!.Trigger!;
        var request = trigger.PendingBattle!;
        var battle = request.Session;
        await Attack(host);
        await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.Settlement, "victory after attack feedback");
        AssertThat(main.WorldCash!.Cash).IsEqual(0u);
        AssertThat(battle.Settlement!.ExperienceGranted).IsEqual(17);
        AssertThat(battle.Settlement.CashGranted).IsEqual(23);
        await ReturnToWorld(host, trigger, request, hook ? 30u : 23u);

        var actions = battle.Events.Where(e => e.Kind == "action").ToArray();
        AssertThat(actions.Length).IsEqual(dual ? 2 : 1);
        if (dual)
        {
            var first = actions[0];
            AssertThat(first.Combat.Enemies[0].ObjectId).IsEqual(301);
            AssertThat(first.Combat.EnemyHp).IsEqual(65525); // seed 1: 43 - 54
            AssertThat(first.Sounds.Any(s => IsFinalSound(s.Kind))).IsFalse();
            AssertThat(first.State.Cash!.Value).IsEqual(0u);
        }
        var last = actions[^1];
        AssertThat(last.Combat.LastAction!.SecondStrike).IsEqual(dual);
        AssertThat(last.Combat.EnemyHp).IsEqual(0);
        AssertThat(last.Combat.Enemies[0].ObjectId).IsEqual(0);
        AssertThat(last.Sounds.Where(s => IsFinalSound(s.Kind)).Select(s => s.Kind).ToArray())
            .ContainsExactly(BattleSfxKind.EnemyDeath, BattleSfxKind.EnemiesCleared);
        AssertThat(battle.Events.SelectMany(e => e.Sounds).Count(s => IsFinalSound(s.Kind))).IsEqual(2);
        var dispatched = main.AudioSnapshot!.RecentSfxEvents.Where(s => s.Source == AudioSoundSource.Battle
            && s.Tag is nameof(BattleSfxKind.EnemyDeath) or nameof(BattleSfxKind.EnemiesCleared)).ToArray();
        AssertThat(dispatched.Select(s => s.SoundId).ToArray()).ContainsExactly(29, 0);
        AssertThat(dispatched.All(s => s.StreamLoaded)).IsTrue();
    }

    [TestCase(false, Timeout = 20000)]
    [TestCase(true, Timeout = 20000)]
    public async Task Extreme_damage_only_reaches_the_next_turn_when_the_second_hit_wraps_positive(bool dual)
    {
        using var fixture = Campaign(dual, hook: false, attack: 10000, hp: 1000);
        using var host = Start(fixture, seed: 3);
        var main = host.Main;
        await EnterBattle(host);
        var trigger = main.Dynamic!.Trigger!;
        var request = trigger.PendingBattle!;
        var battle = request.Session;
        AssertThat(battle.RandomState).IsEqual(request.Setup.RandomState);
        bool firstBlue = false, secondBlue = false, healing = false;
        void ObserveNumbers()
        {
            if (battle.Current.LastAction is not { Attacker: ClassicBattleSide.Player } hit) return;
            var digits = main.WorldBattleView!.DrawSnapshot.NumberDigits;
            healing |= digits.Any(d => d.Color == StoryNumberColor.Yellow);
            // Digits are emitted least-significant first. A lingering first number is not proof of a second.
            foreach (var number in digits.Where(d => d.Color == StoryNumberColor.Blue).GroupBy(d => d.Slot))
            {
                int value = number.Reverse().Aggregate(0, (n, d) => n * 10 + d.Digit);
                if (hit.SecondStrike) secondBlue |= value == 21605;
                else firstBlue |= value == 20304;
            }
        }
        main.UpdateCompleted += ObserveNumbers;
        try
        {
            await Attack(host);
            await host.WaitFor(() => battle.Current.Round == 1 && main.WorldBattleMode is
                StoryBattlePresentation.AttackMenu or StoryBattlePresentation.Settlement, "first attack completed");
        }
        finally { main.UpdateCompleted -= ObserveNumbers; }
        AssertThat(firstBlue).IsTrue();
        AssertThat(secondBlue).IsEqual(dual);
        AssertThat(healing).IsFalse();
        var hits = battle.Events.Where(e => e.Kind == "action" && e.Combat.LastAction?.Attacker == ClassicBattleSide.Player).ToArray();
        AssertThat(hits.Length).IsEqual(dual ? 2 : 1);
        AssertThat(hits[0].Combat.LastAction!.Damage).IsEqual(20304);
        AssertThat(main.WorldCash!.Cash).IsEqual(0u);
        if (dual)
        {
            AssertThat(hits[0].Combat.EnemyHp).IsEqual(46232);
            AssertThat(hits[1].Combat.LastAction!.Damage).IsEqual(21605);
            AssertThat(battle.Current.EnemyHp).IsEqual(24627);
            AssertThat(battle.Current.Enemies[0].ObjectId).IsEqual(301);
            AssertThat(battle.Events.SelectMany(e => e.Sounds).Any(s => IsFinalSound(s.Kind))).IsFalse();
            AssertThat(main.AudioSnapshot!.RecentSfxEvents.Any(s => s.Tag == nameof(BattleSfxKind.EnemyDeath))).IsFalse();
            AssertThat(battle.Result is null && battle.Settlement is null).IsTrue();
            AssertThat(battle.State.Cash!.Value).IsEqual(7u); // surviving enemy's next-turn hook, not a KO
            await Attack(host);
            await host.WaitFor(() => battle.Current.Round == 2 && main.WorldBattleMode == StoryBattlePresentation.AttackMenu,
                "second round surviving single hit");
            AssertThat(battle.Current.EnemyHp).IsEqual(2841);
            await Attack(host);
        }
        await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.Settlement, "actual last enemy killed");
        await ReturnToWorld(host, trigger, request, dual ? 30u : 23u);
        AssertThat(battle.Result!.CashGranted).IsEqual(23);
        AssertThat(battle.Result.ExperienceGranted).IsEqual(17);
        AssertThat(battle.Events.SelectMany(e => e.Sounds).Count(s => s.Kind == BattleSfxKind.EnemyDeath)).IsEqual(1);
    }

    [TestCase(Timeout = 20000)]
    public async Task A_remaining_enemy_defers_both_rewards_until_the_second_kill()
    {
        using var fixture = Campaign(dual: true, hook: false, reserve: true);
        using var host = Start(fixture);
        await EnterBattle(host);
        var trigger = host.Main.Dynamic!.Trigger!;
        var request = trigger.PendingBattle!;
        var battle = request.Session;
        await Attack(host);
        await host.WaitFor(() => battle.Current.Round == 1 && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu,
            "remaining enemy can be targeted");
        AssertThat(battle.Current.Enemies[0].ObjectId).IsEqual(0);
        AssertThat(battle.Current.Enemies[1].Hp).IsEqual(43);
        AssertThat(battle.State.Cash!.Value).IsEqual(0u);
        AssertThat(host.Main.WorldCash!.Cash).IsEqual(0u);
        AssertThat(battle.Settlement is null && battle.Result is null).IsTrue();
        AssertThat(battle.Events.SelectMany(e => e.Sounds).Where(s => IsFinalSound(s.Kind)).Select(s => s.Kind).ToArray())
            .ContainsExactly(BattleSfxKind.EnemyDeath);
        await Attack(host);
        await host.WaitFor(() => host.Main.WorldBattleMode == StoryBattlePresentation.Settlement, "both kills credited");
        await ReturnToWorld(host, trigger, request, 46u);
        AssertThat(battle.Result!.ExperienceGranted).IsEqual(34);
        AssertThat(battle.Result.CashGranted).IsEqual(46);
        AssertThat(battle.Events.SelectMany(e => e.Sounds).Where(s => s.Kind == BattleSfxKind.EnemyDeath)
            .Select(s => s.TargetIndex).ToArray()).ContainsExactly(0, 1);
    }

    [TestCase(Timeout = 20000)]
    public async Task Opcode_0021_wraps_one_hp_to_two_before_the_first_real_command()
    {
        using var fixture = Campaign(dual: false, hook: false, hp: 1, opening: 9);
        using var host = Start(fixture);
        await EnterBattle(host);
        var trigger = host.Main.Dynamic!.Trigger!;
        var request = trigger.PendingBattle!;
        var battle = request.Session;
        AssertThat(battle.Current.EnemyHp).IsEqual(2);
        AssertThat(battle.Current.Enemies[0].ObjectId).IsEqual(301);
        AssertThat(battle.Events.SelectMany(e => e.Sounds).Any(s => IsFinalSound(s.Kind))).IsFalse();
        await Attack(host);
        await host.WaitFor(() => host.Main.WorldBattleMode == StoryBattlePresentation.Settlement, "attack after 0021");
        await ReturnToWorld(host, trigger, request, 23u);
        AssertThat(battle.Result!.ScriptOutcomes.Single().ScriptAddress).IsEqual(9);
        AssertThat(battle.Result.ExperienceGranted).IsEqual(17);
    }

    private static bool IsFinalSound(BattleSfxKind kind) => kind is BattleSfxKind.EnemyDeath or BattleSfxKind.EnemiesCleared;

    private static WorldBoundaryHost Start(SyntheticCampaignFixture fixture, ulong seed = 1) => new(fixture.CreateConfiguration(
        language: "en", saveDirectory: $"user://battle-damage-{fixture.Guid}", battleSeed: seed));

    private static async Task EnterBattle(WorldBoundaryHost host)
    {
        await host.AwaitUpdates(1);
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu,
            "story attack menu");
    }

    private static async Task Attack(WorldBoundaryHost host)
    {
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu, "attack target");
        host.Tap(Key.Enter);
    }

    private static async Task ReturnToWorld(WorldBoundaryHost host, TriggerScriptSession trigger, TriggerBattleRequest request, uint cash)
    {
        var main = host.Main;
        await host.WaitFor(() =>
        {
            if (main.WorldBattleMode == StoryBattlePresentation.Settlement) host.Tap(Key.Enter);
            return !main.WorldBattleActive && main.Dynamic?.Phase == DynamicEventPhase.Exploring;
        }, "story continuation");
        var result = request.Session.Result!;
        AssertThat(request.Session.OwnsResult(result)).IsTrue();
        AssertThat(result.Outcome).IsEqual(ClassicBattlePhase.Won);
        AssertThat(result.BranchAddress).IsEqual(2);
        AssertThat(result.State.Cash!.Value).IsEqual(cash);
        AssertThat(main.WorldCash!.Cash).IsEqual(cash + 10u);
        AssertThat(trigger.AcknowledgeBattle(request.Id, result)).IsFalse();
        int x = main.Exploration!.Leader.X;
        host.Press(Key.Right);
        await host.WaitFor(() => main.Exploration!.Leader.X > x, "movement after battle");
        host.Release(Key.Right);
        AssertThat(main.WorldBattlesCompleted).IsEqual(1);
        AssertThat(main.WorldCash.Cash).IsEqual(cash + 10u);
        host.AssertHealthy();
    }

    private static SyntheticCampaignFixture Campaign(bool dual, bool hook, int attack = 45, int hp = 43,
        bool reserve = false, int opening = 0) => SyntheticCampaignFixture.Create()
        .WithEventObject1Trigger(1)
        .WithRoles(roles => roles[0].AttackStrength = attack)
        .WithEnemies(enemies =>
        {
            var enemy = enemies[0];
            enemy.Health = hp;
            enemy.Level = enemy.Defense = 0;
            enemy.PhysicalResistance = 1;
            enemy.Exp = 17;
            enemy.Cash = 23;
            enemy.DeathSound = 29;
        })
        .WithEnemyTeams(teams => teams[0].Enemies = reserve ? [301, 302] : [301])
        .WithObjects(objects =>
        {
            objects.Add(new() { ObjectId = 301, View = "enemy", RawWords = [1, 0, dual ? 4 : opening, hook ? 6 : 0, 0, 0, 0] });
            if (reserve) objects.Add(new() { ObjectId = 302, View = "enemy", RawWords = [1, 0, 0, 0, 0, 0, 0] });
        })
        .WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"changeCash","amount":10,"to":"L0003","next":"L0003","source":{"index":2,"opcode":30,"operands":[10,3,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"setStatusPlayer","status":8,"rounds":1,"next":"L0005","source":{"index":4,"opcode":45,"operands":[8,1,0]}},
              {"label":"L0005","op":"end","mode":"advance","next":"L0006","source":{"index":5,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0006","op":"changeCash","amount":7,"to":"L0007","next":"L0007","source":{"index":6,"opcode":30,"operands":[7,7,0]}},
              {"label":"L0007","op":"end","mode":"advance","next":"L0008","source":{"index":7,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":"L0009","source":{"index":8,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0009","op":"inflictDamageToEnemy","scope":0,"damage":65535,"next":"L000A","source":{"index":9,"opcode":33,"operands":[0,65535,0]}},
              {"label":"L000A","op":"end","mode":"keep","next":null,"source":{"index":10,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
}
