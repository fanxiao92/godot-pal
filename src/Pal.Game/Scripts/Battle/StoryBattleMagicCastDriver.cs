using System;
using System.Collections.Generic;
using Godot;
using Pal.Core.Battle;

namespace Pal.Game.Battle;

public enum StoryBattleCastSegmentPhase
{
    PreMagic,
    PartyColorShift,
    BattleFadeIn,
    Completed
}

/// <summary>Observable per-frame snapshot for M9-8/M9-10 0x0092 showMagicCastAnimation.</summary>
public sealed record StoryBattleCastSegmentSnapshot(
    Guid TransitionRequestId,
    StoryBattleCastSegmentPhase Phase,
    int? CasterPartyIndex,
    int? CasterFrameOverride,
    Vector2 CasterPositionOffset,
    int? PreMagicEffectFrame,
    IReadOnlyList<int> PartyColorShifts,
    bool BackupScreenRequested,
    bool FightersUpdateBoundaryReached,
    int FadeStep,
    int? TriggeredSoundId,
    bool IsCompleted);

/// <summary>
/// Deterministic explicit-time host driver for 0x0092 showMagicCastAnimation
/// (script.c:2639-2664, fight.c:2338-2445, battle.c:609-660):
///   1. Optional 17-frame PreMagicAnim (4 step-forward + 2 hold + 10 lpEffectSprite + 1 delay -> frame 6)
///   2. 5-frame party color shift [0, 2, 4, 6, 8]
///   3. VIDEO_BackupScreen + PAL_BattleUpdateFighters boundary
///   4. PAL_BattleFadeScene (12x6 = 72 steps at 16ms)
/// Caller acknowledges TriggerScriptSession.AcknowledgeTransition(RequestId) when IsCompleted becomes true.
/// </summary>
public sealed class StoryBattleMagicCastDriver
{
    private readonly Guid transitionRequestId;
    private readonly BattleMagicCastSegmentSpec spec;
    private readonly int partyCount;

    private StoryBattleCastSegmentPhase phase;
    private StoryBattlePoseClock clock;
    private int stepIndex;
    private bool preMagicSoundTriggered;
    private bool backupEmitted;
    private bool fightersUpdateEmitted;

    public Guid TransitionRequestId => transitionRequestId;
    public BattleMagicCastSegmentSpec Spec => spec;
    public StoryBattleCastSegmentPhase Phase => phase;
    public bool IsCompleted => phase == StoryBattleCastSegmentPhase.Completed;
    public StoryBattleCastSegmentSnapshot Current { get; private set; }

    public StoryBattleMagicCastDriver(
        Guid transitionRequestId,
        BattleMagicCastSegmentSpec spec,
        int partyCount,
        uint startedAtMs)
    {
        this.transitionRequestId = transitionRequestId;
        this.spec = spec ?? throw new ArgumentNullException(nameof(spec));
        this.partyCount = Math.Max(1, partyCount);

        if (spec.IncludePreMagicAnim && spec.PreMagicFrames > 0)
        {
            phase = StoryBattleCastSegmentPhase.PreMagic;
            stepIndex = 0;
            clock = StoryBattlePoseClock.Start(startedAtMs);
        }
        else if (spec.PartyColorShiftSteps.Count > 0)
        {
            phase = StoryBattleCastSegmentPhase.PartyColorShift;
            stepIndex = 0;
            clock = StoryBattlePoseClock.Start(startedAtMs);
        }
        else
        {
            phase = StoryBattleCastSegmentPhase.BattleFadeIn;
            stepIndex = 0;
            clock = StoryBattlePoseClock.Start(startedAtMs, spec.FadeStepMs);
        }

        Current = BuildSnapshot();
    }

    public StoryBattleCastSegmentSnapshot Advance(uint nowMs)
    {
        if (phase == StoryBattleCastSegmentPhase.Completed)
        {
            Current = Current with
            {
                BackupScreenRequested = false,
                FightersUpdateBoundaryReached = false,
                TriggeredSoundId = null,
            };
            return Current;
        }

        var next = clock.Advance(nowMs);
        if (next == clock)
        {
            Current = Current with
            {
                BackupScreenRequested = false,
                FightersUpdateBoundaryReached = false,
                TriggeredSoundId = null,
            };
            return Current;
        }

        clock = next;
        stepIndex++;

        switch (phase)
        {
            case StoryBattleCastSegmentPhase.PreMagic:
                if (stepIndex >= spec.PreMagicFrames)
                {
                    if (spec.PartyColorShiftSteps.Count > 0)
                    {
                        phase = StoryBattleCastSegmentPhase.PartyColorShift;
                        stepIndex = 0;
                        clock = StoryBattlePoseClock.Start(nowMs);
                    }
                    else
                    {
                        EnterFadeIn(nowMs);
                    }
                }
                break;

            case StoryBattleCastSegmentPhase.PartyColorShift:
                if (stepIndex >= spec.PartyColorShiftSteps.Count)
                    EnterFadeIn(nowMs);
                break;

            case StoryBattleCastSegmentPhase.BattleFadeIn:
            {
                int totalFadeSteps = Math.Max(0, spec.FadeOuterPasses * spec.FadeInterleavePhases);
                if (stepIndex >= totalFadeSteps)
                    phase = StoryBattleCastSegmentPhase.Completed;
                break;
            }
        }

        Current = BuildSnapshot();
        return Current;
    }

    private void EnterFadeIn(uint nowMs)
    {
        int totalFadeSteps = Math.Max(0, spec.FadeOuterPasses * spec.FadeInterleavePhases);
        if (totalFadeSteps == 0)
        {
            phase = StoryBattleCastSegmentPhase.Completed;
            return;
        }
        phase = StoryBattleCastSegmentPhase.BattleFadeIn;
        stepIndex = 0;
        clock = StoryBattlePoseClock.Start(nowMs, spec.FadeStepMs);
    }

    // Shared by scripted casts and ordinary action feedback. Each step truncates Y independently.
    internal static (Vector2 Offset, int? Frame, int? Effect) PreMagicPose(int step) =>
        (step switch { 0 => new(-4, -2), 1 => new(-7, -3), 2 => new(-9, -4), _ => new(-10, -4) },
            step >= 6 ? 5 : null, step is >= 6 and < 16 ? step - 6 : null);

    private StoryBattleCastSegmentSnapshot BuildSnapshot()
    {
        var shifts = new int[partyCount];
        int? sfx = null;

        switch (phase)
        {
            case StoryBattleCastSegmentPhase.PreMagic:
            {
                // fight.c:2363-2445:
                //   0..3: step forward by (-(4-i), -(4-i)/2)
                //   4..5: hold 2 frames
                //   6..15: frame 5 + lpEffectSprite[0..9] + WIN95 sound on frame 6
                //   16: post-delay frame
                var (offset, casterFrame, preFxFrame) = PreMagicPose(stepIndex);
                if (stepIndex == 6 && !preMagicSoundTriggered && spec.PreMagicSoundId != 0)
                {
                    preMagicSoundTriggered = true;
                    sfx = spec.PreMagicSoundId;
                }
                return new StoryBattleCastSegmentSnapshot(
                    TransitionRequestId: transitionRequestId,
                    Phase: phase,
                    CasterPartyIndex: spec.PartyIndex,
                    CasterFrameOverride: casterFrame,
                    CasterPositionOffset: offset,
                    PreMagicEffectFrame: preFxFrame,
                    PartyColorShifts: shifts,
                    BackupScreenRequested: false,
                    FightersUpdateBoundaryReached: false,
                    FadeStep: -1,
                    TriggeredSoundId: sfx,
                    IsCompleted: false);
            }

            case StoryBattleCastSegmentPhase.PartyColorShift:
            {
                int shift = spec.PartyColorShiftSteps[Math.Clamp(stepIndex, 0, spec.PartyColorShiftSteps.Count - 1)];
                for (int i = 0; i < partyCount; i++) shifts[i] = shift;
                int? casterFrame = spec.IncludePreMagicAnim && spec.PostPreMagicPlayerFrame >= 0
                    ? spec.PostPreMagicPlayerFrame : null;
                return new StoryBattleCastSegmentSnapshot(
                    TransitionRequestId: transitionRequestId,
                    Phase: phase,
                    CasterPartyIndex: spec.PartyIndex,
                    CasterFrameOverride: casterFrame,
                    CasterPositionOffset: Vector2.Zero,
                    PreMagicEffectFrame: null,
                    PartyColorShifts: shifts,
                    BackupScreenRequested: false,
                    FightersUpdateBoundaryReached: false,
                    FadeStep: -1,
                    TriggeredSoundId: null,
                    IsCompleted: false);
            }

            case StoryBattleCastSegmentPhase.BattleFadeIn:
            {
                bool backup = !backupEmitted && spec.RequiresBackupScreen;
                backupEmitted = true;
                bool updateFighters = !fightersUpdateEmitted && spec.RequiresUpdateFighters;
                fightersUpdateEmitted = true;
                int totalFadeSteps = Math.Max(1, spec.FadeOuterPasses * spec.FadeInterleavePhases);
                return new StoryBattleCastSegmentSnapshot(
                    TransitionRequestId: transitionRequestId,
                    Phase: phase,
                    CasterPartyIndex: spec.PartyIndex,
                    CasterFrameOverride: null,
                    CasterPositionOffset: Vector2.Zero,
                    PreMagicEffectFrame: null,
                    PartyColorShifts: shifts,
                    BackupScreenRequested: backup,
                    FightersUpdateBoundaryReached: updateFighters,
                    FadeStep: Math.Clamp(stepIndex, 0, totalFadeSteps - 1),
                    TriggeredSoundId: null,
                    IsCompleted: false);
            }

            default:
            {
                bool backup = !backupEmitted && spec.RequiresBackupScreen;
                backupEmitted = true;
                bool updateFighters = !fightersUpdateEmitted && spec.RequiresUpdateFighters;
                fightersUpdateEmitted = true;
                return new StoryBattleCastSegmentSnapshot(
                    TransitionRequestId: transitionRequestId,
                    Phase: StoryBattleCastSegmentPhase.Completed,
                    CasterPartyIndex: spec.PartyIndex,
                    CasterFrameOverride: null,
                    CasterPositionOffset: Vector2.Zero,
                    PreMagicEffectFrame: null,
                    PartyColorShifts: shifts,
                    BackupScreenRequested: backup,
                    FightersUpdateBoundaryReached: updateFighters,
                    FadeStep: -1,
                    TriggeredSoundId: null,
                    IsCompleted: true);
            }
        }
    }
}
