#nullable enable
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Pure-data Godot Resource representing a single declarative attribute cost deducted from a
/// caster's <c>BaseValue</c> when activating an ability.
/// </summary>
[Tool]
[GlobalClass]
public partial class GasAbilityCostResource : Resource
{
    [Export]
    public string AttributeId { get; set; } = string.Empty;

    [Export]
    public double Amount { get; set; }

    /// <summary>
    /// Converts this resource into an immutable pure .NET <see cref="AbilityCost"/>.
    /// </summary>
    public AbilityCost ToSpec() => new(AttributeId, Amount);
}
