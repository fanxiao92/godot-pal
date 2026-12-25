using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class AbilitySystemConfigurationAndIsolationTests
{
    private static AttributeSetDefinition CreateCombatAttributes() => new(
    [
        new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
        new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
        new AttributeDefinition("Attack", defaultBaseValue: 25.0, minValue: 0.0),
        new AttributeDefinition("Defense", defaultBaseValue: 15.0, minValue: 0.0),
    ]);

    [Fact]
    public void AbilitySystemDefinition_ValidatesArguments_AndExposesImmutableConfiguration()
    {
        Assert.Throws<ArgumentNullException>(() => new AbilitySystemDefinition(null!));

        var attributes = CreateCombatAttributes();
        Assert.Throws<ArgumentOutOfRangeException>(() => new AbilitySystemDefinition(attributes, maxReentrancyRounds: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AbilitySystemDefinition(attributes, maxReentrancyRounds: -5));

        var policy = new FloorClampPolicy();
        var catalog = new GameplayTagCatalog(["Status.Buff.Haste", "Status.Debuff.Poison", "Input.Block.Exploration"]);
        var definition = new AbilitySystemDefinition(attributes, policy, catalog, maxReentrancyRounds: 32);

        Assert.Same(attributes, definition.Attributes);
        Assert.Same(policy, definition.ClampPolicy);
        Assert.Same(catalog, definition.TagCatalog);
        Assert.Equal(32, definition.MaxReentrancyRounds);

        var defaultDefinition = new AbilitySystemDefinition(attributes);
        Assert.Same(attributes, defaultDefinition.Attributes);
        Assert.Null(defaultDefinition.ClampPolicy);
        Assert.Null(defaultDefinition.TagCatalog);
        Assert.Equal(GasReentrancyLimitExceededException.DefaultMaxRounds, defaultDefinition.MaxReentrancyRounds);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void AbilitySystem_RejectsNullOrWhitespaceOwnerId_FailFast(string? invalidOwnerId)
    {
        var definition = new AbilitySystemDefinition(CreateCombatAttributes());

        Assert.Throws<ArgumentException>(() => new AbilitySystem(invalidOwnerId!, definition));
    }

    [Fact]
    public void AbilitySystem_RejectsNullDefinition_AndNonPositiveMaxReentrancyRounds()
    {
        var definition = new AbilitySystemDefinition(CreateCombatAttributes());

        Assert.Throws<ArgumentNullException>(() => new AbilitySystem("hero.xiaoyao", null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AbilitySystem("hero.xiaoyao", definition, maxReentrancyRounds: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AbilitySystem("hero.xiaoyao", definition, maxReentrancyRounds: -1));
    }

    [Fact]
    public void TwoAbilitySystems_SharingSingleDefinition_AreCompletelyIsolated_AndNeverMutateSharedConfig()
    {
        var attributes = CreateCombatAttributes();
        var policy = new FloorClampPolicy();
        var catalog = new GameplayTagCatalog(["Status.Debuff.Poison", "Status.Buff.Shield"]);
        var sharedDefinition = new AbilitySystemDefinition(attributes, policy, catalog);

        var heroA = new AbilitySystem("hero.xiaoyao", sharedDefinition);
        var heroB = new AbilitySystem("hero.linger", sharedDefinition);

        Assert.Equal("hero.xiaoyao", heroA.OwnerId);
        Assert.Equal("hero.linger", heroB.OwnerId);
        Assert.Same(sharedDefinition, heroA.Definition);
        Assert.Same(sharedDefinition, heroB.Definition);
        Assert.Same(attributes, heroA.Attributes.Definition);
        Assert.Same(attributes, heroB.Attributes.Definition);

        var poison = GameplayTag.Parse("Status.Debuff.Poison");
        var source = new GrantSource("skill.venom", "Debuff");

        var tagGrant = heroA.Tags.Grant(poison, source);
        var modGrant = heroA.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 12.9, source);
        var baseResult = heroA.Attributes.SetBaseValue("HP", 60.7);

        Assert.True(tagGrant.IsSuccess);
        Assert.True(modGrant.IsSuccess);
        Assert.True(baseResult.IsSuccess);

        // Hero A reflects mutations (with FloorClampPolicy applied)
        Assert.True(heroA.Tags.HasTag(GameplayTag.Parse("Status.Debuff")));
        Assert.Equal(37.0, heroA.Attributes.GetCurrentValue("Attack").Value);
        Assert.Equal(60.0, heroA.Attributes.GetBaseValue("HP").Value);
        Assert.Equal(60.0, heroA.Attributes.GetCurrentValue("HP").Value);

        // Hero B is completely unaffected
        Assert.False(heroB.Tags.HasTag(GameplayTag.Parse("Status")));
        Assert.Equal(0, heroB.Tags.ActiveGrantCount);
        Assert.Equal(0, heroB.Attributes.ActiveModifierCount);
        Assert.Equal(25.0, heroB.Attributes.GetBaseValue("Attack").Value);
        Assert.Equal(25.0, heroB.Attributes.GetCurrentValue("Attack").Value);
        Assert.Equal(100.0, heroB.Attributes.GetBaseValue("HP").Value);
        Assert.Equal(100.0, heroB.Attributes.GetCurrentValue("HP").Value);

        // Shared definitions remain untouched
        Assert.Equal(100.0, sharedDefinition.Attributes.GetDefinition("HP").DefaultBaseValue);
        Assert.Equal(25.0, sharedDefinition.Attributes.GetDefinition("Attack").DefaultBaseValue);
        Assert.Equal(2, sharedDefinition.TagCatalog!.Count);
    }

    [Fact]
    public void AbilitySystem_SharesSingleInstanceScopedHandleGenerator_AcrossTagsAndAttributes()
    {
        var definition = new AbilitySystemDefinition(CreateCombatAttributes());
        var heroA = new AbilitySystem("hero.a", definition);
        var heroB = new AbilitySystem("hero.b", definition);

        var source = new GrantSource("equip.jade_ring", "Equipment");
        var h1 = heroA.Tags.Grant(GameplayTag.Parse("Status.Buff.Aura"), source);
        var h2 = heroA.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 10.0, source);
        var h3 = heroA.Tags.Grant(GameplayTag.Parse("Status.Buff.Focus"), source);
        var h4 = heroA.Attributes.AddModifier("Defense", AttributeModifierOp.Add, 5.0, source);

        Assert.Equal(new GrantHandle(1), h1.Handle);
        Assert.Equal(new GrantHandle(2), h2.Handle);
        Assert.Equal(new GrantHandle(3), h3.Handle);
        Assert.Equal(new GrantHandle(4), h4.Handle);

        // Independent AbilitySystem starts its own deterministic sequence from 1
        var b1 = heroB.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 3.0, source);
        var b2 = heroB.Tags.Grant(GameplayTag.Parse("Status.Buff.Aura"), source);
        Assert.Equal(new GrantHandle(1), b1.Handle);
        Assert.Equal(new GrantHandle(2), b2.Handle);
    }

    private sealed class FloorClampPolicy : IAttributeClampPolicy
    {
        public double Clamp(in AttributeClampContext context) => Math.Floor(context.ClampedValue);
    }
}