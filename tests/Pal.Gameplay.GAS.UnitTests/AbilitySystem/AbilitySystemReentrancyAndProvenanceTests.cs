using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class AbilitySystemReentrancyAndProvenanceTests
{
    private static AttributeSetDefinition CreateCombatAttributes() => new(
    [
        new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
        new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
        new AttributeDefinition("Attack", defaultBaseValue: 30.0, minValue: 0.0),
        new AttributeDefinition("Defense", defaultBaseValue: 20.0, minValue: 0.0),
    ]);

    [Fact]
    public void CrossSubmoduleCallbacks_DrainInDeterministicFifoOrder_PreservingSiblingCausality()
    {
        var system = new AbilitySystem("hero.xiaoyao", new AbilitySystemDefinition(CreateCombatAttributes()));
        var enraged = GameplayTag.Parse("Status.Enraged");
        var powerSurge = GameplayTag.Parse("State.PowerSurge");
        var src = new GrantSource("skill.berserk", "Skill");

        var log = new List<string>();

        // Tag listener 1 triggers an Attribute mutation when Status.Enraged is added
        system.Tags.TagChanged += evt =>
        {
            log.Add($"T1:{evt.Tag.Value}:{evt.OldCount}->{evt.NewCount}");
            if (evt.Tag == enraged && evt.WasAdded)
            {
                Assert.True(system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 25.0, src).IsSuccess);
            }
        };

        // Tag listener 2 MUST observe Status.Enraged BEFORE Attack AttributeChanged fires
        system.Tags.TagChanged += evt =>
        {
            log.Add($"T2:{evt.Tag.Value}:{evt.OldCount}->{evt.NewCount}");
        };

        // Attribute listener triggers another Tag grant when Attack reaches >= 50
        system.Attributes.AttributeChanged += evt =>
        {
            log.Add($"A1:{evt.AttributeId}:{evt.OldCurrentValue}->{evt.NewCurrentValue}");
            if (evt.AttributeId == "Attack" && evt.NewCurrentValue >= 50.0 && !system.Tags.HasTagExact(powerSurge))
            {
                Assert.True(system.Tags.Grant(powerSurge, src).IsSuccess);
            }
        };

        // Attribute listener 2 MUST observe Attack BEFORE State.PowerSurge TagChanged fires
        system.Attributes.AttributeChanged += evt =>
        {
            log.Add($"A2:{evt.AttributeId}:{evt.OldCurrentValue}->{evt.NewCurrentValue}");
        };

        Assert.True(system.Tags.Grant(enraged, src).IsSuccess);

        Assert.Equal(
            [
                // Round 1: Status & Status.Enraged to both T1 and T2
                "T1:Status:0->1",
                "T2:Status:0->1",
                "T1:Status.Enraged:0->1",
                "T2:Status.Enraged:0->1",
                // Round 2: Attack change enqueued by T1, delivered to A1 then A2
                "A1:Attack:30->55",
                "A2:Attack:30->55",
                // Round 3: State & State.PowerSurge enqueued by A1, delivered to T1 then T2
                "T1:State:0->1",
                "T2:State:0->1",
                "T1:State.PowerSurge:0->1",
                "T2:State.PowerSurge:0->1",
            ],
            log);
    }

    [Fact]
    public void ReentrantBeginBatch_InsideCallback_EnqueuesNetEventsInFifoOrder()
    {
        var system = new AbilitySystem("hero.xiaoyao", new AbilitySystemDefinition(CreateCombatAttributes()));
        var triggerTag = GameplayTag.Parse("Trigger.Equip");
        var followTag = GameplayTag.Parse("Buff.Shielded");
        var src = new GrantSource("reaction.auto_shield", "Reaction");

        var log = new List<string>();

        system.Tags.TagChanged += evt =>
        {
            log.Add($"T1:{evt.Tag.Value}:{evt.NewCount}");
            if (evt.Tag == triggerTag && evt.WasAdded)
            {
                using (system.BeginBatch())
                {
                    Assert.True(system.Tags.Grant(followTag, src).IsSuccess);
                    Assert.True(system.Attributes.AddModifier("Defense", AttributeModifierOp.Add, 12.0, src).IsSuccess);
                }
            }
        };

        system.Tags.TagChanged += evt => log.Add($"T2:{evt.Tag.Value}:{evt.NewCount}");
        system.Attributes.AttributeChanged += evt => log.Add($"A1:{evt.AttributeId}:{evt.NewCurrentValue}");

        Assert.True(system.Tags.Grant(triggerTag, src).IsSuccess);

        Assert.Equal(
            [
                "T1:Trigger:1",
                "T2:Trigger:1",
                "T1:Trigger.Equip:1",
                "T2:Trigger.Equip:1",
                "T1:Buff:1",
                "T2:Buff:1",
                "T1:Buff.Shielded:1",
                "T2:Buff.Shielded:1",
                "A1:Defense:32",
            ],
            log);
    }

    [Fact]
    public void MutualTagAndAttributeCycle_EnforcesDefault64Rounds_ReportsBothTargets_AndRecoversCleanly()
    {
        var system = new AbilitySystem("hero.xiaoyao", new AbilitySystemDefinition(CreateCombatAttributes()));
        var pingTag = GameplayTag.Parse("Cycle.Ping");
        var src = new GrantSource("cycle.loop", "Loop");

        var tagDeliveries = 0;
        var attrDeliveries = 0;
        var cycleEnabled = true;

        system.Tags.TagChanged += evt =>
        {
            if (evt.Tag != pingTag)
            {
                return;
            }

            tagDeliveries++;
            if (cycleEnabled)
            {
                var current = system.Attributes.GetBaseValue("Attack").Value;
                Assert.True(system.Attributes.SetBaseValue("Attack", current + 1.0, src).IsSuccess);
            }
        };

        system.Attributes.AttributeChanged += evt =>
        {
            if (evt.AttributeId != "Attack")
            {
                return;
            }

            attrDeliveries++;
            if (!cycleEnabled)
            {
                return;
            }

            if (system.Tags.HasTagExact(pingTag))
            {
                Assert.True(system.Tags.RevokeBySource(src).IsSuccess);
            }
            else
            {
                Assert.True(system.Tags.Grant(pingTag, src).IsSuccess);
            }
        };

        var ex = Assert.Throws<GasReentrancyLimitExceededException>(() => system.Tags.Grant(pingTag, src));

        Assert.Equal(GasReentrancyLimitExceededException.DefaultMaxRounds, ex.MaxRounds);
        Assert.Contains(ex.InvolvedTargets, t => string.Equals(t, "Cycle.Ping", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(ex.InvolvedTargets, t => string.Equals(t, "Attack", StringComparison.OrdinalIgnoreCase));
        // 64 alternating rounds: 32 tag rounds + 32 attribute rounds
        Assert.Equal(32, tagDeliveries);
        Assert.Equal(32, attrDeliveries);

        // Queue was cleared and instance remains deterministic, readable, and reusable
        cycleEnabled = false;
        var attackAfterAbort = system.Attributes.GetBaseValue("Attack").Value;
        Assert.Equal(62.0, attackAfterAbort); // 30 initial + 32 increments

        var postAbortEvents = new List<string>();
        system.Attributes.AttributeChanged += evt => postAbortEvents.Add($"{evt.AttributeId}:{evt.NewCurrentValue}");
        system.Tags.TagChanged += evt => postAbortEvents.Add($"{evt.Tag.Value}:{evt.NewCount}");

        Assert.True(system.Attributes.SetBaseValue("Defense", 25.0).IsSuccess);
        Assert.Equal(["Defense:25"], postAbortEvents);
    }

    [Fact]
    public void CustomMaxReentrancyRounds_FromDefinitionOrConstructorOverride_IsEnforced()
    {
        var defWithLimit6 = new AbilitySystemDefinition(CreateCombatAttributes(), maxReentrancyRounds: 6);
        var fromDef = new AbilitySystem("hero.def", defWithLimit6);
        var fromOverride = new AbilitySystem("hero.override", defWithLimit6, maxReentrancyRounds: 4);

        AssertCycleLimit(fromDef, expectedRounds: 6);
        AssertCycleLimit(fromOverride, expectedRounds: 4);

        static void AssertCycleLimit(AbilitySystem system, int expectedRounds)
        {
            var tag = GameplayTag.Parse("Cycle.Tick");
            var src = new GrantSource("cycle.custom");
            var deliveries = 0;

            system.Tags.TagChanged += evt =>
            {
                if (evt.Tag != tag)
                {
                    return;
                }

                deliveries++;
                var next = system.Attributes.GetBaseValue("Attack").Value + 1.0;
                system.Attributes.SetBaseValue("Attack", next, src);
            };

            system.Attributes.AttributeChanged += evt =>
            {
                if (evt.AttributeId != "Attack")
                {
                    return;
                }

                deliveries++;
                if (system.Tags.HasTagExact(tag))
                {
                    system.Tags.RevokeBySource(src);
                }
                else
                {
                    system.Tags.Grant(tag, src);
                }
            };

            var ex = Assert.Throws<GasReentrancyLimitExceededException>(() => system.Tags.Grant(tag, src));
            Assert.Equal(expectedRounds, ex.MaxRounds);
            Assert.Equal(expectedRounds, deliveries);
        }
    }

    [Fact]
    public void CrossSubmoduleProvenanceQueries_ReturnAccurateActiveGrantsByHandleSourceAndCategory()
    {
        var system = new AbilitySystem("hero.xiaoyao", new AbilitySystemDefinition(CreateCombatAttributes()));

        var sword = new GrantSource("equip.sun_blade", "Equipment");
        var armor = new GrantSource("equip.dragon_mail", "Equipment");
        var buff = new GrantSource("buff.war_cry", "Buff");
        var uncategorized = new GrantSource("quest.blessing");

        var h1 = system.Tags.Grant(GameplayTag.Parse("Equip.Weapon.Sword"), sword);
        var h2 = system.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 20.0, sword);
        var h3 = system.Tags.Grant(GameplayTag.Parse("Equip.Armor.Heavy"), armor);
        var h4 = system.Attributes.AddModifier("Defense", AttributeModifierOp.Add, 15.0, armor);
        var h5 = system.Tags.Grant(GameplayTag.Parse("Status.Buff.WarCry"), buff);
        var h6 = system.Attributes.AddModifier("Attack", AttributeModifierOp.Multiply, 0.25, buff);
        var h7 = system.Tags.Grant(GameplayTag.Parse("Quest.Blessed"), uncategorized);

        Assert.Equal(7, system.ActiveGrantCount);

        // Lookup by handle across both submodules
        Assert.True(system.TryGetGrant(h1.Handle, out var rec1));
        Assert.Equal(AbilitySystemGrantKind.Tag, rec1.Kind);
        Assert.Equal(h1.Handle, rec1.Handle);
        Assert.Equal(sword, rec1.Source);
        Assert.True(rec1.TagGrant.HasValue);
        Assert.Equal(GameplayTag.Parse("Equip.Weapon.Sword"), rec1.TagGrant.Value.Tag);
        Assert.False(rec1.AttributeModifier.HasValue);

        Assert.True(system.TryGetGrant(h2.Handle, out var rec2));
        Assert.Equal(AbilitySystemGrantKind.AttributeModifier, rec2.Kind);
        Assert.Equal(h2.Handle, rec2.Handle);
        Assert.Equal(sword, rec2.Source);
        Assert.False(rec2.TagGrant.HasValue);
        Assert.True(rec2.AttributeModifier.HasValue);
        Assert.Equal("Attack", rec2.AttributeModifier.Value.Modifier.AttributeId);
        Assert.Equal(20.0, rec2.AttributeModifier.Value.Modifier.Magnitude);

        Assert.False(system.TryGetGrant(GrantHandle.Invalid, out _));
        Assert.False(system.TryGetGrant(new GrantHandle(999), out _));

        // All active grants
        var all = system.GetActiveGrants();
        Assert.False(all.IsEmpty);
        Assert.Equal(7, all.TotalCount);
        Assert.Equal([h1.Handle, h3.Handle, h5.Handle, h7.Handle], all.TagGrants.Select(static g => g.Handle).ToArray());
        Assert.Equal([h2.Handle, h4.Handle, h6.Handle], all.AttributeModifiers.Select(static m => m.Handle).ToArray());

        // By GrantSource
        var swordGrants = system.GetGrantsBySource(sword);
        Assert.Equal(2, swordGrants.TotalCount);
        Assert.Equal([h1.Handle], swordGrants.TagGrants.Select(static g => g.Handle).ToArray());
        Assert.Equal([h2.Handle], swordGrants.AttributeModifiers.Select(static m => m.Handle).ToArray());

        Assert.True(system.GetGrantsBySource(default).IsEmpty);
        Assert.True(system.GetGrantsBySource(new GrantSource("missing")).IsEmpty);

        // By Category (supports GAS 2/3 save-exclude for Equipment)
        var equipmentGrants = system.GetGrantsByCategory("Equipment");
        Assert.Equal(4, equipmentGrants.TotalCount);
        Assert.Equal([h1.Handle, h3.Handle], equipmentGrants.TagGrants.Select(static g => g.Handle).ToArray());
        Assert.Equal([h2.Handle, h4.Handle], equipmentGrants.AttributeModifiers.Select(static m => m.Handle).ToArray());

        var buffGrants = system.GetGrantsByCategory("Buff");
        Assert.Equal(2, buffGrants.TotalCount);
        Assert.Equal([h5.Handle], buffGrants.TagGrants.Select(static g => g.Handle).ToArray());
        Assert.Equal([h6.Handle], buffGrants.AttributeModifiers.Select(static m => m.Handle).ToArray());

        // Exact ordinal match and null/whitespace handling
        Assert.True(system.GetGrantsByCategory("equipment").IsEmpty);
        Assert.True(system.GetGrantsByCategory("").IsEmpty);
        Assert.True(system.GetGrantsByCategory("   ").IsEmpty);
        Assert.True(system.GetGrantsByCategory(null!).IsEmpty);

        // Revoking removes from provenance queries immediately
        Assert.True(system.RevokeBySource(sword).IsSuccess);
        Assert.Equal(5, system.ActiveGrantCount);
        Assert.False(system.TryGetGrant(h1.Handle, out _));
        Assert.False(system.TryGetGrant(h2.Handle, out _));
        Assert.True(system.GetGrantsBySource(sword).IsEmpty);
        Assert.Equal(2, system.GetGrantsByCategory("Equipment").TotalCount);
    }
}