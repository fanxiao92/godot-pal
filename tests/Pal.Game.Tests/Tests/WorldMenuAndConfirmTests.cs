using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Game.Rendering;
using Pal.Game.Resources;
using Pal.Game.UI;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M10-A5 (#333) formal world + campaign-data + dialogue integration tests
/// integration tests verifying:
/// - Visible PalMenuView opening, navigating Status / Equipment / Items / Magic / System, and closing
/// - Main-quest item use (0x0084 placeUsedItem), consumable item use, equipment equip/swap, and exploration magic cast
/// - Visible 0x000A confirm dialog (PalConfirmDialogView) Yes/No toggle, confirm Yes/No, and Escape cancel.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("MultiScene")]
public class WorldMenuAndConfirmTests
{
    [TestCase(Timeout = 60000)]
    public async Task World_menu_view_opens_renders_full_pages_and_closes_cleanly()
    {
        using var fixture = new SyntheticMenuConfirmFixture(obj1Trigger: 0, commandsJson: BuildMenuAndConfirmCommandsJson(), role0InitialHp: 60);
        string saveRoot = "user://m10-a5-menu-nav-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            host.AssertHealthy();
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            AssertThat(host.Main.MenuView).IsNull();

            // A six-digit balance must be visible before entering a submenu.
            host.Main.WorldCash!.Credit(654321);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu is { Mode: ExplorationMenuMode.MainMenu });
            AssertThat(host.Main.MenuView).IsNotNull();
            AssertThat(host.Main.MenuView!.Visible).IsTrue();
            AssertThat(host.Main.MenuView.RenderedNumberDigitCount).IsEqual(6);
            AssertThat(host.Main.MenuView.ActiveBoxPlans.Any(plan => plan.BodyRect.Position == Vector2I.Zero)).IsTrue();
            AssertThat(host.Main.MenuView.TextBuffer.GetPixel(10, 10)).IsEqual(((byte)0, (byte)255));
            AssertThat(host.Main.Menu!.Entries.Select(e => e.Page).ToArray()).ContainsExactly(
                ExplorationMenuPage.Status,
                ExplorationMenuPage.Equipment,
                ExplorationMenuPage.Items,
                ExplorationMenuPage.Magic,
                ExplorationMenuPage.System);
            AssertThat(host.Main.Menu.EntryLabel(0)).IsEqual("状态");
            AssertThat(host.Main.Menu.EntryLabel(1)).IsEqual("装备");
            AssertThat(host.Main.Menu.EntryLabel(2)).IsEqual("物品");
            AssertThat(host.Main.Menu.EntryLabel(3)).IsEqual("仙术");
            AssertThat(host.Main.Menu.EntryLabel(4)).IsEqual("系统");

            // Open Status page -> verify localized role name and real LevelUpExp table
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Status);
            var status = host.Main.Menu!.StatusView();
            AssertThat(status.Name).IsEqual("李逍遥");
            AssertThat(status.NextLevelExperience).IsEqual(250);
            AssertThat(host.Main.MenuView!.Visible).IsTrue();
            // Role zero has no RGM at index zero. Its PLAYERROLES avatar points at 73.
            host.AssertHealthy();
            AssertThat(host.Main.RoleLiveState!.Roles[status.RoleId].Avatar).IsEqual(73);
            AssertThat(host.Main.MenuView.RenderedNumberDigitCount).IsGreater(0);
            AssertThat(host.Main.MenuView.RenderedPortraitCount).IsEqual(1);
            AssertThat(host.Main.MenuView.RenderedPortraitId).IsEqual(73);
            AssertThat(status.Poisons.Single().Name).IsEqual("毒");
            // PAL_PlayerStatus uses the poison object's color plus ten, not the menu text index.
            AssertThat(host.Main.MenuView.TextBuffer.GetPixel(185, 58).Index).IsEqual((byte)0x2A);

            // Close Status -> closes entire menu and frees MenuView
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Closed);
            AssertThat(host.Main.MenuView).IsNull();
            host.AssertHealthy();
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_menu_item_0x0084_equipment_swap_and_exploration_magic_cast_execute_on_world_loop()
    {
        using var fixture = new SyntheticMenuConfirmFixture(obj1Trigger: 0, commandsJson: BuildMenuAndConfirmCommandsJson(), role0InitialHp: 60);
        string saveRoot = "user://m10-a5-menu-ops-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            host.AssertHealthy();
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });

            var world = host.Main.Dynamic!.World;
            var roles = world.RoleLiveState!;
            AssertThat(roles.Roles[0].Hp).IsEqual(60);

            // 1) Equipment: open menu -> Down to Equipment (idx 1) -> Enter -> Enter (sword 160) -> Enter (role 0)
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu);
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.Menu!.SelectedEntry == 1);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.EquipItems);
            AssertThat(host.Main.Menu!.EquipItemsView().Select(r => r.ObjectId).ToArray()).ContainsExactly(150, 160);
            host.Tap(Key.Right); // skip the unwearable key item
            await host.Wait(() => host.Main.Menu!.SelectedEquipItem == 1);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.EquipRoles);
            host.Tap(Key.Enter);
            await host.Wait(() => roles.Roles[0].Equipment[3] == 160);

            // Verify displaced starter sword 161 returned to inventory and Attack bonus (+25) reflected on Status
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.EquipItems);
            AssertThat(host.Main.Menu!.EquipItemsView().Select(r => r.ObjectId).ToArray()).Contains(161);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu);
            host.Tap(Key.Up);
            await host.Wait(() => host.Main.Menu!.SelectedEntry == 0);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Status);
            AssertThat(host.Main.Menu!.StatusView().Attack).IsEqual(115); // base 90 + sword 25
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Closed);

            // 2) Main-quest key item 150 (applyToAll): runs 0x0084 placeUsedItem on event object 2 -> state = 3!
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu);
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.Menu!.SelectedEntry == 1);
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.Menu!.SelectedEntry == 2); // Items
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Items);
            AssertThat(host.Main.Menu!.ItemsView().Select(r => r.ObjectId).ToArray()).Contains(150);

            // The remembered inventory cursor now points at the displaced sword.
            AssertThat(host.Main.Menu.SelectedEquipItem).IsEqual(1);
            host.Tap(Key.Left);
            await host.Wait(() => host.Main.Menu.SelectedEquipItem == 0);
            // Confirm key item 150 -> runs 0x0084 script -> applyToAll closes menu cleanly
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Closed
                && world.AllObjects.Single(o => o.Id == 2).State == 3);
            AssertThat(host.Main.MenuView).IsNull();

            // 3) Exploration magic 170 (costMp 8, usable outside battle): heals +20 HP (60 -> 80), sets obj 2 state = 6, deducts 8 MP (50 -> 42)
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu);
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.Menu!.SelectedEntry == 3); // Magic
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MagicList);
            AssertThat(host.Main.Menu!.MagicListView().Select(r => r.ObjectId).ToArray()).Contains(170);

            // Confirm magic 170 -> MagicTargets -> Confirm role 0 -> executes onUse & onSuccess -> deducts MP
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MagicTargets);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MagicTargets
                && roles.Roles[0].Hp == 80
                && roles.Roles[0].Mp == 42
                && world.AllObjects.Single(o => o.Id == 2).State == 6);

            // Exit magic menu back to clean exploration
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MagicList);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Closed);
            AssertThat(host.Main.MenuView).IsNull();
            host.AssertHealthy();
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_confirm_dialog_0x000A_renders_toggles_and_takes_yes_no_and_cancel_branches()
    {
        // Obj 1 trigger starts at L0012 (0x000A confirmNoJump -> L0015):
        //   Yes branch: L0013 setState obj=2 state=7 -> end
        //   No  branch: L0015 setState obj=2 state=9 -> end
        using var fixture = new SyntheticMenuConfirmFixture(obj1Trigger: 12, commandsJson: BuildMenuAndConfirmCommandsJson());
        string saveRoot = "user://m10-a5-confirm-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            host.AssertHealthy();
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            var world = host.Main.Dynamic!.World;

            // A new request defaults to No. Only an explicit selection should take the Yes branch.
            AssertThat(host.Main.WorldConfirmDialogActive).IsFalse();
            AssertThat(host.Main.WorldConfirmDialogView!.IsShown).IsFalse();

            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldConfirmDialogActive);
            var view = host.Main.WorldConfirmDialogView!;
            AssertThat(view.IsShown).IsTrue();
            AssertThat(view.NoLabel).IsEqual("否");
            AssertThat(view.YesLabel).IsEqual("是");
            AssertThat(view.SelectionIsYes).IsFalse();
            AssertThat(host.Main.WorldConfirmSelectionIsYes).IsFalse();

            host.Tap(Key.Right);
            await host.Wait(() => host.Main.WorldConfirmSelectionIsYes && view.SelectionIsYes);
            host.Tap(Key.Left);
            await host.Wait(() => !host.Main.WorldConfirmSelectionIsYes && !view.SelectionIsYes);
            host.Tap(Key.Right);
            await host.Wait(() => host.Main.WorldConfirmSelectionIsYes && view.SelectionIsYes);
            host.Tap(Key.Enter);
            await host.Wait(() => !host.Main.WorldConfirmDialogActive
                && !view.IsShown
                && world.AllObjects.Single(o => o.Id == 2).State == 7
                && host.Main.Dynamic.Phase == DynamicEventPhase.Exploring);

            // Reopening must not retain Yes. Enter alone takes the No branch (state = 9).
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldConfirmDialogActive && view.IsShown);
            AssertThat(view.SelectionIsYes).IsFalse();
            AssertThat(host.Main.WorldConfirmSelectionIsYes).IsFalse();
            host.Tap(Key.Enter);
            await host.Wait(() => !host.Main.WorldConfirmDialogActive
                && !view.IsShown
                && world.AllObjects.Single(o => o.Id == 2).State == 9
                && host.Main.Dynamic.Phase == DynamicEventPhase.Exploring);

            // Reset obj 2 state to 7 via Yes, then verify Escape cancels to No branch (state = 9)
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldConfirmDialogActive && view.IsShown);
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.WorldConfirmSelectionIsYes && view.SelectionIsYes);
            host.Tap(Key.Enter);
            await host.Wait(() => world.AllObjects.Single(o => o.Id == 2).State == 7
                && host.Main.Dynamic.Phase == DynamicEventPhase.Exploring);

            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldConfirmDialogActive && view.IsShown);
            host.Tap(Key.Right);
            await host.Wait(() => host.Main.WorldConfirmSelectionIsYes && view.SelectionIsYes);
            host.Tap(Key.Escape);
            await host.Wait(() => !host.Main.WorldConfirmDialogActive
                && !view.IsShown
                && world.AllObjects.Single(o => o.Id == 2).State == 9
                && host.Main.Dynamic.Phase == DynamicEventPhase.Exploring);
            host.AssertHealthy();
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_menu_same_frame_duplicate_cancel_and_multi_key_chords_do_not_crash_and_match_sdlpal_priority()
    {
        using var fixture = new SyntheticMenuConfirmFixture(obj1Trigger: 12, commandsJson: BuildMenuAndConfirmCommandsJson());
        string saveRoot = "user://m10-menu-same-frame-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            host.AssertHealthy();
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });

            // 1) Open menu, then inject two Escape presses in the exact same frame before _Process runs.
            // Previously this threw InvalidOperationException("The menu is closed.") on the second key.
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu);
            host.Tap(Key.Escape);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Closed);
            AssertThat(host.Main.MenuView).IsNull();
            host.AssertHealthy();

            // 2) Open menu, then inject Escape + Enter in the same frame: SDLPAL PAL_ReadMenu gives
            // kKeyMenu (Cancel) priority over kKeySearch (Confirm), closing the menu cleanly without error.
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu);
            host.Tap(Key.Enter);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Closed);
            AssertThat(host.Main.MenuView).IsNull();
            host.AssertHealthy();

            // 3) Open menu, then inject Down + Escape in the same frame: SDLPAL PAL_ReadMenu gives
            // Down priority over Cancel, advancing selection once while keeping the menu open.
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu);
            int before = host.Main.Menu!.SelectedEntry;
            host.Tap(Key.Escape);
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.Menu!.SelectedEntry == (before + 1) % host.Main.Menu.Entries.Count);
            AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.MainMenu);
            host.AssertHealthy();

            // Close cleanly.
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Closed);
            host.AssertHealthy();
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_inventory_grid_accepts_page_home_end_and_keypad_navigation()
    {
        using var fixture = new SyntheticMenuConfirmFixture(0, BuildMenuAndConfirmCommandsJson(), longGrid: true);
        using var host = fixture.CreateHost();
        await OpenLongInventory(host, ExplorationMenuPage.Items);
        var menu = host.Main.Menu!;
        AssertThat(menu.ItemsView().Count).IsEqual(24);
        await Move(Key.Kp2, 3);
        await Move(Key.Kp6, 4);
        await Move(Key.Kp8, 1);
        await Move(Key.Kp4, 0);
        await Move(Key.Pagedown, 21);
        await Move(Key.End, 23);
        await Move(Key.Pageup, 2);
        await Move(Key.Home, 0);
        await Move(Key.Kp3, 21);
        await Move(Key.Kp9, 0);
        await Move(Key.Kp1, 23);
        await Move(Key.Kp7, 0);
        host.AssertHealthy();

        async Task Move(Key key, int expected)
        {
            host.Tap(key);
            await host.AwaitUpdates(1);
            AssertThat(menu.SelectedEquipItem).IsEqual(expected);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_grid_repeats_held_direction_without_OS_echo_and_stops_on_release()
    {
        using var fixture = new SyntheticMenuConfirmFixture(0, BuildMenuAndConfirmCommandsJson(), longGrid: true);
        using var host = fixture.CreateHost();
        await OpenLongInventory(host, ExplorationMenuPage.Equipment);
        var menu = host.Main.Menu!;
        AssertThat(menu.SelectedEquipItem).IsEqual(0);
        ulong lastUpdate = 0;
        int? firstRepeat = null, released = null;
        bool movedAfterRelease = false;
        void Sample()
        {
            lastUpdate = Time.GetTicksMsec();
            if (released is int stopped) movedAfterRelease |= menu.SelectedEquipItem != stopped;
            else if (menu.SelectedEquipItem != 1) firstRepeat ??= menu.SelectedEquipItem;
        }
        host.Main.UpdateCompleted += Sample;
        try
        {
            host.Hold(Key.Right);
            try
            {
                await host.AwaitUpdates(1);
                AssertThat(menu.SelectedEquipItem).IsEqual(1);
                // The first repeat is not the end of the hold: subsequent repeats can still land.
                ulong until = Time.GetTicksMsec() + 350;
                await host.Wait(() => lastUpdate >= until, maxFrames: 10000);
            }
            finally { host.Release(Key.Right); }
            released = menu.SelectedEquipItem;
            ulong stoppedUntil = Time.GetTicksMsec() + 250;
            AssertThat(firstRepeat ?? -1).IsEqual(2);
            AssertThat(released.Value).IsGreater(1);
            await host.Wait(() => lastUpdate >= stoppedUntil, maxFrames: 10000);
            AssertThat(movedAfterRelease).IsFalse();
            AssertThat(menu.SelectedEquipItem).IsEqual(released.Value);
        }
        finally { host.Main.UpdateCompleted -= Sample; }
        host.AssertHealthy();
    }

    [TestCase(ExplorationMenuPage.Items, Timeout = 60000)]
    [TestCase(ExplorationMenuPage.Equipment, Timeout = 60000)]
    public async Task World_inventory_window_scrolls_seven_rows_and_previews_disabled_stock(ExplorationMenuPage page)
    {
        using var fixture = new SyntheticMenuConfirmFixture(0, BuildMenuAndConfirmCommandsJson(), longGrid: true);
        using var host = fixture.CreateHost();
        await OpenLongInventory(host, page);
        var view = host.Main.MenuView!;
        var text = view.TextBuffer;
        AssertThat(text.GetPixel(215, 120).Index).IsEqual((byte)0x18); // column 3, row 7
        AssertThat(view.RenderedNumberDigitCount).IsEqual(21);
        AssertThat(text.GetPixel(15, 12).Index).IsEqual(page == ExplorationMenuPage.Items
            ? PalMenuView.HighlightTextPaletteIndex : (byte)0x1C);
        host.Tap(Key.Pagedown);
        await host.AwaitUpdates(1);
        AssertThat(host.Main.Menu!.SelectedEquipItem).IsEqual(21);
        AssertThat(text.GetPixel(15, 84).Index).IsEqual((byte)0x1C); // four preceding rows
        host.Tap(Key.End);
        await host.AwaitUpdates(1);
        AssertThat(text.GetPixel(215, 84).Index).IsEqual((byte)0x1C);
        AssertThat(text.GetPixel(215, 120).Alpha).IsEqual((byte)0);
        AssertThat(view.RenderedNumberDigitCount).IsEqual(15);
        AssertThat(view.RenderedCursorFrame).IsEqual(PalUiSpriteSheet.CursorInactive);
        AssertThat(view.PresentedItemBitmap?.ObjectId).IsEqual(222);
        AssertThat(view.PresentedItemBitmap?.Bitmap).IsEqual(1);
        AssertThat(view.RenderedBallBitmapCount).IsEqual(1);
        AssertThat(view.RenderedDescriptionLines).ContainsExactly("TEST");
        AssertThat(text.GetPixel(75, 150).Alpha).IsEqual((byte)255);
        host.Tap(Key.Enter);
        await host.AwaitUpdates(1);
        AssertThat(host.Main.Menu.SelectedEquipItem).IsEqual(23);
        AssertThat(host.Main.Menu.Mode).IsEqual(page == ExplorationMenuPage.Items
            ? ExplorationMenuMode.Items : ExplorationMenuMode.EquipItems);
        AssertThat(host.Main.WorldInventory!.GetAmount(222)).IsEqual(7);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 60000)]
    public async Task World_magic_window_scrolls_five_rows_and_confirms_the_last_spell()
    {
        using var fixture = new SyntheticMenuConfirmFixture(0, BuildMenuAndConfirmCommandsJson(), longGrid: true);
        using var host = fixture.CreateHost();
        await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
        host.Tap(Key.Escape);
        await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu);
        var menu = host.Main.Menu!;
        host.Tap(Key.Up);
        await host.Wait(() => menu.SelectedEntry == 4);
        host.Tap(Key.Up);
        await host.Wait(() => menu.SelectedEntry == 3);
        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.MagicList);
        var view = host.Main.MenuView!;
        AssertThat(menu.MagicListView().Count).IsEqual(18);
        AssertThat(view.TextBuffer.GetPixel(209, 126).Index).IsEqual(PalMenuView.NormalTextPaletteIndex);
        AssertThat(view.RenderedNumberDigitCount).IsEqual(3); // cost 8 / caster 50
        host.Tap(Key.Kp3);
        await host.AwaitUpdates(1);
        AssertThat(menu.SelectedMagic).IsEqual(315);
        AssertThat(view.TextBuffer.GetPixel(35, 90).Index).IsEqual(PalMenuView.HighlightTextPaletteIndex);
        AssertThat(view.TextBuffer.GetPixel(209, 126).Alpha).IsEqual((byte)0);
        host.Tap(Key.Right);
        await host.AwaitUpdates(1);
        AssertThat(view.RenderedCursorFrame).IsEqual(PalUiSpriteSheet.CursorInactive);
        AssertThat(view.TextBuffer.GetPixel(122, 90).Index).IsEqual((byte)0x1C);
        host.Tap(Key.End);
        await host.AwaitUpdates(1);
        AssertThat(view.TextBuffer.GetPixel(209, 90).Index).IsEqual(PalMenuView.HighlightTextPaletteIndex);
        AssertThat(view.RenderedDescriptionLines).ContainsExactly("TEST");
        host.Tap(Key.KpEnter);
        await host.AwaitUpdates(1);
        AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MagicTargets);
        AssertThat(menu.MagicTargetsView().ObjectId).IsEqual(317);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 60000)]
    public async Task World_equipment_page_tracks_each_roles_permission_stats_and_displaced_stock()
    {
        using var fixture = new SyntheticMenuConfirmFixture(0, BuildMenuAndConfirmCommandsJson(), twoMembers: true);
        using var host = fixture.CreateHost();
        await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
        AssertThat(host.Main.Menu!.Party.Select(m => m.RoleId).ToArray()).ContainsExactly(0, 1);
        var inventory = host.Main.WorldInventory!;
        inventory.AddItem(160, 11);
        host.Tap(Key.Escape);
        await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu);
        var menu = host.Main.Menu!;
        host.Tap(Key.Down);
        await host.Wait(() => menu.SelectedEntry == 1);
        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.EquipItems);
        host.Tap(Key.Right);
        await host.Wait(() => menu.SelectedEquipItem == 1);
        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.EquipRoles);
        var view = host.Main.MenuView!;
        AssertThat(view.RenderedNumberDigitCount).IsEqual(12); // 90,20,20,50,99 plus 12 copies
        // The starter sword occupies the hand row of FBP 1; the empty head row stays blank.
        AssertThat(view.TextBuffer.GetPixel(130, 77).Index).IsEqual(PalMenuView.NormalTextPaletteIndex);
        AssertThat(view.TextBuffer.GetPixel(130, 11).Alpha).IsEqual((byte)0);
        AssertThat(view.TextBuffer.GetPixel(15, 108).Index).IsEqual(PalMenuView.HighlightTextPaletteIndex);
        AssertThat(view.TextBuffer.GetPixel(15, 126).Index).IsEqual((byte)0x18);
        AssertThat(view.RenderedCursorFrame).IsEqual(PalUiSpriteSheet.CursorActive);
        host.Tap(Key.Kp2);
        await host.AwaitUpdates(1);
        AssertThat(view.TextBuffer.GetPixel(15, 108).Index).IsEqual(PalMenuView.NormalTextPaletteIndex);
        AssertThat(view.TextBuffer.GetPixel(15, 126).Index).IsEqual((byte)0x1C);
        AssertThat(view.RenderedCursorFrame).IsEqual(PalUiSpriteSheet.CursorInactive);
        AssertThat(view.RenderedNumberDigitCount).IsEqual(11); // role 1 attack is 7
        host.Tap(Key.Enter);
        await host.AwaitUpdates(1);
        AssertThat(inventory.GetAmount(160)).IsEqual(12);
        host.Tap(Key.Up);
        await host.Wait(() => menu.SelectedEquipRole == 0);
        host.Tap(Key.Enter);
        await host.AwaitUpdates(1);
        AssertThat(menu.EquipSelection).IsEqual(161);
        AssertThat(menu.EquipRolesView().Attributes.Attack).IsEqual(115);
        AssertThat(menu.EquipRolesView().Amount).IsEqual(1);
        AssertThat(view.RenderedNumberDigitCount).IsEqual(12); // attack now 3 digits, amount 1 digit
        host.AssertHealthy();
    }

    [TestCase(Timeout = 60000)]
    public async Task World_item_target_draws_live_attributes_and_remaining_copies_after_using_a_late_row()
    {
        using var fixture = new SyntheticMenuConfirmFixture(0, BuildMenuAndConfirmCommandsJson(), role0InitialHp: 60, longGrid: true);
        using var host = fixture.CreateHost();
        await OpenLongInventory(host, ExplorationMenuPage.Items);
        host.Main.WorldInventory!.AddItem(151, 10);
        var menu = host.Main.Menu!;
        host.Tap(Key.End);
        await host.AwaitUpdates(1);
        AssertThat(menu.SelectedEquipItem).IsEqual(24);
        host.Tap(Key.Enter);
        await host.AwaitUpdates(1);
        AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.ItemTargets);
        var view = host.Main.MenuView!;
        AssertThat(view.RenderedNumberDigitCount).IsEqual(22); // level, 60/100, 50/50, five attributes and 10 copies
        AssertThat(view.PresentedItemBitmap?.ObjectId).IsEqual(151);
        for (int line = 0; line < 8; line++)
            AssertThat(view.TextBuffer.GetPixel(200, 16 + line * 18).Index).IsEqual((byte)0xBB);
        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.ItemTargets && host.Main.WorldInventory.GetAmount(151) == 9);
        AssertThat(menu.ItemTargetsView().Targets[0].Hp).IsEqual(90);
        AssertThat(view.RenderedNumberDigitCount).IsEqual(21);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 60000)]
    public async Task World_magic_target_shows_target_attributes_but_charges_and_refreshes_caster_mp()
    {
        using var fixture = new SyntheticMenuConfirmFixture(0, BuildMenuAndConfirmCommandsJson(), twoMembers: true);
        using var host = fixture.CreateHost();
        await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
        var roles = host.Main.Dynamic!.World.RoleLiveState!;
        roles.SetField(0, 10, 16); // caster MP
        roles.SetField(1, 9, 60); // target HP
        host.Tap(Key.Escape);
        await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu);
        var menu = host.Main.Menu!;
        host.Tap(Key.Up);
        await host.Wait(() => menu.SelectedEntry == 4);
        host.Tap(Key.Up);
        await host.Wait(() => menu.SelectedEntry == 3);
        host.Tap(Key.Enter);
        await host.AwaitUpdates(1);
        AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MagicCasters);
        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.MagicList);
        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.MagicTargets);
        host.Tap(Key.Down);
        await host.AwaitUpdates(1);
        AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MagicTargets);
        AssertThat(menu.SelectedMagicTarget).IsEqual(1);
        var view = host.Main.MenuView!;
        AssertThat(view.RenderedNumberDigitCount).IsEqual(22); // 1, 60/100, 50/50, 7,20,20,50,99 and 8/16
        for (int line = 0; line < 8; line++)
            AssertThat(view.TextBuffer.GetPixel(200, 16 + line * 18).Index).IsEqual((byte)0xBB);
        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.MagicTargets && roles.Roles[0].Mp == 8);
        var target = menu.MagicTargetsView();
        AssertThat(target.Targets[1].Hp).IsEqual(80);
        AssertThat(target.Targets[1].Mp).IsEqual(50);
        AssertThat(target.CasterMp).IsEqual(8);
        AssertThat(view.RenderedNumberDigitCount).IsEqual(21);
        host.AssertHealthy();
    }

    private static async Task OpenLongInventory(MultiSceneWorldHostTests.WorldHost host, ExplorationMenuPage page)
    {
        await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
        foreach (int id in Enumerable.Range(201, 22)) host.Main.WorldInventory!.AddItem(id, 7);
        host.Tap(Key.Escape);
        await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu);
        host.Tap(Key.Down);
        if (page == ExplorationMenuPage.Items)
        {
            await host.Wait(() => host.Main.Menu!.SelectedEntry == 1);
            host.Tap(Key.Down);
        }
        await host.Wait(() => host.Main.Menu!.Entries[host.Main.Menu.SelectedEntry].Page == page);
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.Menu!.Mode is ExplorationMenuMode.EquipItems or ExplorationMenuMode.Items);
    }

    [TestCase(Timeout = 60000)]
    public async Task Menu_item_wait_and_scroll_advance_the_scene_without_resuming_exploration()
    {
        var commands = JsonNode.Parse(BuildMenuAndConfirmCommandsJson())!.AsArray();
        commands[1] = JsonNode.Parse("""{"label":"L0001","op":"setAutoEntry","eventObjectId":2,"entry":12,"next":"L0002","source":{"index":1,"opcode":36,"operands":[2,12,0]}}""");
        commands[2] = JsonNode.Parse("""{"label":"L0002","op":"waitUpdate","frames":2,"runTriggers":0,"updateGestures":0,"next":"L0003","source":{"index":2,"opcode":9,"operands":[2,0,0]}}""");
        commands[3] = JsonNode.Parse("""{"label":"L0003","op":"moveViewport","xOffset":4,"yOffset":0,"frames":2,"next":"L0004","source":{"index":3,"opcode":127,"operands":[4,0,2]}}""");
        commands[12] = JsonNode.Parse("""{"label":"L0012","op":"moveObject","eventObjectId":2,"xOffset":1,"yOffset":0,"next":"L0013","source":{"index":12,"opcode":125,"operands":[2,1,0]}}""");
        commands[13] = JsonNode.Parse("""{"label":"L0013","op":"goto","to":"L0012","limit":0,"next":"L0014","source":{"index":13,"opcode":3,"operands":[12,0,0]}}""");
        using var fixture = new SyntheticMenuConfirmFixture(0, commands.ToJsonString());
        string saveRoot = "user://menu-scene-tick-" + Guid.NewGuid().ToString("N");
        try
        {
            using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
                assetRootUri: fixture.RootUri, titleMenu: false, language: "zh-Hans", saveDirectory: saveRoot, battleSeed: 1));
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring, World.EnteringScene: false });
            var npc = host.Main.Dynamic!.World.Objects.Single(o => o.Id == 2);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.MainMenu);
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.Menu!.SelectedEntry == 1);
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.Menu!.SelectedEntry == 2);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Items);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.ActiveWorldTriggerScript?.PendingTransition?.Kind == "moveViewport");
            AssertThat(npc.X).IsEqual(226);
            await host.Wait(() => host.Main.WorldRenderPlan!.CameraX == 4);
            AssertThat(npc.X).IsEqual(227);
            AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.ItemScript);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Closed);
            AssertThat(host.Main.WorldRenderPlan!.CameraX).IsEqual(8);
            AssertThat(npc.X).IsEqual(228);
        }
        finally { CleanupNamespace(saveRoot); }
    }

    private static string BuildMenuAndConfirmCommandsJson() => """
        [
          {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0001","op":"placeUsedItem","eventObjectId":2,"state":3,"to":"L0002","next":"L0002","source":{"index":1,"opcode":132,"operands":[2,3,2]}},
          {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0003","op":"changeHp","scope":0,"amount":30,"next":"L0004","source":{"index":3,"opcode":27,"operands":[0,30,0]}},
          {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0005","op":"equipItem","equipPartWord":14,"itemId":160,"next":"L0006","source":{"index":5,"opcode":24,"operands":[14,160,0]}},
          {"label":"L0006","op":"setExtraAttr","equipPartWord":14,"field":17,"value":25,"next":"L0007","source":{"index":6,"opcode":23,"operands":[14,17,25]}},
          {"label":"L0007","op":"end","mode":"keep","next":"L0008","source":{"index":7,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0008","op":"changeHp","scope":0,"amount":20,"next":"L0009","source":{"index":8,"opcode":27,"operands":[0,20,0]}},
          {"label":"L0009","op":"end","mode":"keep","next":"L0010","source":{"index":9,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0010","op":"setState","eventObjectId":2,"state":6,"next":"L0011","source":{"index":10,"opcode":73,"operands":[2,6,0]}},
          {"label":"L0011","op":"end","mode":"keep","next":"L0012","source":{"index":11,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0012","op":"confirmNoJump","to":"L0015","next":"L0013","source":{"index":12,"opcode":10,"operands":[15,0,0]}},
          {"label":"L0013","op":"setState","eventObjectId":2,"state":7,"next":"L0014","source":{"index":13,"opcode":73,"operands":[2,7,0]}},
          {"label":"L0014","op":"end","mode":"keep","next":"L0015","source":{"index":14,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0015","op":"setState","eventObjectId":2,"state":9,"next":"L0016","source":{"index":15,"opcode":73,"operands":[2,9,0]}},
          {"label":"L0016","op":"end","mode":"keep","next":"L0017","source":{"index":16,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0017","op":"addItem","itemId":150,"count":1,"next":"L0018","source":{"index":17,"opcode":31,"operands":[150,1,0]}},
          {"label":"L0018","op":"addItem","itemId":160,"count":1,"next":"L0019","source":{"index":18,"opcode":31,"operands":[160,1,0]}},
          {"label":"L0019","op":"applyPoisonToPlayer","scope":1,"objectId":180,"next":"L0020","source":{"index":19,"opcode":41,"operands":[1,180,0]}},
          {"label":"L0020","op":"end","mode":"keep","next":"L0021","source":{"index":20,"opcode":0,"operands":[0,0,0]}},
          {"label":"L0021","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0022","source":{"index":21,"opcode":65535,"operands":[1,0,0]}},
          {"label":"L0022","op":"end","mode":"keep","next":null,"source":{"index":22,"opcode":0,"operands":[0,0,0]}}
        ]
        """;

    private static void CleanupNamespace(string saveRoot)
    {
        string path = ProjectSettings.GlobalizePath(saveRoot);
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    private sealed class SyntheticMenuConfirmFixture : IDisposable
    {
        private const string FakeSha = "3333333333333333333333333333333333333333333333333333333333333333";
        public string RootUri { get; } = "res://Assets/RuntimeTests/WorldMenuConfirm-" + Guid.NewGuid().ToString("N");
        public string ManifestUri => RootUri + "/World/WorldManifest.tres";
        public string CampaignDataUri => RootUri + "/CampaignData/PalCampaignData.tres";
        public string DialogueDirUri => RootUri + "/Dialogue/Dialogue";

        private readonly string saveRoot = "user://menu-grid-" + Guid.NewGuid().ToString("N");

        public MultiSceneWorldHostTests.WorldHost CreateHost() => new(GameSceneConfiguration.Create(
            assetRootUri: RootUri, titleMenu: false, language: "zh-Hans", saveDirectory: saveRoot, battleSeed: 1));

        public SyntheticMenuConfirmFixture(int obj1Trigger, string commandsJson, int role0InitialHp = 100,
            bool longGrid = false, bool twoMembers = false)
        {
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(RootUri));

            byte[] dayRgb = Enumerable.Range(0, 256).SelectMany(i => new[] { (byte)((i * 3) & 255), (byte)40, (byte)80 }).ToArray();
            var palDay = Save(new PalPalette { PaletteId = 0, Lighting = "day", SelectedLighting = "day", Rgb = dayRgb }, "Palettes/Palette-0.tres");
            Save(new PalPalette { PaletteId = 0, Lighting = "night", SelectedLighting = "night", Rgb = dayRgb }, "Palettes/Palette-0-night.tres");

            var map1 = SaveMap(1);
            int[] allSpriteIds = [1, 2, 3, 4, 5, 6, 10, 11];
            var sprites = new Dictionary<int, PalSprite>();
            var spriteUris = new Godot.Collections.Dictionary<int, string>();
            foreach (int sid in allSpriteIds)
            {
                string rel = $"Sprites/Sprite-{sid}.tres";
                sprites[sid] = SaveSprite(sid, rel);
                spriteUris[sid] = RootUri + "/" + rel;
            }

            var globalObjs = new[]
            {
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = obj1Trigger, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 224, Y = 160, State = 2, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 },
            };
            Save(new PalGlobalEventObjects { FormatVersion = 1, SourceIdentity = FakeSha, Objects = globalObjs }, "GlobalEventObjects.tres");

            var parsedCmds = JsonNode.Parse(commandsJson)!.AsArray();
            if (twoMembers)
            {
                // New Game starts with the leader. Use the production setParty path on scene entry.
                parsedCmds[19] = JsonNode.Parse("""
                    {"label":"L0019","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0020","source":{"index":19,"opcode":117,"operands":[1,2,0]}}
                    """);
                commandsJson = parsedCmds.ToJsonString();
            }
            int instructionCount = parsedCmds.Count;
            string indexText = $$"""
                {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{instructionCount}},"byteLength":{{instructionCount * 8}},"sha256":"dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd"},"files":["world"]}
                """;
            string fileText = $$"""
                {"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":{{commandsJson}}}
                """;
            var archive = new PalEventArchive { FormatVersion = 1, SourceIdentity = FakeSha, InstructionCount = instructionCount, IndexText = indexText };
            archive.EventFiles["world"] = fileText;
            Save(archive, "EventArchive.tres");

            // Scene 1 onEnter = 17 seeds key item 150 & sword 160 into the live inventory on first tick
            var scene1Data = new PalSceneData
            {
                SceneId = 1, MapId = 1, WScriptOnEnter = 17, WScriptOnTeleport = 0,
                WEventObjectIndex = 0, NextEventObjectIndex = 2, BundleSha256 = FakeSha,
                SpriteIds = [10, 11], Map = map1, Palette = palDay,
            };
            scene1Data.Sprites.Add(sprites[10]);
            scene1Data.Sprites.Add(sprites[11]);
            Save(scene1Data, "Scenes/Scene-1.tres");

            var baseline = new PalWorldNewGameBaseline
            {
                FormatVersion = 1, SceneId = 1, EnteringScene = true,
                PartyOffsetX = 160, PartyOffsetY = 112, PartyRoleIds = [0],
            };
            for (int r = 0; r < 6; r++)
            {
                var eq = new int[6];
                var magics = new int[32];
                if (r == 0)
                {
                    eq[3] = 161; // starter sword equipped in Hand slot
                    magics[0] = 170; // learned exploration heal magic
                    if (longGrid) Enumerable.Range(301, 17).Reverse().ToArray().CopyTo(magics, 1);
                }
                baseline.Roles.Add(new PalWorldRoleBaseline
                {
                    RoleId = r, Avatar = r == 0 ? 73 : 0, SpriteNum = r + 1, Level = 1,
                    MaxHp = 100, Hp = r == 0 ? role0InitialHp : 100, MaxMp = 50, Mp = 50,
                    Equipment = eq,
                    AttackStrength = r == 1 ? 7 : 90, MagicStrength = 20, Defense = 20, Dexterity = 50, FleeRate = 99,
                    WalkFrames = 3, Magic = magics,
                });
            }

            var manifest = new PalWorldManifest
            {
                FormatVersion = 1, BundleSha256 = FakeSha, ScenesSelection = "1",
                TotalSceneCount = 1, SelectedSceneIds = [1], DefaultPaletteId = 0, DefaultLighting = "day",
                SpriteUris = spriteUris, PartyRoleSpriteIds = [1, 2, 3, 4, 5, 6],
                PartyRoleWalkFrames = [3, 3, 3, 3, 3, 3], PartyRoleNameWords = [36, 37, 0, 0, 0, 0],
                FollowerSpriteIds = [],
                GlobalEventObjectsUri = RootUri + "/GlobalEventObjects.tres",
                EventArchiveUri = RootUri + "/EventArchive.tres",
                NewGameBaseline = baseline,
            };
            manifest.PaletteUris[0] = RootUri + "/Palettes/Palette-0.tres";
            manifest.NightPaletteUris[0] = RootUri + "/Palettes/Palette-0-night.tres";
            manifest.Maps.Add(new PalWorldMapRecord { MapId = 1, MapResourceUri = RootUri + "/Maps/Map-1.tres", TilesResourceUri = RootUri + "/Tiles/Tiles-1.tres" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 1, MapId = 1, WScriptOnEnter = 17, WScriptOnTeleport = 0, WEventObjectIndex = 0, NextEventObjectIndex = 2, Selected = true, SpriteIds = [10, 11], SceneResourceUri = RootUri + "/Scenes/Scene-1.tres" });
            Save(manifest, "World/WorldManifest.tres");

            // Build PalCampaignData.tres with localized role name, LevelUpExp, key item 150, sword 160/161, magic 170
            var levelExp = Enumerable.Range(0, 100).Select(i => i * 250).ToArray();
            var campaign = new PalCampaignData
            {
                FormatVersion = 1, Profile = "faithful", ObjectVariant = "win95", SourceSha256 = FakeSha,
                LevelUpExp = levelExp,
                EnemyPosX = Enumerable.Repeat(100, 25).ToArray(),
                EnemyPosY = Enumerable.Repeat(120, 25).ToArray(),
            };
            for (int r = 0; r < 6; r++)
            {
                campaign.Roles.Add(new PalCampaignRole
                {
                    RoleId = r, NameWord = r < 2 ? 36 + r : 0, BattleSprite = r, SpriteNum = r + 1, Level = 1,
                    MaxHp = 100, Hp = 100, MaxMp = 50, Mp = 50,
                    Equipment = new int[6], Magics = new int[32], ElementalResistance = new int[5],
                    AttackStrength = 90, MagicStrength = 20, Defense = 20, Dexterity = 50, FleeRate = 99,
                    WalkFrames = 3,
                });
            }
            // Item 150: key item, usable (1) + applyToAll (16) = 17, scriptOnUse = 1 (0x0084)
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 150, View = "item", RawWords = [0, 0, 1, 0, 0, 0, 17] });
            // Item 151: herb, usable (1) + consuming (8) = 9, scriptOnUse = 3
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 151, View = "item", RawWords = [1, 50, 3, 0, 0, 0, 9] });
            // Item 160: iron sword, equipable (2) + role 0 eligible (1<<6 = 64) = 66, scriptOnEquip = 5 (part 3 Hand, +25 Atk)
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 160, View = "item", RawWords = [0, 200, 0, 5, 0, 0, 66] });
            // Item 161: wooden sword, equipable (2) + role 0 eligible (64) = 66, scriptOnEquip = 0
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 161, View = "item", RawWords = [0, 50, 0, 0, 0, 0, 66] });
            // Magic 170: heal spell, magicNumber = 1, scriptOnSuccess = 10, scriptOnUse = 8, flags = 1 (usableOutsideBattle)
            campaign.Magics.Add(new PalCampaignMagic { MagicId = 1, CostMp = 8 });
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 170, View = "magic", RawWords = [1, 0, 10, 8, 0, 0, 1] });

            if (longGrid)
            {
                foreach (int id in Enumerable.Range(301, 17))
                {
                    campaign.WordsZhHans[id] = $"M{id}";
                    campaign.Objects.Add(new PalCampaignObject { ObjectId = id, View = "magic",
                        RawWords = [1, 0, 10, 8, id == 317 ? 21 : 0, 0, id == 316 ? 2 : 1] });
                }
                foreach (int id in Enumerable.Range(201, 22))
                {
                    campaign.WordsZhHans[id] = $"I{id}";
                    campaign.Objects.Add(new PalCampaignObject { ObjectId = id, View = "item",
                        RawWords = id == 222 ? [1, 0, 0, 0, 0, 21, 4] : [0, 0, 0, 0, 0, 0, 4] });
                }
            }
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 180, View = "poison", RawWords = [2, 0x20, 0, 0, 0, 0, 0] });
            campaign.WordsZhHans[180] = "毒";
            campaign.WordsZhHans[36] = "李逍遥";
            campaign.WordsZhHans[37] = "P2";
            campaign.WordsZhHans[150] = "紫金葫芦";
            campaign.WordsZhHans[151] = "止血草";
            campaign.WordsZhHans[160] = "铁剑";
            campaign.WordsZhHans[161] = "木剑";
            campaign.WordsZhHans[170] = "气疗术";
            Save(campaign, "CampaignData/PalCampaignData.tres");

            // Build synthetic Dialogue directory with Font.tres covering all glyphs used by PalMenuView & PalConfirmDialogView
            string glyphSource = string.Concat(
                "0123456789:/ *X",
                "状态装备物品仙术系统进度读取等级体力真气经验武术灵力防御身法吉运金钱一二三四五",
                "头戴身穿披挂手持脚穿佩戴是否持有价格",
                "李逍遥紫金葫芦止血草铁剑木剑气疗术毒",
                "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");
            var font = new PalDialogueFont { SourceIdentity = "m10-a5-synthetic-font" };
            var seenRunes = new HashSet<int>();
            foreach (Rune rune in glyphSource.EnumerateRunes())
            {
                if (!seenRunes.Add(rune.Value)) continue;
                var bitmap = new byte[15];
                bitmap[0] = 0x80;
                font.Glyphs.Add(new PalDialogueGlyph { Codepoint = rune.Value, Width = 8, Height = 15, RowBytes = 1, Bitmap = bitmap });
            }
            Save(font, "Dialogue/Dialogue/Font.tres");
            Save(new PalDialogueIndexedImage
            {
                Width = 2, Height = 2, PaletteIndices = [1, 2, 3, 4], Alpha = [255, 255, 255, 255],
            }, "Dialogue/Dialogue/Portrait-073.tres");
            var language = new PalDialogueLanguage { Language = "zh-Hans", SourceIdentity = FakeSha };
            language.Messages.Add(new PalDialogueMessageRange
            {
                StartMessageId = 1, EndMessageId = 1,
                Entries = [new PalDialogueMessageEntry { Kind = PalDialogueMessageEntry.EntryKind.Text, Text = "TEST" }],
            });
            Save(language, "Dialogue/Dialogue/Language.zh-Hans.tres");
            for (int i = 0; i < 3; i++)
            {
                Save(new PalDialogueIndexedImage
                {
                    Width = 8, Height = 8,
                    PaletteIndices = new byte[64],
                    Alpha = Enumerable.Repeat((byte)255, 64).ToArray(),
                }, $"Dialogue/Dialogue/Prompt-{i:D2}.tres");
            }
            Pal.Game.Tests.Synthetic.SyntheticCampaignFixture.EnsureMissingDomains(RootUri);
        }

        private PalMap SaveMap(int mapId)
        {
            var tiles = new PalTiles { MapId = mapId };
            for (int f = 0; f < 2; f++)
            {
                var img = Image.CreateEmpty(32, 15, false, Image.Format.Rgba8);
                img.Fill(new Color(0.2f, 0.3f, 0.4f, 1f));
                tiles.Frames.Add(new PalFrame { Index = f, Width = 32, Height = 15, Indices = new byte[32 * 15], Alpha = Enumerable.Repeat((byte)255, 32 * 15).ToArray(), Texture = ImageTexture.CreateFromImage(img) });
            }
            Save(tiles, $"Tiles/Tiles-{mapId}.tres");
            const int cells = 16384;
            var topFrames = new int[cells];
            Array.Fill(topFrames, -1);
            var map = new PalMap
            {
                MapId = mapId, Width = 64, Height = 128, HalfRows = 2, DecodedByteLength = 65536, CellOrder = "[y,x,h]",
                Tiles = tiles, RawCells = new long[cells], BottomFrames = new int[cells], TopFrames = topFrames,
                BottomHeights = new int[cells], TopHeights = new int[cells], Blocked = new byte[cells],
            };
            return Save(map, $"Maps/Map-{mapId}.tres");
        }

        private PalSprite SaveSprite(int spriteId, string rel)
        {
            var sprite = new PalSprite { SpriteId = spriteId, DecodedByteLength = 256, FrameCount = 12 };
            for (int f = 0; f < 12; f++)
            {
                var img = Image.CreateEmpty(16, 24, false, Image.Format.Rgba8);
                img.Fill(new Color((spriteId * 17 % 255) / 255f, 0.5f, 0.5f, 1f));
                sprite.Frames.Add(new PalFrame { Index = f, SourceOffset = f * 16, Width = 16, Height = 24, Indices = new byte[16 * 24], Alpha = Enumerable.Repeat((byte)255, 16 * 24).ToArray(), Texture = ImageTexture.CreateFromImage(img) });
            }
            return Save(sprite, rel);
        }

        private T Save<T>(T resource, string rel) where T : Resource
        {
            string uri = RootUri + "/" + rel;
            string full = ProjectSettings.GlobalizePath(uri);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var err = ResourceSaver.Save(resource, uri);
            if (err != Error.Ok) throw new InvalidOperationException($"Failed to save {uri}: {err}");
            resource.SetPathCache(uri);
            return resource;
        }

        public void Dispose()
        {
            CleanupNamespace(saveRoot);
            string full = ProjectSettings.GlobalizePath(RootUri);
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    }
}
