using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Game.Cutscene;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldScriptWordSaveTests
{
    [TestCase(7, 80, false, 80, 50, 80, 43, Timeout = 25000)]
    [TestCase(8, 30, false, 100, 30, 93, 30, Timeout = 25000)]
    [TestCase(7, 80, true, 100, 50, 93, 43, Timeout = 25000)]
    [TestCase(8, 30, true, 100, 50, 93, 43, Timeout = 25000)]
    public async Task Lowering_one_maximum_preserves_both_current_words_until_the_next_vital_change(
        int field, int lowered, bool restore, int maxHp, int maxMp, int nextHp, int nextMp)
    {
        int final = restore ? (field == 7 ? 100 : 50) : lowered;
        using var fixture = SyntheticCampaignFixture.Create()
            .WithEventObject1Trigger(restore ? 1 : 2)
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"setPlayerStat","field":{{{field}}},"value":{{{lowered}}},"roleOperand":1,"next":"L0002","source":{"index":1,"opcode":26,"operands":[{{{field}}},{{{lowered}}},1]}},
                  {"label":"L0002","op":"setPlayerStat","field":{{{field}}},"value":{{{final}}},"roleOperand":1,"next":"L0003","source":{"index":2,"opcode":26,"operands":[{{{field}}},{{{final}}},1]}},
                  {"label":"L0003","op":"end","mode":"advance","next":"L0004","source":{"index":3,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0004","op":"changeHpMp","scope":1,"amount":-7,"next":"L0005","source":{"index":4,"opcode":29,"operands":[1,65529,0]}},
                  {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        string saves = $"user://role-word-{Guid.NewGuid():N}";
        try
        {
            using (var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves)))
            {
                await host.AwaitUpdates(1);
                await Search(host, () => host.Main.Dynamic!.World.Objects[0].TriggerEntry == 4);
                var role = host.Main.RoleLiveState!.Roles[0];
                AssertThat((role.Hp, role.MaxHp, role.Mp, role.MaxMp)).IsEqual((100, maxHp, 50, maxMp));
                var saved = (await Save(host, fixture)).Roles[0];
                AssertThat((saved.Hp, saved.MaxHp, saved.Mp, saved.MaxMp)).IsEqual((100, maxHp, 50, maxMp));
            }

            using var cold = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves, titleMenu: true));
            await LoadFromTitle(cold);
            var roles = cold.Main.RoleLiveState!.Roles;
            var loaded = roles[0];
            AssertThat((loaded.Hp, loaded.MaxHp, loaded.Mp, loaded.MaxMp)).IsEqual((100, maxHp, 50, maxMp));
            await Search(cold, () => roles[0].Hp != 100);
            AssertThat((roles[0].Hp, roles[0].Mp)).IsEqual((nextHp, nextMp));
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    [TestCase(160, 1, 0, 93, Timeout = 25000)]
    [TestCase(160, 1, 3, 86, Timeout = 25000)]
    [TestCase(599, 4, 65535, 100, Timeout = 25000)]
    public async Task Object_word_survives_reopen_and_explicit_zero_disables_the_equipment_script(
        int objectId, int slot, int value, int loadedHp)
    {
        using var fixture = ObjectCampaign(objectId, slot, value);
        string saves = $"user://object-word-{Guid.NewGuid():N}";
        try
        {
            using (var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves)))
            {
                await host.AwaitUpdates(1);
                await Search(host, () => host.Main.Dynamic!.World.Objects[0].TriggerEntry == 3);
                AssertThat(host.Main.Dynamic!.World.ObjectScripts[(objectId, slot)]).IsEqual(value);
                AssertThat(host.Main.RoleLiveState!.Roles[0].Hp).IsEqual(objectId == 160 ? 93 : 100);
                var saved = await Save(host, fixture);
                AssertThat(saved.World.ObjectScripts.Single(s => s.ObjectId == objectId && s.SlotIndex == slot).Entry)
                    .IsEqual(value);
            }

            using var cold = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves, titleMenu: true));
            await LoadFromTitle(cold);
            var overrides = cold.Main.Dynamic!.World.ObjectScripts;
            AssertThat(overrides[(objectId, slot)]).IsEqual(value);
            AssertThat(cold.Main.WorldManifest!.ObjectTable.GetScriptSlot(objectId, slot, overrides)).IsEqual(value);
            var roles = cold.Main.RoleLiveState!.Roles;
            AssertThat(roles[0].Hp).IsEqual(loadedHp);
            await Search(cold, () => roles[0].Hp != loadedHp);
            AssertThat(roles[0].Hp).IsEqual(loadedHp - 7);
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    private static SyntheticCampaignFixture ObjectCampaign(int id, int slot, int value) =>
        SyntheticCampaignFixture.Create()
            .WithObjects(objects =>
            {
                objects.Add(new() { ObjectId = 160, View = "item", RawWords = [0, 0, 0, 3, 0, 0, 66] });
                objects.Add(new() { ObjectId = 599, View = "undetermined", RawWords = new int[7] });
            })
            .WithWords("en", words => words[160] = "Cap")
            .WithRoles(roles => { if (id == 160) roles[0].Equipment[0] = 160; })
            .WithEventObject1Trigger(1)
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"setObjectScript","objectId":{{{id}}},"value":{{{value}}},"slotIndex":{{{slot}}},"next":"L0002","source":{"index":1,"opcode":144,"operands":[{{{id}}},{{{value}}},{{{slot}}}]}},
                  {"label":"L0002","op":"end","mode":"advance","next":"L0003","source":{"index":2,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0003","op":"changeHp","scope":1,"amount":-7,"next":"L0004","source":{"index":3,"opcode":27,"operands":[1,65529,0]}},
                  {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();

    private static async Task Search(WorldBoundaryHost host, Func<bool> changed)
    {
        host.Tap(Key.Enter);
        await host.WaitFor(() => changed() && host.Main.Dynamic is { Trigger: null, BlocksSceneUpdates: false },
            "investigation completed and exploration resumed");
        host.AssertHealthy();
    }

    private static async Task Press(WorldBoundaryHost host, Key key)
    {
        host.Tap(key);
        await host.AwaitUpdates(1);
        host.AssertHealthy();
    }

    internal static async Task SelectFirstSaveSlot(WorldBoundaryHost host)
    {
        await Press(host, Key.Escape);
        await Press(host, Key.Up);
        await Press(host, Key.Enter);
        await Press(host, Key.Enter);
        AssertThat(host.Main.Menu!.SystemIntent).IsEqual(ExplorationSystemIntent.Save);
        AssertThat(host.Main.Menu.SelectedSaveSlot).IsEqual(1);
    }

    internal static async Task<PlayerSaveV2> Save(WorldBoundaryHost host, SyntheticCampaignFixture fixture)
    {
        await SelectFirstSaveSlot(host);
        await Press(host, Key.Enter);
        AssertThat(host.Main.SaveStorage!.SlotExists(1)).IsTrue();
        return PlayerSaveJson.Decode(host.Main.SaveStorage.ReadSlot(1)!, fixture.SourceIdentity);
    }

    internal static async Task OpenTitleMenu(WorldBoundaryHost host)
    {
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.IntroTitleSplash, "title splash");
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.MainMenu, "title menu");
    }

    internal static async Task LoadFromTitle(WorldBoundaryHost host, Func<Task>? onLoaded = null)
    {
        await OpenTitleMenu(host);
        host.Tap(Key.Down);
        await host.WaitFor(() => host.Main.TitleMenuSnapshot!.SelectedOption == TitleMenuOption.LoadGame, "load game");
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.LoadSlotSelect, "title slots");
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing
            || host.Main.TitleMenuSnapshot.LastLoadError is not null, "title load result");
        AssertThat(host.Main.TitleMenuSnapshot!.LastLoadError).IsNull();
        AssertThat(host.Main.CurrentRecoverySlot).IsEqual(1);
        host.AssertHealthy();
        // Enter the restored scene directly, before returning control through a Task continuation.
        if (onLoaded is not null) await onLoaded();
    }
}
