using Pal.Core.Battle;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests.Battle;

public sealed class BattleSpellVisualProjectionTests
{
    private static RuntimeObjectUnionTable BuildObjectTable(params (int ObjectId, int MagicId, int Flags)[] magics)
    {
        int maxId = magics.Length == 0 ? 1 : magics.Max(m => m.ObjectId) + 1;
        var records = new ObjectUnionRecord[maxId];
        for (int i = 0; i < maxId; i++)
            records[i] = new ObjectUnionRecord(i, ObjectUnionKind.Undetermined);
        foreach (var (objId, magicId, flags) in magics)
            records[objId] = new ObjectUnionRecord(objId, ObjectUnionKind.Magic,
                Magic: new MagicObjectInfo(magicId, 0, 0, 0, flags));
        return new RuntimeObjectUnionTable(records);
    }

    [Theory]
    [InlineData(0, BattleMagicType.Normal)]
    [InlineData(1, BattleMagicType.AttackAll)]
    [InlineData(2, BattleMagicType.AttackWhole)]
    [InlineData(3, BattleMagicType.AttackField)]
    [InlineData(4, BattleMagicType.ApplyToPlayer)]
    [InlineData(5, BattleMagicType.ApplyToParty)]
    [InlineData(8, BattleMagicType.Trance)]
    [InlineData(9, BattleMagicType.Summon)]
    public void Project_supports_all_classic_magic_types_and_signed_short_fields(int rawType, BattleMagicType expectedType)
    {
        // Raw unsigned WORD encodings for negative SHORT values:
        // xOffset=0xFFF6 (-10), yOffset=0xFFEC (-20), layerOffset=0xFFFB (-5), speed=0xFFFE (-2 -> 30ms),
        // effectTimes=0xFFFF (-1 for Summon bg shift or signed short), sound=0xFFFB (-5).
        var rec = new BattleMagicRecord(
            magicNumber: 12,
            baseDamage: 120,
            elemental: 3,
            costMp: 18,
            soundId: 0xFFFB,
            effect: 42,
            type: rawType,
            xOffset: 0xFFF6,
            yOffset: 0xFFEC,
            layerOffset: rawType == 9 ? 0 : 0xFFFB,
            summonEffect: rawType == 9 ? 4 : 0,
            speed: 0xFFFE,
            keepEffect: 0xFFFF,
            fireDelay: 2,
            effectTimes: rawType == 9 ? 0xFFFF : 3,
            shake: 4,
            wave: 6);

        var objectTable = BuildObjectTable((100, 12, 0x0A), (101, 42, 0x0A));
        var magicTable = new BattleMagicTable([
            rec,
            new BattleMagicRecord(42, 200, elemental: 1, costMp: 0, soundId: 77, effect: 88, type: (int)BattleMagicType.AttackField, speed: 1)
        ]);

        var visual = BattleMagicVisualProjector.Project(100, objectTable, magicTable);

        Assert.NotNull(visual);
        Assert.Equal(100, visual!.MagicObjectId);
        Assert.Equal(12, visual.MagicNumber);
        Assert.Equal(expectedType, visual.Type);
        Assert.Equal(42, visual.Effect);
        Assert.Equal(-10, visual.XOffset);
        Assert.Equal(-20, visual.YOffset);
        Assert.Equal(-2, visual.Speed);
        Assert.Equal(30, visual.FrameDurationMs); // (-2 + 5) * 10 = 30 ms
        Assert.Equal(0xFFFF, visual.KeepEffect);
        Assert.True(visual.PersistLastFrame);
        Assert.Equal(2, visual.FireDelay);
        Assert.Equal(4, visual.Shake);
        Assert.Equal(6, visual.Wave);
        Assert.Equal(-5, visual.SoundId);

        if (expectedType == BattleMagicType.Summon)
        {
            Assert.Equal(4, visual.SummonEffect);
            Assert.Equal(14, visual.SummonSpriteChunkIndex); // wSummonEffect + 10
            Assert.Equal(-1, visual.BackgroundColorShift);
            Assert.Equal(101, visual.FollowUpEffectObjectId);
            Assert.NotNull(visual.FollowUpVisual);
            Assert.Equal(42, visual.FollowUpVisual!.MagicNumber);
            Assert.Equal(88, visual.FollowUpVisual.Effect);
            Assert.Equal(BattleMagicType.AttackField, visual.FollowUpVisual.Type);
            Assert.Equal(60, visual.FollowUpVisual.FrameDurationMs);
        }
        else
        {
            Assert.Equal(-5, visual.LayerOffset);
            Assert.Equal(-1, visual.SummonSpriteChunkIndex);
            Assert.Equal(3, visual.EffectTimes);
            Assert.Null(visual.FollowUpEffectObjectId);
            Assert.Null(visual.FollowUpVisual);
        }
    }

    [Fact]
    public void Total_frames_and_sprite_frame_mapping_match_fight_c_loop_and_shake_rules()
    {
        var visual = new BattleMagicVisualSpec(
            MagicObjectId: 20,
            MagicNumber: 5,
            Type: BattleMagicType.Normal,
            Effect: 7,
            XOffset: 0,
            YOffset: 0,
            LayerOffset: 0,
            SummonEffect: 0,
            Speed: 0,
            KeepEffect: 0,
            FireDelay: 2,
            EffectTimes: 2,
            Shake: 3,
            Wave: 0,
            SoundId: 55);

        // n=6, fireDelay=2, effectTimes=2, shake=3:
        // l = (6 - 2) * 2 + 6 + 3 = 8 + 6 + 3 = 17
        Assert.Equal(17, visual.ComputeTotalFrames(spriteFrameCount: 6));

        // First pass i=0..5 -> frames 0..5, not shaking
        for (int i = 0; i < 6; i++)
        {
            var (frame, shaking) = visual.ResolveStepFrame(i, spriteFrameCount: 6);
            Assert.Equal(i, frame);
            Assert.False(shaking);
        }
        // Loop pass i=6..13 -> loops [2..5] twice: 2,3,4,5, 2,3,4,5
        int[] expectedLoop = [2, 3, 4, 5, 2, 3, 4, 5];
        for (int idx = 0; idx < expectedLoop.Length; idx++)
        {
            var (frame, shaking) = visual.ResolveStepFrame(6 + idx, spriteFrameCount: 6);
            Assert.Equal(expectedLoop[idx], frame);
            Assert.False(shaking);
        }
        // Shake tail i=14..16 (l - i <= 3) -> holds (17 - 3 - 1) % 6 = 13 % 6 = 1, shaking=true
        for (int i = 14; i < 17; i++)
        {
            var (frame, shaking) = visual.ResolveStepFrame(i, spriteFrameCount: 6);
            Assert.Equal(1, frame);
            Assert.True(shaking);
        }
    }

    [Fact]
    public void Variable_frame_rate_clock_advances_by_speed_formula_and_fires_sound_at_frame_zero()
    {
        // speed = 2 -> (2 + 5) * 10 = 70 ms per frame; 3 total frames -> 210 ms total.
        var clock = new BattleSpellFrameClock(speed: 2, totalFrames: 3, soundId: 91);

        Assert.Equal(70, clock.FrameDurationMs);
        Assert.Equal(0, clock.CurrentFrame);
        Assert.False(clock.IsCompleted);
        Assert.False(clock.SoundTriggered);

        // First advance of 0ms or >0ms triggers frame 0 WIN95 sound once.
        int? sfx0 = clock.Advance(30);
        Assert.Equal(91, sfx0);
        Assert.True(clock.SoundTriggered);
        Assert.Equal(0, clock.CurrentFrame);

        // Next 40ms crosses 70ms -> frame 1, sound does not re-trigger.
        int? sfx1 = clock.Advance(40);
        Assert.Null(sfx1);
        Assert.Equal(1, clock.CurrentFrame);
        Assert.False(clock.IsCompleted);

        // Advance 140ms -> completes all 3 frames.
        int? sfx2 = clock.Advance(140);
        Assert.Null(sfx2);
        Assert.True(clock.IsCompleted);
        Assert.Equal(3, clock.CurrentFrame);
    }

    [Fact]
    public void Fade_scene_step_constants_match_original_12x6_at_16ms()
    {
        Assert.Equal(12, BattleSpellFrameClock.BattleFadeOuterPasses);
        Assert.Equal(6, BattleSpellFrameClock.BattleFadeInterleavePhases);
        Assert.Equal(72, BattleSpellFrameClock.BattleFadeTotalSteps);
        Assert.Equal(16, BattleSpellFrameClock.BattleFadeStepMs);
        Assert.Equal(1152, BattleSpellFrameClock.BattleFadeTotalMs);
    }
}
