using Pal.Extract;
using Xunit;
using static Pal.Extract.Tests.OpcodeCounterexampleHarness;

namespace Pal.Extract.Tests;

public sealed class WorldBundleExporterTests
{
    [Fact]
    public void TryParseSceneSelection_accepts_all_and_unique_positive_comma_lists()
    {
        Assert.True(WorldBundleExporter.TryParseSceneSelection("all", out var all));
        Assert.True(all.IsAll);
        Assert.Empty(all.ExplicitSceneIds);

        Assert.True(WorldBundleExporter.TryParseSceneSelection("4,1,2", out var subset));
        Assert.False(subset.IsAll);
        Assert.Equal([1, 2, 4], subset.ExplicitSceneIds);

        Assert.True(WorldBundleExporter.TryParseSceneSelection("7", out var single));
        Assert.False(single.IsAll);
        Assert.Equal([7], single.ExplicitSceneIds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1,1")]
    [InlineData("1,,2")]
    [InlineData("1, 2")]
    [InlineData("all,1")]
    [InlineData("ALL")]
    [InlineData("abc")]
    public void TryParseSceneSelection_rejects_invalid_duplicate_or_non_positive_values(string input)
    {
        Assert.False(WorldBundleExporter.TryParseSceneSelection(input, out _));
    }

    [Fact]
    public void CollectFollowerSpriteIds_extracts_unique_nonzero_setFollower_operands()
    {
        byte[] script = Words(
            0x0098, 25, 30, 0,   // setFollower 25, 30
            0x0098, 30, 0, 0,    // duplicate 30 + zero ignored
            0x0098, 0, 12, 0,    // zero + 12
            0x0075, 1, 2, 3);    // setParty (not follower)

        Assert.Equal([12, 25, 30], WorldBundleExporter.CollectFollowerSpriteIds(script));
        Assert.Throws<InvalidDataException>(() => WorldBundleExporter.CollectFollowerSpriteIds(new byte[7]));
    }

    [Fact]
    public void CollectScriptPaletteIds_extracts_unique_setPalette_operands()
    {
        byte[] script = Words(
            0x008B, 2, 0, 0,
            0x008B, 0, 0, 0,
            0x008B, 2, 0, 0,
            0x0050, 5, 0, 0);

        Assert.Equal([0, 2], WorldBundleExporter.CollectScriptPaletteIds(script));
        Assert.Throws<InvalidDataException>(() => WorldBundleExporter.CollectScriptPaletteIds(new byte[5]));
    }

    [Fact]
    public void CollectPlayerOverrideSpriteIds_extracts_unique_nonzero_setPlayerSprite_operands()
    {
        byte[] script = Words(
            0x0065, 0, 193, 0,
            0x0065, 0, 627, 65535,
            0x0065, 1, 0, 0,
            0x0065, 0, 193, 0,
            0x0098, 25, 0, 0);

        Assert.Equal([193, 627], WorldBundleExporter.CollectPlayerOverrideSpriteIds(script));
        Assert.Throws<InvalidDataException>(() => WorldBundleExporter.CollectPlayerOverrideSpriteIds(new byte[3]));
    }

    [Fact]
    public void CollectDynamicMapIds_extracts_unique_nonzero_changeSceneMap_operands_and_filters_by_scene()
    {
        byte[] script = Words(
            0x0099, 1, 15, 0,    // scene 1 -> map 15
            0x0099, 0, 22, 0,    // current scene (0) -> map 22
            0x0099, 3, 44, 0,    // scene 3 -> map 44
            0x0099, 1, 15, 0,    // duplicate
            0x0099, 2, 0, 0,     // zero map ignored
            0x008B, 5, 0, 0);    // setPalette (not changeSceneMap)

        Assert.Equal([15, 22, 44], WorldBundleExporter.CollectDynamicMapIds(script));
        Assert.Equal([15, 22], WorldBundleExporter.CollectDynamicMapIds(script, new HashSet<int> { 1, 2 }));
        Assert.Equal([22, 44], WorldBundleExporter.CollectDynamicMapIds(script, new HashSet<int> { 3 }));
        Assert.Throws<InvalidDataException>(() => WorldBundleExporter.CollectDynamicMapIds(new byte[5]));
    }

    [Fact]
    public void HasEndingScript_and_EndingPaletteIds_reflect_win95_ending_contract()
    {
        byte[] withoutEnding = Words(0x0000, 0, 0, 0, 0x008B, 1, 0, 0);
        byte[] withEnding = Words(0x0000, 0, 0, 0, 0x00A0, 0, 0, 0);

        Assert.False(WorldBundleExporter.HasEndingScript(withoutEnding));
        Assert.True(WorldBundleExporter.HasEndingScript(withEnding));
        Assert.Equal([0, 4, 5, 8], WorldBundleExporter.EndingPaletteIds);
        Assert.Throws<InvalidDataException>(() => WorldBundleExporter.HasEndingScript(new byte[7]));
    }

    [Fact]
    public void DecodeSprite_skips_invalid_trailing_slot_but_keeps_valid_trailing_slot_and_strict_nominal_frames()
    {
        // Build a sprite with 1 nominal frame (slot 0) and 1 trailing slot (slot 1):
        // Table words = 2 => count = 1, slots = 2 when includeTrailingSlot is true.
        // Offset table is 4 bytes (2 words): slot0 -> byte 4 (word 2), slot1 -> byte 10 (word 5).
        byte[] validTrailing =
        [
            0x02, 0x00, // slot 0 word offset = 2 (byte 4)
            0x05, 0x00, // slot 1 word offset = 5 (byte 10)
            // slot 0: 1x1 RLE (width=1, height=1, run=1 opaque pixel 0x2A, 1 padding byte)
            0x01, 0x00, 0x01, 0x00, 0x01, 0x2A,
            // slot 1: 1x1 RLE (width=1, height=1, run=1 opaque pixel 0x3B)
            0x01, 0x00, 0x01, 0x00, 0x01, 0x3B,
        ];

        SceneSprite withValidTrailing = WorldBundleExporter.DecodeSprite(35, validTrailing, includeTrailingSlot: true);
        Assert.Equal(1, withValidTrailing.FrameCount);
        Assert.Equal(2, withValidTrailing.Frames.Count);
        Assert.Equal([0, 1], withValidTrailing.Frames.Select(f => f.FrameIndex).ToArray());

        // Same layout, except trailing slot 1 points to zero-dimension header (width=0, height=0).
        byte[] invalidTrailing =
        [
            0x02, 0x00,
            0x05, 0x00,
            0x01, 0x00, 0x01, 0x00, 0x01, 0x2A,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        ];

        SceneSprite skippedTrailing = WorldBundleExporter.DecodeSprite(35, invalidTrailing, includeTrailingSlot: true);
        Assert.Equal(1, skippedTrailing.FrameCount);
        Assert.Single(skippedTrailing.Frames);
        Assert.Equal(0, skippedTrailing.Frames[0].FrameIndex);

        // Corrupt nominal frame (slot 0 has width=0, height=0) must still fail strictly.
        byte[] invalidNominal =
        [
            0x02, 0x00,
            0x05, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x01, 0x00, 0x01, 0x00, 0x01, 0x3B,
        ];

        Assert.Throws<InvalidDataException>(() => WorldBundleExporter.DecodeSprite(35, invalidNominal, includeTrailingSlot: true));
    }
}
