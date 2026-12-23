namespace Pal.Core.Exploration;

public enum ExplorationMovementMode { Classic, Smooth }

public sealed record ExplorationState(StaticLeader Leader, bool IsWalking, StaticScenePlan Plan);

public sealed class ExplorationSession
{
    internal StaticSceneRules Rules => rules;
    private StaticSceneRules rules;
    public IReadOnlyList<SceneObject> Objects => rules.Objects;
    private bool hasUpdated;
    private uint nextDeadline;
    public ExplorationState Current { get; private set; }

    public ExplorationSession(StaticSceneRules rules, StaticLeader initialLeader)
    {
        this.rules = rules;
        Current = new(initialLeader, false, rules.BuildPlan(initialLeader));
    }

    internal bool IsUpdateDue(uint ticksMilliseconds) => !hasUpdated || unchecked((int)(nextDeadline - ticksMilliseconds)) <= 0;

    internal SceneSearchMatch? FindSearchTarget() => rules.FindSearchTarget(Current.Leader);

    internal void PrepareSearch(ushort objectId)
    {
        var obj = rules.Objects.Single(o => o.Id == objectId);
        if (obj.SpriteFrames * 4 <= obj.CurrentFrame) return;
        var facing = obj with { CurrentFrame = 0, Direction = (ushort)((Current.Leader.Direction + 2) % 4) };
        var posed = rules.WithObjects(rules.Objects.Select(o => o.Id == objectId ? facing : o));
        // PAL_Search explicitly uses direction * 3 for the party, not its walking stride.
        var plan = posed.BuildPlan(Current.Leader, Current.Leader.Direction * 3);
        rules = posed;
        Current = new(Current.Leader, false, plan);
    }

    internal void SaveTriggerEntry(ushort objectId, ushort returnEntry) =>
        rules = rules.WithObjects(rules.Objects.Select(o => o.Id == objectId ? o with { TriggerEntry = returnEntry } : o));

    // The dynamic event world (script.c object/PC changes) swaps the immutable rule set and
    // optionally the leader; the retained plan is rebuilt from the current leader position.
    internal void ReplaceRules(StaticSceneRules replaced, StaticLeader? leader = null)
    {
        var next = leader ?? Current.Leader;
        var plan = replaced.BuildPlan(next);
        rules = replaced;
        Current = new(next, false, plan);
    }

    public bool Update(uint ticksMilliseconds, int? direction)
    {
        if (direction is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(direction));
        // SDL_TICKS_PASSED: comparisons require tick differences smaller than 2^31 ms.
        if (!IsUpdateDue(ticksMilliseconds)) return false;
        Step(direction);
        nextDeadline = unchecked(ticksMilliseconds + 100);
        hasUpdated = true;
        return true;
    }

    internal StaticLeader? StepTarget(int facing)
    {
        var leader = Current.Leader;
        short x = unchecked((short)(leader.X + (facing is 0 or 1 ? -16 : 16)));
        short y = unchecked((short)(leader.Y + (facing is 1 or 2 ? -8 : 8)));
        if (rules.IsBlocked(x, y, checkRange: true, checkObjects: true, selfObjectId: 0)) return null;
        return leader with { X = x, Y = y, Direction = facing, StepPhase = (leader.StepPhase + 1) % 4 };
    }

    private void Step(int? direction)
    {
        int facing = direction ?? Current.Leader.Direction;
        if (direction.HasValue && TryStep(facing)) return;
        var standing = Current.Leader with { Direction = facing, StepPhase = (Current.Leader.StepPhase & 2) ^ 2 };
        Current = new(standing, false, rules.BuildPlan(standing));
    }

    // A failed smooth landing must not apply the classic standing phase change.
    internal bool TryStep(int facing)
    {
        if (StepTarget(facing) is not { } leader) return false;
        int frameIndex = leader.WalkFramesWord == 4 ? facing * 4 + leader.StepPhase
            : facing * 3 + (leader.StepPhase % 2 == 0 ? 0 : (leader.StepPhase + 1) / 2);
        Current = new(leader, true, rules.BuildPlan(leader, frameIndex));
        return true;
    }
}
