using System;
using System.IO;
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
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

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
            AssertThat(host.Main.MobileOuterJoystickHud).IsNull();
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Android_exploration_hud_renders_bitmap_text_reserves_gear_corner_and_ignores_emulated_mouse()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://mobile-664-basic-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "mobile hud ready");

            var hud = host.Main.MobileExplorationHud!;
            AssertThat(hud.Visible).IsTrue();
            AssertThat(hud.ZIndex).IsEqual(PalMobileExplorationHud.HudZIndex);
            // Bitmap font glyphs rendered (strict ADR-0015, zero system font)
            AssertThat(hud.TextBuffer.DrawnGlyphCount).IsGreaterEqual(2);
            // Menu button leaves rightmost x=303..318 clear for #668 settings gear
            AssertThat(hud.MenuButtonRect.End.X).IsLessEqual(302f);
            // Bottom-right interact prompt is completely empty during normal walking
            AssertThat(hud.IsInteractPromptVisible).IsFalse();
            AssertThat(hud.ActiveInteractLabel).IsNull();
            AssertThat(hud.OverheadBubbleRect).IsNull();

            // Emulated mouse click on "菜单" button MUST be ignored (prevents double trigger)
            Vector2 menuCenter = hud.MenuButtonRect.GetCenter();
            SceneRunnerInput.SendEmulatedMouseButton(host.Main.GetViewport(), menuCenter, pressed: true);
            SceneRunnerInput.SendEmulatedMouseButton(host.Main.GetViewport(), menuCenter, pressed: false);
            await host.AwaitUpdates(3);
            AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);

            // Real native screen touch on "菜单" button opens exploration menu
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, menuCenter, pressed: true);
            await host.WaitFor(() => host.Main.Menu!.Mode != ExplorationMenuMode.Closed, "touch opens menu");
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, menuCenter, pressed: false);
            await host.AwaitUpdates(2);
            // Entering menu automatically hides exploration HUD
            AssertThat(hud.Visible).IsFalse();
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
            var downPos = new Vector2(region.DefaultCenter.X, region.DefaultCenter.Y - 18f);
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

            // 3. Drag East beyond deadzone first (moves off left map range boundary x=blockX) -> locks East, lights East rim glow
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

    [TestCase(Timeout = 20000)]
    public async Task Dynamic_semantic_interact_button_and_overhead_bubble_cover_modes_1_to_3_and_ignore_step_on_mode_4()
    {
        // Trigger 1: showDialog -> "对话" (Talk)
        // Trigger 3: addItem -> "开启" (Open)
        // Trigger 5: setState -> "调查" (Investigate)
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

        // Part A: Searchable NPC (TriggerMode 1, showDialog -> "对话"), triggered by tapping bottom-right button
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 1, TriggerEntry = 1, SpriteId = 10, SpriteFrames = 3 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-664-npc-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileExplorationHud is { IsInteractPromptVisible: true }, "npc prompt visible");

                var hud = host.Main.MobileExplorationHud!;
                AssertThat(hud.ActiveInteractLabel).IsEqual("对话");
                AssertThat(hud.OverheadBubbleRect).IsNotNull();

                // Tap bottom-right semantic button -> triggers NPC dialogue and hides exploration HUD
                Vector2 btnCenter = hud.InteractButtonRect.GetCenter();
                SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, btnCenter, pressed: true);
                await host.WaitFor(() => host.Main.Display is { IsActive: true }, "dialogue opened via interact button");
                host.AssertHealthy();
                SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, btnCenter, pressed: false);
                await host.AwaitUpdates(2);
                AssertThat(hud.Visible).IsFalse();
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }

        // Part B: Searchable Chest (TriggerMode 2, addItem -> "开启"), triggered by tapping overhead bubble
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 2, TriggerMode = 2, TriggerEntry = 3, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-664-chest-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileExplorationHud is { IsInteractPromptVisible: true }, "chest prompt visible");

                var hud = host.Main.MobileExplorationHud!;
                AssertThat(hud.ActiveInteractLabel).IsEqual("开启");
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

        // Part C: Step-on auto-trigger (TriggerMode >= 4) NEVER shows dynamic interact button
        using (var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 4, TriggerEntry = 3, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build())
        {
            string root = $"user://mobile-664-stepon-{fixture.Guid}";
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
            try
            {
                var config = fixture.CreateConfiguration(
                    saveDirectory: $"{root}/saves",
                    settingsPath: $"{root}/settings.json",
                    platformOverride: RuntimePlatform.Android);

                using var host = new WorldBoundaryHost(config);
                await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "stepon scene ready");
                await host.AwaitUpdates(3);

                var hud = host.Main.MobileExplorationHud!;
                AssertThat(hud.IsInteractPromptVisible).IsFalse();
                AssertThat(hud.ActiveInteractLabel).IsNull();
                AssertThat(hud.OverheadBubbleRect).IsNull();
            }
            finally
            {
                CleanupUserDirectory(root);
            }
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Multitouch_joystick_plus_menu_work_concurrently_and_canceled_only_releases_one_finger()
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 480, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 512, Y = 480, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 })
            .Build();
        string root = $"user://mobile-664-multi-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "mobile hud ready");

            var hud = host.Main.MobileExplorationHud!;
            var joyHud = host.Main.MobileOuterJoystickHud!;
            var joyDown = new Vector2(joyHud.Region.DefaultCenter.X, joyHud.Region.DefaultCenter.Y);
            float dragDist = joyHud.Region.OuterRadius * 0.9f;

            // Finger 0 holds outer joystick East
            SceneRunnerInput.SendScreenTouch(host.Main, joyDown, pressed: true, index: 0);
            SceneRunnerInput.SendScreenDrag(host.Main, fingerIndex: 0, joyDown + new Vector2(dragDist, 0f));
            await host.AwaitUpdates(2);
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsEqual(LogicalDirection.East);

            // Finger 1 receives Canceled while unrelated -> finger 0 joystick stays held!
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 1, new Vector2(200f, 100f), pressed: false, canceled: true);
            await host.AwaitUpdates(1);
            AssertThat(joyHud.Joystick.IsActive).IsTrue();
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsEqual(LogicalDirection.East);

            // While finger 0 still holds joystick, finger 1 taps "菜单" -> opens menu cleanly and releases HUD slots
            Vector2 menuCenter = hud.MenuButtonRect.GetCenter();
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 1, menuCenter, pressed: true);
            await host.WaitFor(() => host.Main.Menu!.Mode != ExplorationMenuMode.Closed, "concurrent right-hand menu tap");
            AssertThat(hud.Visible).IsFalse();
            AssertThat(joyHud.Visible).IsFalse();
            AssertThat(joyHud.Joystick.IsActive).IsFalse();
        }
        finally
        {
            CleanupUserDirectory(root);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task Settings_visibility_and_opacity_control_exploration_hud_immediately()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = $"user://mobile-664-settings-{fixture.Guid}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var config = fixture.CreateConfiguration(
                saveDirectory: $"{root}/saves",
                settingsPath: $"{root}/settings.json",
                platformOverride: RuntimePlatform.Android);

            using var host = new WorldBoundaryHost(config);
            await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "mobile hud ready");

            var hud = host.Main.MobileExplorationHud!;
            var joyHud = host.Main.MobileOuterJoystickHud!;
            AssertThat(hud.AppliedOpacity).IsEqualApprox(0.80f, 0.01f);
            AssertThat(joyHud.AppliedOpacity).IsEqualApprox(0.80f, 0.01f);

            // Opacity 40% applies immediately
            host.Main.UpdateMobileSettings(host.Main.MobileSettings with { TouchHudOpacity = 40 });
            await host.AwaitUpdates(2);
            AssertThat(hud.AppliedOpacity).IsEqualApprox(0.40f, 0.01f);
            AssertThat(hud.Visible).IsTrue();
            AssertThat(joyHud.AppliedOpacity).IsEqualApprox(0.40f, 0.01f);
            AssertThat(joyHud.Visible).IsTrue();

            // Visibility Hidden hides HUD and ignores touch
            host.Main.UpdateMobileSettings(host.Main.MobileSettings with { TouchHudVisibility = TouchHudVisibility.Hidden });
            await host.AwaitUpdates(2);
            AssertThat(hud.Visible).IsFalse();
            AssertThat(hud.IsHudActive).IsFalse();
            AssertThat(joyHud.Visible).IsFalse();
            AssertThat(joyHud.IsHudActive).IsFalse();

            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, hud.MenuButtonRect.GetCenter(), pressed: true);
            SceneRunnerInput.SendCanvasTouch(host.Main, fingerIndex: 0, hud.MenuButtonRect.GetCenter(), pressed: false);
            await host.AwaitUpdates(2);
            AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);

            // Visibility Auto restores HUD immediately
            host.Main.UpdateMobileSettings(host.Main.MobileSettings with { TouchHudVisibility = TouchHudVisibility.Auto, TouchHudOpacity = 100 });
            await host.AwaitUpdates(2);
            AssertThat(hud.Visible).IsTrue();
            AssertThat(hud.AppliedOpacity).IsEqualApprox(1.00f, 0.01f);
            AssertThat(joyHud.Visible).IsTrue();
            AssertThat(joyHud.AppliedOpacity).IsEqualApprox(1.00f, 0.01f);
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
