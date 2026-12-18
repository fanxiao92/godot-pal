using System;
using System.Collections.Generic;
using Godot;
using Pal.Core.Battle;
using Pal.Game.Profiles;

namespace Pal.Game.Battle;

/// <summary>One temporary pose relative to the live fighter binding, not a combat mutation.</summary>
public readonly record struct StoryBattleActorPose(ClassicBattleSide Side, int Slot, Vector2 Offset, int? Frame, int Shift = 0,
    int? PreMagicEffectFrame = null, int? DisplayedHp = null);

/// <summary>One resolved action. Hold the wind-up pose while the spell runs on its own clock.</summary>
internal sealed class StoryBattleActionPresentation
{
    private readonly Func<uint, StoryBattleSpellPresentation>? startSpell;
    private readonly BattleCooperativeMagicResult? cooperation;
    private readonly ClassicBattleAction? action;
    private readonly bool summon;
    private readonly CheckedBattleVisualEnemySlot? enemy;
    private readonly int fireDelay, attackStart;
    private readonly ClassicBattleView? combat;
    private int? enemyFrame;
    private readonly IReadOnlyList<Vector2I> origins;
    private readonly int lead, tail, resultPose;
    private readonly (BattleStealResult Result, Vector2 Position)? theft;
    private StoryBattlePoseClock clock;
    private StoryBattleSpellPresentation? spell;

    private readonly StoryBattleSpellSnapshot? preparation;
    public bool HasSpell => startSpell is not null;
    public int? MagicObjectId => spell?.MagicObjectId ?? preparation?.MagicObjectId;
    public StoryBattleSpellSnapshot? Spell => clock.Pose < lead ? preparation : spell?.Current;
    public int[] PlayersBefore { get; }
    public int[] EnemiesBefore { get; }
    public BattleStealResult? Loot => ResultVisible && clock.Pose == resultPose
        && theft is { Result: { Succeeded: true } result } && (result.StolenItemId > 0 || result.StolenCash > 0)
        ? result : null;
    public bool ResultVisible => spell is null ? clock.Pose >= resultPose : spell.SummonImpactPose.HasValue;
    public bool IsCompleted => spell is null && clock.Pose >= resultPose + tail;
    public IReadOnlyList<StoryBattleActorPose> Poses { get; private set; } = [];

    public StoryBattleActionPresentation(uint now, Func<uint, StoryBattleSpellPresentation>? startSpell,
        IReadOnlyList<Vector2I> origins, int[] playersBefore, int[] enemiesBefore,
        ClassicBattleView? combat = null, BattleMagicVisualSpec? visual = null,
        BattleCooperativeMagicResult? cooperation = null, CheckedBattleVisualEnemySlot? enemy = null,
        (BattleStealResult Result, Vector2 Position)? theft = null)
    {
        this.startSpell = startSpell;
        this.origins = origins;
        PlayersBefore = playersBefore;
        EnemiesBefore = enemiesBefore;
        this.combat = combat;
        action = combat?.LastAction;
        summon = visual?.Type == BattleMagicType.Summon;
        this.cooperation = summon ? null : cooperation;
        this.enemy = enemy;
        if (enemy is not null)
        {
            tail = 5 + 1 + 8;
            fireDelay = visual!.FireDelay;
            attackStart = 2 + (enemy.MagicFrames == 0 ? 1 : enemy.MagicFrames * enemy.ActWaitFrames);
            lead = attackStart + (fireDelay == 0 ? (enemy.AttackFrames + 1) * enemy.ActWaitFrames : 0);
        }
        else if (action is { FriendlyFire: true })
        {
            lead = 4 + 2 + 5 + 2;
            tail = 4 + 4;
        }
        else if (action?.ItemObjectId is not null)
        {
            lead = action.TargetsAlly ? 4 + 13 : 4 + 2 + 8 + 2;
            tail = 8;
        }
        else if (this.cooperation is not null)
        {
            lead = 6 + 3 * (this.cooperation.ContributorPartyIndices.Count - 1) + 5 + 3;
            tail = 4 + 5 + 6;
        }
        else if (action is { Attacker: ClassicBattleSide.Player })
        {
            lead = summon ? 7 : BattleMagicCastSegmentSpec.CanonicalPreMagicFrames;
            // Summons keep their own impact clock until the outgoing scene has faded.
            tail = summon ? 0 : 4 + 5;
        }
        this.theft = theft;
        resultPose = lead + (theft is not null ? 10 : 0);
        clock = StoryBattlePoseClock.Start(now);
        if (lead == 0) spell = startSpell?.Invoke(now);
        else if (visual is not null) preparation = StoryBattleSpellSnapshot.Preparing(visual, origins.Count);
        Sample();
    }

    // Return true only for a newly delivered fighter pose, never for a held render frame.
    public bool Advance(uint now)
    {
        // The centered result window holds its own elapsed time, not 35 render updates.
        if (Loot is not null && unchecked(now - clock.PoseStartedAt) < 1400u) return false;
        if (spell is not null)
        {
            int previous = spell.EffectStep;
            int? previousImpact = spell.SummonImpactPose;
            spell.Advance(now);
            if (!spell.IsCompleted)
            {
                if (spell.SummonImpactPose is int impact)
                {
                    if (previousImpact == impact) return false;
                    if (impact >= StoryBattleSpellPresentation.SummonBackupPose)
                    {
                        Poses = [];
                        return false;
                    }
                    Sample();
                    return true;
                }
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
            if (clock.Pose == lead) spell = startSpell?.Invoke(now);
        }
        Sample();
        return (enemy is null || clock.Pose >= lead + 6) && spell is null && !IsCompleted;
    }

    private void Sample()
    {
        if (IsCompleted) return;
        if (enemy is not null)
        {
            SampleEnemyCast(enemy, clock.Pose);
            return;
        }
        if (action is not { Attacker: ClassicBattleSide.Player } || combat is null) return;
        var poses = new List<StoryBattleActorPose>();
        if (action.FriendlyFire)
            SampleAllyStrike(poses, action, combat.Players[action.TargetIndex], clock.Pose);
        else if (theft is { } attempt && spell is null && clock.Pose >= lead)
        {
            int step = clock.Pose - lead;
            if (step < 9)
            {
                int target = attempt.Result.EnemySlot;
                int offset = (target - action.ActorIndex) * 8;
                int moves = Math.Min(5, step);
                int distance = moves * 8 + moves * (moves - 1) / 2 + (step > 5 ? 1 : 0);
                Vector2 position = attempt.Position + new Vector2(64 - offset - distance, 22 + offset - 4 * moves);
                poses.Add(new(ClassicBattleSide.Player, action.ActorIndex, position - (Vector2)origins[action.ActorIndex], 10));
                if (step == 5) poses.Add(new(ClassicBattleSide.Enemy, target, Vector2.Zero, null, 6));
            }
        }
        else if (action is { ItemObjectId: not null, TargetsAlly: false })
        {
            if (clock.Pose < lead + 4)
            {
                var (offset, frame, _) = StoryBattleMagicCastDriver.PreMagicPose(clock.Pose);
                poses.Add(new(ClassicBattleSide.Player, action.ActorIndex, offset, clock.Pose >= 14 ? 6 : frame));
            }
        }
        else if (action.ItemObjectId is not null)
        {
            // Four waiting poses, then a 0..6..0 pulse, followed by UpdateFighters.
            if (clock.Pose >= 4 && !ResultVisible)
            {
                poses.Add(new(ClassicBattleSide.Player, action.ActorIndex, new(-15, -7), 5));
                int shift = 6 - Math.Abs(clock.Pose - 10);
                for (int slot = 0; slot < origins.Count; slot++)
                    if (action.AttackAll || action.TargetIndex == slot)
                        poses.Add(new(ClassicBattleSide.Player, slot, Vector2.Zero, null, shift));
            }
        }
        else if (cooperation is not null) Formation(poses, cooperation, clock.Pose);
        else
        {
            var (offset, frame, effect) = StoryBattleMagicCastDriver.PreMagicPose(clock.Pose);
            poses.Add(new(ClassicBattleSide.Player, action.ActorIndex, offset,
                clock.Pose >= lead ? 6 : frame, PreMagicEffectFrame: summon ? null : effect));
        }
        if (!ResultVisible)
            for (int i = 0; i < Math.Min(PlayersBefore.Length, combat.Players.Count); i++)
                if (PlayersBefore[i] != combat.Players[i].Hp)
                    poses.Add(new(ClassicBattleSide.Player, i, Vector2.Zero, null, DisplayedHp: PlayersBefore[i]));

        // Keep only the struck slots bound through the three recoil poses and the return.
        int hit = spell?.SummonImpactPose ?? clock.Pose - resultPose;
        if (hit < 4)
        {
            int x = !ResultVisible ? 0 : hit switch { 0 => -8, 1 => -4, 2 => -6, _ => 0 };
            for (int i = 0; i < Math.Min(EnemiesBefore.Length, combat.Enemies.Count); i++)
            {
                if (EnemiesBefore[i] <= combat.Enemies[i].Hp) continue;
                poses.Add(new(ClassicBattleSide.Enemy, i, new(x, 0), null, x == -4 ? 6 : 0,
                    DisplayedHp: ResultVisible ? combat.Enemies[i].Hp : EnemiesBefore[i]));
            }
        }
        Poses = poses;
    }

    // The action already contains the randomly chosen living ally. Do not pick a new target.
    private void SampleAllyStrike(List<StoryBattleActorPose> poses, ClassicBattleAction strike,
        ClassicBattlePlayerView target, int pose)
    {
        if (pose >= 17) return;
        int slot = strike.TargetIndex;
        Vector2 dash = origins[slot] - origins[strike.ActorIndex] + new Vector2I(30, 12);
        int frame = pose switch { 0 or 2 => 8, < 6 => 0, < 11 => 8, _ => 9 };
        poses.Add(new(ClassicBattleSide.Player, strike.ActorIndex, pose < 6 ? Vector2.Zero : dash, frame));
        int rest = StoryEnemyAttackPresentation.RestFrame(PlayersBefore[slot], target.MaxHp);
        if (target.IsDefending && rest == 0) rest = 3;
        poses.Add(new(ClassicBattleSide.Player, slot, pose < 11 ? Vector2.Zero : new(-12, -6), rest, pose == 12 ? 6 : 0));
    }

    private void SampleEnemyCast(CheckedBattleVisualEnemySlot caster, int pose)
    {
        var poses = new List<StoryBattleActorPose>();
        int impact = pose - lead;
        if (!ResultVisible)
        {
            // Timed poses with zero wait are skipped, but their last frame is held during fire.
            if (pose >= attackStart)
            {
                int attack = fireDelay == 0
                    ? pose == lead ? caster.AttackFrames : (pose - attackStart) / caster.ActWaitFrames
                    : Math.Clamp((spell?.EffectStep ?? 0) - fireDelay + 1, 0, caster.AttackFrames);
                if (attack > 0 || caster.MagicFrames > 0 || fireDelay == 0)
                    enemyFrame = caster.IdleFrames + caster.MagicFrames - 1 + attack;
            }
            else if (pose >= 2 && caster.MagicFrames > 0)
                enemyFrame = caster.IdleFrames + (pose - 2) / caster.ActWaitFrames;
        }
        if (impact < 5)
            poses.Add(new(ClassicBattleSide.Enemy, action!.ActorIndex, pose == 0 ? new(12, 6) : new(16, 8), enemyFrame));
        else if (impact == 5)
            poses.Add(new(ClassicBattleSide.Enemy, action!.ActorIndex, Vector2.Zero, 0));

        // fight.c:4860-4907: cumulative displacement, then one hold before UpdateFighters.
        for (int i = 0; i < Math.Min(PlayersBefore.Length, combat!.Players.Count); i++)
        {
            var player = combat.Players[i];
            if (PlayersBefore[i] == player.Hp) continue;
            if (!ResultVisible)
            {
                int frame = StoryEnemyAttackPresentation.RestFrame(PlayersBefore[i], player.MaxHp);
                if (player.IsDefending && frame == 0) frame = 3;
                foreach (var record in combat.LastActionTargets)
                    if (record.TargetIndex == i && record.Evaded && pose >= lead) frame = 3;
                poses.Add(new(ClassicBattleSide.Player, i, Vector2.Zero, frame, DisplayedHp: PlayersBefore[i]));
            }
            else if (impact < 6 && PlayersBefore[i] > player.Hp)
            {
                Vector2 offset = impact switch { 0 => Vector2.Zero, 1 => new(4, 2), 2 => new(6, 3), _ => new(7, 3) };
                poses.Add(new(ClassicBattleSide.Player, i, offset, 4, impact < 3 ? 6 : 0));
            }
        }
        Poses = poses;
    }

    private void Formation(List<StoryBattleActorPose> poses, BattleCooperativeMagicResult result, int pose)
    {
        // fight.c:3876-3951,4056-4109. Inbound columns count skipped slots; outbound
        // columns count only partners. Never test health again after paying the cost.
        int caster = result.CasterPartyIndex;
        int returning = Math.Max(0, pose - lead - 8);
        int weight = Math.Min(pose + 1, 6) - returning;
        int ready = lead - 8;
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
    }
}
