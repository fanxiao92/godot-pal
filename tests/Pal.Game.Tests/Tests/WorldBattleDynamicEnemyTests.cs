using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Game.Battle;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class WorldBattleDynamicEnemyTests
{
    [TestCase(true, Timeout = 20000)]
    [TestCase(false, Timeout = 20000)]
    public async Task Transform_during_ready_keeps_the_running_cursors_and_original_victory_entry(bool mapped)
    {
        using var fixture = Transformation(mapped);
        using var host = Start(fixture);
        var main = host.Main;
        await host.AwaitUpdates(1);
        var samples = new List<Frame>();
        void Capture()
        {
            if (main.WorldBattleView is { } view && main.WorldBattleMode is { } mode)
                samples.Add(new(mode, view.DrawSnapshot, view.Compositor!.BattleSpriteCount));
        }
        main.UpdateCompleted += Capture;
        try
        {
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "before transformation");
            var trigger = main.Dynamic!.Trigger!;
            var request = trigger.PendingBattle!;
            var battle = request.Session;
            AssertThat(battle.Current.Enemies[0].ObjectId).IsEqual(301);
            AssertThat(samples.First(s => s.Mode == StoryBattlePresentation.AttackMenu).Draw.SortedSprites
                .Single(s => s.Kind == StoryBattleSpriteKind.Enemy).SpriteId).IsEqual(1);
            host.Tap(Key.D);
            await host.WaitFor(() => battle.Current.Round == 1 && main.WorldBattleMode == StoryBattlePresentation.AttackMenu,
                "first ready script and resumed turn");
            var enemy = battle.Current.Enemies[0];
            AssertThat((enemy.ObjectId, enemy.Id, enemy.Hp)).IsEqual((302, 2, 43));
            AssertThat(battle.State.Cash!.Value).IsEqual(20u); // +7 before 009F, +13 from the old turn cursor
            var after = samples[^1];
            var body = after.Draw.SortedSprites.Single(s => s.Kind == StoryBattleSpriteKind.Enemy);
            AssertThat(body.SpriteId).IsEqual(2);
            AssertThat(body.Position.Y).IsEqual(mapped ? 113f : 120f);
            AssertThat(after.Submitted).IsEqual(2);
            host.Tap(Key.D);
            await host.WaitFor(() => battle.Current.Round == 2 && main.WorldBattleMode == StoryBattlePresentation.AttackMenu,
                "second action after transformation");
            AssertThat(battle.State.Cash!.Value).IsEqual(37u); // +17 at the address returned by the transforming script
            AssertThat(main.WorldCash!.Cash).IsEqual(0u);
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.TargetMenu, "transformed target");
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.Settlement, "victory before enemy hook");
            int reward = mapped ? 31 : 11;
            AssertThat(battle.Settlement!.CashGranted).IsEqual(reward);
            await ReturnToWorld(host, trigger, request, (uint)(37 + reward + 23));
            var scripts = battle.Result!.ScriptOutcomes;
            AssertThat(scripts.Select(s => s.ScriptAddress).ToArray()).ContainsExactly(4, 8, 5, 11, 7, 13);
            AssertThat(scripts[1].ReturnEntry).IsEqual(11);
            AssertThat(scripts[^1].Context).IsEqual("battleEnd");
            var sounds = battle.Events.SelectMany(e => e.Sounds).ToArray();
            AssertThat(sounds.Count(s => s.Kind == BattleSfxKind.EnemyTransform)).IsEqual(1);
            AssertThat(sounds.Where(s => s.Kind == BattleSfxKind.EnemyAttack).Select(s => s.SoundId).ToArray())
                .ContainsExactly(mapped ? 27 : 17, mapped ? 27 : 17);
            AssertThat(sounds.Single(s => s.Kind == BattleSfxKind.EnemyDeath).SoundId).IsEqual(mapped ? 29 : 19);
        }
        finally { main.UpdateCompleted -= Capture; }
    }

    [TestCase(3, false, Timeout = 20000)]
    [TestCase(2, false, Timeout = 20000)]
    [TestCase(0, false, Timeout = 20000)]
    [TestCase(0, true, Timeout = 20000)]
    public async Task Attack_all_uses_the_live_formation_after_division(int copies, bool gap)
    {
        using var fixture = Formation(copies, gap);
        using var host = Start(fixture);
        var main = host.Main;
        await host.AwaitUpdates(1);
        var samples = new List<Frame>();
        void Capture()
        {
            if (main.WorldBattleView is { } view && main.WorldBattleMode is { } mode)
                samples.Add(new(mode, view.DrawSnapshot, view.Compositor!.BattleSpriteCount));
        }
        main.UpdateCompleted += Capture;
        try
        {
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "first story command");
            var trigger = main.Dynamic!.Trigger!;
            var request = trigger.PendingBattle!;
            var battle = request.Session;
            int[] slots = copies == 2 ? [0, 1, 2] : gap ? [0, 1, 2, 4] : [0, 1, 2, 3];
            int width = slots[^1] + 1;
            AssertThat(battle.Current.Enemies.Count).IsEqual(width);
            AssertThat(battle.Current.Enemies.Where(e => !e.IsEmpty).Select(e => e.Hp).ToArray())
                .ContainsExactly(Enumerable.Repeat(500, slots.Length).ToArray());
            AssertThat(battle.Current.Players[0].CanAttackAll).IsTrue();
            // Guard the last-target gesture read before sending any attack input.
            var opening = samples.First(s => s.Mode == StoryBattlePresentation.AttackMenu);
            AssertThat(opening.Draw.EnemyIdleFrames.Count).IsEqual(width);
            var bodies = opening.Draw.SortedSprites.Where(s => s.Kind == StoryBattleSpriteKind.Enemy).ToArray();
            // battle.c:453-467: equal Y draws the rightmost enemy first, not in hit order.
            AssertThat(bodies.Select(s => s.SlotOrIndex).ToArray()).ContainsExactly(slots.Reverse().ToArray());
            AssertThat(bodies.All(s => s.SpriteId == 1)).IsTrue();
            AssertThat(bodies.Select(s => s.Position.X).ToArray()).ContainsExactly(slots.Reverse().Select(i => (float)(40 + 35 * i + width - 1)).ToArray());
            AssertThat(opening.Submitted).IsEqual(slots.Length + 1);

            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.Settlement
                || (battle.Current.Round > 0 && main.WorldBattleMode == StoryBattlePresentation.AttackMenu), "first round resolved");
            var actions = battle.Events.Where(e => e.Kind == "action").Select(e => e.Combat).ToArray();
            int[] order = copies == 2 ? [2, 1, 0] : gap ? [2, 1, 0, 4] : [2, 1, 0, 3];
            var strikes = actions.Where(c => c.LastAction is { Attacker: ClassicBattleSide.Player, AttackAll: true }).ToArray();
            AssertThat(strikes.Length).IsEqual(1);
            var strike = strikes[0];
            AssertThat(strike.LastActionTargets.Select(h => h.TargetIndex).ToArray()).ContainsExactly(order);
            AssertThat(strike.LastAction!.TargetIndex).IsEqual(order[^1]);
            AssertThat(strike.LastActionTargets.All(h => h.Damage is > 0 and < 500)).IsTrue();
            var attack = samples.Where(s => s.Draw.StruckEnemies is not null).ToArray();
            // The first frame 8 at the centre approach is pose 4. Repeated host updates are not poses.
            AssertThat(attack.Select(s => s.Draw.PlayerFrame).Distinct().Take(3).ToArray()).ContainsExactly(7, 8, 9);
            var approach = attack.First(s => s.Draw.PlayerFrame == 8);
            AssertThat(approach.Draw.PlayerPosition).IsEqual(new Vector2(214, 120));
            AssertThat(approach.Draw.StruckEnemies!.Select(hit => hit.Slot).ToArray()).ContainsExactly(order);
            AssertThat(approach.Submitted).IsEqual(slots.Length + 1);
            var effects = attack.Where(s => s.Draw.EffectFrame.HasValue).ToArray();
            AssertThat(effects.Select(s => s.Draw.EffectFrame!.Value).Distinct().ToArray()).ContainsExactly(0, 1, 2);
            var origins = bodies.ToDictionary(s => s.SlotOrIndex, s => s.Position);
            foreach (var effect in effects.DistinctBy(s => s.Draw.EffectFrame))
            {
                AssertThat(effect.Draw.SortedSprites.Where(s => s.Kind == StoryBattleSpriteKind.AttackEffect)
                    .Select(s => s.Position).ToArray()).ContainsExactly(order.Select(i => origins[i]).ToArray());
                AssertThat(effect.Submitted).IsEqual(2 * slots.Length + 1);
            }
            var impact = effects.First(s => s.Draw.EffectFrame == 1).Draw;
            var numbers = impact.NumberDigits.Where(d => d.Color == StoryNumberColor.Blue).GroupBy(d => d.Slot).ToArray();
            AssertThat(numbers.Select(n => n.First().Position.X).ToArray()).ContainsExactly(order.Select(i => origins[i].X).ToArray());
            AssertThat(numbers.Select(n => n.Reverse().Aggregate(0, (v, d) => v * 10 + d.Digit)).ToArray())
                .ContainsExactly(strike.LastActionTargets.Select(h => h.Damage).ToArray());
            AssertThat(actions.Where(c => c.LastAction?.Attacker == ClassicBattleSide.Enemy)
                .Select(c => c.LastAction!.ActorIndex).Order().ToArray()).ContainsExactly(slots);
            var contact = opening.Draw.PlayerPosition + new Vector2(-44, -16);
            AssertThat(samples.SelectMany(s => s.Draw.SortedSprites)
                .Where(s => s.Kind == StoryBattleSpriteKind.Enemy && s.Position == contact)
                .Select(s => s.SlotOrIndex).Distinct().Order().ToArray()).ContainsExactly(slots);
            AssertThat(main.WorldBattleMode == StoryBattlePresentation.Settlement).IsTrue();
            AssertThat(battle.Settlement!.ExperienceGranted).IsEqual(3 * slots.Length);
            await ReturnToWorld(host, trigger, request, (uint)(7 * slots.Length));
        }
        finally { main.UpdateCompleted -= Capture; }
    }

    [TestCase(Timeout = 20000)]
    public async Task All_target_victory_retires_in_slot_order_then_hands_the_scene_to_0092()
    {
        using var fixture = SyntheticCampaignFixture.Create().WithEventObject1Trigger(1)
            .WithRoles(roles => roles[0].AttackAll = 1)
            .WithPreMagicIndices(0).WithEnemySprites(2, 3)
            .WithEnemies(enemies =>
            {
                enemies.Clear();
                foreach (var (id, exp, cash, sound) in new[] { (1, 3, 5, 29), (2, 7, 11, 17), (3, 13, 19, 23) })
                    enemies.Add(new() { EnemyId = id, Health = 1, PhysicalResistance = 1, Exp = exp, Cash = cash,
                        DeathSound = sound, IdleFrames = 1, IdleAnimSpeed = 1, AttackFrames = 1, ElementalResistance = new int[5] });
            })
            .WithEnemyTeams(teams => teams[0].Enemies = [301, 302, 303])
            .WithObjects(objects =>
            {
                for (int id = 1; id <= 3; id++)
                    objects.Add(new() { ObjectId = 300 + id, View = "enemy", RawWords = [id, 0, 0, id == 1 ? 4 : 0, 0, 0, 0] });
            })
            .WithCommandsJson("""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
                  {"label":"L0002","op":"changeCash","amount":10,"to":"L0003","next":"L0003","source":{"index":2,"opcode":30,"operands":[10,3,0]}},
                  {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0004","op":"showMagicCastAnimation","playerOperand":1,"next":"L0005","source":{"index":4,"opcode":146,"operands":[1,0,0]}},
                  {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        using var host = Start(fixture);
        await host.AwaitUpdates(1);
        var main = host.Main;
        var samples = new List<(StoryBattleDrawSnapshot Draw, int Backups, int Fade)>();
        void Capture()
        {
            if (main.WorldBattleView is { } view)
                samples.Add((view.DrawSnapshot, view.Compositor!.BackupCount, view.Compositor.FadeStep));
        }
        main.UpdateCompleted += Capture;
        try
        {
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "attack all three enemies");
            var trigger = main.Dynamic!.Trigger!;
            var request = trigger.PendingBattle!;
            var battle = request.Session;
            AssertThat(battle.Current.Players[0].CanAttackAll).IsTrue();
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.Settlement, "all enemies defeated");
            AssertThat(battle.Settlement!.ExperienceGranted).IsEqual(23);
            AssertThat(battle.Settlement.CashGranted).IsEqual(35);
            await ReturnToWorld(host, trigger, request, 35);
            var action = battle.Events.Single(e => e.Kind == "action");
            AssertThat(action.Combat.LastActionTargets.Select(h => h.TargetIndex).ToArray()).ContainsExactly(2, 1, 0);
            var sounds = battle.Events.SelectMany(e => e.Sounds)
                .Where(s => s.Kind is BattleSfxKind.EnemyDeath or BattleSfxKind.EnemiesCleared).ToArray();
            AssertThat(sounds.Select(s => s.SoundId).ToArray()).ContainsExactly(29, 17, 23, 0);
            AssertThat(sounds[^1].Kind).IsEqual(BattleSfxKind.EnemiesCleared);
            AssertThat(main.WorldBattleCastSegmentCompletions).IsEqual(1);
            var cast = samples.Where(s => s.Draw.ActiveCastSegment is not null).ToArray();
            int backup = System.Array.FindIndex(cast, s => s.Draw.ActiveCastSegment!.BackupScreenRequested);
            AssertThat(backup).IsGreater(0);
            AssertThat(cast[backup - 1].Draw.PlayerColorShift).IsEqual(8);
            AssertThat(cast[backup].Draw.PlayerColorShift).IsEqual(0);
            AssertThat(cast[backup].Backups).IsEqual(cast[backup - 1].Backups + 1);
            AssertThat(cast.Skip(backup).All(s => s.Backups == cast[backup].Backups && s.Draw.FadeStep == s.Fade)).IsTrue();
            AssertThat(cast.Skip(backup).Select(s => s.Fade).Distinct().ToArray()).ContainsExactly(Enumerable.Range(0, 72).ToArray());
        }
        finally { main.UpdateCompleted -= Capture; }
    }

    private static async Task ReturnToWorld(WorldBoundaryHost host, TriggerScriptSession trigger, TriggerBattleRequest request, uint cash)
    {
        var main = host.Main;
        AssertThat(main.WorldCash!.Cash).IsEqual(0u);
        await host.WaitFor(() =>
        {
            if (main.WorldBattleMode == StoryBattlePresentation.Settlement) host.Tap(Key.Enter);
            return !main.WorldBattleActive && main.Dynamic?.Phase == DynamicEventPhase.Exploring;
        }, "story continuation");
        var result = request.Session.Result!;
        AssertThat(result.Outcome).IsEqual(ClassicBattlePhase.Won);
        AssertThat(result.BranchAddress).IsEqual(2);
        AssertThat(result.State.Cash!.Value).IsEqual(cash);
        AssertThat(trigger.AcknowledgeBattle(request.Id, result)).IsFalse();
        int x = main.Exploration!.Leader.X;
        host.Press(Key.Right);
        await host.WaitFor(() => main.Exploration!.Leader.X > x, "move after handoff");
        host.Release(Key.Right);
        AssertThat(main.WorldBattlesCompleted).IsEqual(1);
        AssertThat(main.WorldCash.Cash).IsEqual(cash + 10u);
        host.AssertHealthy();
    }

    private sealed record Frame(StoryBattlePresentation Mode, StoryBattleDrawSnapshot Draw, int Submitted);

    private static WorldBoundaryHost Start(SyntheticCampaignFixture fixture) => new(fixture.CreateConfiguration(
        language: "en", saveDirectory: $"user://battle-formation-{fixture.Guid}", battleSeed: 1));

    private static SyntheticCampaignFixture Transformation(bool mapped) => SyntheticCampaignFixture.Create()
        .WithEventObject1Trigger(1)
        .WithEnemySprites(2)
        .WithEnemies(enemies =>
        {
            var original = enemies[0];
            original.Health = 43;
            original.PhysicalResistance = 1;
            original.Cash = 11;
            original.AttackSound = 17;
            original.DeathSound = 19;
            // Both paths have object 302 and sprite 2. Only the fault-injection control lacks the stats row.
            if (mapped) enemies.Add(new()
            {
                EnemyId = 2, Health = 999, PhysicalResistance = 1, Exp = 3, Cash = 31, Dexterity = 1,
                AttackStrength = 5, IdleFrames = 2, IdleAnimSpeed = 3, AttackFrames = 1, ActWaitFrames = 1,
                ElementalResistance = new int[5], AttackSound = 27, DeathSound = 29, YPosOffset = 65529
            });
        })
        .WithEnemyTeams(teams => teams[0].Enemies = [301])
        .WithObjects(objects =>
        {
            objects.Add(new() { ObjectId = 301, View = "enemy", RawWords = [1, 0, 4, 13, 8, 0, 0] });
            objects.Add(new() { ObjectId = 302, View = "enemy", RawWords = [2, 0, 15, 17, 19, 0, 0] });
        })
        .WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"changeCash","amount":10,"to":"L0003","next":"L0003","source":{"index":2,"opcode":30,"operands":[10,3,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"end","mode":"advance","next":"L0005","source":{"index":4,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0005","op":"changeCash","amount":13,"to":"L0006","next":"L0006","source":{"index":5,"opcode":30,"operands":[13,6,0]}},
              {"label":"L0006","op":"end","mode":"advance","next":"L0007","source":{"index":6,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0007","op":"end","mode":"keep","next":"L0008","source":{"index":7,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0008","op":"changeCash","amount":7,"to":"L0009","next":"L0009","source":{"index":8,"opcode":30,"operands":[7,9,0]}},
              {"label":"L0009","op":"enemyTransform","objectId":302,"next":"L000A","source":{"index":9,"opcode":159,"operands":[302,0,0]}},
              {"label":"L000A","op":"end","mode":"advance","next":"L000B","source":{"index":10,"opcode":1,"operands":[0,0,0]}},
              {"label":"L000B","op":"changeCash","amount":17,"to":"L000C","next":"L000C","source":{"index":11,"opcode":30,"operands":[17,12,0]}},
              {"label":"L000C","op":"end","mode":"keep","next":"L000D","source":{"index":12,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000D","op":"changeCash","amount":23,"to":"L000E","next":"L000E","source":{"index":13,"opcode":30,"operands":[23,14,0]}},
              {"label":"L000E","op":"end","mode":"keep","next":"L000F","source":{"index":14,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000F","op":"changeCash","amount":100,"to":"L0010","next":"L0010","source":{"index":15,"opcode":30,"operands":[100,16,0]}},
              {"label":"L0010","op":"end","mode":"keep","next":"L0011","source":{"index":16,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0011","op":"changeCash","amount":200,"to":"L0012","next":"L0012","source":{"index":17,"opcode":30,"operands":[200,18,0]}},
              {"label":"L0012","op":"end","mode":"keep","next":"L0013","source":{"index":18,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0013","op":"changeCash","amount":300,"to":"L0014","next":"L0014","source":{"index":19,"opcode":30,"operands":[300,20,0]}},
              {"label":"L0014","op":"end","mode":"keep","next":null,"source":{"index":20,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();

    private static SyntheticCampaignFixture Formation(int copies, bool gap)
    {
        var fixture = SyntheticCampaignFixture.Create()
            .WithEventObject1Trigger(1)
            .WithRoles(roles => roles[0].AttackAll = 1)
            .WithEnemies(enemies =>
            {
                var enemy = enemies[0];
                enemy.Health = 500 * (copies + 1);
                enemy.Level = enemy.Defense = 0;
                enemy.PhysicalResistance = 1;
                enemy.Cash = 7;
                enemy.Exp = 3;
            })
            .WithEnemyTeams(teams => teams[0].Enemies = copies > 0 ? [301] : gap ? [301, 301, 301, 0, 301] : [301, 301, 301, 301])
            .WithObjects(objects => objects.Add(new() { ObjectId = 301, View = "enemy", RawWords = [1, 0, copies > 0 ? 4 : 5, 0, 0, 0, 0] }))
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
                  {"label":"L0002","op":"changeCash","amount":10,"to":"L0003","next":"L0003","source":{"index":2,"opcode":30,"operands":[10,3,0]}},
                  {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0004","op":"enemyDivide","copies":{{{copies}}},"failTarget":null,"next":"L0005","source":{"index":4,"opcode":156,"operands":[{{{copies}}},0,0]}},
                  {"label":"L0005","op":"end","mode":"advance","next":"L0006","source":{"index":5,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0006","op":"inflictDamageToEnemy","scope":1,"damage":500,"next":"L0007","source":{"index":6,"opcode":33,"operands":[1,500,0]}},
                  {"label":"L0007","op":"end","mode":"keep","next":null,"source":{"index":7,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        var data = ResourceLoader.Load<PalCampaignData>(fixture.CampaignDataUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
        data.EnemyPosX = Enumerable.Range(0, 25).Select(i => 40 + 35 * (i / 5) + i % 5).ToArray();
        data.BattleEffectAttackIndices = new int[6];
        AssertThat(ResourceSaver.Save(data, fixture.CampaignDataUri)).IsEqual(Error.Ok);
        return fixture;
    }
}
