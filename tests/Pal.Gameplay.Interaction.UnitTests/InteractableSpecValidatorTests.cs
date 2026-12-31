using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class InteractableSpecValidatorTests
{
    [Fact]
    public void Validate_ValidSpecWithCaseInsensitiveDefaultOption_ReturnsValidReport()
    {
        var spec = new InteractableSpec(
            InteractableId.Parse("Chest_Inn_01"),
            [
                new InteractionOptionSpec(
                    InteractionOptionId.Parse("Open"),
                    InteractionTriggerSources.Manual,
                    Priority: 10,
                    CompletionMode: InteractionCompletionMode.External),
                new InteractionOptionSpec(
                    InteractionOptionId.Parse("Inspect"),
                    InteractionTriggerSources.Both,
                    Priority: 5,
                    CompletionMode: InteractionCompletionMode.Immediate),
            ],
            defaultOptionId: InteractionOptionId.Parse("OPEN"));

        var report = InteractableSpecValidator.Validate(spec);

        Assert.True(report.IsValid);
        Assert.False(report.HasErrors);
        Assert.False(report.HasWarnings);
        Assert.False(report.IsUnverified);
        Assert.Equal(InteractionValidationStatus.Valid, report.Status);
        Assert.Equal(0, report.ErrorCount);
        Assert.Equal(0, report.WarningCount);
        Assert.Equal(0, report.InfoCount);
        Assert.Empty(report.Diagnostics);
    }

    [Fact]
    public void Validate_ValidSpecWithEmptyStaticOptionsAndNoDefault_ReturnsValidReport()
    {
        var spec = new InteractableSpec(InteractableId.Parse("DynamicNpc_01"));

        var report = InteractableSpecValidator.Validate(spec);

        Assert.True(report.IsValid);
        Assert.Equal(InteractionValidationStatus.Valid, report.Status);
        Assert.Empty(report.Diagnostics);
        Assert.Empty(spec.Options);
        Assert.Null(spec.DefaultOptionId);
    }

    [Fact]
    public void InteractableSpec_DefensivelyCopiesInputOptions()
    {
        var source = new List<InteractionOptionSpec>
        {
            new(InteractionOptionId.Parse("Talk"), InteractionTriggerSources.Manual),
        };

        var spec = new InteractableSpec(InteractableId.Parse("Npc_01"), source);
        source.Add(new InteractionOptionSpec(InteractionOptionId.Parse("Trade"), InteractionTriggerSources.Manual));

        Assert.Single(spec.Options);
        Assert.Equal(InteractionOptionId.Parse("Talk"), spec.Options[0].OptionId);
    }

    [Fact]
    public void Validate_NullSpec_ReportsNullSpecError()
    {
        var report = InteractableSpecValidator.Validate(null);

        Assert.False(report.IsValid);
        Assert.True(report.HasErrors);
        Assert.Equal(InteractionValidationStatus.Invalid, report.Status);
        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(InteractionValidationSeverity.Error, diagnostic.Severity);
        Assert.Equal(InteractableSpecValidationCodes.NullSpec, diagnostic.Code);
    }

    [Fact]
    public void Validate_InvalidInteractableId_ReportsInvalidInteractableIdError()
    {
        var spec = new InteractableSpec(
            InteractableId.Invalid,
            [new InteractionOptionSpec(InteractionOptionId.Parse("Talk"), InteractionTriggerSources.Manual)]);

        var report = InteractableSpecValidator.Validate(spec);

        Assert.False(report.IsValid);
        Assert.Equal(InteractionValidationStatus.Invalid, report.Status);
        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(InteractionValidationSeverity.Error, diagnostic.Severity);
        Assert.Equal(InteractableSpecValidationCodes.InvalidInteractableId, diagnostic.Code);
    }

    [Fact]
    public void Validate_NullOptionElement_ReportsNullOptionError()
    {
        var spec = new InteractableSpec(
            InteractableId.Parse("Door_01"),
            [
                new InteractionOptionSpec(InteractionOptionId.Parse("Enter"), InteractionTriggerSources.Contact),
                null,
            ]);

        var report = InteractableSpecValidator.Validate(spec);

        Assert.False(report.IsValid);
        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(InteractionValidationSeverity.Error, diagnostic.Severity);
        Assert.Equal(InteractableSpecValidationCodes.NullOption, diagnostic.Code);
        Assert.Contains("Options[1]", diagnostic.TargetId, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_InvalidOptionId_ReportsInvalidOptionIdError()
    {
        var spec = new InteractableSpec(
            InteractableId.Parse("Sign_01"),
            [new InteractionOptionSpec(InteractionOptionId.Invalid, InteractionTriggerSources.Manual)]);

        var report = InteractableSpecValidator.Validate(spec);

        Assert.False(report.IsValid);
        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(InteractionValidationSeverity.Error, diagnostic.Severity);
        Assert.Equal(InteractableSpecValidationCodes.InvalidOptionId, diagnostic.Code);
    }

    [Fact]
    public void Validate_DuplicateOptionIdIgnoringCase_ReportsDuplicateOptionIdError()
    {
        var spec = new InteractableSpec(
            InteractableId.Parse("Npc_Merchant"),
            [
                new InteractionOptionSpec(InteractionOptionId.Parse("Talk"), InteractionTriggerSources.Manual),
                new InteractionOptionSpec(InteractionOptionId.Parse("talk"), InteractionTriggerSources.Both),
            ]);

        var report = InteractableSpecValidator.Validate(spec);

        Assert.False(report.IsValid);
        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(InteractionValidationSeverity.Error, diagnostic.Severity);
        Assert.Equal(InteractableSpecValidationCodes.DuplicateOptionId, diagnostic.Code);
    }

    [Fact]
    public void Validate_EmptyAllowedSources_ReportsEmptyAllowedSourcesError()
    {
        var spec = new InteractableSpec(
            InteractableId.Parse("Switch_01"),
            [new InteractionOptionSpec(InteractionOptionId.Parse("Toggle"), InteractionTriggerSources.None)]);

        var report = InteractableSpecValidator.Validate(spec);

        Assert.False(report.IsValid);
        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(InteractionValidationSeverity.Error, diagnostic.Severity);
        Assert.Equal(InteractableSpecValidationCodes.EmptyAllowedSources, diagnostic.Code);
    }

    [Theory]
    [InlineData((InteractionTriggerSources)4)]
    [InlineData((InteractionTriggerSources)8)]
    [InlineData((InteractionTriggerSources)(-1))]
    [InlineData(InteractionTriggerSources.Manual | (InteractionTriggerSources)16)]
    public void Validate_UndefinedAllowedSourcesBits_ReportsInvalidAllowedSourcesError(InteractionTriggerSources invalidSources)
    {
        var spec = new InteractableSpec(
            InteractableId.Parse("Switch_02"),
            [new InteractionOptionSpec(InteractionOptionId.Parse("Toggle"), invalidSources)]);

        var report = InteractableSpecValidator.Validate(spec);

        Assert.False(report.IsValid);
        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(InteractionValidationSeverity.Error, diagnostic.Severity);
        Assert.Equal(InteractableSpecValidationCodes.InvalidAllowedSources, diagnostic.Code);
    }

    [Theory]
    [InlineData((InteractionCompletionMode)(-1))]
    [InlineData((InteractionCompletionMode)2)]
    [InlineData((InteractionCompletionMode)99)]
    public void Validate_UndefinedCompletionMode_ReportsInvalidCompletionModeError(InteractionCompletionMode invalidMode)
    {
        var spec = new InteractableSpec(
            InteractableId.Parse("Door_02"),
            [new InteractionOptionSpec(InteractionOptionId.Parse("Open"), InteractionTriggerSources.Manual, CompletionMode: invalidMode)]);

        var report = InteractableSpecValidator.Validate(spec);

        Assert.False(report.IsValid);
        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(InteractionValidationSeverity.Error, diagnostic.Severity);
        Assert.Equal(InteractableSpecValidationCodes.InvalidCompletionMode, diagnostic.Code);
    }

    [Fact]
    public void Validate_DefaultOptionIdInvalid_ReportsInvalidDefaultOptionIdError()
    {
        var spec = new InteractableSpec(
            InteractableId.Parse("Chest_02"),
            [new InteractionOptionSpec(InteractionOptionId.Parse("Open"), InteractionTriggerSources.Manual)],
            defaultOptionId: InteractionOptionId.Invalid);

        var report = InteractableSpecValidator.Validate(spec);

        Assert.False(report.IsValid);
        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(InteractionValidationSeverity.Error, diagnostic.Severity);
        Assert.Equal(InteractableSpecValidationCodes.InvalidDefaultOptionId, diagnostic.Code);
    }

    [Fact]
    public void Validate_DefaultOptionIdMissingFromOptions_ReportsUnknownDefaultOptionReferenceError()
    {
        var spec = new InteractableSpec(
            InteractableId.Parse("Chest_03"),
            [new InteractionOptionSpec(InteractionOptionId.Parse("Open"), InteractionTriggerSources.Manual)],
            defaultOptionId: InteractionOptionId.Parse("Unlock"));

        var report = InteractableSpecValidator.Validate(spec);

        Assert.False(report.IsValid);
        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(InteractionValidationSeverity.Error, diagnostic.Severity);
        Assert.Equal(InteractableSpecValidationCodes.UnknownDefaultOptionReference, diagnostic.Code);
    }

    [Fact]
    public void Validate_CollectsAllErrorsInSingleDeterministicPass()
    {
        var spec = new InteractableSpec(
            InteractableId.Invalid,
            [
                null,
                new InteractionOptionSpec(
                    InteractionOptionId.Invalid,
                    InteractionTriggerSources.None,
                    CompletionMode: (InteractionCompletionMode)7),
                new InteractionOptionSpec(
                    InteractionOptionId.Parse("Inspect"),
                    (InteractionTriggerSources)8),
                new InteractionOptionSpec(
                    InteractionOptionId.Parse("INSPECT"),
                    InteractionTriggerSources.Manual),
            ],
            defaultOptionId: InteractionOptionId.Parse("Missing"));

        var report = InteractableSpecValidator.Validate(spec);

        Assert.False(report.IsValid);
        Assert.Equal(InteractionValidationStatus.Invalid, report.Status);
        Assert.Equal(
            [
                InteractableSpecValidationCodes.InvalidInteractableId,
                InteractableSpecValidationCodes.NullOption,
                InteractableSpecValidationCodes.InvalidOptionId,
                InteractableSpecValidationCodes.EmptyAllowedSources,
                InteractableSpecValidationCodes.InvalidCompletionMode,
                InteractableSpecValidationCodes.InvalidAllowedSources,
                InteractableSpecValidationCodes.DuplicateOptionId,
                InteractableSpecValidationCodes.UnknownDefaultOptionReference,
            ],
            report.Diagnostics.Select(d => d.Code).ToArray());
        Assert.Equal(8, report.ErrorCount);
    }

    [Fact]
    public void ValidationReport_DistinguishesValidUnverifiedInvalid_AndMergesDeterministically()
    {
        var info = new InteractionValidationDiagnostic(InteractionValidationSeverity.Info, "INT_INFO", "SpecA", "Informational note.");
        var warning = new InteractionValidationDiagnostic(InteractionValidationSeverity.Warning, "INT_WARN", "SpecA", "Warning note.");
        var error = new InteractionValidationDiagnostic(InteractionValidationSeverity.Error, "INT_ERR", "SpecB", "Error note.");

        var valid = InteractionValidationReport.Valid([info, warning]);
        Assert.True(valid.IsValid);
        Assert.Equal(InteractionValidationStatus.Valid, valid.Status);
        Assert.Equal(1, valid.InfoCount);
        Assert.Equal(1, valid.WarningCount);
        Assert.True(valid.HasWarnings);

        var unverified = InteractionValidationReport.Unverified([info]);
        Assert.False(unverified.IsValid);
        Assert.True(unverified.IsUnverified);
        Assert.Equal(InteractionValidationStatus.Unverified, unverified.Status);

        var merged = InteractionValidationReport.Merge(valid, unverified, new InteractionValidationReport([error]));
        Assert.False(merged.IsValid);
        Assert.True(merged.IsUnverified);
        Assert.True(merged.HasErrors);
        Assert.Equal(InteractionValidationStatus.Invalid, merged.Status);
        Assert.Equal(4, merged.Diagnostics.Count);
        Assert.Equal(1, merged.ErrorCount);
        Assert.Equal(1, merged.WarningCount);
        Assert.Equal(2, merged.InfoCount);
    }

    [Fact]
    public void ValidationDiagnostic_RejectsUndefinedSeverityOrBlankFields()
    {
        Assert.Throws<ArgumentException>(() => new InteractionValidationDiagnostic((InteractionValidationSeverity)99, "CODE", "Target", "Msg"));
        Assert.Throws<ArgumentException>(() => new InteractionValidationDiagnostic(InteractionValidationSeverity.Error, " ", "Target", "Msg"));
        Assert.Throws<ArgumentException>(() => new InteractionValidationDiagnostic(InteractionValidationSeverity.Error, "CODE", "", "Msg"));
        Assert.Throws<ArgumentException>(() => new InteractionValidationDiagnostic(InteractionValidationSeverity.Error, "CODE", "Target", "   "));
    }
}