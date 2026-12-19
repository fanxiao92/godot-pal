using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Dialogue;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Core.State;
using Pal.Game.Cutscene;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

/// <summary>M15-2 (#455): Formal World + SyntheticCampaignFixture boundary matrix migrated from
/// save-load-restore.yaml, SystemSaveSceneTests, SystemLoadSceneTests, MenuSceneTests, and ShopSceneTests.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldSaveMenuShopBoundaryTests
{
    [TestCase("dual", Timeout = 25000)]
    [TestCase("unequip", Timeout = 25000)]
    [TestCase("unequip-all", Timeout = 25000)]
    [TestCase("unique", Timeout = 25000)]
    [TestCase("known", Timeout = 25000)]
    [TestCase("full", Timeout = 25000)]
    [TestCase("depleted", Timeout = 25000)]
    [TestCase("retained", Timeout = 25000)]
    public async Task Script_inventory_survives_menu_and_title_reload(string scenario)
    {
        int item = scenario == "known" ? 101 : 100;
        bool depleted = scenario is "depleted" or "retained";
        InventorySlot[] expected = scenario == "full"
            ? Enumerable.Range(300, 256).Select(id => new InventorySlot(id, 1, 0)).ToArray()
            : [new InventorySlot(depleted ? 101 : item, 1, 0)];
        using var fixture = InventoryCampaign(scenario);
        string saveNs = $"user://inventory-reload-{Guid.NewGuid():N}";
        string disk = ProjectSettings.GlobalizePath(saveNs);
        try
        {
            string? menuError;
            byte[] published;
            using (var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saveNs)))
            {
                await host.AwaitUpdates(1);
                AssertThat(host.Main.WorldInventory!.Slots.All(s => s.ItemId == 0)).IsTrue();
                AssertThat(host.Main.RoleLiveState!.Roles[0].Equipment[0]).IsEqual(0);
                AssertThat(host.Main.WorldManifest!.ObjectTable[item].Kind).IsEqual(
                    scenario is "unique" or "known" ? ObjectUnionKind.Item : ObjectUnionKind.Undetermined);
                AssertThat(host.Main.RoleLiveState.Roles[0].Magics.Contains(item)).IsFalse();
                await RunInventoryScript(host);
                var occupied = host.Main.WorldInventory.Slots.Where(s => s.ItemId != 0).ToArray();
                if (depleted)
                    AssertThat(occupied).ContainsExactly(new InventorySlot(100, 0, 0), new InventorySlot(101, 1, 0));
                else
                    AssertThat(occupied).ContainsExactly(expected);
                AssertThat(host.Main.RoleLiveState.Roles[0].Equipment[0]).IsEqual(0);

                await SaveFirstSlot(host);
                published = host.Main.SaveStorage!.ReadSlot(1)!;
                var save = PlayerSaveJson.Decode(published, fixture.SourceIdentity);
                AssertThat(save.SaveSlot).IsEqual(1);
                AssertThat(save.SavedTimes).IsEqual(1);
                AssertThat(save.World.SceneId).IsEqual(1);
                AssertThat(save.Roles[0].Hp).IsEqual(93);
                AssertThat(save.Roles[0].Equipment[0]).IsEqual(0);
                AssertThat(save.Inventory.ToArray()).ContainsExactly(expected.Select(s => new PlayerSaveInventorySlot(s.ItemId, 1, 0)).ToArray());

                // Opening the main menu already compresses depleted rows. Also exercise
                // a valid v2 slot that still carries the pre-menu row, via both readers.
                if (scenario == "retained")
                {
                    var retained = new PlayerSaveV2(save.FormatVersion, 1, save.SavedTimes, save.ContentIdentity,
                        save.Roles, save.PartyRoleIds, [new(100, 0, 0), new(101, 1, 0)], save.Cash, save.World);
                    published = PlayerSaveJson.EncodeToUtf8(retained);
                    AssertThat(host.Main.SaveStorage.WriteSlot(1, published).Published).IsTrue();
                    AssertThat(PlayerSaveJson.Decode(host.Main.SaveStorage.ReadSlot(1)!, fixture.SourceIdentity).Inventory[0])
                        .IsEqual(new PlayerSaveInventorySlot(100, 0, 0));
                }

                var original = host.Main.Dynamic;
                await SwitchToLoad(host);
                host.Tap(Key.Enter);
                await host.WaitFor(() => host.Main.WorldLoadFailureTerminal || host.Main.Menu?.Mode == ExplorationMenuMode.Closed,
                    "menu load result");
                menuError = host.Main.WorldLoadFailure;
                if (menuError is null)
                {
                    AssertThat(ReferenceEquals(original, host.Main.Dynamic)).IsFalse();
                    await CheckProgressAndWalk(host, expected);
                }
            }

            // Still exercise the cold reader if the current session rejected the published bytes.
            using var cold = new WorldBoundaryHost(fixture.CreateConfiguration("en", saveNs, titleMenu: true));
            await OpenTitleSlots(cold);
            AssertThat(cold.Main.SaveStorage!.ReadSlot(1)!.SequenceEqual(published)).IsTrue();
            cold.Tap(Key.Enter);
            await cold.WaitFor(() => cold.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing
                || cold.Main.TitleMenuSnapshot.LastLoadError is not null, "title load result");
            AssertThat((menuError, cold.Main.TitleMenuSnapshot!.LastLoadError)).IsEqual(((string?)null, (string?)null));
            await CheckProgressAndWalk(cold, expected);
        }
        finally
        {
            if (Directory.Exists(disk)) Directory.Delete(disk, recursive: true);
        }
    }

    [TestCase("missing", "slot-missing", Timeout = 25000)]
    [TestCase("corrupt", "$ : the save is not well-formed JSON", Timeout = 25000)]
    [TestCase("identity", "$.contentIdentity: the save is bound", Timeout = 25000)]
    [TestCase("version", "$.formatVersion: expected exactly 2; version 1 is unsupported", Timeout = 25000)]
    [TestCase("unproven", "$.inventory.itemId: item object 100 is not in the prepared item closure.", Timeout = 25000)]
    public async Task Invalid_inventory_slot_preserves_session_and_title_can_reselect(string fault, string reason)
    {
        using var fixture = InventoryCampaign("known");
        string saveNs = $"user://inventory-reject-{Guid.NewGuid():N}";
        string disk = ProjectSettings.GlobalizePath(saveNs);
        InventorySlot[] expected = [new(101, 1, 0)];
        try
        {
            string menuError;
            using (var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saveNs)))
            {
                await host.AwaitUpdates(1);
                await RunInventoryScript(host);
                await SaveFirstSlot(host);
                var storage = host.Main.SaveStorage!;
                var copy = JsonNode.Parse(storage.ReadSlot(1)!)!;
                copy["saveSlot"] = 2;
                if (fault == "identity") copy["contentIdentity"] = new string('b', 64);
                if (fault == "version") copy["formatVersion"] = 1;
                if (fault == "unproven")
                {
                    // A real undetermined row, but this campaign only grants 101.
                    copy["inventory"]![0]!["itemId"] = 100;
                    copy["inventory"]![0]!["amount"] = 0;
                }
                if (fault != "missing")
                    File.WriteAllText(ProjectSettings.GlobalizePath(storage.SlotPath(2)), fault == "corrupt" ? "{" : copy.ToJsonString());
                AssertThat(storage.SlotExists(2)).IsEqual(fault != "missing");

                var original = host.Main.Dynamic;
                await SwitchToLoad(host);
                host.Tap(Key.Down);
                await host.WaitFor(() => host.Main.Menu!.SelectedSaveSlot == 2, "select rejected slot");
                host.Tap(Key.Enter);
                await host.WaitFor(() => host.Main.WorldLoadFailureTerminal || host.Main.Menu!.Mode == ExplorationMenuMode.Closed,
                    "invalid menu load result");
                AssertThat(host.Main.WorldLoadFailureTerminal).IsTrue();
                menuError = host.Main.WorldLoadFailure!;
                AssertThat(menuError.StartsWith(reason, StringComparison.Ordinal)).IsTrue();
                host.Tap(Key.Escape);
                await host.WaitFor(() => !host.Main.WorldLoadFailureTerminal, "dismiss load failure");
                AssertThat(ReferenceEquals(original, host.Main.Dynamic)).IsTrue();
                AssertThat(host.Main.WorldLoadFailure).IsNull();
                foreach (var mode in new[] { ExplorationMenuMode.SystemItems, ExplorationMenuMode.MainMenu, ExplorationMenuMode.Closed })
                {
                    host.Tap(Key.Escape);
                    await host.WaitFor(() => host.Main.Menu!.Mode == mode, "return to old game: " + mode);
                }
                await CheckProgressAndWalk(host, expected);
            }

            using var cold = new WorldBoundaryHost(fixture.CreateConfiguration("en", saveNs, titleMenu: true));
            await OpenTitleSlots(cold);
            cold.Tap(Key.Down);
            await cold.WaitFor(() => cold.Main.TitleMenuSnapshot!.SelectedLoadSlot == 2, "select invalid title slot");
            cold.Tap(Key.Enter);
            await cold.WaitFor(() => cold.Main.TitleMenuSnapshot!.LastLoadError is not null
                || cold.Main.TitleMenuSnapshot.Phase == TitleMenuPhase.Playing, "invalid title load result");
            AssertThat(cold.Main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.LoadSlotSelect);
            AssertThat(cold.Main.TitleMenuSnapshot.LastLoadError).IsEqual(menuError);
            cold.Tap(Key.Up);
            await cold.WaitFor(() => cold.Main.TitleMenuSnapshot!.SelectedLoadSlot == 1, "reselect good slot");
            AssertThat(cold.Main.TitleMenuSnapshot.LastLoadError).IsNull();
            cold.Tap(Key.Enter);
            await cold.WaitFor(() => cold.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing, "start from good slot");
            await CheckProgressAndWalk(cold, expected);
        }
        finally
        {
            if (Directory.Exists(disk)) Directory.Delete(disk, recursive: true);
        }
    }

    [TestCase(Timeout = 25000)]
    public async Task Inventory_restore_requires_a_real_row_and_an_item_source_not_just_a_word()
    {
        using var fixture = InventoryCampaign("sources");
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", $"user://inventory-sources-{Guid.NewGuid():N}"));
        await host.AwaitUpdates(1);
        var manifest = host.Main.WorldManifest!;
        var allowed = manifest.BuildSaveRestoreContent().ItemObjects;
        AssertThat(allowed.Contains(94)).IsTrue(); // dual hint, count 0 grants one
        AssertThat(allowed.Contains(95)).IsFalse(); // setPlayerStat in equip-effect mode
        AssertThat(allowed.Contains(96)).IsFalse(); // wrong role and part
        AssertThat(allowed.Contains(97)).IsFalse(); // only a negative add and a magic hint
        AssertThat(allowed.Contains(98)).IsFalse(); // typed poison
        AssertThat(allowed.Contains(99)).IsFalse(); // padded gap
        AssertThat(allowed.Contains(100)).IsFalse(); // no source
        AssertThat(allowed.Contains(65535)).IsFalse(); // beyond the prepared object table
        host.AssertHealthy();
    }

    private static async Task RunInventoryScript(WorldBoundaryHost host)
    {
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.RoleLiveState!.Roles[0].Hp == 93
            && host.Main.Dynamic is { Trigger: null, BlocksSceneUpdates: false },
            "inventory script finished and exploration resumed");
    }

    private static SyntheticCampaignFixture InventoryCampaign(string scenario)
    {
        var commands = new List<string>();
        void Add(int opcode, string fields, string operands, bool last = false)
        {
            int index = commands.Count;
            string next = last ? "null" : $"\"L{index + 1:D4}\"";
            commands.Add($$$"""
                {"label":"L{{{index:D4}}}",{{{fields}}},"next":{{{next}}},"source":{"index":{{{index}}},"opcode":{{{opcode}}},"operands":[{{{operands}}}]}}
                """);
        }
        void Grant(int id, int count = 1) => Add(0x001F, $"\"op\":\"addItem\",\"itemId\":{id},\"count\":{count}", $"{id},{unchecked((ushort)count)},0");
        void Forget(int id) => Add(0x0056, $"\"op\":\"removeMagic\",\"magicId\":{id},\"roleOperand\":1", $"{id},1,0");
        void WriteStat(int field, int id) => Add(0x001A, $"\"op\":\"setPlayerStat\",\"field\":{field},\"value\":{id},\"roleOperand\":1", $"{field},{id},1");
        void Unequip(int role, int part) => Add(0x0023, $"\"op\":\"removeEquipment\",\"playerRole\":{role},\"partWord\":{part}", $"{role},{part},0");

        Add(0, "\"op\":\"end\",\"mode\":\"keep\"", "0,0,0");
        switch (scenario)
        {
            case "sources":
                WriteStat(11, 96);
                Unequip(1, 1);
                Unequip(0, 2);
                Add(0x0018, "\"op\":\"equipItem\",\"equipPartWord\":11,\"itemId\":101", "11,101,0");
                WriteStat(11, 95);
                Unequip(0, 1);
                Forget(94);
                Grant(94, 0);
                Forget(97);
                Grant(97, -1);
                foreach (int id in new[] { 98, 99, 65535 }) Grant(id);
                break;
            case "unequip":
                WriteStat(11, 100);
                Unequip(0, 1);
                break;
            case "unequip-all":
                WriteStat(16, 100);
                break;
            case "known": Grant(101); break;
            case "unique": Grant(100); break;
            case "dual":
            case "full":
            case "depleted":
            case "retained":
                if (scenario == "full")
                    foreach (int id in Enumerable.Range(300, 256)) Grant(id);
                Forget(100);
                Grant(100);
                if (scenario is "depleted" or "retained")
                {
                    Grant(101);
                    Grant(100, -1);
                }
                break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }
        Add(0x001B, "\"op\":\"changeHp\",\"scope\":1,\"amount\":-7", "1,65529,0");
        if (scenario == "unequip-all") Unequip(0, 0);
        Add(0, "\"op\":\"end\",\"mode\":\"keep\"", "0,0,0", last: true);
        return SyntheticCampaignFixture.Create()
            .WithCommandsJson("[" + string.Join(",", commands) + "]")
            .WithScenes(scenes => scenes[0] = scenes[0] with { NextEventObjectIndex = 100 })
            .WithEventObjects(Enumerable.Range(1, 100).Select(id => id == 1
                ? new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 1, SpriteId = 10, SpriteFrames = 1 }
                : new PalGlobalEventObject { OwnerId = id }).ToArray())
            .WithObjects(objects =>
            {
                objects.Add(new() { ObjectId = 100, View = "undetermined", RawWords = new int[7] });
                if (scenario == "sources")
                {
                    foreach (int id in Enumerable.Range(94, 4))
                        objects.Add(new() { ObjectId = id, View = "undetermined", RawWords = new int[7] });
                    objects.Add(new() { ObjectId = 98, View = "poison", RawWords = new int[7] });
                }
                if (scenario == "full")
                    foreach (int id in Enumerable.Range(300, 256))
                        objects.Add(new() { ObjectId = id, View = "item", RawWords = new int[7] });
            })
            .WithWords("en", words => words[100] = "Token")
            .Build();
    }

    private static async Task SaveFirstSlot(WorldBoundaryHost host)
    {
        host.Tap(Key.Escape);
        await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "main menu");
        host.Tap(Key.Up);
        await host.WaitFor(() => host.Main.Menu is { } menu && menu.Entries[menu.SelectedEntry].Page == ExplorationMenuPage.System, "system");
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.SystemItems, "system items");
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.SystemMenu, "save slots");
        host.Tap(Key.Enter);
        await host.AwaitUpdates(1);
        AssertThat(host.Main.CurrentRecoverySlot).IsEqual(1);
    }

    private static async Task SwitchToLoad(WorldBoundaryHost host)
    {
        host.Tap(Key.Escape);
        await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.SystemItems, "back to system");
        host.Tap(Key.Down);
        await host.WaitFor(() => host.Main.Menu?.SelectedSystemItem == 1, "load selected");
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.SystemMenu
            && host.Main.Menu.SystemIntent == ExplorationSystemIntent.Load, "load slots");
    }

    private static async Task OpenTitleSlots(WorldBoundaryHost host)
    {
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.IntroTitleSplash, "title splash");
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.MainMenu, "title menu");
        host.Tap(Key.Down);
        await host.WaitFor(() => host.Main.TitleMenuSnapshot!.SelectedOption == TitleMenuOption.LoadGame, "load game");
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.LoadSlotSelect, "title slots");
    }

    private static async Task CheckProgressAndWalk(WorldBoundaryHost host, InventorySlot[] expected)
    {
        AssertThat(host.Main.CurrentRecoverySlot).IsEqual(1);
        AssertThat(host.Main.Dynamic!.World.SceneId).IsEqual(1);
        AssertThat(host.Main.Dynamic.World.PartyRoles.ToArray()).ContainsExactly(0);
        AssertThat(host.Main.RoleLiveState!.Roles[0].Hp).IsEqual(93);
        AssertThat(host.Main.RoleLiveState.Roles[0].Equipment.ToArray()).ContainsExactly(0, 0, 0, 0, 0, 0);
        AssertThat(host.Main.WorldInventory!.Slots.Take(expected.Length).ToArray()).ContainsExactly(expected);
        AssertThat(host.Main.WorldInventory.Slots.Skip(expected.Length).All(s => s == new InventorySlot(0, 0, 0))).IsTrue();
        AssertThat(host.Main.Exploration!.Leader.X).IsEqual((short)160);
        host.Press(Key.Right);
        await host.WaitFor(() => host.Main.Exploration.Leader.X > 160, "walk east after load");
        host.Release(Key.Right);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 25000)]
    public async Task System_save_browse_cancel_writes_nothing_then_confirm_saves_and_fresh_main_restores()
    {
        string saveNs = $"user://t1-world-save-matrix-{Guid.NewGuid():N}";
        string saveDisk = ProjectSettings.GlobalizePath(saveNs);
        try
        {
            // The same accessory on an active and a reserve role. Only the active wearer
            // gets the level-99 player script (+5 HP on installation, once per load).
            using var fixture = SyntheticCampaignFixture.Create()
                .WithCommandsJson("""
                    [
                      {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                      {"label":"L0001","op":"equipItem","equipPartWord":16,"itemId":160,"next":"L0002","source":{"index":1,"opcode":24,"operands":[16,160,0]}},
                      {"label":"L0002","op":"setStatusPlayer","status":7,"rounds":1200,"next":"L0003","source":{"index":2,"opcode":45,"operands":[7,1200,0]}},
                      {"label":"L0003","op":"applyPoisonToPlayer","scope":0,"objectId":161,"next":"L0004","source":{"index":3,"opcode":41,"operands":[0,161,0]}},
                      {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
                      {"label":"L0005","op":"changeHp","scope":0,"amount":5,"next":"L0006","source":{"index":5,"opcode":27,"operands":[0,5,0]}},
                      {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
                    ]
                    """)
                .WithObjects(objects =>
                {
                    objects.Add(new() { ObjectId = 160, View = "item", RawWords = [0, 0, 0, 1, 0, 0, 2114] });
                    objects.Add(new() { ObjectId = 161, View = "poison", RawWords = [99, 0, 5, 0, 0, 0, 0] });
                })
                .WithWords("en", words => words[160] = "Charm")
                .WithRoles(roles =>
                {
                    roles[0].WeaponSound = 47;
                    roles[5].DyingSound = 28;
                    roles[0].Equipment[5] = roles[5].Equipment[5] = 160;
                    roles[0].Hp = roles[5].Hp = 60;
                })
                .Build();

            // Process/instance 1: browse 5 slots, cancel without writing, then walk East and confirm save to Slot 2.
            using (var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "zh-Hans", saveDirectory: saveNs)))
            {
                await host.AwaitUpdates(1);
                AssertThat(host.Main.CurrentRecoverySlot).IsNull();
                AssertThat(host.Main.RoleLiveState!.GetField(0, 70)).IsEqual(47);
                AssertThat(host.Main.RoleLiveState.GetField(5, 74)).IsEqual(28);
                AssertThat(host.Main.RoleLiveState.Roles[0].Hp).IsEqual(65);
                AssertThat(host.Main.RoleLiveState.Roles[5].Hp).IsEqual(60);

                // Open MainMenu -> System -> Save -> browse Down to slot 2, slot 3 -> Escape cancel all the way
                host.Tap(Key.Escape);
                await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "MainMenu open");
                host.Tap(Key.Up); // wrap past the accessory page to System
                await host.WaitFor(() => host.Main.Menu is { } menu && menu.Entries[menu.SelectedEntry].Page == ExplorationMenuPage.System,
                    "System selected");
                host.Tap(Key.Enter);
                await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.SystemItems, "SystemItems open");
                host.Tap(Key.Enter);
                await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.SystemMenu, "SystemMenu Save open");
                AssertThat(host.Main.MenuView!.SystemItemLines.ToArray()).ContainsExactly("进度一", "进度二", "进度三", "进度四", "进度五");
                host.Tap(Key.Down);
                await host.WaitFor(() => host.Main.Menu?.SelectedSaveSlot == 2, "browse to slot 2");
                host.Tap(Key.Down);
                await host.WaitFor(() => host.Main.Menu?.SelectedSaveSlot == 3, "browse to slot 3");

                // Cancel without saving
                host.Tap(Key.Escape);
                await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.SystemItems, "back to SystemItems");
                host.Tap(Key.Escape);
                await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "back to MainMenu");
                host.Tap(Key.Escape);
                await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.Closed, "menu closed");

                AssertThat(host.Main.CurrentRecoverySlot).IsNull();
                for (int slot = 1; slot <= 5; slot++)
                    AssertThat(host.Main.SaveStorage!.SlotExists(slot)).IsFalse();

                // WaitFor can span multiple world ticks. Release on the first move, then check
                // that even a late poll sees the exact position we intend to save.
                uint? firstStepFrame = null;
                void ReleaseAfterFirstStep()
                {
                    if (firstStepFrame.HasValue || host.Main.Exploration!.Leader is { X: 160, Y: 112 }) return;
                    firstStepFrame = host.Main.Dynamic!.World.FrameNumber;
                    host.Release(Key.Right);
                }
                host.Main.UpdateCompleted += ReleaseAfterFirstStep;
                try
                {
                    host.Press(Key.Right);
                    await host.WaitFor(() => firstStepFrame is { } frame && host.Main.Dynamic!.World.FrameNumber != frame,
                        "walk east before saving and settle on the next world tick");
                }
                finally { host.Main.UpdateCompleted -= ReleaseAfterFirstStep; }
                AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration.Leader.Y)).IsEqual(((short)176, (short)120));

                // Save to Slot 2
                host.Tap(Key.Escape);
                await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "reopen MainMenu");
                host.Tap(Key.Enter); // System still selected
                await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.SystemItems, "reopen SystemItems");
                host.Tap(Key.Enter); // Save
                await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.SystemMenu, "reopen SystemMenu Save");
                host.Tap(Key.Up);
                await host.WaitFor(() => host.Main.Menu?.SelectedSaveSlot == 2, "select slot 2");
                host.Tap(Key.Enter);
                await host.WaitFor(() => host.Main.CurrentRecoverySlot == 2 && host.Main.SaveStorage!.SlotExists(2),
                    "slot 2 saved");

                AssertThat(host.Main.SaveStorage!.SlotExists(1)).IsFalse();
                AssertThat(host.Main.SaveStorage!.SlotExists(3)).IsFalse();
                // Stay on the same list across a digit boundary: four empty slots plus 10.
                for (int count = 2; count <= 10; count++)
                {
                    int before = host.UpdateCount;
                    host.Tap(Key.Enter);
                    await host.WaitFor(() => host.UpdateCount > before, "repeat save without closing the slot list");
                }
                AssertThat(host.Main.Menu!.Mode).IsEqual(ExplorationMenuMode.SystemMenu);
                AssertThat(host.Main.MenuView!.RenderedNumberDigitCount).IsEqual(6);
                // Make the counter distinct from both the slot number and this session's save count.
                var save = PlayerSaveJson.Decode(host.Main.SaveStorage.ReadSlot(2)!, host.Main.SaveContentIdentity!);
                AssertThat(save.SavedTimes).IsEqual(10);
                var frequent = new PlayerSaveV2(save.FormatVersion, 2, 12345, save.ContentIdentity,
                    save.Roles, save.PartyRoleIds, save.Inventory, save.Cash, save.World);
                AssertThat(host.Main.SaveStorage.WriteSlot(2, PlayerSaveJson.EncodeToUtf8(frequent)).Published).IsTrue();
                host.AssertHealthy();
            }

            // Fresh instance: starts at (160, 112), loads Slot 2 -> restores (176, 120), then corrupt Slot 3 load rejection preserves recovery slot 2.
            using (var host2 = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: saveNs)))
            {
                await host2.AwaitUpdates(1);
                AssertThat((host2.Main.Exploration!.Leader.X, host2.Main.Exploration.Leader.Y)).IsEqual(((short)160, (short)112));
                AssertThat(host2.Main.CurrentRecoverySlot).IsNull();

                host2.Tap(Key.Escape);
                await host2.WaitFor(() => host2.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "MainMenu for load");
                host2.Tap(Key.Up);
                await host2.WaitFor(() => host2.Main.Menu is { } menu && menu.Entries[menu.SelectedEntry].Page == ExplorationMenuPage.System,
                    "System selected for load");
                host2.Tap(Key.Enter);
                await host2.WaitFor(() => host2.Main.Menu?.Mode == ExplorationMenuMode.SystemItems, "SystemItems for load");
                host2.Tap(Key.Down);
                await host2.WaitFor(() => host2.Main.Menu?.SelectedSystemItem == 1, "Load selected in SystemItems");
                host2.Tap(Key.Enter);
                await host2.WaitFor(() => host2.Main.Menu?.Mode == ExplorationMenuMode.SystemMenu
                    && host2.Main.Menu.SystemIntent == ExplorationSystemIntent.Load, "SystemMenu Load");
                AssertThat(host2.Main.MenuView!.RenderedNumberDigitCount).IsEqual(9); // four zeroes plus 12345
                host2.Tap(Key.Down);
                await host2.WaitFor(() => host2.Main.Menu?.SelectedSaveSlot == 2, "select slot 2 for load");
                host2.Tap(Key.Enter);
                await host2.WaitFor(() => host2.Main.Menu?.Mode == ExplorationMenuMode.Closed
                    && host2.Main.CurrentRecoverySlot == 2, "slot 2 loaded");

                AssertThat((host2.Main.Exploration!.Leader.X, host2.Main.Exploration.Leader.Y)).IsEqual(((short)176, (short)120));
                AssertThat(host2.Main.WorldLoadFailureTerminal).IsFalse();

                AssertThat(host2.Main.RoleLiveState!.GetField(0, 70)).IsEqual(47);
                AssertThat(host2.Main.RoleLiveState.GetField(5, 74)).IsEqual(28);
                AssertThat(host2.Main.RoleLiveState.Roles[0].Hp).IsEqual(70);
                AssertThat(host2.Main.RoleLiveState.Roles[5].Hp).IsEqual(60);
                AssertThat(host2.Main.RoleLiveState.Roles[0].Statuses[7]).IsEqual(1200);
                AssertThat(host2.Main.RoleLiveState.Roles[5].Statuses[7]).IsEqual(1200);

                // Write corrupt JSON into Slot 3 -> attempting Load on Slot 3 must reject cleanly & preserve recoverySlot == 2
                File.WriteAllText(ProjectSettings.GlobalizePath(host2.Main.SaveStorage!.SlotPath(3)), "{not-valid-json");
                host2.Tap(Key.Escape);
                await host2.WaitFor(() => host2.Main.Menu?.Mode == ExplorationMenuMode.MainMenu, "MainMenu for corrupt load");
                host2.Tap(Key.Up);
                await host2.WaitFor(() => host2.Main.Menu is { } menu && menu.Entries[menu.SelectedEntry].Page == ExplorationMenuPage.System,
                    "System selected for corrupt load");
                host2.Tap(Key.Enter);
                await host2.WaitFor(() => host2.Main.Menu?.Mode == ExplorationMenuMode.SystemItems, "SystemItems for corrupt load");
                host2.Tap(Key.Down);
                await host2.WaitFor(() => host2.Main.Menu?.SelectedSystemItem == 1, "Load selected for corrupt load");
                host2.Tap(Key.Enter);
                await host2.WaitFor(() => host2.Main.Menu?.Mode == ExplorationMenuMode.SystemMenu
                    && host2.Main.Menu.SystemIntent == ExplorationSystemIntent.Load, "SystemMenu Load for corrupt slot");
                host2.Tap(Key.Down);
                await host2.WaitFor(() => host2.Main.Menu?.SelectedSaveSlot == 2, "select slot 2 before slot 3");
                host2.Tap(Key.Down);
                await host2.WaitFor(() => host2.Main.Menu?.SelectedSaveSlot == 3, "select corrupt slot 3");
                host2.Tap(Key.Enter);
                await host2.WaitFor(() => host2.Main.WorldLoadFailure is not null, "corrupt load rejected");

                AssertThat(host2.Main.CurrentRecoverySlot).IsEqual(2);
                AssertThat((host2.Main.Exploration!.Leader.X, host2.Main.Exploration.Leader.Y)).IsEqual(((short)176, (short)120));
                host2.AssertHealthy();
            }
        }
        finally
        {
            if (Directory.Exists(saveDisk))
                Directory.Delete(saveDisk, recursive: true);
        }
    }

    [TestCase(Timeout = 25000)]
    public async Task Defeat_without_recovery_slot_enters_closable_red_screen_terminal_and_never_retries()
    {
        string saveNs = $"user://t1-world-defeat-noslot-{Guid.NewGuid():N}";
        string saveDisk = ProjectSettings.GlobalizePath(saveNs);
        try
        {
            string commandsJson = """
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":"L0003","isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,3,0]}},
                  {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0003","op":"requestReload","next":"L0004","source":{"index":3,"opcode":78,"operands":[0,0,0]}},
                  {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
                ]
                """;
            using var fixture = SyntheticCampaignFixture.Create()
                .WithCommandsJson(commandsJson)
                .WithEventObject1Trigger(1)
                .WithRoles(roles =>
                {
                    roles[0].Hp = 1;
                    roles[0].MaxHp = 10;
                    roles[0].AttackStrength = 1;
                    roles[0].Defense = 0;
                    roles[0].Dexterity = 1;
                })
                .WithEnemies(enemies =>
                {
                    enemies[0].Health = 999;
                    enemies[0].AttackStrength = 200;
                    enemies[0].Dexterity = 200;
                })
                .Build();

            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: saveNs));
            await host.AwaitUpdates(1);
            AssertThat(host.Main.CurrentRecoverySlot).IsNull();

            // Trigger unwinnable battle
            host.Tap(Key.Enter);
            await host.WaitFor(() => host.Main.WorldBattle is not null, "battle started");

            // Defend until defeat triggers 0x004E requestReload without a recovery slot
            ulong deadline = Time.GetTicksMsec() + 15000u;
            while (!host.Main.WorldLoadFailureTerminal)
            {
                host.AssertHealthy();
                AssertThat(Time.GetTicksMsec() < deadline).IsTrue();
                if (host.Main.WorldBattleMode == Pal.Game.Battle.StoryBattlePresentation.AttackMenu)
                    host.Main.WorldBattle!.SelectDefend(0);
                await host.AwaitUpdates(1);
            }

            AssertThat(host.Main.WorldLoadFailureTerminal).IsTrue();
            AssertThat(host.Main.WorldLostReloadFailure).IsEqual("no-current-slot");
            AssertThat(host.Main.WorldLostReloadDiagnostics).IsEqual(1);

            // Wait several more updates: must stay closable and NEVER retry reload
            await host.AwaitUpdates(4);
            AssertThat(host.Main.WorldLostReloadDiagnostics).IsEqual(1);
            AssertThat(host.Main.WorldLoadFailureTerminal).IsTrue();
            host.AssertHealthy();
        }
        finally
        {
            if (Directory.Exists(saveDisk))
                Directory.Delete(saveDisk, recursive: true);
        }
    }

    [TestCase(Timeout = 25000)]
    public async Task Menu_is_unreachable_during_dialogue_and_battle_until_exploration_resumes()
    {
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObject1Trigger(1)
            .Build();

        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en"));
        await host.AwaitUpdates(1);

        // Trigger dialogue
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance,
            "dialogue active");

        // Escape during dialogue must NOT open MainMenu
        host.Tap(Key.Escape);
        await host.AwaitUpdates(1);
        AssertThat(host.Main.Menu is null || host.Main.Menu.Mode == ExplorationMenuMode.Closed).IsTrue();

        // Advance dialogue -> enters battle
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.WorldBattle is not null && host.Main.WorldBattleMode == Pal.Game.Battle.StoryBattlePresentation.AttackMenu,
            "battle attack menu");

        // Escape during battle must NOT open exploration MainMenu
        host.Tap(Key.Escape);
        await host.AwaitUpdates(1);
        AssertThat(host.Main.Menu is null || host.Main.Menu.Mode == ExplorationMenuMode.Closed).IsTrue();

        // Win battle cleanly (Attack enemy slot 0)
        host.Main.WorldBattle!.SelectAttack(0, 0);
        await host.WaitFor(() => host.Main.WorldBattlesCompleted == 1 && !host.Main.WorldBattleActive
            && host.Main.Dynamic?.Phase == Pal.Core.Events.DynamicEventPhase.Exploring
            && host.Main.Dynamic?.Trigger is null,
            "battle won and returned to exploration");
        await host.AwaitUpdates(1);

        // Now Escape MUST open MainMenu
        host.Tap(Key.Escape);
        await host.WaitFor(() => host.Main.Menu?.Mode == ExplorationMenuMode.MainMenu,
            "MainMenu opens once exploration resumes");
        host.AssertHealthy();
    }

    [TestCase("zh-Hans", Timeout = 25000)]
    [TestCase("en", Timeout = 25000)]
    public async Task Shop_empty_bag_sell_and_localized_buy_operate_through_formal_world_host(string language)
    {
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"changeCash","amount":300,"to":"L0000","next":"L0002","source":{"index":1,"opcode":30,"operands":[300,0,0]}},
              {"label":"L0002","op":"showSellMenu","next":"L0003","source":{"index":2,"opcode":39,"operands":[0,0,0]}},
              {"label":"L0003","op":"showBuyMenu","storeId":1,"next":"L0004","source":{"index":3,"opcode":38,"operands":[1,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObject1Trigger(1)
            .Build();

        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: language));
        await host.AwaitUpdates(1);

        // Trigger script: +300 cash -> empty-bag sell menu
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.Shop is not null && host.Main.Shop.Mode == ExplorationShopMode.SellList,
            "empty-bag sell shop opened");
        AssertThat(host.Main.WorldCash!.Cash).IsEqual(300);
        AssertThat(host.Main.ShopView).IsNotNull();

        // Exit empty-bag sell menu -> transitions to buy menu (Store 1: item 101 price 100)
        host.Tap(Key.Escape);
        await host.WaitFor(() => host.Main.Shop is not null && host.Main.Shop.Mode == ExplorationShopMode.BuyList,
            "buy shop opened");

        // Buy 1x item 101 (costs 100 -> cash 200, bag has item 101): Enter opens BuyConfirm (starts at No), Down selects Yes, Enter confirms
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.Shop?.Mode == ExplorationShopMode.BuyConfirm, "buy confirm opened");
        host.Tap(Key.Down);
        await host.WaitFor(() => host.Main.Shop?.ConfirmIndex == 1, "buy confirm yes selected");
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.WorldCash!.Cash == 200, "item bought");
        AssertThat(host.Main.WorldInventory!.Slots.Where(s => s.ItemId == 101).Sum(s => s.Amount)).IsEqual(1);

        // Exit buy menu -> returns to exploration
        host.Tap(Key.Escape);
        await host.WaitFor(() => host.Main.Shop is null || host.Main.Shop.Mode == ExplorationShopMode.Closed, "shop closed");
        host.AssertHealthy();
    }
}
