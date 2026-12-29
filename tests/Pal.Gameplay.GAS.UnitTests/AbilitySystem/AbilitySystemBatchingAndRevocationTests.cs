using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class AbilitySystemBatchingAndRevocationTests
{
    private static AttributeSetDefinition CreateCombatAttributes() => new(
    [
        new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
        new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
        new AttributeDefinition("Attack", defaultBaseValue: 30.0, minValue: 0.0),
        new AttributeDefinition("Defense", defaultBaseValue: 20.0, minValue: 0.0),
    ]);

    [Fact]
    public void BeginBatch_ReadsIntermediateStateImmediately_FoldsMultipleTagAndAttributeMutations_AndDispatchesDeterministicallyOnOuterExit()
    {
        var system = new AbilitySystem("hero.xiaoyao", new AbilitySystemDefinition(CreateCombatAttributes()));

        var oldGear = new GrantSource("equip.iron_armor", "Equipment");
        var newGear = new GrantSource("equip.dragon_mail", "Equipment");
        var auraTag = GameplayTag.Parse("Status.Buff.IronSkin");
        var dragonTag = GameplayTag.Parse("Status.Buff.DragonScale");

        var oldTagGrant = system.Tags.Grant(auraTag, oldGear);
        var oldMaxHpMod = system.Attributes.AddModifier("MaxHP", AttributeModifierOp.Add, 50.0, oldGear);
        var oldDefMod = system.Attributes.AddModifier("Defense", AttributeModifierOp.Add, 10.0, oldGear);
        Assert.True(system.Attributes.SetBaseValue("HP", 150.0).IsSuccess);

        var timeline = new List<string>();
        var tagEvents = new List<TagChangedEvent>();
        var attrEvents = new List<AttributeChangedEvent>();

        system.Tags.TagChanged += evt =>
        {
            tagEvents.Add(evt);
            timeline.Add($"Tag:{evt.Tag.Value}:{evt.OldCount}->{evt.NewCount}");
        };
        system.Attributes.AttributeChanged += evt =>
        {
            attrEvents.Add(evt);
            timeline.Add($"Attr:{evt.AttributeId}:{evt.OldCurrentValue}->{evt.NewCurrentValue}");
        };

        using (var outer = system.BeginBatch())
        {
            using (var inner = system.BeginBatch())
            {
                // Unequip old gear
                Assert.True(system.Tags.Revoke(oldTagGrant.Handle).IsSuccess);
                Assert.True(system.Attributes.RevokeModifier(oldMaxHpMod.Handle).IsSuccess);
                Assert.True(system.Attributes.RevokeModifier(oldDefMod.Handle).IsSuccess);

                // Intermediate state is immediately visible while notifications stay deferred
                Assert.False(system.Tags.HasTag(auraTag));
                Assert.Equal(100.0, system.Attributes.GetCurrentValue("MaxHP").Value);
                Assert.Equal(100.0, system.Attributes.GetCurrentValue("HP").Value);
                Assert.Empty(timeline);

                // Equip new gear
                Assert.True(system.Tags.Grant(dragonTag, newGear).IsSuccess);
                Assert.True(system.Attributes.AddModifier("MaxHP", AttributeModifierOp.Add, 20.0, newGear).IsSuccess);
                Assert.True(system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 15.0, newGear).IsSuccess);
                Assert.True(system.Attributes.AddModifier("Defense", AttributeModifierOp.Add, 10.0, newGear).IsSuccess);

                // Still zero notifications before outer exit
                Assert.Empty(timeline);
                inner.Dispose();
                inner.Dispose(); // idempotent double dispose
            }

            // Still inside outer batch: zero notifications
            Assert.Empty(timeline);
            Assert.True(system.Tags.HasTag(dragonTag));
            Assert.Equal(120.0, system.Attributes.GetCurrentValue("MaxHP").Value);
            Assert.Equal(100.0, system.Attributes.GetCurrentValue("HP").Value);
            Assert.Equal(45.0, system.Attributes.GetCurrentValue("Attack").Value);
            Assert.Equal(30.0, system.Attributes.GetCurrentValue("Defense").Value);

            outer.Dispose();
            outer.Dispose(); // idempotent double dispose
        }

        // Net tag changes: Status (1->1 suppressed), Status.Buff (1->1 suppressed),
        // Status.Buff.DragonScale (0->1), Status.Buff.IronSkin (1->0) in sorted tag order.
        // Net attribute changes: Defense (30->30 suppressed),
        // MaxHP (150->120), HP (150->100), Attack (30->45) in declaration order.
        Assert.Equal(
            [
                "Tag:Status.Buff.DragonScale:0->1",
                "Tag:Status.Buff.IronSkin:1->0",
                "Attr:MaxHP:150->120",
                "Attr:HP:150->100",
                "Attr:Attack:30->45",
            ],
            timeline);

        Assert.Equal(2, tagEvents.Count);
        Assert.Equal(3, attrEvents.Count);
        Assert.All(attrEvents, evt => Assert.Equal(AttributeChangeReason.BatchCommitted, evt.Reason));
    }

    [Fact]
    public void BeginBatch_CancellingTagAndAttributeMutations_EmitsZeroNotifications()
    {
        var system = new AbilitySystem("hero.xiaoyao", new AbilitySystemDefinition(CreateCombatAttributes()));
        var source = new GrantSource("temp.preview", "Preview");

        var eventsCount = 0;
        system.Tags.TagChanged += _ => eventsCount++;
        system.Attributes.AttributeChanged += _ => eventsCount++;

        using (system.BeginBatch())
        {
            var tagGrant = system.Tags.Grant(GameplayTag.Parse("Status.Debuff.Stun"), source);
            Assert.True(system.Tags.Revoke(tagGrant.Handle).IsSuccess);

            var modGrant = system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 25.0, source);
            Assert.True(system.Attributes.RevokeModifier(modGrant.Handle).IsSuccess);

            Assert.True(system.Attributes.SetBaseValue("Defense", 99.0).IsSuccess);
            Assert.True(system.Attributes.SetBaseValue("Defense", 20.0).IsSuccess);
        }

        Assert.Equal(0, eventsCount);
    }

    [Fact]
    public void BeginBatch_ComposesCleanlyWithDirectSubmoduleBatches()
    {
        var system = new AbilitySystem("hero.xiaoyao", new AbilitySystemDefinition(CreateCombatAttributes()));
        var source = new GrantSource("buff.combo", "Buff");
        var log = new List<string>();

        system.Tags.TagChanged += evt => log.Add($"Tag:{evt.Tag.Value}:{evt.NewCount}");
        system.Attributes.AttributeChanged += evt => log.Add($"Attr:{evt.AttributeId}:{evt.NewCurrentValue}");

        // Outer submodule tag batch, inner AbilitySystem batch
        using (system.Tags.BeginBatch())
        {
            using (system.BeginBatch())
            {
                Assert.True(system.Tags.Grant(GameplayTag.Parse("Status.Focus"), source).IsSuccess);
                Assert.True(system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 5.0, source).IsSuccess);
            }

            // Inner AbilitySystem batch released Attributes, while Tags stays held by outer Tags.BeginBatch()
            Assert.Equal(["Attr:Attack:35"], log);
        }

        // Outer Tags.BeginBatch() now releases Tags
        Assert.Equal(["Attr:Attack:35", "Tag:Status:1", "Tag:Status.Focus:1"], log);

        // Reverse direction: outer AbilitySystem batch, inner submodule batches
        log.Clear();
        using (system.BeginBatch())
        {
            using (system.Tags.BeginBatch())
            using (system.Attributes.BeginBatch())
            {
                Assert.True(system.Tags.Grant(GameplayTag.Parse("Status.Haste"), source).IsSuccess);
                Assert.True(system.Attributes.AddModifier("Defense", AttributeModifierOp.Add, 8.0, source).IsSuccess);
            }

            Assert.Empty(log);
        }

        Assert.Equal(["Tag:Status:2", "Tag:Status.Haste:1", "Attr:Defense:28"], log);
    }

    [Fact]
    public void RevokeBySource_AtomicallyRevokesAllTagsAndModifiersForSource_UnderUnifiedBatch_PreservingOtherSources()
    {
        var system = new AbilitySystem("hero.xiaoyao", new AbilitySystemDefinition(CreateCombatAttributes()));

        var sword = new GrantSource("equip.sun_blade", "Equipment");
        var potion = new GrantSource("buff.elixir", "Buff");

        var fireAura = GameplayTag.Parse("Status.Buff.FireAura");
        var sharedBarrier = GameplayTag.Parse("Status.Buff.Barrier");

        var swordTag1 = system.Tags.Grant(fireAura, sword);
        var swordTag2 = system.Tags.Grant(sharedBarrier, sword);
        var swordTag3 = system.Tags.Grant(sharedBarrier, sword); // duplicate same-source handle
        var swordAtk = system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 20.0, sword);
        var swordMaxHp = system.Attributes.AddModifier("MaxHP", AttributeModifierOp.Add, 40.0, sword);

        var potionBarrier = system.Tags.Grant(sharedBarrier, potion);
        var potionAtk = system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 10.0, potion);
        Assert.True(system.Attributes.SetBaseValue("HP", 140.0).IsSuccess);

        var observedAtTagCallback = new List<(string Tag, double Attack, double Hp)>();
        var timeline = new List<string>();

        system.Tags.TagChanged += evt =>
        {
            observedAtTagCallback.Add((
                evt.Tag.Value,
                system.Attributes.GetCurrentValue("Attack").Value,
                system.Attributes.GetCurrentValue("HP").Value));
            timeline.Add($"Tag:{evt.Tag.Value}:{evt.OldCount}->{evt.NewCount}:{evt.TriggerSource}");
        };
        system.Attributes.AttributeChanged += evt =>
        {
            timeline.Add($"Attr:{evt.AttributeId}:{evt.OldCurrentValue}->{evt.NewCurrentValue}:{evt.TriggerSource}");
        };

        var result = system.RevokeBySource(sword);

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(GasFailureReason.None, result.FailureReason);
        Assert.True(result.ToResult().IsSuccess);
        Assert.Equal(sword, result.Source);
        Assert.Equal(3, result.RevokedTagCount);
        Assert.Equal(2, result.RevokedAttributeModifierCount);
        Assert.Equal(5, result.TotalRevokedCount);
        Assert.Equal(
            [swordTag1.Handle, swordTag2.Handle, swordTag3.Handle],
            result.RevokedTagGrants.Select(static g => g.Handle).ToArray());
        Assert.Equal(
            [swordAtk.Handle, swordMaxHp.Handle],
            result.RevokedAttributeModifiers.Select(static m => m.Handle).ToArray());
        Assert.Equal(
            [swordTag1.Handle, swordTag2.Handle, swordTag3.Handle, swordAtk.Handle, swordMaxHp.Handle],
            result.RevokedHandles);

        // During tag callbacks, attribute state was ALREADY updated atomically before batch flush
        Assert.NotEmpty(observedAtTagCallback);
        Assert.All(observedAtTagCallback, snap =>
        {
            Assert.Equal(40.0, snap.Attack);
            Assert.Equal(100.0, snap.Hp);
        });

        // Deterministic net-change order: tags sorted, then attributes in declaration order
        Assert.Equal(
            [
                "Tag:Status:4->1:Equipment:equip.sun_blade",
                "Tag:Status.Buff:4->1:Equipment:equip.sun_blade",
                "Tag:Status.Buff.Barrier:3->1:Equipment:equip.sun_blade",
                "Tag:Status.Buff.FireAura:1->0:Equipment:equip.sun_blade",
                "Attr:MaxHP:140->100:Equipment:equip.sun_blade",
                "Attr:HP:140->100:Equipment:equip.sun_blade",
                "Attr:Attack:60->40:Equipment:equip.sun_blade",
            ],
            timeline);

        // Potion grants remain completely intact
        Assert.False(system.Tags.HasTag(fireAura));
        Assert.True(system.Tags.HasTag(sharedBarrier));
        Assert.Equal(1, system.Tags.GetTagCount(sharedBarrier));
        Assert.Equal(1, system.Tags.ActiveGrantCount);
        Assert.Equal(1, system.Attributes.ActiveModifierCount);
        Assert.True(system.Tags.TryGetGrant(potionBarrier.Handle, out _));
        Assert.True(system.Attributes.TryGetModifier(potionAtk.Handle, out _));
        Assert.Equal(40.0, system.Attributes.GetCurrentValue("Attack").Value);
    }

    [Fact]
    public void Revoke_SingleHandle_RemovesOnlyTargetHandle_PreservesSiblingSameSourceGrants_AndReportsAlreadyRevokedOrInvalid()
    {
        var system = new AbilitySystem("hero.xiaoyao", new AbilitySystemDefinition(CreateCombatAttributes()));
        var source = new GrantSource("buff.stack", "Buff");
        var tag = GameplayTag.Parse("Status.Buff.Might");

        var tagH1 = system.Tags.Grant(tag, source);
        var tagH2 = system.Tags.Grant(tag, source);
        var modH1 = system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 10.0, source);
        var modH2 = system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 5.0, source);

        // Revoking one tag handle preserves sibling tag handle from same source
        Assert.True(system.Revoke(tagH1.Handle).IsSuccess);
        Assert.True(system.Tags.HasTag(tag));
        Assert.Equal(1, system.Tags.GetTagCount(tag));
        Assert.Equal(45.0, system.Attributes.GetCurrentValue("Attack").Value);

        // Re-revoking tag handle returns AlreadyRevoked
        var repeatTag = system.Revoke(tagH1.Handle);
        Assert.True(repeatTag.IsFailure);
        Assert.Equal(GasFailureReason.AlreadyRevoked, repeatTag.FailureReason);

        // Revoking one modifier handle preserves sibling modifier from same source
        Assert.True(system.Revoke(modH1.Handle).IsSuccess);
        Assert.Equal(35.0, system.Attributes.GetCurrentValue("Attack").Value);
        Assert.True(system.Attributes.TryGetModifier(modH2.Handle, out _));

        // Re-revoking modifier handle returns AlreadyRevoked
        var repeatMod = system.Revoke(modH1.Handle);
        Assert.True(repeatMod.IsFailure);
        Assert.Equal(GasFailureReason.AlreadyRevoked, repeatMod.FailureReason);

        // Invalid and unknown handles return InvalidHandle
        var invalidRes = system.Revoke(GrantHandle.Invalid);
        Assert.True(invalidRes.IsFailure);
        Assert.Equal(GasFailureReason.InvalidHandle, invalidRes.FailureReason);

        var unknownRes = system.Revoke(new GrantHandle(999));
        Assert.True(unknownRes.IsFailure);
        Assert.Equal(GasFailureReason.InvalidHandle, unknownRes.FailureReason);

        // Remaining sibling handles are still active and revocable
        Assert.True(system.Tags.TryGetGrant(tagH2.Handle, out _));
        Assert.True(system.Attributes.TryGetModifier(modH2.Handle, out _));
    }

    [Fact]
    public void RevokeBySource_HandlesInvalidSource_EmptySource_OuterBatchDeferral_AndClampPolicyFailureAtomicity()
    {
        var faultyPolicy = new ToggleableFaultyClampPolicy();
        var system = new AbilitySystem(
            "hero.xiaoyao",
            new AbilitySystemDefinition(CreateCombatAttributes(), clampPolicy: faultyPolicy));

        var notifications = 0;
        system.Tags.TagChanged += _ => notifications++;
        system.Attributes.AttributeChanged += _ => notifications++;

        // Invalid source returns InvalidSource failure with zero events
        var invalidResult = system.RevokeBySource(default);
        Assert.True(invalidResult.IsFailure);
        Assert.Equal(GasFailureReason.InvalidSource, invalidResult.FailureReason);
        Assert.Equal(0, invalidResult.TotalRevokedCount);
        Assert.True(invalidResult.ToResult().IsFailure);
        Assert.Equal(0, notifications);

        // Valid source with no active grants returns empty Success with zero events
        var missingSource = new GrantSource("equip.nonexistent", "Equipment");
        var emptyResult = system.RevokeBySource(missingSource);
        Assert.True(emptyResult.IsSuccess);
        Assert.Equal(missingSource, emptyResult.Source);
        Assert.Equal(0, emptyResult.TotalRevokedCount);
        Assert.Equal(0, notifications);

        // Rollback atomicity when clamp policy fails during RevokeBySource: neither Tags nor Attributes mutate
        var armor = new GrantSource("equip.cursed_armor", "Equipment");
        var curseTag = GameplayTag.Parse("Status.Curse.Bound");
        Assert.True(system.Tags.Grant(curseTag, armor).IsSuccess);
        Assert.True(system.Attributes.AddModifier("Defense", AttributeModifierOp.Add, 15.0, armor).IsSuccess);

        notifications = 0;
        faultyPolicy.ReturnNonFinite = true;
        Assert.Throws<InvalidOperationException>(() => system.RevokeBySource(armor));
        faultyPolicy.ReturnNonFinite = false;

        Assert.True(system.Tags.HasTag(curseTag));
        Assert.Equal(1, system.Tags.ActiveGrantCount);
        Assert.Equal(1, system.Attributes.ActiveModifierCount);
        Assert.Equal(35.0, system.Attributes.GetCurrentValue("Defense").Value);
        Assert.Equal(0, notifications);

        // Outer BeginBatch defers RevokeBySource notifications until outer scope exits
        using (system.BeginBatch())
        {
            var revoked = system.RevokeBySource(armor);
            Assert.True(revoked.IsSuccess);
            Assert.Equal(2, revoked.TotalRevokedCount);
            Assert.Equal(0, notifications);
        }

        Assert.True(notifications > 0);
        Assert.False(system.Tags.HasTag(curseTag));
        Assert.Equal(20.0, system.Attributes.GetCurrentValue("Defense").Value);
    }

    private sealed class ToggleableFaultyClampPolicy : IAttributeClampPolicy
    {
        public bool ReturnNonFinite { get; set; }

        public double Clamp(in AttributeClampContext context)
            => ReturnNonFinite ? double.NaN : context.ClampedValue;
    }
}