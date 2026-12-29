using System.Collections.ObjectModel;
using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class EffectDefinitionTests
{
    [Fact]
    public void EffectMagnitude_Constant_StoresFiniteValueAndNormalizesNegativeZero()
    {
        var magnitude = EffectMagnitude.Constant(-0.0);

        Assert.True(magnitude.IsValid);
        Assert.Equal(EffectMagnitudeKind.Constant, magnitude.Kind);
        Assert.Equal(0.0, magnitude.ConstantValue);
        Assert.False(double.IsNegative(magnitude.ConstantValue));
        Assert.Null(magnitude.ParameterKey);
        Assert.Null(magnitude.DefaultValue);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void EffectMagnitude_Constant_RejectsNonFiniteValues(double invalidValue)
    {
        Assert.Throws<ArgumentException>(() => EffectMagnitude.Constant(invalidValue));
    }

    [Fact]
    public void EffectMagnitude_FromParameter_StoresKeyAndOptionalDefault()
    {
        var required = EffectMagnitude.FromParameter("Damage");
        var withDefault = EffectMagnitude.FromParameter("HealPower", -0.0);

        Assert.True(required.IsValid);
        Assert.Equal(EffectMagnitudeKind.Parameter, required.Kind);
        Assert.Equal("Damage", required.ParameterKey);
        Assert.Null(required.DefaultValue);

        Assert.True(withDefault.IsValid);
        Assert.Equal(EffectMagnitudeKind.Parameter, withDefault.Kind);
        Assert.Equal("HealPower", withDefault.ParameterKey);
        Assert.Equal(0.0, withDefault.DefaultValue);
        Assert.False(double.IsNegative(withDefault.DefaultValue!.Value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" Damage")]
    [InlineData("Damage ")]
    public void EffectMagnitude_FromParameter_RejectsInvalidParameterKeys(string? invalidKey)
    {
        Assert.Throws<ArgumentException>(() => EffectMagnitude.FromParameter(invalidKey!));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void EffectMagnitude_FromParameter_RejectsNonFiniteDefaultValue(double invalidDefault)
    {
        Assert.Throws<ArgumentException>(() => EffectMagnitude.FromParameter("Damage", invalidDefault));
    }

    [Fact]
    public void EffectMagnitude_DefaultValue_IsInvalid()
    {
        EffectMagnitude uninitialized = default;

        Assert.False(uninitialized.IsValid);
    }

    [Fact]
    public void EffectModifierSpec_And_EffectBaseValueChange_ValidateInputsAndDefaultState()
    {
        var mod = new EffectModifierSpec("ATK", AttributeModifierOp.Add, EffectMagnitude.Constant(15.0), priority: 2);
        var change = new EffectBaseValueChange("HP", EffectMagnitude.FromParameter("Damage"));

        Assert.True(mod.IsValid);
        Assert.Equal("ATK", mod.AttributeId);
        Assert.Equal(AttributeModifierOp.Add, mod.Operation);
        Assert.Equal(EffectMagnitude.Constant(15.0), mod.Magnitude);
        Assert.Equal(2, mod.Priority);

        Assert.True(change.IsValid);
        Assert.Equal("HP", change.AttributeId);
        Assert.Equal(AttributeModifierOp.Add, change.Operation);
        Assert.Equal(EffectMagnitude.FromParameter("Damage"), change.Magnitude);

        EffectModifierSpec defaultMod = default;
        EffectBaseValueChange defaultChange = default;
        Assert.False(defaultMod.IsValid);
        Assert.False(defaultChange.IsValid);

        Assert.Throws<ArgumentException>(() => new EffectModifierSpec(" ", AttributeModifierOp.Add, EffectMagnitude.Constant(1)));
        Assert.Throws<ArgumentException>(() => new EffectModifierSpec("ATK", (AttributeModifierOp)99, EffectMagnitude.Constant(1)));
        Assert.Throws<ArgumentException>(() => new EffectModifierSpec("ATK", AttributeModifierOp.Add, default));

        Assert.Throws<ArgumentException>(() => new EffectBaseValueChange(" ", EffectMagnitude.Constant(1)));
        Assert.Throws<ArgumentException>(() => new EffectBaseValueChange("HP", EffectMagnitude.Constant(1), (AttributeModifierOp)99));
        Assert.Throws<ArgumentException>(() => new EffectBaseValueChange("HP", default));
    }

    [Fact]
    public void EffectPeriodicSpec_DefaultsExecuteOnApplicationToFalse_AndFreezesChanges()
    {
        var sourceChanges = new List<EffectBaseValueChange>
        {
            new("HP", EffectMagnitude.FromParameter("TickDamage")),
        };

        var periodic = new EffectPeriodicSpec(periodSteps: 1, changes: sourceChanges);
        sourceChanges.Add(new EffectBaseValueChange("MP", EffectMagnitude.Constant(-5.0)));

        Assert.Equal(1, periodic.PeriodSteps);
        Assert.False(periodic.ExecutePeriodicOnApplication);
        var only = Assert.Single(periodic.Changes);
        Assert.Equal("HP", only.AttributeId);
        Assert.IsType<ReadOnlyCollection<EffectBaseValueChange>>(periodic.Changes);
    }

    [Fact]
    public void EffectDefinition_DefensivelyFreezesAllInputCollections_AndPreservesDefaults()
    {
        var effectTags = new List<GameplayTag> { GameplayTag.Parse("Effect.Debuff.Poison") };
        var modifiers = new List<EffectModifierSpec>
        {
            new("DEF", AttributeModifierOp.Add, EffectMagnitude.Constant(-10.0)),
        };
        var grantedTags = new List<GameplayTag> { GameplayTag.Parse("State.Poisoned") };
        var periodicChanges = new List<EffectBaseValueChange>
        {
            new("HP", EffectMagnitude.FromParameter("PoisonTick")),
        };
        var appQuery = GameplayTagQuery.NoTags(GameplayTag.Parse("State.Dead"));
        var immunityQuery = GameplayTagQuery.AnyTags(GameplayTag.Parse("Effect.Debuff.Sleep"));
        var dispelQuery = GameplayTagQuery.AnyTags(GameplayTag.Parse("Effect.Buff.Regen"));

        var definition = new EffectDefinition(
            effectId: "Effect.Poison",
            durationType: EffectDurationType.Duration,
            durationSteps: 3,
            effectTags: effectTags,
            applicationQuery: appQuery,
            modifiers: modifiers,
            grantedTags: grantedTags,
            immunityQuery: immunityQuery,
            periodic: new EffectPeriodicSpec(1, periodicChanges, executePeriodicOnApplication: true),
            removeEffectsQuery: dispelQuery,
            maxStacks: 2,
            refreshDuration: true);

        // Mutate caller lists after construction.
        effectTags.Add(GameplayTag.Parse("Effect.Debuff.Burn"));
        modifiers.Clear();
        grantedTags.Clear();
        periodicChanges.Clear();

        Assert.Equal("Effect.Poison", definition.EffectId);
        Assert.Equal(EffectDurationType.Duration, definition.DurationType);
        Assert.Equal(3, definition.DurationSteps);
        Assert.Equal([GameplayTag.Parse("Effect.Debuff.Poison")], definition.EffectTags);
        Assert.Equal(appQuery, definition.ApplicationQuery);
        Assert.Single(definition.Modifiers);
        Assert.Equal([GameplayTag.Parse("State.Poisoned")], definition.GrantedTags);
        Assert.Equal(immunityQuery, definition.ImmunityQuery);
        Assert.NotNull(definition.Periodic);
        Assert.True(definition.Periodic.ExecutePeriodicOnApplication);
        Assert.Single(definition.Periodic.Changes);
        Assert.Equal(dispelQuery, definition.RemoveEffectsQuery);
        Assert.Equal(2, definition.MaxStacks);
        Assert.True(definition.RefreshDuration);
        Assert.Empty(definition.InstantChanges);

        Assert.IsType<ReadOnlyCollection<GameplayTag>>(definition.EffectTags);
        Assert.IsType<ReadOnlyCollection<EffectModifierSpec>>(definition.Modifiers);
        Assert.IsType<ReadOnlyCollection<GameplayTag>>(definition.GrantedTags);
        Assert.Same(ReadOnlyCollection<EffectBaseValueChange>.Empty, definition.InstantChanges);
    }

    [Fact]
    public void EffectDefinition_InstantEffect_FreezesInstantChanges_AndDefaultsRefreshDurationToFalse()
    {
        var instantChanges = new List<EffectBaseValueChange>
        {
            new("HP", EffectMagnitude.FromParameter("Damage")),
        };

        var definition = new EffectDefinition(
            effectId: "Effect.DirectDamage",
            durationType: EffectDurationType.Instant,
            instantChanges: instantChanges);

        instantChanges.Clear();

        Assert.Equal("Effect.DirectDamage", definition.EffectId);
        Assert.Equal(EffectDurationType.Instant, definition.DurationType);
        Assert.Null(definition.DurationSteps);
        Assert.False(definition.RefreshDuration);
        Assert.Null(definition.MaxStacks);
        Assert.Single(definition.InstantChanges);
        Assert.IsType<ReadOnlyCollection<EffectBaseValueChange>>(definition.InstantChanges);
        Assert.Same(ReadOnlyCollection<GameplayTag>.Empty, definition.EffectTags);
        Assert.Same(ReadOnlyCollection<EffectModifierSpec>.Empty, definition.Modifiers);
        Assert.Same(ReadOnlyCollection<GameplayTag>.Empty, definition.GrantedTags);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" Effect.Buff")]
    [InlineData("Effect.Buff ")]
    public void EffectDefinition_RejectsInvalidEffectId(string? invalidId)
    {
        Assert.Throws<ArgumentException>(() => new EffectDefinition(invalidId!, EffectDurationType.Instant));
    }

    [Fact]
    public void EffectDefinition_RejectsUndefinedDurationType()
    {
        Assert.Throws<ArgumentException>(() => new EffectDefinition("Effect.Bad", (EffectDurationType)99));
    }
}
