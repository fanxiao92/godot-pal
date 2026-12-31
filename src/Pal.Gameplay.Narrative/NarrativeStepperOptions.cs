namespace Pal.Gameplay.Narrative;

/// <summary>
/// Pure read-only query handler supplied by the host to answer Yarn expression function calls.
/// Must not re-entrantly invoke mutating methods on <see cref="NarrativeStepper"/>.
/// </summary>
public delegate NarrativeValue NarrativeQueryHandler(IReadOnlyList<NarrativeValue> arguments);

/// <summary>
/// Configuration options for constructing a <see cref="NarrativeStepper"/>.
/// </summary>
public sealed class NarrativeStepperOptions
{
    /// <summary>
    /// Optional explicit schema registry override. When <see langword="null"/>, <see cref="CompiledNarrativeBundle.Schema"/> is used.
    /// </summary>
    public NarrativeSchemaRegistry? Schema { get; init; }

    /// <summary>
    /// Optional initial in-memory Yarn variable values and runtime-resolved dynamic binding values (keys must start with <c>$</c>).
    /// </summary>
    public IReadOnlyDictionary<string, NarrativeValue>? InitialVariables { get; init; }

    /// <summary>
    /// Optional host read-only query handlers keyed by query function name (ordinal match).
    /// </summary>
    public IReadOnlyDictionary<string, NarrativeQueryHandler>? QueryHandlers { get; init; }

    /// <summary>
    /// BCP-47 locale code passed to Yarn's <c>LineParser</c> for markup formatting (defaults to <c>"en"</c>).
    /// </summary>
    public string LocaleCode { get; init; } = "en";

    /// <summary>
    /// Explicitly injected policy controlling how missing or invalid runtime-resolved dynamic bindings are handled
    /// (defaults to <see cref="NarrativeDynamicBindingFailurePolicy.FailLoud"/>).
    /// </summary>
    public NarrativeDynamicBindingFailurePolicy DynamicBindingFailurePolicy { get; init; } =
        NarrativeDynamicBindingFailurePolicy.FailLoud;

    /// <summary>
    /// Optional read-only runtime reference catalog used to validate resolved <see cref="NarrativeReferenceDomainId"/>
    /// dynamic binding values against live global or header-scoped reference IDs.
    /// </summary>
    public IReferenceCatalog? ReferenceCatalog { get; init; }
}
