using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Core.Input;
using Pal.Core.Menu;
using Pal.Core.Settings;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using Pal.Game.UI;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests.Mobile;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Mobile")]
public sealed class MobileExplorationHudTests
{
    [TestCase(Timeout = 20000)]
    public async Task Desktop_mode_has_zero_mobile_exploration_hud_instantiation()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://mobile-664-desktop-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Desktop);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring }, "desktop startup");

            AssertThat(host.Main.IsMobilePlatform).IsFalse();
            AssertThat(host.Main.MobileExplorationHud).IsNull();
            AssertThat(host.Main.MobileOuterHud).IsNull();
            AssertThat(host.Main.MobileOuterJoystickHud).IsNull();
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Android_19_5_by_9_exploration_shows_outer_scroll_menu_icon_removes_legacy_text_box_and_ignores_emulated_mouse()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://mobile-709-outer-menu-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileOuterHud is { IsContextActionVisible: true }, "mobile outer hud ready");

            // 19.5:9 widescreen with left cutout safe area
            host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(120, 0, 2220, 1080));
            await host.AwaitUpdates(1);

            var outerHud = host.Main.MobileOuterHud!;
            var hud = host.Main.MobileExplorationHud!;
            var layout = host.Main.MobileLayout!.Value;

            // Outer right safe-area shows ⚙ + 📜 (SystemMenu) below ⚙, both outside 320x200 GameRect
            AssertThat(outerHud.IsGearButtonVisible).IsTrue();
            AssertThat(outerHud.IsContextActionVisible).IsTrue();
            AssertThat(outerHud.ActiveContextAction).IsEqual(MobileContextActionKind.SystemMenu);
            AssertThat(outerHud.ContextActionRect.Position.X).IsEqualApprox(layout.ContextActionSlot.X, 0.5f);
            AssertThat(outerHud.ContextActionRect.Position.Y).IsEqualApprox(layout.ContextActionSlot.Y, 0.5f);
            AssertThat(outerHud.ContextActionRect.Position.Y).IsGreater(outerHud.SettingsGearRect.End.Y);
            AssertThat(layout.IsInsideGameRect(outerHud.ContextActionRect.GetCenter().X, outerHud.ContextActionRect.GetCenter().Y)).IsFalse();

            // Away from any searchable target: interact icon & overhead bubble are hidden, legacy "菜单" box is gone
            AssertThat(outerHud.IsInteractActionVisible).IsFalse();
            AssertThat(outerHud.ActiveInteractKind).IsNull();
            AssertThat(hud.Visible).IsFalse();
            AssertThat(hud.IsInteractPromptVisible).IsFalse();
            AssertThat(hud.OverheadBubbleRect).IsNull();

            // Tapping legacy in-canvas "菜单" corner (280, 10) must NOT open menu
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, new Vector2(280f, 10f), pressed: true);
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, new Vector2(280f, 10f), pressed: false);
            await host.AwaitUpdates(2);
            AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);

            // Emulated mouse click on outer 📜 menu icon MUST be ignored
            Vector2 menuCenter = outerHud.ContextActionRect.GetCenter();
            SceneRunnerInput.SendEmulatedMouseButton(host.Main.GetViewport(), menuCenter, pressed: true);
            SceneRunnerInput.SendEmulatedMouseButton(host.Main.GetViewport(), menuCenter, pressed: false);
            await host.AwaitUpdates(3);
            AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);

            // Native screen touch on outer 📜 menu icon opens original system menu and switches slot to ↩ Back
            SceneRunnerInput.SendScreenTouch(host.Main, menuCenter, pressed: true, index: 0);
            await host.WaitFor(() => host.Main.Menu!.Mode != ExplorationMenuMode.Closed, "outer scroll icon opens menu");
            await host.AwaitUpdates(1);
            AssertThat(outerHud.ActiveContextAction).IsEqual(MobileContextActionKind.Back);
            AssertThat(host.Main.MobileOuterJoystickHud!.Visible).IsFalse();
            SceneRunnerInput.SendScreenTouch(host.Main, menuCenter, pressed: false, index: 0);
            await host.AwaitUpdates(1);
            AssertThat(outerHud.IsContextActionPressed).IsFalse();
            AssertThat(host.Main.LogicalInput.IsHeld(LogicalKey.Cancel)).IsFalse();
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Semi_floating_joystick_relocates_enforces_deadzone_switches_four_ways_and_springs_back()
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 512, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build();
        string root = $"user://mobile-664-joy-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileOuterJoystickHud is { IsHudActive: true }, "mobile outer joystick ready");

            // Configure 19.5:9 fullscreen with left camera cutout safe area (2340x1080, cutout 120px on left)
            host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(120, 0, 2220, 1080));
            await host.AwaitUpdates(1);

            var joyHud = host.Main.MobileOuterJoystickHud!;
            var layout = host.Main.MobileLayout!.Value;
            MobileJoystickRegion region = layout.LeftJoystick;
            AssertThat(joyHud.GetParent()).IsSame(host.Main.MobileOuterHudRoot);
            AssertThat(joyHud.Region).IsEqual(region);
            AssertThat(joyHud.HasDirectionalRimGlow).IsFalse();

            var startPos = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);

            // 1. Touch-down in left safe-area pillarbox (outside 320x200 GameRect) lands semi-floating
            var downPos = new Vector2(region.Zone.X + region.OuterRadius + 8f, region.DefaultCenter.Y - 18f);
            AssertThat(layout.IsInsideGameRect(downPos.X, downPos.Y)).IsFalse();
            SceneRunnerInput.SendScreenTouch(host.Main, downPos, pressed: true, index: 0);
            await host.AwaitUpdates(1);
            AssertThat(joyHud.Joystick.IsActive).IsTrue();
            AssertThat(joyHud.Joystick.CenterX).IsEqualApprox(downPos.X, 0.01f);
            AssertThat(joyHud.Joystick.CenterY).IsEqualApprox(downPos.Y, 0.01f);
            AssertThat(joyHud.HasDirectionalRimGlow).IsFalse();

            // 2. Drag within deadzone produces no direction, no rim glow, and no movement
            float insideDeadzone = region.DeadzoneRadius * 0.5f;
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, downPos + new Vector2(insideDeadzone, 0f));
            await host.AwaitUpdates(3);
            AssertThat(joyHud.Joystick.CurrentDirection).IsNull();
            AssertThat(joyHud.HasDirectionalRimGlow).IsFalse();
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();
            AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y)).IsEqual(startPos);

            // 3. Drag East beyond deadzone -> locks East, lights East rim glow
            float dragDist = region.OuterRadius * 0.9f;
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, downPos + new Vector2(dragDist, 0f));
            await host.WaitFor(
                () => host.Main.Exploration!.Leader.X >= startPos.X + 32 && host.Main.Exploration!.Leader.Y > startPos.Y,
                "leader walks East (SE isometric)");
            AssertThat(joyHud.Joystick.CurrentDirection).IsEqual(LogicalDirection.East);
            AssertThat(joyHud.HasDirectionalRimGlow).IsTrue();
            AssertThat(joyHud.RimGlowDirection).IsEqual(LogicalDirection.East);

            // 4. Slide to South -> locks South, lights South rim glow, leader walks South (SW isometric)
            var afterEast = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, downPos + new Vector2(0f, dragDist));
            await host.WaitFor(
                () => host.Main.Exploration!.Leader.X < afterEast.X && host.Main.Exploration!.Leader.Y > afterEast.Y,
                "leader walks South (SW isometric)");
            AssertThat(joyHud.Joystick.CurrentDirection).IsEqual(LogicalDirection.South);
            AssertThat(joyHud.HasDirectionalRimGlow).IsTrue();
            AssertThat(joyHud.RimGlowDirection).IsEqual(LogicalDirection.South);

            // 5. Hysteresis + 35% magnetic bias: drift 50° left of South (past 45° diagonal, inside 55° hysteresis) -> stays South
            float rad50 = 50f * MathF.PI / 180f;
            Vector2 drift50 = downPos + new Vector2(-MathF.Sin(rad50) * dragDist, MathF.Cos(rad50) * dragDist);
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, drift50);
            await host.AwaitUpdates(2);
            AssertThat(joyHud.Joystick.CurrentDirection).IsEqual(LogicalDirection.South);
            AssertThat(joyHud.RimGlowDirection).IsEqual(LogicalDirection.South);
            AssertThat(MathF.Abs(joyHud.Joystick.VisualKnobX - joyHud.Joystick.CenterX))
                .IsEqualApprox(MathF.Abs(joyHud.Joystick.KnobX - joyHud.Joystick.CenterX) * 0.65f, 0.5f);

            // 6. Push 56° left of South (past 55° threshold) -> switches cleanly to West
            float rad56 = 56f * MathF.PI / 180f;
            Vector2 drift56 = downPos + new Vector2(-MathF.Sin(rad56) * dragDist, MathF.Cos(rad56) * dragDist);
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, drift56);
            await host.AwaitUpdates(2);
            AssertThat(joyHud.Joystick.CurrentDirection).IsEqual(LogicalDirection.West);
            AssertThat(joyHud.RimGlowDirection).IsEqual(LogicalDirection.West);

            // 7. Seamless slide to North without lifting finger
            var afterWest = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, downPos + new Vector2(0f, -dragDist));
            await host.WaitFor(
                () => host.Main.Exploration!.Leader.X > afterWest.X && host.Main.Exploration!.Leader.Y < afterWest.Y,
                "leader switches smoothly to North (NE isometric)");
            AssertThat(joyHud.Joystick.CurrentDirection).IsEqual(LogicalDirection.North);
            AssertThat(joyHud.RimGlowDirection).IsEqual(LogicalDirection.North);

            // 8. Release springs back to region's default center, clears rim glow and direction
            SceneRunnerInput.SendScreenTouch(host.Main, downPos + new Vector2(0f, -dragDist), pressed: false, index: 0);
            await host.AwaitUpdates(2);
            AssertThat(joyHud.Joystick.IsActive).IsFalse();
            AssertThat(joyHud.HasDirectionalRimGlow).IsFalse();
            AssertThat(joyHud.Joystick.CenterX).IsEqualApprox(region.DefaultCenter.X, 0.01f);
            AssertThat(joyHud.Joystick.CenterY).IsEqualApprox(region.DefaultCenter.Y, 0.01f);
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 25000)]
    public async Task Dynamic_outer_interact_icon_and_overhead_bubble_cover_talk_open_investigate_and_ignore_step_on_mode_4()
    {
        // Trigger 1: showDialog -> Talk (💬)
        // Trigger 3: addItem -> Open (📦)
        // Trigger 5: setState -> Investigate (🔍)
        const string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"addItem","itemId":101,"count":1,"next":"L0004","source":{"index":3,"opcode":31,"operands":[101,1,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"setState","eventObjectId":2,"state":1,"next":"L0006","source":{"index":5,"opcode":73,"operands":[2,1,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        // Part A: Searchable NPC (TriggerMode 1, showDialog -> Talk 💬) triggered by tapping outer bottom-right interact icon
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 1, TriggerEntry = 1, SpriteId = 10, SpriteFrames = 3 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-709-npc-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileOuterHud is { IsInteractActionVisible: true }, "npc outer interact icon visible");

                host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(120, 0, 2220, 1080));
                await host.AwaitUpdates(1);

                var outerHud = host.Main.MobileOuterHud!;
                var hud = host.Main.MobileExplorationHud!;
                AssertThat(outerHud.ActiveInteractKind).IsEqual(ExplorationInteractKind.Talk);
                AssertThat(hud.OverheadBubbleRect).IsNotNull();

                // Tap outer bottom-right 💬 icon -> opens NPC dialogue and hides interact icon + exploration HUD
                Vector2 btnCenter = outerHud.InteractActionRect.GetCenter();
                SceneRunnerInput.SendScreenTouch(host.Main, btnCenter, pressed: true, index: 0);
                await host.WaitFor(() => host.Main.Display is { IsActive: true }, "dialogue opened via outer interact icon");
                host.AssertHealthy();
                SceneRunnerInput.SendScreenTouch(host.Main, btnCenter, pressed: false, index: 0);
                await host.AwaitUpdates(2);
                AssertThat(outerHud.IsInteractActionVisible).IsFalse();
                AssertThat(outerHud.IsContextActionVisible).IsFalse();
                AssertThat(hud.Visible).IsFalse();
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }

        // Part B: Searchable Chest (TriggerMode 2, addItem -> Open 📦) triggered by tapping overhead bubble
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 2, TriggerEntry = 3, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-709-chest-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileOuterHud is { IsInteractActionVisible: true }, "chest outer interact icon visible");

                var outerHud = host.Main.MobileOuterHud!;
                var hud = host.Main.MobileExplorationHud!;
                AssertThat(outerHud.ActiveInteractKind).IsEqual(ExplorationInteractKind.Open);
                AssertThat(hud.OverheadBubbleRect).IsNotNull();
                int beforeCount = host.Main.WorldInventory!.GetAmount(101);

                // Tap overhead pixel bubble directly -> triggers addItem script
                Vector2 bubbleCenter = hud.OverheadBubbleRect!.Value.GetCenter();
                SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, bubbleCenter, pressed: true);
                await host.WaitFor(() => host.Main.WorldInventory!.GetAmount(101) == beforeCount + 1, "chest opened via overhead bubble");
                SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, bubbleCenter, pressed: false);
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }

        // Part C: Searchable Object (TriggerMode 3, setState -> Investigate 🔍)
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 3, TriggerEntry = 5, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 0, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-709-investigate-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileOuterHud is { IsInteractActionVisible: true }, "investigate outer interact icon visible");

                var outerHud = host.Main.MobileOuterHud!;
                AssertThat(outerHud.ActiveInteractKind).IsEqual(ExplorationInteractKind.Investigate);

                Vector2 btnCenter = outerHud.InteractActionRect.GetCenter();
                SceneRunnerInput.TapScreenTouch(host.Main, btnCenter, index: 0);
                await host.WaitFor(() => host.Main.Dynamic!.World.Objects.First(o => o.Id == 2).State == 1, "investigate script updated event state");
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }

        // Part D: Step-on auto-trigger (TriggerMode >= 4) NEVER shows dynamic interact icon
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 4, TriggerEntry = 3, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-709-stepon-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileOuterHud is { IsContextActionVisible: true }, "stepon scene ready");
                await host.AwaitUpdates(3);

                var outerHud = host.Main.MobileOuterHud!;
                var hud = host.Main.MobileExplorationHud!;
                AssertThat(outerHud.IsInteractActionVisible).IsFalse();
                AssertThat(outerHud.ActiveInteractKind).IsNull();
                AssertThat(hud.IsInteractPromptVisible).IsFalse();
                AssertThat(hud.OverheadBubbleRect).IsNull();
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Multitouch_joystick_plus_outer_menu_work_concurrently_and_canceled_or_settings_modal_leave_zero_stuck_keys()
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 512, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build();
        string root = $"user://mobile-709-multi-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileOuterHud is { IsContextActionVisible: true }, "mobile outer hud ready");

            host.Main.SetMobileViewportTestOverride(new Vector2I(2340, 1080), new Rect2I(120, 0, 2220, 1080));
            await host.AwaitUpdates(1);

            var outerHud = host.Main.MobileOuterHud!;
            var joyHud = host.Main.MobileOuterJoystickHud!;
            var joyDown = new Vector2(joyHud.Region.DefaultCenter.X, joyHud.Region.DefaultCenter.Y);
            float dragDist = joyHud.Region.OuterRadius * 0.9f;

            // Finger 0 holds outer joystick East
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown, pressed: true, index: 0);
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, joyDown + new Vector2(dragDist, 0f));
            await host.AwaitUpdates(2);
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsEqual(LogicalDirection.East);

            // Finger 1 receives Canceled while unrelated -> finger 0 joystick stays held!
            SceneRunnerInput.SendScreenTouch(host.Main, new Vector2(1200f, 540f), pressed: false, index: 1, canceled: true);
            await host.AwaitUpdates(1);
            AssertThat(joyHud.Joystick.IsActive).IsTrue();
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsEqual(LogicalDirection.East);

            // Opening settings modal while holding joystick releases all touch slots atomically (zero stuck keys)
            SceneRunnerInput.TapScreenTouch(host.Main, outerHud.SettingsGearRect.GetCenter(), index: 2);
            await host.WaitFor(() => host.Main.IsMobileSettingsOpen, "settings opened");
            AssertThat(joyHud.Joystick.IsActive).IsFalse();
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();
            AssertThat(outerHud.IsContextActionPressed).IsFalse();
            AssertThat(outerHud.IsInteractActionPressed).IsFalse();

            // Close settings -> re-hold joystick with finger 0 and tap outer 📜 menu with finger 1 concurrently
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 2, host.Main.MobileSettingsPanel!.CloseButtonRect.GetCenter(), pressed: true);
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 2, host.Main.MobileSettingsPanel!.CloseButtonRect.GetCenter(), pressed: false);
            await host.WaitFor(() => !host.Main.IsMobileSettingsOpen, "settings closed");

            SceneRunnerInput.SendScreenTouch(host.Main, joyDown, pressed: true, index: 0);
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, joyDown + new Vector2(dragDist, 0f));
            await host.AwaitUpdates(2);
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsEqual(LogicalDirection.East);

            Vector2 menuCenter = outerHud.ContextActionRect.GetCenter();
            SceneRunnerInput.SendScreenTouch(host.Main, menuCenter, pressed: true, index: 1);
            await host.WaitFor(() => host.Main.Menu!.Mode != ExplorationMenuMode.Closed, "concurrent right-hand outer scroll menu tap");
            AssertThat(joyHud.Visible).IsFalse();
            AssertThat(joyHud.Joystick.IsActive).IsFalse();
            AssertThat(outerHud.ActiveContextAction).IsEqual(MobileContextActionKind.Back);
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Settings_visibility_and_opacity_control_outer_right_icons_and_joystick_immediately()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://mobile-709-settings-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileOuterHud is { IsContextActionVisible: true }, "mobile outer hud ready");

            var outerHud = host.Main.MobileOuterHud!;
            var joyHud = host.Main.MobileOuterJoystickHud!;
            AssertThat(outerHud.AppliedOpacity).IsEqualApprox(0.80f, 0.01f);
            AssertThat(joyHud.AppliedOpacity).IsEqualApprox(0.80f, 0.01f);

            // Opacity 40% applies immediately to outer right icons & joystick
            host.Main.UpdateMobileSettings(host.Main.MobileSettings with { TouchHudOpacity = 40 });
            await host.AwaitUpdates(2);
            AssertThat(outerHud.AppliedOpacity).IsEqualApprox(0.40f, 0.01f);
            AssertThat(outerHud.IsContextActionVisible).IsTrue();
            AssertThat(joyHud.AppliedOpacity).IsEqualApprox(0.40f, 0.01f);
            AssertThat(joyHud.Visible).IsTrue();

            // Visibility Hidden hides context/interact icons & joystick while keeping ⚙ reachable
            host.Main.UpdateMobileSettings(host.Main.MobileSettings with { TouchHudVisibility = TouchHudVisibility.Hidden });
            await host.AwaitUpdates(2);
            AssertThat(outerHud.IsGearButtonVisible).IsTrue();
            AssertThat(outerHud.IsContextActionVisible).IsFalse();
            AssertThat(outerHud.ActiveContextAction).IsEqual(MobileContextActionKind.None);
            AssertThat(joyHud.Visible).IsFalse();
            AssertThat(joyHud.IsHudActive).IsFalse();

            SceneRunnerInput.TapScreenTouch(host.Main, outerHud.ContextActionRect.GetCenter(), index: 0);
            await host.AwaitUpdates(2);
            AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);

            // Visibility Auto restores outer icons & joystick immediately
            host.Main.UpdateMobileSettings(host.Main.MobileSettings with { TouchHudVisibility = TouchHudVisibility.Auto, TouchHudOpacity = 100 });
            await host.AwaitUpdates(2);
            AssertThat(outerHud.IsContextActionVisible).IsTrue();
            AssertThat(outerHud.ActiveContextAction).IsEqual(MobileContextActionKind.SystemMenu);
            AssertThat(outerHud.AppliedOpacity).IsEqualApprox(1.00f, 0.01f);
            AssertThat(joyHud.Visible).IsTrue();
            AssertThat(joyHud.AppliedOpacity).IsEqualApprox(1.00f, 0.01f);
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 10000)]
    public void Outer_icon_painter_enlarges_all_seven_glyphs_with_rim_margin_and_adaptive_stroke_scaling()
    {
        float[] slotDiameters = [36f, 80f, 136f, 220f];
        MobileOuterGlyphKind[] allKinds = Enum.GetValues<MobileOuterGlyphKind>();
        AssertThat(allKinds.Length).IsEqual(7);

        // Backdrop border scales strictly monotonically with physical slot size without a low pixel cap
        float prevBackdropStroke = 0f;
        foreach (float diameter in slotDiameters)
        {
            var slot = new Rect2(0f, 0f, diameter, diameter);
            MobileOuterButtonBackdropMetrics backdrop = PalMobileOuterIconPainter.ComputeBackdropMetrics(slot);
            AssertThat(backdrop.Radius).IsGreater(0f);
            AssertThat(backdrop.StrokeWidth).IsGreaterEqual(1.5f);
            AssertThat(backdrop.StrokeWidth).IsGreater(prevBackdropStroke);
            AssertThat(backdrop.InnerRimRadius).IsGreater(0f);
            prevBackdropStroke = backdrop.StrokeWidth;
        }

        // High-DPI 220px slot must have a substantial border stroke (> 6.5px), not a tiny 1080p-only hairline
        MobileOuterButtonBackdropMetrics highDpiBackdrop =
            PalMobileOuterIconPainter.ComputeBackdropMetrics(new Rect2(0f, 0f, 220f, 220f));
        AssertThat(highDpiBackdrop.StrokeWidth).IsGreater(6.5f);

        // All 7 procedural glyphs: enlarged visual proportion, safe inner-rim clearance, and smooth stroke scaling
        foreach (MobileOuterGlyphKind kind in allKinds)
        {
            float prevStroke = 0f;
            float prevRadial = 0f;
            foreach (float diameter in slotDiameters)
            {
                var slot = new Rect2(0f, 0f, diameter, diameter);
                MobileOuterButtonBackdropMetrics backdrop = PalMobileOuterIconPainter.ComputeBackdropMetrics(slot);
                MobileOuterGlyphMetrics glyph = PalMobileOuterIconPainter.ComputeGlyphMetrics(kind, slot);

                // Bold visual proportion: every glyph spans >= 75% of backdrop radius and >= 60% of circle diameter
                float radialRatio = glyph.MaxRadialExtent / backdrop.Radius;
                float spanRatio = MathF.Max(glyph.BoundsWidth, glyph.BoundsHeight) / (backdrop.Radius * 2f);
                AssertThat(radialRatio).IsGreaterEqual(0.75f);
                AssertThat(spanRatio).IsGreaterEqual(0.60f);

                // Clear margin from circular rim: never collides with or overflows inner border edge
                float rimMargin = backdrop.InnerRimRadius - glyph.MaxRadialExtent;
                AssertThat(rimMargin).IsGreaterEqual(MathF.Max(1.5f, backdrop.Radius * 0.10f));

                // Monotonic scaling across small -> medium -> 1080p -> 2K physical sizes
                AssertThat(glyph.MaxRadialExtent).IsGreater(prevRadial);
                AssertThat(glyph.PrimaryFeatureThickness).IsGreaterEqual(1.5f);
                AssertThat(glyph.PrimaryFeatureThickness).IsGreater(prevStroke);
                prevRadial = glyph.MaxRadialExtent;
                prevStroke = glyph.PrimaryFeatureThickness;
            }
        }
    }

    [TestCase(Timeout = 10000)]
    public void Outer_joystick_vector_strokes_and_ticks_scale_smoothly_without_low_pixel_caps()
    {
        // Small screen floor (28px minimum radius)
        MobileOuterJoystickVectorMetrics tiny = PalMobileOuterJoystickHud.ComputeVectorMetrics(28f);
        AssertThat(tiny.RingStrokeWidth).IsGreaterEqual(1.5f);
        AssertThat(tiny.TickHeight).IsGreaterEqual(4.0f);
        AssertThat(tiny.KnobStrokeWidth).IsGreaterEqual(1.25f);
        AssertThat(tiny.TickTipRadius).IsLess(tiny.OuterRadius - tiny.RingStrokeWidth * 0.5f);

        // Smooth monotonic scaling across 720p (48px), 1080p (96px), tablet (140px), and 2K high-DPI (220px)
        float[] radii = [48f, 96f, 140f, 220f];
        float prevRing = 0f;
        float prevTickH = 0f;
        float prevTickHalfBase = 0f;
        float prevGlowOuter = 0f;
        float prevGlowCore = 0f;
        float prevKnob = 0f;

        foreach (float radius in radii)
        {
            MobileOuterJoystickVectorMetrics m = PalMobileOuterJoystickHud.ComputeVectorMetrics(radius);
            AssertThat(m.RingStrokeWidth).IsGreater(prevRing);
            AssertThat(m.TickHeight).IsGreater(prevTickH);
            AssertThat(m.TickHalfBase).IsGreater(prevTickHalfBase);
            AssertThat(m.RimGlowOuterStrokeWidth).IsGreater(prevGlowOuter);
            AssertThat(m.RimGlowCoreStrokeWidth).IsGreater(prevGlowCore);
            AssertThat(m.KnobStrokeWidth).IsGreater(prevKnob);

            // Ticks remain strictly inside outer ring inner edge and outside the resting knob
            AssertThat(m.TickTipRadius).IsLess(m.OuterRadius - m.RingStrokeWidth * 0.5f);
            AssertThat(m.TickTipRadius - m.TickHeight).IsGreater(m.OuterRadius * 0.50f);

            prevRing = m.RingStrokeWidth;
            prevTickH = m.TickHeight;
            prevTickHalfBase = m.TickHalfBase;
            prevGlowOuter = m.RimGlowOuterStrokeWidth;
            prevGlowCore = m.RimGlowCoreStrokeWidth;
            prevKnob = m.KnobStrokeWidth;
        }

        // High-DPI 2K joystick (220px radius) must break past old 3.5px / 10px / 3.0px ceilings
        MobileOuterJoystickVectorMetrics highDpi = PalMobileOuterJoystickHud.ComputeVectorMetrics(220f);
        AssertThat(highDpi.RingStrokeWidth).IsGreater(6.5f);
        AssertThat(highDpi.TickHeight).IsGreater(18f);
        AssertThat(highDpi.RimGlowOuterStrokeWidth).IsGreater(25f);
        AssertThat(highDpi.RimGlowCoreStrokeWidth).IsGreater(12f);
        AssertThat(highDpi.KnobStrokeWidth).IsGreater(5.5f);
    }

    [TestCase(Timeout = 20000)]
    public async Task Outer_hud_and_joystick_render_all_procedural_glyphs_cleanly_across_small_1080p_and_2k_sizes()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://mobile-721-vector-smoke-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileOuterHud is { IsContextActionVisible: true }, "mobile outer hud ready");

            var outerHud = host.Main.MobileOuterHud!;
            var joyHud = host.Main.MobileOuterJoystickHud!;

            // Exercise live _Draw() across small (800x480), 1080p (2340x1080), and 2K (3200x1440) physical screens
            (Vector2I size, Rect2I safe)[] viewports =
            [
                (new Vector2I(800, 480), new Rect2I(0, 0, 800, 480)),
                (new Vector2I(2340, 1080), new Rect2I(120, 0, 2220, 1040)),
                (new Vector2I(3200, 1440), new Rect2I(160, 0, 3040, 1380)),
            ];

            foreach ((Vector2I size, Rect2I safe) in viewports)
            {
                host.Main.SetMobileViewportTestOverride(size, safe);
                await host.AwaitUpdates(2);

                // Drag joystick to trigger locked-direction rim glow + active ticks + active knob stroke redraw
                var down = new Vector2(joyHud.Region.DefaultCenter.X, joyHud.Region.DefaultCenter.Y);
                float dragDist = joyHud.Region.OuterRadius * 0.85f;
                SceneRunnerInput.SendScreenTouch(host.Main, down, pressed: true, index: 0);
                SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, down + new Vector2(dragDist, 0f));
                await host.AwaitUpdates(2);
                AssertThat(joyHud.HasDirectionalRimGlow).IsTrue();

                SceneRunnerInput.SendScreenTouch(host.Main, down + new Vector2(dragDist, 0f), pressed: false, index: 0);
                await host.AwaitUpdates(1);
                host.AssertHealthy();
            }

            // Directly exercise all 7 procedural vector draw routines across small (36px) and high-DPI (220px) slots
            int drawPassCount = 0;
            var drawProbe = new Node2D { Name = "Mobile721VectorDrawProbe" };
            drawProbe.Draw += () =>
            {
                drawPassCount++;
                foreach (float slotSize in new[] { 36f, 220f })
                {
                    var slot = new Rect2(16f, 16f, slotSize, slotSize);
                    PalMobileOuterIconPainter.DrawCircularButtonBackdrop(drawProbe, slot, pressed: false, enabled: true);
                    PalMobileOuterIconPainter.DrawCircularButtonBackdrop(drawProbe, slot, pressed: true, enabled: true);
                    PalMobileOuterIconPainter.DrawCircularButtonBackdrop(drawProbe, slot, pressed: false, enabled: false);
                    PalMobileOuterIconPainter.DrawGearIcon(drawProbe, slot, pressed: false, enabled: true);
                    PalMobileOuterIconPainter.DrawScrollBagIcon(drawProbe, slot, pressed: false, enabled: true);
                    PalMobileOuterIconPainter.DrawBackArrowIcon(drawProbe, slot, pressed: true, enabled: true);
                    PalMobileOuterIconPainter.DrawSkipIcon(drawProbe, slot, pressed: false, enabled: true);
                    PalMobileOuterIconPainter.DrawInteractIcon(drawProbe, slot, ExplorationInteractKind.Talk, pressed: false, enabled: true);
                    PalMobileOuterIconPainter.DrawInteractIcon(drawProbe, slot, ExplorationInteractKind.Open, pressed: true, enabled: true);
                    PalMobileOuterIconPainter.DrawInteractIcon(drawProbe, slot, ExplorationInteractKind.Investigate, pressed: false, enabled: false);
                }
            };
            host.Main.AddChild(drawProbe);
            try
            {
                drawProbe.QueueRedraw();
                await host.AwaitUpdates(2);
                AssertThat(drawPassCount).IsGreaterEqual(1);
                host.AssertHealthy();
            }
            finally
            {
                drawProbe.QueueFree();
            }

            // Zero-size slots remain safe no-ops for both backdrop and glyph metrics
            var emptySlot = new Rect2(0f, 0f, 0f, 0f);
            AssertThat(PalMobileOuterIconPainter.ComputeBackdropMetrics(emptySlot)).IsEqual(default(MobileOuterButtonBackdropMetrics));
            AssertThat(PalMobileOuterIconPainter.ComputeGlyphMetrics(MobileOuterGlyphKind.Gear, emptySlot))
                .IsEqual(default(MobileOuterGlyphMetrics));
            AssertThat(outerHud.IsGearButtonVisible).IsTrue();
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    private static void CleanupUserDirectory(string userDir)
    {
        string globalPath = ProjectSettings.GlobalizePath(userDir);
        if (Directory.Exists(globalPath))
            Directory.Delete(globalPath, recursive: true);
    }
}
