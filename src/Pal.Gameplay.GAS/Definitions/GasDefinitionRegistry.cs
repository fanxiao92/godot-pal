using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Strictly instance-scoped, immutable read-only registry indexing <see cref="EffectDefinition"/>
/// and <see cref="AbilityDefinition"/> entries by <see cref="StringComparer.OrdinalIgnoreCase"/>.
/// Contains zero global or static mutable state and can be safely shared across multiple holders.
/// </summary>
public sealed class GasDefinitionRegistry
{
    private readonly EffectDefinition[] _effects;
    private readonly AbilityDefinition[] _abilities;
    private readonly Dictionary<string, EffectDefinition> _effectsById;
    private readonly Dictionary<string, AbilityDefinition> _abilitiesById;

    public GasDefinitionRegistry(
        IEnumerable<EffectDefinition>? effects = null,
        IEnumerable<AbilityDefinition>? abilities = null)
    {
        if (!TryBuild(effects, abilities, out var built, out var errorMessage, out var paramName, out _))
        {
            throw new ArgumentException(errorMessage, paramName);
        }

        _effects = built.Effects;
        _abilities = built.Abilities;
        _effectsById = built.EffectsById;
        _abilitiesById = built.AbilitiesById;
        Effects = WrapReadOnly(_effects);
        Abilities = WrapReadOnly(_abilities);
    }

    private GasDefinitionRegistry(BuiltRegistry built)
    {
        _effects = built.Effects;
        _abilities = built.Abilities;
        _effectsById = built.EffectsById;
        _abilitiesById = built.AbilitiesById;
        Effects = WrapReadOnly(_effects);
        Abilities = WrapReadOnly(_abilities);
    }

    public static GasDefinitionRegistry Empty { get; } = new();

    public int EffectCount => _effects.Length;

    public int AbilityCount => _abilities.Length;

    public IReadOnlyList<EffectDefinition> Effects { get; }

    public IReadOnlyList<AbilityDefinition> Abilities { get; }

    public bool ContainsEffect(string? effectId)
        => !string.IsNullOrWhiteSpace(effectId) && _effectsById.ContainsKey(effectId);

    public bool TryGetEffect(string? effectId, [NotNullWhen(true)] out EffectDefinition? definition)
    {
        if (string.IsNullOrWhiteSpace(effectId))
        {
            definition = null;
            return false;
        }

        return _effectsById.TryGetValue(effectId, out definition);
    }

    public EffectDefinition GetEffect(string effectId)
    {
        if (TryGetEffect(effectId, out var definition))
        {
            return definition;
        }

        throw new KeyNotFoundException($"Effect '{effectId}' is not registered in this GasDefinitionRegistry.");
    }

    public bool ContainsAbility(string? abilityId)
        => !string.IsNullOrWhiteSpace(abilityId) && _abilitiesById.ContainsKey(abilityId);

    public bool TryGetAbility(string? abilityId, [NotNullWhen(true)] out AbilityDefinition? definition)
    {
        if (string.IsNullOrWhiteSpace(abilityId))
        {
            definition = null;
            return false;
        }

        return _abilitiesById.TryGetValue(abilityId, out definition);
    }

    public AbilityDefinition GetAbility(string abilityId)
    {
        if (TryGetAbility(abilityId, out var definition))
        {
            return definition;
        }

        throw new KeyNotFoundException($"Ability '{abilityId}' is not registered in this GasDefinitionRegistry.");
    }

    /// <summary>
    /// Runs offline/static validation on all registered effect and ability definitions without
    /// requiring Godot Editor. Omitting <paramref name="attributes"/> or <paramref name="tagCatalog"/>
    /// marks the resulting report as <see cref="GasValidationStatus.Unverified"/> (unless errors are present).
    /// </summary>
    public GasValidationReport Validate(
        AttributeSetDefinition? attributes = null,
        GameplayTagCatalog? tagCatalog = null)
        => GasDefinitionValidator.Validate(this, attributes, tagCatalog);

    public static bool TryCreate(
        IEnumerable<EffectDefinition>? effects,
        IEnumerable<AbilityDefinition>? abilities,
        [NotNullWhen(true)] out GasDefinitionRegistry? registry,
        out GasResult result)
    {
        if (!TryBuild(effects, abilities, out var built, out var errorMessage, out _, out var failureReason))
        {
            registry = null;
            result = GasResult.Failure(failureReason, errorMessage);
            return false;
        }

        registry = new GasDefinitionRegistry(built);
        result = GasResult.Success();
        return true;
    }

    private static bool TryBuild(
        IEnumerable<EffectDefinition>? effects,
        IEnumerable<AbilityDefinition>? abilities,
        out BuiltRegistry built,
        out string errorMessage,
        out string paramName,
        out GasFailureReason failureReason)
    {
        var effectList = new List<EffectDefinition>();
        var effectsById = new Dictionary<string, EffectDefinition>(StringComparer.OrdinalIgnoreCase);

        if (effects is not null)
        {
            var index = 0;
            foreach (var effect in effects)
            {
                if (effect is null)
                {
                    built = default;
                    errorMessage = $"Effect definition at index {index} cannot be null.";
                    paramName = nameof(effects);
                    failureReason = GasFailureReason.InvalidDefinition;
                    return false;
                }

                if (effectsById.TryGetValue(effect.EffectId, out var existing))
                {
                    built = default;
                    errorMessage = $"Duplicate EffectId '{effect.EffectId}' conflicts with earlier registration '{existing.EffectId}' (OrdinalIgnoreCase).";
                    paramName = nameof(effects);
                    failureReason = GasFailureReason.DuplicateDefinition;
                    return false;
                }

                effectsById.Add(effect.EffectId, effect);
                effectList.Add(effect);
                index++;
            }
        }

        var abilityList = new List<AbilityDefinition>();
        var abilitiesById = new Dictionary<string, AbilityDefinition>(StringComparer.OrdinalIgnoreCase);

        if (abilities is not null)
        {
            var index = 0;
            foreach (var ability in abilities)
            {
                if (ability is null)
                {
                    built = default;
                    errorMessage = $"Ability definition at index {index} cannot be null.";
                    paramName = nameof(abilities);
                    failureReason = GasFailureReason.InvalidDefinition;
                    return false;
                }

                if (abilitiesById.TryGetValue(ability.AbilityId, out var existing))
                {
                    built = default;
                    errorMessage = $"Duplicate AbilityId '{ability.AbilityId}' conflicts with earlier registration '{existing.AbilityId}' (OrdinalIgnoreCase).";
                    paramName = nameof(abilities);
                    failureReason = GasFailureReason.DuplicateDefinition;
                    return false;
                }

                abilitiesById.Add(ability.AbilityId, ability);
                abilityList.Add(ability);
                index++;
            }
        }

        built = new BuiltRegistry(
            effectList.Count == 0 ? [] : effectList.ToArray(),
            abilityList.Count == 0 ? [] : abilityList.ToArray(),
            effectsById,
            abilitiesById);
        errorMessage = string.Empty;
        paramName = string.Empty;
        failureReason = GasFailureReason.None;
        return true;
    }

    private static IReadOnlyList<T> WrapReadOnly<T>(T[] items)
        => items.Length == 0 ? ReadOnlyCollection<T>.Empty : Array.AsReadOnly(items);

    private readonly record struct BuiltRegistry(
        EffectDefinition[] Effects,
        AbilityDefinition[] Abilities,
        Dictionary<string, EffectDefinition> EffectsById,
        Dictionary<string, AbilityDefinition> AbilitiesById);
}
