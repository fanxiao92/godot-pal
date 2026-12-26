using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class AttributeSetProvenanceAndClampPolicyTests
{
    [Fact]
    public void RevocationAndProvenance_SupportsSingleHandleAndSourceBatchRevocationWithBreakdownInspection()
    {
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
            new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
            new AttributeDefinition("Attack", defaultBaseValue: 30.0, minValue: 0.0),
        ]);

        var set = new AttributeSet(definition);
        var armor = new GrantSource("equip.dragon_mail", "Equipment");
        var sword = new GrantSource("equip.sun_blade", "Equipment");
        var buff = new GrantSource("buff.war_cry", "Buff");

        // Same source granting two distinct modifiers on the same attribute and one on another
        var armorHp1 = set.AddModifier(new AttributeModifier("maxhp", AttributeModifierOp.Add, 40.0), armor);
        var armorHp2 = set.AddModifier(new AttributeModifier("MaxHP", AttributeModifierOp.Add, 20.0), armor);
        var armorAtk = set.AddModifier(new AttributeModifier("Attack", AttributeModifierOp.Add, 5.0), armor);
        var swordAtk = set.AddModifier(new AttributeModifier("Attack", AttributeModifierOp.Add, 15.0), sword);
        var buffMul = set.AddModifier(new AttributeModifier("Attack", AttributeModifierOp.Multiply, 0.25), buff);

        Assert.True(armorHp1.IsSuccess && armorHp2.IsSuccess && armorAtk.IsSuccess && swordAtk.IsSuccess && buffMul.IsSuccess);
        Assert.NotEqual(armorHp1.Handle, armorHp2.Handle);
        Assert.Equal(5, set.ActiveModifierCount);

        // Raise HP to 150 under boosted MaxHP (160)
        Assert.True(set.SetBaseValue("HP", 150.0).IsSuccess);
        Assert.Equal(150.0, set.GetCurrentValue("HP").Value);

        // Inspect Attack breakdown & provenance
        var breakdownResult = set.GetBreakdown("attack");
        Assert.True(breakdownResult.IsSuccess);
        var breakdown = breakdownResult.Breakdown!;
        Assert.Equal("Attack", breakdown.AttributeId);
        Assert.Equal(30.0, breakdown.BaseValue);
        Assert.Equal(20.0, breakdown.AddSum);
        Assert.Equal(0.25, breakdown.MultiplySum);
        Assert.False(breakdown.HasOverride);
        Assert.Null(breakdown.WinningOverride);
        Assert.Equal(62.5, breakdown.RawValue);     // (30 + 20) * 1.25
        Assert.Equal(62.5, breakdown.CurrentValue);
        Assert.Equal(
            [armorAtk.Handle, swordAtk.Handle, buffMul.Handle],
            breakdown.Modifiers.Select(m => m.Handle).ToArray());
        Assert.Equal(
            [armor, sword, buff],
            breakdown.Modifiers.Select(m => m.Source).ToArray());
        Assert.All(breakdown.Modifiers, m => Assert.Equal("Attack", m.Modifier.AttributeId));

        // Provenance queries by handle, source, and category
        Assert.True(set.TryGetModifier(armorHp1.Handle, out var found));
        Assert.Equal(armor, found.Source);
        Assert.Equal("MaxHP", found.Modifier.AttributeId);
        Assert.Equal(40.0, found.Modifier.Magnitude);

        Assert.Equal(
            [armorHp1.Handle, armorHp2.Handle, armorAtk.Handle],
            set.GetModifiersBySource(armor).Select(m => m.Handle).ToArray());
        Assert.Equal(
            [armorHp1.Handle, armorHp2.Handle, armorAtk.Handle, swordAtk.Handle],
            set.GetModifiersByCategory("Equipment").Select(m => m.Handle).ToArray());
        Assert.Equal(
            [buffMul.Handle],
            set.GetModifiersByCategory("Buff").Select(m => m.Handle).ToArray());
        Assert.Equal(5, set.GetAllActiveModifiers().Count);

        // Revoking one handle from armor leaves the sibling handle from the same source intact
        Assert.True(set.RevokeModifier(armorHp2.Handle).IsSuccess);
        Assert.Equal(140.0, set.GetCurrentValue("MaxHP").Value);
        Assert.Equal(140.0, set.GetCurrentValue("HP").Value); // clamped from 150 -> 140
        Assert.Equal(2, set.GetModifiersBySource(armor).Count);

        // RevokeBySource atomically removes all remaining armor grants without touching sword or buff
        var batchRevoke = set.RevokeBySource(armor);
        Assert.True(batchRevoke.IsSuccess);
        Assert.Equal(2, batchRevoke.RevokedCount);
        Assert.Equal([armorHp1.Handle, armorAtk.Handle], batchRevoke.RevokedHandles.ToArray());

        Assert.Equal(100.0, set.GetCurrentValue("MaxHP").Value);
        Assert.Equal(100.0, set.GetBaseValue("HP").Value);
        Assert.Equal(100.0, set.GetCurrentValue("HP").Value);
        Assert.Equal(56.25, set.GetCurrentValue("Attack").Value); // (30 + 15) * 1.25
        Assert.Empty(set.GetModifiersBySource(armor));
        Assert.Equal(2, set.ActiveModifierCount);

        // Revoking an already-revoked handle (whether individually or via RevokeBySource) returns AlreadyRevoked
        var reRevokeIndividual = set.RevokeModifier(armorHp2.Handle);
        Assert.True(reRevokeIndividual.IsFailure);
        Assert.Equal(GasFailureReason.AlreadyRevoked, reRevokeIndividual.FailureReason);

        var reRevokeBatchMember = set.RevokeModifier(armorHp1.Handle);
        Assert.True(reRevokeBatchMember.IsFailure);
        Assert.Equal(GasFailureReason.AlreadyRevoked, reRevokeBatchMember.FailureReason);

        // Revoking a valid source with zero active modifiers succeeds idempotently with 0 revoked handles
        var emptyRevoke = set.RevokeBySource(armor);
        Assert.True(emptyRevoke.IsSuccess);
        Assert.Equal(0, emptyRevoke.RevokedCount);
        Assert.Empty(emptyRevoke.RevokedHandles);
    }

    [Fact]
    public void Breakdown_WithActiveOverrides_ReportsWinningOverrideAndRawValue()
    {
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("Speed", defaultBaseValue: 40.0, minValue: 0.0, maxValue: 50.0),
        ]);

        var set = new AttributeSet(definition);
        var sourceA = new GrantSource("buff.a");
        var sourceB = new GrantSource("buff.b");

        Assert.True(set.AddModifier("Speed", AttributeModifierOp.Add, 10.0, sourceA).IsSuccess);
        var overrideLow = set.AddModifier("Speed", AttributeModifierOp.Override, 25.0, sourceA, priority: 1);
        var overrideHigh = set.AddModifier("Speed", AttributeModifierOp.Override, 80.0, sourceB, priority: 5);

        Assert.True(overrideLow.IsSuccess && overrideHigh.IsSuccess);

        var breakdown = set.GetBreakdown("Speed").Breakdown!;
        Assert.True(breakdown.HasOverride);
        Assert.Equal(overrideHigh.Handle, breakdown.WinningOverride!.Value.Handle);
        Assert.Equal(sourceB, breakdown.WinningOverride.Value.Source);
        Assert.Equal(10.0, breakdown.AddSum);
        Assert.Equal(80.0, breakdown.RawValue);
        Assert.Equal(50.0, breakdown.CurrentValue); // clamped to static MaxValue=50
    }

    [Fact]
    public void RuntimeRejections_ReturnExplicitGasFailureReasonsWithoutCreatingGhostAttributesOrCorruptingState()
    {
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxValue: 200.0),
        ]);

        var validSource = new GrantSource("buff.test");
        var otherTagSet = new GameplayTagSet();
        var externalHandle = otherTagSet.Grant(GameplayTag.Parse("Status.Buff.Other"), validSource).Handle;
        var set = new AttributeSet(definition);

        // UnknownAttribute on reads, writes, and modifier additions
        Assert.Equal(GasFailureReason.UnknownAttribute, set.GetBaseValue("MP").FailureReason);
        Assert.Equal(GasFailureReason.UnknownAttribute, set.GetCurrentValue("MP").FailureReason);
        Assert.Equal(GasFailureReason.UnknownAttribute, set.GetBreakdown("MP").FailureReason);
        Assert.Equal(GasFailureReason.UnknownAttribute, set.GetBaseValue(" ").FailureReason);
        Assert.Equal(GasFailureReason.UnknownAttribute, set.SetBaseValue("MP", 50.0).FailureReason);
        Assert.Equal(
            GasFailureReason.UnknownAttribute,
            set.AddModifier(new AttributeModifier("MP", AttributeModifierOp.Add, 10.0), validSource).FailureReason);
        Assert.Equal(
            GasFailureReason.UnknownAttribute,
            set.AddModifier("MP", AttributeModifierOp.Add, 10.0, validSource).FailureReason);

        Assert.False(set.Contains("MP"));
        Assert.False(set.TryGetBaseValue("MP", out _));
        Assert.False(set.TryGetCurrentValue("MP", out _));

        // InvalidValue for NaN / Infinity / uninitialized modifier / undefined op
        Assert.Equal(GasFailureReason.InvalidValue, set.SetBaseValue("HP", double.NaN).FailureReason);
        Assert.Equal(GasFailureReason.InvalidValue, set.SetBaseValue("HP", double.PositiveInfinity).FailureReason);
        Assert.Equal(GasFailureReason.InvalidValue, set.SetBaseValue("HP", double.NegativeInfinity).FailureReason);
        Assert.Equal(GasFailureReason.InvalidValue, set.AddModifier("HP", AttributeModifierOp.Add, double.NaN, validSource).FailureReason);
        Assert.Equal(GasFailureReason.InvalidValue, set.AddModifier("HP", AttributeModifierOp.Multiply, double.PositiveInfinity, validSource).FailureReason);
        Assert.Equal(GasFailureReason.InvalidValue, set.AddModifier("HP", (AttributeModifierOp)99, 10.0, validSource).FailureReason);
        Assert.Equal(GasFailureReason.InvalidValue, set.AddModifier(default, validSource).FailureReason);

        // InvalidSource for default GrantSource
        Assert.Equal(
            GasFailureReason.InvalidSource,
            set.AddModifier(new AttributeModifier("HP", AttributeModifierOp.Add, 10.0), default).FailureReason);
        Assert.Equal(
            GasFailureReason.InvalidSource,
            set.AddModifier("HP", AttributeModifierOp.Add, 10.0, default).FailureReason);
        Assert.Equal(
            GasFailureReason.InvalidSource,
            set.RevokeBySource(default).FailureReason);

        // InvalidHandle for GrantHandle.Invalid, forged handle, and handle belonging to another subsystem
        Assert.Equal(GasFailureReason.InvalidHandle, set.RevokeModifier(GrantHandle.Invalid).FailureReason);
        Assert.Equal(GasFailureReason.InvalidHandle, set.RevokeModifier(new GrantHandle(999)).FailureReason);
        Assert.Equal(GasFailureReason.InvalidHandle, set.RevokeModifier(externalHandle).FailureReason);

        // Verify original attribute state is completely intact
        Assert.Equal(100.0, set.GetBaseValue("HP").Value);
        Assert.Equal(100.0, set.GetCurrentValue("HP").Value);
        Assert.Equal(0, set.ActiveModifierCount);
    }

    [Fact]
    public void AttributeModifier_Constructor_WithInvalidInputs_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new AttributeModifier(null!, AttributeModifierOp.Add, 1.0));
        Assert.Throws<ArgumentException>(() => new AttributeModifier("  ", AttributeModifierOp.Add, 1.0));
        Assert.Throws<ArgumentException>(() => new AttributeModifier(" HP", AttributeModifierOp.Add, 1.0));
        Assert.Throws<ArgumentException>(() => new AttributeModifier("HP", (AttributeModifierOp)42, 1.0));
        Assert.Throws<ArgumentException>(() => new AttributeModifier("HP", AttributeModifierOp.Add, double.NaN));
        Assert.Throws<ArgumentException>(() => new AttributeModifier("HP", AttributeModifierOp.Add, double.PositiveInfinity));
        Assert.Throws<ArgumentException>(() => new AttributeModifier("HP", AttributeModifierOp.Add, double.NegativeInfinity));

        AttributeModifier uninitialized = default;
        Assert.False(uninitialized.IsValid);
    }

    [Fact]
    public void CustomHostClampPolicy_AppliesFlooringAndCrossAttributeBusinessRulesEndToEndWithoutModifyingLibrary()
    {
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("Attack", defaultBaseValue: 15.0, minValue: 0.0),
            new AttributeDefinition("Defense", defaultBaseValue: 20.0, minValue: 0.0),
            new AttributeDefinition("Shield", defaultBaseValue: 50.0, minValue: 0.0, clampBaseValue: true),
        ]);

        var policy = new TestHostGameClampPolicy();
        var set = new AttributeSet(definition, clampPolicy: policy);
        var buff = new GrantSource("buff.precision_aura", "Buff");

        // Initial Shield (default 50) is clamped by custom host rule Shield <= Defense * 2 (40)
        Assert.Equal(40.0, set.GetBaseValue("Shield").Value);
        Assert.Equal(40.0, set.GetCurrentValue("Shield").Value);

        // Attack = 15 * 1.15 = 17.25 -> custom host policy floors CurrentValue to 17.0
        var grant = set.AddModifier("Attack", AttributeModifierOp.Multiply, 0.15, buff);
        Assert.True(grant.IsSuccess);
        var breakdown = set.GetBreakdown("Attack").Breakdown!;
        Assert.Equal(17.25, breakdown.RawValue);
        Assert.Equal(17.0, breakdown.CurrentValue);

        // Raise Defense to 35 -> Shield can now reach 70 (and floors fractional values to integer)
        Assert.True(set.SetBaseValue("Defense", 35.0).IsSuccess);
        Assert.True(set.SetBaseValue("Shield", 65.9).IsSuccess);
        Assert.Equal(65.0, set.GetBaseValue("Shield").Value);
        Assert.Equal(65.0, set.GetCurrentValue("Shield").Value);

        Assert.True(set.SetBaseValue("Shield", 99.0).IsSuccess);
        Assert.Equal(70.0, set.GetBaseValue("Shield").Value);
        Assert.Equal(70.0, set.GetCurrentValue("Shield").Value);
    }

    [Fact]
    public void FaultyHostClampPolicy_ReturningNonFiniteValue_ThrowsAndLeavesAttributeSetUncorrupted()
    {
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("Attack", defaultBaseValue: 20.0, minValue: 0.0),
        ]);

        var faultyPolicy = new FaultyNonFiniteClampPolicy();
        var set = new AttributeSet(definition, clampPolicy: faultyPolicy);
        var buff = new GrantSource("buff.bad");

        faultyPolicy.ReturnNaN = true;

        // SetBaseValue rolls back cleanly when policy returns NaN
        Assert.Throws<InvalidOperationException>(() => set.SetBaseValue("Attack", 50.0));
        Assert.Equal(20.0, set.GetBaseValue("Attack").Value);
        Assert.Equal(20.0, set.GetCurrentValue("Attack").Value);

        // AddModifier rolls back cleanly when policy returns NaN
        Assert.Throws<InvalidOperationException>(() => set.AddModifier("Attack", AttributeModifierOp.Add, 10.0, buff));
        Assert.Equal(20.0, set.GetCurrentValue("Attack").Value);
        Assert.Equal(0, set.ActiveModifierCount);

        // Once policy behaves properly, normal mutations succeed
        faultyPolicy.ReturnNaN = false;
        var validGrant = set.AddModifier("Attack", AttributeModifierOp.Add, 10.0, buff);
        Assert.True(validGrant.IsSuccess);
        Assert.Equal(30.0, set.GetCurrentValue("Attack").Value);

        // RevokeModifier also rolls back cleanly if policy fails during recalculation
        faultyPolicy.ReturnNaN = true;
        Assert.Throws<InvalidOperationException>(() => set.RevokeModifier(validGrant.Handle));
        Assert.Equal(30.0, set.GetCurrentValue("Attack").Value);
        Assert.Equal(1, set.ActiveModifierCount);
        Assert.True(set.TryGetModifier(validGrant.Handle, out _));
    }

    [Fact]
    public void ArithmeticOverflow_SaturatesToFiniteDoubleBoundsInsteadOfLeakingInfinity()
    {
        var definition = new AttributeSetDefinition(
        [
            new AttributeDefinition("Unbounded", defaultBaseValue: double.MaxValue),
            new AttributeDefinition("Bounded", defaultBaseValue: double.MaxValue, maxValue: 9999.0),
        ]);

        var set = new AttributeSet(definition);
        var source = new GrantSource("buff.huge");

        Assert.True(set.AddModifier("Unbounded", AttributeModifierOp.Add, double.MaxValue, source).IsSuccess);
        var unboundedResult = set.GetCurrentValue("Unbounded");
        Assert.True(unboundedResult.IsSuccess);
        Assert.Equal(double.MaxValue, unboundedResult.Value);

        Assert.True(set.AddModifier("Bounded", AttributeModifierOp.Add, double.MaxValue, source).IsSuccess);
        var boundedResult = set.GetCurrentValue("Bounded");
        Assert.True(boundedResult.IsSuccess);
        Assert.Equal(9999.0, boundedResult.Value);
    }

    [Fact]
    public void ReadOnlyCollections_ReturnedByBreakdownQueriesAndRevocation_CannotBeMutatedViaArrayOrIListCast()
    {
        var definition = new AttributeSetDefinition([new AttributeDefinition("Attack", defaultBaseValue: 10.0)]);
        var set = new AttributeSet(definition);
        var source = new GrantSource("equip.sword", "Equipment");

        Assert.False(set.GetAllActiveModifiers() is ActiveAttributeModifier[]);
        Assert.False(set.GetModifiersBySource(source) is ActiveAttributeModifier[]);
        Assert.False(set.GetModifiersByCategory("Equipment") is ActiveAttributeModifier[]);
        Assert.False(set.GetBreakdown("Attack").Breakdown!.Modifiers is ActiveAttributeModifier[]);

        var grant = set.AddModifier("Attack", AttributeModifierOp.Add, 5.0, source);
        Assert.True(grant.IsSuccess);

        var allModifiers = set.GetAllActiveModifiers();
        var bySource = set.GetModifiersBySource(source);
        var byCategory = set.GetModifiersByCategory("Equipment");
        var breakdownModifiers = set.GetBreakdown("Attack").Breakdown!.Modifiers;

        Assert.False(allModifiers is ActiveAttributeModifier[]);
        Assert.False(bySource is ActiveAttributeModifier[]);
        Assert.False(byCategory is ActiveAttributeModifier[]);
        Assert.False(breakdownModifiers is ActiveAttributeModifier[]);

        Assert.Throws<NotSupportedException>(() => ((IList<ActiveAttributeModifier>)allModifiers).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<ActiveAttributeModifier>)bySource).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<ActiveAttributeModifier>)byCategory).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<ActiveAttributeModifier>)breakdownModifiers).Clear());

        var revocation = set.RevokeBySource(source);
        Assert.True(revocation.IsSuccess);
        Assert.False(revocation.RevokedHandles is GrantHandle[]);
        Assert.Throws<NotSupportedException>(() => ((IList<GrantHandle>)revocation.RevokedHandles).Clear());
    }

    /// <summary>
    /// Host-side pure clamp policy implemented purely outside Pal.Gameplay.GAS:
    /// - Floors Attack CurrentValue to whole numbers.
    /// - Caps Shield to at most Defense * 2 and floors it to whole numbers.
    /// </summary>
    private sealed class TestHostGameClampPolicy : IAttributeClampPolicy
    {
        public double Clamp(in AttributeClampContext context)
        {
            if (string.Equals(context.Definition.AttributeId, "Attack", StringComparison.OrdinalIgnoreCase) &&
                context.Target == AttributeClampTarget.CurrentValue)
            {
                return Math.Floor(context.ClampedValue);
            }

            if (string.Equals(context.Definition.AttributeId, "Shield", StringComparison.OrdinalIgnoreCase))
            {
                var value = context.ClampedValue;
                if (context.Attributes.TryGetCurrentValue("Defense", out var defense))
                {
                    var dynamicCap = defense * 2.0;
                    if (value > dynamicCap)
                    {
                        value = dynamicCap;
                    }
                }

                return Math.Floor(value);
            }

            return context.ClampedValue;
        }
    }

    private sealed class FaultyNonFiniteClampPolicy : IAttributeClampPolicy
    {
        public bool ReturnNaN { get; set; }

        public double Clamp(in AttributeClampContext context)
            => ReturnNaN ? double.NaN : context.ClampedValue;
    }
}