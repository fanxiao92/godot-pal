using System.Collections.ObjectModel;
using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class EffectStackResolverTests
{
    [Fact]
    public void ResolvedBaseValueChange_ValidatesInputsAndNormalizesNegativeZero()
    {
        var change = new ResolvedBaseValueChange("HP", AttributeModifierOp.Add, -0.0);

        Assert.True(change.IsValid);
        Assert.Equal("HP", change.AttributeId);
        Assert.Equal(AttributeModifierOp.Add, change.Operation);
        Assert.Equal(0.0, change.Magnitude);
        Assert.False(double.IsNegative(change.Magnitude));

        ResolvedBaseValueChange uninitialized = default;
        Assert.False(uninitialized.IsValid);

        Assert.Throws<ArgumentException>(() => new ResolvedBaseValueChange(" ", AttributeModifierOp.Add, 1.0));
        Assert.Throws<ArgumentException>(() => new ResolvedBaseValueChange("HP", (AttributeModifierOp)99, 1.0));
        Assert.Throws<ArgumentException>(() => new ResolvedBaseValueChange("HP", AttributeModifierOp.Add, double.NaN));
        Assert.Throws<ArgumentException>(() => new ResolvedBaseValueChange("HP", AttributeModifierOp.Add, double.PositiveInfinity));
    }

    [Fact]
    public void EffectDurationOverride_DistinguishesValidInfiniteAndFiniteFromInvalidValues()
    {
        var infinite = EffectDurationOverride.Infinite;
        var threeSteps = EffectDurationOverride.Steps(3);
        var zeroSteps = EffectDurationOverride.Steps(0);
        var negativeSteps = EffectDurationOverride.Steps(-2);
        EffectDurationOverride uninitialized = default;

        Assert.True(infinite.IsValid);
        Assert.Equal(EffectDurationOverrideKind.Infinite, infinite.Kind);
        Assert.Null(infinite.DurationSteps);

        Assert.True(threeSteps.IsValid);
        Assert.Equal(EffectDurationOverrideKind.FiniteSteps, threeSteps.Kind);
        Assert.Equal(3, threeSteps.DurationSteps);

        Assert.False(zeroSteps.IsValid);
        Assert.False(negativeSteps.IsValid);
        Assert.False(uninitialized.IsValid);
    }

    [Fact]
    public void EffectApplyOptions_FreezesCaseInsensitiveParametersAndMarksInvalidInputsWithoutThrowing()
    {
        var raw = new Dictionary<string, double> { ["Damage"] = -0.0, ["Bonus"] = 12.5 };
        var options = new EffectApplyOptions(raw, EffectDurationOverride.Steps(4));
        raw["Damage"] = 999.0;

        Assert.True(options.IsValid);
        Assert.True(options.TryGetParameter("damage", out var damage));
        Assert.Equal(0.0, damage);
        Assert.False(double.IsNegative(damage));
        Assert.True(options.TryGetParameter("BONUS", out var bonus));
        Assert.Equal(12.5, bonus);
        Assert.Equal(EffectDurationOverride.Steps(4), options.DurationOverride);

        var nonFinite = new EffectApplyOptions(new Dictionary<string, double> { ["Damage"] = double.NaN });
        Assert.False(nonFinite.IsValid);

        var duplicateCase = new EffectApplyOptions(
            [new KeyValuePair<string, double>("Power", 10.0), new KeyValuePair<string, double>("power", 20.0)]);
        Assert.False(duplicateCase.IsValid);

        var badDuration = new EffectApplyOptions(durationOverride: EffectDurationOverride.Steps(0));
        Assert.False(badDuration.IsValid);
    }

    [Fact]
    public void ActiveEffectInstance_ExposesImmutableFieldsAndReadOnlyCollections()
    {
        var mods = new List<AttributeModifier> { new("ATK", AttributeModifierOp.Add, 15.0) };
        var periodic = new List<ResolvedBaseValueChange> { new("HP", AttributeModifierOp.Add, -5.0) };
        var instance = new ActiveEffectInstance(
            handle: new GrantHandle(7),
            source: new GrantSource("Potion", "Consumable"),
            effectId: "Effect.Buff",
            isInfinite: false,
            remainingSteps: 3,
            periodElapsedSteps: 1,
            periodSteps: 2,
            isEffective: true,
            resolvedModifiers: mods,
            resolvedPeriodicChanges: periodic);

        mods.Clear();
        periodic.Clear();

        Assert.Equal(new GrantHandle(7), instance.Handle);
        Assert.Equal(new GrantSource("Potion", "Consumable"), instance.Source);
        Assert.Equal("Effect.Buff", instance.EffectId);
        Assert.False(instance.IsInfinite);
        Assert.Equal(3, instance.RemainingSteps);
        Assert.Equal(1, instance.PeriodElapsedSteps);
        Assert.Equal(2, instance.PeriodSteps);
        Assert.True(instance.IsEffective);
        Assert.False(instance.IsSuppressed);
        Assert.Single(instance.ResolvedModifiers);
        Assert.Single(instance.ResolvedPeriodicChanges);
        Assert.IsType<ReadOnlyCollection<AttributeModifier>>(instance.ResolvedModifiers);
        Assert.IsType<ReadOnlyCollection<ResolvedBaseValueChange>>(instance.ResolvedPeriodicChanges);
    }

    [Fact]
    public void EffectStackResolver_Resolve_GroupsCaseInsensitivelyAndSelectsOldestHandlesUpToMaxStacks()
    {
        var buffLimited = new EffectDefinition("Effect.AtkBuff", EffectDurationType.Duration, durationSteps: 3, maxStacks: 1);
        var poisonStacked = new EffectDefinition("Effect.Poison", EffectDurationType.Duration, durationSteps: 4, maxStacks: 2);
        var unlimitedAura = new EffectDefinition("Effect.Aura", EffectDurationType.Infinite, maxStacks: null);
        var registry = new GasDefinitionRegistry([buffLimited, poisonStacked, unlimitedAura]);

        // Provide instances out of handle order and with mixed EffectId casing to verify deterministic ordering.
        var instances = new[]
        {
            CreateInstance(handle: 5, effectId: "effect.atkbuff", isInfinite: false, remainingSteps: 3),
            CreateInstance(handle: 2, effectId: "Effect.AtkBuff", isInfinite: true, remainingSteps: null),
            CreateInstance(handle: 9, effectId: "Effect.Poison", isInfinite: false, remainingSteps: 4),
            CreateInstance(handle: 3, effectId: "EFFECT.POISON", isInfinite: false, remainingSteps: 4),
            CreateInstance(handle: 6, effectId: "Effect.Poison", isInfinite: false, remainingSteps: 4),
            CreateInstance(handle: 8, effectId: "Effect.Aura", isInfinite: true, remainingSteps: null),
            CreateInstance(handle: 4, effectId: "Effect.Aura", isInfinite: true, remainingSteps: null),
        };

        var projection = EffectStackResolver.Resolve(instances, registry);

        // AtkBuff (MaxStacks=1): handle 2 wins, handle 5 suppressed.
        // Poison (MaxStacks=2): handles 3 & 6 win, handle 9 suppressed.
        // Aura (MaxStacks=null): handles 4 & 8 both win.
        Assert.Equal(
            [new GrantHandle(2), new GrantHandle(3), new GrantHandle(4), new GrantHandle(6), new GrantHandle(8)],
            projection.EffectiveHandles);
        Assert.Equal(
            [new GrantHandle(5), new GrantHandle(9)],
            projection.SuppressedHandles);

        Assert.True(projection.IsEffective(new GrantHandle(2)));
        Assert.False(projection.IsSuppressed(new GrantHandle(2)));
        Assert.True(projection.IsSuppressed(new GrantHandle(5)));
        Assert.False(projection.IsEffective(new GrantHandle(5)));
        Assert.True(projection.IsSuppressed(new GrantHandle(9)));
        Assert.False(projection.IsEffective(new GrantHandle(999)));
        Assert.False(projection.IsSuppressed(new GrantHandle(999)));
    }

    [Fact]
    public void EffectStackResolver_ResolveGroup_HandlesEmptyAndRejectsInvalidMaxStacksOrDuplicateHandles()
    {
        var empty = EffectStackResolver.ResolveGroup([], maxStacks: 1);
        Assert.Empty(empty.EffectiveHandles);
        Assert.Empty(empty.SuppressedHandles);

        Assert.Throws<ArgumentOutOfRangeException>(() => EffectStackResolver.ResolveGroup([new GrantHandle(1)], maxStacks: 0));
        Assert.Throws<ArgumentException>(() => EffectStackResolver.ResolveGroup([new GrantHandle(1), new GrantHandle(1)], maxStacks: 2));
        Assert.Throws<ArgumentException>(() => EffectStackResolver.ResolveGroup([GrantHandle.Invalid], maxStacks: 1));
    }

    private static ActiveEffectInstance CreateInstance(ulong handle, string effectId, bool isInfinite, int? remainingSteps)
        => new(
            handle: new GrantHandle(handle),
            source: new GrantSource($"Source-{handle}"),
            effectId: effectId,
            isInfinite: isInfinite,
            remainingSteps: remainingSteps,
            periodElapsedSteps: 0,
            periodSteps: null,
            isEffective: false);
}
