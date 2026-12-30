#nullable enable
using System;
using System.Collections.Generic;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Pure-data Godot Resource describing periodic execution configuration attached to a
/// <see cref="EffectDurationType.Duration"/> or <see cref="EffectDurationType.Infinite"/> effect.
/// </summary>
[Tool]
[GlobalClass]
public partial class GasPeriodicModificationResource : Resource
{
    [Export]
    public int PeriodSteps { get; set; }

    [Export]
    public bool ExecutePeriodicOnApplication { get; set; }

    [Export]
    public global::Godot.Collections.Array<GasBaseValueChangeResource> Changes { get; set; } = new();

    /// <summary>
    /// Converts this resource into an immutable pure .NET <see cref="EffectPeriodicSpec"/>.
    /// </summary>
    public EffectPeriodicSpec ToSpec()
    {
        global::Godot.Collections.Array<GasBaseValueChangeResource>? entries = Changes;
        if (entries is null || entries.Count == 0)
        {
            return new EffectPeriodicSpec(
                PeriodSteps,
                Array.Empty<EffectBaseValueChange>(),
                ExecutePeriodicOnApplication);
        }

        var changes = new List<EffectBaseValueChange>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            GasBaseValueChangeResource? entry = entries[i];
            if (entry is null)
            {
                throw new InvalidOperationException(
                    $"GasPeriodicModificationResource.Changes[{i}] cannot be null.");
            }

            changes.Add(entry.ToSpec());
        }

        return new EffectPeriodicSpec(PeriodSteps, changes, ExecutePeriodicOnApplication);
    }
}
