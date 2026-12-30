#nullable enable
using System;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Pure-data Godot Resource mapping strictly 1:1 to pure .NET <see cref="AbilityDefinition"/>.
/// Contains zero game-specific faction/targeting fields and zero serialized executable scripts;
/// game-side C# execution callbacks are bound externally via <c>executorResolver</c> during
/// <see cref="ToSpec"/>.
/// </summary>
[Tool]
[GlobalClass]
public partial class GasAbilityResource : Resource
{
    [Export]
    public string AbilityId { get; set; } = string.Empty;

    [Export]
    public GasTagQueryResource? ActivationQuery { get; set; }

    [Export]
    public global::Godot.Collections.Array<GasAbilityCostResource> Costs { get; set; } = new();

    [Export]
    public GasEffectResource? CooldownEffect { get; set; }

    [Export]
    public global::Godot.Collections.Array<GasEffectResource> SelfEffects { get; set; } = new();

    [Export]
    public global::Godot.Collections.Array<GasEffectResource> TargetEffects { get; set; } = new();

    /// <summary>
    /// Resolves the logical ability ID without mutating this resource: explicit non-empty
    /// <see cref="AbilityId"/> takes precedence; empty falls back to the filename stem.
    /// </summary>
    public string ResolveAbilityId(string? resourcePathOverride = null)
        => GasConfigDirectoryLayout.ResolveIdWithFilenameFallback(AbilityId, resourcePathOverride, ResourcePath);

    /// <summary>
    /// Converts this resource into an immutable pure .NET <see cref="AbilityDefinition"/>
    /// without mutating any exported fields.
    /// </summary>
    public AbilityDefinition ToSpec(
        Func<string, AbilityExecutionCallback?>? executorResolver = null,
        string? resourcePathOverride = null)
    {
        string resolvedAbilityId = ResolveAbilityId(resourcePathOverride);
        GameplayTagQuery? activationQuery = ActivationQuery?.ToSpec();
        AbilityCost[] costs = ConvertCosts(Costs);
        string? cooldownEffectId = CooldownEffect is null
            ? null
            : ResolveReferencedEffectId(CooldownEffect, nameof(CooldownEffect));
        string[] selfEffectIds = ConvertEffectReferences(SelfEffects, nameof(SelfEffects));
        string[] targetEffectIds = ConvertEffectReferences(TargetEffects, nameof(TargetEffects));
        AbilityExecutionCallback? customExecution = executorResolver?.Invoke(resolvedAbilityId);

        return new AbilityDefinition(
            abilityId: resolvedAbilityId,
            activationQuery: activationQuery,
            costs: costs,
            cooldownEffectId: cooldownEffectId,
            selfEffects: selfEffectIds,
            targetEffects: targetEffectIds,
            customExecution: customExecution);
    }

    private static AbilityCost[] ConvertCosts(global::Godot.Collections.Array<GasAbilityCostResource>? entries)
    {
        if (entries is null || entries.Count == 0)
        {
            return Array.Empty<AbilityCost>();
        }

        var result = new AbilityCost[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            GasAbilityCostResource? entry = entries[i];
            if (entry is null)
            {
                throw new InvalidOperationException($"GasAbilityResource.Costs[{i}] cannot be null.");
            }

            result[i] = entry.ToSpec();
        }

        return result;
    }

    private static string[] ConvertEffectReferences(
        global::Godot.Collections.Array<GasEffectResource>? entries,
        string fieldName)
    {
        if (entries is null || entries.Count == 0)
        {
            return Array.Empty<string>();
        }

        var result = new string[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            GasEffectResource? entry = entries[i];
            if (entry is null)
            {
                throw new InvalidOperationException($"GasAbilityResource.{fieldName}[{i}] cannot be null.");
            }

            result[i] = ResolveReferencedEffectId(entry, $"{fieldName}[{i}]");
        }

        return result;
    }

    private static string ResolveReferencedEffectId(GasEffectResource effect, string fieldPath)
    {
        string resolvedId = effect.ResolveEffectId();
        if (string.IsNullOrEmpty(resolvedId))
        {
            throw new InvalidOperationException(
                $"GasAbilityResource.{fieldPath} references a GasEffectResource with an empty EffectId and no ResourcePath.");
        }

        return resolvedId;
    }
}
