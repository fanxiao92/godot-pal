using System.Collections.Generic;
using Pal.Core.Battle;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.Tests;

public sealed class BattleEffectIndexResolverTests
{
    // Reference 98 rgwBattleEffectIndex table shape (10 battle-sprite entries):
    //   [sprite] -> (preMagicEffectIndex, attackEffectIndex)
    // Attack slice:    start = attackEffectIndex * 3,        count = 3  (fight.c:2055-2056)
    // Pre-magic slice: start = preMagicEffectIndex * 10 + 15, count = 10 (fight.c:2387-2389)
    private static readonly int[] SampleAttackIndices = [0, 1, 2, 0, 1, 2, 3, 4, 1, 2];
    private static readonly int[] SamplePreMagicIndices = [0, 1, 2, 0, 1, 2, 3, 4, 2, 0];

    [Fact]
    public void Attack_and_pre_magic_slices_use_battle_sprite_not_role_id_and_apply_exact_sdlpal_offsets()
    {
        // Zhao Ling'er (roleId=1) with base battleSprite=2 (differs from roleId):
        // attackIndex = SampleAttackIndices[2] = 2 -> frames 6..8 (2 * 3, count 3)
        // preMagicIndex = SamplePreMagicIndices[2] = 2 -> frames 35..44 (2 * 10 + 15, count 10)
        int sprite = BattleEffectIndexResolver.ResolveEffectiveBattleSprite(roleId: 1, baseBattleSprite: 2, equipment: null);
        Assert.Equal(2, sprite);

        BattleEffectSlice atk = BattleEffectIndexResolver.ResolveAttackSlice(sprite, SampleAttackIndices);
        Assert.True(atk.IsValid);
        Assert.Equal(2, atk.TableIndex);
        Assert.Equal(6, atk.StartFrame);
        Assert.Equal(3, atk.FrameCount);

        BattleEffectSlice pre = BattleEffectIndexResolver.ResolvePreMagicSlice(sprite, SamplePreMagicIndices);
        Assert.True(pre.IsValid);
        Assert.Equal(2, pre.TableIndex);
        Assert.Equal(35, pre.StartFrame);
        Assert.Equal(10, pre.FrameCount);
    }

    [Fact]
    public void Equipment_battle_sprite_override_changes_effect_index_lookup_for_attack_and_pre_magic()
    {
        // Role 1 base battleSprite=2, equipped item 210 in slot 2 overrides battleSprite to 6:
        // attackIndex = SampleAttackIndices[6] = 3 -> frames 9..11
        // preMagicIndex = SamplePreMagicIndices[6] = 3 -> frames 45..54
        var zeroStatuses = new int[BattleEquipmentState.StatusCount];
        var zeroEffect = new BattleEquipmentEffect(0, 0, 0, 0, zeroStatuses);
        var equipEffects = new BattleEquipmentEffect[BattleEquipmentState.RoleCount];
        for (int r = 0; r < equipEffects.Length; r++)
            equipEffects[r] = zeroEffect;
        equipEffects[1] = zeroEffect with { BattleSprite = 6 };

        var equipObjects = new Dictionary<int, BattleEquipmentObject>
        {
            [210] = new BattleEquipmentObject(210, equipEffects),
        };
        int[][] roleEquipment =
        [
            new int[BattleEquipmentState.SlotCount],
            [0, 0, 210, 0, 0, 0],
            new int[BattleEquipmentState.SlotCount],
            new int[BattleEquipmentState.SlotCount],
            new int[BattleEquipmentState.SlotCount],
            new int[BattleEquipmentState.SlotCount],
        ];
        var state = BattleEquipmentState.Initialize(roleEquipment, equipObjects);

        int sprite = BattleEffectIndexResolver.ResolveEffectiveBattleSprite(roleId: 1, baseBattleSprite: 2, state);
        Assert.Equal(6, sprite);

        BattleEffectSlice atk = BattleEffectIndexResolver.ResolveAttackSlice(sprite, SampleAttackIndices);
        Assert.Equal(new BattleEffectSlice(TableIndex: 3, StartFrame: 9, FrameCount: 3), atk);

        BattleEffectSlice pre = BattleEffectIndexResolver.ResolvePreMagicSlice(sprite, SamplePreMagicIndices);
        Assert.Equal(new BattleEffectSlice(TableIndex: 3, StartFrame: 45, FrameCount: 10), pre);
    }

    [Fact]
    public void Out_of_range_or_negative_effect_indices_return_invalid_slice()
    {
        Assert.False(BattleEffectIndexResolver.ResolveAttackSlice(-1, SampleAttackIndices).IsValid);
        Assert.False(BattleEffectIndexResolver.ResolveAttackSlice(10, SampleAttackIndices).IsValid);
        Assert.False(BattleEffectIndexResolver.ResolvePreMagicSlice(-1, SamplePreMagicIndices).IsValid);
        Assert.False(BattleEffectIndexResolver.ResolvePreMagicSlice(10, SamplePreMagicIndices).IsValid);
        Assert.False(BattleEffectIndexResolver.ResolveAttackSlice(0, [-1]).IsValid);
        Assert.False(BattleEffectIndexResolver.ResolvePreMagicSlice(0, [-1]).IsValid);
    }

    [Fact]
    public void Battle_sprite_load_policy_enforces_conditional_fail_closed_and_legal_empty_chunk_skip()
    {
        // Unconfigured directory -> synthetic fallback for unit tests
        Assert.Equal(
            BattleSpriteLoadResolution.UseSyntheticFallback,
            BattleSpriteLoadPolicy.ResolveEnemySprite(directoryConfigured: false, chunkId: 5, spriteFound: false, frameCount: 0));
        Assert.Equal(
            BattleSpriteLoadResolution.UseSyntheticFallback,
            BattleSpriteLoadPolicy.ResolveFighterSprite(directoryConfigured: false, chunkId: 2, spriteFound: false, frameCount: 0));

        // Configured directory + loaded non-empty sprite -> UseLoaded
        Assert.Equal(
            BattleSpriteLoadResolution.UseLoaded,
            BattleSpriteLoadPolicy.ResolveEnemySprite(directoryConfigured: true, chunkId: 5, spriteFound: true, frameCount: 4));
        Assert.Equal(
            BattleSpriteLoadResolution.UseLoaded,
            BattleSpriteLoadPolicy.ResolveFighterSprite(directoryConfigured: true, chunkId: 0, spriteFound: true, frameCount: 12));

        // Configured directory + ABC.MKF legal 0-byte empty chunk 0 -> SkipEmpty (never fail-closed)
        Assert.Equal(
            BattleSpriteLoadResolution.SkipEmpty,
            BattleSpriteLoadPolicy.ResolveEnemySprite(directoryConfigured: true, chunkId: 0, spriteFound: false, frameCount: 0));

        // Configured directory + loaded 0-frame empty sprite -> SkipEmpty
        Assert.Equal(
            BattleSpriteLoadResolution.SkipEmpty,
            BattleSpriteLoadPolicy.ResolveEnemySprite(directoryConfigured: true, chunkId: 5, spriteFound: true, frameCount: 0));
        Assert.Equal(
            BattleSpriteLoadResolution.SkipEmpty,
            BattleSpriteLoadPolicy.ResolveFighterSprite(directoryConfigured: true, chunkId: 2, spriteFound: true, frameCount: 0));

        // Configured directory + missing non-empty chunk -> FailMissing (fail-closed)
        Assert.Equal(
            BattleSpriteLoadResolution.FailMissing,
            BattleSpriteLoadPolicy.ResolveEnemySprite(directoryConfigured: true, chunkId: 1, spriteFound: false, frameCount: 0));
        Assert.Equal(
            BattleSpriteLoadResolution.FailMissing,
            BattleSpriteLoadPolicy.ResolveFighterSprite(directoryConfigured: true, chunkId: 0, spriteFound: false, frameCount: 0));
        Assert.Equal(
            BattleSpriteLoadResolution.FailMissing,
            BattleSpriteLoadPolicy.ResolveFighterSprite(directoryConfigured: true, chunkId: 1, spriteFound: false, frameCount: 0));
    }
}
