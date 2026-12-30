using Pal.Gameplay.TableData;
using Xunit;

namespace Pal.Gameplay.TableData.UnitTests;

public sealed class AssetPathHelperTests
{
    [Theory]
    [InlineData("cues/placeholder_hit.tres", "res://cues/placeholder_hit.tres")]
    [InlineData("placeholder.tres", "res://placeholder.tres")]
    [InlineData("a/b/c/item_01.tres", "res://a/b/c/item_01.tres")]
    public void ToGodotResPath_ValidRelativePosixPath_ReturnsResPath(string input, string expected)
    {
        string actual = AssetPathHelper.ToGodotResPath(input);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" cues/placeholder_hit.tres")]
    [InlineData("cues/placeholder_hit.tres ")]
    [InlineData("/cues/placeholder_hit.tres")]
    [InlineData("cues/placeholder_hit.tres/")]
    [InlineData("cues//placeholder_hit.tres")]
    [InlineData("cues\\placeholder_hit.tres")]
    [InlineData("../cues/placeholder_hit.tres")]
    [InlineData("cues/../placeholder_hit.tres")]
    [InlineData("cues/..")]
    [InlineData("./cues/placeholder_hit.tres")]
    [InlineData("cues/./placeholder_hit.tres")]
    [InlineData("res://cues/placeholder_hit.tres")]
    [InlineData("RES://cues/placeholder_hit.tres")]
    [InlineData("user://cues/placeholder_hit.tres")]
    [InlineData("file://cues/placeholder_hit.tres")]
    [InlineData("C:/cues/placeholder_hit.tres")]
    public void ToGodotResPath_InvalidOrTraversalPath_ThrowsArgumentException(string invalidPath)
    {
        Assert.Throws<ArgumentException>(() => AssetPathHelper.ToGodotResPath(invalidPath));
    }

    [Fact]
    public void ToGodotResPath_NullPath_ThrowsArgumentException()
    {
        Assert.ThrowsAny<ArgumentException>(() => AssetPathHelper.ToGodotResPath(null!));
    }
}
