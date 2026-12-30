using System.Collections.ObjectModel;

namespace Pal.Gameplay.Inventory;

/// <summary>
/// Immutable structured report produced by offline/static inventory configuration validators,
/// explicitly distinguishing errors, warnings, informational notes, and unverified status.
/// </summary>
public sealed class InventoryValidationReport
{
    public InventoryValidationReport(
        IEnumerable<InventoryValidationDiagnostic>? diagnostics = null,
        bool isUnverified = false)
    {
        var items = CopyAndValidateDiagnostics(diagnostics);
        Diagnostics = items.Length == 0
            ? ReadOnlyCollection<InventoryValidationDiagnostic>.Empty
            : Array.AsReadOnly(items);
        IsUnverified = isUnverified;

        var errors = 0;
        var warnings = 0;
        var infos = 0;
        foreach (var item in items)
        {
            switch (item.Severity)
            {
                case InventoryValidationSeverity.Error:
                    errors++;
                    break;
                case InventoryValidationSeverity.Warning:
                    warnings++;
                    break;
                case InventoryValidationSeverity.Info:
                    infos++;
                    break;
            }
        }

        ErrorCount = errors;
        WarningCount = warnings;
        InfoCount = infos;
    }

    public IReadOnlyList<InventoryValidationDiagnostic> Diagnostics { get; }

    public bool IsUnverified { get; }

    public int ErrorCount { get; }

    public int WarningCount { get; }

    public int InfoCount { get; }

    public bool HasErrors => ErrorCount > 0;

    public bool HasWarnings => WarningCount > 0;

    public bool IsValid => !HasErrors && !IsUnverified;

    public InventoryValidationStatus Status
        => HasErrors
            ? InventoryValidationStatus.Invalid
            : (IsUnverified ? InventoryValidationStatus.Unverified : InventoryValidationStatus.Valid);

    public static InventoryValidationReport Valid(IEnumerable<InventoryValidationDiagnostic>? diagnostics = null)
        => new(diagnostics, isUnverified: false);

    public static InventoryValidationReport Unverified(IEnumerable<InventoryValidationDiagnostic>? diagnostics = null)
        => new(diagnostics, isUnverified: true);

    public static InventoryValidationReport Merge(params InventoryValidationReport[] reports)
    {
        ArgumentNullException.ThrowIfNull(reports);

        var combined = new List<InventoryValidationDiagnostic>();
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

        return new InventoryValidationReport(combined, anyUnverified);
    }

    private static InventoryValidationDiagnostic[] CopyAndValidateDiagnostics(IEnumerable<InventoryValidationDiagnostic>? diagnostics)
    {
        if (diagnostics is null)
        {
            return [];
        }

        var list = new List<InventoryValidationDiagnostic>();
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