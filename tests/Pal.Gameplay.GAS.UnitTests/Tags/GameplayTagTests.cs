using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class GameplayTagTests
{
    [Fact]
    public void Constructor_WithValidHierarchicalTag_PreservesOriginalSpellingAndPrebuildsHierarchy()
    {
        var tag = new GameplayTag("Status.Debuff.Poison_01-Heavy");

        Assert.True(tag.IsValid);
        Assert.Equal("Status.Debuff.Poison_01-Heavy", tag.Value);
        Assert.Equal("Status.Debuff.Poison_01-Heavy", tag.ToString());
        Assert.Equal(3, tag.Depth);
        Assert.Equal(["Status", "Debuff", "Poison_01-Heavy"], tag.Segments);

        Assert.NotNull(tag.Parent);
        Assert.Equal("Status.Debuff", tag.Parent.Value.Value);
        Assert.NotNull(tag.Parent.Value.Parent);
        Assert.Equal("Status", tag.Parent.Value.Parent.Value.Value);
        Assert.Null(tag.Parent.Value.Parent.Value.Parent);

        Assert.Equal(2, tag.Ancestors.Count);
        Assert.Equal("Status", tag.Ancestors[0].Value);
        Assert.Equal("Status.Debuff", tag.Ancestors[1].Value);

        Assert.Equal(3, tag.Hierarchy.Count);
        Assert.Equal("Status", tag.Hierarchy[0].Value);
        Assert.Equal("Status.Debuff", tag.Hierarchy[1].Value);
        Assert.Equal("Status.Debuff.Poison_01-Heavy", tag.Hierarchy[2].Value);
    }

    [Fact]
    public void Constructor_WithSingleSegmentTag_HasNoParentOrAncestors()
    {
        var tag = new GameplayTag("Stunned");

        Assert.True(tag.IsValid);
        Assert.Equal("Stunned", tag.Value);
        Assert.Equal(1, tag.Depth);
        Assert.Null(tag.Parent);
        Assert.Empty(tag.Ancestors);
        Assert.Equal(["Stunned"], tag.Segments);
        Assert.Single(tag.Hierarchy);
        Assert.Equal(tag, tag.Hierarchy[0]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    [InlineData(".Status")]
    [InlineData("Status.")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("Status..Poison")]
    [InlineData("Status.Debuff..Poison")]
    [InlineData(" Status.Debuff")]
    [InlineData("Status.Debuff ")]
    [InlineData("Status. Debuff")]
    [InlineData("Status.\tDebuff")]
    [InlineData("Status/Debuff")]
    [InlineData("Status:Debuff")]
    [InlineData("Status$Debuff")]
    [InlineData("Status.Debuff!")]
    [InlineData("状态.中毒")]
    public void InvalidTagStrings_FailFastOnConstructorAndParse_AndReturnFalseOnTryParse(string? invalidValue)
    {
        Assert.False(GameplayTag.IsValidTagString(invalidValue));

        var parsed = GameplayTag.TryParse(invalidValue, out var tag);
        Assert.False(parsed);
        Assert.False(tag.IsValid);
        Assert.Equal(GameplayTag.Invalid, tag);

        var ctorEx = Assert.Throws<ArgumentException>(() => new GameplayTag(invalidValue!));
        Assert.Equal("value", ctorEx.ParamName);

        var parseEx = Assert.Throws<ArgumentException>(() => GameplayTag.Parse(invalidValue!));
        Assert.Equal("value", parseEx.ParamName);
    }

    [Fact]
    public void TryParse_WithValidTag_ReturnsTrueAndEquivalentTag()
    {
        var ok = GameplayTag.TryParse("Input.Block.Exploration", out var tag);

        Assert.True(ok);
        Assert.True(tag.IsValid);
        Assert.Equal("Input.Block.Exploration", tag.Value);
        Assert.Equal(GameplayTag.Parse("Input.Block.Exploration"), tag);
    }

    [Fact]
    public void EqualityAndOrdering_UseDeterministicOrdinalIgnoreCaseWhilePreservingOriginalSpelling()
    {
        var canonical = new GameplayTag("Status.Debuff.Poison");
        var lower = new GameplayTag("status.debuff.poison");
        var upper = new GameplayTag("STATUS.DEBUFF.POISON");
        var other = new GameplayTag("Status.Debuff.Burn");

        Assert.Equal("Status.Debuff.Poison", canonical.Value);
        Assert.Equal("status.debuff.poison", lower.Value);
        Assert.Equal("STATUS.DEBUFF.POISON", upper.Value);

        Assert.Equal(canonical, lower);
        Assert.Equal(canonical, upper);
        Assert.True(canonical == lower);
        Assert.False(canonical != upper);
        Assert.Equal(canonical.GetHashCode(), lower.GetHashCode());
        Assert.Equal(canonical.GetHashCode(), upper.GetHashCode());
        Assert.Equal(0, canonical.CompareTo(lower));

        Assert.NotEqual(canonical, other);
        Assert.True(other < canonical);
        Assert.True(other <= canonical);
        Assert.True(canonical > other);
        Assert.True(canonical >= other);
    }

    [Fact]
    public void Matches_ChecksAncestorsCaseInsensitively_WithoutPrefixFalsePositives()
    {
        var poison = new GameplayTag("Status.Debuff.Poison");
        var debuff = new GameplayTag("status.debuff");
        var status = new GameplayTag("STATUS");
        var prefixTrap = new GameplayTag("Status.Deb");
        var sibling = new GameplayTag("Status.Debuff.Burn");
        var deeper = new GameplayTag("Status.Debuff.Poison.Deadly");

        Assert.True(poison.Matches(poison));
        Assert.True(poison.Matches(new GameplayTag("status.debuff.poison")));
        Assert.True(poison.Matches(debuff));
        Assert.True(poison.Matches(status));

        Assert.False(poison.Matches(prefixTrap));
        Assert.False(poison.Matches(sibling));
        Assert.False(poison.Matches(deeper));
        Assert.False(debuff.Matches(poison));
    }

    [Fact]
    public void MatchesExact_DistinguishesParentAndChildWhileIgnoringCase()
    {
        var poison = new GameplayTag("Status.Debuff.Poison");
        var poisonLower = new GameplayTag("status.debuff.poison");
        var debuff = new GameplayTag("Status.Debuff");

        Assert.True(poison.MatchesExact(poison));
        Assert.True(poison.MatchesExact(poisonLower));
        Assert.False(poison.MatchesExact(debuff));
        Assert.False(debuff.MatchesExact(poison));
    }

    [Fact]
    public void DefaultInvalidTag_HasSafeZeroStateAndNeverMatches()
    {
        GameplayTag uninitialized = default;
        var valid = new GameplayTag("Status");

        Assert.False(uninitialized.IsValid);
        Assert.Equal(GameplayTag.Invalid, uninitialized);
        Assert.Equal(string.Empty, uninitialized.Value);
        Assert.Equal("<invalid>", uninitialized.ToString());
        Assert.Equal(0, uninitialized.Depth);
        Assert.Null(uninitialized.Parent);
        Assert.Empty(uninitialized.Segments);
        Assert.Empty(uninitialized.Ancestors);
        Assert.Empty(uninitialized.Hierarchy);

        Assert.False(uninitialized.Matches(uninitialized));
        Assert.False(uninitialized.Matches(valid));
        Assert.False(valid.Matches(uninitialized));
        Assert.False(uninitialized.MatchesExact(uninitialized));
        Assert.False(uninitialized.MatchesExact(valid));
        Assert.False(valid.MatchesExact(uninitialized));
    }
}