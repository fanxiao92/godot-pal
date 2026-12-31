using System.Collections.ObjectModel;

namespace Pal.Gameplay.Interaction;

/// <summary>
/// Immutable structured report produced by offline/static interaction configuration validators,
/// explicitly distinguishing errors, warnings, informational notes, and unverified status.
/// </summary>
public sealed class InteractionValidationReport
{
    public InteractionValidationReport(
        IEnumerable<InteractionValidationDiagnostic>? diagnostics = null,
        bool isUnverified = false)
    {
        var items = CopyAndValidateDiagnostics(diagnostics);
        Diagnostics = items.Length == 0
            ? ReadOnlyCollection<InteractionValidationDiagnostic>.Empty
            : Array.AsReadOnly(items);
        IsUnverified = isUnverified;

        var errors = 0;
        var warnings = 0;
        var infos = 0;
        foreach (var item in items)
        {
            switch (item.Severity)
            {
                case InteractionValidationSeverity.Error:
                    errors++;
                    break;
                case InteractionValidationSeverity.Warning:
                    warnings++;
                    break;
                case InteractionValidationSeverity.Info:
                    infos++;
                    break;
            }
        }

        ErrorCount = errors;
        WarningCount = warnings;
        InfoCount = infos;
    }

    public IReadOnlyList<InteractionValidationDiagnostic> Diagnostics { get; }

    public bool IsUnverified { get; }

    public int ErrorCount { get; }

    public int WarningCount { get; }

    public int InfoCount { get; }

    public bool HasErrors => ErrorCount > 0;

    public bool HasWarnings => WarningCount > 0;

    public bool IsValid => !HasErrors && !IsUnverified;

    public InteractionValidationStatus Status
        => HasErrors
            ? InteractionValidationStatus.Invalid
            : (IsUnverified ? InteractionValidationStatus.Unverified : InteractionValidationStatus.Valid);

    public static InteractionValidationReport Valid(IEnumerable<InteractionValidationDiagnostic>? diagnostics = null)
        => new(diagnostics, isUnverified: false);

    public static InteractionValidationReport Unverified(IEnumerable<InteractionValidationDiagnostic>? diagnostics = null)
        => new(diagnostics, isUnverified: true);

    public static InteractionValidationReport Merge(params InteractionValidationReport[] reports)
    {
        ArgumentNullException.ThrowIfNull(reports);

        var combined = new List<InteractionValidationDiagnostic>();
        var anyUnverified = false;

        for (var i = 0; i < reports.Length; i++)
        {
            var report = reports[i];
            if (report is null)
            {
                throw new ArgumentException($"Report at index {i} cannot be null.", nameof(reports));
            }

            anyUnverified |= report.IsUnverified;
            combined.AddRange(report.Diagnostics);
        }

        return new InteractionValidationReport(combined, anyUnverified);
    }

    private static InteractionValidationDiagnostic[] CopyAndValidateDiagnostics(
        IEnumerable<InteractionValidationDiagnostic>? diagnostics)
    {
        if (diagnostics is null)
        {
            return [];
        }

        var list = new List<InteractionValidationDiagnostic>();
        var index = 0;
        foreach (var entry in diagnostics)
        {
            if (entry is null)
            {
                throw new ArgumentException($"Diagnostic at index {index} cannot be null.", nameof(diagnostics));
            }

            list.Add(entry);
            index++;
        }

        return list.Count == 0 ? [] : list.ToArray();
    }
}