using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class AttributeSetAggregationTests
{
    [Fact]
    public void TwoAttributeSets_SharingOneDefinition_AreCompletelyIsolated()
    {
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
            new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP"),
            new AttributeDefinition("Attack", defaultBaseValue: 20.0, minValue: 0.0),
        ]);

        var hero = new AttributeSet(definition);
        var ally = new AttributeSet(definition);

        var sword = new GrantSource("equip.iron_sword", "Equipment");
        var grant = hero.AddModifier(new AttributeModifier("Attack", AttributeModifierOp.Add, 15.0), sword);
        Assert.True(grant.IsSuccess);
        Assert.True(hero.SetBaseValue("MaxHP", 180.0).IsSuccess);
        Assert.True(hero.SetBaseValue("HP", 150.0).IsSuccess);

        Assert.Equal(35.0, hero.GetCurrentValue("Attack").Value);
        Assert.Equal(180.0, hero.GetCurrentValue("MaxHP").Value);
        Assert.Equal(150.0, hero.GetCurrentValue("HP").Value);

        // Ally and shared definition remain untouched
        Assert.Equal(20.0, ally.GetBaseValue("Attack").Value);
        Assert.Equal(20.0, ally.GetCurrentValue("Attack").Value);
        Assert.Equal(100.0, ally.GetBaseValue("MaxHP").Value);
        Assert.Equal(100.0, ally.GetCurrentValue("MaxHP").Value);
        Assert.Equal(100.0, ally.GetCurrentValue("HP").Value);
        Assert.Equal(0, ally.ActiveModifierCount);

        Assert.Equal(100.0, definition.GetDefinition("MaxHP").DefaultBaseValue);
        Assert.Equal(20.0, definition.GetDefinition("Attack").DefaultBaseValue);
    }

    [Fact]
    public void AddAndAdditiveMultiply_ComputeDeterministicFormulaIndependentOfInsertionOrder()
    {
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("Attack", defaultBaseValue: 100.0),
        ]);

        var sourceA = new GrantSource("buff.a", "Buff");
        var sourceB = new GrantSource("buff.b", "Buff");

        // Order 1: Add then Multiply
        var set1 = new AttributeSet(definition);
        Assert.True(set1.AddModifier(new AttributeModifier("Attack", AttributeModifierOp.Add, 20.0), sourceA).IsSuccess);
        Assert.True(set1.AddModifier(new AttributeModifier("Attack", AttributeModifierOp.Add, 5.0), sourceB).IsSuccess);
        Assert.True(set1.AddModifier(new AttributeModifier("Attack", AttributeModifierOp.Multiply, 0.5), sourceA).IsSuccess);
        Assert.True(set1.AddModifier(new AttributeModifier("Attack", AttributeModifierOp.Multiply, 0.2), sourceB).IsSuccess);

        // Order 2: Interleaved Multiply and Add in reverse order
        var set2 = new AttributeSet(definition);
        Assert.True(set2.AddModifier(new AttributeModifier("Attack", AttributeModifierOp.Multiply, 0.2), sourceB).IsSuccess);
        Assert.True(set2.AddModifier(new AttributeModifier("Attack", AttributeModifierOp.Add, 5.0), sourceB).IsSuccess);
        Assert.True(set2.AddModifier(new AttributeModifier("Attack", AttributeModifierOp.Multiply, 0.5), sourceA).IsSuccess);
        Assert.True(set2.AddModifier(new AttributeModifier("Attack", AttributeModifierOp.Add, 20.0), sourceA).IsSuccess);

        // (100 + 20 + 5) * (1 + 0.5 + 0.2) = 125 * 1.7 = 212.5
        Assert.Equal(212.5, set1.GetCurrentValue("Attack").Value);
        Assert.Equal(212.5, set2.GetCurrentValue("Attack").Value);
    }

    [Fact]
    public void Override_ShortCircuitsAddAndMultiply_ResolvesByPriorityThenLatestHandle_AndFallsBackOnRevoke()
    {
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("Speed", defaultBaseValue: 50.0, minValue: 0.0),
        ]);

        var set = new AttributeSet(definition);
        var buff = new GrantSource("buff.haste", "Buff");
        var slow = new GrantSource("debuff.freeze", "Debuff");
        var boss = new GrantSource("debuff.timestop", "Debuff");

        Assert.True(set.AddModifier(new AttributeModifier("Speed", AttributeModifierOp.Add, 30.0), buff).IsSuccess);
        Assert.True(set.AddModifier(new AttributeModifier("Speed", AttributeModifierOp.Multiply, 0.5), buff).IsSuccess);
        Assert.Equal(120.0, set.GetCurrentValue("Speed").Value);

        // First Override at priority 10 short-circuits (50 + 30) * 1.5
        var overrideLow = set.AddModifier(new AttributeModifier("Speed", AttributeModifierOp.Override, 10.0, priority: 10), slow);
        Assert.True(overrideLow.IsSuccess);
        Assert.Equal(10.0, set.GetCurrentValue("Speed").Value);

        // Higher priority (20) wins even if added before another lower-priority override
        var overrideHigh = set.AddModifier(new AttributeModifier("Speed", AttributeModifierOp.Override, 0.0, priority: 20), boss);
        Assert.True(overrideHigh.IsSuccess);
        Assert.Equal(0.0, set.GetCurrentValue("Speed").Value);

        // Lower priority (5) added later does NOT beat priority 20
        var overrideLowerLater = set.AddModifier(new AttributeModifier("Speed", AttributeModifierOp.Override, 99.0, priority: 5), buff);
        Assert.True(overrideLowerLater.IsSuccess);
        Assert.Equal(0.0, set.GetCurrentValue("Speed").Value);

        // Equal priority (20) added later has larger GrantHandle and wins tie-break
        var overrideHighTie = set.AddModifier(new AttributeModifier("Speed", AttributeModifierOp.Override, 5.0, priority: 20), slow);
        Assert.True(overrideHighTie.IsSuccess);
        Assert.Equal(5.0, set.GetCurrentValue("Speed").Value);

        // Revoking tie-winner falls back to earlier priority 20 override (0.0)
        Assert.True(set.RevokeModifier(overrideHighTie.Handle).IsSuccess);
        Assert.Equal(0.0, set.GetCurrentValue("Speed").Value);

        // Revoking remaining priority 20 override falls back to priority 10 override (10.0)
        Assert.True(set.RevokeModifier(overrideHigh.Handle).IsSuccess);
        Assert.Equal(10.0, set.GetCurrentValue("Speed").Value);

        // Revoking remaining overrides falls back to (50 + 30) * 1.5 = 120.0
        Assert.True(set.RevokeModifier(overrideLow.Handle).IsSuccess);
        Assert.Equal(99.0, set.GetCurrentValue("Speed").Value);
        Assert.True(set.RevokeModifier(overrideLowerLater.Handle).IsSuccess);
        Assert.Equal(120.0, set.GetCurrentValue("Speed").Value);
    }

    [Fact]
    public void DoublePrecision_PreservesExactValuesWithout32BitFloatRoundingDrift()
    {
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("Score", defaultBaseValue: 16_777_216.0),
            new AttributeDefinition("Gold", defaultBaseValue: 10_000_000.0),
        ]);

        var set = new AttributeSet(definition);
        var source = new GrantSource("bonus.precision");

        // In 32-bit float, 16_777_216f + 1f == 16_777_216f (loses +1).
        Assert.True(set.AddModifier(new AttributeModifier("Score", AttributeModifierOp.Add, 1.0), source).IsSuccess);
        Assert.Equal(16_777_217.0, set.GetCurrentValue("Score").Value);

        // In 32-bit float, 10_000_000f + 0.25f + 0.5f loses fractional precision.
        Assert.True(set.AddModifier(new AttributeModifier("Gold", AttributeModifierOp.Add, 0.25), source).IsSuccess);
        Assert.True(set.AddModifier(new AttributeModifier("Gold", AttributeModifierOp.Add, 0.5), source).IsSuccess);
        Assert.Equal(10_000_000.75, set.GetCurrentValue("Gold").Value);
    }

    [Fact]
    public void BaseValueMutation_WhileModifiersActive_RecalculatesImmediatelyAndSettlesAfterRevoke()
    {
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("Attack", defaultBaseValue: 50.0, minValue: 0.0),
        ]);

        var set = new AttributeSet(definition);
        var buff = new GrantSource("buff.rage", "Buff");

        var addGrant = set.AddModifier(new AttributeModifier("Attack", AttributeModifierOp.Add, 10.0), buff);
        var mulGrant = set.AddModifier(new AttributeModifier("Attack", AttributeModifierOp.Multiply, 0.5), buff);
        Assert.Equal(90.0, set.GetCurrentValue("Attack").Value); // (50 + 10) * 1.5

        // Character levels up while buffed: BaseValue 50 -> 80
        Assert.True(set.SetBaseValue("attack", 80.0).IsSuccess);
        Assert.Equal(80.0, set.GetBaseValue("Attack").Value);
        Assert.Equal(135.0, set.GetCurrentValue("Attack").Value); // (80 + 10) * 1.5

        // Buff expires: CurrentValue settles on updated BaseValue (80), never reverting to 50
        Assert.True(set.RevokeModifier(addGrant.Handle).IsSuccess);
        Assert.Equal(120.0, set.GetCurrentValue("Attack").Value); // 80 * 1.5

        Assert.True(set.RevokeModifier(mulGrant.Handle).IsSuccess);
        Assert.Equal(80.0, set.GetCurrentValue("Attack").Value);
        Assert.Equal(80.0, set.GetBaseValue("Attack").Value);
    }

    [Fact]
    public void StaticAndDynamicUpperBoundClamping_PropagatesInTopologicalOrder()
    {
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
            new AttributeDefinition("Mana", defaultBaseValue: 50.0, minValue: 0.0, maxAttributeId: "MaxMana", clampBaseValue: false),
            new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0, maxAttributeId: "HardCapHP"),
            new AttributeDefinition("HardCapHP", defaultBaseValue: 200.0, minValue: 1.0, maxValue: 500.0),
            new AttributeDefinition("MaxMana", defaultBaseValue: 50.0, minValue: 0.0, maxValue: 200.0),
        ]);

        var set = new AttributeSet(definition);
        var armor = new GrantSource("equip.vitality_armor", "Equipment");
        var ring = new GrantSource("equip.mana_ring", "Equipment");

        // Equip armor granting +80 MaxHP -> MaxHP becomes 180
        var armorGrant = set.AddModifier(new AttributeModifier("MaxHP", AttributeModifierOp.Add, 80.0), armor);
        Assert.True(armorGrant.IsSuccess);
        Assert.Equal(180.0, set.GetCurrentValue("MaxHP").Value);

        // Heal HP to 160 (within dynamic MaxHP=180)
        Assert.True(set.SetBaseValue("HP", 160.0).IsSuccess);
        Assert.Equal(160.0, set.GetBaseValue("HP").Value);
        Assert.Equal(160.0, set.GetCurrentValue("HP").Value);

        // Unequip armor -> MaxHP drops to 100 -> HP (ClampBaseValue=true) automatically clamps to 100
        Assert.True(set.RevokeModifier(armorGrant.Handle).IsSuccess);
        Assert.Equal(100.0, set.GetCurrentValue("MaxHP").Value);
        Assert.Equal(100.0, set.GetBaseValue("HP").Value);
        Assert.Equal(100.0, set.GetCurrentValue("HP").Value);

        // Multi-hop propagation: HardCapHP drops from 200 to 60 -> MaxHP clamps to 60 -> HP clamps to 60
        Assert.True(set.SetBaseValue("HardCapHP", 60.0).IsSuccess);
        Assert.Equal(60.0, set.GetCurrentValue("HardCapHP").Value);
        Assert.Equal(60.0, set.GetCurrentValue("MaxHP").Value);
        Assert.Equal(60.0, set.GetBaseValue("HP").Value);
        Assert.Equal(60.0, set.GetCurrentValue("HP").Value);

        // Static MinValue clamp prevents negative values
        Assert.True(set.SetBaseValue("HP", -25.0).IsSuccess);
        Assert.Equal(0.0, set.GetBaseValue("HP").Value);
        Assert.Equal(0.0, set.GetCurrentValue("HP").Value);

        // ClampBaseValue=false keeps BaseValue intact while clamping CurrentValue, and un-clamps when Max increases
        Assert.True(set.SetBaseValue("Mana", 90.0).IsSuccess);
        Assert.Equal(90.0, set.GetBaseValue("Mana").Value);
        Assert.Equal(50.0, set.GetCurrentValue("Mana").Value); // clamped to MaxMana=50

        Assert.True(set.AddModifier(new AttributeModifier("MaxMana", AttributeModifierOp.Add, 70.0), ring).IsSuccess);
        Assert.Equal(120.0, set.GetCurrentValue("MaxMana").Value);
        Assert.Equal(90.0, set.GetCurrentValue("Mana").Value); // automatically un-clamps to 90
    }
}