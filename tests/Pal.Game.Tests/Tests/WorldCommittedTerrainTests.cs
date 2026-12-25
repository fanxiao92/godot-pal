using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Exploration;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldCommittedTerrainTests
{
    [TestCase(false, "direct", Timeout = 20000)]
    [TestCase(true, "direct", Timeout = 20000)]
    [TestCase(false, "publish", Timeout = 20000)]
    [TestCase(true, "publish", Timeout = 20000)]
    [TestCase(false, "empty", Timeout = 20000)]
    [TestCase(true, "empty", Timeout = 20000)]
    public async Task Destination_draw_precedes_the_first_entry_placement(bool wall, string before)
    {
        using var fixture = Campaign(wall, before);
        await WorldNestedAutoWaitTests.Run(fixture, async host =>
        {
            var main = host.Main;
            var session = main.Dynamic!;
            var world = session.World;
            var target = world.AllObjects.Single(o => o.Id == 9);
            AssertThat(world.ActiveRules!.IsBlocked(176, 152, checkObjects: false)).IsEqual(!wall);
            StaticScenePlan? first = null;
            StaticScenePlan? placement = null;
            bool readyForEntry = false;
            bool waited = false;
            void Capture()
            {
                if (main.WorldSceneSwitches == 0) return;
                if (first is null)
                {
                    first = main.WorldRenderPlan;
                    readyForEntry = world.EnteringScene && session.Trigger is null && target.State == 0 && main.WorldCash!.Cash == 0;
                }
                if (session.Trigger?.PendingSceneWait is not null && target.State == 0) waited = true;
                if (main.WorldCash!.Cash != 0) placement ??= main.WorldRenderPlan;
            }
            main.UpdateCompleted += Capture;
            try
            {
                host.Tap(Key.Enter);
                await host.WaitFor(() => main.WorldSceneSwitches != 0 && !world.EnteringScene && !session.BlocksSceneUpdates,
                    "scene 2 entry returned");
            }
            finally { main.UpdateCompleted -= Capture; }

            AssertThat((main.WorldSceneSwitches, main.WorldMapReloads, world.SceneId)).IsEqual((1, 0, 2));
            AssertThat(readyForEntry).IsTrue();
            AssertThat(waited).IsEqual(before == "empty");
            AssertDraw(first!, 9, visible: false);
            AssertDraw(placement!, 9, visible: !wall);
            await CheckNextAction(host, 9, wall);
        });
    }

    [TestCase(false, "direct", Timeout = 20000)]
    [TestCase(true, "direct", Timeout = 20000)]
    [TestCase(false, "publish", Timeout = 20000)]
    [TestCase(true, "publish", Timeout = 20000)]
    [TestCase(false, "empty", Timeout = 20000)]
    [TestCase(true, "empty", Timeout = 20000)]
    public async Task Hot_map_draw_precedes_the_first_auto_placement(bool wall, string before)
    {
        using var fixture = Campaign(wall, before, hot: true);
        await WorldNestedAutoWaitTests.Run(fixture, async host =>
        {
            var main = host.Main;
            var session = main.Dynamic!;
            var world = session.World;
            var target = world.Objects[1];
            var owner = world.Objects[2];
            AssertThat(world.ActiveRules!.IsBlocked(176, 152, checkObjects: false)).IsEqual(!wall);
            StaticScenePlan? first = null;
            StaticScenePlan? placement = null;
            uint committed = 0;
            int next = 0, branch = 0;
            bool readyForAuto = false;
            int placementTick = before == "empty" ? 2 : 1;
            void Capture()
            {
                if (main.WorldMapReloads == 0) return;
                if (first is null)
                {
                    first = main.WorldRenderPlan;
                    committed = world.FrameNumber;
                    readyForAuto = !world.EnteringScene && session.Trigger is null && world.PendingMapReload is null
                        && owner.AutoEntry == 9 && target.State == 0 && main.WorldCash!.Cash == 0;
                }
                uint elapsed = world.FrameNumber - committed;
                if (elapsed < placementTick) next = owner.AutoEntry;
                if (elapsed == placementTick && placement is null)
                {
                    placement = main.WorldRenderPlan;
                    branch = owner.AutoEntry;
                }
            }
            main.UpdateCompleted += Capture;
            try
            {
                host.Tap(Key.Enter);
                await host.WaitFor(() => first is not null && world.FrameNumber - committed > placementTick,
                    "one auto tick for the placement branch, then its cash marker");
            }
            finally { main.UpdateCompleted -= Capture; }

            AssertThat((main.WorldSceneSwitches, main.WorldMapReloads, world.SceneId)).IsEqual((0, 1, 1));
            AssertThat(readyForAuto).IsTrue();
            AssertThat(next).IsEqual(before == "empty" ? 10 : 9);
            AssertThat(branch).IsEqual(next + (wall ? 3 : 1));
            AssertDraw(first!, 2, visible: false);
            AssertDraw(placement!, 2, visible: !wall);
            await CheckNextAction(host, 2, wall);
        });
    }

    private static void AssertDraw(StaticScenePlan plan, int id, bool visible)
    {
        AssertThat(plan.Commands.Where(c => c.Source == SceneDrawSource.Background)
            .Select(c => c.ResourceId).Distinct().ToArray()).ContainsExactly(2);
        var item = plan.Commands.SingleOrDefault(c => c.Source == SceneDrawSource.Object && c.ObjectId == id);
        AssertThat(item is not null).IsEqual(visible);
        if (visible) AssertThat((item!.ResourceId, item.Left, item.SortY)).IsEqual((11, 136, 129));
    }

    private static async Task CheckNextAction(WorldBoundaryHost host, int id, bool wall)
    {
        var main = host.Main;
        var session = main.Dynamic!;
        var world = session.World;
        var target = world.Objects.Single(o => o.Id == id);
        AssertThat(session.LastScriptSuccess == !wall).IsTrue();
        AssertThat((target.X, target.Y, target.State)).IsEqual(wall ? (224, 160, 0) : (176, 152, 1));
        AssertThat(main.WorldCash!.Cash).IsEqual(wall ? 13u : 7u);

        // State 1 is non-blocking. The same cell must now agree for real directional input.
        await CheckStep(Key.Down, 0, wall ? (192, 144) : (176, 152), !wall, "first south step on the committed terrain");
        await CheckStep(Key.Right, 3, wall ? (208, 152) : (192, 160), true, "free east step after placement");
        AssertThat(main.WorldCash.Cash).IsEqual(wall ? 13u : 7u);

        async Task CheckStep(Key key, int direction, (int X, int Y) expected, bool walking, string reason)
        {
            uint start = world.FrameNumber;
            uint last = start;
            var steps = new List<(uint Frame, int X, int Y, int Direction, bool Walking)>();
            void Capture()
            {
                if (world.FrameNumber == last || steps.Count == 2) return;
                last = world.FrameNumber;
                var leader = world.Leader;
                steps.Add((last - start, leader.X, leader.Y, leader.Direction, session.Current.IsWalking));
            }
            main.UpdateCompleted += Capture;
            try
            {
                host.Press(key);
                ulong deadline = Time.GetTicksMsec() + 10000;
                try
                {
                    // A blocked step still consumes the held direction.
                    await host.WaitUntil(() => steps.Count > 0, reason, deadline);
                    AssertThat(steps.Count).IsEqual(1);
                    AssertThat(Input.IsKeyPressed(key)).IsTrue();
                }
                finally { host.Release(key); }
                await host.WaitUntil(() => steps.Count == 2, reason, deadline);
            }
            finally { main.UpdateCompleted -= Capture; }

            AssertThat(steps[0]).IsEqual((1u, expected.X, expected.Y, direction, walking));
            AssertThat(steps[1]).IsEqual((2u, expected.X, expected.Y, direction, false));
            AssertThat(((int)world.Leader.X, (int)world.Leader.Y)).IsEqual(expected);
        }
    }

    private static SyntheticCampaignFixture Campaign(bool wall, string before, bool hot = false)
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
        const string wait = """{"op":"waitUpdate","frames":1,"runTriggers":0,"updateGestures":0}""";
        Add(0, keep);
        Add(0x0046, """{"op":"setPartyPos","x":6,"y":9,"h":0}""");
        int target = hot ? 2 : 9;
        int onEnter = 0;
        if (hot)
        {
            // Search only arms the autos. Object 1 can publish just before object 3's second tick.
            Add(0x0024, """{"op":"setAutoEntry","eventObjectId":3,"entry":8}""");
            if (before == "publish") Add(0x0024, """{"op":"setAutoEntry","eventObjectId":1,"entry":5}""");
            else Add(0, keep);
            Add(0, keep);
            Add(0x0009, wait); // 5
            Add(0x0016, """{"op":"setObjectFacing","eventObjectId":2,"direction":0,"frame":0}""");
            Add(0, keep);
            Add(0x0099, """{"op":"changeSceneMap","sceneId":65535,"mapNum":2}"""); // 8
        }
        else
        {
            Add(0x0059, """{"op":"changeScene","sceneId":2}""");
            Add(0, keep);
            onEnter = commands.Count;
            if (before == "publish") Add(0x0016, """{"op":"setObjectFacing","eventObjectId":9,"direction":0,"frame":0}""");
        }
        if (before == "empty") Add(0x0009, wait);
        int failure = commands.Count + 3;
        Add(0x0084, $$"""{"op":"placeUsedItem","eventObjectId":{{target}},"state":1,"to":"L{{failure:D4}}"}""");
        Add(0x001E, """{"op":"changeCash","amount":7,"to":"L0000"}""");
        Add(0, keep);
        Add(0x001E, """{"op":"changeCash","amount":13,"to":"L0000"}""");
        Add(0, keep, last: true);

        var objects = Enumerable.Range(1, 9).Select(id => new PalGlobalEventObject { OwnerId = id }).ToArray();
        objects[0] = new() { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 1, SpriteId = 10, SpriteFrames = 1 };
        objects[target - 1] = new() { OwnerId = target, X = 224, Y = 160, State = 0, SpriteId = 11, SpriteFrames = 1 };
        if (hot) objects[2].State = 1;
        return SyntheticCampaignFixture.Create().WithCommandsJson(commands.ToJsonString())
            .WithEventObjects(objects)
            .WithScenes(scenes => scenes[0] = scenes[0] with { NextEventObjectIndex = 8 })
            .WithAdditionalScene(new SyntheticSceneSpec(2, 2, onEnter, WEventObjectIndex: 8, NextEventObjectIndex: 9, SpriteIds: [11]))
            .WithBlockedCell(wall ? 2 : 1, (9 * 64 + 5) * 2 + 1).Build();
    }
}
