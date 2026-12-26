using System.Collections.ObjectModel;
using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class AbilityDefinitionTests
{
    [Fact]
    public void AbilityCost_ReportsValidityAcrossValidAndInvalidConfigurations()
    {
        var valid = new AbilityCost("MP", 15.0);
        Assert.True(valid.IsValid);
        Assert.Equal("MP", valid.AttributeId);
        Assert.Equal(15.0, valid.Amount);

        Assert.False(default(AbilityCost).IsValid);
        Assert.False(new AbilityCost("", 10.0).IsValid);
        Assert.False(new AbilityCost(" MP ", 10.0).IsValid);
        Assert.False(new AbilityCost("MP", 0.0).IsValid);
        Assert.False(new AbilityCost("MP", -5.0).IsValid);
        Assert.False(new AbilityCost("MP", double.NaN).IsValid);
        Assert.False(new AbilityCost("MP", double.PositiveInfinity).IsValid);
    }

    [Fact]
    public void AbilityActivationContext_Empty_HasReadOnlyEmptyCollectionsAndNullOptionals()
    {
        var empty = AbilityActivationContext.Empty;

        Assert.Same(ReadOnlyCollection<AbilitySystem>.Empty, empty.Targets);
        Assert.Empty(empty.Parameters);
        Assert.IsType<ReadOnlyDictionary<string, double>>(empty.Parameters);
        Assert.False(empty.TryGetParameter("Damage", out _));
        Assert.Null(empty.UserContext);
        Assert.Null(empty.ActivationSource);
    }

    [Fact]
    public void AbilityActivationContext_FreezesTargetsAndParameters_AndSupportsCaseInsensitiveLookup()
    {
        var schema = new AttributeSetDefinition([new AttributeDefinition("HP", 100.0)]);
        var systemDef = new AbilitySystemDefinition(schema);
        var targetA = new AbilitySystem("EnemyA", systemDef);
        var targetB = new AbilitySystem("EnemyB", systemDef);

        var targets = new List<AbilitySystem> { targetA };
        var parameters = new Dictionary<string, double> { ["Damage"] = 42.5, ["Zero"] = -0.0 };
        var opaqueContext = new object();
        var source = new GrantSource("Cast:1", "Ability");

        var context = new AbilityActivationContext(
            targets: targets,
            parameters: parameters,
            userContext: opaqueContext,
            activationSource: source);

        targets.Add(targetB);
        parameters["Damage"] = 999.0;
        parameters["Extra"] = 1.0;

        Assert.Equal([targetA], context.Targets);
        Assert.IsType<ReadOnlyCollection<AbilitySystem>>(context.Targets);
        Assert.Equal(2, context.Parameters.Count);
        Assert.IsType<ReadOnlyDictionary<string, double>>(context.Parameters);
        Assert.True(context.TryGetParameter("damage", out var damage));
        Assert.Equal(42.5, damage);
        Assert.True(context.TryGetParameter("ZERO", out var zero));
        Assert.Equal(0.0, zero);
        Assert.False(double.IsNegative(zero));
        Assert.False(context.TryGetParameter("Extra", out _));
        Assert.Same(opaqueContext, context.UserContext);
        Assert.Equal(source, context.ActivationSource);
    }

    [Fact]
    public void AbilityActivationContext_RejectsNullTargetsInvalidParametersAndInvalidSource()
    {
        var schema = new AttributeSetDefinition([new AttributeDefinition("HP", 100.0)]);
        var target = new AbilitySystem("Enemy", new AbilitySystemDefinition(schema));

        Assert.Throws<ArgumentException>(() => new AbilityActivationContext(targets: [target, null!]));
        Assert.Throws<ArgumentException>(() => new AbilityActivationContext(
            parameters: [new KeyValuePair<string, double>(" ", 1.0)]));
        Assert.Throws<ArgumentException>(() => new AbilityActivationContext(
            parameters: [new KeyValuePair<string, double>("Damage ", 1.0)]));
        Assert.Throws<ArgumentException>(() => new AbilityActivationContext(
            parameters:
            [
                new KeyValuePair<string, double>("Damage", 10.0),
                new KeyValuePair<string, double>("damage", 20.0),
            ]));
        Assert.Throws<ArgumentException>(() => new AbilityActivationContext(
            parameters: [new KeyValuePair<string, double>("Damage", double.NaN)]));
        Assert.Throws<ArgumentException>(() => new AbilityActivationContext(
            parameters: [new KeyValuePair<string, double>("Damage", double.PositiveInfinity)]));
        Assert.Throws<ArgumentException>(() => new AbilityActivationContext(
            activationSource: default(GrantSource)));
    }

    [Fact]
    public void AbilityDefinition_FreezesAllCollections_AndWiresSynchronousCustomExecutionCallback()
    {
        var activationQuery = GameplayTagQuery.NoTags(
            GameplayTag.Parse("State.Silenced"),
            GameplayTag.Parse("Cooldown.Fireball"));
        var costs = new List<AbilityCost> { new("MP", 20.0) };
        var selfEffects = new List<string> { "Effect.CastFocus" };
        var targetEffects = new List<string> { "Effect.Burn" };

        string? observedAbilityId = null;
        int observedTargetCount = -1;
        double observedScale = 0.0;
        object? observedUserContext = null;

        var ability = new AbilityDefinition(
            abilityId: "Ability.Fireball",
            activationQuery: activationQuery,
            costs: costs,
            cooldownEffectId: "Effect.Cooldown.Fireball",
            selfEffects: selfEffects,
            targetEffects: targetEffects,
            customExecution: ctx =>
            {
                observedAbilityId = ctx.Ability.AbilityId;
                observedTargetCount = ctx.Targets.Count;
                ctx.ActivationContext.TryGetParameter("PowerScale", out observedScale);
                observedUserContext = ctx.UserContext;
            });

        costs.Clear();
        selfEffects.Clear();
        targetEffects.Clear();

        Assert.Equal("Ability.Fireball", ability.AbilityId);
        Assert.Equal(activationQuery, ability.ActivationQuery);
        Assert.Equal([new AbilityCost("MP", 20.0)], ability.Costs);
        Assert.Equal("Effect.Cooldown.Fireball", ability.CooldownEffectId);
        Assert.Equal(["Effect.CastFocus"], ability.SelfEffects);
        Assert.Equal(["Effect.Burn"], ability.TargetEffects);
        Assert.NotNull(ability.CustomExecution);

        Assert.IsType<ReadOnlyCollection<AbilityCost>>(ability.Costs);
        Assert.IsType<ReadOnlyCollection<string>>(ability.SelfEffects);
        Assert.IsType<ReadOnlyCollection<string>>(ability.TargetEffects);

        var schema = new AttributeSetDefinition([new AttributeDefinition("HP", 100.0)]);
        var systemDef = new AbilitySystemDefinition(schema);
        var caster = new AbilitySystem("Hero", systemDef);
        var enemy = new AbilitySystem("Slime", systemDef);
        var userContext = new object();
        var activationContext = new AbilityActivationContext(
            targets: [enemy],
            parameters: new Dictionary<string, double> { ["PowerScale"] = 1.5 },
            userContext: userContext);
        var execContext = new AbilityExecutionContext(
            ability: ability,
            executionSource: new GrantSource("Ability.Fireball", "Ability"),
            activationContext: activationContext,
            casterTags: caster.Tags,
            casterAttributes: caster.Attributes,
            caster: caster);

        ability.CustomExecution(execContext);

        Assert.Equal("Ability.Fireball", observedAbilityId);
        Assert.Equal(1, observedTargetCount);
        Assert.Equal(1.5, observedScale);
        Assert.Same(userContext, observedUserContext);
        Assert.Same(caster, execContext.Caster);
        Assert.Same(caster.Tags, execContext.CasterTags);
        Assert.Same(caster.Attributes, execContext.CasterAttributes);
    }

    [Fact]
    public void AbilityDefinition_AcceptsIAbilityExecutionHandler_WithoutAsyncOrLibraryChanges()
    {
        var handler = new RecordingExecutionHandler();
        var ability = new AbilityDefinition(
            abilityId: "Ability.Strike",
            customExecutionHandler: handler);

        var schema = new AttributeSetDefinition([new AttributeDefinition("HP", 100.0)]);
        var casterTags = new GameplayTagSet();
        var casterAttributes = new AttributeSet(schema);
        var execContext = new AbilityExecutionContext(
            ability: ability,
            executionSource: new GrantSource("Ability.Strike", "Ability"),
            activationContext: AbilityActivationContext.Empty,
            casterTags: casterTags,
            casterAttributes: casterAttributes,
            caster: null);

        Assert.NotNull(ability.CustomExecution);
        ability.CustomExecution!(execContext);

        Assert.Equal(1, handler.CallCount);
        Assert.Same(execContext, handler.LastContext);
        Assert.Null(execContext.Caster);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" Ability.A")]
    [InlineData("Ability.A ")]
    public void AbilityDefinition_RejectsInvalidAbilityId(string? invalidId)
    {
        Assert.Throws<ArgumentException>(() => new AbilityDefinition(invalidId!));
    }

    [Fact]
    public void AbilityDefinition_RejectsNullEffectReferenceElements()
    {
        Assert.Throws<ArgumentException>(() => new AbilityDefinition("Ability.A", selfEffects: ["Effect.Ok", null!]));
        Assert.Throws<ArgumentException>(() => new AbilityDefinition("Ability.A", targetEffects: [null!]));
    }

    private sealed class RecordingExecutionHandler : IAbilityExecutionHandler
    {
        public int CallCount { get; private set; }

        public AbilityExecutionContext? LastContext { get; private set; }

        public void Execute(AbilityExecutionContext context)
        {
            CallCount++;
            LastContext = context;
        }
    }
}
