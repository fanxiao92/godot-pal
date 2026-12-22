using System;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.Settings;
using Pal.Game.Battle;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests.Mobile;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Mobile")]
public sealed class MobileBattleHudTests
{
    private const string SoloStartBattleCommands = """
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

    private static void SendTouchTap(Main main, int x, int y, int index = 0)
    {
        var viewport = main.GetViewport();
        var pos = new Vector2(x, y);
        viewport.PushInput(new InputEventScreenTouch
        {
            Index = index,
            Position = pos,
            Pressed = true,
            Canceled = false,
        });
        viewport.PushInput(new InputEventScreenTouch
        {
            Index = index,
            Position = pos,
            Pressed = false,
            Canceled = false,
        });
    }

    private static void SendEmulatedMouseClick(Main main, int x, int y)
    {
        var viewport = main.GetViewport();
        var pos = new Vector2(x, y);
        viewport.PushInput(new InputEventMouseButton
        {
            Device = (int)InputEvent.DeviceIdEmulation,
            ButtonIndex = MouseButton.Left,
            Position = pos,
            GlobalPosition = pos,
            Pressed = true,
        });
        viewport.PushInput(new InputEventMouseButton
        {
            Device = (int)InputEvent.DeviceIdEmulation,
            ButtonIndex = MouseButton.Left,
            Position = pos,
            GlobalPosition = pos,
            Pressed = false,
        });
    }

    [TestCase(Timeout = 60000)]
    public async Task Desktop_battle_keeps_classic_hud_and_instantiates_zero_mobile_battle_hud()
    {
        using var fixture = new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(
            obj1Trigger: 1,
            commandsJson: SoloStartBattleCommands,
            partyRoleIds: [0],
            catalogRoutes: true);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            battleSeed: 1,
            platformOverride: RuntimePlatform.Desktop));

        int previousMaxFps = Engine.MaxFps;
        try
        {
            Engine.MaxFps = 60;
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

            AssertThat(host.Main.IsMobilePlatform).IsFalse();
            AssertThat(host.Main.MobileBattleHud is null).IsTrue();

            var hudLayer = host.Main.WorldBattleView!.HudLayer!;
            AssertThat(hudLayer.RenderedStatusBoxCount).IsGreater(0);
            AssertThat(hudLayer.ActiveCommandIconCount).IsEqual(1);
            host.AssertHealthy();
        }
        finally
        {
            Engine.MaxFps = previousMaxFps;
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task Android_battle_hides_classic_hud_renders_top_bar_fan_aux_and_ignores_emulated_mouse()
    {
        using var fixture = new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(
            obj1Trigger: 1,
            commandsJson: SoloStartBattleCommands,
            partyRoleIds: [0],
            catalogRoutes: true);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            battleSeed: 1,
            platformOverride: RuntimePlatform.Android));

        int previousMaxFps = Engine.MaxFps;
        try
        {
            Engine.MaxFps = 60;
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

            AssertThat(host.Main.IsMobilePlatform).IsTrue();
            var mobileHud = host.Main.MobileBattleHud;
            AssertThat(mobileHud is not null && mobileHud.IsActive).IsTrue();
            AssertThat(mobileHud!.DrawnGlyphCount).IsGreater(0);

            // Classic bottom status boxes and bottom-left cross must be hidden.
            var classicLayer = host.Main.WorldBattleView!.HudLayer!;
            AssertThat(classicLayer.RenderedStatusBoxCount).IsEqual(0);
            AssertThat(classicLayer.ActiveCommandIconCount).IsEqual(0);
            AssertThat(classicLayer.NormalCommandIconCount).IsEqual(0);
            AssertThat(classicLayer.DisabledCommandIconCount).IsEqual(0);

            // Verify layout: top compact bar (clear of #668 gear x=303..318, y=2..17), 4 primary fan buttons (coop disabled in solo), 5 aux buttons.
            var snap = mobileHud.CurrentSnapshot!;
            var gearReserved = new HudRect(303, 2, 16, 16);
            AssertThat(snap.PartyCards.Count).IsEqual(1);
            AssertThat(snap.PartyCards[0].Bounds.Y >= 2 && snap.PartyCards[0].Bounds.Bottom <= 24).IsTrue();
            AssertThat(snap.PartyCards[0].Bounds.Intersects(gearReserved)).IsFalse();
            AssertThat(snap.PrimaryButtons.Count).IsEqual(4);
            AssertThat(snap.AuxButtons.Count).IsEqual(5);
            AssertThat(snap.PrimaryButtons.Single(b => b.Id == MobileBattleButtonId.Cooperative).Enabled).IsFalse();

            // Emulated mouse click on Magic button must be ignored.
            var magicBtn = snap.PrimaryButtons.Single(b => b.Id == MobileBattleButtonId.Magic);
            int before = host.Updates;
            SendEmulatedMouseClick(host.Main, magicBtn.Bounds.X + 6, magicBtn.Bounds.Y + 6);
            await host.Wait(() => host.Updates > before);
            AssertThat(mobileHud.IgnoredEmulatedMouseCount).IsGreater(0);
            AssertThat(mobileHud.CurrentMode).IsEqual(MobileBattleHudMode.Primary);

            // Auto-battle toggle ON via left-edge 自, then race-free cancel OFF via 自 returning to AttackMenu.
            var autoBtn = snap.AuxButtons.Single(b => b.Id == MobileBattleButtonId.Auto);
            SendTouchTap(host.Main, autoBtn.Bounds.X + 6, autoBtn.Bounds.Y + 6);
            await host.Wait(() => host.Main.WorldBattleAutoBattle && host.Main.WorldBattleMode != StoryBattlePresentation.AttackMenu);
            AssertThat(host.Main.WorldBattleAutoBattle).IsTrue();

            SendTouchTap(host.Main, autoBtn.Bounds.X + 6, autoBtn.Bounds.Y + 6);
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
    public async Task Android_drawers_target_selection_undo_refund_status_and_auto_cancel_work_end_to_end()
    {
        using var fixture = new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(
            obj1Trigger: 1,
            commandsJson: TwoMemberStartBattleCommands,
            catalogRoutes: true);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            battleSeed: 1,
            platformOverride: RuntimePlatform.Android));

        int previousMaxFps = Engine.MaxFps;
        try
        {
            Engine.MaxFps = 60;
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

            var hud = host.Main.MobileBattleHud!;
            var snap = hud.CurrentSnapshot!;

            // 2-member party: Cooperative button is enabled.
            AssertThat(snap.PrimaryButtons.Single(b => b.Id == MobileBattleButtonId.Cooperative).Enabled).IsTrue();

            // 1. Open Magic drawer -> hides primary 4 buttons; tapping left battlefield closes it.
            var magicBtn = snap.PrimaryButtons.Single(b => b.Id == MobileBattleButtonId.Magic);
            int tick = host.Updates;
            SendTouchTap(host.Main, magicBtn.Bounds.X + 6, magicBtn.Bounds.Y + 6);
            await host.Wait(() => host.Updates > tick);
            AssertThat(hud.CurrentMode).IsEqual(MobileBattleHudMode.MagicDrawer);
            AssertThat(hud.CurrentSnapshot!.PrimaryButtons.Count).IsEqual(0);
            AssertThat(hud.CurrentSnapshot.Drawer is not null).IsTrue();
            AssertThat(hud.CurrentSnapshot.Drawer!.Rows.Count).IsGreater(0);
            AssertThat(hud.CurrentSnapshot.Drawer.Rows[0].Bounds.Height >= 19 && hud.CurrentSnapshot.Drawer.Rows[0].Bounds.Height <= 22).IsTrue();

            // Close Magic drawer by tapping left battlefield blank area.
            tick = host.Updates;
            SendTouchTap(host.Main, 80, 100);
            await host.Wait(() => host.Updates > tick);
            AssertThat(hud.CurrentMode).IsEqual(MobileBattleHudMode.Primary);

            // 2. Open Item drawer -> switch between Use and Throw tabs -> select Use item -> confirm on Ally -> member 1 sees decremented count -> Undo refunds!
            var p0Catalog = host.Main.QueryWorldBattleDirectIntent();
            int initialItemCount = p0Catalog.UsableItems.Single(i => i.ItemObjectId == 101).AvailableAmount;

            var itemBtn = hud.CurrentSnapshot!.PrimaryButtons.Single(b => b.Id == MobileBattleButtonId.Item);
            tick = host.Updates;
            SendTouchTap(host.Main, itemBtn.Bounds.X + 6, itemBtn.Bounds.Y + 6);
            await host.Wait(() => host.Updates > tick);
            AssertThat(hud.CurrentMode).IsEqual(MobileBattleHudMode.ItemDrawer);
            AssertThat(hud.CurrentSnapshot!.Drawer!.ActiveItemTab).IsEqual(MobileBattleItemTab.Use);

            // Switch to Throw tab and back to Use tab.
            var throwTab = hud.CurrentSnapshot.Drawer.ThrowTabButton!.Value;
            tick = host.Updates;
            SendTouchTap(host.Main, throwTab.Bounds.X + 8, throwTab.Bounds.Y + 6);
            await host.Wait(() => host.Updates > tick);
            AssertThat(hud.CurrentSnapshot!.Drawer!.ActiveItemTab).IsEqual(MobileBattleItemTab.Throw);
            AssertThat(hud.CurrentSnapshot.Drawer.Rows.Any(r => r.ObjectId == 101)).IsTrue();

            var useTab = hud.CurrentSnapshot.Drawer.UseTabButton!.Value;
            tick = host.Updates;
            SendTouchTap(host.Main, useTab.Bounds.X + 8, useTab.Bounds.Y + 6);
            await host.Wait(() => host.Updates > tick);
            AssertThat(hud.CurrentSnapshot!.Drawer!.ActiveItemTab).IsEqual(MobileBattleItemTab.Use);

            // Tap item 101 -> enters TargetSelect (drawer collapses).
            var itemRow = hud.CurrentSnapshot.Drawer.Rows.Single(r => r.ObjectId == 101);
            tick = host.Updates;
            SendTouchTap(host.Main, itemRow.Bounds.X + 10, itemRow.Bounds.Y + 6);
            await host.Wait(() => host.Updates > tick);
            AssertThat(hud.CurrentMode).IsEqual(MobileBattleHudMode.TargetSelect);
            AssertThat(hud.CurrentSnapshot!.TargetSelection is not null).IsTrue();

            // Tap Confirm Cast -> submits UseItem for member 0 and advances to member 1.
            var confirmBtn = hud.CurrentSnapshot.TargetSelection!.ConfirmButton;
            tick = host.Updates;
            SendTouchTap(host.Main, confirmBtn.Bounds.X + 10, confirmBtn.Bounds.Y + 10);
            await host.Wait(() => host.Updates > tick);
            var p1Catalog = host.Main.QueryWorldBattleDirectIntent();
            AssertThat(p1Catalog.PartyIndex).IsEqual(1);
            int remainingForP1 = p1Catalog.UsableItems.FirstOrDefault(i => i.ItemObjectId == 101)?.AvailableAmount ?? 0;
            AssertThat(remainingForP1).IsEqual(initialItemCount - 1);

            // 3. Left-edge Status button opens read-only party overlay; Undo closes overlay without undoing member 0.
            var statusBtn = hud.CurrentSnapshot!.AuxButtons.Single(b => b.Id == MobileBattleButtonId.Status);
            tick = host.Updates;
            SendTouchTap(host.Main, statusBtn.Bounds.X + 6, statusBtn.Bounds.Y + 6);
            await host.Wait(() => host.Updates > tick);
            AssertThat(hud.CurrentMode).IsEqual(MobileBattleHudMode.StatusOverlay);
            AssertThat(hud.CurrentSnapshot!.StatusOverlay!.PartyCards.Count).IsEqual(2);

            var undoBtn = hud.CurrentSnapshot.AuxButtons.Single(b => b.Id == MobileBattleButtonId.Undo);
            tick = host.Updates;
            SendTouchTap(host.Main, undoBtn.Bounds.X + 6, undoBtn.Bounds.Y + 6);
            await host.Wait(() => host.Updates > tick);
            AssertThat(hud.CurrentMode).IsEqual(MobileBattleHudMode.Primary);
            AssertThat(host.Main.QueryWorldBattleDirectIntent().PartyIndex).IsEqual(1);

            // 4. Tap Undo again in Primary -> cross-member undo returns to member 0 and refunds item 101!
            tick = host.Updates;
            SendTouchTap(host.Main, undoBtn.Bounds.X + 6, undoBtn.Bounds.Y + 6);
            await host.Wait(() => host.Updates > tick);
            var p0Refunded = host.Main.QueryWorldBattleDirectIntent();
            AssertThat(p0Refunded.PartyIndex).IsEqual(0);
            AssertThat(p0Refunded.UsableItems.Single(i => i.ItemObjectId == 101).AvailableAmount).IsEqual(initialItemCount);

            // 5. Direct battlefield target tap + Cancel + Confirm Attack.
            var atkBtn = hud.CurrentSnapshot!.PrimaryButtons.Single(b => b.Id == MobileBattleButtonId.Attack);
            tick = host.Updates;
            SendTouchTap(host.Main, atkBtn.Bounds.X + 10, atkBtn.Bounds.Y + 10);
            await host.Wait(() => host.Updates > tick);
            AssertThat(hud.CurrentMode).IsEqual(MobileBattleHudMode.TargetSelect);
            AssertThat(hud.CurrentSnapshot!.TargetSelection!.Hotzones.Count).IsGreater(0);

            var cancelTargetBtn = hud.CurrentSnapshot.TargetSelection.CancelButton;
            tick = host.Updates;
            SendTouchTap(host.Main, cancelTargetBtn.Bounds.X + 8, cancelTargetBtn.Bounds.Y + 8);
            await host.Wait(() => host.Updates > tick);
            AssertThat(hud.CurrentMode).IsEqual(MobileBattleHudMode.Primary);

            // 6. Auto-battle toggle ON via left-edge 自, then race-free cancel OFF via 自.
            var autoBtn = hud.CurrentSnapshot!.AuxButtons.Single(b => b.Id == MobileBattleButtonId.Auto);
            tick = host.Updates;
            SendTouchTap(host.Main, autoBtn.Bounds.X + 6, autoBtn.Bounds.Y + 6);
            await host.Wait(() => host.Main.WorldBattleAutoBattle && host.Main.WorldBattleMode != StoryBattlePresentation.AttackMenu);
            AssertThat(host.Main.WorldBattleAutoBattle).IsTrue();

            tick = host.Updates;
            SendTouchTap(host.Main, autoBtn.Bounds.X + 6, autoBtn.Bounds.Y + 6);
            await host.Wait(() => host.Updates > tick && !host.Main.WorldBattleAutoBattle);
            AssertThat(host.Main.WorldBattleAutoBattle).IsFalse();
            await host.Wait(() => host.Main.WorldBattleMode is StoryBattlePresentation.AttackMenu or StoryBattlePresentation.Settlement, maxFrames: 600);
            host.AssertHealthy();
        }
        finally
        {
            Engine.MaxFps = previousMaxFps;
        }
    }
}
