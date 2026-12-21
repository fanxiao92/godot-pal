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
        var frames = await CaptureFrames(fixture, restored, chaseFrame: 1);
        var first = frames[0];
        if (restored)
        {
            AssertThat(first.Entering).IsFalse();
            AssertThat(first.Blocker).IsEqual((464, 296, 2));
            AssertThat(frames[2].Marker).IsEqual(floating ? (0, 0, 0) : (496, 328, 1));
        }
        else AssertThat(first.Publications).IsEqual(1);
        CheckOutcome(first, !floating, restored ? (448, 288) : (96, 80));
        CheckMarker(first, frames[1], frames[2], !floating);
    }

    [TestCase("snap", false, Timeout = 20000)]
    [TestCase("snap", true, Timeout = 20000)]
    [TestCase("step", false, Timeout = 20000)]
    [TestCase("chase", false, Timeout = 20000)]
    public async Task Earlier_auto_moves_before_the_first_chase_draw(string move, bool floating)
    {
        using var fixture = Campaign(false, floating, move);
        var frames = await CaptureFrames(fixture, restored: false, chaseFrame: 2);
        var prep = frames[0];
        var chase = frames[1];
        AssertThat((prep.Blocker.X, prep.Blocker.Y, prep.BlockerEntry)).IsEqual(move == "snap" ? (464, 312, 11) : (456, 292, 11));
        AssertThat(prep.Owner.Entry).IsEqual(2);
        AssertThat((chase.Blocker.X, chase.Blocker.Y, chase.BlockerEntry)).IsEqual(move == "step" ? (460, 294, 12) : (464, 296, 12));
        AssertThat(chase.Leader).IsEqual((512, 320));
        AssertThat(chase.BlocksSceneUpdates).IsFalse();
        CheckOutcome(chase, !floating, (448, 288));
        CheckMarker(chase, frames[2], frames[3], !floating);
    }

    [TestCase(false, Timeout = 20000)]
    [TestCase(true, Timeout = 20000)]
    public async Task Offscreen_restoration_controls_the_visible_marker(bool floating)
    {
        using var fixture = Campaign(false, floating, "restore");
        var frames = await CaptureFrames(fixture, restored: false, chaseFrame: 2);
        var prep = frames[0];
        var chase = frames[1];
        AssertThat((prep.Blocker.State, prep.VanishTime, prep.Owner.Entry)).IsEqual((-2, 0, 2));
        AssertThat(chase.Blocker).IsEqual((688, 328, 2));
        AssertThat(chase.Owner).IsEqual(floating ? (696, 332, 3) : (704, 336, 3));
        AssertThat(chase.Plan.Commands.Any(c => c.Source == SceneDrawSource.Object && c.ObjectId == 2)).IsFalse();
        CheckMarker(chase, frames[2], frames[3], !floating);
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
        int BlockerEntry, int VanishTime, (int X, int Y, int Entry) Owner, (int X, int Y, int State) Marker,
        (int X, int Y) Leader, bool BlocksSceneUpdates, int Publications, StaticScenePlan Plan);

    private static async Task<IReadOnlyList<Sample>> CaptureFrames(SyntheticCampaignFixture fixture, bool restored, uint chaseFrame)
    {
        string saves = $"user://chase-window-{Guid.NewGuid():N}";
        try
        {
            if (restored) await PrepareSlot(fixture, saves);
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves, titleMenu: restored));
            return await ObserveChase(host, restored, chaseFrame);
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    private static async Task<IReadOnlyList<Sample>> ObserveChase(WorldBoundaryHost host, bool restored, uint chaseFrame)
    {
        uint markerFrame = chaseFrame + 2;
        var main = host.Main;
        var titleSession = restored ? main.Dynamic : null;
        var initial = restored ? null : main.Dynamic!.World;
        if (initial is not null)
        {
            AssertThat(initial.FrameNumber).IsEqual(0u);
            if (chaseFrame == 1)
            {
                AssertThat(initial.EnteringScene).IsTrue();
                AssertThat(initial.Objects[0].State).IsEqual(2);
                AssertThat(initial.Objects[1].AutoEntry).IsEqual(2);
            }
        }
        int publications = 0;
        void Observe() => publications++;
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
                blocker.AutoEntry, blocker.VanishTime, (owner.X, owner.Y, owner.AutoEntry), (marker.X, marker.Y, marker.State),
                (world.Leader.X, world.Leader.Y), current.BlocksSceneUpdates, publications, main.WorldRenderPlan!));
        }
        // Even the first await can span multiple world frames. Subscribe before yielding.
        if (initial is not null) initial.WorldChanged += Observe;
        main.UpdateCompleted += Capture;
        try
        {
            if (restored) await LoadFromTitle(host);
            await host.WaitFor(() => main.Dynamic!.World.FrameNumber >= markerFrame, "chase, 0083 branch and 0084 marker");
        }
        finally
        {
            main.UpdateCompleted -= Capture;
            if (initial is not null) initial.WorldChanged -= Observe;
        }
        host.AssertHealthy();
        // A title receipt and the first scene update can share one production completion.
        AssertThat(samples.Count > 0).IsTrue();
        if (restored && samples[0].Frame == 0)
        {
            AssertThat(samples[0].Owner).IsEqual((448, 288, 2));
            samples.RemoveAt(0);
        }
        AssertThat(samples.Count >= markerFrame).IsTrue();
        for (int i = 0; i < markerFrame; i++)
            AssertThat(samples[i].Frame).IsEqual((uint)i + 1);
        return samples;
    }

    private static void CheckOutcome(Sample chase, bool blocked, (int X, int Y) start)
    {
        var expected = blocked ? start : (start.X + 8, start.Y + 4);
        AssertThat(chase.Owner).IsEqual((expected.Item1, expected.Item2, 3));
        var draw = chase.Plan.Commands.Single(c => c.Source == SceneDrawSource.Object && c.ObjectId == 2);
        AssertThat((draw.Left, draw.SortY)).IsEqual(blocked ? (88, 89) : (96, 93));
    }

    private static void CheckMarker(Sample chase, Sample branch, Sample last, bool blocked)
    {
        AssertThat(branch.Frame).IsEqual(chase.Frame + 1);
        AssertThat(branch.Owner.Entry).IsEqual(blocked ? 4 : 6);
        AssertThat(branch.Marker.State).IsEqual(0);
        AssertThat(branch.Plan.Commands.Any(c => c.Source == SceneDrawSource.Object && c.ObjectId == 4)).IsFalse();
        AssertThat(last.Frame).IsEqual(chase.Frame + 2);
        AssertThat(last.Owner.Entry).IsEqual(blocked ? 5 : 6);
        AssertThat(last.Marker.State).IsEqual(blocked ? 1 : 0);
        var placed = last.Plan.Commands.SingleOrDefault(c => c.Source == SceneDrawSource.Object && c.ObjectId == 4);
        AssertThat(placed is not null).IsEqual(blocked);
        if (blocked)
        {
            AssertThat((last.Marker.X, last.Marker.Y)).IsEqual((last.Leader.X - 16, last.Leader.Y + 8));
            AssertThat((placed!.ResourceId, placed.Left, placed.SortY)).IsEqual((11, 136, 129));
        }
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
