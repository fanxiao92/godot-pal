using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Pal.Gameplay.TableData.Generated;
using Pal.Gameplay.TableData.Generated.rpg;

namespace Pal.Gameplay.TableData;

/// <summary>
/// Immutable, read-only Character Progression Profile covering contiguous levels <c>1..MaxLevel</c>.
/// </summary>
public sealed record CharacterProgressionProfileSpec(
    string CharacterId,
    string NameKey,
    int MaxLevel,
    IReadOnlyList<CharacterGrowthSpec> Levels)
{
    public CharacterGrowthSpec GetLevel(int level)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(level, 0);
        if (level > MaxLevel)
        {
            throw new KeyNotFoundException(
                $"Level {level} exceeds MaxLevel {MaxLevel} for character '{CharacterId}'.");
        }

        return Levels[level - 1];
    }

    public bool TryGetLevel(int level, [NotNullWhen(true)] out CharacterGrowthSpec? growth)
    {
        if (level <= 0 || level > MaxLevel)
        {
            growth = null;
            return false;
        }

        growth = Levels[level - 1];
        return true;
    }
}

/// <summary>Immutable, read-only catalog of all validated Character Progression Profiles.</summary>
public sealed class CharacterProgressionCatalogSpec
{
    internal CharacterProgressionCatalogSpec(
        ReadOnlyDictionary<string, CharacterProgressionProfileSpec> profiles,
        ReadOnlyCollection<string> characterIds)
    {
        Profiles = profiles;
        CharacterIds = characterIds;
    }

    public IReadOnlyDictionary<string, CharacterProgressionProfileSpec> Profiles { get; }

    public IReadOnlyList<string> CharacterIds { get; }

    public CharacterProgressionProfileSpec GetProfile(string characterId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterId);
        if (!Profiles.TryGetValue(characterId, out CharacterProgressionProfileSpec? profile))
        {
            throw new KeyNotFoundException(
                $"Character '{characterId}' has no progression profile in rpg.TbCharacterGrowth.");
        }

        return profile;
    }

    public bool TryGetProfile(string characterId, [NotNullWhen(true)] out CharacterProgressionProfileSpec? profile)
    {
        if (string.IsNullOrWhiteSpace(characterId))
        {
            profile = null;
            return false;
        }

        return Profiles.TryGetValue(characterId, out profile);
    }
}

internal static class CharacterProgressionMapper
{
    internal readonly record struct BuiltProgressionData(
        ReadOnlyCollection<CharacterGrowthSpec> AllRows,
        ReadOnlyDictionary<(string CharacterId, int Level), CharacterGrowthSpec> ByKey,
        ReadOnlyDictionary<string, IReadOnlyList<CharacterGrowthSpec>> Curves,
        CharacterProgressionCatalogSpec Catalog);

    public static void Validate(Tables tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        _ = ValidateAndBuild(tables);
    }

    public static CharacterProgressionCatalogSpec ToSpec(Tables tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        return ValidateAndBuild(tables).Catalog;
    }

    public static BuiltProgressionData ValidateAndBuild(Tables tables)
    {
        var allGrowth = new List<CharacterGrowthSpec>(tables.TbCharacterGrowth.DataList.Count);
        var growthByKey = new Dictionary<(string CharacterId, int Level), CharacterGrowthSpec>(tables.TbCharacterGrowth.DataList.Count);
        var curvesRaw = new Dictionary<string, List<CharacterGrowthSpec>>(StringComparer.Ordinal);

        foreach (CharacterGrowthRow row in tables.TbCharacterGrowth.DataList)
        {
            if (string.IsNullOrWhiteSpace(row.CharacterId))
            {
                throw new TableDataLoadException("rpg.TbCharacterGrowth contains a row with an empty or whitespace character_id.");
            }

            string scope = $"rpg.TbCharacterGrowth['{row.CharacterId}', {row.Level}]";

            if (string.IsNullOrWhiteSpace(row.CharacterNameKey) || row.CharacterNameKey_Ref is null)
            {
                throw new TableDataLoadException(
                    $"{scope}.character_name_key '{row.CharacterNameKey}' does not resolve in l10n.TbText.");
            }

            TableDataValidation.ValidateIntRange(scope, "level", row.Level, 1, 99);
            TableDataValidation.ValidateIntRange(scope, "exp_to_next", row.ExpToNext, 0, 9999999);
            TableDataValidation.ValidateIntRange(scope, "max_hp", row.MaxHp, 1, 99999);
            TableDataValidation.ValidateIntRange(scope, "max_mp", row.MaxMp, 0, 99999);
            TableDataValidation.ValidateIntRange(scope, "attack", row.Attack, 1, 9999);
            TableDataValidation.ValidateIntRange(scope, "magic_power", row.MagicPower, 0, 9999);
            TableDataValidation.ValidateIntRange(scope, "defense", row.Defense, 0, 9999);
            TableDataValidation.ValidateIntRange(scope, "dexterity", row.Dexterity, 1, 9999);
            TableDataValidation.ValidateIntRange(scope, "flee_rate", row.FleeRate, 0, 9999);

            var unlockAbilities = new List<string>(row.UnlockAbilityIds?.Count ?? 0);
            if (row.UnlockAbilityIds is not null)
            {
                foreach (string abilityId in row.UnlockAbilityIds)
                {
                    if (string.IsNullOrWhiteSpace(abilityId) || tables.TbAbility.GetOrDefault(abilityId) is null)
                    {
                        throw new TableDataLoadException(
                            $"{scope}.unlock_ability_ids contains unresolved ability '{abilityId}'.");
                    }

                    unlockAbilities.Add(abilityId);
                }
            }

            var baseAttributes = new Dictionary<string, double>(7, StringComparer.Ordinal)
            {
                [CharacterGrowthAttributeIds.MaxHp] = row.MaxHp,
                [CharacterGrowthAttributeIds.MaxMp] = row.MaxMp,
                [CharacterGrowthAttributeIds.Attack] = row.Attack,
                [CharacterGrowthAttributeIds.MagicPower] = row.MagicPower,
                [CharacterGrowthAttributeIds.Defense] = row.Defense,
                [CharacterGrowthAttributeIds.Dexterity] = row.Dexterity,
                [CharacterGrowthAttributeIds.FleeRate] = row.FleeRate,
            };

            var spec = new CharacterGrowthSpec(
                row.CharacterId,
                row.CharacterNameKey,
                row.Level,
                row.ExpToNext,
                row.MaxHp,
                row.MaxMp,
                row.Attack,
                row.MagicPower,
                row.Defense,
                row.Dexterity,
                row.FleeRate,
                new ReadOnlyCollection<string>(unlockAbilities.ToArray()),
                new ReadOnlyDictionary<string, double>(baseAttributes));

            if (!growthByKey.TryAdd((row.CharacterId, row.Level), spec))
            {
                throw new TableDataLoadException(
                    $"rpg.TbCharacterGrowth contains duplicate composite key ('{row.CharacterId}', {row.Level}).");
            }

            allGrowth.Add(spec);
            if (!curvesRaw.TryGetValue(row.CharacterId, out List<CharacterGrowthSpec>? curve))
            {
                curve = [];
                curvesRaw.Add(row.CharacterId, curve);
            }

            curve.Add(spec);
        }

        var curves = new Dictionary<string, IReadOnlyList<CharacterGrowthSpec>>(curvesRaw.Count, StringComparer.Ordinal);
        var profiles = new Dictionary<string, CharacterProgressionProfileSpec>(curvesRaw.Count, StringComparer.Ordinal);
        var characterIds = curvesRaw.Keys.OrderBy(static id => id, StringComparer.Ordinal).ToArray();

        foreach (string characterId in characterIds)
        {
            List<CharacterGrowthSpec> curve = curvesRaw[characterId];
            curve.Sort(static (left, right) => left.Level.CompareTo(right.Level));

            string expectedNameKey = curve[0].CharacterNameKey;
            int maxLevel = curve.Count;

            for (int i = 0; i < curve.Count; i++)
            {
                CharacterGrowthSpec entry = curve[i];
                int expectedLevel = i + 1;
                if (entry.Level != expectedLevel)
                {
                    throw new TableDataLoadException(
                        $"rpg.TbCharacterGrowth['{characterId}'] levels must be contiguous 1..MaxLevel (expected level {expectedLevel}, got {entry.Level}).");
                }

                if (!string.Equals(entry.CharacterNameKey, expectedNameKey, StringComparison.Ordinal))
                {
                    throw new TableDataLoadException(
                        $"rpg.TbCharacterGrowth['{characterId}', {entry.Level}].character_name_key '{entry.CharacterNameKey}' conflicts with level 1 key '{expectedNameKey}'.");
                }

                bool isMaxLevel = entry.Level == maxLevel;
                if (!isMaxLevel && entry.ExpToNext <= 0)
                {
                    throw new TableDataLoadException(
                        $"rpg.TbCharacterGrowth['{characterId}', {entry.Level}].exp_to_next must be > 0 before MaxLevel {maxLevel} (got {entry.ExpToNext}).");
                }

                if (isMaxLevel && entry.ExpToNext != 0)
                {
                    throw new TableDataLoadException(
                        $"rpg.TbCharacterGrowth['{characterId}', {entry.Level}].exp_to_next must be 0 at MaxLevel {maxLevel} (got {entry.ExpToNext}).");
                }
            }

            var readonlyCurve = new ReadOnlyCollection<CharacterGrowthSpec>(curve.ToArray());
            curves.Add(characterId, readonlyCurve);
            profiles.Add(characterId, new CharacterProgressionProfileSpec(characterId, expectedNameKey, maxLevel, readonlyCurve));
        }

        var catalog = new CharacterProgressionCatalogSpec(
            new ReadOnlyDictionary<string, CharacterProgressionProfileSpec>(profiles),
            new ReadOnlyCollection<string>(characterIds));

        return new BuiltProgressionData(
            new ReadOnlyCollection<CharacterGrowthSpec>(allGrowth.ToArray()),
            new ReadOnlyDictionary<(string CharacterId, int Level), CharacterGrowthSpec>(growthByKey),
            new ReadOnlyDictionary<string, IReadOnlyList<CharacterGrowthSpec>>(curves),
            catalog);
    }
}
