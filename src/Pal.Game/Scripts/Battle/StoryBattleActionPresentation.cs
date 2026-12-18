using System;
using System.Collections.Generic;
using Godot;
using Pal.Core.Battle;
using Pal.Game.Profiles;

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
    private readonly CheckedBattleVisualEnemySlot? enemy;
    private readonly int fireDelay, attackStart;
    private readonly IReadOnlyList<Vector2I> origins;
    private readonly int lead, tail;
    private StoryBattlePoseClock clock;
    private StoryBattleSpellPresentation? spell;

    private readonly StoryBattleSpellSnapshot? preparation;
    public int? MagicObjectId => spell?.MagicObjectId ?? preparation?.MagicObjectId;
    public StoryBattleSpellSnapshot? Spell => clock.Pose < lead ? preparation : spell?.Current;
    public bool IsCompleted => spell is null && clock.Pose >= lead + tail;
    public IReadOnlyList<StoryBattleActorPose> Poses { get; private set; } = [];

    public StoryBattleActionPresentation(uint now, Func<uint, StoryBattleSpellPresentation> startSpell,
        IReadOnlyList<Vector2I> origins, ClassicBattleAction? action = null, BattleMagicVisualSpec? visual = null,
        BattleCooperativeMagicResult? cooperation = null, CheckedBattleVisualEnemySlot? enemy = null)
    {
        this.startSpell = startSpell;
        this.origins = origins;
        this.action = action;
        summon = visual?.Type == BattleMagicType.Summon;
        this.cooperation = summon ? null : cooperation;
        this.enemy = enemy;
        if (enemy is not null)
        {
            fireDelay = visual!.FireDelay;
            attackStart = 2 + (enemy.MagicFrames == 0 ? 1 : enemy.MagicFrames * enemy.ActWaitFrames);
            lead = attackStart + (fireDelay == 0 ? (enemy.AttackFrames + 1) * enemy.ActWaitFrames : 0);
        }
        else if (this.cooperation is not null)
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
        else preparation = StoryBattleSpellSnapshot.Preparing(visual!, origins.Count);
        Sample();
    }

    // Return true only for a newly delivered fighter pose, never for a held render frame.
    public bool Advance(uint now)
    {
        if (spell is not null)
        {
            int previous = spell.EffectStep;
            spell.Advance(now);
            if (!spell.IsCompleted)
            {
                if (enemy is not null && previous != spell.EffectStep) Sample();
                return false;
            }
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
        return enemy is null && spell is null && !IsCompleted;
    }

    private void Sample()
    {
        if (IsCompleted) return;
        if (enemy is not null)
        {
            int pose = clock.Pose;
            int? frame = null;
            // Timed poses with zero wait are skipped, but their last frame is held during fire.
            if (pose >= attackStart)
            {
                int attack = fireDelay == 0
                    ? pose == lead ? enemy.AttackFrames : (pose - attackStart) / enemy.ActWaitFrames
                    : Math.Clamp((spell?.EffectStep ?? 0) - fireDelay + 1, 0, enemy.AttackFrames);
                if (attack > 0 || enemy.MagicFrames > 0 || fireDelay == 0)
                    frame = enemy.IdleFrames + enemy.MagicFrames - 1 + attack;
            }
            else if (pose >= 2 && enemy.MagicFrames > 0)
                frame = enemy.IdleFrames + (pose - 2) / enemy.ActWaitFrames;
            Poses = [new(ClassicBattleSide.Enemy, action!.ActorIndex, pose == 0 ? new(12, 6) : new(16, 8), frame)];
        }
        else if (cooperation is not null) Poses = Formation(cooperation, clock.Pose);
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
