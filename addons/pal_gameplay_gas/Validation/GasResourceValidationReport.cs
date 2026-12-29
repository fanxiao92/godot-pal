#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Immutable structured validation report produced by <see cref="GasResourceValidator"/> for a
/// GAS Config Directory, combining Layer-1 Godot Resource/directory checks and Layer-2 pure .NET
/// static validation diagnostics reverse-mapped back to <c>.tres</c> files and fields.
/// </summary>
public sealed class GasResourceValidationReport
{
    public GasResourceValidationReport(
        string rootDirectory,
        IEnumerable<GasResourceValidationDiagnostic>? diagnostics = null,
        bool isUnverified = false,
        GasConfigDirectorySnapshot? snapshot = null)
    {
        RootDirectory = rootDirectory ?? string.Empty;
        Snapshot = snapshot;
        IsUnverified = isUnverified;

        GasResourceValidationDiagnostic[] items = CopyDiagnostics(diagnostics);
        Diagnostics = items.Length == 0
            ? ReadOnlyCollection<GasResourceValidationDiagnostic>.Empty
            : Array.AsReadOnly(items);

        int errors = 0;
        int warnings = 0;
        int infos = 0;
        for (int i = 0; i < items.Length; i++)
        {
            switch (items[i].Severity)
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

    public string RootDirectory { get; }

    public IReadOnlyList<GasResourceValidationDiagnostic> Diagnostics { get; }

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

    /// <summary>
    /// The read-only directory snapshot inspected to produce this report, or <see langword="null"/>
    /// if the supplied root directory path was null or whitespace.
    /// </summary>
    public GasConfigDirectorySnapshot? Snapshot { get; }

    private static GasResourceValidationDiagnostic[] CopyDiagnostics(
        IEnumerable<GasResourceValidationDiagnostic>? diagnostics)
    {
        if (diagnostics is null)
        {
            return Array.Empty<GasResourceValidationDiagnostic>();
        }

        var list = new List<GasResourceValidationDiagnostic>();
        int index = 0;
        foreach (GasResourceValidationDiagnostic entry in diagnostics)
        {
            if (entry is null)
            {
                throw new ArgumentException($"Diagnostic at index {index} cannot be null.", nameof(diagnostics));
            }

            list.Add(entry);
            index++;
        }

        return list.Count == 0 ? Array.Empty<GasResourceValidationDiagnostic>() : list.ToArray();
    }
}
