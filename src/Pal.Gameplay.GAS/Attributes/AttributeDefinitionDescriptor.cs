namespace Pal.Gameplay.GAS;

/// <summary>
/// Unvalidated immutable raw schema entry for an attribute definition, used by offline/static
/// validators and tooling to report all configuration errors without throwing on first invalid field.
/// </summary>
public sealed record AttributeDefinitionDescriptor(
    string? AttributeId,
    double DefaultBaseValue = 0.0,
    double? MinValue = null,
    double? MaxValue = null,
    string? MaxAttributeId = null,
    bool ClampBaseValue = false);