namespace Pal.Core.Events;

internal record struct NpcMovementPose(int X, int Y, int Direction, int Frame);
internal readonly record struct NpcTargetStep(NpcMovementPose Pose, bool Arrived, bool Stepped, int AnimatedFrame);

/// <summary>PAL_NPCWalkOneStep over value fields. World and private battle scripts use the
/// same narrowing and animation rule; neither caller supplies a mutable world to this rule.</summary>
internal static class NpcMovementRules
{
    internal static (int X, int Y)? PlaceInFront(bool active, int leaderX, int leaderY, int direction,
        Pal.Core.Exploration.StaticSceneRules? rules)
    {
        if (!active) return null;
        int x = leaderX + (direction is 0 or 1 ? -16 : 16);
        int y = leaderY + (direction is 1 or 2 ? -8 : 8);
        if (rules is not null && rules.IsBlocked(x, y, checkRange: false, checkObjects: false)) return null;
        return (unchecked((ushort)x), unchecked((ushort)y));
    }

    internal static bool CanStep(int objectId, uint frameNumber) => ((objectId & 1) ^ ((int)frameNumber & 1)) != 0;

    internal static NpcTargetStep Towards(NpcMovementPose pose, int targetX, int targetY, int speed, int spriteFrames)
    {
        int xOffset = targetX - pose.X, yOffset = targetY - pose.Y;
        int direction = yOffset < 0 ? (xOffset < 0 ? 1 : 2) : (xOffset < 0 ? 0 : 3);
        bool stepped = !(Math.Abs(xOffset) < speed * 2 || Math.Abs(yOffset) < speed * 2);
        var next = stepped ? Step(pose, direction, speed, spriteFrames) :
            pose with { X = targetX, Y = targetY, Direction = direction };
        bool arrived = next.X == targetX && next.Y == targetY;
        return new(arrived ? next with { Frame = 0 } : next, arrived, stepped, next.Frame);
    }

    internal static NpcMovementPose Face(NpcMovementPose pose, int direction, int frame) => pose with
    {
        Direction = direction == 0xffff ? pose.Direction : direction,
        Frame = frame == 0xffff ? pose.Frame : frame
    };

    internal static NpcMovementPose OffsetStep(NpcMovementPose pose, int xOffset, int yOffset, int spriteFrames) =>
        Step(pose with { X = unchecked((ushort)(pose.X + xOffset)), Y = unchecked((ushort)(pose.Y + yOffset)) },
            pose.Direction, 0, spriteFrames);

    internal static NpcMovementPose Step(NpcMovementPose pose, int direction, int speed, int spriteFrames)
    {
        int x = unchecked((short)(pose.X + (direction is 0 or 1 ? -2 : 2) * speed));
        int y = unchecked((short)(pose.Y + (direction is 1 or 2 ? -1 : 1) * speed));
        int frame = spriteFrames > 0 ? (pose.Frame + 1) % (spriteFrames == 3 ? 4 : spriteFrames) : pose.Frame;
        return new(x, y, direction, frame);
    }
    internal static NpcMovementPose Chase(NpcMovementPose pose, int callerId, int spriteFrames,
        int leaderX, int leaderY, int chaseRange, uint frameNumber, int chaseRangeWord, int speedWord,
        bool floating, Pal.Core.Exploration.StaticSceneRules? rules, Pal.Core.Battle.IBattleRandom? random)
    {
        var obj = pose;
        int range = chaseRangeWord == 0 ? 8 : chaseRangeWord;
        int speed = speedWord == 0 ? 4 : speedWord;
        int monsterSpeed = 0;

        if (chaseRange != 0)
        {
            int dx = leaderX - obj.X;
            int dy = leaderY - obj.Y;
            if (dx == 0) dx = (random?.NextInclusive(0, 1) ?? 0) != 0 ? -1 : 1;
            if (dy == 0) dy = (random?.NextInclusive(0, 1) ?? 0) != 0 ? -1 : 1;

            // Snap center computation (script.c:356-388)
            int prevX = obj.X, prevY = obj.Y;
            int remX = prevX % 32, remY = prevY % 16;
            int tx = prevX / 32, ty = prevY / 16, tl = 0;
            if (remX + remY * 2 >= 16)
            {
                if (remX + remY * 2 >= 48) { tx++; ty++; }
                else if (32 - remX + remY * 2 < 16) tx++;
                else if (32 - remX + remY * 2 < 48) tl = 1;
                else ty++;
            }
            int snappedX = tx * 32 + tl * 16;
            int snappedY = ty * 16 + tl * 8;

            if (Math.Abs(dx) + Math.Abs(dy) * 2 < range * 32 * chaseRange)
            {
                obj.Direction = dx < 0 ? (dy < 0 ? 1 : 0) : (dy < 0 ? 2 : 3);
                int probeX = obj.X + (dx != 0 ? Math.Sign(dx) * 16 : 0);
                int probeY = obj.Y + (dy != 0 ? Math.Sign(dy) * 8 : 0);

                if (floating)
                {
                    monsterSpeed = speed;
                }
                else
                {
                    bool blocked = rules is not null && rules.IsBlocked(probeX, probeY, checkRange: false, checkObjects: true, (ushort)callerId);
                    if (!blocked)
                    {
                        monsterSpeed = speed;
                    }
                    else
                    {
                        obj.X = snappedX;
                        obj.Y = snappedY;
                    }
                    int[] nudgeX = [-4, -4, 4, 4];
                    int[] nudgeY = [2, -2, -2, 2];
                    for (int l = 0; l < 4; l++)
                    {
                        obj.X = unchecked((ushort)(obj.X + nudgeX[l]));
                        obj.Y = unchecked((ushort)(obj.Y + nudgeY[l]));
                        if (rules is not null && rules.IsBlocked(obj.X, obj.Y, checkRange: false, checkObjects: false))
                        {
                            obj.X = snappedX;
                            obj.Y = snappedY;
                        }
                    }
                }
            }
        }
        else
        {
            if ((frameNumber & 1) != 0)
                obj.Direction = (obj.Direction + 1) % 4;
        }

        return Step(obj, obj.Direction, monsterSpeed, spriteFrames);
    }
}
