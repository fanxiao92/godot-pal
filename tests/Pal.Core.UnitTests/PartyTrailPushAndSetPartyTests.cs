using System.Text.Json.Nodes;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.Tests;

public class PartyTrailPushAndSetPartyTests
{
    private const uint BlockedCell = 0x2000u;

    [Fact]
    public void Second_follower_without_a_predecessor_keeps_an_empty_first_follower_slot()
    {
        var (session, _) = CreateSession([EndKeep(0), SetFollowersCmd(1, 0, 21), EndKeep(2)], onEnter: 0);
        session.CreateScriptSession().StartAtAddress(1, 1);
        Assert.Equal([0, 21], session.World.Followers);
        var poses = session.World.PartyMemberPoses;
        Assert.True(poses[0].IsFollower);
        Assert.Equal((1, 0), (poses[0].PartyIndex, poses[0].RoleOrSpriteId));
        Assert.Equal((2, 21), (poses[1].PartyIndex, poses[1].RoleOrSpriteId));
    }

    [Fact]
    public void Setting_only_the_second_follower_keeps_the_first_slot_and_both_zero_clear_them()
    {
        var (session, _) = CreateSession(
            [EndKeep(0), SetFollowersCmd(1, 20, 0), EndKeep(2), SetFollowersCmd(3, 0, 21), EndKeep(4),
             SetFollowersCmd(5, 0, 0), EndKeep(6)], onEnter: 0);
        session.CreateScriptSession().StartAtAddress(1, 1);
        var first = Assert.Single(session.World.PartyMemberPoses);
        session.CreateScriptSession().StartAtAddress(3, 1);
        Assert.Equal([20, 21], session.World.Followers);
        Assert.Equal(first, session.World.PartyMemberPoses[0]);
        Assert.Equal(21, session.World.PartyMemberPoses[1].RoleOrSpriteId);
        session.CreateScriptSession().StartAtAddress(5, 1);
        Assert.Empty(session.World.Followers);
        Assert.Empty(session.World.PartyMemberPoses);
    }

    [Theory]
    [InlineData(0, 400, 248)]
    [InlineData(2, 416, 240)]
    public void Teleport_places_followers_directly_behind_the_last_active_role(int secondRole, int firstX, int firstY)
    {
        var (session, _) = CreateSession(
            [EndKeep(0), SetPartyCmd(1, 1, secondRole, 0), SetFollowersCmd(2, 20, 21),
             SetPartyPosCmd(3, 12, 16, 0), EndKeep(4)], onEnter: 0);
        session.CreateScriptSession().StartAtAddress(1, 1);
        var followers = session.World.PartyMemberPoses.Where(p => p.IsFollower).ToArray();
        Assert.Equal((firstX, firstY), (followers[0].X, followers[0].Y));
        Assert.Equal((firstX + 16, firstY - 8), (followers[1].X, followers[1].Y));
        Assert.Equal(new PartyTrailSlot(448, 224, 0), session.World.PartyTrail[4]);
    }

    private static (int X, int Y)[] Positions(DynamicEventSession session, uint time) =>
        session.SamplePartyMembers(time).Select(p => (p.X, p.Y)).ToArray();

    private static DynamicEventSession CreateSmoothPartyWithMovingGate(ushort startX)
    {
        var gate = new SceneObject(1, startX, 264, 2, 0, 0, 10, 3, 0, 0) { AutoEntry = 5 };
        return CreateSmoothPartyWithAuto([gate]);
    }

    private static SceneObject PartyEditScript() => new(1, 336, 264, 1, 0, 0, 10, 3, 0, 0) { AutoEntry = 5 };

    private static DynamicEventSession CreateSmoothPartyWithAuto(SceneObject[] objects, JsonObject? secondCommand = null)
    {
        var (session, _) = CreateSession(
            [EndKeep(0), SetPartyCmd(1, 1, 2, 3), SetFollowersCmd(2, 20, 21), SetPartyPosCmd(3, 12, 16, 0), EndKeep(4),
             MoveObjectCmd(5, 1, 32, 0), secondCommand ?? MoveObjectCmd(6, 1, 32, 0), EndKeep(7)],
            onEnter: 1, objects: objects, movementMode: ExplorationMovementMode.Smooth);
        session.World.EnteringScene = true;
        session.Update(0);
        return session;
    }

    [Theory]
    [InlineData(50u, false)]
    [InlineData(0u, false)]
    [InlineData(50u, true)]
    public void Auto_gather_party_cancels_the_smooth_step_and_buffer_but_not_a_held_key(uint start, bool held)
    {
        var session = CreateSmoothPartyWithAuto([PartyEditScript()], new JsonObject
        {
            ["label"] = "L0006", ["op"] = "gatherParty", ["next"] = "L0007", ["source"] = RawSource(6, 0xA1, 0, 0, 0)
        });
        var world = session.World;
        session.Press(ExplorationKey.WestPrimary);
        if (!held) session.Release(ExplorationKey.WestPrimary);
        session.Update(start);
        Assert.True(session.IsStepping);
        Assert.Equal((424, 236), Positions(session, start + 50)[2]);
        session.Press(ExplorationKey.NorthPrimary);
        session.Release(ExplorationKey.NorthPrimary);
        session.Update(90, menuPressed: start == 0, out bool opened);
        Assert.False(opened);
        Assert.True(session.IsStepping);
        session.Update(100, false, out opened);
        Assert.Equal((2u, 65534, 7), (world.FrameNumber, world.ChaseSpeedChangeCycles, world.Objects[0].AutoEntry));
        Assert.Equal((384, 256, 0), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.All(world.PartyTrail, slot => Assert.Equal(new PartyTrailSlot(384, 256, 1), slot));
        Assert.Equal([(384, 255), (384, 255), (384, 256), (384, 256)], Positions(session, 100));
        Assert.Equal(world.PartyMemberPoses, session.SamplePartyMembers(100));
        Assert.Equal(world.Leader, session.SampleLeader(100));
        Assert.False(session.IsStepping);
        Assert.False(opened);
        Assert.False(session.BlocksSceneUpdates);
        session.Update(101);
        Assert.Equal(held, session.IsStepping);
        session.Update(150);
        Assert.Equal((384, 256, 1, 0), (world.Leader.X, world.Leader.Y, world.Leader.Direction, world.Leader.StepPhase));
        Assert.Equal(held ? (376, 252) : (384, 256), (session.SampleLeader(150).X, session.SampleLeader(150).Y));
        Assert.Equal(2u, world.FrameNumber);
    }

    [Theory]
    [InlineData(50u, "turn")]
    [InlineData(50u, "held")]
    [InlineData(0u, "menu")]
    [InlineData(0u, "search")]
    public void Auto_set_party_pos_at_the_same_tile_replaces_the_entire_step(uint start, string input)
    {
        var script = PartyEditScript();
        var chest = new SceneObject(2, 352, 240, 1, 0, 0, 0, 0, 0, 0) { TriggerMode = 1, TriggerEntry = 4 };
        var session = CreateSmoothPartyWithAuto([script, chest], SetPartyPosCmd(6, 12, 16, 0));
        var world = session.World;
        session.Press(ExplorationKey.WestPrimary);
        if (input != "held") session.Release(ExplorationKey.WestPrimary);
        session.Update(start);
        Assert.True(session.IsStepping);
        Assert.Equal((424, 236), Positions(session, start + 50)[2]);
        if (input == "search") session.PressSearch();
        if (input == "turn") session.SetDirection(null, pressed: 2);
        session.Update(90, menuPressed: input == "menu", out bool opened);
        Assert.False(opened);

        session.Update(100, false, out opened);
        Assert.Equal((2u, 65534, 7), (world.FrameNumber, world.ChaseSpeedChangeCycles, world.Objects[0].AutoEntry));
        Assert.Equal((384, 256, 1, 0), (world.Leader.X, world.Leader.Y, world.Leader.Direction, world.Leader.StepPhase));
        Assert.Equal([new PartyTrailSlot(384, 256, 1), new(400, 264, 1), new(416, 272, 1), new(432, 280, 1), new(448, 288, 1)],
            world.PartyTrail);
        Assert.Equal([(400, 264), (416, 272), (432, 280), (448, 288)], Positions(session, 100));
        Assert.Equal(world.PartyMemberPoses, session.SamplePartyMembers(100));
        Assert.Equal(world.Leader, session.SampleLeader(100));
        Assert.False(session.IsStepping);
        Assert.False(opened);
        Assert.Null(session.PendingTrigger);
        session.Update(101);
        Assert.Equal(input == "held", session.IsStepping);
        session.Update(150, false, out opened);
        Assert.False(opened);
        Assert.Null(session.PendingTrigger);
        Assert.Equal((384, 256, 1, 0), (world.Leader.X, world.Leader.Y, world.Leader.Direction, world.Leader.StepPhase));
        Assert.Equal(input == "held" ? (376, 252) : (384, 256), (session.SampleLeader(150).X, session.SampleLeader(150).Y));
        Assert.Equal(2u, world.FrameNumber);
    }

    private static (int Slot, bool Follower, int Id, int X, int Y)[] Actors(IReadOnlyList<PartyMemberPose> poses) =>
        poses.Select(p => (p.PartyIndex, p.IsFollower, p.RoleOrSpriteId, p.X, p.Y)).ToArray();

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 22)]
    [InlineData(22, 21)]
    [InlineData(20, 21)]
    public void Auto_set_follower_updates_only_changed_slots_and_keeps_the_landing_menu(int first, int second)
    {
        var session = CreateSmoothPartyWithAuto([PartyEditScript()], SetFollowersCmd(6, first, second));
        var world = session.World;
        var trail = world.PartyTrail.ToArray();
        session.SetDirection(null, pressed: 1);
        session.Update(50);
        session.Update(75, true, out bool opened);
        Assert.False(opened);
        Assert.Equal([(400, 248), (408, 252), (424, 236), (440, 228)], Positions(session, 100));

        session.Update(100, false, out opened);
        Assert.False(opened);
        Assert.True(session.IsStepping);
        Assert.Equal((384, 256, 0), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.Equal((376, 252), (session.SampleLeader(100).X, session.SampleLeader(100).Y));
        Assert.Equal(trail, world.PartyTrail);
        var current = Actors(world.PartyMemberPoses);
        var midway = Actors(session.SamplePartyMembers(100));
        var later = Actors(session.SamplePartyMembers(125));
        Assert.Equal([(1, false, 1, 400, 248), (2, false, 2, 408, 252)], midway[..2]);
        Assert.Equal([(400, 248), (404, 258)], Positions(session, 125)[..2]);
        if (second == 0)
        {
            Assert.Empty(current[2..]);
            Assert.Empty(midway[2..]);
            Assert.Empty(later[2..]);
        }
        else
        {
            int id = first == 0 ? 20 : first; // A second-only write preserves the first follower.
            Assert.Equal([(3, true, id, 432, 232), (4, true, second, 448, 224)], current[2..]);
            Assert.Equal([id == 20 ? (3, true, 20, 424, 236) : (3, true, 22, 432, 232),
                second == 21 ? (4, true, 21, 440, 228) : (4, true, 22, 448, 224)], midway[2..]);
            Assert.Equal([id == 20 ? (3, true, 20, 420, 238) : (3, true, 22, 424, 236),
                second == 21 ? (4, true, 21, 436, 230) : (4, true, 22, 440, 228)], later[2..]);
        }
        session.Update(149, false, out opened);
        Assert.False(opened);
        Assert.True(session.IsStepping);
        session.Update(150, false, out opened);
        Assert.True(opened);
        Assert.False(session.IsStepping);
        Assert.Equal((368, 248, 1), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.Equal(new PartyTrailSlot(384, 256, 1), world.PartyTrail[0]);
        Assert.Equal(trail.Take(4), world.PartyTrail.Skip(1));
        Assert.Equal(second == 0 ? [] : new[] { (416, 240), (432, 232) }, Positions(session, 150)[2..]);
        Assert.Equal((2u, 65534, 7), (world.FrameNumber, world.ChaseSpeedChangeCycles, world.Objects[0].AutoEntry));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(0)]
    public void Auto_roster_role_replacement_or_removal_keeps_the_followers_and_buffered_turn(int thirdRole)
    {
        var session = CreateSmoothPartyWithAuto([PartyEditScript()], SetPartyCmd(6, 1, 2, thirdRole));
        var world = session.World;
        session.SetDirection(null, pressed: 1);
        session.Update(50);
        session.SetDirection(null, pressed: 2);
        session.Update(75);
        session.Update(100);
        var now = Actors(session.SamplePartyMembers(100));
        int firstFollower = thirdRole == 0 ? 2 : 3;
        Assert.Equal((1, false, 1, 400, 248), now[0]);
        if (thirdRole != 0)
        {
            Assert.Equal((2, false, 3, 416, 240), now[1]);
            Assert.Equal((408, 252), Positions(session, 125)[1]);
        }
        Assert.Equal([(firstFollower, true, 20, 424, 236), (firstFollower + 1, true, 21, 440, 228)],
            now[(firstFollower - 1)..]);
        Assert.Equal([(420, 238), (436, 230)], Positions(session, 125)[^2..]);
        Assert.Equal((384, 256, 0), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        session.Update(150);
        Assert.True(session.IsStepping);
        Assert.Equal((368, 248, 2, 1), (world.Leader.X, world.Leader.Y, world.Leader.Direction, world.Leader.StepPhase));
        Assert.Equal([(416, 240), (432, 232)], Positions(session, 150)[^2..]);
        Assert.Equal(new PartyTrailSlot(384, 256, 1), world.PartyTrail[0]);
        Assert.Equal(2u, world.FrameNumber);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Auto_roster_can_add_or_remove_the_only_trailing_slot(bool follower, bool remove)
    {
        // Role 2 and follower sprite 2 share a numeric ID, but use different trails and gestures.
        JsonObject Roster(int address, bool present) => follower
            ? SetFollowersCmd(address, present ? 2 : 0, 0) : SetPartyCmd(address, 1, present ? 3 : 0, 0);
        var script = new SceneObject(1, 336, 264, 1, 0, 0, 10, 3, 0, 0) { AutoEntry = 3 };
        var (session, _) = CreateSession([EndKeep(0), SetPartyPosCmd(1, 12, 16, 0), EndKeep(2),
            Roster(3, remove), Roster(4, !remove), EndKeep(5)], onEnter: 1, objects: [script],
            movementMode: ExplorationMovementMode.Smooth);
        session.World.EnteringScene = true;
        session.Update(0);
        session.SetDirection(null, pressed: 1);
        session.Update(50);
        Assert.Equal(remove ? 1 : 0, session.SamplePartyMembers(50).Count);
        session.Update(100);
        Assert.True(session.IsStepping);
        if (remove) Assert.Empty(session.SamplePartyMembers(100));
        else
        {
            var member = Assert.Single(session.SamplePartyMembers(100));
            Assert.Equal(follower ? new PartyMemberPose(1, true, 2, 432, 232, 0, 2, 1)
                : new PartyMemberPose(1, false, 2, 400, 248, 0, 1, 1), member);
            Assert.Equal(follower ? (424, 236) : (400, 248), Assert.Single(Positions(session, 125)));
        }
        session.Update(150);
        Assert.False(session.IsStepping);
        Assert.Equal((368, 248, 2u), (session.World.Leader.X, session.World.Leader.Y, session.World.FrameNumber));
        if (remove) Assert.Empty(session.World.PartyMemberPoses);
        else Assert.Equal(follower ? (416, 240) : (400, 248), Assert.Single(Positions(session, 150)));
    }

    [Fact]
    public void Auto_roster_same_tick_landing_commits_the_new_roles_and_followers_once()
    {
        var roles = PartyEditScript();
        var followers = new SceneObject(2, 480, 240, 1, 0, 0, 10, 3, 0, 0) { AutoEntry = 8 };
        var (session, _) = CreateSession(
            [EndKeep(0), SetPartyCmd(1, 1, 2, 3), SetFollowersCmd(2, 20, 0), SetPartyPosCmd(3, 12, 16, 0), EndKeep(4),
             MoveObjectCmd(5, 1, 0, 0), SetPartyCmd(6, 4, 2, 0), EndKeep(7), MoveObjectCmd(8, 2, 0, 0),
             SetFollowersCmd(9, 2, 0), EndKeep(10)], onEnter: 1, objects: [roles, followers],
            movementMode: ExplorationMovementMode.Smooth);
        var world = session.World;
        world.EnteringScene = true;
        session.Update(0);
        var trail = world.PartyTrail.ToArray();
        session.SetDirection(null, pressed: 1);
        session.Update(0);
        Assert.Equal((2, false, 2, 408, 252), Actors(session.SamplePartyMembers(50))[1]);
        session.Update(100);
        Assert.False(session.IsStepping);
        Assert.Equal([3, 1], world.PartyRoles);
        Assert.Equal([(1, false, 1, 400, 248), (2, true, 2, 416, 240)], Actors(session.SamplePartyMembers(100)));
        Assert.Equal((368, 248, 1, 2u), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase, world.FrameNumber));
        Assert.Equal(new PartyTrailSlot(384, 256, 1), world.PartyTrail[0]);
        Assert.Equal(trail.Take(4), world.PartyTrail.Skip(1));
    }

    private static DynamicEventSession CreateBlockedStepWithPartyEdit(
        JsonObject party, JsonObject followers, JsonObject edit, ushort autoEntry = 8, uint initialTime = 0)
    {
        var gate = new SceneObject(1, 304, 248, 2, 0, 0, 10, 3, 0, 0) { AutoEntry = 5 };
        var script = new SceneObject(2, 336, 264, 1, 0, 0, 10, 3, 0, 0) { AutoEntry = autoEntry };
        var (session, _) = CreateSession(
            [EndKeep(0), party, followers, SetPartyPosCmd(3, 12, 16, 0), EndKeep(4),
             MoveObjectCmd(5, 1, 32, 0), MoveObjectCmd(6, 1, 32, 0), EndKeep(7), MoveObjectCmd(8, 2, 0, 0),
             MoveObjectCmd(9, 2, 0, 0), edit, EndKeep(11)],
            onEnter: 1, objects: [gate, script], movementMode: ExplorationMovementMode.Smooth);
        session.World.EnteringScene = true;
        session.Update(initialTime);
        return session;
    }

    [Theory]
    [InlineData(0, 2, 408, 244, 418, 239)] // Add a role before the follower.
    [InlineData(2, 4, 416, 240, 422, 237)] // Replace a role without changing the follower's index.
    public void Auto_set_party_during_return_redirects_the_same_follower_only_for_the_remaining_time(
        int oldRoleWord, int newRoleWord, int editX, int editY, int nextX, int nextY)
    {
        var session = CreateBlockedStepWithPartyEdit(SetPartyCmd(1, 1, oldRoleWord, 0),
            SetFollowersCmd(2, 20, 0), SetPartyCmd(10, 1, newRoleWord, 0));
        var world = session.World;
        var trail = world.PartyTrail.ToArray();
        session.SetDirection(null, pressed: 1);
        session.Update(75);
        session.Update(100);
        session.Update(175);
        int oldSlot = oldRoleWord == 0 ? 1 : 2;
        Assert.Equal((oldSlot, true, 20, 416, 240), Actors(session.SamplePartyMembers(175))[^1]);
        var before = Actors(session.SamplePartyMembers(200));
        Assert.Equal(oldSlot, before.Length);
        if (oldRoleWord != 0) Assert.Equal((1, false, 1, 400, 248), before[0]);
        Assert.Equal((oldSlot, true, 20, editX, editY), before[^1]);

        session.Update(200);
        Assert.True(session.IsStepping);
        int newRole = newRoleWord - 1;
        Assert.Equal([(1, false, newRole, 400, 248), (2, true, 20, 432, 232)], Actors(world.PartyMemberPoses));
        Assert.Equal([(1, false, newRole, 400, 248), (2, true, 20, editX, editY)], Actors(session.SamplePartyMembers(200)));
        Assert.Equal((376, 252), (session.SampleLeader(200).X, session.SampleLeader(200).Y));
        // 10 of the remaining 25 ms towards trail slot 3, not a new 50 ms return.
        session.Update(210);
        Assert.Equal([(400, 248), (nextX, nextY)], Positions(session, 210));
        session.Update(224);
        Assert.True(session.IsStepping);
        Assert.Equal([(400, 248), (432, 232)], Positions(session, 225));
        session.Update(225);
        Assert.False(session.IsStepping);
        Assert.Equal(world.PartyMemberPoses, session.SamplePartyMembers(225));
        Assert.Equal((384, 256, 0, 3u), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase, world.FrameNumber));
        Assert.Equal(trail, world.PartyTrail);
        session.Update(250);
        Assert.False(session.IsStepping);
        Assert.Equal([(1, false, newRole, 400, 248), (2, true, 20, 432, 232)], Actors(session.SamplePartyMembers(250)));
    }

    [Fact]
    public void Return_keeps_both_followers_continuous_when_a_role_takes_the_first_follower_slot()
    {
        var session = CreateBlockedStepWithPartyEdit(SetPartyCmd(1, 1, 0, 0),
            SetFollowersCmd(2, 20, 21), SetPartyCmd(10, 1, 2, 0));
        session.SetDirection(null, pressed: 1);
        session.Update(75);
        session.Update(100);
        session.Update(175);
        var before = Positions(session, 200);
        Assert.Equal(2, before.Length);
        session.Update(200);
        Assert.Equal(before, Positions(session, 200)[1..]);
        Assert.Equal(new[] { 20, 21 }, session.SamplePartyMembers(200).Where(p => p.IsFollower).Select(p => p.RoleOrSpriteId));
        session.Update(224);
        Assert.True(session.IsStepping);
        session.Update(225);
        Assert.False(session.IsStepping);
        Assert.Equal([(2, true, 20, 432, 232), (3, true, 21, 448, 224)], Actors(session.SamplePartyMembers(225))[1..]);
        Assert.Equal(3u, session.World.FrameNumber);
    }

    [Fact]
    public void Auto_set_party_replacing_only_the_leader_still_redirects_the_returning_follower()
    {
        var session = CreateBlockedStepWithPartyEdit(SetPartyCmd(1, 1, 0, 0),
            SetFollowersCmd(2, 20, 0), SetPartyCmd(10, 2, 0, 0));
        session.SetDirection(null, pressed: 1);
        session.Update(75);
        session.Update(100);
        session.Update(175);
        Assert.Equal((1, true, 20, 408, 244), Assert.Single(Actors(session.SamplePartyMembers(200))));
        session.Update(200);
        Assert.Equal([1], session.World.PartyRoles);
        Assert.Equal((1, true, 20, 432, 232), Assert.Single(Actors(session.World.PartyMemberPoses)));
        Assert.Equal((1, true, 20, 408, 244), Assert.Single(Actors(session.SamplePartyMembers(200))));
        Assert.Equal((418, 239), Assert.Single(Positions(session, 210)));
        Assert.Equal((432, 232), Assert.Single(Positions(session, 225)));
        session.Update(225);
        Assert.False(session.IsStepping);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    public void Auto_set_party_at_tick_wrap_uses_only_the_last_millisecond_or_finishes_immediately(uint remaining)
    {
        // The third world tick edits the party at time zero, just across the uint boundary.
        const uint initial = uint.MaxValue - 199;
        var session = CreateBlockedStepWithPartyEdit(SetPartyCmd(1, 1, 0, 0),
            SetFollowersCmd(2, 20, 0), SetPartyCmd(10, 1, 2, 0), initialTime: initial);
        session.SetDirection(null, pressed: 1);
        session.Update(initial + 50 + remaining);
        session.Update(initial + 100);
        session.Update(initial + 150 + remaining);
        Assert.Equal((1, true, 20, 400, 248), Assert.Single(Actors(session.SamplePartyMembers(0))));

        session.Update(0);
        Assert.Equal(remaining != 0, session.IsStepping);
        Assert.Equal((2, true, 20, 432, 232), Actors(session.World.PartyMemberPoses)[1]);
        if (remaining != 0)
        {
            Assert.Equal((2, true, 20, 400, 248), Actors(session.SamplePartyMembers(0))[1]);
            session.Update(1);
        }
        Assert.False(session.IsStepping);
        Assert.Equal([(1, false, 1, 400, 248), (2, true, 20, 432, 232)], Actors(session.SamplePartyMembers(remaining)));
    }

    [Theory]
    [InlineData(0u, false)]   // Roster changes at the blocked landing.
    [InlineData(75u, false)]  // Roster changes halfway through the return.
    [InlineData(75u, true)]   // Forced placement owns the return as well.
    public void Auto_party_edit_at_a_blocked_landing_or_during_return_never_revives_old_slots(uint start, bool place)
    {
        var session = CreateBlockedStepWithPartyEdit(SetPartyCmd(1, 1, 2, 3), SetFollowersCmd(2, 20, 21),
            place ? SetPartyPosCmd(10, 12, 16, 0) : SetFollowersCmd(10, 22, 0), (ushort)(start == 0 ? 9 : 8));
        var world = session.World;
        var trail = world.PartyTrail.ToArray();
        session.SetDirection(null, pressed: 1);
        session.Update(start);
        session.Update(100);
        if (start != 0)
        {
            session.Update(175);
            Assert.Equal((368, 248), (session.SampleLeader(175).X, session.SampleLeader(175).Y));
            session.Update(200);
        }
        uint edit = start == 0 ? 100u : 200u;
        Assert.Equal(11, world.Objects[1].AutoEntry);
        if (place)
        {
            Assert.False(session.IsStepping);
            Assert.Equal([(400, 264), (416, 272), (432, 280), (448, 288)], Positions(session, edit));
            Assert.Equal(world.Leader, session.SampleLeader(edit));
        }
        else
        {
            Assert.True(session.IsStepping);
            Assert.Equal([(1, false, 1, 400, 248), (2, false, 2, start == 0 ? 400 : 408, start == 0 ? 264 : 252),
                (3, true, 22, 432, 232)], Actors(session.SamplePartyMembers(edit)));
            Assert.Equal((432, 232), Positions(session, start + 149)[2]);
            Assert.Equal(trail, world.PartyTrail);
        }
        session.Update(start + 150);
        Assert.False(session.IsStepping);
        Assert.Equal((384, 256, 0), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.Equal(start == 0 ? 2u : 3u, world.FrameNumber);
    }

    [Fact]
    public void Smooth_member_blocked_only_on_the_landing_tick_falls_back_to_the_trail_without_extending_the_step()
    {
        var session = CreateSmoothPartyWithMovingGate(336);
        var world = session.World;
        var gate = world.Objects[0];
        var trail = world.PartyTrail.ToArray();
        session.SetDirection(null, pressed: 1);
        session.Update(0); // Align the 100 ms step deadline with the gate's next auto command.
        session.Update(50);
        Assert.Equal((408, 252), Positions(session, 50)[1]);
        session.Update(99);
        Assert.True(session.IsStepping);
        Assert.Equal((368, 264, 6), (gate.X, gate.Y, gate.AutoEntry));
        Assert.Equal((400, 264), Positions(session, 99)[1]);
        Assert.Equal((384, 256, 0), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.Equal(trail, world.PartyTrail);

        session.Update(100);
        Assert.Equal((400, 264, 7), (gate.X, gate.Y, gate.AutoEntry));
        Assert.False(session.IsStepping);
        Assert.Equal((368, 248, 1), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.Equal(new PartyTrailSlot(384, 256, 1), world.PartyTrail[0]);
        Assert.Equal(trail.Take(4), world.PartyTrail.Skip(1));
        Assert.Equal([(400, 248), (384, 256), (416, 240), (432, 232)], Positions(session, 100));
        Assert.Equal(world.PartyMemberPoses, session.SamplePartyMembers(100));

        session.Update(125);
        Assert.Equal((384, 256), Positions(session, 125)[1]);
        session.Update(150);
        Assert.Equal((384, 256), Positions(session, 150)[1]);
        Assert.Equal((368, 248, 1, 2u), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase, world.FrameNumber));
        Assert.Equal(trail.Take(4), world.PartyTrail.Skip(1));
    }

    [Theory]
    [InlineData(true, 336, 408, 252, 396, 254, 384, 256)]
    [InlineData(false, 368, 400, 248, 400, 256, 400, 264)]
    public void Smooth_member_retargets_from_its_current_pose_when_only_its_slot_changes(
        bool blocked, ushort startX, int midX, int midY, int nextX, int nextY, int finalX, int finalY)
    {
        var session = CreateSmoothPartyWithMovingGate(startX);
        var world = session.World;
        var trail = world.PartyTrail.ToArray();
        var members = world.PartyMemberPoses.ToArray();
        session.SetDirection(null, pressed: 1);
        session.Update(50);
        Assert.Equal((midX, midY), Positions(session, 100)[1]);
        session.Update(100);
        Assert.Equal(blocked, world.Objects[0].X == 400);
        Assert.Equal((midX, midY), Positions(session, 100)[1]);
        Assert.Equal([(400, 248), (nextX, nextY), (420, 238), (436, 230)], Positions(session, 125));
        Assert.Equal((372, 250), (session.SampleLeader(125).X, session.SampleLeader(125).Y));
        session.Update(149);
        Assert.Equal((finalX, finalY), Positions(session, 149)[1]);
        Assert.Equal(trail, world.PartyTrail);
        Assert.Equal(members, world.PartyMemberPoses);
        session.Update(150);
        Assert.False(session.IsStepping);
        Assert.Equal([(400, 248), (finalX, finalY), (416, 240), (432, 232)], Positions(session, 150));
        Assert.Equal((368, 248, 1), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.Equal(new PartyTrailSlot(384, 256, 1), world.PartyTrail[0]);
        Assert.Equal(trail.Take(4), world.PartyTrail.Skip(1));
        Assert.Equal((2u, 65534, 7), (world.FrameNumber, world.ChaseSpeedChangeCycles, world.Objects[0].AutoEntry));
    }

    [Fact]
    public void Smooth_party_opens_formation_then_contracts_at_a_corner_without_committing_intermediate_poses()
    {
        var cells = new uint[64 * 128 * 2];
        SetTileBlocked(cells, 368, 264); // Second member's outside slot after turning south.
        var (session, _) = CreateSession(
            [EndKeep(0), SetPartyCmd(1, 1, 2, 3), SetFollowersCmd(2, 20, 21), SetPartyPosCmd(3, 12, 16, 0), EndKeep(4)],
            onEnter: 1, rawCells: cells, movementMode: ExplorationMovementMode.Smooth);
        var world = session.World;
        world.EnteringScene = true;
        session.Update(0);
        var initialTrail = world.PartyTrail.ToArray();
        var initialMembers = world.PartyMemberPoses.ToArray();

        session.SetDirection(1); // West
        session.Update(10);
        session.SetDirection(null);
        Assert.Equal([(400, 248), (416, 240), (432, 232), (448, 224)], Positions(session, 10));
        Assert.Equal([(400, 248), (408, 252), (424, 236), (440, 228)], Positions(session, 60));
        Assert.Equal(initialTrail, world.PartyTrail);
        Assert.Equal(initialMembers, world.PartyMemberPoses);
        session.Update(110);
        Assert.Equal([(400, 248), (400, 264), (416, 240), (432, 232)], Positions(session, 110));
        Assert.Equal(new PartyTrailSlot(384, 256, 1), world.PartyTrail[0]);
        var firstTrail = world.PartyTrail.ToArray();
        var firstMembers = world.PartyMemberPoses.ToArray();

        session.SetDirection(0); // South
        session.Update(111);
        session.SetDirection(null);
        Assert.Equal([(400, 248), (400, 264), (416, 240), (432, 232)], Positions(session, 111));
        Assert.Equal([(400, 256), (392, 260), (408, 244), (424, 236)], Positions(session, 161));
        Assert.Equal(firstTrail, world.PartyTrail);
        Assert.Equal(firstMembers, world.PartyMemberPoses);
        session.Update(211);
        Assert.Equal([(400, 264), (384, 256), (400, 248), (416, 240)], Positions(session, 211));
        Assert.Equal(new PartyTrailSlot(368, 248, 0), world.PartyTrail[0]);
        Assert.Equal(firstTrail.Take(4), world.PartyTrail.Skip(1));
        Assert.Equal((352, 256, 2), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.All(world.PartyMemberPoses, pose => Assert.Equal((0, 0), (pose.StepFrame3, pose.StepFrame4)));
    }

    [Theory]
    [InlineData(0u)]  // Auto script occupies the destination on the landing tick.
    [InlineData(25u)] // The same tick falls inside the step.
    public void Smooth_party_retraces_the_preview_for_50_ms_when_an_object_moves_onto_the_landing(uint start)
    {
        var blocker = new SceneObject(1, 304, 248, 2, 0, 0, 10, 3, 0, 0) { AutoEntry = 5 };
        var touch = new SceneObject(2, 368, 248, 1, 0, 0, 0, 0, 0, 0) { TriggerMode = 4, TriggerEntry = 4 };
        var session = CreateSmoothPartyWithAuto([blocker, touch]);
        var world = session.World;
        var trail = world.PartyTrail.ToArray();
        var members = world.PartyMemberPoses.ToArray();
        session.Press(ExplorationKey.WestPrimary);
        session.Release(ExplorationKey.WestPrimary);
        session.Update(start);
        Assert.True(session.IsStepping);
        session.Press(ExplorationKey.NorthPrimary);
        session.Release(ExplorationKey.NorthPrimary);
        session.Update(start + 50);
        session.Update(100);
        Assert.Equal((368, 248, 7), (world.Objects[0].X, world.Objects[0].Y, world.Objects[0].AutoEntry));
        uint landing = start + 100;
        if (landing != 100) session.Update(landing);
        Assert.Equal((368, 248), (session.SampleLeader(landing).X, session.SampleLeader(landing).Y));
        Assert.Equal([(400, 248), (400, 264), (416, 240), (432, 232)], Positions(session, landing));
        session.Update(landing + 25);
        var half = session.SampleLeader(landing + 25);
        Assert.Equal((376, 252), (half.X, half.Y));
        Assert.Equal([(400, 248), (408, 252), (424, 236), (440, 228)], Positions(session, landing + 25));
        Assert.Equal((384, 256, 0), (world.Leader.X, world.Leader.Y, world.Leader.StepPhase));
        Assert.Equal(trail, world.PartyTrail);
        Assert.Equal(members, world.PartyMemberPoses);
        session.Update(landing + 49);
        Assert.True(session.IsStepping);
        session.Update(landing + 50);
        Assert.False(session.IsStepping);
        Assert.Equal(world.Leader, session.SampleLeader(landing + 50));
        Assert.Equal(members, session.SamplePartyMembers(landing + 50));
        Assert.Equal((2u, 65534), (world.FrameNumber, world.ChaseSpeedChangeCycles));
        session.Update(200);
        Assert.Null(session.PendingTrigger);
        Assert.False(session.IsStepping);
        Assert.Equal((384, 256, 1, 0, 3u), (world.Leader.X, world.Leader.Y, world.Leader.Direction, world.Leader.StepPhase, world.FrameNumber));
        Assert.Equal(trail, world.PartyTrail);
    }

    [Fact]
    public void Smooth_sampling_preserves_classic_turn_directions_foot_cadence_and_landing_trail()
    {
        static DynamicEventSession Party(ExplorationMovementMode mode)
        {
            var (session, _) = CreateSession(
                [EndKeep(0), SetPartyCmd(1, 1, 2, 0), SetFollowersCmd(2, 20, 0), SetPartyPosCmd(3, 12, 16, 0), EndKeep(4)],
                onEnter: 1, movementMode: mode);
            session.World.EnteringScene = true;
            return session;
        }
        var classic = Party(ExplorationMovementMode.Classic);
        var smooth = Party(ExplorationMovementMode.Smooth);
        uint now = 0;
        foreach (int direction in new[] { 3, 3, 0, 0, 0, 0 })
        {
            classic.SetDirection(direction);
            classic.Update(now);
            smooth.SetDirection(direction);
            smooth.Update(now);
            smooth.SetDirection(null);
            var walking = classic.World.PartyMemberPoses;
            for (uint ms = 0; ms < 100; ms += 8)
            {
                var sampled = smooth.SamplePartyMembers(now + ms);
                for (int i = 0; i < walking.Count; i++)
                    Assert.Equal((walking[i].Direction, walking[i].StepFrame3, walking[i].StepFrame4),
                        (sampled[i].Direction, sampled[i].StepFrame3, sampled[i].StepFrame4));
            }
            Assert.Equal(walking, smooth.SamplePartyMembers(now + 100));
            smooth.Update(now + 100);
            Assert.Equal(classic.World.PartyTrail, smooth.World.PartyTrail);
            Assert.Equal(walking.Select(p => p with { StepFrame3 = 0, StepFrame4 = 0 }), smooth.World.PartyMemberPoses);
            now += 101;
        }
    }

    [Fact]
    public void Manual_walking_updates_party_trail_formation_and_follower_around_turns()
    {
        var (session, _) = CreateSession(
            commands:
            [
                EndKeep(0),
                SetPartyCmd(1, 1, 2, 3),        // 0x0075 -> roles [0, 1, 2]
                SetFollowersCmd(2, 20, 0),       // 0x0098 -> follower sprite 20
                SetPartyPosCmd(3, 12, 16, 0),    // 0x0046 -> (384, 256)
                EndKeep(4)
            ],
            onEnter: 1);

        // First tick runs onEnter (sets party [0,1,2], follower 20, positions at (384, 256) facing South=0).
        session.World.EnteringScene = true;
        Assert.True(session.Update(100));
        Assert.Equal([0, 1, 2], session.World.PartyRoles);
        Assert.Equal([20], session.World.Followers);
        Assert.Equal((384, 256), (session.World.Leader.X, session.World.Leader.Y));

        // Manual walk South (dir=0: dx=-16, dy=+8) for 2 ticks.
        session.Press(ExplorationKey.SouthPrimary);
        Assert.True(session.Update(200));
        Assert.Equal((368, 264), (session.World.Leader.X, session.World.Leader.Y));
        Assert.Equal(new PartyTrailSlot(384, 256, 0), session.World.PartyTrail[0]);
        Assert.True(session.World.IsPartyWalking);

        Assert.True(session.Update(300));
        Assert.Equal((352, 272), (session.World.Leader.X, session.World.Leader.Y));
        Assert.Equal(new PartyTrailSlot(368, 264, 0), session.World.PartyTrail[0]);
        Assert.Equal(new PartyTrailSlot(384, 256, 0), session.World.PartyTrail[1]);

        // Turn East (dir=3: dx=+16, dy=+8) for 3 ticks so trail wraps around the corner.
        session.Release(ExplorationKey.SouthPrimary);
        session.Press(ExplorationKey.EastPrimary);
        Assert.True(session.Update(400));
        Assert.Equal((368, 280), (session.World.Leader.X, session.World.Leader.Y));
        Assert.Equal(new PartyTrailSlot(352, 272, 3), session.World.PartyTrail[0]);
        Assert.Equal(new PartyTrailSlot(368, 264, 0), session.World.PartyTrail[1]);
        Assert.Equal(new PartyTrailSlot(384, 256, 0), session.World.PartyTrail[2]);

        // Verify PAL_UpdatePartyGestures on this walking tick:
        // t=100 standing flipped StepPhase 0->2; t=200->3; t=300->0; t=400->1 (iStepFrameLeader=1, iStepFrameFollower=2).
        var poses = session.World.PartyMemberPoses;
        Assert.Equal(3, poses.Count);

        // Member 1 (i=1): trail1=(368, 264, dir=0 South) -> offset (+16, -8) => (384, 256), facing trail2.Direction (0).
        var m1 = poses[0];
        Assert.False(m1.IsFollower);
        Assert.Equal(1, m1.RoleOrSpriteId);
        Assert.Equal((384, 256), (m1.X, m1.Y));
        Assert.Equal(0, m1.Direction);
        Assert.Equal(1, m1.StepFrame3);

        // Member 2 (i=2): trail1=(368, 264, dir=0 South) -> offset (+16, +8) => (384, 272), facing trail2.Direction (0).
        var m2 = poses[1];
        Assert.False(m2.IsFollower);
        Assert.Equal(2, m2.RoleOrSpriteId);
        Assert.Equal((384, 272), (m2.X, m2.Y));
        Assert.Equal(0, m2.Direction);
        Assert.Equal(1, m2.StepFrame3);

        // Follower 0: tracks rgTrail[3] with opposite leg (iStepFrameFollower = 3 - 1 = 2).
        var f0 = poses[2];
        Assert.True(f0.IsFollower);
        Assert.Equal(20, f0.RoleOrSpriteId);
        Assert.Equal((session.World.PartyTrail[3].X, session.World.PartyTrail[3].Y), (f0.X, f0.Y));
        Assert.Equal(session.World.PartyTrail[3].Direction, f0.Direction);
        Assert.Equal(2, f0.StepFrame3);

        // Two more East ticks: member 1 & 2 now face East (trail2.Direction == 3) and follower moves onto the trail.
        Assert.True(session.Update(500));
        Assert.True(session.Update(600));
        Assert.Equal(3, session.World.PartyTrail[2].Direction);
        Assert.Equal(3, session.World.PartyMemberPoses[0].Direction);
        Assert.Equal(3, session.World.PartyMemberPoses[1].Direction);
        // Member 2 East offset: (dir==East) -> (-16, +8) from trail1.
        var trail1 = session.World.PartyTrail[1];
        Assert.Equal((trail1.X - 16, trail1.Y - 8), (session.World.PartyMemberPoses[0].X, session.World.PartyMemberPoses[0].Y));
        Assert.Equal((trail1.X - 16, trail1.Y + 8), (session.World.PartyMemberPoses[1].X, session.World.PartyMemberPoses[1].Y));

        // Release key: standing pose keeps positions and resets step frames to 0.
        var lastM1Pos = (session.World.PartyMemberPoses[0].X, session.World.PartyMemberPoses[0].Y);
        session.Release(ExplorationKey.EastPrimary);
        Assert.True(session.Update(700));
        Assert.False(session.World.IsPartyWalking);
        Assert.Equal(lastM1Pos, (session.World.PartyMemberPoses[0].X, session.World.PartyMemberPoses[0].Y));
        Assert.All(session.World.PartyMemberPoses, pose =>
        {
            Assert.Equal(0, pose.StepFrame3);
            Assert.Equal(0, pose.StepFrame4);
        });
    }

    [Fact]
    public void Party_member_formation_falls_back_to_trail1_when_offset_position_is_blocked()
    {
        // Leader starts at (384, 256) facing South (0).
        // Walk South twice:
        //   Step 1: leader (368, 264), trail[0]=(384,256,0)
        //   Step 2: leader (352, 272), trail[0]=(368,264,0), trail[1]=(384,256,0)
        // Member 1 offset for trail1=(384,256,dir=0 South) is (384+16, 256-8) = (400, 248).
        // Place a blocking event object at (400, 248) so member 1 must fall back to trail1 (384, 256).
        var blocker = new SceneObject(
            Id: 1, X: 400, Y: 248, State: 2, VanishTime: 0, Layer: 0,
            SpriteNumber: 10, SpriteFrames: 3, Direction: 0, CurrentFrame: 0);

        var (session, _) = CreateSession(
            commands:
            [
                EndKeep(0),
                SetPartyCmd(1, 1, 2, 0),
                SetPartyPosCmd(2, 12, 16, 0),
                EndKeep(3)
            ],
            onEnter: 1,
            objects: [blocker]);

        session.World.EnteringScene = true;
        Assert.True(session.Update(100));

        session.Press(ExplorationKey.SouthPrimary);
        Assert.True(session.Update(200));
        Assert.True(session.Update(300));

        var trail1 = session.World.PartyTrail[1];
        Assert.Equal((384, 256), (trail1.X, trail1.Y));
        var m1 = Assert.Single(session.World.PartyMemberPoses);
        Assert.Equal((trail1.X, trail1.Y), (m1.X, m1.Y));
    }

    [Fact]
    public void Manual_walking_into_obstacle_does_not_shift_party_trail()
    {
        // Leader at (384, 256); block South target (368, 264) with a blocking object.
        var wall = new SceneObject(
            Id: 1, X: 368, Y: 264, State: 2, VanishTime: 0, Layer: 0,
            SpriteNumber: 10, SpriteFrames: 3, Direction: 0, CurrentFrame: 0);

        var (session, _) = CreateSession(
            commands:
            [
                EndKeep(0),
                SetPartyCmd(1, 1, 2, 0),
                SetPartyPosCmd(2, 12, 16, 0),
                EndKeep(3)
            ],
            onEnter: 1,
            objects: [wall]);

        session.World.EnteringScene = true;
        Assert.True(session.Update(100));
        var trailBefore = session.World.PartyTrail.ToArray();

        session.Press(ExplorationKey.SouthPrimary);
        Assert.True(session.Update(200));
        Assert.Equal((384, 256), (session.World.Leader.X, session.World.Leader.Y));
        Assert.False(session.World.IsPartyWalking);
        Assert.Equal(trailBefore, session.World.PartyTrail.ToArray());
    }

    [Fact]
    public void Blocking_event_object_moving_onto_player_pushes_player_away_in_sdlpal_direction_order()
    {
        // Object 1 starts at (400, 248) with State=2 (blocker), Direction=0 (South), SpriteNumber=10.
        // Its auto script moves it by (-16, +8) onto the player's position (384, 256).
        // play.c:197-232 checks (obj.Direction + 1) % 4 = 1 (West: dx=-16, dy=-8) first -> (368, 248).
        var npc = new SceneObject(
            Id: 1, X: 400, Y: 248, State: 2, VanishTime: 0, Layer: 0,
            SpriteNumber: 10, SpriteFrames: 3, Direction: 0, CurrentFrame: 0)
        {
            AutoEntry = 1
        };

        var (session, _) = CreateSession(
            commands:
            [
                EndKeep(0),
                MoveObjectCmd(1, 0, -16, 8), // 0x007D moves caller onto (384, 256)
                EndKeep(2)
            ],
            onEnter: 0,
            objects: [npc],
            leaderPos: (384, 256));

        Assert.True(session.Update(100));
        Assert.Equal((384, 256), (session.World.Objects[0].X, session.World.Objects[0].Y));
        Assert.Equal((368, 248), (session.World.Leader.X, session.World.Leader.Y));
    }

    [Fact]
    public void Blocking_event_object_push_away_skips_blocked_directions_and_handles_all_blocked_gracefully()
    {
        // Case 1: West (dir=1 -> 368, 248) is blocked by map obstacle; push must pick North (dir=2 -> 400, 248).
        var cells = new uint[64 * 128 * 2];
        SetTileBlocked(cells, 368, 248);

        var npc = new SceneObject(
            Id: 1, X: 384, Y: 256, State: 2, VanishTime: 0, Layer: 0,
            SpriteNumber: 10, SpriteFrames: 3, Direction: 0, CurrentFrame: 0);

        var (session1, _) = CreateSession(
            commands: [EndKeep(0)],
            onEnter: 0,
            objects: [npc],
            leaderPos: (384, 256),
            rawCells: cells);

        Assert.True(session1.Update(100));
        Assert.Equal((400, 248), (session1.World.Leader.X, session1.World.Leader.Y));

        // Case 2: All 4 push destinations around (384, 256) are blocked -> stays gracefully at (384, 256).
        var allBlocked = new uint[64 * 128 * 2];
        SetTileBlocked(allBlocked, 368, 264); // South
        SetTileBlocked(allBlocked, 368, 248); // West
        SetTileBlocked(allBlocked, 400, 248); // North
        SetTileBlocked(allBlocked, 400, 264); // East

        var (session2, _) = CreateSession(
            commands: [EndKeep(0)],
            onEnter: 0,
            objects: [npc],
            leaderPos: (384, 256),
            rawCells: allBlocked);

        Assert.True(session2.Update(100));
        Assert.Equal((384, 256), (session2.World.Leader.X, session2.World.Leader.Y));
    }

    [Fact]
    public void Touch_return_finishes_the_same_vanish_pass_without_recounting_earlier_objects()
    {
        var before = new SceneObject(1, 320, 256, 1, 3, 0, 0, 0, 0, 0);
        var touch = new SceneObject(2, 384, 256, 1, 0, 0, 0, 0, 0, 0) { TriggerMode = 4, TriggerEntry = 1 };
        var after = before with { Id = 3, VanishTime = -2 };
        var (session, _) = CreateSession([EndKeep(0), EndKeep(1)], onEnter: 0, objects: [before, touch, after]);
        var objects = session.World.Objects;
        Assert.True(session.Update(0));
        Assert.Equal((2, -2), (objects[0].VanishTime, objects[2].VanishTime));
        Assert.False(session.Update(100)); // host has not presented the trigger yet
        session.StartTrigger(session.PendingTrigger!.Id);
        Assert.True(session.Update(200));
        Assert.Equal((2, -1), (objects[0].VanishTime, objects[2].VanishTime));
    }

    [Fact]
    public void Non_blocking_or_spriteless_event_object_does_not_push_player()
    {
        var nonBlocker = new SceneObject(
            Id: 1, X: 384, Y: 256, State: 1, VanishTime: 0, Layer: 0,
            SpriteNumber: 10, SpriteFrames: 3, Direction: 0, CurrentFrame: 0);
        var spriteless = new SceneObject(
            Id: 2, X: 384, Y: 256, State: 2, VanishTime: 0, Layer: 0,
            SpriteNumber: 0, SpriteFrames: 0, Direction: 0, CurrentFrame: 0);

        var (session, _) = CreateSession(
            commands: [EndKeep(0)],
            onEnter: 0,
            objects: [nonBlocker, spriteless],
            leaderPos: (384, 256));

        Assert.True(session.Update(100));
        Assert.Equal((384, 256), (session.World.Leader.X, session.World.Leader.Y));
    }

    [Fact]
    public void SetParty_0x0075_arms_sprite_reload_syncs_poisons_and_bumps_composition_version()
    {
        var (session, poisons) = CreateSession(
            commands:
            [
                EndKeep(0),
                SetPartyCmd(1, 1, 2, 3), // roles [0, 1, 2]
                EndKeep(2)
            ],
            onEnter: 1);

        // Seed an active poison on role 0 before 0x0075 runs.
        Assert.True(poisons.TryAddPoison(0, poisonId: 500, scriptEntry: 0, poisonLevel: 1));
        Assert.True(poisons.IsPoisonedByKind(0, 500));
        Assert.Equal(0, session.World.PartyCompositionVersion);
        Assert.False(session.World.PendingPlayerSpriteReload);

        session.World.EnteringScene = true;
        Assert.True(session.Update(100));

        Assert.Equal([0, 1, 2], session.World.PartyRoles);
        Assert.True(session.World.PendingPlayerSpriteReload);
        Assert.Equal(1, session.World.PartyCompositionVersion);
        Assert.Equal([0, 1, 2], poisons.PartyRoleIds);
        Assert.False(poisons.IsPoisonedByKind(0, 500));
        Assert.Equal(2, session.World.PartyMemberPoses.Count);
        Assert.Equal(1, session.World.PartyMemberPoses[0].RoleOrSpriteId);
        Assert.Equal(2, session.World.PartyMemberPoses[1].RoleOrSpriteId);

        Assert.True(session.World.AcknowledgePlayerSpriteReload());
        Assert.False(session.World.PendingPlayerSpriteReload);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    public void SetParty_checks_role_words_before_publishing_or_clearing_poison(int word)
    {
        var (session, poisons) = CreateSession([EndKeep(0), SetPartyCmd(1, word, 0, 0), EndKeep(2)], onEnter: 0);
        Assert.True(poisons.TryAddPoison(0, poisonId: 500, scriptEntry: 9, poisonLevel: 1));
        var oldRow = poisons.Slots(0);
        var world = session.World;
        var script = session.CreateScriptSession();
        int notifications = 0;
        void Changed() => notifications++;
        world.WorldChanged += Changed;
        Exception? error;
        try { error = Record.Exception(() => script.StartAtAddress(1, 0)); }
        finally { world.WorldChanged -= Changed; }

        if (word == 7)
        {
            Assert.Equal(0, notifications);
            Assert.Equal(0, world.PartyCompositionVersion);
            Assert.False(world.PendingPlayerSpriteReload);
            Assert.Equal([0], world.PartyRoles);
            Assert.Equal([0], poisons.PartyRoleIds);
            Assert.Equal(new PoisonSlot(500, 9), oldRow[0]);
            Assert.IsType<InvalidDataException>(error);
            return;
        }
        Assert.Null(error);
        Assert.True(notifications > 0);
        Assert.Equal(1, world.PartyCompositionVersion);
        Assert.True(world.PendingPlayerSpriteReload);
        Assert.Equal([5], world.PartyRoles);
        Assert.Equal([5], poisons.PartyRoleIds);
        Assert.Equal(new PoisonSlot(0, 0), oldRow[0]);
    }

    [Fact]
    public void SetParty_0x0075_empty_operands_keeps_role0_and_still_arms_reload_and_poison_clear()
    {
        var (session, poisons) = CreateSession(
            commands:
            [
                EndKeep(0),
                SetPartyCmd(1, 0, 0, 0), // Dream 2.11 fallback -> [0]
                EndKeep(2)
            ],
            onEnter: 1);

        Assert.True(poisons.TryAddPoison(0, poisonId: 500, scriptEntry: 0, poisonLevel: 1));
        session.World.EnteringScene = true;
        Assert.True(session.Update(100));

        Assert.Equal([0], session.World.PartyRoles);
        Assert.True(session.World.PendingPlayerSpriteReload);
        Assert.Equal(1, session.World.PartyCompositionVersion);
        Assert.Equal([0], poisons.PartyRoleIds);
        Assert.False(poisons.IsPoisonedByKind(0, 500));
        Assert.Empty(session.World.PartyMemberPoses);
    }

    [Fact]
    public void SetParty_0x0075_deduplicates_repeated_role_slots_while_preserving_order()
    {
        var (session, poisons) = CreateSession(
            commands:
            [
                EndKeep(0),
                SetPartyCmd(1, 5, 6, 5), // retail L4125 pattern -> roles [4, 5] without throwing on poisons
                EndKeep(2)
            ],
            onEnter: 1);

        session.World.EnteringScene = true;
        Assert.True(session.Update(100));

        Assert.Equal([4, 5], session.World.PartyRoles);
        Assert.Equal([4, 5], poisons.PartyRoleIds);
        Assert.Single(session.World.PartyMemberPoses);
        Assert.Equal(5, session.World.PartyMemberPoses[0].RoleOrSpriteId);
    }

    private static (DynamicEventSession Session, PartyPoisonState Poisons) CreateSession(
        JsonObject[] commands,
        int onEnter,
        SceneObject[]? objects = null,
        (short X, short Y)? leaderPos = null,
        uint[]? rawCells = null,
        ExplorationMovementMode movementMode = ExplorationMovementMode.Classic)
    {
        var cells = rawCells ?? new uint[64 * 128 * 2];
        var map = new SceneMap(1, cells, [new SceneFrame(0, 32, 15)]);
        var leaderSprite = new SceneSprite(1, Enumerable.Range(0, 16).Select(i => new SceneFrame(i, 16, 24)));
        var (lx, ly) = leaderPos ?? ((short)384, (short)256);
        var leader = new StaticLeader(lx, ly, Direction: 0, Layer: 0, StepPhase: 0, WalkFramesWord: 3, Sprite: leaderSprite);
        var rules = new StaticSceneRules(map, objects ?? []);

        var cmdArray = new JsonArray();
        for (int i = 0; i < commands.Length; i++)
        {
            commands[i]["next"] = i + 1 < commands.Length ? $"L{i + 1:D4}" : null;
            cmdArray.Add(commands[i]);
        }
        string indexJson = $$"""
            {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{commands.Length}},"byteLength":{{commands.Length * 8}},"sha256":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"},"files":["test"]}
            """;
        string fileJson = $$"""
            {"formatVersion":1,"profile":"faithful","fileId":"test","entries":[],"commands":{{cmdArray.ToJsonString()}}}
            """;
        var collection = TriggerEventCollection.Parse(indexJson, new Dictionary<string, string> { ["test"] = fileJson });
        var language = new DialogueLanguagePackage("en", [new DialogueMessageBlock(1, 1, [DialogueMessagePart.FromText("A")])]);

        var zeroRow = Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray();
        var poisons = new PartyPoisonState([0], [zeroRow], new Dictionary<int, int> { [500] = 1 });

        var session = new DynamicEventSession(
            rules, leader, collection, language,
            sceneId: 1, onEnter: onEnter, onTeleport: 0,
            partyPoisons: poisons) { MovementMode = movementMode };
        return (session, poisons);
    }

    private static void SetTileBlocked(uint[] cells, int worldX, int worldY)
    {
        int x = worldX / 32, y = worldY / 16, h = 0;
        int xr = worldX % 32, yr = worldY % 16;
        if (xr + yr * 2 >= 16)
        {
            if (xr + yr * 2 >= 48) { x++; y++; }
            else if (32 - xr + yr * 2 < 16) x++;
            else if (32 - xr + yr * 2 < 48) h = 1;
            else y++;
        }
        cells[(y * 64 + x) * 2 + h] |= BlockedCell;
    }

    private static JsonObject RawSource(int addr, int op, int a, int b, int c) => new()
    {
        ["index"] = addr,
        ["opcode"] = op,
        ["operands"] = new JsonArray(unchecked((ushort)a), unchecked((ushort)b), unchecked((ushort)c))
    };

    private static JsonObject EndKeep(int addr) => new()
    {
        ["label"] = $"L{addr:D4}",
        ["op"] = "end",
        ["mode"] = "keep",
        ["next"] = null,
        ["source"] = RawSource(addr, 0x0000, 0, 0, 0)
    };

    private static JsonObject SetPartyCmd(int addr, int r0, int r1, int r2) => new()
    {
        ["label"] = $"L{addr:D4}",
        ["op"] = "setParty",
        ["roleId0"] = r0,
        ["roleId1"] = r1,
        ["roleId2"] = r2,
        ["next"] = $"L{addr + 1:D4}",
        ["source"] = RawSource(addr, 0x0075, r0, r1, r2)
    };

    private static JsonObject SetFollowersCmd(int addr, int s0, int s1) => new()
    {
        ["label"] = $"L{addr:D4}",
        ["op"] = "setFollower",
        ["spriteNum0"] = s0,
        ["spriteNum1"] = s1,
        ["next"] = $"L{addr + 1:D4}",
        ["source"] = RawSource(addr, 0x0098, s0, s1, 0)
    };

    private static JsonObject SetPartyPosCmd(int addr, int x, int y, int h) => new()
    {
        ["label"] = $"L{addr:D4}",
        ["op"] = "setPartyPos",
        ["x"] = x,
        ["y"] = y,
        ["h"] = h,
        ["next"] = $"L{addr + 1:D4}",
        ["source"] = RawSource(addr, 0x0046, x, y, h)
    };

    private static JsonObject MoveObjectCmd(int addr, int objId, int dx, int dy) => new()
    {
        ["label"] = $"L{addr:D4}",
        ["op"] = "moveObject",
        ["eventObjectId"] = objId,
        ["xOffset"] = dx,
        ["yOffset"] = dy,
        ["next"] = $"L{addr + 1:D4}",
        ["source"] = RawSource(addr, 0x007D, objId, dx, dy)
    };
}
