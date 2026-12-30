#nullable enable
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Immutable structured diagnostic emitted by <see cref="GasResourceValidator"/>,
/// locating a validation issue down to its exact <c>.tres</c> <see cref="ResourcePath"/>,
/// loaded <see cref="Resource"/> reference (when loadable), logical <see cref="TargetId"/>,
/// and property <see cref="FieldPath"/>.
/// </summary>
public sealed record GasResourceValidationDiagnostic(
    GasValidationSeverity Severity,
    string Code,
    string ResourcePath,
    Resource? Resource,
    string TargetId,
    string FieldPath,
    string Message);
