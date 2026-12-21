using System.Text.Json.Nodes;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Xunit;

namespace Pal.Core.Tests;

public sealed class EventOperandTests
{
    [Theory]
    [InlineData(0x0010, "walkTo", 1)]
    [InlineData(0x0010, "walkTo", 2)]
    [InlineData(0x0046, "setPartyPos", 1)]
    [InlineData(0x0046, "setPartyPos", 2)]
    public void Dormant_movement_accepts_height_words_after_an_unconditional_end(int opcode, string op, int h)
    {
        var fixture = Script();
        fixture.Commands[2] = Movement(2, opcode, op, h);
        var events = fixture.Load();
        Assert.Equal(h, events.GetCommandContent(2).GetProperty("h").GetInt32());
        Assert.Equal(h, events.GetSource(2).Operands[2]);
    }

    [Theory]
    [InlineData(0x0010, "walkTo", -1)]
    [InlineData(0x0010, "walkTo", 65536)]
    [InlineData(0x0046, "setPartyPos", -1)]
    [InlineData(0x0046, "setPartyPos", 65536)]
    public void Dormant_movement_still_rejects_non_word_height_at_its_address(int opcode, string op, int invalid)
    {
        var fixture = Script();
        fixture.Commands[2] = Movement(2, opcode, op, 1);
        fixture.Commands[2]!["h"] = invalid;
        var error = Assert.Throws<InvalidDataException>(() => fixture.Load());
        Assert.Contains("@0002", error.Message);
        Assert.Contains("'h' must be a WORD", error.Message);
    }

    [Theory]
    [InlineData(1, 336, 344)]
    [InlineData(2, 352, 352)]
    public void WalkTo_steps_the_caller_to_the_height_adjusted_target_before_continuing(int h, int x, int y)
    {
        var fixture = Script();
        fixture.Commands[1] = Movement(1, 0x0010, "walkTo", h);
        fixture.Commands[2] = Command(2, 0x004A, """{"op":"setBattlefield","battlefieldId":7}""", 7);
        var session = Search(fixture.Load());
        var trigger = session.StartTrigger(session.PendingTrigger!.Id);
        var caller = session.World.Objects[0];
        Assert.Equal(TriggerScriptPhase.WaitingForMovement, trigger.Phase);
        Assert.True(session.Update(100));
        Assert.Equal((310, 331, 0), (caller.X, caller.Y, session.World.Battlefield));
        for (uint tick = 200; tick <= 800 && trigger.Phase == TriggerScriptPhase.WaitingForMovement; tick += 100)
            Assert.True(session.Update(tick));
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Equal((x, y, 7), (caller.X, caller.Y, session.World.Battlefield));
        Assert.Equal((320, 320), (session.World.Leader.X, session.World.Leader.Y));
    }

    [Theory]
    [InlineData(1, 336, 344)]
    [InlineData(2, 352, 352)]
    public void SetPartyPos_places_the_leader_and_trail_without_moving_the_caller(int h, int x, int y)
    {
        var fixture = Script();
        fixture.Commands[1] = Movement(1, 0x0046, "setPartyPos", h);
        fixture.Commands[2] = Command(2, 0x004A, """{"op":"setBattlefield","battlefieldId":7}""", 7);
        var session = Search(fixture.Load());
        var trigger = session.StartTrigger(session.PendingTrigger!.Id);
        var world = session.World;
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Equal((x, y, 7), (world.Leader.X, world.Leader.Y, world.Battlefield));
        Assert.Equal((x, y), (world.PartyTrail[0].X, world.PartyTrail[0].Y));
        Assert.Equal((304, 328), (world.Objects[0].X, world.Objects[0].Y));
    }

    [Theory]
    [InlineData(2, 2, 7)]
    [InlineData(0x9002, 2, 7)]
    [InlineData(0x9002, 0x9002, 0)]
    public void SetObjectPosition_moves_the_pointed_object_but_zone_checks_use_the_raw_id(int operand, int zoneId, int marker)
    {
        var fixture = Script();
        fixture.Commands[1] = Position(operand);
        fixture.Commands[2] = Command(2, 0x0083,
            $$"""{"op":"objectOutOfZoneJump","eventObjectId":{{zoneId}},"zoneUnits":1,"to":"L0004"}""", zoneId, 1, 4);
        fixture.Commands[3] = Command(3, 0x004A, """{"op":"setBattlefield","battlefieldId":7}""", 7);
        var events = fixture.Load();
        var session = Search(events);
        var trigger = session.StartTrigger(session.PendingTrigger!.Id);
        var objects = session.World.Objects;
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Equal((304, 328), (objects[0].X, objects[0].Y));
        Assert.Equal((288, 336), (objects[1].X, objects[1].Y));
        Assert.Equal(marker, session.World.Battlefield);
        Assert.Equal(operand, events.GetCommandContent(1).GetProperty("eventObjectId").GetInt32());
        Assert.Equal(operand, events.GetSource(1).Operands[0]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0xffff)]
    public void SetObjectPosition_caller_sentinels_do_not_remap_the_caller(int operand)
    {
        var fixture = Script();
        fixture.Entry["owner"]!["id"] = 0x9002;
        fixture.Commands[1] = Position(operand);
        var session = Search(fixture.Load(), callerId: 0x9002);
        session.StartTrigger(session.PendingTrigger!.Id);
        var caller = session.World.Objects.Single(o => o.Id == 0x9002);
        var other = session.World.Objects.Single(o => o.Id == 2);
        Assert.Equal((288, 336), (caller.X, caller.Y));
        Assert.Equal((224, 160), (other.X, other.Y));
    }

    [Fact]
    public void SetObjectPosition_does_not_alias_9001_to_the_first_object()
    {
        var fixture = Script();
        fixture.Commands[1] = Position(0x9001);
        var session = Search(fixture.Load());
        var error = Assert.Throws<InvalidDataException>(() => session.StartTrigger(session.PendingTrigger!.Id));
        Assert.Contains("@0001", error.Message);
        Assert.Contains("event object 36865", error.Message);
        Assert.Equal((304, 328), (session.World.Objects[0].X, session.World.Objects[0].Y));
    }

    [Theory]
    [InlineData(0x0012, 2, 336, 328, 0)]
    [InlineData(0x0012, 0x9002, 336, 328, 0)]
    [InlineData(0x007D, 2, 208, 168, 0)]
    [InlineData(0x007D, 0x9002, 208, 168, 0)]
    [InlineData(0x007E, 2, 224, 160, -5)]
    [InlineData(0x007E, 0x9002, 224, 160, -5)]
    public void Spatial_writes_affect_only_the_pointed_object(int opcode, int operand, int x, int y, int layer)
    {
        var fixture = Script();
        fixture.Commands[1] = opcode switch
        {
            0x0012 => Command(1, opcode, $$"""{"op":"setObjectPositionRelativeToParty","eventObjectId":{{operand}},"xOffset":16,"yOffset":8}""", operand, 16, 8),
            0x007D => Command(1, opcode, $$"""{"op":"moveObject","eventObjectId":{{operand}},"xOffset":-16,"yOffset":8}""", operand, 0xfff0, 8),
            0x007E => Command(1, opcode, $$"""{"op":"setObjectLayer","eventObjectId":{{operand}},"layer":-5}""", operand, 0xfffb),
            _ => throw new ArgumentOutOfRangeException(nameof(opcode))
        };
        var session = Search(fixture.Load());
        session.StartTrigger(session.PendingTrigger!.Id);
        var caller = session.World.Objects[0];
        var target = session.World.Objects[1];
        Assert.Equal((304, 328, 0), (caller.X, caller.Y, caller.Layer));
        Assert.Equal((x, y, layer), (target.X, target.Y, target.Layer));
    }

    public static TheoryData<int, int> GuardedWrites
    {
        get
        {
            var cases = new TheoryData<int, int>();
            foreach (int opcode in new[] { 0x0016, 0x0024, 0x0025, 0x0040, 0x0049 })
                foreach (int operand in new[] { 0, 2, 0x9002 })
                    cases.Add(opcode, operand);
            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(GuardedWrites))]
    public void Guarded_object_writes_resolve_the_pointer_but_skip_operand_zero(int opcode, int operand)
    {
        var fixture = Script();
        var command = opcode switch
        {
            0x0016 => Command(1, opcode, """{"op":"setObjectFacing","direction":2,"frame":1}""", operand, 2, 1),
            0x0024 => Command(1, opcode, """{"op":"setAutoEntry","entry":4}""", operand, 4),
            0x0025 => Command(1, opcode, """{"op":"setTriggerEntry","entry":4}""", operand, 4),
            0x0040 => Command(1, opcode, """{"op":"setTriggerMode","mode":3}""", operand, 3),
            0x0049 => Command(1, opcode, """{"op":"setState","state":-1}""", operand, 0xffff),
            _ => throw new ArgumentOutOfRangeException(nameof(opcode))
        };
        command["eventObjectId"] = operand;
        fixture.Commands[1] = command;
        var session = Search(fixture.Load());
        var caller = session.World.Objects[0];
        var target = session.World.Objects[1];
        static (int, int, int, int, int, int) Words(DynamicEventObject obj) =>
            (obj.Direction, obj.CurrentFrame, obj.AutoEntry, obj.TriggerEntry, obj.TriggerMode, obj.State);
        var before = Words(caller);
        session.StartTrigger(session.PendingTrigger!.Id);
        Assert.Equal(before, Words(caller));
        Assert.Equal(operand == 0 ? (0, 0, 0, 0, 0, 2) : opcode switch
        {
            0x0016 => (2, 1, 0, 0, 0, 2),
            0x0024 => (0, 0, 4, 0, 0, 2),
            0x0025 => (0, 0, 0, 4, 0, 2),
            0x0040 => (0, 0, 0, 0, 3, 2),
            0x0049 => (0, 0, 0, 0, 0, -1),
            _ => throw new ArgumentOutOfRangeException(nameof(opcode))
        }, Words(target));
    }

    [Theory]
    [InlineData(0x006F, 2, 2, 2, 7)]
    [InlineData(0x006F, 0x9002, 2, 2, 7)]
    [InlineData(0x006F, 0x9002, 3, 1, 7)]
    [InlineData(0x0094, 2, 2, 1, 0)]
    [InlineData(0x0094, 0x9002, 2, 1, 0)]
    [InlineData(0x0094, 0x9002, 3, 1, 7)]
    public void State_reads_compare_the_pointed_object_before_syncing_the_caller_or_jumping(
        int opcode, int operand, int state, int callerState, int marker)
    {
        var fixture = Script();
        fixture.Commands[1] = opcode == 0x006F
            ? Command(1, opcode, $$"""{"op":"syncState","eventObjectId":{{operand}},"state":{{state}}}""", operand, state)
            : Command(1, opcode, $$"""{"op":"stateMatchJump","eventObjectId":{{operand}},"state":{{state}},"to":"L0003"}""", operand, state, 3);
        fixture.Commands[2] = Command(2, 0x004A, """{"op":"setBattlefield","battlefieldId":7}""", 7);
        var session = Search(fixture.Load());
        session.StartTrigger(session.PendingTrigger!.Id);
        var world = session.World;
        Assert.Equal((callerState, 2, marker), (world.Objects[0].State, world.Objects[1].State, world.Battlefield));
    }

    [Theory]
    [InlineData(0, 2, 2, "1-based object-ID range")]
    [InlineData(1, 3, 2, "event object 3 ")]
    [InlineData(1, 4, 4, "event object 2 ")]
    [InlineData(0x9002, 0x9002, 2, "event object 36866 ")]
    public void Invalid_state_range_reports_the_first_bad_raw_id_without_writes_or_notification(
        int from, int to, int secondId, string diagnostic)
    {
        var session = Search(StateRange(from, to), secondId: (ushort)secondId);
        var world = session.World;
        var published = new List<(int, int)>();
        world.WorldChanged += () => published.Add((world.Objects[0].State, world.Objects[1].State));
        var error = Assert.Throws<InvalidDataException>(() => session.StartTrigger(session.PendingTrigger!.Id));
        Assert.Contains("@0001", error.Message);
        Assert.Contains(diagnostic, error.Message);
        Assert.Empty(published);
        Assert.Equal((1, 2, 0), (world.Objects[0].State, world.Objects[1].State, world.Battlefield));
    }

    [Theory]
    [InlineData(1, 2, -3, -3)]
    [InlineData(2, 2, 1, -3)]
    [InlineData(2, 0, 1, 2)]
    public void State_range_publishes_the_complete_closed_interval_once_or_nothing_for_an_empty_range(
        int from, int to, int first, int second)
    {
        var session = Search(StateRange(from, to));
        var world = session.World;
        var published = new List<(int, int)>();
        world.WorldChanged += () => published.Add((world.Objects[0].State, world.Objects[1].State));
        session.StartTrigger(session.PendingTrigger!.Id);
        Assert.Equal((first, second, 7), (world.Objects[0].State, world.Objects[1].State, world.Battlefield));
        if (from > to) Assert.Empty(published);
        else Assert.Equal((first, second), Assert.Single(published));
    }

    private static TriggerEventCollection StateRange(int from, int to)
    {
        var fixture = Script();
        fixture.Commands[1] = Command(1, 0x009A,
            $$"""{"op":"setStateRange","fromEventObjectId":{{from}},"toEventObjectId":{{to}},"state":-3}""", from, to, 0xfffd);
        fixture.Commands[2] = Command(2, 0x004A, """{"op":"setBattlefield","battlefieldId":7}""", 7);
        return fixture.Load();
    }

    private static JsonObject Position(int operand) => Command(1, 0x0013,
        $$"""{"op":"setObjectPosition","eventObjectId":{{operand}},"x":288,"y":336}""", operand, 288, 336);

    private static JsonObject Movement(int address, int opcode, string op, int h) =>
        Command(address, opcode, $$"""{"op":"{{op}}","x":10,"y":21,"h":{{h}}}""", 10, 21, h);

    private static JsonObject Command(int address, int opcode, string body, int a = 0, int b = 0, int c = 0)
    {
        var command = TriggerScriptControlFlowTests.Command(address, opcode, body, lastAddress: 4);
        command["source"]!["operands"] = new JsonArray(a, b, c);
        return command;
    }

    private static EventFixture Script()
    {
        var fixture = new EventFixture();
        fixture.Entry["owner"]!["id"] = 1;
        for (int i = 1; i <= 3; i++)
            fixture.Commands[i] = Command(i, 0, """{"op":"end","mode":"keep"}""");
        return fixture;
    }

    private static DynamicEventSession Search(TriggerEventCollection events, ushort callerId = 1, ushort secondId = 2)
    {
        var rules = new StaticSceneRules(new SceneMap(1, new uint[16384], [new SceneFrame(0, 32, 15)]),
        [
            new SceneObject(callerId, 304, 328, 1, 0, 0, 10, 0, 0, 0) { TriggerMode = 1, TriggerEntry = 1 },
            new SceneObject(secondId, 224, 160, 2, 0, 0, 11, 0, 0, 0)
        ]);
        var leader = new StaticLeader(320, 320, 0, 0, 0, 3,
            new SceneSprite(17, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 20, 30))));
        var session = new DynamicEventSession(rules, leader, events, new DialogueLanguagePackage("en", []), 1, 0, 0);
        session.PressSearch();
        Assert.True(session.Update(0));
        Assert.Equal(callerId, session.PendingTrigger!.Caller);
        return session;
    }
}
