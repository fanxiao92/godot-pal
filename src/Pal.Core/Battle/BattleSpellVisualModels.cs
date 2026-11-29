using Pal.Core.State;

namespace Pal.Core.Battle;

/// <summary>Classic MAGIC.wType values (reference/sdlpal/global.h MAGIC_TYPE).</summary>
public enum BattleMagicType
{
    Normal = 0,
    AttackAll = 1,
    AttackWhole = 2,
    AttackField = 3,
    ApplyToPlayer = 4,
    ApplyToParty = 5,
    Trance = 8,
    Summon = 9
}

/// <summary>
/// Full projected visual &amp; timing specification for one battle magic (DATA.MKF chunk 4 MAGIC),
/// with all signed SHORT fields normalized at consumption and wType==9 summon chained reverse lookup resolved.
/// </summary>
public sealed record BattleMagicVisualSpec(
    int MagicObjectId,
    int MagicNumber,
    BattleMagicType Type,
    int Effect,
    short XOffset,
    short YOffset,
    short LayerOffset,
    int SummonEffect,
    short Speed,
    int KeepEffect,
    int FireDelay,
    short EffectTimes,
    int Shake,
    int Wave,
    short SoundId,
    int? FollowUpEffectObjectId = null,
    BattleMagicVisualSpec? FollowUpVisual = null)
{
    /// <summary>WIN95/SDLPAL per-frame duration: (wSpeed + 5) * 10 ms (clamped at >= 0).</summary>
    public int FrameDurationMs => Math.Max(0, (Speed + 5) * 10);

    /// <summary>fight.c:2758: wKeepEffect == 0xFFFF bakes the last frame into the battle background (when wScreenWave &lt; 9).</summary>
    public bool PersistLastFrame => KeepEffect == 0xFFFF;

    /// <summary>fight.c:3135: for Summon magics, F.MKF chunk index is wSummonEffect + 10; -1 for non-summon.</summary>
    public int SummonSpriteChunkIndex => Type == BattleMagicType.Summon ? SummonEffect + 10 : -1;

    /// <summary>fight.c:3145: for Summon magics, sBackgroundColorShift = (SHORT)wEffectTimes.</summary>
    public short BackgroundColorShift => Type == BattleMagicType.Summon ? EffectTimes : (short)0;

    /// <summary>
    /// Computes total animation steps for an effect sprite with <paramref name="spriteFrameCount"/> frames
    /// (fight.c:2495 for defensive ApplyToPlayer/ApplyToParty, fight.c:2661-2664 for offensive/enemy magic,
    /// fight.c:3160 for summon sprite frames).
    /// </summary>
    public int ComputeTotalFrames(int spriteFrameCount)
    {
        if (spriteFrameCount <= 0) return 0;
        if (Type is BattleMagicType.ApplyToPlayer or BattleMagicType.ApplyToParty)
            return spriteFrameCount;
        if (Type == BattleMagicType.Summon)
            return Math.Max(0, spriteFrameCount - 1);

        int delay = Math.Clamp(FireDelay, 0, spriteFrameCount);
        int loopSpan = Math.Max(0, spriteFrameCount - delay);
        int times = Math.Max(0, (int)EffectTimes);
        return loopSpan * times + spriteFrameCount + Math.Max(0, Shake);
    }

    /// <summary>
    /// Resolves the sprite frame index and whether the shake tail is active for step <paramref name="stepIndex"/>
    /// (fight.c:2696-2720).
    /// </summary>
    public (int SpriteFrameIndex, bool IsShaking) ResolveStepFrame(int stepIndex, int spriteFrameCount)
    {
        if (spriteFrameCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(spriteFrameCount));
        if (Type is BattleMagicType.ApplyToPlayer or BattleMagicType.ApplyToParty)
            return (Math.Clamp(stepIndex, 0, spriteFrameCount - 1), false);
        if (Type == BattleMagicType.Summon)
            return (Math.Clamp(stepIndex, 0, Math.Max(0, spriteFrameCount - 1)), false);

        int total = ComputeTotalFrames(spriteFrameCount);
        int shake = Math.Max(0, Shake);
        if (total - stepIndex > shake)
        {
            if (stepIndex < spriteFrameCount)
                return (stepIndex, false);
            int delay = Math.Clamp(FireDelay, 0, spriteFrameCount - 1);
            int span = Math.Max(1, spriteFrameCount - delay);
            int k = delay + (stepIndex - delay) % span;
            return (k, false);
        }
        int held = Math.Max(0, total - shake - 1) % spriteFrameCount;
        return (held, true);
    }
}

/// <summary>Projects full MAGIC visual metadata from RuntimeObjectUnionTable + BattleMagicTable.</summary>
public static class BattleMagicVisualProjector
{
    public static BattleMagicVisualSpec? Project(
        int magicObjectId,
        RuntimeObjectUnionTable objectTable,
        BattleMagicTable magicTable)
    {
        ArgumentNullException.ThrowIfNull(objectTable);
        ArgumentNullException.ThrowIfNull(magicTable);
        return ProjectInternal(magicObjectId, objectTable, magicTable, new HashSet<int>());
    }

    public static BattleMagicVisualSpec ProjectRecord(int magicObjectId, BattleMagicRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var type = (BattleMagicType)record.Type;
        return new BattleMagicVisualSpec(
            MagicObjectId: magicObjectId,
            MagicNumber: record.MagicNumber,
            Type: type,
            Effect: record.Effect,
            XOffset: unchecked((short)record.XOffset),
            YOffset: unchecked((short)record.YOffset),
            LayerOffset: type == BattleMagicType.Summon ? (short)0 : unchecked((short)record.LayerOffset),
            SummonEffect: type == BattleMagicType.Summon ? unchecked((ushort)record.SummonEffect) : 0,
            Speed: unchecked((short)record.Speed),
            KeepEffect: unchecked((ushort)record.KeepEffect),
            FireDelay: unchecked((ushort)record.FireDelay),
            EffectTimes: unchecked((short)record.EffectTimes),
            Shake: unchecked((ushort)record.Shake),
            Wave: unchecked((ushort)record.Wave),
            SoundId: unchecked((short)record.SoundId));
    }

    private static BattleMagicVisualSpec? ProjectInternal(
        int magicObjectId,
        RuntimeObjectUnionTable objectTable,
        BattleMagicTable magicTable,
        HashSet<int> visitedObjectIds)
    {
        if (!visitedObjectIds.Add(magicObjectId))
            return null;

        MagicObjectInfo? obj = objectTable.GetMagic(magicObjectId);
        int magicNumber = obj?.MagicId ?? magicObjectId;
        if (!magicTable.TryGet(magicNumber, out var record) || record is null)
            return null;

        var spec = ProjectRecord(magicObjectId, record);
        if (spec.Type == BattleMagicType.Summon)
        {
            // fight.c:3098-3105: scan rgObject for rgObject[id].magic.wMagicNumber == lprgMagic[wMagicNum].wEffect
            int? followUpObjectId = null;
            foreach (var candidate in objectTable.Records)
            {
                if (candidate.Magic is { } m && m.MagicId == spec.Effect)
                {
                    followUpObjectId = candidate.ObjectId;
                    break;
                }
            }
            if (followUpObjectId is int nextObjId)
            {
                var followUp = ProjectInternal(nextObjId, objectTable, magicTable, visitedObjectIds);
                spec = spec with { FollowUpEffectObjectId = nextObjId, FollowUpVisual = followUp };
            }
        }
        return spec;
    }
}

/// <summary>
/// Deterministic explicit-time variable frame-rate clock for spell animations and battle fade-in steps
/// (WIN95: (wSpeed + 5) * 10 ms per frame, frame-0 wSound trigger, and 12x6x16ms PAL_BattleFadeScene).
/// </summary>
public sealed class BattleSpellFrameClock
{
    /// <summary>battle.c:634-639 PAL_BattleFadeScene: 12 outer passes * 6 interleave phases * 16 ms.</summary>
    public const int BattleFadeOuterPasses = 12;
    public const int BattleFadeInterleavePhases = 6;
    public const int BattleFadeTotalSteps = BattleFadeOuterPasses * BattleFadeInterleavePhases;
    public const int BattleFadeStepMs = 16;
    public const int BattleFadeTotalMs = BattleFadeTotalSteps * BattleFadeStepMs;

    private int accumulatorMs;

    public short Speed { get; }
    public int FrameDurationMs { get; }
    public int TotalFrames { get; }
    public int SoundId { get; }
    public int CurrentFrame { get; private set; }
    public bool SoundTriggered { get; private set; }
    public bool IsCompleted => CurrentFrame >= TotalFrames;

    public BattleSpellFrameClock(short speed, int totalFrames, int soundId = 0)
    {
        if (totalFrames < 0) throw new ArgumentOutOfRangeException(nameof(totalFrames));
        Speed = speed;
        FrameDurationMs = Math.Max(0, (speed + 5) * 10);
        TotalFrames = totalFrames;
        SoundId = soundId;
    }

    /// <summary>
    /// Advances the clock by <paramref name="deltaMs"/>. Returns the WIN95 frame-0 sound ID on the first
    /// active step if <see cref="SoundId"/> is non-zero; returns null on subsequent steps.
    /// </summary>
    public int? Advance(int deltaMs)
    {
        if (deltaMs < 0) throw new ArgumentOutOfRangeException(nameof(deltaMs));
        if (IsCompleted) return null;

        int? triggeredSound = null;
        if (!SoundTriggered)
        {
            SoundTriggered = true;
            if (SoundId != 0)
                triggeredSound = SoundId;
        }

        if (FrameDurationMs == 0)
        {
            CurrentFrame = TotalFrames;
            return triggeredSound;
        }

        accumulatorMs += deltaMs;
        while (accumulatorMs >= FrameDurationMs && CurrentFrame < TotalFrames)
        {
            accumulatorMs -= FrameDurationMs;
            CurrentFrame++;
        }
        return triggeredSound;
    }
}

/// <summary>
/// Structured WIN95 performance-segment contract emitted by 0x0092 showMagicCastAnimation
/// (script.c:2639-2664, fight.c:2338-2445, battle.c:609-660). Core suspends in
/// WaitingForTransition until the host completes the segment and calls AcknowledgeTransition.
/// </summary>
public sealed record BattleMagicCastSegmentSpec(
    int? PartyIndex,
    int? RoleId,
    bool IncludePreMagicAnim,
    int PreMagicFrames,
    int PreMagicSoundId,
    int PostPreMagicPlayerFrame,
    IReadOnlyList<int> PartyColorShiftSteps,
    bool RequiresBackupScreen,
    bool RequiresUpdateFighters,
    int FadeOuterPasses,
    int FadeInterleavePhases,
    int FadeStepMs)
{
    public static readonly IReadOnlyList<int> CanonicalColorShiftSteps = Array.AsReadOnly([0, 2, 4, 6, 8]);
    public const int CanonicalPreMagicFrames = 17;
    public const int CanonicalPostPreMagicFrame = 6;
}
