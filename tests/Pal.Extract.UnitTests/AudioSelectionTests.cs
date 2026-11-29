using Xunit;

namespace Pal.Extract.Tests;

public class AudioSelectionTests
{
    [Fact]
    public void TryParseSelection_accepts_all_none_and_sorted_unique_non_negative_ids()
    {
        Assert.True(AudioExporter.TryParseSelection("all", out AudioIdSelection all));
        Assert.Equal(AudioSelectionMode.All, all.Mode);
        Assert.Empty(all.ExplicitIds);

        Assert.True(AudioExporter.TryParseSelection("none", out AudioIdSelection none));
        Assert.Equal(AudioSelectionMode.None, none.Mode);
        Assert.Empty(none.ExplicitIds);

        Assert.True(AudioExporter.TryParseSelection("45,0,12", out AudioIdSelection explicitIds));
        Assert.Equal(AudioSelectionMode.Explicit, explicitIds.Mode);
        Assert.Equal([0, 12, 45], explicitIds.ExplicitIds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ALL")]
    [InlineData("-1")]
    [InlineData("1,1")]
    [InlineData("1,,2")]
    [InlineData("1,abc")]
    [InlineData(",0")]
    [InlineData("0,")]
    public void TryParseSelection_rejects_malformed_or_duplicate_values(string value)
    {
        Assert.False(AudioExporter.TryParseSelection(value, out _));
    }
}
