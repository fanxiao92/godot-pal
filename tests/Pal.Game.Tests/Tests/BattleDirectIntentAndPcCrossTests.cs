using System;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Game.Battle;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Mobile")]
public class BattleDirectIntentAndPcCrossTests
{
    private const string StartBattleCommands = """
        [
          {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
          {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
        ]
        """;

    private const string TwoMemberStartBattleCommands = """
        [
          {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,0]}},
          {"label":"L0002","op":"addItem","itemId":101,"count":2,"next":"L0003","source":{"index":2,"opcode":31,"operands":[101,2,0]}},
          {"label":"L0003","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0004","source":{"index":3,"opcode":7,"operands":[1,0,0]}},
          {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
        ]
        """;

    [TestCase(Timeout = 60000)]
    public async Task Pc_battle_cross_shows_three_state_coop_uses_arrows_only_and_cancels_auto_with_A()
    {
        using var fixture = new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(
            obj1Trigger: 1,
            commandsJson: StartBattleCommands,
            partyRoleIds: [0],
            catalogRoutes: true);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri, titleMenu: false, battleSeed: 1));
        int previousMaxFps = Engine.MaxFps;
        try
        {
            Engine.MaxFps = 60;
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

            // Solo party: CooperativeMagic quadrant must be Disabled (3-state: 1 Active, 2 Normal, 1 Disabled).
            var hud = host.Main.WorldBattleView!.HudLayout!;
            var coop = hud.Quadrants.Single(q => q.Command == BattleHudCommand.CooperativeMagic);
            AssertThat(coop.IsEnabled).IsFalse();
            AssertThat(coop.State).IsEqual(BattleHudQuadrantState.Disabled);
            AssertThat(hud.Quadrants.Single(q => q.Command == BattleHudCommand.Attack).State).IsEqual(BattleHudQuadrantState.Active);
            AssertThat(hud.Quadrants.Single(q => q.Command == BattleHudCommand.Magic).State).IsEqual(BattleHudQuadrantState.Normal);
            AssertThat(hud.Quadrants.Single(q => q.Command == BattleHudCommand.Misc).State).IsEqual(BattleHudQuadrantState.Normal);

            var hudLayer = host.Main.WorldBattleView.HudLayer!;
            AssertThat(hudLayer.ActiveCommandIconCount).IsEqual(1);
            AssertThat(hudLayer.NormalCommandIconCount).IsEqual(2);
            AssertThat(hudLayer.DisabledCommandIconCount).IsEqual(1);

            // W and S must NOT navigate the battle cross (arrow-only navigation in battle).
            int before = host.Updates;
            host.Tap(Key.S);
            await host.Wait(() => host.Updates > before);
            AssertThat(host.Main.WorldBattleView.HudLayout!.Quadrants.Single(q => q.IsHighlighted).Command)
                .IsEqual(BattleHudCommand.Attack);

            before = host.Updates;
            host.Tap(Key.W);
            await host.Wait(() => host.Updates > before);
            AssertThat(host.Main.WorldBattleView.HudLayout!.Quadrants.Single(q => q.IsHighlighted).Command)
                .IsEqual(BattleHudCommand.Attack);

            // Right arrow cannot highlight disabled CooperativeMagic.
            before = host.Updates;
            host.Tap(Key.Right);
            await host.Wait(() => host.Updates > before);
            AssertThat(host.Main.WorldBattleView.HudLayout!.Quadrants.Single(q => q.IsHighlighted).Command)
                .IsEqual(BattleHudCommand.Attack);

            // Arrow keys still navigate valid quadrants (Down -> Misc, Up -> Attack, Left -> Magic).
            before = host.Updates;
            host.Tap(Key.Down);
            await host.Wait(() => host.Updates > before);
            AssertThat(host.Main.WorldBattleView.HudLayout!.Quadrants.Single(q => q.IsHighlighted).Command)
                .IsEqual(BattleHudCommand.Misc);

            before = host.Updates;
            host.Tap(Key.Up);
            await host.Wait(() => host.Updates > before);
            AssertThat(host.Main.WorldBattleView.HudLayout!.Quadrants.Single(q => q.IsHighlighted).Command)
                .IsEqual(BattleHudCommand.Attack);

            // Pressing A enters auto-battle (not Left/Magic), and pressing A again during Resolving/Feedback exits cleanly.
            before = host.Updates;
            host.Tap(Key.A);
            await host.Wait(() => host.Main.WorldBattleAutoBattle && host.Main.WorldBattleMode != StoryBattlePresentation.AttackMenu);
            AssertThat(host.Main.WorldBattleAutoBattle).IsTrue();

            host.Tap(Key.A);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && !host.Main.WorldBattleAutoBattle, maxFrames: 600);
            AssertThat(host.Main.WorldBattleAutoBattle).IsFalse();
            host.AssertHealthy();
        }
        finally
        {
            Engine.MaxFps = previousMaxFps;
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task Direct_intent_host_bridge_queries_submits_and_refunds_without_synthetic_keys()
    {
        using var fixture = new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(
            obj1Trigger: 1,
            commandsJson: TwoMemberStartBattleCommands,
            catalogRoutes: true);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri, titleMenu: false, battleSeed: 1));
        int previousMaxFps = Engine.MaxFps;
        try
        {
            Engine.MaxFps = 60;
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

            // Two healthy members with coop magic: all 4 quadrants enabled (0 Disabled).
            var hud = host.Main.WorldBattleView!.HudLayout!;
            AssertThat(hud.Quadrants.Single(q => q.Command == BattleHudCommand.CooperativeMagic).State)
                .IsEqual(BattleHudQuadrantState.Normal);
            AssertThat(host.Main.WorldBattleView.HudLayer!.DisabledCommandIconCount).IsEqual(0);

            var p0 = host.Main.QueryWorldBattleDirectIntent();
            AssertThat(p0.IsSelecting).IsTrue();
            AssertThat(p0.PartyIndex).IsEqual(0);
            AssertThat(p0.CanCooperate).IsTrue();
            AssertThat(p0.CooperativeMagic is not null).IsTrue();
            AssertThat(p0.UsableItems.Any(i => i.ItemObjectId == 101)).IsTrue();
            AssertThat(p0.ThrowableItems.Any(i => i.ItemObjectId == 101)).IsTrue();

            // Invalid target is rejected cleanly without mutating battle state.
            AssertThat(host.Main.SubmitWorldBattleAttack(99).Status).IsEqual(BattleDirectIntentStatus.InvalidTarget);
            AssertThat(host.Main.WorldBattle!.Current.SelectingPlayerIndex).IsEqual(0);

            // Direct item submission reserves 1 copy; member 1 sees remaining available count decremented.
            int initialAvailable = p0.UsableItems.Single(i => i.ItemObjectId == 101).AvailableAmount;
            AssertThat(host.Main.SubmitWorldBattleItem(101, targetSlot: 0, isThrow: false).Accepted).IsTrue();
            var p1 = host.Main.QueryWorldBattleDirectIntent();
            AssertThat(p1.PartyIndex).IsEqual(1);
            AssertThat(p1.CanCancelSelection).IsTrue();
            int remainingForP1 = p1.UsableItems.FirstOrDefault(i => i.ItemObjectId == 101)?.AvailableAmount ?? 0;
            AssertThat(remainingForP1).IsEqual(initialAvailable - 1);

            // Cross-member cancel refunds the reserved item back to member 0.
            AssertThat(host.Main.CancelWorldBattleSelection().Accepted).IsTrue();
            var p0Refunded = host.Main.QueryWorldBattleDirectIntent();
            AssertThat(p0Refunded.PartyIndex).IsEqual(0);
            AssertThat(p0Refunded.UsableItems.Single(i => i.ItemObjectId == 101).AvailableAmount).IsEqual(initialAvailable);

            // Direct cooperative magic submission enters Resolving without synthetic keys.
            AssertThat(host.Main.SubmitWorldBattleCooperativeMagic(targetSlot: 0).Accepted).IsTrue();
            AssertThat(host.Main.WorldBattleMode).IsEqual(StoryBattlePresentation.Resolving);
            host.AssertHealthy();
        }
        finally
        {
            Engine.MaxFps = previousMaxFps;
        }
    }
}
