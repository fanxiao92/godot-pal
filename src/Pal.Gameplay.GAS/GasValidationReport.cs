using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable structured report produced by offline/static GAS configuration validators,
/// explicitly distinguishing errors, warnings, informational notes, and unverified status.
/// </summary>
public sealed class GasValidationReport
{
    public GasValidationReport(
        IEnumerable<GasValidationDiagnostic>? diagnostics = null,
        bool isUnverified = false)
    {
        var items = CopyAndValidateDiagnostics(diagnostics);
        Diagnostics = items.Length == 0
            ? ReadOnlyCollection<GasValidationDiagnostic>.Empty
            : Array.AsReadOnly(items);
        IsUnverified = isUnverified;

        var errors = 0;
        var warnings = 0;
        var infos = 0;
        foreach (var item in items)
        {
            switch (item.Severity)
            {
                case GasValidationSeverity.Error:
                    errors++;
                    break;
                case GasValidationSeverity.Warning:
                    warnings++;
                    break;
                case GasValidationSeverity.Info:
                    infos++;
                    break;
            }
        }

        ErrorCount = errors;
        WarningCount = warnings;
        InfoCount = infos;
    }

    public IReadOnlyList<GasValidationDiagnostic> Diagnostics { get; }

    public bool IsUnverified { get; }

    public int ErrorCount { get; }

    public int WarningCount { get; }

    public int InfoCount { get; }

    public bool HasErrors => ErrorCount > 0;

    public bool HasWarnings => WarningCount > 0;

    public bool IsValid => !HasErrors && !IsUnverified;

    public GasValidationStatus Status
        => HasErrors
            ? GasValidationStatus.Invalid
            : (IsUnverified ? GasValidationStatus.Unverified : GasValidationStatus.Valid);

    public static GasValidationReport Valid(IEnumerable<GasValidationDiagnostic>? diagnostics = null)
        => new(diagnostics, isUnverified: false);

    public static GasValidationReport Unverified(IEnumerable<GasValidationDiagnostic>? diagnostics = null)
        => new(diagnostics, isUnverified: true);

    public static GasValidationReport Merge(params GasValidationReport[] reports)
    {
        ArgumentNullException.ThrowIfNull(reports);

        var combined = new List<GasValidationDiagnostic>();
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

        return new GasValidationReport(combined, anyUnverified);
    }

    private static GasValidationDiagnostic[] CopyAndValidateDiagnostics(IEnumerable<GasValidationDiagnostic>? diagnostics)
    {
        if (diagnostics is null)
        {
            return [];
        }

        var list = new List<GasValidationDiagnostic>();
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
