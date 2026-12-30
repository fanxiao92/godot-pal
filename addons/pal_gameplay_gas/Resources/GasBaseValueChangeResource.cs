#nullable enable
using System;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Pure-data Godot Resource describing a permanent <c>BaseValue</c> change executed by an
/// <see cref="EffectDurationType.Instant"/> effect or a periodic trigger on a sustained effect.
/// </summary>
[Tool]
[GlobalClass]
public partial class GasBaseValueChangeResource : Resource
{
    [Export]
    public string AttributeId { get; set; } = string.Empty;

    [Export]
    public AttributeModifierOp Operation { get; set; }

    [Export]
    public GasMagnitudeResource? Magnitude { get; set; }

    /// <summary>
    /// Converts this resource into an immutable pure .NET <see cref="EffectBaseValueChange"/>.
    /// </summary>
    public EffectBaseValueChange ToSpec()
    {
        if (Magnitude is null)
        {
            throw new InvalidOperationException(
                $"GasBaseValueChangeResource for attribute '{AttributeId}' requires a non-null Magnitude.");
        }

        return new EffectBaseValueChange(AttributeId, Magnitude.ToSpec(), Operation);
    }
}
