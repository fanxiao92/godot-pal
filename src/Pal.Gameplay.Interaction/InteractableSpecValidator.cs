namespace Pal.Gameplay.Interaction;

/// <summary>
/// Offline headless static validator for <see cref="InteractableSpec"/> definitions.
/// Scans the full specification in a single deterministic pass and reports all structural
/// and reference errors without requiring a runtime host or engine.
/// </summary>
public static class InteractableSpecValidator
{
    public static InteractionValidationReport Validate(InteractableSpec? spec)
    {
        var diagnostics = new List<InteractionValidationDiagnostic>();
        if (spec is null)
        {
            diagnostics.Add(new InteractionValidationDiagnostic(
                InteractionValidationSeverity.Error,
                InteractableSpecValidationCodes.NullSpec,
                "<null-spec>",
                "InteractableSpec cannot be null."));
            return new InteractionValidationReport(diagnostics, isUnverified: false);
        }

        var specTarget = spec.InteractableId.IsValid ? spec.InteractableId.Value : "<invalid-interactable>";

        if (!spec.InteractableId.IsValid)
        {
            diagnostics.Add(new InteractionValidationDiagnostic(
                InteractionValidationSeverity.Error,
                InteractableSpecValidationCodes.InvalidInteractableId,
                specTarget,
                "InteractableSpec.InteractableId must be valid (non-default)."));
        }

        var seenOptionIds = new HashSet<InteractionOptionId>();
        var options = spec.Options;
        for (var i = 0; i < options.Count; i++)
        {
            var option = options[i];
            var optionTarget = $"{specTarget}.Options[{i}]";
            if (option is null)
            {
                diagnostics.Add(new InteractionValidationDiagnostic(
                    InteractionValidationSeverity.Error,
                    InteractableSpecValidationCodes.NullOption,
                    optionTarget,
                    $"Option at index {i} cannot be null."));
                continue;
            }

            if (!option.OptionId.IsValid)
            {
                diagnostics.Add(new InteractionValidationDiagnostic(
                    InteractionValidationSeverity.Error,
                    InteractableSpecValidationCodes.InvalidOptionId,
                    optionTarget,
                    $"Option at index {i} has an invalid (default) OptionId."));
            }
            else if (!seenOptionIds.Add(option.OptionId))
            {
                diagnostics.Add(new InteractionValidationDiagnostic(
                    InteractionValidationSeverity.Error,
                    InteractableSpecValidationCodes.DuplicateOptionId,
                    optionTarget,
                    $"Duplicate OptionId '{option.OptionId.Value}' at index {i} (matched case-insensitively)."));
            }

            if (option.AllowedSources == InteractionTriggerSources.None)
            {
                diagnostics.Add(new InteractionValidationDiagnostic(
                    InteractionValidationSeverity.Error,
                    InteractableSpecValidationCodes.EmptyAllowedSources,
                    optionTarget,
                    $"Option at index {i} must declare at least one allowed trigger source."));
            }
            else if ((option.AllowedSources & ~InteractionTriggerSources.Both) != 0)
            {
                diagnostics.Add(new InteractionValidationDiagnostic(
                    InteractionValidationSeverity.Error,
                    InteractableSpecValidationCodes.InvalidAllowedSources,
                    optionTarget,
                    $"Option at index {i} contains undefined AllowedSources flags ({(int)option.AllowedSources})."));
            }

            if (!Enum.IsDefined(option.CompletionMode))
            {
                diagnostics.Add(new InteractionValidationDiagnostic(
                    InteractionValidationSeverity.Error,
                    InteractableSpecValidationCodes.InvalidCompletionMode,
                    optionTarget,
                    $"Option at index {i} has an undefined CompletionMode ({(int)option.CompletionMode})."));
            }
        }

        if (spec.DefaultOptionId.HasValue)
        {
            var defaultOptionId = spec.DefaultOptionId.Value;
            var defaultTarget = $"{specTarget}.DefaultOptionId";
            if (!defaultOptionId.IsValid)
            {
                diagnostics.Add(new InteractionValidationDiagnostic(
                    InteractionValidationSeverity.Error,
                    InteractableSpecValidationCodes.InvalidDefaultOptionId,
                    defaultTarget,
                    "InteractableSpec.DefaultOptionId, when specified, must be valid (non-default)."));
            }
            else if (!seenOptionIds.Contains(defaultOptionId))
            {
                diagnostics.Add(new InteractionValidationDiagnostic(
                    InteractionValidationSeverity.Error,
                    InteractableSpecValidationCodes.UnknownDefaultOptionReference,
                    defaultTarget,
                    $"DefaultOptionId '{defaultOptionId.Value}' does not match any option declared in Options."));
            }
        }

        return new InteractionValidationReport(diagnostics, isUnverified: false);
    }
}