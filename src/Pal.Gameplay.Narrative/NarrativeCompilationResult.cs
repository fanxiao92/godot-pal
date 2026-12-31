using System.Collections.ObjectModel;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Result of pure in-memory narrative batch compilation.
/// </summary>
public sealed class NarrativeCompilationResult
{
    public NarrativeCompilationResult(
        CompiledNarrativeBundle? bundle,
        IEnumerable<NarrativeDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);

        var diagArray = diagnostics.ToArray();
        Diagnostics = new ReadOnlyCollection<NarrativeDiagnostic>(diagArray);
        HasErrors = diagArray.Any(static d => d.Severity == NarrativeDiagnosticSeverity.Error);
        Bundle = HasErrors ? null : bundle;
    }

    public bool IsSuccess => Bundle is not null && !HasErrors;

    public bool HasErrors { get; }

    public CompiledNarrativeBundle? Bundle { get; }

    public IReadOnlyList<NarrativeDiagnostic> Diagnostics { get; }
}
