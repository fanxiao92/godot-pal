using System.Collections.ObjectModel;
using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class GasDefinitionRegistryTests
{
    [Fact]
    public void Empty_HasZeroDefinitionsAndReadOnlyEmptyCollections()
    {
        var empty = GasDefinitionRegistry.Empty;

        Assert.Equal(0, empty.EffectCount);
        Assert.Equal(0, empty.AbilityCount);
        Assert.Same(ReadOnlyCollection<EffectDefinition>.Empty, empty.Effects);
        Assert.Same(ReadOnlyCollection<AbilityDefinition>.Empty, empty.Abilities);
        Assert.False(empty.ContainsEffect("Effect.Any"));
        Assert.False(empty.ContainsAbility("Ability.Any"));
        Assert.False(empty.TryGetEffect(null, out _));
        Assert.False(empty.TryGetAbility(" ", out _));
    }

    [Fact]
    public void Lookup_UsesOrdinalIgnoreCase_AndPreservesDeclarationOrder()
    {
        var atkBuff = new EffectDefinition("Effect.AtkBuff", EffectDurationType.Duration, durationSteps: 3);
        var heal = new EffectDefinition("Effect.Heal", EffectDurationType.Instant);
        var slash = new AbilityDefinition("Ability.Slash");
        var guard = new AbilityDefinition("Ability.Guard");

        var effectsInput = new List<EffectDefinition> { atkBuff, heal };
        var abilitiesInput = new List<AbilityDefinition> { slash, guard };

        var registry = new GasDefinitionRegistry(effectsInput, abilitiesInput);

        // Mutating caller lists after construction does not affect registry.
        effectsInput.Clear();
        abilitiesInput.Clear();

        Assert.Equal(2, registry.EffectCount);
        Assert.Equal(2, registry.AbilityCount);
        Assert.Equal([atkBuff, heal], registry.Effects);
        Assert.Equal([slash, guard], registry.Abilities);
        Assert.IsType<ReadOnlyCollection<EffectDefinition>>(registry.Effects);
        Assert.IsType<ReadOnlyCollection<AbilityDefinition>>(registry.Abilities);

        Assert.True(registry.ContainsEffect("effect.atkbuff"));
        Assert.True(registry.TryGetEffect("EFFECT.HEAL", out var foundHeal));
        Assert.Same(heal, foundHeal);
        Assert.Same(atkBuff, registry.GetEffect("effect.ATKBUFF"));

        Assert.True(registry.ContainsAbility("ability.slash"));
        Assert.True(registry.TryGetAbility("ABILITY.GUARD", out var foundGuard));
        Assert.Same(guard, foundGuard);
        Assert.Same(slash, registry.GetAbility("ABILITY.SLASH"));

        Assert.Throws<KeyNotFoundException>(() => registry.GetEffect("Effect.Missing"));
        Assert.Throws<KeyNotFoundException>(() => registry.GetAbility("Ability.Missing"));
    }

    [Theory]
    [InlineData("Effect.Poison", "Effect.Poison")]
    [InlineData("Effect.Poison", "effect.poison")]
    [InlineData("Effect.Poison", "EFFECT.POISON")]
    public void DuplicateEffectId_IsDeterministicallyRejected(string firstId, string secondId)
    {
        var first = new EffectDefinition(firstId, EffectDurationType.Duration, durationSteps: 3);
        var second = new EffectDefinition(secondId, EffectDurationType.Duration, durationSteps: 5);

        Assert.Throws<ArgumentException>(() => new GasDefinitionRegistry([first, second]));

        var created = GasDefinitionRegistry.TryCreate([first, second], null, out var registry, out var result);
        Assert.False(created);
        Assert.Null(registry);
        Assert.True(result.IsFailure);
        Assert.Equal(GasFailureReason.DuplicateDefinition, result.FailureReason);
        Assert.Contains(secondId, result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Ability.Fireball", "Ability.Fireball")]
    [InlineData("Ability.Fireball", "ability.fireball")]
    [InlineData("Ability.Fireball", "ABILITY.FIREBALL")]
    public void DuplicateAbilityId_IsDeterministicallyRejected(string firstId, string secondId)
    {
        var first = new AbilityDefinition(firstId);
        var second = new AbilityDefinition(secondId);

        Assert.Throws<ArgumentException>(() => new GasDefinitionRegistry(abilities: [first, second]));

        var created = GasDefinitionRegistry.TryCreate(null, [first, second], out var registry, out var result);
        Assert.False(created);
        Assert.Null(registry);
        Assert.True(result.IsFailure);
        Assert.Equal(GasFailureReason.DuplicateDefinition, result.FailureReason);
        Assert.Contains(secondId, result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NullDefinitionEntries_AreRejectedByConstructorAndTryCreate()
    {
        var validEffect = new EffectDefinition("Effect.Ok", EffectDurationType.Instant);
        var validAbility = new AbilityDefinition("Ability.Ok");

        Assert.Throws<ArgumentException>(() => new GasDefinitionRegistry([validEffect, null!]));
        Assert.Throws<ArgumentException>(() => new GasDefinitionRegistry(abilities: [validAbility, null!]));

        Assert.False(GasDefinitionRegistry.TryCreate([null!], null, out var reg1, out var res1));
        Assert.Null(reg1);
        Assert.Equal(GasFailureReason.InvalidDefinition, res1.FailureReason);

        Assert.False(GasDefinitionRegistry.TryCreate(null, [null!], out var reg2, out var res2));
        Assert.Null(reg2);
        Assert.Equal(GasFailureReason.InvalidDefinition, res2.FailureReason);
    }

    [Fact]
    public void SeparateInstances_AreFullyIsolated_AndEffectAndAbilitySpacesAreIndependent()
    {
        var sharedIdEffect = new EffectDefinition("Fireball", EffectDurationType.Instant);
        var sharedIdAbility = new AbilityDefinition("Fireball");
        var otherEffect = new EffectDefinition("IceBolt", EffectDurationType.Instant);

        var ok = GasDefinitionRegistry.TryCreate([sharedIdEffect], [sharedIdAbility], out var registryA, out var resultA);
        var registryB = new GasDefinitionRegistry([otherEffect]);

        Assert.True(ok);
        Assert.True(resultA.IsSuccess);
        Assert.NotNull(registryA);

        Assert.True(registryA.ContainsEffect("fireball"));
        Assert.True(registryA.ContainsAbility("FIREBALL"));
        Assert.False(registryA.ContainsEffect("IceBolt"));

        Assert.True(registryB.ContainsEffect("icebolt"));
        Assert.False(registryB.ContainsEffect("Fireball"));
        Assert.False(registryB.ContainsAbility("Fireball"));
    }
}
