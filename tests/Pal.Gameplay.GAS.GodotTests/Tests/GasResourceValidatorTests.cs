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
public sealed class GasResourceValidatorTests
{
    private const string ValidConfigRoot = "res://Fixtures/ValidConfig";
    private const string NoTagCatalogRoot = "res://Fixtures/NoTagCatalogConfig";
    private const string BrokenLayer1Root = "res://Fixtures/BrokenLayer1Config";
    private const string BrokenLayer2Root = "res://Fixtures/BrokenLayer2Config";
    private const string UnverifiedWithErrorsRoot = "res://Fixtures/UnverifiedWithErrorsConfig";
    private const string MissingAttributeSetRoot = "res://Fixtures/MissingAttributeSetConfig";

    [TestCase]
    public void Validate_ValidConfigDirectory_ReturnsValidWithZeroDiagnosticsAndPreservesHashes()
    {
        Dictionary<string, string> hashesBefore = GasGodotTestHelpers.ComputeTresHashes(ValidConfigRoot);
        AssertThat(hashesBefore.Count).IsEqual(8);

        bool callbackBound = false;
        GasResourceValidationReport report = GasResourceValidator.Validate(ValidConfigRoot);

        AssertThat(report.RootDirectory).IsEqual(ValidConfigRoot);
        AssertThat(report.Status).IsEqual(GasValidationStatus.Valid);
        AssertThat(report.IsValid).IsTrue();
        AssertThat(report.IsUnverified).IsFalse();
        AssertThat(report.HasErrors).IsFalse();
        AssertThat(report.HasWarnings).IsFalse();
        AssertThat(report.ErrorCount).IsEqual(0);
        AssertThat(report.WarningCount).IsEqual(0);
        AssertThat(report.InfoCount).IsEqual(0);
        AssertThat(report.Diagnostics.Count).IsEqual(0);
        AssertThat(report.Snapshot).IsNotNull();

        GasResourceValidationReport buildReport = GasResourceValidator.ValidateAndBuildSpec(
            ValidConfigRoot,
            out GasConfigSpecBundle? bundle,
            executorResolver: id => id == "201" ? _ => { callbackBound = true; } : null);

        AssertThat(buildReport.Status).IsEqual(GasValidationStatus.Valid);
        AssertThat(bundle).IsNotNull();
        AssertThat(bundle!.Attributes.Count).IsEqual(5);
        AssertThat(bundle.Registry.EffectCount).IsEqual(4);
        AssertThat(bundle.Registry.AbilityCount).IsEqual(2);
        AssertThat(bundle.Registry.GetAbility("201").CustomExecution).IsNotNull();
        AssertThat(callbackBound).IsFalse();

        GasGodotTestHelpers.AssertTresHashesUnchanged(ValidConfigRoot, hashesBefore);
    }

    [TestCase]
    public void Validate_DirectoryWithoutOptionalTagCatalog_MarksUnverifiedAndAllowsSpecBuild()
    {
        Dictionary<string, string> hashesBefore = GasGodotTestHelpers.ComputeTresHashes(NoTagCatalogRoot);
        AssertThat(hashesBefore.Count).IsEqual(1);

        GasResourceValidationReport report = GasResourceValidator.ValidateAndBuildSpec(
            NoTagCatalogRoot,
            out GasConfigSpecBundle? bundle);

        AssertThat(report.RootDirectory).IsEqual(NoTagCatalogRoot);
        AssertThat(report.Status).IsEqual(GasValidationStatus.Unverified);
        AssertThat(report.IsUnverified).IsTrue();
        AssertThat(report.IsValid).IsFalse();
        AssertThat(report.HasErrors).IsFalse();
        AssertThat(report.ErrorCount).IsEqual(0);
        AssertThat(report.WarningCount).IsEqual(0);
        AssertThat(report.InfoCount).IsEqual(1);
        AssertThat(report.Diagnostics.Count).IsEqual(1);

        GasResourceValidationDiagnostic info = report.Diagnostics[0];
        AssertThat(info.Severity).IsEqual(GasValidationSeverity.Info);
        AssertThat(info.Code).IsEqual(GameplayTagValidationCodes.CatalogUnverified);
        AssertThat(info.ResourcePath).IsEqual($"{NoTagCatalogRoot}/tag_catalog.tres");
        AssertThat(info.Resource).IsNull();
        AssertThat(info.TargetId).IsEqual("GameplayTagCatalog");
        AssertThat(info.FieldPath).IsEqual(string.Empty);

        AssertThat(bundle).IsNotNull();
        AssertThat(bundle!.TagCatalog).IsNull();
        AssertThat(bundle.Attributes.Contains("HP")).IsTrue();

        GasGodotTestHelpers.AssertTresHashesUnchanged(NoTagCatalogRoot, hashesBefore);
    }

    [TestCase]
    public void Validate_NullWhitespaceOrMissingRootDirectory_NeverThrowsAndReportsRootError()
    {
        GasResourceValidationReport emptyReport = GasResourceValidator.Validate("   ");
        AssertThat(emptyReport.Status).IsEqual(GasValidationStatus.Invalid);
        AssertThat(emptyReport.ErrorCount).IsEqual(1);
        AssertThat(emptyReport.Snapshot).IsNull();
        AssertDiagnostic(
            emptyReport,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.InvalidRootDirectory,
            resourcePath: "   ",
            fieldPath: string.Empty,
            targetId: "RootDirectory",
            expectResourceLoaded: false);

        const string missingRoot = "res://Fixtures/DoesNotExist_842";
        GasResourceValidationReport missingReport = GasResourceValidator.ValidateAndBuildSpec(
            missingRoot,
            out GasConfigSpecBundle? bundle);

        AssertThat(bundle).IsNull();
        AssertThat(missingReport.Status).IsEqual(GasValidationStatus.Invalid);
        AssertThat(missingReport.ErrorCount).IsEqual(1);
        AssertThat(missingReport.Snapshot).IsNotNull();
        AssertDiagnostic(
            missingReport,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.MissingRootDirectory,
            resourcePath: missingRoot,
            fieldPath: string.Empty,
            targetId: missingRoot,
            expectResourceLoaded: false);
    }

    [TestCase]
    public void Validate_MissingAttributeSetFixture_ReportsMissingSchemaAndStillValidatesEffectsInOnePass()
    {
        Dictionary<string, string> hashesBefore = GasGodotTestHelpers.ComputeTresHashes(MissingAttributeSetRoot);
        AssertThat(hashesBefore.Count).IsEqual(2);

        GasResourceValidationReport report = GasResourceValidator.ValidateAndBuildSpec(
            MissingAttributeSetRoot,
            out GasConfigSpecBundle? bundle);

        AssertThat(bundle).IsNull();
        AssertThat(report.Status).IsEqual(GasValidationStatus.Invalid);
        AssertThat(report.HasErrors).IsTrue();
        AssertThat(report.IsUnverified).IsFalse();

        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.MissingAttributeSet,
            resourcePath: $"{MissingAttributeSetRoot}/attribute_set.tres",
            fieldPath: string.Empty,
            targetId: "AttributeSet",
            expectResourceLoaded: false);

        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasDefinitionValidationCodes.InvalidDurationSteps,
            resourcePath: $"{MissingAttributeSetRoot}/effects/bad_step.tres",
            fieldPath: "DurationSteps",
            targetId: "Effect:effect.bad_step.DurationSteps",
            expectResourceLoaded: true);

        // Required attribute_set.tres missing should not add spurious AttributeSchemaUnverified Info
        bool hasAttrUnverified = report.Diagnostics.Any(d => d.Code == GasDefinitionValidationCodes.AttributeSchemaUnverified);
        AssertThat(hasAttrUnverified).IsFalse();

        GasGodotTestHelpers.AssertTresHashesUnchanged(MissingAttributeSetRoot, hashesBefore);
    }

    [TestCase]
    public void Validate_BrokenLayer1Fixture_CollectsAllMappingAndBoundaryErrorsWithExactLocationAndPreservesHashes()
    {
        Dictionary<string, string> hashesBefore = GasGodotTestHelpers.ComputeTresHashes(BrokenLayer1Root);
        AssertThat(hashesBefore.Count).IsEqual(8);

        GasResourceValidationReport report = GasResourceValidator.ValidateAndBuildSpec(
            BrokenLayer1Root,
            out GasConfigSpecBundle? bundle);

        AssertThat(bundle).IsNull();
        AssertThat(report.Status).IsEqual(GasValidationStatus.Invalid);
        AssertThat(report.HasErrors).IsTrue();

        // tag_catalog.tres: syntax error + duplicate tag
        string tagCatalogPath = $"{BrokenLayer1Root}/tag_catalog.tres";
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GameplayTagValidationCodes.InvalidSyntax,
            resourcePath: tagCatalogPath,
            fieldPath: "Tags[1]",
            targetId: "declaredTags[1]",
            expectResourceLoaded: true);
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GameplayTagValidationCodes.DuplicateTag,
            resourcePath: tagCatalogPath,
            fieldPath: "Tags[2]",
            targetId: "state.combat",
            expectResourceLoaded: true);

        // attribute_set.tres: null slot at [1], invalid bounds at [2], case-insensitive duplicate at [3]
        string attrSetPath = $"{BrokenLayer1Root}/attribute_set.tres";
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.NullReference,
            resourcePath: attrSetPath,
            fieldPath: "Attributes[1]",
            targetId: "Attributes[1]",
            expectResourceLoaded: true);
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            AttributeValidationCodes.InvalidBounds,
            resourcePath: attrSetPath,
            fieldPath: "Attributes[2].MinValue",
            targetId: "MaxHP",
            expectResourceLoaded: true);
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            AttributeValidationCodes.DuplicateAttributeId,
            resourcePath: attrSetPath,
            fieldPath: "Attributes[3].AttributeId",
            targetId: "hp",
            expectResourceLoaded: true);

        // effects/wrong_type.tres: wrong resource type
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.ResourceLoadFailed,
            resourcePath: $"{BrokenLayer1Root}/effects/wrong_type.tres",
            fieldPath: string.Empty,
            targetId: "effects/wrong_type.tres",
            expectResourceLoaded: false);

        // effects/dup_a.tres: null modifier slot, empty parameter key, MaxStacks <= 0
        string dupAPath = $"{BrokenLayer1Root}/effects/dup_a.tres";
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.NullReference,
            resourcePath: dupAPath,
            fieldPath: "Modifiers[0]",
            targetId: "Effect:Effect.Alpha.Modifiers[0]",
            expectResourceLoaded: true);
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.EmptyParameterKey,
            resourcePath: dupAPath,
            fieldPath: "Modifiers[1].Magnitude.ParameterKey",
            targetId: "Effect:Effect.Alpha.Modifiers[1].Magnitude.ParameterKey",
            expectResourceLoaded: true);
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasDefinitionValidationCodes.InvalidMaxStacks,
            resourcePath: dupAPath,
            fieldPath: "MaxStacks",
            targetId: "Effect:Effect.Alpha.MaxStacks",
            expectResourceLoaded: true);
        int invalidMaxStacksCount = report.Diagnostics.Count(d =>
            string.Equals(d.Code, GasDefinitionValidationCodes.InvalidMaxStacks, StringComparison.Ordinal) &&
            string.Equals(d.ResourcePath, dupAPath, StringComparison.OrdinalIgnoreCase));
        AssertThat(invalidMaxStacksCount).IsEqual(1);

        // effects/dup_b.tres: case-insensitive duplicate EffectId AND internal Layer-2 DurationSteps <= 0
        string dupBPath = $"{BrokenLayer1Root}/effects/dup_b.tres";
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.DuplicateEffectId,
            resourcePath: dupBPath,
            fieldPath: "EffectId",
            targetId: "Effect:effect.alpha.EffectId",
            expectResourceLoaded: true);
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasDefinitionValidationCodes.InvalidDurationSteps,
            resourcePath: dupBPath,
            fieldPath: "DurationSteps",
            targetId: "Effect:effect.alpha.DurationSteps",
            expectResourceLoaded: true);

        // abilities/wrong_type_ability.tres: wrong resource type
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.ResourceLoadFailed,
            resourcePath: $"{BrokenLayer1Root}/abilities/wrong_type_ability.tres",
            fieldPath: string.Empty,
            targetId: "abilities/wrong_type_ability.tres",
            expectResourceLoaded: false);

        // abilities/dup_ab_a.tres: null cost, external cooldown/self/target effect refs, null self effect slot
        string dupAbAPath = $"{BrokenLayer1Root}/abilities/dup_ab_a.tres";
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.NullReference,
            resourcePath: dupAbAPath,
            fieldPath: "Costs[0]",
            targetId: "Ability:Ability.Fire.Costs[0]",
            expectResourceLoaded: true);
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.ExternalEffectReference,
            resourcePath: dupAbAPath,
            fieldPath: "CooldownEffect",
            targetId: "Ability:Ability.Fire.CooldownEffect",
            expectResourceLoaded: true);
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.NullReference,
            resourcePath: dupAbAPath,
            fieldPath: "SelfEffects[0]",
            targetId: "Ability:Ability.Fire.SelfEffects[0]",
            expectResourceLoaded: true);
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.ExternalEffectReference,
            resourcePath: dupAbAPath,
            fieldPath: "SelfEffects[1]",
            targetId: "Ability:Ability.Fire.SelfEffects[1]",
            expectResourceLoaded: true);
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.ExternalEffectReference,
            resourcePath: dupAbAPath,
            fieldPath: "TargetEffects[0]",
            targetId: "Ability:Ability.Fire.TargetEffects[0]",
            expectResourceLoaded: true);

        // abilities/dup_ab_b.tres: case-insensitive duplicate AbilityId
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.DuplicateAbilityId,
            resourcePath: $"{BrokenLayer1Root}/abilities/dup_ab_b.tres",
            fieldPath: "AbilityId",
            targetId: "Ability:ABILITY.FIRE.AbilityId",
            expectResourceLoaded: true);

        GasGodotTestHelpers.AssertTresHashesUnchanged(BrokenLayer1Root, hashesBefore);
    }

    [TestCase]
    public void Validate_BrokenLayer2Fixture_ReverseMapsAllPureDotNetDiagnosticsAndPreservesHashes()
    {
        Dictionary<string, string> hashesBefore = GasGodotTestHelpers.ComputeTresHashes(BrokenLayer2Root);
        AssertThat(hashesBefore.Count).IsEqual(6);

        GasResourceValidationReport report = GasResourceValidator.ValidateAndBuildSpec(
            BrokenLayer2Root,
            out GasConfigSpecBundle? bundle);

        AssertThat(bundle).IsNull();
        AssertThat(report.Status).IsEqual(GasValidationStatus.Invalid);
        AssertThat(report.HasErrors).IsTrue();
        AssertThat(report.HasWarnings).IsTrue();

        // attribute_set.tres: MissingMaxAttribute + DependencyCycle
        string attrPath = $"{BrokenLayer2Root}/attribute_set.tres";
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            AttributeValidationCodes.MissingMaxAttribute,
            resourcePath: attrPath,
            fieldPath: "Attributes[0].MaxAttributeId",
            targetId: "HP",
            expectResourceLoaded: true);
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            AttributeValidationCodes.DependencyCycle,
            resourcePath: attrPath,
            fieldPath: "Attributes[1].MaxAttributeId",
            targetId: "CycleA",
            expectResourceLoaded: true);

        // effects/instant_bad.tres: Instant disallowed fields + unknown attr + implicit parent + unknown tag + periodic errors
        string instantBadPath = $"{BrokenLayer2Root}/effects/instant_bad.tres";
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.InstantEffectDisallowedField, instantBadPath, "DurationSteps", "Effect:effect.instant_bad.DurationSteps", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.InstantEffectDisallowedField, instantBadPath, "Modifiers", "Effect:effect.instant_bad.Modifiers", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.InstantEffectDisallowedField, instantBadPath, "GrantedTags", "Effect:effect.instant_bad.GrantedTags", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.InstantEffectDisallowedField, instantBadPath, "ImmunityQuery", "Effect:effect.instant_bad.ImmunityQuery", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.InstantEffectDisallowedField, instantBadPath, "Periodic", "Effect:effect.instant_bad.Periodic", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.InstantEffectDisallowedField, instantBadPath, "MaxStacks", "Effect:effect.instant_bad.MaxStacks", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.InstantEffectDisallowedField, instantBadPath, "RefreshDuration", "Effect:effect.instant_bad.RefreshDuration", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.UnknownAttribute, instantBadPath, "Modifiers[0].AttributeId", "Effect:effect.instant_bad.Modifiers[0].AttributeId", true);
        AssertDiagnostic(report, GasValidationSeverity.Warning, GameplayTagValidationCodes.ImplicitParent, instantBadPath, "GrantedTags[0]", "Effect:effect.instant_bad.GrantedTags[0]", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GameplayTagValidationCodes.UnknownTag, instantBadPath, "GrantedTags[1]", "Effect:effect.instant_bad.GrantedTags[1]", true);
        AssertDiagnostic(report, GasValidationSeverity.Warning, GameplayTagValidationCodes.ImplicitParentExactMatch, instantBadPath, "ImmunityQuery(AllTags[Exact][0]:State.Buff)", "Effect:effect.instant_bad.ImmunityQuery(AllTags[Exact][0]:State.Buff)", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.InvalidPeriodSteps, instantBadPath, "Periodic.PeriodSteps", "Effect:effect.instant_bad.Periodic.PeriodSteps", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.EmptyPeriodicChanges, instantBadPath, "Periodic.Changes", "Effect:effect.instant_bad.Periodic.Changes", true);

        // effects/infinite_bad.tres: Infinite with DurationSteps + InstantChanges + unknown attr
        string infiniteBadPath = $"{BrokenLayer2Root}/effects/infinite_bad.tres";
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.InfiniteEffectHasDurationSteps, infiniteBadPath, "DurationSteps", "Effect:effect.infinite_bad.DurationSteps", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.NonInstantEffectHasInstantChanges, infiniteBadPath, "InstantChanges", "Effect:effect.infinite_bad.InstantChanges", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.UnknownAttribute, infiniteBadPath, "InstantChanges[0].AttributeId", "Effect:effect.infinite_bad.InstantChanges[0].AttributeId", true);

        // effects/empty_instant.tres: warnings preserved
        string emptyInstantPath = $"{BrokenLayer2Root}/effects/empty_instant.tres";
        AssertDiagnostic(report, GasValidationSeverity.Warning, GasDefinitionValidationCodes.EmptyInstantEffect, emptyInstantPath, "InstantChanges", "Effect:effect.empty_instant.InstantChanges", true);
        AssertDiagnostic(report, GasValidationSeverity.Warning, GameplayTagValidationCodes.EmptyQueryNode, emptyInstantPath, "ApplicationQuery(AllTags)", "Effect:effect.empty_instant.ApplicationQuery(AllTags)", true);

        // abilities/bad_ability.tres: unknown tag, cost errors, cooldown non-Duration
        string badAbilityPath = $"{BrokenLayer2Root}/abilities/bad_ability.tres";
        AssertDiagnostic(report, GasValidationSeverity.Error, GameplayTagValidationCodes.UnknownTag, badAbilityPath, "ActivationQuery(AllTags[0]:State.UnknownAct)", "Ability:ability.bad.ActivationQuery(AllTags[0]:State.UnknownAct)", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.UnknownAttribute, badAbilityPath, "Costs[0].AttributeId", "Ability:ability.bad.Costs[0].AttributeId", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.InvalidCostAmount, badAbilityPath, "Costs[1].Amount", "Ability:ability.bad.Costs[1].Amount", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.DuplicateCostAttribute, badAbilityPath, "Costs[2].AttributeId", "Ability:ability.bad.Costs[2].AttributeId", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.CooldownEffectMustBeDuration, badAbilityPath, "CooldownEffect", "Ability:ability.bad.CooldownEffectId", true);

        GasGodotTestHelpers.AssertTresHashesUnchanged(BrokenLayer2Root, hashesBefore);
    }

    [TestCase]
    public void Validate_UnverifiedConfigWithStructuralErrors_ReportsErrorsAndUnverifiedInfoWithoutMasking()
    {
        Dictionary<string, string> hashesBefore = GasGodotTestHelpers.ComputeTresHashes(UnverifiedWithErrorsRoot);
        AssertThat(hashesBefore.Count).IsEqual(2);

        GasResourceValidationReport report = GasResourceValidator.ValidateAndBuildSpec(
            UnverifiedWithErrorsRoot,
            out GasConfigSpecBundle? bundle);

        AssertThat(bundle).IsNull();
        AssertThat(report.Status).IsEqual(GasValidationStatus.Invalid);
        AssertThat(report.IsUnverified).IsTrue();
        AssertThat(report.HasErrors).IsTrue();
        AssertThat(report.InfoCount).IsEqual(1);

        string effectPath = $"{UnverifiedWithErrorsRoot}/effects/bad_duration.tres";
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.InvalidDurationSteps, effectPath, "DurationSteps", "Effect:effect.unverified_bad.DurationSteps", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.UnknownAttribute, effectPath, "Modifiers[0].AttributeId", "Effect:effect.unverified_bad.Modifiers[0].AttributeId", true);
        AssertDiagnostic(report, GasValidationSeverity.Info, GameplayTagValidationCodes.CatalogUnverified, $"{UnverifiedWithErrorsRoot}/tag_catalog.tres", string.Empty, "GameplayTagCatalog", false);

        GasGodotTestHelpers.AssertTresHashesUnchanged(UnverifiedWithErrorsRoot, hashesBefore);
    }

    [TestCase]
    public void Validate_InMemorySnapshot_DetectsQueryCyclesNonFiniteNumbersAndPreservesOriginalArrayIndices()
    {
        // Cyclic tag queries: self-cycle + 2-node cycle, plus valid shared DAG node
        var selfCycle = new GasTagQueryResource { Kind = GameplayTagQueryKind.And };
        selfCycle.Children.Add(selfCycle);

        var nodeA = new GasTagQueryResource { Kind = GameplayTagQueryKind.Or };
        var nodeB = new GasTagQueryResource { Kind = GameplayTagQueryKind.Not };
        nodeA.Children.Add(nodeB);
        nodeB.Children.Add(nodeA);

        var sharedLeaf = new GasTagQueryResource
        {
            Kind = GameplayTagQueryKind.AllTags,
            MatchMode = GameplayTagMatchMode.Hierarchical,
            Tags = new global::Godot.Collections.Array<string> { "State.Combat" },
        };
        var validDag = new GasTagQueryResource
        {
            Kind = GameplayTagQueryKind.And,
            Children = new global::Godot.Collections.Array<GasTagQueryResource> { sharedLeaf, sharedLeaf },
        };

        var invalidNotAndNullChild = new GasTagQueryResource
        {
            Kind = GameplayTagQueryKind.Not,
            Children = new global::Godot.Collections.Array<GasTagQueryResource>
            {
                null!,
                new GasTagQueryResource
                {
                    Kind = GameplayTagQueryKind.AllTags,
                    Tags = new global::Godot.Collections.Array<string> { "Bad..QueryTag" },
                },
            },
        };

        var attrSet = new GasAttributeSetResource
        {
            Attributes = new global::Godot.Collections.Array<GasAttributeResource>
            {
                new GasAttributeResource
                {
                    AttributeId = "HP",
                    DefaultBaseValue = double.NaN,
                    HasMinValue = true,
                    MinValue = double.NegativeInfinity,
                    HasMaxValue = true,
                    MaxValue = double.PositiveInfinity,
                },
                new GasAttributeResource
                {
                    AttributeId = "MP",
                    DefaultBaseValue = 50.0,
                    HasMinValue = false,
                    MinValue = double.NaN, // Inactive toggle must NOT error
                    HasMaxValue = false,
                    MaxValue = double.PositiveInfinity, // Inactive toggle must NOT error
                },
            },
        };

        var effectWithCyclesAndNonFinite = new GasEffectResource
        {
            EffectId = "effect.complex_bad",
            DurationType = EffectDurationType.Duration,
            DurationSteps = 2,
            EffectTags = new global::Godot.Collections.Array<string> { "Bad..EffectTag" },
            ApplicationQuery = selfCycle,
            ImmunityQuery = nodeA,
            RemoveEffectsQuery = validDag,
            Modifiers = new global::Godot.Collections.Array<GasEffectModifierResource>
            {
                null!, // [0] null slot
                new GasEffectModifierResource // [1] unknown attr after null slot -> must report Modifiers[1].AttributeId!
                {
                    AttributeId = "UNKNOWN_AFTER_NULL",
                    Operation = AttributeModifierOp.Add,
                    Magnitude = new GasMagnitudeResource
                    {
                        Mode = GasMagnitudeMode.Constant,
                        ConstantValue = 5.0,
                    },
                },
                new GasEffectModifierResource // [2] NaN constant
                {
                    AttributeId = "MP",
                    Operation = AttributeModifierOp.Add,
                    Magnitude = new GasMagnitudeResource
                    {
                        Mode = GasMagnitudeMode.Constant,
                        ConstantValue = double.NaN,
                    },
                },
                new GasEffectModifierResource // [3] Infinity parameter default
                {
                    AttributeId = "MP",
                    Operation = AttributeModifierOp.Add,
                    Magnitude = new GasMagnitudeResource
                    {
                        Mode = GasMagnitudeMode.Parameter,
                        ParameterKey = "bonus",
                        HasDefaultValue = true,
                        DefaultValue = double.PositiveInfinity,
                    },
                },
                new GasEffectModifierResource // [4] null Magnitude
                {
                    AttributeId = "MP",
                    Operation = AttributeModifierOp.Add,
                    Magnitude = null,
                },
            },
        };

        var inlineUnsavedEffect = new GasEffectResource
        {
            EffectId = "effect.inline",
            DurationType = EffectDurationType.Duration,
            DurationSteps = 1,
        };

        var abilityWithNaNCostAndInlineEffect = new GasAbilityResource
        {
            AbilityId = " padded_id ",
            ActivationQuery = invalidNotAndNullChild,
            Costs = new global::Godot.Collections.Array<GasAbilityCostResource>
            {
                null!,
                new GasAbilityCostResource { AttributeId = "MP", Amount = double.NaN },
            },
            CooldownEffect = inlineUnsavedEffect,
        };

        const string root = "res://VirtualConfig";
        var tagCatalogRes = new GasTagCatalogResource
        {
            Tags = new global::Godot.Collections.Array<string> { "State.Combat" },
        };

        var snapshot = new GasConfigDirectorySnapshot(
            rootDirectory: root,
            rootDirectoryExists: true,
            tagCatalog: new GasLoadedResource<GasTagCatalogResource>($"{root}/tag_catalog.tres", "tag_catalog.tres", true, tagCatalogRes),
            attributeSet: new GasLoadedResource<GasAttributeSetResource>($"{root}/attribute_set.tres", "attribute_set.tres", true, attrSet),
            effects: new[]
            {
                new GasLoadedResource<GasEffectResource>($"{root}/effects/complex.tres", "effects/complex.tres", true, effectWithCyclesAndNonFinite, "effect.complex_bad"),
            },
            abilities: new[]
            {
                new GasLoadedResource<GasAbilityResource>($"{root}/abilities/bad.tres", "abilities/bad.tres", true, abilityWithNaNCostAndInlineEffect, " padded_id "),
            },
            loadErrors: Array.Empty<string>());

        GasResourceValidationReport report = GasResourceValidator.Validate(snapshot);

        AssertThat(report.Status).IsEqual(GasValidationStatus.Invalid);

        // Non-finite attribute values (only for enabled toggles!)
        AssertDiagnostic(report, GasValidationSeverity.Error, AttributeValidationCodes.NonFiniteValue, $"{root}/attribute_set.tres", "Attributes[0].DefaultBaseValue", "HP", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, AttributeValidationCodes.NonFiniteValue, $"{root}/attribute_set.tres", "Attributes[0].MinValue", "HP", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, AttributeValidationCodes.NonFiniteValue, $"{root}/attribute_set.tres", "Attributes[0].MaxValue", "HP", true);
        AssertThat(report.Diagnostics.Any(d => d.TargetId == "MP")).IsFalse();

        // Cyclic tag queries detected; shared DAG RemoveEffectsQuery NOT flagged; bad tag syntax reported
        string effectPath = $"{root}/effects/complex.tres";
        AssertDiagnostic(report, GasValidationSeverity.Error, GameplayTagValidationCodes.InvalidSyntax, effectPath, "EffectTags[0]", "Effect:effect.complex_bad.EffectTags[0]", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasResourceValidationCodes.CyclicTagQuery, effectPath, "ApplicationQuery.Children[0]", "Effect:effect.complex_bad.ApplicationQuery.Children[0]", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasResourceValidationCodes.CyclicTagQuery, effectPath, "ImmunityQuery.Children[0].Children[0]", "Effect:effect.complex_bad.ImmunityQuery.Children[0].Children[0]", true);
        AssertThat(report.Diagnostics.Any(d => d.FieldPath.StartsWith("RemoveEffectsQuery", StringComparison.Ordinal))).IsFalse();

        // Index remapping after null slot [0]: [1] stays Modifiers[1].AttributeId!
        AssertDiagnostic(report, GasValidationSeverity.Error, GasResourceValidationCodes.NullReference, effectPath, "Modifiers[0]", "Effect:effect.complex_bad.Modifiers[0]", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.UnknownAttribute, effectPath, "Modifiers[1].AttributeId", "Effect:effect.complex_bad.Modifiers[1].AttributeId", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasResourceValidationCodes.NonFiniteNumber, effectPath, "Modifiers[2].Magnitude.ConstantValue", "Effect:effect.complex_bad.Modifiers[2].Magnitude.ConstantValue", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasResourceValidationCodes.NonFiniteNumber, effectPath, "Modifiers[3].Magnitude.DefaultValue", "Effect:effect.complex_bad.Modifiers[3].Magnitude.DefaultValue", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasResourceValidationCodes.NullReference, effectPath, "Modifiers[4].Magnitude", "Effect:effect.complex_bad.Modifiers[4].Magnitude", true);

        // Padded AbilityId, invalid Not arity + nested null/syntax, inline/unsaved CooldownEffect, and NaN Cost[1]
        string abilityPath = $"{root}/abilities/bad.tres";
        AssertDiagnostic(report, GasValidationSeverity.Error, GasResourceValidationCodes.InvalidResourceId, abilityPath, "AbilityId", "Ability:abilities/bad.tres.AbilityId", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasResourceValidationCodes.InvalidTagQueryNotArity, abilityPath, "ActivationQuery.Children", "Ability:abilities/bad.tres.ActivationQuery.Children", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasResourceValidationCodes.NullReference, abilityPath, "ActivationQuery.Children[0]", "Ability:abilities/bad.tres.ActivationQuery.Children[0]", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GameplayTagValidationCodes.InvalidSyntax, abilityPath, "ActivationQuery.Children[1].Tags[0]", "Ability:abilities/bad.tres.ActivationQuery.Children[1].Tags[0]", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasResourceValidationCodes.NullReference, abilityPath, "Costs[0]", "Ability:abilities/bad.tres.Costs[0]", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasDefinitionValidationCodes.InvalidCostAmount, abilityPath, "Costs[1].Amount", "Ability:abilities/bad.tres.Costs[1].Amount", true);
        AssertDiagnostic(report, GasValidationSeverity.Error, GasResourceValidationCodes.ExternalEffectReference, abilityPath, "CooldownEffect", "Ability:abilities/bad.tres.CooldownEffect", true);
    }

    [TestCase]
    public void ValidationLayer_HasZeroEditorInterfaceDependencies()
    {
        string validationDir = ProjectSettings.GlobalizePath("res://addons/pal_gameplay_gas/Validation");
        AssertThat(Directory.Exists(validationDir)).IsTrue();

        string[] files = Directory.GetFiles(validationDir, "*.cs", SearchOption.AllDirectories);
        AssertThat(files.Length).IsGreaterEqual(4);

        foreach (string file in files)
        {
            string source = File.ReadAllText(file);
            // Ignore XML doc comments referencing EditorInterface by checking non-comment code lines
            foreach (string rawLine in source.Split('\n'))
            {
                string trimmed = rawLine.Trim();
                if (trimmed.StartsWith("///", StringComparison.Ordinal) ||
                    trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                AssertThat(trimmed.Contains("EditorInterface", StringComparison.Ordinal)).IsFalse();
                AssertThat(trimmed.Contains("EditorPlugin", StringComparison.Ordinal)).IsFalse();
            }
        }
    }

    internal static void AssertDiagnostic(
        GasResourceValidationReport report,
        GasValidationSeverity severity,
        string code,
        string resourcePath,
        string fieldPath,
        string targetId,
        bool expectResourceLoaded)
    {
        GasResourceValidationDiagnostic? match = report.Diagnostics.FirstOrDefault(d =>
            d.Severity == severity &&
            string.Equals(d.Code, code, StringComparison.Ordinal) &&
            string.Equals(d.ResourcePath, resourcePath, StringComparison.Ordinal) &&
            string.Equals(d.FieldPath, fieldPath, StringComparison.Ordinal) &&
            string.Equals(d.TargetId, targetId, StringComparison.Ordinal));

        if (match is null)
        {
            string dump = string.Join(
                "\n  ",
                report.Diagnostics.Select(d =>
                    $"[{d.Severity}] {d.Code} path='{d.ResourcePath}' field='{d.FieldPath}' target='{d.TargetId}' res={(d.Resource is null ? "null" : d.Resource.GetType().Name)} msg='{d.Message}'"));
            AssertThat(match)
                .OverrideFailureMessage(
                    $"Expected diagnostic [{severity}] {code} path='{resourcePath}' field='{fieldPath}' target='{targetId}', but found:\n  {dump}")
                .IsNotNull();
            return;
        }

        AssertThat(string.IsNullOrWhiteSpace(match.Message)).IsFalse();
        if (expectResourceLoaded)
        {
            AssertThat(match.Resource).IsNotNull();
        }
        else
        {
            AssertThat(match.Resource).IsNull();
        }
    }

    [TestCase]
    public void Validate_AbilityReferencingEffectInsideRootButOutsideEffectsSubdirectory_ReportsExternalEffectReference()
    {
        using var staged = new GasGodotTestHelpers.ScopedStagedConfigDirectory("_tmp_effect_boundary_");
        staged.WriteText("attribute_set.tres", File.ReadAllText(ProjectSettings.GlobalizePath($"{NoTagCatalogRoot}/attribute_set.tres")));
        staged.WriteText(
            "misc/stray_effect.tres",
            """
            [gd_resource type="Resource" script_class="GasEffectResource" load_steps=2 format=3]

            [ext_resource type="Script" path="res://addons/pal_gameplay_gas/Resources/GasEffectResource.cs" id="1_effect"]

            [resource]
            script = ExtResource("1_effect")
            EffectId = "effect.stray"
            DurationType = 1
            DurationSteps = 2
            """);
        staged.WriteText(
            "abilities/stray_ref.tres",
            $$"""
            [gd_resource type="Resource" script_class="GasAbilityResource" load_steps=3 format=3]

            [ext_resource type="Script" path="res://addons/pal_gameplay_gas/Resources/GasAbilityResource.cs" id="1_ability"]
            [ext_resource type="Resource" path="{{staged.ResRoot}}/misc/stray_effect.tres" id="2_stray"]

            [resource]
            script = ExtResource("1_ability")
            AbilityId = "ability.stray_ref"
            CooldownEffect = ExtResource("2_stray")
            TargetEffects = Array[Resource]([ExtResource("2_stray")])
            """);

        GasResourceValidationReport report = GasResourceValidator.ValidateAndBuildSpec(
            staged.ResRoot,
            out GasConfigSpecBundle? bundle);

        AssertThat(bundle).IsNull();
        AssertThat(report.Status).IsEqual(GasValidationStatus.Invalid);
        string abilityPath = $"{staged.ResRoot}/abilities/stray_ref.tres";
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.ExternalEffectReference,
            resourcePath: abilityPath,
            fieldPath: "CooldownEffect",
            targetId: "Ability:ability.stray_ref.CooldownEffect",
            expectResourceLoaded: true);
        AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.ExternalEffectReference,
            resourcePath: abilityPath,
            fieldPath: "TargetEffects[0]",
            targetId: "Ability:ability.stray_ref.TargetEffects[0]",
            expectResourceLoaded: true);
    }
}

// Separate suite without [GodotExceptionMonitor] because Godot's C++ ResourceFormatLoaderText
// intentionally prints a parse error via _printerr when loading deliberately malformed .tres files.
[TestSuite, RequireGodotRuntime]
public sealed class GasResourceValidatorCorruptFileTests
{
    private const string NoTagCatalogRoot = "res://Fixtures/NoTagCatalogConfig";
    private const string MissingAttributeSetRoot = "res://Fixtures/MissingAttributeSetConfig";

    [TestCase]
    public void Validate_CorruptTresFilesInStagedDirectory_ReportsLoadFailedAndContinuesScanningSiblings()
    {
        using var staged = new GasGodotTestHelpers.ScopedStagedConfigDirectory("_tmp_validator_");
        staged.WriteText("attribute_set.tres", File.ReadAllText(ProjectSettings.GlobalizePath($"{NoTagCatalogRoot}/attribute_set.tres")));
        staged.WriteText("tag_catalog.tres", "[gd_resource type=\"Resource\" format=3]\n@@@CORRUPT_TAG_CATALOG@@@\n");
        staged.WriteText("effects/corrupt.tres", "[gd_resource type=\"Resource\" format=3]\n@@@CORRUPT_EFFECT@@@\n");
        staged.WriteText("effects/bad_step.tres", File.ReadAllText(ProjectSettings.GlobalizePath($"{MissingAttributeSetRoot}/effects/bad_step.tres")));

        GasResourceValidationReport report = GasResourceValidator.ValidateAndBuildSpec(
            staged.ResRoot,
            out GasConfigSpecBundle? bundle);

        AssertThat(bundle).IsNull();
        AssertThat(report.Status).IsEqual(GasValidationStatus.Invalid);
        AssertThat(report.HasErrors).IsTrue();

        GasResourceValidatorTests.AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.ResourceLoadFailed,
            resourcePath: $"{staged.ResRoot}/tag_catalog.tres",
            fieldPath: string.Empty,
            targetId: "tag_catalog.tres",
            expectResourceLoaded: false);

        GasResourceValidatorTests.AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasResourceValidationCodes.ResourceLoadFailed,
            resourcePath: $"{staged.ResRoot}/effects/corrupt.tres",
            fieldPath: string.Empty,
            targetId: "effects/corrupt.tres",
            expectResourceLoaded: false);

        // Sibling effect after corrupt file is STILL validated in the same pass
        GasResourceValidatorTests.AssertDiagnostic(
            report,
            GasValidationSeverity.Error,
            GasDefinitionValidationCodes.InvalidDurationSteps,
            resourcePath: $"{staged.ResRoot}/effects/bad_step.tres",
            fieldPath: "DurationSteps",
            targetId: "Effect:effect.bad_step.DurationSteps",
            expectResourceLoaded: true);

        // Corrupt tag_catalog.tres must not emit spurious CatalogUnverified Info
        AssertThat(report.Diagnostics.Any(d => d.Code == GameplayTagValidationCodes.CatalogUnverified)).IsFalse();
    }
}
