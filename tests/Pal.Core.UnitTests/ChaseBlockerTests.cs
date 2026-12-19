using System.Text.Json.Nodes;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Save;
using Pal.Core.State;
using Xunit;
using static Pal.Core.Tests.DynamicEventSessionTests;
using static Pal.Core.Tests.PlayerSaveWorldRestorePlanTests;

namespace Pal.Core.UnitTests;

public sealed class ChaseBlockerTests
{
    // C04-131: the campaign supplies a bare map, not the object-filled single-scene fixture.
    [Theory]
    [InlineData(2, 112, false, true)]
    [InlineData(1, 112, false, false)]
    [InlineData(2, 128, false, false)] // exactly 16 from the probe
    [InlineData(2, 112, true, false)]
    public void First_new_game_chase_reads_the_initial_window(short state, ushort x, bool floating, bool blocked)
    {
        var script = ChaseScript(floating);
        var session = Start(script, [Actor(1, x, 88, state), Actor(2, 96, 80, 1, 2), Actor(3, 96, 80, 1), Marker]);
        var world = session.World;
        var owner = world.Objects[1];
        Assert.True(world.EnteringScene);
        Assert.Equal(0, world.SceneScripts[1].Item1);
        FirstChase(session, owner);
        AssertOutcome(session, owner, blocked ? (96, 80) : (104, 84), blocked, 100);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void First_restored_chase_reads_the_sparse_blocker_before_any_other_publication(bool floating)
    {
        var template = CampaignFixture.Save();
        var snapshot = new PlayerSaveWorld(1, new(512, 320, 0, 0, 0),
            [new(1, 464, 296, 0, 0, 2, 0, 0, 0, 0, 0, 0), new(2, 448, 288, 0, 0, 1, 0, 0, 0, 2, 0, 0)],
            [new(1, 1, 0, 0)], [], 0, null, 0, 0, 0, 1, 0, false, [],
            Enumerable.Repeat(new PlayerSaveTrailSlot(512, 320, 0), 5).ToArray());
        var save = new PlayerSaveV2(2, 1, 1, template.ContentIdentity, template.Roles, [0], [], 0, snapshot);
        var map = new StaticSceneRules(CampaignFixture.Map(1));
        var leader = DynamicFixture.Leader();
        var campaign = new CampaignWorldDefinition([new(1, 1, 0, 0, 0, 4)],
            [Actor(1, 464, 296, 1), Actor(2, 448, 288, 1), Actor(3, 448, 288, 1), Marker],
            CampaignFixture.Definition().InitialRoles, leader.Sprite, map);
        var candidate = PlayerSaveWorldRestorePlan.BuildCampaignWorld(save,
            new(campaign, map, leader, new HashSet<int> { 1 }, new HashSet<int>()),
            PlayerSaveRestorePlan.Build(save, CampaignFixture.RoleContent()));
        var session = new DynamicEventSession(candidate.World, map, ChaseScript(floating).Load(), new DialogueLanguagePackage("en", []));
        Assert.False(candidate.World.EnteringScene);
        Assert.Equal(2, candidate.World.Objects[0].State);
        var owner = candidate.World.Objects[1];
        Assert.Equal((448, 288, 2), (owner.X, owner.Y, owner.AutoEntry));
        FirstChase(session, owner);
        AssertOutcome(session, owner, floating ? (456, 292) : (448, 288), !floating, 100);
    }

    private static void FirstChase(DynamicEventSession session, DynamicEventObject owner)
    {
        var publications = new List<(int Direction, int Entry)>();
        void Observe() => publications.Add((owner.Direction, owner.AutoEntry));
        session.World.WorldChanged += Observe;
        try { session.Update(100); }
        finally { session.World.WorldChanged -= Observe; }
        Assert.Equal((3, 2), Assert.Single(publications)); // only 004C, before its entry writeback
    }

    // C04-132/133: one full tick publishes the old positions before either auto moves.
    [Theory]
    [InlineData("snap", false, false, true)]
    [InlineData("snap", true, false, false)]
    [InlineData("snap", false, true, false)]
    [InlineData("publish", false, false, true)]
    [InlineData("step", false, false, true)]
    [InlineData("chase", false, false, true)]
    public void Chase_observes_only_earlier_moves(string move, bool floating, bool reversed, bool blocked)
    {
        var script = ChaseScript(floating);
        Set(script, 7, 1, Advance);
        if (move == "step") Set(script, 8, 0x000E, """{"op":"walkStep","direction":3}""");
        else if (move == "chase") Set(script, 8, 0x004C, Ground);
        else Set(script, 8, 0x0010, """{"op":"walkTo","x":14,"y":18,"h":1}""");
        Set(script, 9, 0, Keep);
        bool ordinary = move is "step" or "chase";
        var blocker = ordinary ? Actor(1, 456, 292, 2, 7) : Actor(1, 464, 312, 2, 7);
        var owner = Actor(5, 448, 288, 1, 1);
        var session = Prepared(script, reversed ? owner with { Id = 1 } : blocker,
            reversed ? blocker with { Id = 5 } : owner, Actor(3, 448, 288, 1), move == "publish");
        var world = session.World;
        var first = world.Objects[reversed ? 4 : 0];
        var chaser = world.Objects[reversed ? 0 : 4];
        Assert.Equal(8, first.AutoEntry);
        Assert.Equal(2, chaser.AutoEntry);
        Assert.False(world.ActiveRules!.IsBlocked(464, 296, checkRange: false));
        var before = world.ActiveRules.Objects.Single(o => o.Id == first.Id);
        Assert.Equal((blocker.X, blocker.Y), (before.X, before.Y));
        UpdateAndAssertPublications(session, ordinary || move == "publish" ? 2 : 1);
        Assert.Equal(move == "step" ? (460, 294, 9) : (464, 296, 9), (first.X, first.Y, first.AutoEntry));
        Assert.True(world.ActiveRules!.IsBlocked(464, 296, checkRange: false));
        Assert.Equal(move == "publish" ? 196 : 192, world.Objects[1].X);
        AssertOutcome(session, chaser, blocked ? (448, 288) : (456, 292), blocked, 200);
    }

    // C04-134: countdown reaches zero in the preparation frame. Only the next pass can restore state.
    [Theory]
    [InlineData(688, -2, 1, false, false, 2, true)]
    [InlineData(688, -2, 1, false, true, 2, true)]
    [InlineData(688, -2, 1, true, false, 2, false)]
    [InlineData(688, -2, 2, false, false, -2, false)]
    [InlineData(688, -1, 1, false, false, 1, false)]
    [InlineData(688, 2, 1, false, false, 2, true)]
    [InlineData(672, -2, 1, false, false, -2, false)] // viewport edge, distance 16
    [InlineData(673, -2, 1, false, false, 2, true)]  // outside, distance 15
    public void Chase_reads_restored_blockers_after_vanish(ushort x, short state, short vanish,
        bool floating, bool publish, int after, bool blocked)
    {
        var blocker = Actor(1, x, 328, state) with { VanishTime = vanish, CurrentFrame = 1 };
        var session = Prepared(ChaseScript(floating), blocker, Actor(5, 704, 336, 1, 1), Actor(3, 704, 336, 1), publish);
        var world = session.World;
        var first = world.Objects[0];
        var chaser = world.Objects[4];
        Assert.Equal(((int)state, vanish - 1, 1), (first.State, first.VanishTime, first.CurrentFrame));
        Assert.Equal(state, world.ActiveRules!.Objects[0].State);
        Assert.Equal((704, 336, 2), (chaser.X, chaser.Y, chaser.AutoEntry));
        UpdateAndAssertPublications(session, publish ? 2 : 1);
        Assert.Equal((after, 0, state == after ? 1 : 0), (first.State, first.VanishTime, first.CurrentFrame));
        Assert.Equal(publish ? 196 : 192, world.Objects[1].X);
        Assert.Equal(after == 2, world.ActiveRules!.IsBlocked(688, 328, checkRange: false));
        AssertOutcome(session, chaser, blocked ? (704, 336) : (696, 332), blocked, 200);
    }

    private static void UpdateAndAssertPublications(DynamicEventSession session, int expected)
    {
        int count = 0;
        void Observe() => count++;
        session.World.WorldChanged += Observe;
        try { session.Update(200); }
        finally { session.World.WorldChanged -= Observe; }
        Assert.Equal(expected, count);
    }

    private static DynamicEventSession Prepared(DynamicFixture script, SceneObject first, SceneObject last,
        SceneObject ruler, bool publish)
    {
        Set(script, 10, 1, Advance);
        Set(script, 11, 0x000E, """{"op":"walkStep","direction":3}""");
        Set(script, 12, 0, Keep);
        Set(script, 13, 0x0046, """{"op":"setPartyPos","x":16,"y":20,"h":0}""");
        Set(script, 14, 0, Keep);
        var session = Start(script, [first, Actor(2, 192, 144, 1, publish ? (ushort)10 : (ushort)0), ruler, Marker, last], 13);
        session.Update(100);
        Assert.Equal((512, 320), ((int)session.World.Leader.X, (int)session.World.Leader.Y));
        Assert.Equal(1u, session.World.FrameNumber);
        return session;
    }

    private const string Advance = """{"op":"end","mode":"advance"}""";
    private const string Keep = """{"op":"end","mode":"keep"}""";
    private const string Ground = """{"op":"chasePlayer","chaseRange":8,"speed":4,"floating":0}""";
    private static readonly SceneObject Marker = new(4, 0, 0, 0, 0, 0, 11, 1, 0, 0,
        new SceneSprite(11, [new SceneFrame(0, 16, 24)]));

    private static SceneObject Actor(ushort id, ushort x, ushort y, short state, ushort entry = 0) =>
        new(id, x, y, state, 0, 0, 0, 0, 0, 0) { AutoEntry = entry };

    private static DynamicFixture ChaseScript(bool floating)
    {
        var script = new DynamicFixture();
        Set(script, 1, 1, Advance);
        Set(script, 2, 0x004C, floating ? """{"op":"chasePlayer","chaseRange":8,"speed":4,"floating":1}""" : Ground);
        Set(script, 3, 0x0083, """{"op":"objectOutOfZoneJump","eventObjectId":3,"zoneUnits":0,"to":"L0006"}""");
        Set(script, 4, 0x0084, """{"op":"placeUsedItem","eventObjectId":4,"state":1,"to":"L0006"}""");
        Set(script, 5, 0, Keep);
        Set(script, 6, 0, Keep);
        return script;
    }

    private static void Set(DynamicFixture script, int address, int opcode, string body)
    {
        var node = JsonNode.Parse(body)!.AsObject();
        node["label"] = $"L{address:D4}";
        node["next"] = $"L{address + 1:D4}";
        node["source"] = JsonNode.Parse($$"""{"index":{{address}},"opcode":{{opcode}},"operands":[0,0,0]}""");
        script.Commands[address] = node;
    }

    private static DynamicEventSession Start(DynamicFixture script, SceneObject[] actors, int onEnter = 0)
    {
        var map = new StaticSceneRules(new SceneMap(1, new uint[16384], [new SceneFrame(0, 32, 15)]));
        var role = new BattleRoleSnapshot(0, 1, 100, 100, 50, 50, new BattleExperienceSnapshot(0, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal),
            [0, 0, 0, 0, 0, 0], [], [0, 0, 0, 0, 0, 0, 0, 0, 0], 0);
        var bundle = DynamicEventWorld.CreateNewGame(new CampaignWorldDefinition(
            [new(1, 1, onEnter, 0, 0, actors.Length)], actors, [role], DynamicFixture.Leader().Sprite, map));
        return new DynamicEventSession(bundle.World, map, script.Load(), new DialogueLanguagePackage("en", []));
    }

    private static void AssertOutcome(DynamicEventSession session, DynamicEventObject owner,
        (int X, int Y) expected, bool blocked, uint tick)
    {
        Assert.Equal((expected.X, expected.Y, 3), (owner.X, owner.Y, owner.AutoEntry));
        session.Update(tick + 100);
        Assert.Equal(blocked ? 4 : 6, owner.AutoEntry);
        Assert.Equal(0, session.World.Objects[3].State);
        session.Update(tick + 200);
        Assert.Equal(blocked ? 5 : 6, owner.AutoEntry);
        var marker = session.World.Objects[3];
        Assert.Equal(blocked ? 1 : 0, marker.State);
        var draws = session.Current.Plan.Commands.Where(c => c.Source == SceneDrawSource.Object && c.ObjectId == 4);
        if (!blocked) Assert.Empty(draws);
        else
        {
            var draw = Assert.Single(draws);
            Assert.Equal((136, 129), (draw.Left, draw.SortY));
        }
    }
}
