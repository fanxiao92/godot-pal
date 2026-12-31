using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class InteractionIdentifierTests
{
    [Fact]
    public void InteractorId_DefaultIsInvalid_AndOrderedBeforeValidIds()
    {
        InteractorId invalid = default;
        var valid = InteractorId.Parse("Hero_01");

        Assert.Equal(InteractorId.Invalid, invalid);
        Assert.False(invalid.IsValid);
        Assert.Equal(string.Empty, invalid.Value);
        Assert.Equal("<invalid>", invalid.ToString());
        Assert.Equal(0, invalid.GetHashCode());
        Assert.True(invalid == InteractorId.Invalid);
        Assert.True(invalid != valid);
        Assert.True(invalid < valid);
        Assert.True(valid > invalid);
        Assert.Equal(0, invalid.CompareTo(InteractorId.Invalid));
        Assert.True(invalid.CompareTo(valid) < 0);
        Assert.True(valid.CompareTo(invalid) > 0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t\r\n")]
    [InlineData(" player")]
    [InlineData("player ")]
    [InlineData(" player ")]
    [InlineData("\tplayer")]
    public void InteractorId_RejectsNullEmptyWhitespaceOrOuterWhitespace(string? raw)
    {
        Assert.False(InteractorId.IsValidName(raw));
        Assert.False(InteractorId.TryParse(raw, out var parsed));
        Assert.Equal(InteractorId.Invalid, parsed);
        Assert.Throws<ArgumentException>(() => InteractorId.Parse(raw!));
        Assert.Throws<ArgumentException>(() => new InteractorId(raw!));
    }

    [Fact]
    public void InteractorId_PreservesOriginalCasing_WhileComparingAndHashingOrdinalIgnoreCase()
    {
        Assert.True(InteractorId.IsValidName("Hero_LiXiaoyao"));
        Assert.True(InteractorId.TryParse("Hero_LiXiaoyao", out var upper));
        var lower = InteractorId.Parse("hero_lixiaoyao");
        var other = InteractorId.Parse("Hero_ZhaoLinger");

        Assert.True(upper.IsValid);
        Assert.Equal("Hero_LiXiaoyao", upper.Value);
        Assert.Equal("Hero_LiXiaoyao", upper.ToString());
        Assert.Equal("hero_lixiaoyao", lower.Value);
        Assert.Equal("hero_lixiaoyao", lower.ToString());

        Assert.Equal(upper, lower);
        Assert.True(upper == lower);
        Assert.False(upper != lower);
        Assert.Equal(upper.GetHashCode(), lower.GetHashCode());
        Assert.Equal(0, upper.CompareTo(lower));
        Assert.True(upper <= lower);
        Assert.True(upper >= lower);

        Assert.True(upper < other);
        Assert.True(upper <= other);
        Assert.True(other > upper);
        Assert.True(other >= upper);

        var set = new HashSet<InteractorId> { upper };
        Assert.Contains(lower, set);
    }

    [Fact]
    public void InteractableId_DefaultIsInvalid_AndOrderedBeforeValidIds()
    {
        InteractableId invalid = default;
        var valid = InteractableId.Parse("Chest_01");

        Assert.Equal(InteractableId.Invalid, invalid);
        Assert.False(invalid.IsValid);
        Assert.Equal(string.Empty, invalid.Value);
        Assert.Equal("<invalid>", invalid.ToString());
        Assert.Equal(0, invalid.GetHashCode());
        Assert.True(invalid < valid);
        Assert.True(valid > invalid);
        Assert.Equal(0, invalid.CompareTo(InteractableId.Invalid));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" chest")]
    [InlineData("chest ")]
    [InlineData(" chest ")]
    public void InteractableId_RejectsNullEmptyWhitespaceOrOuterWhitespace(string? raw)
    {
        Assert.False(InteractableId.IsValidName(raw));
        Assert.False(InteractableId.TryParse(raw, out var parsed));
        Assert.Equal(InteractableId.Invalid, parsed);
        Assert.Throws<ArgumentException>(() => InteractableId.Parse(raw!));
        Assert.Throws<ArgumentException>(() => new InteractableId(raw!));
    }

    [Fact]
    public void InteractableId_PreservesOriginalCasing_WhileComparingAndHashingOrdinalIgnoreCase()
    {
        Assert.True(InteractableId.IsValidName("Inn_Door 01"));
        Assert.True(InteractableId.TryParse("Inn_Door 01", out var mixed));
        var lower = InteractableId.Parse("inn_door 01");
        var later = InteractableId.Parse("Inn_Door 02");

        Assert.Equal("Inn_Door 01", mixed.Value);
        Assert.Equal("Inn_Door 01", mixed.ToString());
        Assert.Equal("inn_door 01", lower.Value);
        Assert.Equal(mixed, lower);
        Assert.True(mixed == lower);
        Assert.Equal(mixed.GetHashCode(), lower.GetHashCode());
        Assert.Equal(0, mixed.CompareTo(lower));
        Assert.True(mixed < later);
        Assert.True(later > mixed);
        Assert.True(mixed <= later);
        Assert.True(later >= mixed);
    }

    [Fact]
    public void InteractionOptionId_DefaultIsInvalid_AndOrderedBeforeValidIds()
    {
        InteractionOptionId invalid = default;
        var valid = InteractionOptionId.Parse("Talk");

        Assert.Equal(InteractionOptionId.Invalid, invalid);
        Assert.False(invalid.IsValid);
        Assert.Equal(string.Empty, invalid.Value);
        Assert.Equal("<invalid>", invalid.ToString());
        Assert.Equal(0, invalid.GetHashCode());
        Assert.True(invalid < valid);
        Assert.True(valid > invalid);
        Assert.Equal(0, invalid.CompareTo(InteractionOptionId.Invalid));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\n")]
    [InlineData(" open")]
    [InlineData("open ")]
    [InlineData(" open ")]
    public void InteractionOptionId_RejectsNullEmptyWhitespaceOrOuterWhitespace(string? raw)
    {
        Assert.False(InteractionOptionId.IsValidName(raw));
        Assert.False(InteractionOptionId.TryParse(raw, out var parsed));
        Assert.Equal(InteractionOptionId.Invalid, parsed);
        Assert.Throws<ArgumentException>(() => InteractionOptionId.Parse(raw!));
        Assert.Throws<ArgumentException>(() => new InteractionOptionId(raw!));
    }

    [Fact]
    public void InteractionOptionId_PreservesOriginalCasing_WhileComparingAndHashingOrdinalIgnoreCase()
    {
        Assert.True(InteractionOptionId.IsValidName("OpenChest"));
        Assert.True(InteractionOptionId.TryParse("OpenChest", out var camel));
        var upper = InteractionOptionId.Parse("OPENCHEST");
        var talk = InteractionOptionId.Parse("Talk");

        Assert.Equal("OpenChest", camel.Value);
        Assert.Equal("OpenChest", camel.ToString());
        Assert.Equal("OPENCHEST", upper.Value);
        Assert.Equal(camel, upper);
        Assert.True(camel == upper);
        Assert.False(camel != upper);
        Assert.Equal(camel.GetHashCode(), upper.GetHashCode());
        Assert.Equal(0, camel.CompareTo(upper));
        Assert.True(camel < talk);
        Assert.True(talk > camel);
    }

    [Fact]
    public void EntityIdentifiers_UseCultureIndependentOrdinalIgnoreCaseSorting()
    {
        // Turkish-I check: 'i' and 'I' must match under OrdinalIgnoreCase regardless of locale.
        var lowerI = InteractionOptionId.Parse("inspect");
        var upperI = InteractionOptionId.Parse("INSPECT");
        Assert.Equal(lowerI, upperI);
        Assert.Equal(lowerI.GetHashCode(), upperI.GetHashCode());

        var ids = new[]
        {
            InteractableId.Parse("zeta"),
            InteractableId.Invalid,
            InteractableId.Parse("Alpha"),
            InteractableId.Parse("beta"),
        };
        Array.Sort(ids);

        Assert.Equal(InteractableId.Invalid, ids[0]);
        Assert.Equal("Alpha", ids[1].Value);
        Assert.Equal("beta", ids[2].Value);
        Assert.Equal("zeta", ids[3].Value);
    }
}