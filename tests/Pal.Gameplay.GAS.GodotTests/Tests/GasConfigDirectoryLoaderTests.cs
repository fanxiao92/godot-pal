#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GdUnit4;
using Godot;
using Pal.Gameplay.GAS;
using Pal.Gameplay.GAS.Godot;
using static GdUnit4.Assertions;

namespace Pal.Gameplay.GAS.GodotTests;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
public sealed class GasConfigDirectoryLoaderTests
{
    private const string ValidConfigRoot = "res://Fixtures/ValidConfig";
    private const string NoTagCatalogRoot = "res://Fixtures/NoTagCatalogConfig";

    [TestCase]
    public void LoadSpec_ValidConfigDirectory_MapsAllResourcesAndPreservesExactFixtureHashes()
    {
        Dictionary<string, string> hashesBefore = GasGodotTestHelpers.ComputeTresHashes(ValidConfigRoot);
        AssertThat(hashesBefore.Count).IsEqual(8);

        bool executorCalled = false;
        double observedCustomBonus = 0.0;

        GasConfigDirectorySnapshot snapshot = GasConfigDirectoryLoader.LoadDirectory(ValidConfigRoot);
        AssertThat(snapshot.RootDirectory).IsEqual(ValidConfigRoot);
        AssertThat(snapshot.RootDirectoryExists).IsTrue();
        AssertThat(snapshot.HasLoadErrors).IsFalse();
        AssertThat(snapshot.TagCatalog.IsLoaded).IsTrue();
        AssertThat(snapshot.AttributeSet.IsLoaded).IsTrue();
        AssertThat(snapshot.Effects.Count).IsEqual(4);
        AssertThat(snapshot.Abilities.Count).IsEqual(2);

        GasConfigSpecBundle bundle = snapshot.ToSpec(executorResolver: abilityId => abilityId == "201"
            ? ctx =>
            {
                executorCalled = true;
                if (ctx.Parameters.TryGetValue("custom_bonus", out double bonus) && ctx.Targets.Count > 0)
                {
                    observedCustomBonus = bonus;
                    double currentHp = ctx.Targets[0].Attributes.GetBaseValue("HP").Value;
                    ctx.Targets[0].Attributes.SetBaseValue("HP", currentHp + bonus, ctx.ExecutionSource);
                }
            }
            : null);

        // Verify TagCatalog 1:1
        AssertThat(bundle.TagCatalog).IsNotNull();
        AssertThat(bundle.TagCatalog!.Count).IsEqual(11);
        AssertThat(bundle.TagCatalog.Contains("State.Immune.Fire")).IsTrue();
        AssertThat(bundle.TagCatalog.Contains("Cooldown.Fireball")).IsTrue();

        // Verify AttributeSet 1:1
        AssertThat(bundle.Attributes.Count).IsEqual(5);
        AttributeDefinition hpDef = bundle.Attributes.GetDefinition("HP");
        AssertThat(hpDef.DefaultBaseValue).IsEqual(200.0);
        AssertThat(hpDef.MinValue).IsEqual(0.0);
        AssertThat(hpDef.MaxValue.HasValue).IsFalse();
        AssertThat(hpDef.MaxAttributeId).IsEqual("MaxHP");
        AssertThat(hpDef.ClampBaseValue).IsTrue();

        AttributeDefinition atkDef = bundle.Attributes.GetDefinition("ATK");
        AssertThat(atkDef.MinValue.HasValue).IsFalse();
        AssertThat(atkDef.MaxValue.HasValue).IsFalse();

        // Verify Registry passes pure .NET static validation cleanly
        GasValidationReport validationReport = bundle.Registry.Validate(bundle.Attributes, bundle.TagCatalog);
        AssertThat(validationReport.IsValid).IsTrue();
        AssertThat(validationReport.ErrorCount).IsEqual(0);
        AssertThat(validationReport.WarningCount).IsEqual(0);

        // Verify EffectDefinition 1:1 including filename-stem fallback "111"
        EffectDefinition instantFire = bundle.Registry.GetEffect("111");
        AssertThat(instantFire.DurationType).IsEqual(EffectDurationType.Instant);
        AssertThat(instantFire.DurationSteps.HasValue).IsFalse();
        AssertThat(instantFire.InstantChanges.Count).IsEqual(1);
        AssertThat(instantFire.InstantChanges[0].AttributeId).IsEqual("HP");
        AssertThat(instantFire.InstantChanges[0].Magnitude).IsEqual(EffectMagnitude.FromParameter("fire_damage", -25.0));
        AssertThat(instantFire.ApplicationQuery).IsNotNull();
        AssertThat(instantFire.RemoveEffectsQuery).IsNotNull();

        EffectDefinition venomWard = bundle.Registry.GetEffect("effect.venom_ward");
        AssertThat(venomWard.DurationType).IsEqual(EffectDurationType.Duration);
        AssertThat(venomWard.DurationSteps).IsEqual(3);
        AssertThat(venomWard.Modifiers.Count).IsEqual(1);
        AssertThat(venomWard.Modifiers[0].Operation).IsEqual(AttributeModifierOp.Multiply);
        AssertThat(venomWard.Modifiers[0].Priority).IsEqual(5);
        AssertThat(venomWard.Modifiers[0].Magnitude).IsEqual(EffectMagnitude.Constant(0.25));
        AssertThat(venomWard.ImmunityQuery).IsNotNull();
        AssertThat(venomWard.ImmunityQuery!.Kind).IsEqual(GameplayTagQueryKind.And);
        AssertThat(venomWard.Periodic).IsNotNull();
        AssertThat(venomWard.Periodic!.PeriodSteps).IsEqual(1);
        AssertThat(venomWard.Periodic.ExecutePeriodicOnApplication).IsTrue();
        AssertThat(venomWard.MaxStacks).IsEqual(2);
        AssertThat(venomWard.RefreshDuration).IsTrue();

        EffectDefinition auraFocus = bundle.Registry.GetEffect("effect.aura_focus");
        AssertThat(auraFocus.DurationType).IsEqual(EffectDurationType.Infinite);
        AssertThat(auraFocus.DurationSteps.HasValue).IsFalse();
        AssertThat(auraFocus.MaxStacks.HasValue).IsFalse();

        // Verify AbilityDefinition 1:1 including filename-stem fallback "201" referencing filename-fallback effect "111"
        AbilityDefinition fireball = bundle.Registry.GetAbility("201");
        AssertThat(fireball.ActivationQuery).IsNotNull();
        AssertThat(fireball.Costs.Count).IsEqual(1);
        AssertThat(fireball.Costs[0].AttributeId).IsEqual("MP");
        AssertThat(fireball.Costs[0].Amount).IsEqual(15.0);
        AssertThat(fireball.CooldownEffectId).IsEqual("effect.cd.fireball");
        AssertThat(fireball.SelfEffects.Count).IsEqual(1);
        AssertThat(fireball.SelfEffects[0]).IsEqual("effect.venom_ward");
        AssertThat(fireball.TargetEffects.Count).IsEqual(1);
        AssertThat(fireball.TargetEffects[0]).IsEqual("111");
        AssertThat(fireball.CustomExecution).IsNotNull();

        AbilityDefinition auraToggle = bundle.Registry.GetAbility("ability.aura_toggle");
        AssertThat(auraToggle.SelfEffects.Count).IsEqual(1);
        AssertThat(auraToggle.SelfEffects[0]).IsEqual("effect.aura_focus");
        AssertThat(auraToggle.CustomExecution).IsNull();

        // Execute loaded ability end-to-end on real pure .NET AbilitySystem
        AbilitySystemDefinition systemDef = bundle.CreateAbilitySystemDefinition();
        var caster = new AbilitySystem("caster", systemDef);
        var target = new AbilitySystem("target", systemDef);
        caster.Abilities.GrantAbility("201", new GrantSource("grant.test"));

        AbilityActivationResult activation = caster.Abilities.ActivateAbility(
            "201",
            new AbilityActivationContext(
                targets: new[] { target },
                parameters: new Dictionary<string, double>
                {
                    ["fire_damage"] = -40.0,
                    ["custom_bonus"] = -10.0,
                }));

        AssertThat(activation.IsSuccess).IsTrue();
        AssertThat(activation.CustomExecutionInvoked).IsTrue();
        AssertThat(executorCalled).IsTrue();
        AssertThat(observedCustomBonus).IsEqual(-10.0);
        AssertThat(caster.Attributes.GetBaseValue("MP").Value).IsEqual(85.0);
        AssertThat(caster.Tags.HasTag(GameplayTag.Parse("Cooldown.Fireball"))).IsTrue();
        AssertThat(caster.Tags.HasTag(GameplayTag.Parse("State.Buff.Venom"))).IsTrue();
        // target HP: 200 - 40 (parameterized 111.tres) - 10 (external executor) = 150
        AssertThat(target.Attributes.GetBaseValue("HP").Value).IsEqual(150.0);

        // Verify source resources were NOT mutated in memory and ext_resource paths are preserved under IgnoreDeep
        GasLoadedResource<GasEffectResource> loaded111 = snapshot.Effects.Single(e => e.ResolvedId == "111");
        AssertThat(loaded111.Resource!.EffectId).IsEqual(string.Empty);
        GasLoadedResource<GasAbilityResource> loaded201 = snapshot.Abilities.Single(a => a.ResolvedId == "201");
        AssertThat(loaded201.Resource!.AbilityId).IsEqual(string.Empty);
        AssertThat(loaded201.Resource.TargetEffects[0].ResourcePath)
            .IsEqual("res://Fixtures/ValidConfig/effects/instant/111.tres");
        AssertThat(loaded201.Resource.CooldownEffect!.ResourcePath)
            .IsEqual("res://Fixtures/ValidConfig/effects/cooldowns/cd_fireball.tres");

        // Verify ALL .tres fixture files on disk have identical SHA-256 hashes before and after
        GasGodotTestHelpers.AssertTresHashesUnchanged(ValidConfigRoot, hashesBefore);
    }

    [TestCase]
    public void LoadSpec_DirectoryWithoutOptionalTagCatalogOrSubdirs_SucceedsReadOnly()
    {
        Dictionary<string, string> hashesBefore = GasGodotTestHelpers.ComputeTresHashes(NoTagCatalogRoot);
        AssertThat(hashesBefore.Count).IsEqual(1);

        GasConfigSpecBundle bundle = GasConfigDirectoryLoader.LoadSpec(NoTagCatalogRoot + "/");

        AssertThat(bundle.RootDirectory).IsEqual(NoTagCatalogRoot);
        AssertThat(bundle.TagCatalog).IsNull();
        AssertThat(bundle.Attributes.Count).IsEqual(1);
        AssertThat(bundle.Attributes.Contains("HP")).IsTrue();
        AssertThat(bundle.Registry.EffectCount).IsEqual(0);
        AssertThat(bundle.Registry.AbilityCount).IsEqual(0);

        GasGodotTestHelpers.AssertTresHashesUnchanged(NoTagCatalogRoot, hashesBefore);
    }

    [TestCase]
    public void LayoutHelpers_HandleRemapSuffixesAndRootBoundaries()
    {
        AssertThat(GasConfigDirectoryLayout.StripRemapSuffix("res://cfg/effects/111.tres.remap"))
            .IsEqual("res://cfg/effects/111.tres");
        AssertThat(GasConfigDirectoryLayout.IsTresFile("111.tres.remap")).IsTrue();
        AssertThat(GasConfigDirectoryLayout.IsTresFile("111.tres")).IsTrue();
        AssertThat(GasConfigDirectoryLayout.IsTresFile("effects/")).IsFalse();
        AssertThat(GasConfigDirectoryLayout.IsTresFile("readme.md")).IsFalse();
        AssertThat(GasConfigDirectoryLayout.ExtractFileNameStem("res://cfg/effects/111.tres.remap"))
            .IsEqual("111");

        AssertThat(GasConfigDirectoryLayout.IsPathWithinRoot("res://Fixtures/ValidConfig", "res://Fixtures/ValidConfig/effects/111.tres")).IsTrue();
        AssertThat(GasConfigDirectoryLayout.IsPathWithinRoot("res://Fixtures/ValidConfig", "res://Fixtures/ValidConfigOther/effects/111.tres")).IsFalse();
        AssertThat(GasConfigDirectoryLayout.IsPathWithinRoot("res://Fixtures/ValidConfig", "")).IsFalse();
    }

    [TestCase]
    public void InspectAndLoadDirectory_MissingRootOrAttributeSet_ReportsErrorsCleanly()
    {
        const string missingRoot = "res://Fixtures/DoesNotExist";
        GasConfigDirectorySnapshot missingSnapshot = GasConfigDirectoryLoader.InspectDirectory(missingRoot);
        AssertThat(missingSnapshot.RootDirectoryExists).IsFalse();
        AssertThat(missingSnapshot.HasLoadErrors).IsTrue();
        AssertThat(missingSnapshot.AttributeSet.Exists).IsFalse();

        AssertThrown(() => GasConfigDirectoryLoader.LoadDirectory(missingRoot))
            .IsInstanceOf<DirectoryNotFoundException>();

        // Existing directory without attribute_set.tres
        const string missingAttrRoot = "res://Fixtures/ValidConfig/effects";
        GasConfigDirectorySnapshot noAttrSnapshot = GasConfigDirectoryLoader.InspectDirectory(missingAttrRoot);
        AssertThat(noAttrSnapshot.RootDirectoryExists).IsTrue();
        AssertThat(noAttrSnapshot.AttributeSet.Exists).IsFalse();
        AssertThat(noAttrSnapshot.HasLoadErrors).IsTrue();

        AssertThrown(() => GasConfigDirectoryLoader.LoadDirectory(missingAttrRoot))
            .IsInstanceOf<FileNotFoundException>();
    }

    [TestCase]
    public void InspectAndLoadDirectory_PreservesDiscoveredEntryCasingForCaseSensitiveFilesystems()
    {
        using var staged = new GasGodotTestHelpers.ScopedStagedConfigDirectory("_tmp_casing_");
        staged.WriteText("Tag_Catalog.tres", File.ReadAllText(ProjectSettings.GlobalizePath($"{ValidConfigRoot}/tag_catalog.tres")));
        staged.WriteText("Attribute_Set.tres", File.ReadAllText(ProjectSettings.GlobalizePath($"{ValidConfigRoot}/attribute_set.tres")));
        staged.WriteText("Effects/Cd_Fireball.tres", File.ReadAllText(ProjectSettings.GlobalizePath($"{ValidConfigRoot}/effects/cooldowns/cd_fireball.tres")));
        staged.WriteText(
            "Abilities/Cast_Fire.tres",
            $$"""
            [gd_resource type="Resource" script_class="GasAbilityResource" load_steps=3 format=3]

            [ext_resource type="Script" path="res://addons/pal_gameplay_gas/Resources/GasAbilityResource.cs" id="1_ability"]
            [ext_resource type="Resource" path="{{staged.ResRoot}}/Effects/Cd_Fireball.tres" id="2_cd"]

            [resource]
            script = ExtResource("1_ability")
            AbilityId = "ability.cast_fire"
            CooldownEffect = ExtResource("2_cd")
            """);

        GasConfigDirectorySnapshot snapshot = GasConfigDirectoryLoader.LoadDirectory(staged.ResRoot);

        AssertThat(snapshot.HasLoadErrors).IsFalse();
        AssertThat(string.Equals(snapshot.TagCatalog.ResourcePath, $"{staged.ResRoot}/Tag_Catalog.tres", StringComparison.Ordinal)).IsTrue();
        AssertThat(string.Equals(snapshot.TagCatalog.RelativePath, "Tag_Catalog.tres", StringComparison.Ordinal)).IsTrue();
        AssertThat(string.Equals(snapshot.AttributeSet.ResourcePath, $"{staged.ResRoot}/Attribute_Set.tres", StringComparison.Ordinal)).IsTrue();
        AssertThat(string.Equals(snapshot.AttributeSet.RelativePath, "Attribute_Set.tres", StringComparison.Ordinal)).IsTrue();
        AssertThat(snapshot.Effects.Count).IsEqual(1);
        AssertThat(string.Equals(snapshot.Effects[0].ResourcePath, $"{staged.ResRoot}/Effects/Cd_Fireball.tres", StringComparison.Ordinal)).IsTrue();
        AssertThat(snapshot.Abilities.Count).IsEqual(1);
        AssertThat(string.Equals(snapshot.Abilities[0].ResourcePath, $"{staged.ResRoot}/Abilities/Cast_Fire.tres", StringComparison.Ordinal)).IsTrue();
    }
}
