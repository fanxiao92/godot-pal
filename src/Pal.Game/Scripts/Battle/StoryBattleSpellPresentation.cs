using System;
using System.Collections.Generic;
using Godot;
using Pal.Core.Battle;

namespace Pal.Game.Battle;

/// <summary>Exact SDLPAL fight.c MAGIC_TYPE bottom-center anchor resolver (M9-10 #315).</summary>
public static class StoryBattleMagicAnchors
{
    // fight.c:2766 player kMagicTypeAttackAll 3 dispersed enemy-side anchors
    private static readonly Vector2[] PlayerAttackAllBase = [new(70, 140), new(100, 110), new(160, 100)];
    // fight.c:2991 enemy kMagicTypeAttackAll 3 dispersed party-side anchors
    private static readonly Vector2[] EnemyAttackAllBase = [new(180, 180), new(234, 170), new(270, 146)];
    // fight.c:2798 / 3023 kMagicTypeAttackWhole
    private static readonly Vector2 PlayerAttackWholeBase = new(120, 100);
    private static readonly Vector2 EnemyAttackWholeBase = new(240, 150);
    // fight.c:2803 / 3028 kMagicTypeAttackField
    private static readonly Vector2 AttackFieldBase = new(160, 200);
    // fight.c:3143 kMagicTypeSummon
    private static readonly Vector2 SummonBase = new(240, 165);

    public static Vector2[] Resolve(
        BattleMagicVisualSpec spec,
        bool casterIsPlayer,
        int targetSlot,
        IReadOnlyList<Vector2> playerPositions,
        IReadOnlyList<Vector2> enemyPositions)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(playerPositions);
        ArgumentNullException.ThrowIfNull(enemyPositions);

        var offset = new Vector2(spec.XOffset, spec.YOffset);
        switch (spec.Type)
        {
            case BattleMagicType.Normal:
            {
                var list = casterIsPlayer ? enemyPositions : playerPositions;
                if (list.Count == 0) return [offset];
                int idx = Math.Clamp(targetSlot, 0, list.Count - 1);
                return [list[idx] + offset];
            }
            case BattleMagicType.AttackAll:
            {
                var bases = casterIsPlayer ? PlayerAttackAllBase : EnemyAttackAllBase;
                return [bases[0] + offset, bases[1] + offset, bases[2] + offset];
            }
            case BattleMagicType.AttackWhole:
                return [(casterIsPlayer ? PlayerAttackWholeBase : EnemyAttackWholeBase) + offset];
            case BattleMagicType.AttackField:
                return [AttackFieldBase + offset];
            case BattleMagicType.ApplyToPlayer:
            {
                if (playerPositions.Count == 0) return [offset];
                int idx = Math.Clamp(targetSlot, 0, playerPositions.Count - 1);
                return [playerPositions[idx] + offset];
            }
            case BattleMagicType.ApplyToParty:
            {
                var result = new Vector2[playerPositions.Count];
                for (int i = 0; i < playerPositions.Count; i++)
                    result[i] = playerPositions[i] + offset;
                return result;
            }
            case BattleMagicType.Trance:
            {
                if (playerPositions.Count == 0) return [offset];
                int idx = Math.Clamp(targetSlot, 0, playerPositions.Count - 1);
                return [playerPositions[idx] + offset];
            }
            case BattleMagicType.Summon:
                return [SummonBase + offset];
            default:
                return [offset];
        }
    }
}

/// <summary>Observable per-frame snapshot emitted by <see cref="StoryBattleSpellPresentation"/>
/// and consumed by <see cref="PalStoryBattleView"/>.</summary>
public sealed record StoryBattleSpellSnapshot(
    int MagicObjectId,
    BattleMagicType MagicType,
    int FireEffectId,
    int FireFrameIndex,
    IReadOnlyList<Vector2> Anchors,
    short LayerOffset,
    int SummonChunkIndex,
    int SummonFrameIndex,
    Vector2 SummonPosition,
    bool SummonColorShift,
    int BackgroundColorShift,
    IReadOnlyList<int> PlayerColorShifts,
    int AddedWave,
    int ShakeOffsetY,
    int FadeStep,
    bool BackupScreenRequested,
    bool ShouldBakePersistentBackground,
    int? TriggeredSoundId,
    bool IsCompleted)
{
    // The accepted spell is observable throughout preparation. No effect, sound, bake or
    // checkpoint frame is due until the independent spell clock actually starts.
    internal static StoryBattleSpellSnapshot Preparing(BattleMagicVisualSpec spec, int partyCount) => new(
        spec.MagicObjectId, spec.Type, FireEffectId: -1, FireFrameIndex: -1, Anchors: [], LayerOffset: 0,
        SummonChunkIndex: -1, SummonFrameIndex: -1, SummonPosition: Vector2.Zero, SummonColorShift: false,
        BackgroundColorShift: 0, PlayerColorShifts: new int[partyCount], AddedWave: 0, ShakeOffsetY: 0,
        FadeStep: -1, BackupScreenRequested: false, ShouldBakePersistentBackground: false,
        TriggeredSoundId: null, IsCompleted: false);
}

/// <summary>
/// Deterministic explicit-time driver for battle spell / cooperative / enemy / summon animations
/// (WIN95 semantics: (wSpeed + 5) * 10 ms variable frame-rate, frame-0 wSound trigger,
/// 16ms PAL_BattleFadeScene for summon, wWave overlay, wShake tail, and wKeepEffect == 0xFFFF bake).
/// </summary>
public sealed class StoryBattleSpellPresentation
{
    private enum Stage
    {
        OffensiveOrDefensiveFrames,
        DefensiveColorShift,
        SummonBrighten,
        SummonFadeIn,
        SummonSpriteAnim,
        SummonFollowUp,
        SummonImpact,
        SummonFadeOut,
        Completed
    }

    private readonly BattleMagicVisualSpec spec;
    private readonly bool casterIsPlayer;
    private readonly int targetSlot;
    private readonly int partyCount;
    private readonly int spriteFrameCount;
    private readonly int baseScreenWave;
    private readonly IReadOnlyList<Vector2> playerPositions;
    private readonly IReadOnlyList<Vector2> enemyPositions;
    private readonly Func<int, int> fireFrameCountResolver;

    private Stage stage;
    private StoryBattlePoseClock clock;
    private int stepIndex;
    private bool soundDispatched;
    private bool backupEmitted;
    private StoryBattleSpellPresentation? followUpDriver;

    public bool IsCompleted => stage == Stage.Completed;
    public int MagicObjectId => spec.MagicObjectId;
    // Unlike the sprite index this does not wrap when the effect loops.
    internal int EffectStep => stepIndex;
    // Post-magic recoil and delay run with the summon still in the scene (fight.c:899-911).
    internal const int SummonBackupPose = 4 + 5;
    internal int? SummonImpactPose => stage switch
    {
        Stage.SummonImpact => stepIndex,
        Stage.SummonFadeOut => SummonBackupPose + 1,
        _ => null,
    };
    public int CurrentFrameDurationMs => clock.FrameDurationMs;
    public StoryBattleSpellSnapshot Current { get; private set; }

    public StoryBattleSpellPresentation(
        BattleMagicVisualSpec spec,
        bool casterIsPlayer,
        int targetSlot,
        int spriteFrameCount,
        IReadOnlyList<Vector2> playerPositions,
        IReadOnlyList<Vector2> enemyPositions,
        uint startedAtMs,
        int baseScreenWave = 0,
        Func<int, int>? fireFrameCountResolver = null)
    {
        this.spec = spec ?? throw new ArgumentNullException(nameof(spec));
        this.casterIsPlayer = casterIsPlayer;
        this.targetSlot = targetSlot;
        this.spriteFrameCount = Math.Max(0, spriteFrameCount);
        this.playerPositions = playerPositions ?? throw new ArgumentNullException(nameof(playerPositions));
        this.enemyPositions = enemyPositions ?? throw new ArgumentNullException(nameof(enemyPositions));
        this.partyCount = playerPositions.Count;
        this.baseScreenWave = baseScreenWave;
        this.fireFrameCountResolver = fireFrameCountResolver ?? (_ => 1);

        if (spec.Type == BattleMagicType.Summon)
        {
            stage = Stage.SummonBrighten;
            stepIndex = 0;
            clock = StoryBattlePoseClock.Start(startedAtMs);
        }
        else if (this.spriteFrameCount == 0)
        {
            stage = Stage.Completed;
            stepIndex = 0;
            clock = StoryBattlePoseClock.StartForMagicSpeed(startedAtMs, spec.Speed);
        }
        else
        {
            stage = Stage.OffensiveOrDefensiveFrames;
            stepIndex = 0;
            clock = StoryBattlePoseClock.StartForMagicSpeed(startedAtMs, spec.Speed);
        }

        Current = BuildSnapshot(startedAtMs, includeFrameZeroSound: true);
    }

    /// <summary>Advances the spell animation against monotonic clock <paramref name="nowMs"/>.</summary>
    public StoryBattleSpellSnapshot Advance(uint nowMs)
    {
        if (stage == Stage.Completed)
        {
            Current = Current with { TriggeredSoundId = null, BackupScreenRequested = false, ShouldBakePersistentBackground = false };
            return Current;
        }

        if (stage == Stage.SummonFollowUp && followUpDriver is not null)
        {
            var inner = followUpDriver.Advance(nowMs);
            if (followUpDriver.IsCompleted) BeginSummonImpact(nowMs);
            else Current = WithSummon(inner);
            return Current;
        }

        var nextClock = clock.Advance(nowMs);
        if (nextClock == clock)
        {
            Current = Current with { TriggeredSoundId = null, BackupScreenRequested = false, ShouldBakePersistentBackground = false };
            return Current;
        }

        clock = nextClock;
        stepIndex++;

        switch (stage)
        {
            case Stage.OffensiveOrDefensiveFrames:
            {
                int total = spec.ComputeTotalFrames(spriteFrameCount);
                if (stepIndex >= total)
                {
                    if (spec.Type is BattleMagicType.ApplyToPlayer or BattleMagicType.ApplyToParty)
                    {
                        stage = Stage.DefensiveColorShift;
                        stepIndex = 0;
                        clock = StoryBattlePoseClock.Start(nowMs);
                    }
                    else
                    {
                        stage = Stage.Completed;
                    }
                }
                break;
            }
            case Stage.DefensiveColorShift:
            {
                // fight.c:2573-2605: 6 steps up (0..5) + 7 steps down (6..0) = 13 steps
                if (stepIndex >= 13)
                    stage = Stage.Completed;
                break;
            }
            case Stage.SummonBrighten:
            {
                // fight.c:3120: i = 1..10 (10 frames)
                if (stepIndex >= 10)
                {
                    stage = Stage.SummonFadeIn;
                    stepIndex = 0;
                    backupEmitted = false;
                    clock = StoryBattlePoseClock.StartForBattleFade(nowMs);
                }
                break;
            }
            case Stage.SummonFadeIn:
            {
                // battle.c:634-639: 12 * 6 = 72 steps at 16ms
                if (stepIndex >= BattleSpellFrameClock.BattleFadeTotalSteps)
                {
                    int summonSteps = spec.ComputeTotalFrames(spriteFrameCount);
                    if (summonSteps > 0)
                    {
                        stage = Stage.SummonSpriteAnim;
                        stepIndex = 0;
                        clock = StoryBattlePoseClock.StartForMagicSpeed(nowMs, spec.Speed);
                    }
                    else
                    {
                        StartSummonFollowUp(nowMs);
                        return Current;
                    }
                }
                break;
            }
            case Stage.SummonSpriteAnim:
            {
                int summonSteps = spec.ComputeTotalFrames(spriteFrameCount);
                if (stepIndex >= summonSteps)
                {
                    StartSummonFollowUp(nowMs);
                    return Current;
                }
                break;
            }
            case Stage.SummonImpact:
                // BackupScreen schedules a copy of the submitted frame. Keep the outgoing
                // scene for one battle pose before submitting the party as the fade target.
                if (stepIndex > SummonBackupPose)
                {
                    stage = Stage.SummonFadeOut;
                    stepIndex = 0;
                    clock = StoryBattlePoseClock.StartForBattleFade(nowMs);
                }
                break;
            case Stage.SummonFadeOut:
                if (stepIndex >= BattleSpellFrameClock.BattleFadeTotalSteps) stage = Stage.Completed;
                break;
        }

        Current = BuildSnapshot(nowMs, includeFrameZeroSound: false);
        return Current;
    }

    private StoryBattleSpellSnapshot WithSummon(StoryBattleSpellSnapshot effect) => effect with
    {
        SummonChunkIndex = spec.SummonSpriteChunkIndex,
        SummonFrameIndex = Math.Max(0, spriteFrameCount - 1),
        SummonPosition = StoryBattleMagicAnchors.Resolve(spec, true, -1, playerPositions, enemyPositions)[0],
        BackgroundColorShift = spec.BackgroundColorShift,
    };

    private void BeginSummonImpact(uint nowMs)
    {
        stage = Stage.SummonImpact;
        stepIndex = 0;
        clock = StoryBattlePoseClock.Start(nowMs);
        Current = BuildSnapshot(nowMs, includeFrameZeroSound: false);
    }

    private void StartSummonFollowUp(uint nowMs)
    {
        if (spec.FollowUpVisual is { } followUp)
        {
            int followFrames = Math.Max(1, fireFrameCountResolver(followUp.Effect));
            followUpDriver = new StoryBattleSpellPresentation(
                followUp,
                casterIsPlayer: true,
                targetSlot: -1,
                spriteFrameCount: followFrames,
                playerPositions: playerPositions,
                enemyPositions: enemyPositions,
                startedAtMs: nowMs,
                baseScreenWave: baseScreenWave);
            stage = Stage.SummonFollowUp;
            Current = WithSummon(followUpDriver.Current);
        }
        else BeginSummonImpact(nowMs);
    }

    private StoryBattleSpellSnapshot BuildSnapshot(uint nowMs, bool includeFrameZeroSound)
    {
        int? sfx = null;
        if (includeFrameZeroSound && !soundDispatched && stage != Stage.Completed)
        {
            soundDispatched = true;
            if (spec.SoundId != 0)
                sfx = spec.SoundId;
        }

        var emptyShifts = new int[partyCount];

        switch (stage)
        {
            case Stage.OffensiveOrDefensiveFrames:
            {
                int total = spec.ComputeTotalFrames(spriteFrameCount);
                var (frameIdx, isShaking) = spec.ResolveStepFrame(stepIndex, spriteFrameCount);
                var anchors = StoryBattleMagicAnchors.Resolve(spec, casterIsPlayer, targetSlot, playerPositions, enemyPositions);
                int shakeOffsetY = isShaking ? ((stepIndex & 1) == 0 ? 3 : -3) : 0;
                int effectiveWave = baseScreenWave + spec.Wave;
                bool bake = stepIndex == total - 1
                    && spec.PersistLastFrame
                    && effectiveWave < 9
                    && spec.Type is BattleMagicType.Normal or BattleMagicType.AttackAll or BattleMagicType.AttackWhole or BattleMagicType.AttackField;
                return new StoryBattleSpellSnapshot(
                    MagicObjectId: spec.MagicObjectId,
                    MagicType: spec.Type,
                    FireEffectId: spec.Effect,
                    FireFrameIndex: frameIdx,
                    Anchors: anchors,
                    LayerOffset: spec.LayerOffset,
                    SummonChunkIndex: -1,
                    SummonFrameIndex: 0,
                    SummonPosition: Vector2.Zero,
                    SummonColorShift: false,
                    BackgroundColorShift: 0,
                    PlayerColorShifts: emptyShifts,
                    AddedWave: spec.Wave,
                    ShakeOffsetY: shakeOffsetY,
                    FadeStep: -1,
                    BackupScreenRequested: false,
                    ShouldBakePersistentBackground: bake,
                    TriggeredSoundId: sfx,
                    IsCompleted: false);
            }
            case Stage.DefensiveColorShift:
            {
                int shift = stepIndex < 6 ? stepIndex : 12 - stepIndex;
                var shifts = new int[partyCount];
                if (spec.Type == BattleMagicType.ApplyToParty)
                {
                    for (int i = 0; i < partyCount; i++) shifts[i] = shift;
                }
                else if (targetSlot >= 0 && targetSlot < partyCount)
                {
                    shifts[targetSlot] = shift;
                }
                return new StoryBattleSpellSnapshot(
                    MagicObjectId: spec.MagicObjectId,
                    MagicType: spec.Type,
                    FireEffectId: -1,
                    FireFrameIndex: 0,
                    Anchors: Array.Empty<Vector2>(),
                    LayerOffset: 0,
                    SummonChunkIndex: -1,
                    SummonFrameIndex: 0,
                    SummonPosition: Vector2.Zero,
                    SummonColorShift: false,
                    BackgroundColorShift: 0,
                    PlayerColorShifts: shifts,
                    AddedWave: 0,
                    ShakeOffsetY: 0,
                    FadeStep: -1,
                    BackupScreenRequested: false,
                    ShouldBakePersistentBackground: false,
                    TriggeredSoundId: sfx,
                    IsCompleted: false);
            }
            case Stage.SummonBrighten:
            {
                int shift = Math.Clamp(stepIndex + 1, 1, 10);
                var shifts = new int[partyCount];
                for (int i = 0; i < partyCount; i++) shifts[i] = shift;
                return new StoryBattleSpellSnapshot(
                    MagicObjectId: spec.MagicObjectId,
                    MagicType: spec.Type,
                    FireEffectId: -1,
                    FireFrameIndex: 0,
                    Anchors: Array.Empty<Vector2>(),
                    LayerOffset: 0,
                    SummonChunkIndex: -1,
                    SummonFrameIndex: 0,
                    SummonPosition: Vector2.Zero,
                    SummonColorShift: false,
                    BackgroundColorShift: 0,
                    PlayerColorShifts: shifts,
                    AddedWave: 0,
                    ShakeOffsetY: 0,
                    FadeStep: -1,
                    BackupScreenRequested: false,
                    ShouldBakePersistentBackground: false,
                    TriggeredSoundId: sfx,
                    IsCompleted: false);
            }
            case Stage.SummonFadeIn:
            {
                bool requestBackup = !backupEmitted;
                backupEmitted = true;
                var summonPos = StoryBattleMagicAnchors.Resolve(spec, true, -1, playerPositions, enemyPositions)[0];
                return new StoryBattleSpellSnapshot(
                    MagicObjectId: spec.MagicObjectId,
                    MagicType: spec.Type,
                    FireEffectId: -1,
                    FireFrameIndex: 0,
                    Anchors: Array.Empty<Vector2>(),
                    LayerOffset: 0,
                    SummonChunkIndex: spec.SummonSpriteChunkIndex,
                    SummonFrameIndex: 0,
                    SummonPosition: summonPos,
                    SummonColorShift: true,
                    BackgroundColorShift: spec.BackgroundColorShift,
                    PlayerColorShifts: emptyShifts,
                    AddedWave: 0,
                    ShakeOffsetY: 0,
                    FadeStep: Math.Clamp(stepIndex, 0, BattleSpellFrameClock.BattleFadeTotalSteps - 1),
                    BackupScreenRequested: requestBackup,
                    ShouldBakePersistentBackground: false,
                    TriggeredSoundId: sfx,
                    IsCompleted: false);
            }
            case Stage.SummonImpact:
                return WithSummon(StoryBattleSpellSnapshot.Preparing(spec, partyCount)) with
                {
                    BackupScreenRequested = stepIndex == SummonBackupPose,
                };
            case Stage.SummonFadeOut:
                return StoryBattleSpellSnapshot.Preparing(spec, partyCount) with { FadeStep = stepIndex };
            case Stage.SummonSpriteAnim:
            {
                var summonPos = StoryBattleMagicAnchors.Resolve(spec, true, -1, playerPositions, enemyPositions)[0];
                return new StoryBattleSpellSnapshot(
                    MagicObjectId: spec.MagicObjectId,
                    MagicType: spec.Type,
                    FireEffectId: -1,
                    FireFrameIndex: 0,
                    Anchors: Array.Empty<Vector2>(),
                    LayerOffset: 0,
                    SummonChunkIndex: spec.SummonSpriteChunkIndex,
                    SummonFrameIndex: Math.Clamp(stepIndex, 0, Math.Max(0, spriteFrameCount - 1)),
                    SummonPosition: summonPos,
                    SummonColorShift: false,
                    BackgroundColorShift: spec.BackgroundColorShift,
                    PlayerColorShifts: emptyShifts,
                    AddedWave: 0,
                    ShakeOffsetY: 0,
                    FadeStep: -1,
                    BackupScreenRequested: false,
                    ShouldBakePersistentBackground: false,
                    TriggeredSoundId: sfx,
                    IsCompleted: false);
            }
            default:
                return new StoryBattleSpellSnapshot(
                    MagicObjectId: spec.MagicObjectId,
                    MagicType: spec.Type,
                    FireEffectId: -1,
                    FireFrameIndex: 0,
                    Anchors: Array.Empty<Vector2>(),
                    LayerOffset: 0,
                    SummonChunkIndex: -1,
                    SummonFrameIndex: 0,
                    SummonPosition: Vector2.Zero,
                    SummonColorShift: false,
                    BackgroundColorShift: 0,
                    PlayerColorShifts: emptyShifts,
                    AddedWave: 0,
                    ShakeOffsetY: 0,
                    FadeStep: -1,
                    BackupScreenRequested: false,
                    ShouldBakePersistentBackground: false,
                    TriggeredSoundId: null,
                    IsCompleted: true);
        }
    }
}
