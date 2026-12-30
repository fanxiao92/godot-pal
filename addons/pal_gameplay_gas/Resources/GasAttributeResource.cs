#nullable enable
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Pure-data Godot Resource describing a single GAS attribute definition with explicit
/// opt-in toggles for optional minimum and maximum bounds.
/// </summary>
[Tool]
[GlobalClass]
public partial class GasAttributeResource : Resource
{
    [Export]
    public string AttributeId { get; set; } = string.Empty;

    [Export]
    public double DefaultBaseValue { get; set; }

    [Export]
    public bool HasMinValue { get; set; }

    [Export]
    public double MinValue { get; set; }

    [Export]
    public bool HasMaxValue { get; set; }

    [Export]
    public double MaxValue { get; set; }

    [Export]
    public string MaxAttributeId { get; set; } = string.Empty;

    [Export]
    public bool ClampBaseValue { get; set; }

    /// <summary>
    /// Converts this resource into a non-throwing <see cref="AttributeDefinitionDescriptor"/>
    /// suitable for static validation and schema construction.
    /// </summary>
    public AttributeDefinitionDescriptor ToDescriptor()
    {
        return new AttributeDefinitionDescriptor(
            AttributeId: AttributeId,
            DefaultBaseValue: DefaultBaseValue,
            MinValue: HasMinValue ? MinValue : null,
            MaxValue: HasMaxValue ? MaxValue : null,
            MaxAttributeId: string.IsNullOrEmpty(MaxAttributeId) ? null : MaxAttributeId,
            ClampBaseValue: ClampBaseValue);
    }

    /// <summary>
    /// Converts this resource into an immutable pure .NET <see cref="AttributeDefinition"/>.
    /// </summary>
    public AttributeDefinition ToSpec()
    {
        return new AttributeDefinition(
            attributeId: AttributeId,
            defaultBaseValue: DefaultBaseValue,
            minValue: HasMinValue ? MinValue : null,
            maxValue: HasMaxValue ? MaxValue : null,
            maxAttributeId: string.IsNullOrEmpty(MaxAttributeId) ? null : MaxAttributeId,
            clampBaseValue: ClampBaseValue);
    }
}
