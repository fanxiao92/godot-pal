using System;
using System.Collections.Generic;
using Godot;
using Pal.Core.Battle;

namespace Pal.Game.Battle;

/// <summary>One temporary pose relative to the live fighter binding, not a combat mutation.</summary>
public readonly record struct StoryBattleActorPose(ClassicBattleSide Side, int Slot, Vector2 Offset, int? Frame, int Shift = 0,
    int? PreMagicEffectFrame = null);

/// <summary>One resolved action. Hold the wind-up pose while the spell runs on its own clock.</summary>
internal sealed class StoryBattleActionPresentation
{
    private readonly Func<uint, StoryBattleSpellPresentation> startSpell;
    private readonly BattleCooperativeMagicResult? cooperation;
    private readonly ClassicBattleAction? action;
    private readonly bool summon;
    private readonly IReadOnlyList<Vector2I> origins;
    private readonly int lead, tail;
    private StoryBattlePoseClock clock;
    private StoryBattleSpellPresentation? spell;

    public int? MagicObjectId => spell?.MagicObjectId;
    public StoryBattleSpellSnapshot? Spell => spell?.Current;
    public bool IsCompleted => spell is null && clock.Pose >= lead + tail;
    public IReadOnlyList<StoryBattleActorPose> Poses { get; private set; } = [];

    public StoryBattleActionPresentation(uint now, Func<uint, StoryBattleSpellPresentation> startSpell,
        IReadOnlyList<Vector2I> origins, ClassicBattleAction? action = null, BattleMagicVisualSpec? visual = null,
        BattleCooperativeMagicResult? cooperation = null)
    {
        this.startSpell = startSpell;
        this.origins = origins;
        this.action = action;
        summon = visual?.Type == BattleMagicType.Summon;
        this.cooperation = summon ? null : cooperation;
        if (this.cooperation is not null)
        {
            lead = 6 + 3 * (this.cooperation.ContributorPartyIndices.Count - 1) + 5 + 3;
            tail = 4 + 5 + 6;
        }
        else if (action is { Attacker: ClassicBattleSide.Player })
        {
            lead = summon ? 7 : BattleMagicCastSegmentSpec.CanonicalPreMagicFrames;
            tail = 4 + 5;
        }
        clock = StoryBattlePoseClock.Start(now);
        if (lead == 0) spell = startSpell(now);
        Sample();
    }

    // Return true only for a newly delivered fighter pose, never for a held render frame.
    public bool Advance(uint now)
    {
        if (spell is not null)
        {
            spell.Advance(now);
            if (!spell.IsCompleted) return false;
            spell = null;
            clock = new StoryBattlePoseClock(now, lead);
        }
        else
        {
            var next = clock.Advance(now);
            if (next == clock) return false;
            clock = next;
            if (clock.Pose == lead) spell = startSpell(now);
        }
        Sample();
        return spell is null && !IsCompleted;
    }

    private void Sample()
    {
        if (IsCompleted) return;
        if (cooperation is not null) Poses = Formation(cooperation, clock.Pose);
        else if (action is { Attacker: ClassicBattleSide.Player })
        {
            var (offset, frame, effect) = StoryBattleMagicCastDriver.PreMagicPose(clock.Pose);
            Poses = [new(ClassicBattleSide.Player, action.ActorIndex, offset,
                clock.Pose >= lead ? 6 : frame, PreMagicEffectFrame: summon ? null : effect)];
        }
    }

    private IReadOnlyList<StoryBattleActorPose> Formation(BattleCooperativeMagicResult result, int pose)
    {
        // fight.c:3876-3951,4056-4109. Inbound columns count skipped slots; outbound
        // columns count only partners. Never test health again after paying the cost.
        int caster = result.CasterPartyIndex;
        int returning = Math.Max(0, pose - lead - 8);
        int weight = Math.Min(pose + 1, 6) - returning;
        int ready = lead - 8;
        var poses = new List<StoryBattleActorPose>();
        int partner = 0;
        foreach (int slot in result.ContributorPartyIndices)
        {
            bool casting = slot == caster;
            int column = casting ? 0 : returning > 0 ? partner + 1 : slot < caster ? slot + 1 : slot;
            var target = new Vector2I(208 + 26 * column, 157 + 13 * column);
            var position = (origins[slot] * (6 - weight) + target * weight) / 6;
            int raised = casting ? ready : ready - 3 * (++partner);
            int frame = returning > 0 || pose < raised ? 0 : casting && pose >= ready + 5 ? 6 : 5;
            poses.Add(new(ClassicBattleSide.Player, slot, position - origins[slot], frame, casting && frame == 5 ? 6 : 0));
        }
        return poses;
    }
}
