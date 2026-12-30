#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using GdUnit4;
using Godot;
using Pal.Gameplay.GAS;
using Pal.Gameplay.GAS.Godot;
using static GdUnit4.Assertions;

namespace Pal.Gameplay.GAS.GodotTests;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
public sealed class GasResourceMappingTests
{
    [TestCase]
    public void TagCatalogResource_ToSpec_MapsDeclaredTagsReadOnly()
    {
        var resource = new GasTagCatalogResource
        {
            Tags = new global::Godot.Collections.Array<string>
            {
                "State.Stunned",
                "State.Immune.Poison",
                "Cooldown.Skill.Fireball",
            },
        };

        GameplayTagCatalog catalog = resource.ToSpec();

        AssertThat(catalog.Count).IsEqual(3);
        AssertThat(catalog.Contains("State.Stunned")).IsTrue();
        AssertThat(catalog.Contains("State.Immune.Poison")).IsTrue();
        AssertThat(catalog.Contains("Cooldown.Skill.Fireball")).IsTrue();
        AssertThat(catalog.IsKnownOrAncestor(GameplayTag.Parse("State.Immune"))).IsTrue();

        // Source resource must remain untouched
        AssertThat(resource.Tags.Count).IsEqual(3);
        AssertThat(resource.Tags[0]).IsEqual("State.Stunned");
    }

    [TestCase]
    public void AttributeSetResource_ToSpec_RespectsExplicitMinMaxTogglesIncludingZeroBound()
    {
        var maxHp = new GasAttributeResource
        {
            AttributeId = "MaxHP",
            DefaultBaseValue = 200.0,
            HasMinValue = true,
            MinValue = 1.0,
            HasMaxValue = true,
            MaxValue = 9999.0,
            ClampBaseValue = true,
        };

        var hp = new GasAttributeResource
        {
            AttributeId = "HP",
            DefaultBaseValue = 150.0,
            HasMinValue = true,
            MinValue = 0.0,
            HasMaxValue = false,
            MaxValue = 50.0, // Ignored because HasMaxValue is false
            MaxAttributeId = "MaxHP",
            ClampBaseValue = true,
        };

        var atk = new GasAttributeResource
        {
            AttributeId = "ATK",
            DefaultBaseValue = 25.0,
            HasMinValue = false,
            MinValue = -999.0, // Ignored because HasMinValue is false
            HasMaxValue = false,
            MaxValue = 0.0, // Ignored because HasMaxValue is false
            ClampBaseValue = false,
        };

        var attributeSet = new GasAttributeSetResource
        {
            Attributes = new global::Godot.Collections.Array<GasAttributeResource> { maxHp, hp, atk },
        };

        AttributeSetDefinition spec = attributeSet.ToSpec();

        AssertThat(spec.Count).IsEqual(3);

        AttributeDefinition hpDef = spec.GetDefinition("HP");
        AssertThat(hpDef.DefaultBaseValue).IsEqual(150.0);
        AssertThat(hpDef.MinValue.HasValue).IsTrue();
        AssertThat(hpDef.MinValue!.Value).IsEqual(0.0);
        AssertThat(hpDef.MaxValue.HasValue).IsFalse();
        AssertThat(hpDef.MaxAttributeId).IsEqual("MaxHP");
        AssertThat(hpDef.ClampBaseValue).IsTrue();

        AttributeDefinition atkDef = spec.GetDefinition("ATK");
        AssertThat(atkDef.DefaultBaseValue).IsEqual(25.0);
        AssertThat(atkDef.MinValue.HasValue).IsFalse();
        AssertThat(atkDef.MaxValue.HasValue).IsFalse();
        AssertThat(atkDef.MaxAttributeId).IsNull();
        AssertThat(atkDef.ClampBaseValue).IsFalse();

        // Source resources remain unmutated
        AssertThat(hp.MaxValue).IsEqual(50.0);
        AssertThat(hp.HasMaxValue).IsFalse();
        AssertThat(atk.MinValue).IsEqual(-999.0);
    }

    [TestCase]
    public void TagQueryResource_ToSpec_MapsAllLeafModesAndCombinatorsAndAllowsSharedDagNodes()
    {
        var sharedLeaf = new GasTagQueryResource
        {
            Kind = GameplayTagQueryKind.AllTags,
            MatchMode = GameplayTagMatchMode.Hierarchical,
            Tags = new global::Godot.Collections.Array<string> { "State.Combat" },
        };

        var exactAny = new GasTagQueryResource
        {
            Kind = GameplayTagQueryKind.AnyTags,
            MatchMode = GameplayTagMatchMode.Exact,
            Tags = new global::Godot.Collections.Array<string> { "State.Buff.Haste", "State.Buff.Focus" },
        };

        var noStun = new GasTagQueryResource
        {
            Kind = GameplayTagQueryKind.NoTags,
            MatchMode = GameplayTagMatchMode.Hierarchical,
            Tags = new global::Godot.Collections.Array<string> { "State.Control.Stunned" },
        };

        var notSilenced = new GasTagQueryResource
        {
            Kind = GameplayTagQueryKind.Not,
            Children = new global::Godot.Collections.Array<GasTagQueryResource>
            {
                new GasTagQueryResource
                {
                    Kind = GameplayTagQueryKind.AllTags,
                    MatchMode = GameplayTagMatchMode.Exact,
                    Tags = new global::Godot.Collections.Array<string> { "State.Control.Silenced" },
                },
            },
        };

        var orNode = new GasTagQueryResource
        {
            Kind = GameplayTagQueryKind.Or,
            Children = new global::Godot.Collections.Array<GasTagQueryResource> { exactAny, sharedLeaf },
        };

        // Shared DAG: sharedLeaf appears under both root And and child Or (not a cycle)
        var root = new GasTagQueryResource
        {
            Kind = GameplayTagQueryKind.And,
            Children = new global::Godot.Collections.Array<GasTagQueryResource> { sharedLeaf, orNode, noStun, notSilenced },
        };

        GameplayTagQuery spec = root.ToSpec();

        GameplayTagQuery expected = GameplayTagQuery.And(
            GameplayTagQuery.AllTags(GameplayTag.Parse("State.Combat")),
            GameplayTagQuery.Or(
                GameplayTagQuery.AnyTagsExact(
                    GameplayTag.Parse("State.Buff.Haste"),
                    GameplayTag.Parse("State.Buff.Focus")),
                GameplayTagQuery.AllTags(GameplayTag.Parse("State.Combat"))),
            GameplayTagQuery.NoTags(GameplayTag.Parse("State.Control.Stunned")),
            GameplayTagQuery.Not(GameplayTagQuery.AllTagsExact(GameplayTag.Parse("State.Control.Silenced"))));

        AssertThat(spec.Equals(expected)).IsTrue();
    }

    [TestCase]
    public void TagQueryResource_ToSpec_DetectsDirectAndIndirectCyclesWithoutStackOverflow()
    {
        var selfLoop = new GasTagQueryResource
        {
            Kind = GameplayTagQueryKind.Not,
        };
        selfLoop.Children.Add(selfLoop);

        AssertThrown(() => selfLoop.ToSpec())
            .IsInstanceOf<InvalidOperationException>();

        var nodeA = new GasTagQueryResource { Kind = GameplayTagQueryKind.And };
        var nodeB = new GasTagQueryResource { Kind = GameplayTagQueryKind.Or };
        nodeA.Children.Add(nodeB);
        nodeB.Children.Add(nodeA);

        AssertThrown(() => nodeA.ToSpec())
            .IsInstanceOf<InvalidOperationException>();

        var emptyNot = new GasTagQueryResource { Kind = GameplayTagQueryKind.Not };
        AssertThrown(() => emptyNot.ToSpec())
            .IsInstanceOf<InvalidOperationException>();

        var multiNot = new GasTagQueryResource
        {
            Kind = GameplayTagQueryKind.Not,
            Children = new global::Godot.Collections.Array<GasTagQueryResource>
            {
                new GasTagQueryResource { Kind = GameplayTagQueryKind.AllTags },
                new GasTagQueryResource { Kind = GameplayTagQueryKind.AnyTags },
            },
        };
        AssertThrown(() => multiNot.ToSpec())
            .IsInstanceOf<InvalidOperationException>();
    }

    [TestCase]
    public void MagnitudeResource_ToSpec_SupportsConstantAndNamedParameterModes()
    {
        var constantMag = new GasMagnitudeResource
        {
            Mode = GasMagnitudeMode.Constant,
            ConstantValue = -35.5,
            ParameterKey = "ignored_key",
            HasDefaultValue = true,
            DefaultValue = 999.0,
        };

        EffectMagnitude constantSpec = constantMag.ToSpec();
        AssertThat(constantSpec.Kind).IsEqual(EffectMagnitudeKind.Constant);
        AssertThat(constantSpec.ConstantValue).IsEqual(-35.5);
        AssertThat(constantSpec.ParameterKey).IsNull();
        AssertThat(constantSpec.DefaultValue.HasValue).IsFalse();

        var paramNoDefault = new GasMagnitudeResource
        {
            Mode = GasMagnitudeMode.Parameter,
            ParameterKey = "damage_scale",
            HasDefaultValue = false,
            DefaultValue = 42.0,
        };

        EffectMagnitude paramNoDefaultSpec = paramNoDefault.ToSpec();
        AssertThat(paramNoDefaultSpec.Kind).IsEqual(EffectMagnitudeKind.Parameter);
        AssertThat(paramNoDefaultSpec.ParameterKey).IsEqual("damage_scale");
        AssertThat(paramNoDefaultSpec.DefaultValue.HasValue).IsFalse();

        var paramZeroDefault = new GasMagnitudeResource
        {
            Mode = GasMagnitudeMode.Parameter,
            ParameterKey = "bonus_atk",
            HasDefaultValue = true,
            DefaultValue = 0.0,
        };

        EffectMagnitude paramZeroDefaultSpec = paramZeroDefault.ToSpec();
        AssertThat(paramZeroDefaultSpec.Kind).IsEqual(EffectMagnitudeKind.Parameter);
        AssertThat(paramZeroDefaultSpec.ParameterKey).IsEqual("bonus_atk");
        AssertThat(paramZeroDefaultSpec.DefaultValue.HasValue).IsTrue();
        AssertThat(paramZeroDefaultSpec.DefaultValue!.Value).IsEqual(0.0);
    }

    [TestCase]
    public void EffectResource_ToSpec_MapsFullEffectDefinitionFieldsAndFilenameFallbackId()
    {
        var instantDamage = new GasEffectResource
        {
            EffectId = string.Empty,
            DurationType = EffectDurationType.Instant,
            DurationSteps = 0,
            EffectTags = new global::Godot.Collections.Array<string> { "Effect.Damage.Fire" },
            ApplicationQuery = new GasTagQueryResource
            {
                Kind = GameplayTagQueryKind.NoTags,
                Tags = new global::Godot.Collections.Array<string> { "State.Immune.Fire" },
            },
            InstantChanges = new global::Godot.Collections.Array<GasBaseValueChangeResource>
            {
                new GasBaseValueChangeResource
                {
                    AttributeId = "HP",
                    Operation = AttributeModifierOp.Add,
                    Magnitude = new GasMagnitudeResource
                    {
                        Mode = GasMagnitudeMode.Parameter,
                        ParameterKey = "fire_damage",
                        HasDefaultValue = true,
                        DefaultValue = -20.0,
                    },
                },
            },
            RemoveEffectsQuery = new GasTagQueryResource
            {
                Kind = GameplayTagQueryKind.AnyTags,
                Tags = new global::Godot.Collections.Array<string> { "State.Frozen" },
            },
        };

        EffectDefinition instantSpec = instantDamage.ToSpec("res://Fixtures/ValidConfig/effects/111.tres.remap");
        AssertThat(instantSpec.EffectId).IsEqual("111");
        AssertThat(instantSpec.DurationType).IsEqual(EffectDurationType.Instant);
        AssertThat(instantSpec.DurationSteps.HasValue).IsFalse();
        AssertThat(instantSpec.EffectTags.Count).IsEqual(1);
        AssertThat(instantSpec.EffectTags[0]).IsEqual(GameplayTag.Parse("Effect.Damage.Fire"));
        AssertThat(instantSpec.ApplicationQuery).IsNotNull();
        AssertThat(instantSpec.InstantChanges.Count).IsEqual(1);
        AssertThat(instantSpec.InstantChanges[0].AttributeId).IsEqual("HP");
        AssertThat(instantSpec.InstantChanges[0].Operation).IsEqual(AttributeModifierOp.Add);
        AssertThat(instantSpec.InstantChanges[0].Magnitude).IsEqual(EffectMagnitude.FromParameter("fire_damage", -20.0));
        AssertThat(instantSpec.RemoveEffectsQuery).IsNotNull();
        AssertThat(instantSpec.MaxStacks.HasValue).IsFalse();
        AssertThat(instantSpec.Periodic).IsNull();

        // Explicit EffectId takes precedence over filename stem
        var poisonBuff = new GasEffectResource
        {
            EffectId = "effect.venom_ward",
            DurationType = EffectDurationType.Duration,
            DurationSteps = 3,
            EffectTags = new global::Godot.Collections.Array<string> { "Effect.Buff.Venom" },
            Modifiers = new global::Godot.Collections.Array<GasEffectModifierResource>
            {
                new GasEffectModifierResource
                {
                    AttributeId = "ATK",
                    Operation = AttributeModifierOp.Multiply,
                    Priority = 5,
                    Magnitude = new GasMagnitudeResource
                    {
                        Mode = GasMagnitudeMode.Constant,
                        ConstantValue = 0.25,
                    },
                },
            },
            GrantedTags = new global::Godot.Collections.Array<string> { "State.Buff.Venom" },
            ImmunityQuery = new GasTagQueryResource
            {
                Kind = GameplayTagQueryKind.AnyTags,
                Tags = new global::Godot.Collections.Array<string> { "Effect.Debuff.Poison" },
            },
            Periodic = new GasPeriodicModificationResource
            {
                PeriodSteps = 1,
                ExecutePeriodicOnApplication = true,
                Changes = new global::Godot.Collections.Array<GasBaseValueChangeResource>
                {
                    new GasBaseValueChangeResource
                    {
                        AttributeId = "HP",
                        Operation = AttributeModifierOp.Add,
                        Magnitude = new GasMagnitudeResource
                        {
                            Mode = GasMagnitudeMode.Constant,
                            ConstantValue = -5.0,
                        },
                    },
                },
            },
            HasMaxStacks = true,
            MaxStacks = 2,
            RefreshDuration = true,
        };

        EffectDefinition poisonSpec = poisonBuff.ToSpec("res://Fixtures/ValidConfig/effects/ignored_filename.tres");
        AssertThat(poisonSpec.EffectId).IsEqual("effect.venom_ward");
        AssertThat(poisonSpec.DurationType).IsEqual(EffectDurationType.Duration);
        AssertThat(poisonSpec.DurationSteps).IsEqual(3);
        AssertThat(poisonSpec.Modifiers.Count).IsEqual(1);
        AssertThat(poisonSpec.Modifiers[0].AttributeId).IsEqual("ATK");
        AssertThat(poisonSpec.Modifiers[0].Operation).IsEqual(AttributeModifierOp.Multiply);
        AssertThat(poisonSpec.Modifiers[0].Priority).IsEqual(5);
        AssertThat(poisonSpec.Modifiers[0].Magnitude).IsEqual(EffectMagnitude.Constant(0.25));
        AssertThat(poisonSpec.GrantedTags.Count).IsEqual(1);
        AssertThat(poisonSpec.GrantedTags[0]).IsEqual(GameplayTag.Parse("State.Buff.Venom"));
        AssertThat(poisonSpec.ImmunityQuery).IsNotNull();
        AssertThat(poisonSpec.Periodic).IsNotNull();
        AssertThat(poisonSpec.Periodic!.PeriodSteps).IsEqual(1);
        AssertThat(poisonSpec.Periodic.ExecutePeriodicOnApplication).IsTrue();
        AssertThat(poisonSpec.Periodic.Changes.Count).IsEqual(1);
        AssertThat(poisonSpec.Periodic.Changes[0].Magnitude).IsEqual(EffectMagnitude.Constant(-5.0));
        AssertThat(poisonSpec.MaxStacks).IsEqual(2);
        AssertThat(poisonSpec.RefreshDuration).IsTrue();

        // Source resource EffectId stays empty (read-only)
        AssertThat(instantDamage.EffectId).IsEqual(string.Empty);

        // Non-zero DurationSteps on Instant/Infinite is preserved so pure .NET validator catches it
        var misconfiguredInstant = new GasEffectResource
        {
            EffectId = "effect.bad_instant",
            DurationType = EffectDurationType.Instant,
            DurationSteps = 3,
        };
        EffectDefinition misconfiguredSpec = misconfiguredInstant.ToSpec();
        AssertThat(misconfiguredSpec.DurationSteps).IsEqual(3);
    }

    [TestCase]
    public void AbilityResource_ToSpec_MapsAllFieldsAndBindsExternalExecutorResolver()
    {
        var cooldownEffect = new GasEffectResource
        {
            EffectId = "effect.cd.slash",
            DurationType = EffectDurationType.Duration,
            DurationSteps = 2,
            GrantedTags = new global::Godot.Collections.Array<string> { "Cooldown.Slash" },
        };
        var selfEffect = new GasEffectResource
        {
            EffectId = "effect.self.focus",
            DurationType = EffectDurationType.Duration,
            DurationSteps = 1,
            GrantedTags = new global::Godot.Collections.Array<string> { "State.Focused" },
        };
        var targetEffect = new GasEffectResource
        {
            EffectId = "effect.hit.slash",
            DurationType = EffectDurationType.Instant,
            InstantChanges = new global::Godot.Collections.Array<GasBaseValueChangeResource>
            {
                new GasBaseValueChangeResource
                {
                    AttributeId = "HP",
                    Operation = AttributeModifierOp.Add,
                    Magnitude = new GasMagnitudeResource
                    {
                        Mode = GasMagnitudeMode.Constant,
                        ConstantValue = -15.0,
                    },
                },
            },
        };

        var abilityResource = new GasAbilityResource
        {
            AbilityId = string.Empty,
            ActivationQuery = new GasTagQueryResource
            {
                Kind = GameplayTagQueryKind.NoTags,
                Tags = new global::Godot.Collections.Array<string> { "Cooldown.Slash", "State.Stunned" },
            },
            Costs = new global::Godot.Collections.Array<GasAbilityCostResource>
            {
                new GasAbilityCostResource { AttributeId = "MP", Amount = 10.0 },
            },
            CooldownEffect = cooldownEffect,
            SelfEffects = new global::Godot.Collections.Array<GasEffectResource> { selfEffect },
            TargetEffects = new global::Godot.Collections.Array<GasEffectResource> { targetEffect },
        };

        bool callbackInvoked = false;
        string? capturedAbilityId = null;
        AbilityDefinition abilitySpec = abilityResource.ToSpec(
            executorResolver: id => id == "201"
                ? ctx =>
                {
                    callbackInvoked = true;
                    capturedAbilityId = ctx.Ability.AbilityId;
                }
                : null,
            resourcePathOverride: "res://Fixtures/ValidConfig/abilities/201.tres");

        AssertThat(abilitySpec.AbilityId).IsEqual("201");
        AssertThat(abilitySpec.ActivationQuery).IsNotNull();
        AssertThat(abilitySpec.Costs.Count).IsEqual(1);
        AssertThat(abilitySpec.Costs[0].AttributeId).IsEqual("MP");
        AssertThat(abilitySpec.Costs[0].Amount).IsEqual(10.0);
        AssertThat(abilitySpec.CooldownEffectId).IsEqual("effect.cd.slash");
        AssertThat(abilitySpec.SelfEffects.Count).IsEqual(1);
        AssertThat(abilitySpec.SelfEffects[0]).IsEqual("effect.self.focus");
        AssertThat(abilitySpec.TargetEffects.Count).IsEqual(1);
        AssertThat(abilitySpec.TargetEffects[0]).IsEqual("effect.hit.slash");
        AssertThat(abilitySpec.CustomExecution).IsNotNull();

        // Execute against real pure .NET AbilitySystem to prove callback binding works
        var attrs = new AttributeSetDefinition(new[]
        {
            new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, clampBaseValue: true),
            new AttributeDefinition("MP", defaultBaseValue: 50.0, minValue: 0.0, clampBaseValue: true),
        });
        var registry = new GasDefinitionRegistry(
            effects: new[] { cooldownEffect.ToSpec(), selfEffect.ToSpec(), targetEffect.ToSpec() },
            abilities: new[] { abilitySpec });
        var systemDef = new AbilitySystemDefinition(attrs, registry: registry);
        var caster = new AbilitySystem("caster", systemDef);
        var target = new AbilitySystem("target", systemDef);

        GrantResult grant = caster.Abilities.GrantAbility("201", new GrantSource("test.grant"));
        AssertThat(grant.IsSuccess).IsTrue();

        AbilityActivationResult activation = caster.Abilities.ActivateAbility(
            "201",
            new AbilityActivationContext(targets: new[] { target }));

        AssertThat(activation.IsSuccess).IsTrue();
        AssertThat(activation.CustomExecutionInvoked).IsTrue();
        AssertThat(callbackInvoked).IsTrue();
        AssertThat(capturedAbilityId).IsEqual("201");
        AssertThat(caster.Attributes.GetBaseValue("MP").Value).IsEqual(40.0);
        AssertThat(target.Attributes.GetBaseValue("HP").Value).IsEqual(85.0);

        // Source resource AbilityId remains untouched
        AssertThat(abilityResource.AbilityId).IsEqual(string.Empty);
    }

    [TestCase]
    public void AllGasResourceTypes_AreToolGlobalClassPureDataWithoutTargetingOrScripts()
    {
        Type[] resourceTypes =
        {
            typeof(GasTagCatalogResource),
            typeof(GasAttributeResource),
            typeof(GasAttributeSetResource),
            typeof(GasTagQueryResource),
            typeof(GasMagnitudeResource),
            typeof(GasBaseValueChangeResource),
            typeof(GasEffectModifierResource),
            typeof(GasPeriodicModificationResource),
            typeof(GasEffectResource),
            typeof(GasAbilityCostResource),
            typeof(GasAbilityResource),
        };

        string[] forbiddenNameTokens =
        {
            "Faction", "Team", "TargetRule", "TargetScope", "TargetSelector",
            "Coord", "Position", "Radius", "Range", "AoeShape",
            "Script", "Code", "CSharp", "Delegate", "Executor", "Callback",
        };

        foreach (Type type in resourceTypes)
        {
            AssertThat(typeof(Resource).IsAssignableFrom(type)).IsTrue();
            AssertThat(type.GetCustomAttribute<ToolAttribute>()).IsNotNull();
            AssertThat(type.GetCustomAttribute<GlobalClassAttribute>()).IsNotNull();

            foreach (PropertyInfo prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (prop.GetCustomAttribute<ExportAttribute>() is null)
                {
                    continue;
                }

                AssertThat(typeof(Script).IsAssignableFrom(prop.PropertyType)).IsFalse();
                AssertThat(typeof(Delegate).IsAssignableFrom(prop.PropertyType)).IsFalse();

                foreach (string token in forbiddenNameTokens)
                {
                    AssertThat(prop.Name.Contains(token, StringComparison.OrdinalIgnoreCase)).IsFalse();
                }
            }
        }
    }
}
