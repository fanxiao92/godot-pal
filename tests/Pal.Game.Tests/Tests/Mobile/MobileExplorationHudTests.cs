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
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, menuCenter, pressed: true);
            await host.WaitFor(() => host.Main.Menu!.Mode != ExplorationMenuMode.Closed, "touch opens menu");
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, menuCenter, pressed: false);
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
            await host.WaitFor(() => host.Main.MobileExplorationHud is { IsHudActive: true }, "mobile hud ready");

            var hud = host.Main.MobileExplorationHud!;
            var startPos = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);

            // 1. Touch-down in bottom-left 110x95 zone relocates joystick center
            var downPos = new Vector2(68f, 152f);
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, downPos, pressed: true);
            await host.AwaitUpdates(1);
            AssertThat(hud.Joystick.IsActive).IsTrue();
            AssertThat(hud.Joystick.CenterX).IsEqualApprox(68f, 0.01f);
            AssertThat(hud.Joystick.CenterY).IsEqualApprox(152f, 0.01f);

            // 2. Drag within 6px deadzone produces no direction and no movement
            SceneRunnerInput.SendDrag(host.Main.GetViewport(), fingerIndex: 0, downPos + new Vector2(4f, 0f));
            await host.AwaitUpdates(3);
            AssertThat(hud.Joystick.CurrentDirection).IsNull();
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();
            AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y)).IsEqual(startPos);

            // 3. Drag right beyond deadzone -> East movement
            SceneRunnerInput.SendDrag(host.Main.GetViewport(), fingerIndex: 0, downPos + new Vector2(20f, 0f));
            await host.WaitFor(
                () => host.Main.Exploration!.Leader.X > startPos.X && host.Main.Exploration!.Leader.Y > startPos.Y,
                "leader walks East (SE isometric)");
            AssertThat(hud.Joystick.CurrentDirection).IsEqual(LogicalDirection.East);

            // 4. Seamless slide to North without lifting finger
            var afterEast = (host.Main.Exploration!.Leader.X, host.Main.Exploration!.Leader.Y);
            SceneRunnerInput.SendDrag(host.Main.GetViewport(), fingerIndex: 0, downPos + new Vector2(0f, -20f));
            await host.WaitFor(
                () => host.Main.Exploration!.Leader.X > afterEast.X && host.Main.Exploration!.Leader.Y < afterEast.Y,
                "leader switches smoothly to North (NE isometric)");
            AssertThat(hud.Joystick.CurrentDirection).IsEqual(LogicalDirection.North);

            // 5. Release springs back to default center and clears direction
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, downPos + new Vector2(0f, -20f), pressed: false);
            await host.AwaitUpdates(2);
            AssertThat(hud.Joystick.IsActive).IsFalse();
            AssertThat(hud.Joystick.CenterX).IsEqualApprox(TouchJoystickController.DefaultCenterX, 0.01f);
            AssertThat(hud.Joystick.CenterY).IsEqualApprox(TouchJoystickController.DefaultCenterY, 0.01f);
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
                SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, btnCenter, pressed: true);
                await host.WaitFor(() => host.Main.Display is { IsActive: true }, "dialogue opened via interact button");
                host.AssertHealthy();
                SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, btnCenter, pressed: false);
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
                SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, bubbleCenter, pressed: true);
                await host.WaitFor(() => host.Main.WorldInventory!.GetAmount(101) == beforeCount + 1, "chest opened via overhead bubble");
                SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, bubbleCenter, pressed: false);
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
            var joyDown = new Vector2(50f, 155f);

            // Finger 0 holds joystick East
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, joyDown, pressed: true);
            SceneRunnerInput.SendDrag(host.Main.GetViewport(), fingerIndex: 0, joyDown + new Vector2(20f, 0f));
            await host.AwaitUpdates(2);
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsEqual(LogicalDirection.East);

            // Finger 1 receives Canceled while unrelated -> finger 0 joystick stays held!
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 1, new Vector2(200f, 100f), pressed: false, canceled: true);
            await host.AwaitUpdates(1);
            AssertThat(hud.Joystick.IsActive).IsTrue();
            AssertThat(host.Main.LogicalInput.CurrentDirection).IsEqual(LogicalDirection.East);

            // While finger 0 still holds joystick, finger 1 taps "菜单" -> opens menu cleanly and releases HUD slots
            Vector2 menuCenter = hud.MenuButtonRect.GetCenter();
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 1, menuCenter, pressed: true);
            await host.WaitFor(() => host.Main.Menu!.Mode != ExplorationMenuMode.Closed, "concurrent right-hand menu tap");
            AssertThat(hud.Visible).IsFalse();
            AssertThat(hud.Joystick.IsActive).IsFalse();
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
            AssertThat(hud.AppliedOpacity).IsEqualApprox(0.80f, 0.01f);

            // Opacity 40% applies immediately
            host.Main.UpdateMobileSettings(host.Main.MobileSettings with { TouchHudOpacity = 40 });
            await host.AwaitUpdates(2);
            AssertThat(hud.AppliedOpacity).IsEqualApprox(0.40f, 0.01f);
            AssertThat(hud.Visible).IsTrue();

            // Visibility Hidden hides HUD and ignores touch
            host.Main.UpdateMobileSettings(host.Main.MobileSettings with { TouchHudVisibility = TouchHudVisibility.Hidden });
            await host.AwaitUpdates(2);
            AssertThat(hud.Visible).IsFalse();
            AssertThat(hud.IsHudActive).IsFalse();

            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, hud.MenuButtonRect.GetCenter(), pressed: true);
            SceneRunnerInput.SendTouch(host.Main.GetViewport(), fingerIndex: 0, hud.MenuButtonRect.GetCenter(), pressed: false);
            await host.AwaitUpdates(2);
            AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);

            // Visibility Auto restores HUD immediately
            host.Main.UpdateMobileSettings(host.Main.MobileSettings with { TouchHudVisibility = TouchHudVisibility.Auto, TouchHudOpacity = 100 });
            await host.AwaitUpdates(2);
            AssertThat(hud.Visible).IsTrue();
            AssertThat(hud.AppliedOpacity).IsEqualApprox(1.00f, 0.01f);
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
