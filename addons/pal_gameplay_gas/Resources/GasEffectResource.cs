#nullable enable
using System;
using System.Collections.Generic;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Pure-data Godot Resource mapping 1:1 to pure .NET <see cref="EffectDefinition"/>.
/// Supports explicit <see cref="EffectId"/> with automatic fallback to the resource filename stem
/// when left empty, and explicit opt-in switches for optional bounds such as <see cref="MaxStacks"/>.
/// </summary>
[Tool]
[GlobalClass]
public partial class GasEffectResource : Resource
{
    [Export]
    public string EffectId { get; set; } = string.Empty;

    [Export]
    public EffectDurationType DurationType { get; set; }

    [Export]
    public int DurationSteps { get; set; }

    [Export]
    public global::Godot.Collections.Array<string> EffectTags { get; set; } = new();

    [Export]
    public GasTagQueryResource? ApplicationQuery { get; set; }

    [Export]
    public global::Godot.Collections.Array<GasBaseValueChangeResource> InstantChanges { get; set; } = new();

    [Export]
    public global::Godot.Collections.Array<GasEffectModifierResource> Modifiers { get; set; } = new();

    [Export]
    public global::Godot.Collections.Array<string> GrantedTags { get; set; } = new();

    [Export]
    public GasTagQueryResource? ImmunityQuery { get; set; }

    [Export]
    public GasPeriodicModificationResource? Periodic { get; set; }

    [Export]
    public GasTagQueryResource? RemoveEffectsQuery { get; set; }

    [Export]
    public bool HasMaxStacks { get; set; }

    [Export]
    public int MaxStacks { get; set; }

    [Export]
    public bool RefreshDuration { get; set; }

    /// <summary>
    /// Resolves the logical effect ID without mutating this resource: explicit non-empty
    /// <see cref="EffectId"/> takes precedence; empty falls back to the filename stem.
    /// </summary>
    public string ResolveEffectId(string? resourcePathOverride = null)
        => GasConfigDirectoryLayout.ResolveIdWithFilenameFallback(EffectId, resourcePathOverride, ResourcePath);

    /// <summary>
    /// Converts this resource into an immutable pure .NET <see cref="EffectDefinition"/>
    /// without mutating any exported fields.
    /// </summary>
    public EffectDefinition ToSpec(string? resourcePathOverride = null)
    {
        string resolvedId = ResolveEffectId(resourcePathOverride);
        int? durationSteps = DurationType == EffectDurationType.Duration
            ? DurationSteps
            : (DurationSteps != 0 ? DurationSteps : null);

        GameplayTag[] effectTags = ParseTags(EffectTags, nameof(EffectTags));
        GameplayTagQuery? applicationQuery = ApplicationQuery?.ToSpec();
        EffectBaseValueChange[] instantChanges = ConvertInstantChanges(InstantChanges);
        EffectModifierSpec[] modifiers = ConvertModifiers(Modifiers);
        GameplayTag[] grantedTags = ParseTags(GrantedTags, nameof(GrantedTags));
        GameplayTagQuery? immunityQuery = ImmunityQuery?.ToSpec();
        EffectPeriodicSpec? periodic = Periodic?.ToSpec();
        GameplayTagQuery? removeEffectsQuery = RemoveEffectsQuery?.ToSpec();
        int? maxStacks = HasMaxStacks ? MaxStacks : null;

        return new EffectDefinition(
            effectId: resolvedId,
            durationType: DurationType,
            durationSteps: durationSteps,
            effectTags: effectTags,
            applicationQuery: applicationQuery,
            instantChanges: instantChanges,
            modifiers: modifiers,
            grantedTags: grantedTags,
            immunityQuery: immunityQuery,
            periodic: periodic,
            removeEffectsQuery: removeEffectsQuery,
            maxStacks: maxStacks,
            refreshDuration: RefreshDuration);
    }

    private static GameplayTag[] ParseTags(global::Godot.Collections.Array<string>? rawTags, string fieldName)
    {
        if (rawTags is null || rawTags.Count == 0)
        {
            return Array.Empty<GameplayTag>();
        }

        var result = new GameplayTag[rawTags.Count];
        for (int i = 0; i < rawTags.Count; i++)
        {
            string? raw = rawTags[i];
            if (!GameplayTag.TryParse(raw, out GameplayTag tag))
            {
                throw new InvalidOperationException(
                    $"Invalid gameplay tag '{raw ?? "<null>"}' at '{fieldName}[{i}]'.");
            }

            result[i] = tag;
        }

        return result;
    }

    private static EffectBaseValueChange[] ConvertInstantChanges(
        global::Godot.Collections.Array<GasBaseValueChangeResource>? entries)
    {
        if (entries is null || entries.Count == 0)
        {
            return Array.Empty<EffectBaseValueChange>();
        }

        var result = new EffectBaseValueChange[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            GasBaseValueChangeResource? entry = entries[i];
            if (entry is null)
            {
                throw new InvalidOperationException($"GasEffectResource.InstantChanges[{i}] cannot be null.");
            }

            result[i] = entry.ToSpec();
        }

        return result;
    }

    private static EffectModifierSpec[] ConvertModifiers(
        global::Godot.Collections.Array<GasEffectModifierResource>? entries)
    {
        if (entries is null || entries.Count == 0)
        {
            return Array.Empty<EffectModifierSpec>();
        }

        var result = new EffectModifierSpec[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            GasEffectModifierResource? entry = entries[i];
            if (entry is null)
            {
                throw new InvalidOperationException($"GasEffectResource.Modifiers[{i}] cannot be null.");
            }

            result[i] = entry.ToSpec();
        }

        return result;
    }
}
