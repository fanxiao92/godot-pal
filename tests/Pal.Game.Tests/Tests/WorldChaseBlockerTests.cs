using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Exploration;
using Pal.Core.Save;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;
using static Pal.Game.Tests.WorldScriptWordSaveTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldChaseBlockerTests
{
    [TestCase(false, false, Timeout = 20000)]
    [TestCase(false, true, Timeout = 20000)]
    [TestCase(true, false, Timeout = 20000)]
    [TestCase(true, true, Timeout = 20000)]
    public async Task First_chase_reads_the_new_or_restored_window(bool restored, bool floating)
    {
        using var fixture = Campaign(restored, floating);
        string saves = $"user://chase-window-{Guid.NewGuid():N}";
        try
        {
            if (restored) await PrepareSlot(fixture, saves);
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves, titleMenu: restored));
            if (restored)
            {
                await CheckRestored(host, floating);
                return;
            }
            var world = host.Main.Dynamic!.World;
            AssertThat(world.EnteringScene).IsTrue();
            AssertThat(world.Objects[0].State).IsEqual(2);
            AssertThat(world.Objects[1].AutoEntry).IsEqual(2);
            int publications = 0;
            void Observe() => publications++;
            world.WorldChanged += Observe;
            try { await host.WaitFor(() => world.Objects[1].AutoEntry != 2, "first 004C"); }
            finally { world.WorldChanged -= Observe; }
            AssertThat(publications).IsEqual(1);
            await CheckOutcome(host, !floating, (96, 80));
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    [TestCase("snap", false, Timeout = 20000)]
    [TestCase("snap", true, Timeout = 20000)]
    [TestCase("step", false, Timeout = 20000)]
    [TestCase("chase", false, Timeout = 20000)]
    public async Task Earlier_auto_moves_before_the_first_chase_draw(string move, bool floating)
    {
        using var fixture = Campaign(false, floating, move);
        await WorldNestedAutoWaitTests.Run(fixture, async host =>
        {
            var world = host.Main.Dynamic!.World;
            await host.WaitFor(() => world.FrameNumber >= 1, "ordinary preparation frame");
            var blocker = world.Objects[0];
            AssertThat(world.FrameNumber).IsEqual(1u);
            AssertThat((blocker.X, blocker.Y, blocker.AutoEntry)).IsEqual(move == "snap" ? (464, 312, 11) : (456, 292, 11));
            AssertThat(world.Objects[1].AutoEntry).IsEqual(2);
            await host.WaitFor(() => world.FrameNumber >= 2, "first chase after movement");
            AssertThat(world.FrameNumber).IsEqual(2u);
            AssertThat((blocker.X, blocker.Y, blocker.AutoEntry)).IsEqual(move == "step" ? (460, 294, 12) : (464, 296, 12));
            AssertThat(((int)world.Leader.X, (int)world.Leader.Y)).IsEqual((512, 320));
            AssertThat(host.Main.Dynamic.BlocksSceneUpdates).IsFalse();
            await CheckOutcome(host, !floating, (448, 288));
        });
    }

    [TestCase(false, Timeout = 20000)]
    [TestCase(true, Timeout = 20000)]
    public async Task Offscreen_restoration_controls_the_visible_marker(bool floating)
    {
        using var fixture = Campaign(false, floating, "restore");
        await WorldNestedAutoWaitTests.Run(fixture, async host =>
        {
            var world = host.Main.Dynamic!.World;
            var blocker = world.Objects[0];
            var chaser = world.Objects[1];
            await host.WaitFor(() => world.FrameNumber >= 1, "vanish countdown reached zero");
            AssertThat((world.FrameNumber, blocker.State, blocker.VanishTime, chaser.AutoEntry)).IsEqual((1u, -2, 0, 2));
            await host.WaitFor(() => world.FrameNumber >= 2, "offscreen blocker restored before the chase");
            AssertThat((world.FrameNumber, blocker.X, blocker.Y, blocker.State)).IsEqual((2u, 688, 328, 2));
            AssertThat((chaser.X, chaser.Y, chaser.AutoEntry)).IsEqual(floating ? (696, 332, 3) : (704, 336, 3));
            AssertThat(host.Main.WorldRenderPlan!.Commands.Any(c => c.Source == SceneDrawSource.Object && c.ObjectId == 2)).IsFalse();
            await CheckMarker(host, !floating);
        });
    }

    private static async Task PrepareSlot(SyntheticCampaignFixture fixture, string saves)
    {
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves));
        await host.WaitFor(() => host.Main.Dynamic!.World.Objects[1].AutoEntry == 9, "save preparation");
        var saved = await Save(host, fixture);
        AssertThat(saved.World.Objects.Single(o => o.ObjectId == 1).State).IsEqual(2);
        // Arm just the first auto in the same synthetic slot, without racing the menu against a frame.
        var slot = JsonNode.Parse(PlayerSaveJson.EncodeToUtf8(saved))!;
        slot["world"]!["objects"]!.AsArray().Single(o => o!["objectId"]!.GetValue<int>() == 2)!["autoEntry"] = 2;
        var armed = PlayerSaveJson.Decode(System.Text.Encoding.UTF8.GetBytes(slot.ToJsonString()), fixture.SourceIdentity);
        var storage = host.Main.SaveStorage!;
        AssertThat(storage.WriteSlot(1, PlayerSaveJson.EncodeToUtf8(armed)).Published).IsTrue();
        var reopened = PlayerSaveJson.Decode(storage.ReadSlot(1)!, fixture.SourceIdentity).World;
        var blocker = reopened.Objects.Single(o => o.ObjectId == 1);
        var owner = reopened.Objects.Single(o => o.ObjectId == 2);
        AssertThat(((int)reopened.Leader.X, (int)reopened.Leader.Y)).IsEqual((512, 320));
        AssertThat((blocker.X, blocker.Y, blocker.State)).IsEqual((464, 296, 2));
        AssertThat((owner.X, owner.Y, owner.AutoEntry)).IsEqual((448, 288, 2));
    }

    private sealed record Sample(uint Frame, bool Entering, (int X, int Y, int State) Blocker,
        (int X, int Y, int Entry) Owner, (int X, int Y, int State) Marker, StaticScenePlan Plan);

    private static async Task CheckRestored(WorldBoundaryHost host, bool floating)
    {
        var main = host.Main;
        var titleSession = main.Dynamic;
        var samples = new List<Sample>();
        void Capture()
        {
            if (main.Dynamic is not { } current || current == titleSession) return;
            var world = current.World;
            if (samples.Count > 0 && samples[^1].Frame == world.FrameNumber) return;
            var blocker = world.Objects[0];
            var owner = world.Objects[1];
            var marker = world.Objects[3];
            samples.Add(new(world.FrameNumber, world.EnteringScene, (blocker.X, blocker.Y, blocker.State),
                (owner.X, owner.Y, owner.AutoEntry), (marker.X, marker.Y, marker.State), main.WorldRenderPlan!));
        }
        main.UpdateCompleted += Capture;
        try
        {
            await LoadFromTitle(host);
            await host.WaitFor(() => main.Dynamic!.World.FrameNumber >= 3, "three restored world frames");
        }
        finally { main.UpdateCompleted -= Capture; }
        // A title receipt and the first scene update can share one production completion.
        AssertThat(samples.Count > 0).IsTrue();
        int start = samples[0].Frame == 0 ? 1 : 0;
        if (start == 1) AssertThat(samples[0].Owner).IsEqual((448, 288, 2));
        AssertThat(samples.Count >= start + 3).IsTrue();
        var first = samples[start];
        var branch = samples[start + 1];
        var last = samples[start + 2];
        AssertThat((first.Frame, branch.Frame, last.Frame)).IsEqual((1u, 2u, 3u));
        AssertThat(first.Entering).IsFalse();
        AssertThat(first.Blocker).IsEqual((464, 296, 2));
        AssertThat(first.Owner).IsEqual(floating ? (456, 292, 3) : (448, 288, 3));
        var draw = first.Plan.Commands.Single(c => c.Source == SceneDrawSource.Object && c.ObjectId == 2);
        AssertThat((draw.Left, draw.SortY)).IsEqual(floating ? (96, 93) : (88, 89));
        AssertThat(branch.Owner.Entry).IsEqual(floating ? 6 : 4);
        AssertThat(branch.Marker.State).IsEqual(0);
        AssertThat(last.Owner.Entry).IsEqual(floating ? 6 : 5);
        AssertThat(last.Marker).IsEqual(floating ? (0, 0, 0) : (496, 328, 1));
        var placed = last.Plan.Commands.SingleOrDefault(c => c.Source == SceneDrawSource.Object && c.ObjectId == 4);
        AssertThat(placed is not null).IsEqual(!floating);
        if (!floating) AssertThat((placed!.ResourceId, placed.Left, placed.SortY)).IsEqual((11, 136, 129));
    }

    private static async Task CheckOutcome(WorldBoundaryHost host, bool blocked, (int X, int Y) start)
    {
        var main = host.Main;
        var world = main.Dynamic!.World;
        var chaser = world.Objects[1];
        var expected = blocked ? start : (start.X + 8, start.Y + 4);
        AssertThat((chaser.X, chaser.Y, chaser.AutoEntry)).IsEqual((expected.Item1, expected.Item2, 3));
        var draw = main.WorldRenderPlan!.Commands.Single(c => c.Source == SceneDrawSource.Object && c.ObjectId == 2);
        AssertThat((draw.Left, draw.SortY)).IsEqual(blocked ? (88, 89) : (96, 93));
        await CheckMarker(host, blocked);
    }

    private static async Task CheckMarker(WorldBoundaryHost host, bool blocked)
    {
        var main = host.Main;
        var world = main.Dynamic!.World;
        var chaser = world.Objects[1];
        var marker = world.Objects[3];
        uint frame = world.FrameNumber;
        await host.WaitFor(() => world.FrameNumber != frame, "0083 measures displacement");
        AssertThat(world.FrameNumber).IsEqual(frame + 1);
        AssertThat(chaser.AutoEntry).IsEqual(blocked ? 4 : 6);
        AssertThat(marker.State).IsEqual(0);
        await host.WaitFor(() => world.FrameNumber != frame + 1, "0084 places the marker only on success");
        AssertThat(world.FrameNumber).IsEqual(frame + 2);
        AssertThat(chaser.AutoEntry).IsEqual(blocked ? 5 : 6);
        AssertThat(marker.State).IsEqual(blocked ? 1 : 0);
        var placed = main.WorldRenderPlan!.Commands.SingleOrDefault(c => c.Source == SceneDrawSource.Object && c.ObjectId == 4);
        AssertThat(placed is not null).IsEqual(blocked);
        if (blocked)
        {
            AssertThat((marker.X, marker.Y)).IsEqual((world.Leader.X - 16, world.Leader.Y + 8));
            AssertThat((placed!.ResourceId, placed.Left, placed.SortY)).IsEqual((11, 136, 129));
        }
        host.AssertHealthy();
    }

    private static SyntheticCampaignFixture Campaign(bool restored, bool floating, string? move = null)
    {
        var commands = new JsonArray();
        void Add(int opcode, string body, bool last = false)
        {
            int index = commands.Count;
            var node = JsonNode.Parse(body)!.AsObject();
            node["label"] = $"L{index:D4}";
            node["next"] = last ? null : $"L{index + 1:D4}";
            node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""");
            commands.Add(node);
        }
        const string keep = """{"op":"end","mode":"keep"}""";
        Add(0, keep);
        Add(1, """{"op":"end","mode":"advance"}""");
        Add(0x004C, $$"""{"op":"chasePlayer","chaseRange":8,"speed":4,"floating":{{(floating ? 1 : 0)}}}""");
        Add(0x0083, """{"op":"objectOutOfZoneJump","eventObjectId":3,"zoneUnits":0,"to":"L0006"}""");
        Add(0x0084, """{"op":"placeUsedItem","eventObjectId":4,"state":1,"to":"L0006"}""");
        Add(0, keep);
        Add(0, keep);
        Add(0x0046, """{"op":"setPartyPos","x":16,"y":20,"h":0}""");
        if (restored) Add(0x0049, """{"op":"setState","eventObjectId":1,"state":2}""");
        else Add(0, keep);
        Add(0, keep);
        Add(1, """{"op":"end","mode":"advance"}"""); // 10
        if (move == "step") Add(0x000E, """{"op":"walkStep","direction":3}""");
        else if (move == "chase") Add(0x004C, """{"op":"chasePlayer","chaseRange":8,"speed":4,"floating":0}""");
        else Add(0x0010, """{"op":"walkTo","x":14,"y":18,"h":1}""");
        Add(0, keep, last: true);
        bool positioned = restored || move is not null;
        int x = positioned ? 448 : 96, y = positioned ? 288 : 80;
        var blocker = new PalGlobalEventObject { OwnerId = 1, X = x + 16, Y = y + 8, State = restored ? 1 : 2, SpriteId = 10, SpriteFrames = 1 };
        if (move == "restore")
        {
            (x, y) = (704, 336);
            (blocker.X, blocker.Y, blocker.State, blocker.VanishTime) = (688, 328, -2, 1);
        }
        else if (move is not null)
        {
            (blocker.X, blocker.Y) = move == "snap" ? (464, 312) : (456, 292);
            blocker.AutoEntry = 10;
        }
        return SyntheticCampaignFixture.Create().WithCommandsJson(commands.ToJsonString())
            .WithScenes(scenes => scenes[0] = scenes[0] with { NextEventObjectIndex = 4, WScriptOnEnter = positioned ? 7 : 0 })
            .WithEventObjects(blocker,
                new() { OwnerId = 2, X = x, Y = y, State = 1, AutoEntry = restored ? 8 : move is null ? 2 : 1, SpriteId = 10, SpriteFrames = 1 },
                new() { OwnerId = 3, X = x, Y = y, State = 1 },
                new() { OwnerId = 4, State = 0, SpriteId = 11, SpriteFrames = 1 }).Build();
    }
}
