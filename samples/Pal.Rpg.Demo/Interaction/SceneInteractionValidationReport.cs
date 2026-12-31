using System.Collections.ObjectModel;
using Pal.Gameplay.Interaction;

namespace Pal.Rpg.Demo.Interaction;

/// <summary>
/// Immutable scene validation report returned by <see cref="SceneInteractionHost.ValidateScene"/>.
/// </summary>
public sealed class SceneInteractionValidationReport
{
    public static SceneInteractionValidationReport Empty { get; } = new(
        diagnostics: [],
        inspectedNodeCount: 0,
        validNodeCount: 0,
        invalidNodeCount: 0);

    public SceneInteractionValidationReport(
        IEnumerable<SceneInteractionDiagnostic>? diagnostics,
        int inspectedNodeCount,
        int validNodeCount,
        int invalidNodeCount)
    {
        if (inspectedNodeCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(inspectedNodeCount), inspectedNodeCount, "InspectedNodeCount cannot be negative.");
        }

        if (validNodeCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(validNodeCount), validNodeCount, "ValidNodeCount cannot be negative.");
        }

        if (invalidNodeCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(invalidNodeCount), invalidNodeCount, "InvalidNodeCount cannot be negative.");
        }

        var copied = CopyDiagnostics(diagnostics);
        Diagnostics = copied.Length == 0
            ? ReadOnlyCollection<SceneInteractionDiagnostic>.Empty
            : Array.AsReadOnly(copied);

        InspectedNodeCount = inspectedNodeCount;
        ValidNodeCount = validNodeCount;
        InvalidNodeCount = invalidNodeCount;

        int errors = 0;
        int warnings = 0;
        for (int i = 0; i < copied.Length; i++)
        {
            switch (copied[i].Severity)
            {
                case InteractionValidationSeverity.Error:
                    errors++;
                    break;
                case InteractionValidationSeverity.Warning:
                    warnings++;
                    break;
            }
        }

        ErrorCount = errors;
        WarningCount = warnings;
    }

    public IReadOnlyList<SceneInteractionDiagnostic> Diagnostics { get; }

    public int InspectedNodeCount { get; }

    public int ValidNodeCount { get; }

    public int InvalidNodeCount { get; }

    public int ErrorCount { get; }

    public int WarningCount { get; }

    public bool IsValid => ErrorCount == 0;

    private static SceneInteractionDiagnostic[] CopyDiagnostics(IEnumerable<SceneInteractionDiagnostic>? diagnostics)
    {
        if (diagnostics is null)
        {
            return [];
        }

        var list = new List<SceneInteractionDiagnostic>();
        int index = 0;
        foreach (SceneInteractionDiagnostic entry in diagnostics)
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
