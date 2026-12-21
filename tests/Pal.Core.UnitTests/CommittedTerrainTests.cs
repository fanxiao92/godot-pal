using System.Text.Json.Nodes;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Xunit;
using static Pal.Core.Tests.DynamicEventSessionTests;

namespace Pal.Core.UnitTests;

public sealed class CommittedTerrainTests
{
    public enum BeforePlacement { None, PublishFacing, EmptyFrame }

    // C04-128a: the 0059 trigger has returned. Only the destination entry can reach 0084.
    [Theory]
    [InlineData(false, BeforePlacement.None)]
    [InlineData(true, BeforePlacement.None)]
    [InlineData(false, BeforePlacement.PublishFacing)]
    [InlineData(true, BeforePlacement.PublishFacing)]
    [InlineData(false, BeforePlacement.EmptyFrame)]
    [InlineData(true, BeforePlacement.EmptyFrame)]
    public void First_entry_placement_uses_the_committed_scene(bool wall, BeforePlacement before)
    {
        var fixture = new DynamicFixture();
        Set(fixture, 2, 0x0059, """{"op":"changeScene","sceneId":2}""");
        Set(fixture, 3, 0, Keep);
        Set(fixture, 7, before == BeforePlacement.PublishFacing ? 0x0016 : 0x0009,
            before == BeforePlacement.PublishFacing ? Facing(9) : Wait);
        var (session, cash) = Start(fixture, wall, 9, before == BeforePlacement.None ? 8 : 7);
        var world = session.World;
        Assert.Equal(2, world.PendingSceneChange!.TargetSceneId);
        Assert.True(session.CommitSceneChange(Rules(2, wall)));
        Assert.True(world.EnteringScene);
        var target = Assert.Single(world.Objects);
        Assert.Equal(9, target.Id);
        AssertCommitted(session, target, wall);

        int publications = 0;
        void Observe() { if (target.State == 0) publications++; }
        world.WorldChanged += Observe;
        try
        {
            Assert.True(session.Update(400));
            if (before == BeforePlacement.EmptyFrame)
            {
                Assert.Equal(1, session.Trigger!.PendingSceneWait!.FramesRemaining);
                Assert.Equal(0, target.State);
                Assert.Equal(0u, cash.Cash);
                Assert.True(session.Update(500));
                Assert.True(session.Update(600)); // collect the completed entry's success flag
            }
        }
        finally { world.WorldChanged -= Observe; }
        Assert.Equal(before == BeforePlacement.PublishFacing ? 1 : 0, publications);
        AssertPlacement(session, target, wall);
        Assert.Equal(wall ? 13u : 7u, cash.Cash);
    }

    // C04-128b: object 3 reloads on one auto tick, then places object 2 on a later tick.
    [Theory]
    [InlineData(false, BeforePlacement.None)]
    [InlineData(true, BeforePlacement.None)]
    [InlineData(false, BeforePlacement.PublishFacing)]
    [InlineData(true, BeforePlacement.PublishFacing)]
    [InlineData(false, BeforePlacement.EmptyFrame)]
    [InlineData(true, BeforePlacement.EmptyFrame)]
    public void First_auto_placement_uses_the_committed_hot_map(bool wall, BeforePlacement before)
    {
        var fixture = new DynamicFixture();
        int reload = before == BeforePlacement.EmptyFrame ? 6 : 7;
        int earlier = before == BeforePlacement.PublishFacing ? 13 : 0;
        Set(fixture, 2, 0x0024, $$"""{"op":"setAutoEntry","eventObjectId":3,"entry":{{reload}}}""");
        Set(fixture, 3, 0x0024, $$"""{"op":"setAutoEntry","eventObjectId":1,"entry":{{earlier}}}""");
        Set(fixture, 4, 0, Keep);
        Set(fixture, reload, 0x0099, """{"op":"changeSceneMap","sceneId":65535,"mapNum":2}""");
        if (before == BeforePlacement.EmptyFrame) Set(fixture, 7, 0x0009, Wait);
        Set(fixture, 13, 0x0009, Wait);
        Set(fixture, 14, 0x0016, Facing(2));
        Set(fixture, 15, 0, Keep);
        var (session, cash) = Start(fixture, wall, 2, 0);
        var world = session.World;
        var owner = world.Objects[2];
        var target = world.Objects[1];
        Assert.Equal(reload, owner.AutoEntry);
        Assert.True(session.Update(400));
        Assert.Equal(new PendingMapReloadRequest(1, 2), world.PendingMapReload);
        Assert.Equal(reload + 1, owner.AutoEntry);
        Assert.True(session.CommitMapReload(Rules(2, wall)));
        Assert.False(world.EnteringScene);
        AssertCommitted(session, target, wall);

        uint tick = 500;
        int publications = 0;
        void Observe() { if (target.State == 0) publications++; }
        world.WorldChanged += Observe;
        try
        {
            if (before == BeforePlacement.EmptyFrame)
            {
                session.Update(tick);
                tick += 100;
                Assert.Equal(0, target.State);
            }
            Assert.Equal(8, owner.AutoEntry);
            session.Update(tick);
        }
        finally { world.WorldChanged -= Observe; }
        Assert.Equal(before == BeforePlacement.PublishFacing ? 1 : 0, publications);
        Assert.Equal(wall ? 11 : 9, owner.AutoEntry);
        AssertPlacement(session, target, wall);
        Assert.Equal(0u, cash.Cash);
        session.Update(tick + 100);
        Assert.Equal(wall ? 13u : 7u, cash.Cash);
    }

    private const string Keep = """{"op":"end","mode":"keep"}""";
    private const string Wait = """{"op":"waitUpdate","frames":1,"runTriggers":0,"updateGestures":0}""";
    private static string Facing(int id) => $$"""{"op":"setObjectFacing","eventObjectId":{{id}},"direction":0,"frame":0}""";

    private static (DynamicEventSession Session, CashLiveState Cash) Start(DynamicFixture fixture,
        bool wall, int targetId, int onEnter)
    {
        Set(fixture, 1, 0x0046, """{"op":"setPartyPos","x":6,"y":9,"h":0}""");
        Set(fixture, 8, 0x0084, $$"""{"op":"placeUsedItem","eventObjectId":{{targetId}},"state":1,"to":"L0011"}""");
        Set(fixture, 9, 0x001E, """{"op":"changeCash","amount":7,"to":"L0000"}""");
        Set(fixture, 10, 0, Keep);
        Set(fixture, 11, 0x001E, """{"op":"changeCash","amount":13,"to":"L0000"}""");
        Set(fixture, 12, 0, Keep);
        var objects = Enumerable.Range(1, 9).Select(id =>
            new SceneObject((ushort)id, 224, 160, 0, 0, 0, 0, 0, 0, 0)).ToArray();
        objects[0] = objects[0] with { X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 1 };
        objects[2] = objects[2] with { State = 1 };
        var initial = Rules(1, !wall);
        var role = new BattleRoleSnapshot(0, 1, 100, 100, 50, 50, new BattleExperienceSnapshot(0, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal),
            [0, 0, 0, 0, 0, 0], [], [0, 0, 0, 0, 0, 0, 0, 0, 0], 0);
        var bundle = DynamicEventWorld.CreateNewGame(new CampaignWorldDefinition(
            [new(1, 1, 0, 0, 0, 8), new(2, 2, onEnter, 0, 8, 9)], objects, [role], DynamicFixture.Leader().Sprite, initial));
        var session = new DynamicEventSession(bundle.World, initial, fixture.Load(),
            new DialogueLanguagePackage("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("A")])]),
            cashLiveState: bundle.CashLiveState);
        session.Update(100);
        session.PressSearch();
        Assert.True(session.Update(200));
        Assert.Equal(TriggerScriptPhase.Completed, session.StartTrigger(session.PendingTrigger!.Id).Phase);
        Assert.True(session.Update(300));
        Assert.Null(session.Trigger);
        Assert.Equal(!wall, Blocked(bundle.World.ActiveRules!));
        return (session, bundle.CashLiveState);
    }

    private static void Set(DynamicFixture fixture, int address, int opcode, string body)
    {
        var node = JsonNode.Parse(body)!.AsObject();
        node["label"] = $"L{address:D4}";
        node["next"] = $"L{address + 1:D4}";
        node["source"] = JsonNode.Parse($$"""{"index":{{address}},"opcode":{{opcode}},"operands":[0,0,0]}""");
        fixture.Commands[address] = node;
    }

    private static StaticSceneRules Rules(int id, bool wall)
    {
        // (192,144) facing south -> (176,152), tile (5,9,1), away from the camera margins.
        var cells = new uint[64 * 128 * 2];
        if (wall) cells[(9 * 64 + 5) * 2 + 1] = 0x2000;
        return new(new SceneMap(id, cells, [new SceneFrame(0, 32, 15)]));
    }

    private static bool Blocked(StaticSceneRules rules) => rules.IsBlocked(176, 152, checkRange: false, checkObjects: false);

    private static void AssertCommitted(DynamicEventSession session, DynamicEventObject target, bool wall)
    {
        Assert.Equal((224, 160, 0), (target.X, target.Y, target.State));
        Assert.Equal(2, session.Current.Plan.Commands.First(c => c.Source == SceneDrawSource.Background).ResourceId);
        Assert.Equal(wall, Blocked(session.World.ActiveRules!));
    }

    private static void AssertPlacement(DynamicEventSession session, DynamicEventObject target, bool wall)
    {
        Assert.Equal(!wall, session.LastScriptSuccess);
        Assert.Equal(wall ? (224, 160, 0) : (176, 152, 1), (target.X, target.Y, target.State));
    }
}
