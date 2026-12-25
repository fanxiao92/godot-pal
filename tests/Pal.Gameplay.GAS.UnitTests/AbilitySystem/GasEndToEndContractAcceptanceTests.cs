using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

/// <summary>
/// End-to-end public contract acceptance suite for Spec #805 (GAS 1/3) and Ticket #811.
/// Exercises only public types and observable behaviors across AbilitySystem, GameplayTagSet,
/// GameplayTagQuery, GameplayTagCatalog, AttributeSet, and static validators.
/// </summary>
public sealed class GasEndToEndContractAcceptanceTests
{
    private static AttributeSetDefinition CreateRpgCharacterSchema() => new(
    [
        new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
        new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP", clampBaseValue: true),
        new AttributeDefinition("MaxMP", defaultBaseValue: 50.0, minValue: 0.0),
        new AttributeDefinition("MP", defaultBaseValue: 50.0, minValue: 0.0, maxAttributeId: "MaxMP", clampBaseValue: true),
        new AttributeDefinition("Attack", defaultBaseValue: 20.0, minValue: 0.0),
        new AttributeDefinition("Speed", defaultBaseValue: 10.0, minValue: 0.0),
    ]);

    private static GameplayTagCatalog CreateRpgTagCatalog() => new(
    [
        "Input.Block.Exploration",
        "Status.Debuff.Poison",
        "Status.Debuff.Freeze",
        "Status.Buff.Haste",
        "Status.Buff.IronWill",
        "Equip.Weapon.Sword",
        "Equip.Armor.Silk",
    ]);

    [Fact]
    public void EndToEnd_SharedDefinitionCombatEquipmentSwap_ProvenanceExport_AndDeterministicReplay()
    {
        var sharedSchema = CreateRpgCharacterSchema();
        var sharedCatalog = CreateRpgTagCatalog();
        var sharedPolicy = new WholeNumberAttackClampPolicy();
        var sharedDef = new AbilitySystemDefinition(sharedSchema, sharedPolicy);

        var runA = ExecuteStandardRpgScenario("hero.xiaoyao", sharedDef, sharedCatalog);
        var runB = ExecuteStandardRpgScenario("hero.xiaoyao", sharedDef, sharedCatalog);

        // Two isolated instances replaying identical inputs yield 100% identical outputs
        Assert.Equal(runA.Timeline, runB.Timeline);
        Assert.Equal(runA.FinalValues, runB.FinalValues);
        Assert.Equal(runA.ExportedNonEquipmentHandles, runB.ExportedNonEquipmentHandles);

        // Expected RPG calculations (Attack floored by host IAttributeClampPolicy without modifying GAS)
        Assert.Equal(120.0, runA.FinalValues["MaxHP"]);
        Assert.Equal(120.0, runA.FinalValues["HP"]); // Clamped down from 140 when armor swapped
        Assert.Equal(57.0, runA.FinalValues["Attack"]); // (Base 25 + Add 10) * (1 + 0.5 + 0.15) = 57.75 -> floored to 57
        Assert.Equal(0.0, runA.FinalValues["Speed"]); // Frozen Override(0) wins over Add/Multiply

        // Shared definitions remain completely untouched
        Assert.Equal(100.0, sharedSchema.GetDefinition("MaxHP").DefaultBaseValue);
        Assert.Equal(20.0, sharedSchema.GetDefinition("Attack").DefaultBaseValue);
        Assert.Equal(7, sharedCatalog.Count);

        static ScenarioOutcome ExecuteStandardRpgScenario(
            string ownerId,
            AbilitySystemDefinition definition,
            GameplayTagCatalog catalog)
        {
            var hero = new AbilitySystem(ownerId, definition);
            var bystander = new AbilitySystem("hero.bystander", definition);

            var timeline = new List<string>();
            hero.Tags.TagChanged += evt => timeline.Add($"T:{evt.Tag.Value}:{evt.OldCount}->{evt.NewCount}");
            hero.Attributes.AttributeChanged += evt => timeline.Add($"A:{evt.AttributeId}:{evt.OldBaseValue}/{evt.OldCurrentValue}->{evt.NewBaseValue}/{evt.NewCurrentValue}");

            var oldArmor = new GrantSource("equip.heavy_plate", "Equipment");
            var newArmor = new GrantSource("equip.silk_robe", "Equipment");
            var weapon = new GrantSource("equip.jade_sword", "Equipment");
            var hasteBuff = new GrantSource("buff.haste", "Buff");
            var moraleBuff = new GrantSource("buff.morale", "Buff");
            var freezeDebuff = new GrantSource("debuff.ice_prison", "Debuff");

            // Initial equip + full HP
            using (hero.BeginBatch())
            {
                Assert.True(hero.Attributes.AddModifier("MaxHP", AttributeModifierOp.Add, 40.0, oldArmor).IsSuccess);
                Assert.True(hero.Attributes.SetBaseValue("HP", 140.0).IsSuccess);
                Assert.True(hero.Tags.Grant(GameplayTag.Parse("Equip.Weapon.Sword"), weapon).IsSuccess);
                Assert.True(hero.Attributes.AddModifier("Attack", AttributeModifierOp.Add, 10.0, weapon).IsSuccess);
            }

            // Stack additive percentage buffs and level up base Attack while buffed
            Assert.True(hero.Tags.Grant(GameplayTag.Parse("Status.Buff.Haste"), hasteBuff).IsSuccess);
            Assert.True(hero.Attributes.AddModifier("Attack", AttributeModifierOp.Multiply, 0.50, hasteBuff).IsSuccess);
            Assert.True(hero.Attributes.AddModifier("Speed", AttributeModifierOp.Add, 5.0, hasteBuff).IsSuccess);
            Assert.True(hero.Attributes.AddModifier("Attack", AttributeModifierOp.Multiply, 0.15, moraleBuff).IsSuccess);
            Assert.True(hero.Attributes.SetBaseValue("Attack", 25.0).IsSuccess);

            // Freeze overrides Speed to 0 regardless of Add(+5)
            Assert.True(hero.Tags.Grant(GameplayTag.Parse("Status.Debuff.Freeze"), freezeDebuff).IsSuccess);
            Assert.True(hero.Attributes.AddModifier("Speed", AttributeModifierOp.Override, 0.0, freezeDebuff, priority: 10).IsSuccess);

            // Atomic armor swap in one batch: equip newArmor before revoking oldArmor so MaxHP transitions 140 -> 160 -> 120
            // and HP (with ClampBaseValue=true) settles cleanly at 120 with a single net notification per attribute.
            using (hero.BeginBatch())
            {
                Assert.True(hero.Tags.Grant(GameplayTag.Parse("Equip.Armor.Silk"), newArmor).IsSuccess);
                Assert.True(hero.Attributes.AddModifier("MaxHP", AttributeModifierOp.Add, 20.0, newArmor).IsSuccess);

                var revokeOld = hero.RevokeBySource(oldArmor);
                Assert.True(revokeOld.IsSuccess);
                Assert.Equal(1, revokeOld.RevokedAttributeModifierCount);
            }

            // Query with immutable GameplayTagQuery validated against catalog
            var canActQuery = GameplayTagQuery.And(
                GameplayTagQuery.AnyTags([GameplayTag.Parse("Status.Buff")]),
                GameplayTagQuery.NoTags([GameplayTag.Parse("Status.Debuff.Freeze")]));
            var catalogReport = catalog.ValidateQuery(canActQuery);
            Assert.Equal(GasValidationStatus.Valid, catalogReport.Status);
            Assert.False(hero.Tags.Matches(canActQuery)); // blocked by Freeze

            // Provenance export excluding externally-rebuilt Equipment category (GAS 2/3 contract)
            var allGrants = hero.GetActiveGrants();
            var equipGrants = hero.GetGrantsByCategory("Equipment");
            var exportedNonEquip = allGrants.TagGrants
                .Where(static g => !string.Equals(g.Source.Category, "Equipment", StringComparison.Ordinal))
                .Select(static g => g.Handle)
                .Concat(allGrants.AttributeModifiers
                    .Where(static m => !string.Equals(m.Source.Category, "Equipment", StringComparison.Ordinal))
                    .Select(static m => m.Handle))
                .OrderBy(static h => h)
                .ToArray();

            Assert.Equal(allGrants.TotalCount - equipGrants.TotalCount, exportedNonEquip.Length);

            // Bystander sharing same definition was never mutated
            Assert.Equal(0, bystander.ActiveGrantCount);
            Assert.Equal(100.0, bystander.Attributes.GetCurrentValue("MaxHP").Value);
            Assert.Equal(20.0, bystander.Attributes.GetCurrentValue("Attack").Value);

            var finalValues = new Dictionary<string, double>(StringComparer.Ordinal)
            {
                ["MaxHP"] = hero.Attributes.GetCurrentValue("MaxHP").Value,
                ["HP"] = hero.Attributes.GetCurrentValue("HP").Value,
                ["Attack"] = hero.Attributes.GetCurrentValue("Attack").Value,
                ["Speed"] = hero.Attributes.GetCurrentValue("Speed").Value,
            };

            return new ScenarioOutcome(timeline, finalValues, exportedNonEquip);
        }
    }

    [Fact]
    public void StandaloneSubmodules_RunFullWorkflowsWithoutAbilitySystem()
    {
        // 1. Standalone GameplayTagSet: seamless cutscene -> battle -> post-cutscene input block handoff (#774)
        var tagSet = new GameplayTagSet();
        var blockExploration = GameplayTag.Parse("Input.Block.Exploration");
        var blockAny = GameplayTag.Parse("Input.Block");
        var preStory = new GrantSource("story.pre_battle", "Story");
        var battle = new GrantSource("battle.encounter_01", "Battle");
        var postStory = new GrantSource("story.post_battle", "Story");

        Assert.True(tagSet.Grant(blockExploration, preStory).IsSuccess);
        Assert.True(tagSet.HasTag(blockAny));

        // Hand off preStory -> battle without dropping the lock
        Assert.True(tagSet.Grant(blockExploration, battle).IsSuccess);
        Assert.True(tagSet.RevokeBySource(preStory).IsSuccess);
        Assert.True(tagSet.HasTagExact(blockExploration));
        Assert.Equal(1, tagSet.GetTagCount(blockExploration));

        // Hand off battle -> postStory without dropping the lock
        Assert.True(tagSet.Grant(blockExploration, postStory).IsSuccess);
        Assert.True(tagSet.RevokeBySource(battle).IsSuccess);
        Assert.True(tagSet.HasTag(blockAny));

        // Release final holder
        Assert.True(tagSet.RevokeBySource(postStory).IsSuccess);
        Assert.False(tagSet.HasTag(blockAny));

        // 2. Standalone AttributeSet: modifiers, BaseValue progression, dynamic clamping, and zero-noise batching
        var attributes = new AttributeSet(CreateRpgCharacterSchema());
        var buff = new GrantSource("buff.rage", "Buff");
        var addGrant = attributes.AddModifier("Attack", AttributeModifierOp.Add, 10.0, buff);
        var mulGrant = attributes.AddModifier("Attack", AttributeModifierOp.Multiply, 0.5, buff);

        // (20 + 10) * 1.5 = 45
        Assert.Equal(45.0, attributes.GetCurrentValue("Attack").Value);

        // Level up BaseValue while buffed: (30 + 10) * 1.5 = 60
        Assert.True(attributes.SetBaseValue("Attack", 30.0).IsSuccess);
        Assert.Equal(60.0, attributes.GetCurrentValue("Attack").Value);

        // Remove modifiers -> settles on updated BaseValue 30
        Assert.True(attributes.RevokeModifier(addGrant.Handle).IsSuccess);
        Assert.True(attributes.RevokeModifier(mulGrant.Handle).IsSuccess);
        Assert.Equal(30.0, attributes.GetCurrentValue("Attack").Value);
    }

    [Fact]
    public void StaticValidators_AndRuntimeRejections_ReportStructuredDiagnosticsWithoutCorruptingState()
    {
        // Unverified tag validation when no catalog is supplied
        var query = GameplayTagQuery.AllTags([GameplayTag.Parse("Status.Debuff.Poison")]);
        var unverifiedReport = GameplayTagCatalog.ValidateQuery(query, catalog: null);
        Assert.Equal(GasValidationStatus.Unverified, unverifiedReport.Status);
        Assert.False(unverifiedReport.IsValid);
        Assert.True(unverifiedReport.IsUnverified);
        Assert.False(unverifiedReport.HasErrors);

        // Attribute schema validator catches duplicate IDs, inverted bounds, missing targets, and cycles
        var brokenReport = AttributeSetValidator.Validate(
        [
            new AttributeDefinitionDescriptor("A", 10.0, MinValue: 20.0, MaxValue: 5.0, MaxAttributeId: "B"),
            new AttributeDefinitionDescriptor("B", 10.0, MaxAttributeId: "A"),
            new AttributeDefinitionDescriptor("a", double.NaN),
            new AttributeDefinitionDescriptor("C", 10.0, MaxAttributeId: "Missing"),
        ]);
        Assert.Equal(GasValidationStatus.Invalid, brokenReport.Status);
        Assert.True(brokenReport.HasErrors);
        Assert.Contains(brokenReport.Diagnostics, d => d.Code == AttributeValidationCodes.DuplicateAttributeId);
        Assert.Contains(brokenReport.Diagnostics, d => d.Code == AttributeValidationCodes.NonFiniteValue);
        Assert.Contains(brokenReport.Diagnostics, d => d.Code == AttributeValidationCodes.InvalidBounds);
        Assert.Contains(brokenReport.Diagnostics, d => d.Code == AttributeValidationCodes.MissingMaxAttribute);
        Assert.Contains(brokenReport.Diagnostics, d => d.Code == AttributeValidationCodes.DependencyCycle);

        // Runtime rejections preserve existing state
        var system = new AbilitySystem("hero.xiaoyao", new AbilitySystemDefinition(CreateRpgCharacterSchema()));
        var validSource = new GrantSource("buff.valid", "Buff");
        var tagGrant = system.Tags.Grant(GameplayTag.Parse("Status.Buff.IronWill"), validSource);
        Assert.True(tagGrant.IsSuccess);

        Assert.Equal(GasFailureReason.UnknownAttribute, system.Attributes.GetCurrentValue("Luck").FailureReason);
        Assert.Equal(GasFailureReason.UnknownAttribute, system.Attributes.SetBaseValue("Luck", 5.0).FailureReason);
        Assert.Equal(GasFailureReason.InvalidValue, system.Attributes.SetBaseValue("Attack", double.PositiveInfinity).FailureReason);
        Assert.Equal(GasFailureReason.InvalidSource, system.Tags.Grant(GameplayTag.Parse("Status.Buff.Haste"), default).FailureReason);
        Assert.Equal(GasFailureReason.InvalidSource, system.RevokeBySource(default).FailureReason);
        Assert.Equal(GasFailureReason.InvalidHandle, system.Revoke(GrantHandle.Invalid).FailureReason);

        Assert.True(system.Revoke(tagGrant.Handle).IsSuccess);
        Assert.Equal(GasFailureReason.AlreadyRevoked, system.Revoke(tagGrant.Handle).FailureReason);

        // Original attributes remain intact
        Assert.Equal(20.0, system.Attributes.GetCurrentValue("Attack").Value);
        Assert.Equal(0, system.ActiveGrantCount);
    }

    private sealed class WholeNumberAttackClampPolicy : IAttributeClampPolicy
    {
        public double Clamp(in AttributeClampContext context)
        {
            if (string.Equals(context.Definition.AttributeId, "Attack", StringComparison.OrdinalIgnoreCase))
            {
                return Math.Floor(context.ClampedValue);
            }

            return context.ClampedValue;
        }
    }

    private sealed record ScenarioOutcome(
        List<string> Timeline,
        Dictionary<string, double> FinalValues,
        GrantHandle[] ExportedNonEquipmentHandles);
}