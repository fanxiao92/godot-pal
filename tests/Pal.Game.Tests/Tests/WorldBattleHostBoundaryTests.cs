using System;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Game.Battle;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

/// <summary>M15-2 (#455): Deep battle host regressions and pure battle presentation contracts
/// migrated from StoryRoundtripSceneTests / StoryBattlePrivatePresentationTests onto formal World
/// + SyntheticCampaignFixture.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldBattleHostBoundaryTests
{
    [TestCase]
    public void FloatingNumbersUseUnsignedWallAgeRightAlignedBlueDigitsAndWrap()
    {
        foreach (uint start in new[] { 100u, uint.MaxValue - 19 })
        {
            var numbers = new StoryBattleNumbers();
            numbers.EnqueueAction(43, new(1, ClassicBattleSide.Player, 7, 297, true, false), new(100, 10), start, true);
            AssertThat(numbers.At(start).Count).IsEqual(0);
            AssertThat(numbers.LabelAt(start) is null).IsTrue();
            numbers.RevealPending();
            foreach (var (age, y) in new[] { (0u, 10), (39u, 10), (40u, 9), (439u, 0) })
            {
                var digits = numbers.At(unchecked(start + age));
                AssertThat(digits.Count).IsEqual(3); // overkill 297, never clamped 43
                AssertThat(digits.Select(d => d.Digit).SequenceEqual(new[] { 7, 9, 2 })).IsTrue();
                AssertThat(digits.Select(d => d.Position).SequenceEqual(new[] { new Vector2(100, y), new Vector2(94, y), new Vector2(88, y) })).IsTrue();
                AssertThat(digits.All(d => d.Color == StoryNumberColor.Blue && d.BornAt == start)).IsTrue();
                AssertThat(numbers.LabelAt(unchecked(start + age)) == 60003).IsTrue();
            }
            AssertThat(numbers.At(unchecked(start + 440)).Count).IsEqual(0);
            AssertThat(numbers.LabelAt(unchecked(start + 440)) is null).IsTrue();
            var late = new StoryBattleNumbers();
            late.Enqueue(1, new(10, 10), StoryNumberColor.Blue, start);
            AssertThat(late.At(unchecked(start + 900)).Count).IsEqual(0);
        }
    }

    [TestCase]
    public void FloatingNumberSlotsUseFirstEmptySixPixelFiveDigitLayoutZeroEvadeAndClear()
    {
        var numbers = new StoryBattleNumbers();
        AssertThat(numbers.Enqueue(0, Vector2.Zero, StoryNumberColor.Blue, 0)).IsFalse();
        numbers.EnqueueAction(20, new(1, ClassicBattleSide.Enemy, 0, 0, false, true), new(240, 95), 0, false);
        AssertThat(numbers.At(0).Count).IsEqual(0);
        AssertThat(numbers.LabelAt(0) == 60002).IsTrue();
        numbers.BeginAction(); AssertThat(numbers.LabelAt(0) is null).IsTrue();
        for (int i = 0; i < 16; i++) AssertThat(numbers.Enqueue(65535, new(100, 10), StoryNumberColor.Cyan, i == 0 ? 0u : 40u)).IsTrue();
        AssertThat(numbers.Enqueue(1, Vector2.Zero, StoryNumberColor.Blue, 40)).IsFalse();
        var digits = numbers.At(40);
        AssertThat(digits.Count).IsEqual(80);
        AssertThat(digits.Take(5).Select(d => d.Digit).SequenceEqual(new[] { 5, 3, 5, 5, 6 })).IsTrue();
        AssertThat(digits.Take(5).Select(d => d.Position.X).SequenceEqual(new[] { 109f, 103f, 97f, 91f, 85f })).IsTrue();
        AssertThat(numbers.At(440).Count).IsEqual(75);
        AssertThat(numbers.Enqueue(1, new(100, 10), StoryNumberColor.Yellow, 440)).IsTrue();
        AssertThat(numbers.At(440)[0].Slot).IsEqual(0);
        numbers.Clear(); AssertThat(numbers.At(440).Count).IsEqual(0); AssertThat(numbers.LabelAt(440) is null).IsTrue();
    }

    [TestCase]
    public void PlayerPhysicalLiteralFramesEffectsRecoilAndHitOnlyHp()
    {
        var sequence = new StoryPlayerAttackPresentation(new(240, 170), new(100, 120), 80, 0, 1);
        int[] frames = [7, 7, 7, 7, 8, 8, 8, 9, 9, 9, 9, 9, 9, 1, 1, 1];
        Vector2[] positions = [new(240, 170), new(240, 170), new(240, 170), new(240, 170),
            new(164, 140), new(164, 140), new(154, 138), new(154, 138), new(154, 138), new(156, 139),
            new(156, 139), new(156, 139), new(156, 139), new(240, 170), new(240, 170), new(240, 170)];
        Vector2[] enemyPositions = [new(92, 116), new(96, 118), new(94, 117)];
        Vector2[] fxPositions = [new(100, 122), new(84, 138), new(68, 154)];
        for (int tick = 0; tick < 16; tick++)
        {
            var shown = sequence.At(tick, 25);
            AssertThat(shown.PlayerFrame).IsEqual(frames[tick]);
            AssertThat(shown.PlayerPosition == positions[tick]).IsTrue();
            AssertThat(shown.DisplayedEnemyHp).IsEqual(tick < 7 ? 80 : 0);
            AssertThat(shown.ResultVisible == (tick >= 7)).IsTrue();
            AssertThat(shown.EnemyColorShift).IsEqual(tick is 8 or 9 ? 6 : 0);
            AssertThat(shown.EnemyPosition == (tick is >= 10 and <= 12 ? enemyPositions[tick - 10] : new Vector2(100, 120))).IsTrue();
            AssertThat(shown.EffectFrame == (tick is >= 7 and <= 9 ? tick - 7 : (int?)null)).IsTrue();
            if (tick is >= 7 and <= 9) AssertThat(shown.EffectPosition == fxPositions[tick - 7]).IsTrue();
        }
    }

    [TestCase]
    public void EnemyIdleWordCounterCyclesPersistsAcrossActionsAndDoesNotCoerceZero()
    {
        var idle = new StoryEnemyIdleState(3, 2);
        int[] expectedFrames = [0, 1, 1, 2, 2, 0];
        int[] expectedCounters = [1, 2, 1, 2, 1, 2];
        for (int i = 0; i < 6; i++)
        {
            idle.Advance();
            AssertThat(idle.Frame).IsEqual(expectedFrames[i]);
            AssertThat((int)idle.Counter).IsEqual(expectedCounters[i]);
        }
        idle.SetFrame(5);
        AssertThat((int)idle.Counter).IsEqual(2);
        idle.Advance(); AssertThat(idle.Frame).IsEqual(0); AssertThat((int)idle.Counter).IsEqual(1);
        idle.Advance(); AssertThat(idle.Frame).IsEqual(1); AssertThat((int)idle.Counter).IsEqual(2);
        idle.Advance(); AssertThat(idle.Frame).IsEqual(1); AssertThat((int)idle.Counter).IsEqual(1);

        var slots = new[] { new StoryEnemyIdleState(3, 2), new StoryEnemyIdleState(2, 3) };
        int[][] frames = [[0, 0], [1, 0], [1, 1], [2, 1], [2, 1], [0, 0]];
        int[][] counters = [[1, 2], [2, 1], [1, 3], [2, 2], [1, 1], [2, 3]];
        for (int tick = 0; tick < frames.Length; tick++)
        {
            foreach (var slot in slots) slot.Advance();
            AssertThat(slots.Select(slot => slot.Frame).SequenceEqual(frames[tick])).IsTrue();
            AssertThat(slots.Select(slot => (int)slot.Counter).SequenceEqual(counters[tick])).IsTrue();
        }
        slots[1].SetFrame(5);
        AssertThat(slots[0].Frame).IsEqual(0);
        AssertThat((int)slots[0].Counter).IsEqual(2);
        AssertThat((int)slots[1].Counter).IsEqual(3);
        var zero = new StoryEnemyIdleState(3, 0);
        zero.Advance(); AssertThat((int)zero.Counter).IsEqual(65535); AssertThat(zero.Frame).IsEqual(0);
        zero.SetFrame(2); zero.Advance(); AssertThat((int)zero.Counter).IsEqual(65534); AssertThat(zero.Frame).IsEqual(2);
        var fresh = new StoryEnemyIdleState(3, 2);
        AssertThat(fresh.Frame).IsEqual(0); AssertThat((int)fresh.Counter).IsEqual(2);
    }

    [TestCase]
    public void StoryBattlePoseClockEnforcesFortyMillisecondsLateDeliveryWrapAndRestart()
    {
        foreach (uint start in new[] { 100u, uint.MaxValue - 19 })
        {
            var clock = StoryBattlePoseClock.Start(start);
            AssertThat(clock.Pose).IsEqual(0);
            AssertThat(clock.Advance(unchecked(start + 39)) == clock).IsTrue();
            var due = clock.Advance(unchecked(start + 40));
            AssertThat(due.Pose).IsEqual(1);
            AssertThat(due.PoseStartedAt).IsEqual(unchecked(start + 40));
            var late = clock.Advance(unchecked(start + 900));
            AssertThat(late.Pose).IsEqual(1);
            AssertThat(late.PoseStartedAt).IsEqual(unchecked(start + 900));
            AssertThat(late.Advance(unchecked(start + 939)) == late).IsTrue();
            AssertThat(late.Advance(unchecked(start + 940)).Pose).IsEqual(2);
            var restarted = StoryBattlePoseClock.Start(unchecked(start + 910));
            AssertThat(restarted.Pose).IsEqual(0);
            AssertThat(restarted.Advance(unchecked(start + 949)) == restarted).IsTrue();
            AssertThat(restarted.Advance(unchecked(start + 950)).Pose).IsEqual(1);
        }
    }

    [TestCase(Timeout = 25000)]
    public async Task Active_battle_exit_releases_overlay_and_leaves_zero_orphan_nodes()
    {
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObject1Trigger(1)
            .Build();

        double orphansBefore = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
        PalStoryBattleView? battleView;
        using (var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en")))
        {
            await host.AwaitUpdates(1);
            host.Tap(Key.Enter);
            await host.WaitFor(() => host.Main.WorldBattle is not null && host.Main.WorldBattleView is not null,
                "active battle view attached");
            battleView = host.Main.WorldBattleView;
            AssertThat(GodotObject.IsInstanceValid(battleView!)).IsTrue();
        }
        AssertThat(GodotObject.IsInstanceValid(battleView!)).IsFalse();
        double orphansAfter = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
        AssertThat(orphansAfter - orphansBefore).IsEqual(0.0);
    }

    [TestCase(Timeout = 25000)]
    public async Task Dead_party_member_revives_at_half_max_hp_through_formal_world_victory()
    {
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObject1Trigger(1)
            .WithBaselineParty(0, 1)
            .WithRoles(roles =>
            {
                roles[0].Hp = 100;
                roles[0].MaxHp = 100;
                roles[0].AttackStrength = 120;
                roles[1].Hp = 0; // dead at battle entry
                roles[1].MaxHp = 120;
            })
            .WithEnemies(enemies => enemies[0].Health = 10)
            .Build();

        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en"));
        await host.AwaitUpdates(1);

        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.WorldBattle is not null
            && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "battle ready");

        // Role 0 attacks enemy 0, Role 1 defends -> wins immediately; Role 1 (0 HP -> 1 HP at start) revives at half MaxHp (60)
        host.Main.WorldBattle!.SelectAttack(0, 0);
        host.Main.WorldBattle!.SelectDefend(1);
        await host.WaitFor(() => host.Main.WorldBattlesCompleted == 1 && !host.Main.WorldBattleActive,
            "victory settled");

        AssertThat(host.Main.RoleLiveState!.Roles[1].Hp).IsEqual(60);
        host.AssertHealthy();
    }
}
