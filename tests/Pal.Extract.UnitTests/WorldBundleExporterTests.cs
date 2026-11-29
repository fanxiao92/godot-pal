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
}
