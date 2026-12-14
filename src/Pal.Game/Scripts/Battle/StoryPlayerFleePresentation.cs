using System;
using System.Collections.Generic;
using Godot;
using Pal.Core.Battle;
using Pal.Game.Battle;

namespace Pal.Game;

/// <summary>fight.c 4153-4171 failed-escape presentation: three +4/+2 steps then the escape-fail
/// label holds for eight frames; poses advance on the shared 40ms battle pose clock.</summary>
public static class StoryPlayerFleePresentation
{
    public const int LabelPose = 3;
    public const long Duration = 11;
    public static StoryPlayerFleeSnapshot At(int pose, Vector2 origin, int partyIndex) =>
        new(partyIndex, pose < LabelPose ? 0 : 1,
            new Vector2(4 * Math.Min(pose + 1, LabelPose), 2 * Math.Min(pose + 1, LabelPose)));
}

/// <summary>battle.c 1458-1528 PAL_BattlePlayerEscape: every living member walks off together
/// for sixteen frames (party-column steps +4/+6, +4/+4 or +6/+3, battle.c 1493-1516), then all
/// players — the dead included — leave the screen (pos 9999, battle.c 1519-1526); poses advance
/// on the shared 40ms clock. Only the living walk; the dead stay visible at their home
/// positions through the walk-off (fight.c 952-957 keeps drawing them) and leave with the
/// party at the final removal frame.</summary>
public static class StoryPlayerEscapePresentation
{
    public const long Duration = 17;
    // The snapshots carry only the relative walk-off offset; the view adds each member's own
    // visual origin (PlayerOrigins columns) when drawing.
    public static IReadOnlyList<StoryPlayerFleeSnapshot> At(int pose, IReadOnlyList<ClassicBattlePlayerView> members)
    {
        var walking = new List<StoryPlayerFleeSnapshot>();
        for (int member = 0; member < members.Count; member++)
        {
            if (pose >= Duration - 1)
            {
                // battle.c 1519-1526: the removal loop carries EVERY member, dead included.
                walking.Add(new(member, 0, new Vector2(9999, 9999)));
                continue;
            }
            if (members[member].Hp == 0) continue;
            (int X, int Y) step = member switch { 0 when members.Count > 1 => (4, 6), 2 => (6, 3), _ => (4, 4) };
            int steps = Math.Min(pose + 1, 16);
            walking.Add(new(member, 0, new Vector2(step.X * steps, step.Y * steps)));
        }
        return walking;
    }
}
