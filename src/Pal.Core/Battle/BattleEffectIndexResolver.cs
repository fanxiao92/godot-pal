using System;
using System.Collections.Generic;

namespace Pal.Core.Battle;

/// <summary>Frame slice resolved from <c>DATA.MKF #10</c> (<c>rgwBattleEffectIndex</c>).</summary>
public readonly record struct BattleEffectSlice(int TableIndex, int StartFrame, int FrameCount)
{
    public bool IsValid => TableIndex >= 0 && StartFrame >= 0 && FrameCount > 0;
}

/// <summary>Reference SDLPal <c>DATA.MKF #10</c> (<c>rgwBattleEffectIndex</c>) lookup and frame slicing:
/// <list type="bullet">
/// <item><description>Effective fighter sprite: <c>PAL_GetPlayerBattleSprite(wPlayerRole)</c> (base sprite with equipment overrides).</description></item>
/// <item><description>Normal attack FX (<c>fight.c:2055-2056</c>): <c>index * 3</c>, 3 frames.</description></item>
/// <item><description>Pre-magic cast FX (<c>fight.c:2387-2389</c>): <c>index * 10 + 15</c>, 10 frames.</description></item>
/// </list></summary>
public static class BattleEffectIndexResolver
{
    public const int AttackFrameCount = 3;
    public const int PreMagicFrameCount = 10;
    public const int PreMagicFrameOffset = 15;

    public static int ResolveEffectiveBattleSprite(int roleId, int baseBattleSprite, BattleEquipmentState? equipment) =>
        equipment is not null ? equipment.BattleSprite(roleId, baseBattleSprite) : baseBattleSprite;

    public static BattleEffectSlice ResolveAttackSlice(int effectiveBattleSprite, IReadOnlyList<int>? attackIndices)
    {
        if (attackIndices is null || effectiveBattleSprite < 0 || effectiveBattleSprite >= attackIndices.Count)
            return new BattleEffectSlice(-1, -1, 0);
        int idx = attackIndices[effectiveBattleSprite];
        if (idx < 0) return new BattleEffectSlice(-1, -1, 0);
        return new BattleEffectSlice(idx, checked(idx * AttackFrameCount), AttackFrameCount);
    }

    public static BattleEffectSlice ResolvePreMagicSlice(int effectiveBattleSprite, IReadOnlyList<int>? preMagicIndices)
    {
        if (preMagicIndices is null || effectiveBattleSprite < 0 || effectiveBattleSprite >= preMagicIndices.Count)
            return new BattleEffectSlice(-1, -1, 0);
        int idx = preMagicIndices[effectiveBattleSprite];
        if (idx < 0) return new BattleEffectSlice(-1, -1, 0);
        return new BattleEffectSlice(idx, checked(idx * PreMagicFrameCount + PreMagicFrameOffset), PreMagicFrameCount);
    }
}

/// <summary>Resolution outcome for loading a battle sprite under conditional fail-closed rules.</summary>
public enum BattleSpriteLoadResolution
{
    UseLoaded,
    SkipEmpty,
    UseSyntheticFallback,
    FailMissing,
}

/// <summary>Conditional fail-closed policy for world-battle enemy (<c>ABC.MKF</c>) and fighter (<c>F.MKF</c>)
/// sprites:
/// <list type="bullet">
/// <item><description>Directory unconfigured: retain synthetic fallback for pure unit/synthetic tests.</description></item>
/// <item><description>Directory configured + legal 0-byte MKF empty chunk (98 <c>ABC.MKF</c> chunk 0, or 0-frame sprite):
/// skip drawing per SDLPal <c>battle.c:890/923</c> (<c>l &lt;= 0 =&gt; continue</c>).</description></item>
/// <item><description>Directory configured + non-empty MKF chunk missing on disk: fail-closed.</description></item>
/// </list></summary>
public static class BattleSpriteLoadPolicy
{
    /// <summary>Returns true when <paramref name="chunkId"/> is a legal 0-byte empty chunk in 98 <c>ABC.MKF</c>.</summary>
    public static bool IsLegalEmptyEnemyChunk(int chunkId) => chunkId == 0;

    /// <summary>Returns true when <paramref name="chunkId"/> is a legal 0-byte empty chunk in 98 <c>F.MKF</c> (none).</summary>
    public static bool IsLegalEmptyFighterChunk(int chunkId) => false;

    public static BattleSpriteLoadResolution ResolveEnemySprite(
        bool directoryConfigured,
        int chunkId,
        bool spriteFound,
        int frameCount) =>
        Resolve(directoryConfigured, spriteFound, frameCount, IsLegalEmptyEnemyChunk(chunkId));

    public static BattleSpriteLoadResolution ResolveFighterSprite(
        bool directoryConfigured,
        int chunkId,
        bool spriteFound,
        int frameCount) =>
        Resolve(directoryConfigured, spriteFound, frameCount, IsLegalEmptyFighterChunk(chunkId));

    private static BattleSpriteLoadResolution Resolve(
        bool directoryConfigured,
        bool spriteFound,
        int frameCount,
        bool isLegalEmptyChunk)
    {
        if (!directoryConfigured)
            return BattleSpriteLoadResolution.UseSyntheticFallback;
        if (spriteFound)
            return frameCount > 0 ? BattleSpriteLoadResolution.UseLoaded : BattleSpriteLoadResolution.SkipEmpty;
        return isLegalEmptyChunk ? BattleSpriteLoadResolution.SkipEmpty : BattleSpriteLoadResolution.FailMissing;
    }
}
