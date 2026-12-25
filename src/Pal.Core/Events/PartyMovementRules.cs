using Pal.Core.Exploration;

namespace Pal.Core.Events;

internal sealed record PartyMovementValues(int X, int Y, int Direction, int Layer, int StepPhase,
    IReadOnlyList<PartyTrailSlot> Trail, IReadOnlyList<int> Roles, IReadOnlyList<int> Followers,
    IReadOnlyList<PartyMemberPose> Members, bool Walking);
internal sealed record PartyTargetStep(PartyMovementValues Party, bool Arrived);
internal sealed record PartyRideStep(PartyMovementValues Party, NpcMovementPose Mount, bool Arrived, bool Changed);

/// <summary>The existing PAL party movement and gesture rules over independent value fields.</summary>
internal static class PartyMovementRules
{
    internal static PartyMovementValues SetFollowers(PartyMovementValues party, int first, int second)
    {
        // 0x0098 writes only non-zero slots. A second-only change leaves the first pose intact.
        var members = party.Members.Where(p => !p.IsFollower).ToList();
        int[] followers = second > 0 ? [first == 0 ? party.Followers.FirstOrDefault() : first, second]
            : first > 0 ? [first] : [];
        for (int i = 0; i < followers.Length; i++)
        {
            int slot = party.Roles.Count + i;
            if (i == 0 && first == 0
                && party.Members.FirstOrDefault(p => p.IsFollower && p.PartyIndex == slot) is { IsFollower: true } existing)
            {
                members.Add(existing);
                continue;
            }
            var trail = party.Trail[3 + i];
            members.Add(new(slot, true, followers[i], trail.X, trail.Y, trail.Direction, 0, 0));
        }
        return party with { Followers = Array.AsReadOnly(followers), Members = members.AsReadOnly() };
    }

    internal static PartyMovementValues ShiftTrail(PartyMovementValues party, int x, int y, int direction)
    {
        var trail = party.Trail.ToArray();
        ShiftTrailSlots(trail, x, y, direction);
        return party with { Trail = Array.AsReadOnly(trail) };
    }

    internal static void ShiftTrailSlots(PartyTrailSlot[] trail, int x, int y, int direction)
    {
        if (trail.Length != 5) throw new InvalidDataException("Party movement requires five captured trail slots.");
        Array.Copy(trail, 0, trail, 1, trail.Length - 1);
        trail[0] = new(x, y, direction);
    }

    internal static PartyMovementValues Gestures(PartyMovementValues party, bool walking, StaticSceneRules? rules)
    {
        if (party.Trail.Count != 5) throw new InvalidDataException("Party gestures require five captured trail slots.");
        int stepPhase = party.StepPhase;
        int iStepFrameLeader = (stepPhase & 1) != 0 ? (stepPhase + 1) / 2 : 0;
        int iStepFrameFollower = (stepPhase & 1) != 0 ? 3 - iStepFrameLeader : 0;
        var previous = party.Members.ToArray();
        var members = new List<PartyMemberPose>();
        if (walking)
        {
            var trail1 = party.Trail[1];
            var trail2 = party.Trail[2];
            for (int i = 1; i < party.Roles.Count; i++)
            {
                int x = trail1.X, y = trail1.Y;
                if (i == 2) { x += trail1.Direction is 1 or 3 ? -16 : 16; y += 8; }
                else
                {
                    x += trail1.Direction is 0 or 1 ? 16 : -16;
                    y += trail1.Direction is 1 or 2 ? 8 : -8;
                }
                if (rules is not null && rules.IsBlocked(x, y, checkRange: true, checkObjects: true, selfObjectId: 0))
                { x = trail1.X; y = trail1.Y; }
                members.Add(new(i, false, party.Roles[i], x, y, trail2.Direction, iStepFrameLeader, stepPhase));
            }
            for (int fi = 0; fi < party.Followers.Count; fi++)
            {
                var trail = party.Trail[Math.Min(3 + fi, party.Trail.Count - 1)];
                members.Add(new(party.Roles.Count + fi, true, party.Followers[fi], trail.X, trail.Y,
                    trail.Direction, iStepFrameFollower, stepPhase));
            }
        }
        else
        {
            for (int i = 1; i < party.Roles.Count; i++)
            {
                int prev = Array.FindIndex(previous, p => !p.IsFollower && p.PartyIndex == i);
                int x = prev >= 0 ? previous[prev].X : party.Trail[1].X;
                int y = prev >= 0 ? previous[prev].Y : party.Trail[1].Y;
                members.Add(new(i, false, party.Roles[i], x, y, party.Trail[2].Direction, 0, 0));
            }
            for (int fi = 0; fi < party.Followers.Count; fi++)
            {
                var trail = party.Trail[Math.Min(3 + fi, party.Trail.Count - 1)];
                int prev = Array.FindIndex(previous, p => p.IsFollower && p.PartyIndex == party.Roles.Count + fi);
                int x = prev >= 0 ? previous[prev].X : trail.X;
                int y = prev >= 0 ? previous[prev].Y : trail.Y;
                members.Add(new(party.Roles.Count + fi, true, party.Followers[fi], x, y, trail.Direction, 0, 0));
            }
        }
        return party with { Walking = walking, Members = Array.AsReadOnly(members.ToArray()) };
    }

    internal static PartyTargetStep Towards(PartyMovementValues party, int targetX, int targetY, int speed, StaticSceneRules? rules)
    {
        int xOffset = targetX - party.X, yOffset = targetY - party.Y;
        if (xOffset == 0 && yOffset == 0)
            return new(Gestures(party with { StepPhase = 0 }, false, rules), true);
        party = ShiftTrail(party, party.X, party.Y, party.Direction);
        int dir = yOffset < 0 ? (xOffset < 0 ? 1 : 2) : (xOffset < 0 ? 0 : 3);
        int dx = Math.Abs(xOffset) <= speed * 2 ? xOffset : speed * (xOffset < 0 ? -2 : 2);
        int dy = Math.Abs(yOffset) <= speed ? yOffset : speed * (yOffset < 0 ? -1 : 1);
        int nextX = unchecked((short)(party.X + dx)), nextY = unchecked((short)(party.Y + dy));
        bool arrived = nextX == targetX && nextY == targetY;
        party = party with { X = nextX, Y = nextY, Direction = dir,
            StepPhase = arrived ? 0 : (party.StepPhase + 1) % 4 };
        party = Gestures(party, true, rules);
        if (arrived) party = Gestures(party, false, rules);
        return new(party, arrived);
    }

    internal static PartyRideStep RideTowards(PartyMovementValues party, NpcMovementPose mount,
        int targetX, int targetY, int speed)
    {
        int xOffset = targetX - party.X, yOffset = targetY - party.Y;
        if (xOffset == 0 && yOffset == 0) return new(party, mount, true, false);
        int dir = yOffset < 0 ? (xOffset < 0 ? 1 : 2) : (xOffset < 0 ? 0 : 3);
        int dx = Math.Abs(xOffset) > speed * 2 ? speed * (xOffset < 0 ? -2 : 2) : xOffset;
        int dy = Math.Abs(yOffset) > speed ? speed * (yOffset < 0 ? -1 : 1) : yOffset;
        int nextX = unchecked((short)(party.X + dx)), nextY = unchecked((short)(party.Y + dy));
        party = ShiftTrail(party, nextX, nextY, dir) with { X = nextX, Y = nextY, Direction = dir };
        mount = mount with { X = unchecked((ushort)(mount.X + dx)), Y = unchecked((ushort)(mount.Y + dy)) };
        // PAL_PartyRideEventObject moves the viewport, not the riders' screen positions or frames.
        var riders = party.Members.Select(p => p with { X = p.X + dx, Y = p.Y + dy }).ToArray();
        return new(party with { Members = Array.AsReadOnly(riders), Walking = false },
            mount, nextX == targetX && nextY == targetY, true);
    }

    internal static PartyMovementValues MoveBy(PartyMovementValues party, int xOffset, int yOffset,
        int layerUnits, StaticSceneRules? rules)
    {
        party = ShiftTrail(party, party.X, party.Y, party.Direction);
        bool moved = xOffset != 0 || yOffset != 0;
        party = party with { X = unchecked((short)(party.X + xOffset)), Y = unchecked((short)(party.Y + yOffset)),
            Layer = unchecked((ushort)(layerUnits * 8)), StepPhase = moved ? (party.StepPhase + 1) % 4 : party.StepPhase };
        // 0x006E always shifts the trail, but only an actual move updates gestures.
        return moved ? Gestures(party, true, rules) : party;
    }
    internal static PartyMovementValues SyncMembers(PartyMovementValues party, bool preserveExistingPositions,
        bool gathered = false, int firstFollowerTrailSlot = 3)
    {
        if ((party.Roles.Count > 1 || party.Followers.Count > 0) && party.Trail.Count != 5)
            throw new InvalidDataException("Party member projection requires five captured trail slots.");
        var previous = preserveExistingPositions ? party.Members.ToArray() : [];
        var members = new List<PartyMemberPose>();


        for (int i = 1; i < party.Roles.Count; i++)
        {
            int x, y, dir;
            if (gathered)
            {
                x = party.X;
                y = party.Y - 1;
                dir = party.Direction;
            }
            else
            {
                var prev = Array.FindIndex(previous, p => !p.IsFollower && p.PartyIndex == i);
                int slotIdx = Math.Min(i, party.Trail.Count - 1);
                x = prev >= 0 ? previous[prev].X : party.Trail[slotIdx].X;
                y = prev >= 0 ? previous[prev].Y : party.Trail[slotIdx].Y;
                dir = party.Trail[2].Direction;
            }
            members.Add(new PartyMemberPose(
                i, IsFollower: false, party.Roles[i], x, y, dir, StepFrame3: 0, StepFrame4: 0));
        }

        for (int fi = 0; fi < party.Followers.Count; fi++)
        {
            int trailSlot = Math.Min(firstFollowerTrailSlot + fi, party.Trail.Count - 1);
            var trail = party.Trail[trailSlot];
            int x = gathered ? party.X : trail.X;
            int y = gathered ? party.Y : trail.Y;
            int dir = gathered ? party.Direction : trail.Direction;
            members.Add(new PartyMemberPose(
                party.Roles.Count + fi, IsFollower: true, party.Followers[fi], x, y, dir, StepFrame3: 0, StepFrame4: 0));
        }
        return party with { Walking = false, Members = Array.AsReadOnly(members.ToArray()) };
    }
}
