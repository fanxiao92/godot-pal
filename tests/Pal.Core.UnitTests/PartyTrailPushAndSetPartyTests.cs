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
        (int, int)[] Positions(uint time) => session.SamplePartyMembers(time).Select(p => (p.X, p.Y)).ToArray();

        session.SetDirection(1); // West
        session.Update(10);
        session.SetDirection(null);
        Assert.Equal([(400, 248), (416, 240), (432, 232), (448, 224)], Positions(10));
        Assert.Equal([(400, 248), (408, 252), (424, 236), (440, 228)], Positions(60));
        Assert.Equal(initialTrail, world.PartyTrail);
        Assert.Equal(initialMembers, world.PartyMemberPoses);
        session.Update(110);
        Assert.Equal([(400, 248), (400, 264), (416, 240), (432, 232)], Positions(110));
        Assert.Equal(new PartyTrailSlot(384, 256, 1), world.PartyTrail[0]);
        var firstTrail = world.PartyTrail.ToArray();
        var firstMembers = world.PartyMemberPoses.ToArray();

        session.SetDirection(0); // South
        session.Update(111);
        session.SetDirection(null);
        Assert.Equal([(400, 248), (400, 264), (416, 240), (432, 232)], Positions(111));
        Assert.Equal([(400, 256), (392, 260), (408, 244), (424, 236)], Positions(161));
        Assert.Equal(firstTrail, world.PartyTrail);
        Assert.Equal(firstMembers, world.PartyMemberPoses);
        session.Update(211);
        Assert.Equal([(400, 264), (384, 256), (400, 248), (416, 240)], Positions(211));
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
        var (session, _) = CreateSession(
            [EndKeep(0), SetPartyCmd(1, 1, 2, 3), SetFollowersCmd(2, 20, 21), SetPartyPosCmd(3, 12, 16, 0), EndKeep(4),
             MoveObjectCmd(5, 1, 32, 0), MoveObjectCmd(6, 1, 32, 0), EndKeep(7)],
            onEnter: 1, objects: [blocker, touch], movementMode: ExplorationMovementMode.Smooth);
        var world = session.World;
        world.EnteringScene = true;
        session.Update(0);
        var trail = world.PartyTrail.ToArray();
        var members = world.PartyMemberPoses.ToArray();
        (int, int)[] Positions(uint time) => session.SamplePartyMembers(time).Select(p => (p.X, p.Y)).ToArray();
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
        Assert.Equal([(400, 248), (400, 264), (416, 240), (432, 232)], Positions(landing));
        session.Update(landing + 25);
        var half = session.SampleLeader(landing + 25);
        Assert.Equal((376, 252), (half.X, half.Y));
        Assert.Equal([(400, 248), (408, 252), (424, 236), (440, 228)], Positions(landing + 25));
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
