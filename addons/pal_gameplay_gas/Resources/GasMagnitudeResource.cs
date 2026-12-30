#nullable enable
using System;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Godot-friendly zero-based mode selector for <see cref="GasMagnitudeResource"/>.
/// </summary>
public enum GasMagnitudeMode
{
    Constant = 0,
    Parameter = 1,
}

/// <summary>
/// Pure-data Godot Resource representing an <see cref="EffectMagnitude"/> supporting either
/// a fixed finite numeric constant or a caller-supplied named parameter key (with an optional
/// explicit default value toggle).
/// </summary>
[Tool]
[GlobalClass]
public partial class GasMagnitudeResource : Resource
{
    [Export]
    public GasMagnitudeMode Mode { get; set; }

    [Export]
    public double ConstantValue { get; set; }

    [Export]
    public string ParameterKey { get; set; } = string.Empty;

    [Export]
    public bool HasDefaultValue { get; set; }

    [Export]
    public double DefaultValue { get; set; }

    /// <summary>
    /// Converts this resource into an immutable pure .NET <see cref="EffectMagnitude"/>.
    /// </summary>
    public EffectMagnitude ToSpec()
    {
        return Mode switch
        {
            GasMagnitudeMode.Constant => EffectMagnitude.Constant(ConstantValue),
            GasMagnitudeMode.Parameter => EffectMagnitude.FromParameter(
                ParameterKey,
                HasDefaultValue ? DefaultValue : null),
            _ => throw new InvalidOperationException($"Unsupported GasMagnitudeMode value '{(int)Mode}'."),
        };
    }
}
