#nullable enable
using System;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Pure-data Godot Resource describing an ongoing attribute modifier attached to a
/// <see cref="EffectDurationType.Duration"/> or <see cref="EffectDurationType.Infinite"/> effect.
/// </summary>
[Tool]
[GlobalClass]
public partial class GasEffectModifierResource : Resource
{
    [Export]
    public string AttributeId { get; set; } = string.Empty;

    [Export]
    public AttributeModifierOp Operation { get; set; }

    [Export]
    public GasMagnitudeResource? Magnitude { get; set; }

    [Export]
    public int Priority { get; set; }

    /// <summary>
    /// Converts this resource into an immutable pure .NET <see cref="EffectModifierSpec"/>.
    /// </summary>
    public EffectModifierSpec ToSpec()
    {
        if (Magnitude is null)
        {
            throw new InvalidOperationException(
                $"GasEffectModifierResource for attribute '{AttributeId}' requires a non-null Magnitude.");
        }

        return new EffectModifierSpec(AttributeId, Operation, Magnitude.ToSpec(), Priority);
    }
}
