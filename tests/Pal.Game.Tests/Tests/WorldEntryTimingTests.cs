using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldEntryTimingTests
{
    [TestCase(2, 1, 3, 0, 192, Timeout = 20000)]
    [TestCase(1, 0, 1, 65535, 200, Timeout = 20000)]
    [TestCase(0, 65535, 3, 65534, 192, Timeout = 20000)]
    public async Task Entry_chase_uses_the_multiplier_before_decrementing_the_word(
        int cycles, int firstCycles, int firstRange, int secondCycles, int secondX)
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithScenes(s => s[0] = s[0] with { WScriptOnEnter = 1 })
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 208, Y = 128, State = 1, AutoEntry = 4 })
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"speedUpEnemyChasing","cycles":{{{cycles}}},"next":"L0002","source":{"index":1,"opcode":99,"operands":[{{{cycles}}},0,0]}},
                  {"label":"L0002","op":"end","mode":"advance","next":"L0003","source":{"index":2,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0004","op":"chasePlayer","chaseRange":1,"speed":4,"floating":1,"next":"L0005","source":{"index":4,"opcode":76,"operands":[1,4,1]}},
                  {"label":"L0005","op":"chasePlayer","chaseRange":1,"speed":4,"floating":1,"next":"L0006","source":{"index":5,"opcode":76,"operands":[1,4,1]}},
                  {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        string saves = $"user://entry-{fixture.Guid}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves));
            var world = host.Main.Dynamic!.World;
            AssertThat((world.FrameNumber, world.ChaseSpeedChangeCycles)).IsEqual((0u, 0));
            var samples = new List<(uint Frame, int Cycles, int Range, int Entry, int X, int Y)>();
            void Capture()
            {
                var npc = world.Objects[1];
                samples.Add((world.FrameNumber, world.ChaseSpeedChangeCycles, world.ChaseRange, npc.AutoEntry, npc.X, npc.Y));
            }
            host.Main.UpdateCompleted += Capture;
            try { await host.WaitFor(() => world.FrameNumber >= 2, "two chase frames"); }
            finally { host.Main.UpdateCompleted -= Capture; }
            host.AssertHealthy();
            AssertThat(samples[0]).IsEqual((1u, firstCycles, firstRange, 5, 200, 124));
            AssertThat(samples.Find(s => s.Frame != samples[0].Frame))
                .IsEqual((2u, secondCycles, cycles == 0 ? 3 : 1, 6, secondX, secondX == 192 ? 120 : 124));
        }
        finally { DeleteSaves(saves); }
    }

    [TestCase(0, 1, 6, 1, true, Timeout = 20000)]
    [TestCase(2, 1, 6, -1, true, Timeout = 20000)]
    [TestCase(1, 65535, 6, 1, true, Timeout = 20000)]
    [TestCase(1, 1, 6, -1, true, Timeout = 20000)]
    [TestCase(1, 65535, 6, -1, false, Timeout = 20000)]
    [TestCase(0, 65535, 25, 1, true, Timeout = 20000)]
    [TestCase(0, 65535, 25, -1, false, Timeout = 20000)]
    public async Task Entry_and_auto_reload_finish_the_same_frame_before_the_next_search(
        int entry, int scene, int firstAuto, int vanish, bool held)
    {
        using var fixture = Campaign(entry, scene, firstAuto, 9, held ? 176 : 112, held ? 120 : 104, vanish);
        string saves = $"user://entry-{fixture.Guid}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves));
            var main = host.Main;
            var samples = new List<Sample>();
            void Capture() => samples.Add(Observe(host));
            main.UpdateCompleted += Capture;
            try
            {
                if (held) host.Press(Key.Right);
                await host.WaitFor(() => main.Dynamic!.World.FrameNumber >= 2, "first two exploration frames");
            }
            finally
            {
                main.UpdateCompleted -= Capture;
                if (held) host.Release(Key.Right);
            }
            var first = samples[0];
            var second = samples.First(s => s.Frame != first.Frame);
            int reloads = scene == 65535 ? 1 : 0;
            foreach (var s in new[] { first, second })
            {
                AssertThat((s.Entering, s.PendingMap, s.OnEnter)).IsEqual((false, false, entry == 0 ? 0 : 3));
                AssertThat((s.TableMap, s.ActiveMap, s.Reloads, s.Switches))
                    .IsEqual((entry == 1 || firstAuto == 25 ? 2 : 1, 1 + reloads, reloads, 0));
                AssertThat((s.Vanish, s.FirstAuto)).IsEqual((0, firstAuto + 1));
            }
            AssertThat((first.Frame, first.Cycles, first.Cash, first.Touch)).IsEqual((1u, firstAuto == 6 ? 0 : 65535, 0u, 15));
            AssertThat((second.Frame, second.Cycles, second.Cash, second.Touch))
                .IsEqual((2u, firstAuto == 6 ? 65535 : 65534, held ? 0u : 1u, held ? 15 : 18));
            AssertThat(first.Npc).IsEqual(held ? (10, 192, 128) : (10, 128, 112));
            AssertThat(second.Npc).IsEqual(held ? (11, 208, 136) : (11, 144, 120));
            AssertThat(first.Leader).IsEqual(held ? (176, 120, 3) : (160, 112, 0));
            AssertThat(second.Leader).IsEqual(held ? (192, 128, 3) : (160, 112, 0));
            await SearchOnce(host, held ? 10u : 11u);
            AssertThat(main.WorldMapReloads).IsEqual(reloads);
        }
        finally { DeleteSaves(saves); }
    }

    [TestCase(1, 0, 65535, 65534, Timeout = 25000)]
    [TestCase(0, 65535, 65534, 65533, Timeout = 25000)]
    public async Task Title_load_preserves_the_saved_word_and_resumes_without_running_the_revisit_entry(
        int cycles, int saved, int next, int after)
    {
        using var fixture = Campaign(2, 1, 6, 8, 160, 112, 0, cycles, touch: false);
        string saves = $"user://entry-{fixture.Guid}";
        try
        {
            using (var initial = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves)))
            {
                // Escape opens the menu at the tail of the first update, before a second tick is due.
                var slot = await WorldScriptWordSaveTests.Save(initial, fixture);
                var npc = slot.World.Objects.Single(o => o.ObjectId == 2);
                AssertThat((slot.World.ChaseSpeedChangeCycles, slot.World.ChaseRange)).IsEqual((saved, cycles == 0 ? 3 : 1));
                AssertThat((npc.AutoEntry, npc.X, npc.Y)).IsEqual((9, 176, 120));
                AssertThat(initial.Main.Dynamic!.World.ChaseSpeedChangeCycles).IsEqual(saved);
            }
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves, titleMenu: true));
            var main = host.Main;
            var original = main.Dynamic;
            var samples = new List<(bool Replaced, Sample State)>();
            bool held = false;
            void Capture()
            {
                bool replaced = main.Dynamic is not null && main.Dynamic != original;
                samples.Add((replaced, Observe(host)));
                // The title helper can resume after the restored world's first tick.
                if (!replaced || held) return;
                held = true;
                host.Press(Key.Right);
            }
            main.UpdateCompleted += Capture;
            try
            {
                await WorldScriptWordSaveTests.LoadFromTitle(host);
                await host.WaitFor(() => main.Dynamic!.World.FrameNumber >= 2, "two restored exploration frames");
            }
            finally
            {
                main.UpdateCompleted -= Capture;
                if (held) host.Release(Key.Right);
            }
            var restored = samples.First(s => s.Replaced).State;
            AssertThat((restored.Frame, restored.Cycles, restored.OnEnter, restored.Entering)).IsEqual((0u, saved, 3, false));
            AssertThat(restored.Npc).IsEqual((9, 176, 120));
            var first = samples.First(s => s.Replaced && s.State.Frame != restored.Frame).State;
            var second = samples.First(s => s.State.Frame > first.Frame).State;
            AssertThat((first.Frame, first.Cycles, first.OnEnter, first.Cash)).IsEqual((1u, next, 3, 0u));
            AssertThat((second.Frame, second.Cycles, second.OnEnter, second.Cash)).IsEqual((2u, after, 3, 0u));
            AssertThat((first.Range, second.Range)).IsEqual(cycles == 0 ? (3, 3) : (1, 1));
            AssertEastSteps(first, second);
            await SearchOnce(host, 10u);
            AssertThat((main.WorldSceneSwitches, main.WorldMapReloads)).IsEqual((0, 0));
        }
        finally { DeleteSaves(saves); }
    }

    [TestCase(Timeout = 25000)]
    public async Task Revisit_runs_the_saved_entry_once_and_only_after_the_scene_commit()
    {
        using var fixture = Campaign(2, 1, 0, 0, 176, 120, 0, revisit: true);
        string saves = $"user://entry-{fixture.Guid}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves));
            var main = host.Main;
            var world = main.Dynamic!.World;
            var samples = new List<Sample>();
            uint? committed = null;
            bool held = false;
            void Capture()
            {
                var state = Observe(host);
                samples.Add(state);
                // WaitFor can resume after the first revisit tick. Hold Right for exactly the next two world frames.
                if (committed is null && state.Switches == 2 && world.SceneId == 1)
                {
                    committed = state.Frame;
                    held = true;
                    host.Press(Key.Right);
                }
                else if (held && state.Frame >= committed + 2)
                {
                    held = false;
                    host.Release(Key.Right);
                }
            }
            main.UpdateCompleted += Capture;
            try
            {
                await host.WaitFor(() => world.FrameNumber > 0, "initial entry");
                host.Tap(Key.Enter);
                await host.WaitFor(() => world.SceneId != 1 && !world.EnteringScene, "visit second scene");
                host.Tap(Key.Enter);
                await host.WaitFor(() => committed.HasValue, "return commit");
                await host.WaitFor(() => !held, "two frames after return");
            }
            finally
            {
                main.UpdateCompleted -= Capture;
                if (held) host.Release(Key.Right);
            }
            AssertThat((samples[0].Frame, samples[0].OnEnter, samples[0].Cash)).IsEqual((1u, 3, 0u));
            int returned = samples.FindIndex(s => s.Switches > 1);
            var commit = samples[returned];
            AssertThat((commit.Switches, commit.Entering, commit.OnEnter, commit.Cash)).IsEqual((2, true, 3, 0u));
            AssertThat(commit.Npc).IsEqual((9, 176, 120));
            AssertThat((commit.Frame, commit.Cycles)).IsEqual((samples[returned - 1].Frame, samples[returned - 1].Cycles));
            var first = samples.First(s => s.Frame > commit.Frame);
            var second = samples.First(s => s.Frame > first.Frame);
            AssertThat((first.Frame, first.Cycles, first.OnEnter, first.Cash)).IsEqual((commit.Frame + 1, commit.Cycles - 1, 5, 100u));
            AssertThat((second.Frame, second.Cycles, second.OnEnter, second.Cash)).IsEqual((commit.Frame + 2, commit.Cycles - 2, 5, 100u));
            AssertEastSteps(first, second);
            await SearchOnce(host, 110u);
            AssertThat((main.WorldSceneSwitches, main.WorldMapReloads)).IsEqual((2, 0));
        }
        finally { DeleteSaves(saves); }
    }

    private static void AssertEastSteps(Sample first, Sample second)
    {
        AssertThat(first.Npc).IsEqual((10, 192, 128));
        AssertThat(second.Npc).IsEqual((11, 208, 136));
        AssertThat(first.Leader).IsEqual((176, 120, 3));
        AssertThat(second.Leader).IsEqual((192, 128, 3));
    }

    private static async Task SearchOnce(WorldBoundaryHost host, uint expectedCash)
    {
        var session = host.Main.Dynamic!;
        var world = session.World;
        uint start = world.FrameNumber;
        var samples = new List<Sample>();
        void Capture() => samples.Add(Observe(host));
        host.Main.UpdateCompleted += Capture;
        try
        {
            host.Tap(Key.Enter);
            await host.WaitFor(() => world.FrameNumber >= start + 2, "search and return to exploration");
        }
        finally { host.Main.UpdateCompleted -= Capture; }
        host.AssertHealthy();
        var search = samples.First(s => s.Frame != start);
        AssertThat((search.Frame, search.Cash)).IsEqual((start + 1, expectedCash));
        AssertThat((world.Objects[1].TriggerEntry, host.Main.WorldCash!.Cash, session.BlocksSceneUpdates))
            .IsEqual((14, expectedCash, false));
    }

    private readonly record struct Sample(uint Frame, int Cycles, int Range, int OnEnter, bool Entering,
        bool PendingMap, int TableMap, int ActiveMap, int Reloads, int Switches, uint Cash,
        int Vanish, int FirstAuto, int Touch, (int Entry, int X, int Y) Npc, (int X, int Y, int Direction) Leader);

    private static Sample Observe(WorldBoundaryHost host)
    {
        var main = host.Main;
        var world = main.Dynamic!.World;
        var first = world.AllObjects[0];
        var npc = world.AllObjects[1];
        return new(world.FrameNumber, world.ChaseSpeedChangeCycles, world.ChaseRange, world.Scenes[1].OnEnter,
            world.EnteringScene, world.PendingMapReload != null, world.Scenes[1].MapId, main.ActiveScene!.MapId,
            main.WorldMapReloads, main.WorldSceneSwitches, main.WorldCash!.Cash, first.VanishTime, first.AutoEntry,
            first.TriggerEntry, (npc.AutoEntry, npc.X, npc.Y), (world.Leader.X, world.Leader.Y, world.Leader.Direction));
    }

    private static SyntheticCampaignFixture Campaign(int entry, int scene, int firstAuto, int npcAuto,
        int x, int y, int vanish, int cycles = 1, bool revisit = false, bool touch = true) => SyntheticCampaignFixture.Create()
        .WithScenes(s => s[0] = s[0] with { WScriptOnEnter = entry })
        .WithAdditionalScene(new(2, 2, WEventObjectIndex: 2, NextEventObjectIndex: 3, SpriteIds: [10, 11]))
        .WithEventObjects(
            new() { OwnerId = 1, X = revisit ? 144 : 160, Y = revisit ? 120 : 112, State = 1, VanishTime = vanish,
                AutoEntry = firstAuto, TriggerMode = revisit ? 1 : touch ? 4 : 0, TriggerEntry = revisit ? 19 : 15,
                SpriteId = 10, SpriteFrames = 1 },
            new() { OwnerId = 2, X = x, Y = y, State = 1, AutoEntry = npcAuto, TriggerMode = 1, TriggerEntry = 12, SpriteId = 11, SpriteFrames = 3 },
            new() { OwnerId = 3, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 23, SpriteId = 10, SpriteFrames = 1 })
        .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"changeSceneMap","sceneId":{{{scene}}},"mapNum":2,"next":"L0002","source":{"index":1,"opcode":153,"operands":[{{{scene}}},2,0]}},
              {"label":"L0002","op":"end","mode":"advance","next":"L0003","source":{"index":2,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0003","op":"changeCash","amount":100,"to":"L0000","next":"L0004","source":{"index":3,"opcode":30,"operands":[100,0,0]}},
              {"label":"L0004","op":"end","mode":"advance","next":"L0005","source":{"index":4,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":"L0006","source":{"index":5,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0006","op":"speedUpEnemyChasing","cycles":{{{cycles}}},"next":"L0007","source":{"index":6,"opcode":99,"operands":[{{{cycles}}},0,0]}},
              {"label":"L0007","op":"end","mode":"keep","next":"L0008","source":{"index":7,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0008","op":"walkNpcStep","eventObjectId":2,"xOffset":16,"yOffset":8,"next":"L0009","source":{"index":8,"opcode":108,"operands":[2,16,8]}},
              {"label":"L0009","op":"walkNpcStep","eventObjectId":2,"xOffset":16,"yOffset":8,"next":"L000A","source":{"index":9,"opcode":108,"operands":[2,16,8]}},
              {"label":"L000A","op":"walkNpcStep","eventObjectId":2,"xOffset":16,"yOffset":8,"next":"L000B","source":{"index":10,"opcode":108,"operands":[2,16,8]}},
              {"label":"L000B","op":"end","mode":"keep","next":"L000C","source":{"index":11,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000C","op":"changeCash","amount":10,"to":"L0000","next":"L000D","source":{"index":12,"opcode":30,"operands":[10,0,0]}},
              {"label":"L000D","op":"end","mode":"advance","next":"L000E","source":{"index":13,"opcode":1,"operands":[0,0,0]}},
              {"label":"L000E","op":"end","mode":"keep","next":"L000F","source":{"index":14,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000F","op":"changeCash","amount":1,"to":"L0000","next":"L0010","source":{"index":15,"opcode":30,"operands":[1,0,0]}},
              {"label":"L0010","op":"moveObject","eventObjectId":1,"xOffset":64,"yOffset":32,"next":"L0011","source":{"index":16,"opcode":125,"operands":[1,64,32]}},
              {"label":"L0011","op":"end","mode":"advance","next":"L0012","source":{"index":17,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0012","op":"end","mode":"keep","next":"L0013","source":{"index":18,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0013","op":"setAutoEntry","eventObjectId":2,"entry":9,"next":"L0014","source":{"index":19,"opcode":36,"operands":[2,9,0]}},
              {"label":"L0014","op":"changeScene","sceneId":2,"next":"L0015","source":{"index":20,"opcode":89,"operands":[2,0,0]}},
              {"label":"L0015","op":"end","mode":"advance","next":"L0016","source":{"index":21,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0016","op":"end","mode":"keep","next":"L0017","source":{"index":22,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0017","op":"changeScene","sceneId":1,"next":"L0018","source":{"index":23,"opcode":89,"operands":[1,0,0]}},
              {"label":"L0018","op":"end","mode":"keep","next":"L0019","source":{"index":24,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0019","op":"changeSceneMap","sceneId":65535,"mapNum":2,"next":"L001A","source":{"index":25,"opcode":153,"operands":[65535,2,0]}},
              {"label":"L001A","op":"end","mode":"keep","next":null,"source":{"index":26,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();

    private static void DeleteSaves(string saves)
    {
        string path = ProjectSettings.GlobalizePath(saves);
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }
}
