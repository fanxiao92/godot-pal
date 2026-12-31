using System.Collections.ObjectModel;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Demo.Runtime;

/// <summary>Structured fail-closed error codes returned by <see cref="CharacterProgressionController"/>.</summary>
public enum ProgressionFailureReason
{
    None = 0,
    UnknownCharacter = 1,
    LevelOutOfRange = 2,
    NegativeExperience = 3,
    InvalidExperience = 4,
    MissingAttributeDefinition = 5,
    MissingAbilityDefinition = 6,
    GasSyncFailed = 7,
}

/// <summary>Immutable progression state snapshot for deterministic persistence (#870).</summary>
public readonly record struct ProgressionStateSnapshot(
    string CharacterId,
    int Level,
    int CurrentExp);

/// <summary>Immutable result of a progression state transition or validation.</summary>
public sealed record ProgressionOperationResult(
    bool IsSuccess,
    ProgressionFailureReason FailureReason,
    string? FailureDetail,
    int PreviousLevel,
    int NewLevel,
    int PreviousExp,
    int NewExp,
    int ExperienceDelta,
    bool WasCappedAtMaxLevel,
    IReadOnlyList<string> GrantedAbilityIds,
    IReadOnlyList<string> RevokedAbilityIds)
{
    public bool IsFailure => !IsSuccess;

    public int LevelsGained => NewLevel > PreviousLevel ? NewLevel - PreviousLevel : 0;

    public static ProgressionOperationResult Success(
        int previousLevel,
        int newLevel,
        int previousExp,
        int newExp,
        int experienceDelta = 0,
        bool wasCappedAtMaxLevel = false,
        IReadOnlyList<string>? grantedAbilityIds = null,
        IReadOnlyList<string>? revokedAbilityIds = null) =>
        new(
            IsSuccess: true,
            FailureReason: ProgressionFailureReason.None,
            FailureDetail: null,
            PreviousLevel: previousLevel,
            NewLevel: newLevel,
            PreviousExp: previousExp,
            NewExp: newExp,
            ExperienceDelta: experienceDelta,
            WasCappedAtMaxLevel: wasCappedAtMaxLevel,
            GrantedAbilityIds: grantedAbilityIds ?? ReadOnlyCollection<string>.Empty,
            RevokedAbilityIds: revokedAbilityIds ?? ReadOnlyCollection<string>.Empty);

    public static ProgressionOperationResult Failure(
        ProgressionFailureReason reason,
        string? detail,
        int currentLevel,
        int currentExp,
        int experienceDelta = 0) =>
        new(
            IsSuccess: false,
            FailureReason: reason,
            FailureDetail: detail,
            PreviousLevel: currentLevel,
            NewLevel: currentLevel,
            PreviousExp: currentExp,
            NewExp: currentExp,
            ExperienceDelta: experienceDelta,
            WasCappedAtMaxLevel: false,
            GrantedAbilityIds: ReadOnlyCollection<string>.Empty,
            RevokedAbilityIds: ReadOnlyCollection<string>.Empty);
}

/// <summary>
/// Pure C# non-Node Character Progression Profile runtime driver synchronizing explicit
/// <c>(CharacterId, Level, CurrentExp)</c> state with a <see cref="Pal.Gameplay.GAS.AbilitySystem"/>.
/// Never overwrites current <c>HP</c>/<c>MP</c> base values and never auto-refills vitals on level-up.
/// </summary>
public sealed class CharacterProgressionController
{
    public const string ProgressionGrantCategory = "Progression";
    public const string RpgCharacterAttributeSetId = "rpg_character";
    public const string HpAttributeId = "HP";
    public const string MpAttributeId = "MP";

    public static readonly IReadOnlyList<string> GrowthAttributeOrder = Array.AsReadOnly(
    [
        CharacterGrowthAttributeIds.MaxHp,
        CharacterGrowthAttributeIds.MaxMp,
        CharacterGrowthAttributeIds.Attack,
        CharacterGrowthAttributeIds.MagicPower,
        CharacterGrowthAttributeIds.Defense,
        CharacterGrowthAttributeIds.Dexterity,
        CharacterGrowthAttributeIds.FleeRate,
    ]);

    private readonly CharacterProgressionCatalogSpec _catalog;
    private readonly AbilitySystem _abilitySystem;
    private CharacterProgressionProfileSpec _profile;
    private int _level;
    private int _currentExp;

    private CharacterProgressionController(
        CharacterProgressionCatalogSpec catalog,
        AbilitySystem abilitySystem,
        CharacterProgressionProfileSpec profile,
        int level,
        int currentExp)
    {
        _catalog = catalog;
        _abilitySystem = abilitySystem;
        _profile = profile;
        _level = level;
        _currentExp = currentExp;
    }

    public string CharacterId => _profile.CharacterId;

    public int Level => _level;

    public int MaxLevel => _profile.MaxLevel;

    public int CurrentExp => _currentExp;

    public int ExpToNextLevel => CurrentGrowth.ExpToNext;

    public bool IsMaxLevel => _level == _profile.MaxLevel;

    public CharacterProgressionCatalogSpec Catalog => _catalog;

    public CharacterProgressionProfileSpec Profile => _profile;

    public CharacterGrowthSpec CurrentGrowth => _profile.GetLevel(_level);

    public AbilitySystem AbilitySystem => _abilitySystem;

    public static GrantSource CreateLevelGrantSource(int level)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(level, 0);
        return new GrantSource($"level:{level}", ProgressionGrantCategory);
    }

    /// <summary>
    /// Fail-closed factory validating character, level, experience, required GAS attributes, and
    /// <c>1..initialLevel</c> unlock abilities before applying initial growth base values and grants
    /// inside a single <see cref="AbilitySystem.BeginBatch"/> window.
    /// </summary>
    public static bool TryCreate(
        CharacterProgressionCatalogSpec catalog,
        AbilitySystem abilitySystem,
        string characterId,
        out CharacterProgressionController? controller,
        out ProgressionOperationResult result,
        int initialLevel = 1,
        int initialExp = 0)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(abilitySystem);

        ProgressionOperationResult validation = ValidateStateForRestore(
            catalog,
            abilitySystem,
            characterId,
            initialLevel,
            initialExp,
            out CharacterProgressionProfileSpec? profile);

        if (validation.IsFailure || profile is null)
        {
            controller = null;
            result = validation;
            return false;
        }

        CharacterGrowthSpec initialGrowth = profile.GetLevel(initialLevel);
        if (!TrySyncGrowthAndGrantLevels(
                abilitySystem,
                profile,
                initialGrowth,
                fromLevelExclusive: 0,
                toLevelInclusive: initialLevel,
                out List<string> grantedAbilities,
                out string? syncError))
        {
            controller = null;
            result = ProgressionOperationResult.Failure(
                ProgressionFailureReason.GasSyncFailed,
                syncError,
                currentLevel: 0,
                currentExp: 0);
            return false;
        }

        controller = new CharacterProgressionController(catalog, abilitySystem, profile, initialLevel, initialExp);
        result = ProgressionOperationResult.Success(
            previousLevel: 0,
            newLevel: initialLevel,
            previousExp: 0,
            newExp: initialExp,
            wasCappedAtMaxLevel: initialLevel == profile.MaxLevel,
            grantedAbilityIds: Array.AsReadOnly(grantedAbilities.ToArray()));
        return true;
    }

    /// <summary>
    /// Adds experience points, supporting multi-level jumps in one call and max-level clamping
    /// (<c>CurrentExp = 0</c>). Rejects negative deltas or unregistered unlock abilities fail-closed.
    /// </summary>
    public ProgressionOperationResult AddExperience(int delta)
    {
        if (delta < 0)
        {
            return ProgressionOperationResult.Failure(
                ProgressionFailureReason.NegativeExperience,
                delta.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _level,
                _currentExp,
                experienceDelta: delta);
        }

        if (delta == 0)
        {
            return ProgressionOperationResult.Success(
                _level,
                _level,
                _currentExp,
                _currentExp,
                experienceDelta: 0,
                wasCappedAtMaxLevel: IsMaxLevel);
        }

        if (IsMaxLevel)
        {
            return ProgressionOperationResult.Success(
                _level,
                _level,
                previousExp: 0,
                newExp: 0,
                experienceDelta: delta,
                wasCappedAtMaxLevel: true);
        }

        int simulatedLevel = _level;
        int simulatedExp = _currentExp;
        long remaining = delta;

        while (simulatedLevel < MaxLevel)
        {
            int required = _profile.GetLevel(simulatedLevel).ExpToNext;
            long needed = (long)required - simulatedExp;
            if (remaining >= needed)
            {
                remaining -= needed;
                simulatedLevel++;
                simulatedExp = 0;
            }
            else
            {
                simulatedExp = (int)(simulatedExp + remaining);
                remaining = 0;
                break;
            }
        }

        bool cappedAtMax = simulatedLevel == MaxLevel;
        if (cappedAtMax)
        {
            simulatedExp = 0;
        }

        int previousLevel = _level;
        int previousExp = _currentExp;

        if (simulatedLevel == previousLevel)
        {
            _currentExp = simulatedExp;
            return ProgressionOperationResult.Success(
                previousLevel,
                _level,
                previousExp,
                _currentExp,
                experienceDelta: delta,
                wasCappedAtMaxLevel: false);
        }

        CharacterGrowthSpec targetGrowth = _profile.GetLevel(simulatedLevel);
        ProgressionOperationResult? preflightFailure = ValidateGrowthSyncTargets(
            _abilitySystem,
            _profile,
            targetGrowth,
            fromLevelExclusive: previousLevel,
            toLevelInclusive: simulatedLevel,
            currentLevel: previousLevel,
            currentExp: previousExp,
            experienceDelta: delta);
        if (preflightFailure is not null)
        {
            return preflightFailure;
        }

        if (!TrySyncGrowthAndGrantLevels(
                _abilitySystem,
                _profile,
                targetGrowth,
                fromLevelExclusive: previousLevel,
                toLevelInclusive: simulatedLevel,
                out List<string> grantedAbilities,
                out string? syncError))
        {
            return ProgressionOperationResult.Failure(
                ProgressionFailureReason.GasSyncFailed,
                syncError,
                previousLevel,
                previousExp,
                experienceDelta: delta);
        }

        _level = simulatedLevel;
        _currentExp = simulatedExp;

        return ProgressionOperationResult.Success(
            previousLevel,
            _level,
            previousExp,
            _currentExp,
            experienceDelta: delta,
            wasCappedAtMaxLevel: cappedAtMax,
            grantedAbilityIds: Array.AsReadOnly(grantedAbilities.ToArray()));
    }

    /// <summary>
    /// Directly sets character level within <c>1..MaxLevel</c>, resets <c>CurrentExp</c> to 0,
    /// rewrites growth base attributes in a single batch, and grants/revokes <c>Progression</c>
    /// abilities for crossed levels without overwriting <c>HP</c>/<c>MP</c>.
    /// </summary>
    public ProgressionOperationResult SetLevel(int targetLevel)
    {
        if (targetLevel < 1 || targetLevel > MaxLevel)
        {
            return ProgressionOperationResult.Failure(
                ProgressionFailureReason.LevelOutOfRange,
                targetLevel.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _level,
                _currentExp);
        }

        int previousLevel = _level;
        int previousExp = _currentExp;
        CharacterGrowthSpec targetGrowth = _profile.GetLevel(targetLevel);

        ProgressionOperationResult? preflightFailure = ValidateGrowthSyncTargets(
            _abilitySystem,
            _profile,
            targetGrowth,
            fromLevelExclusive: previousLevel,
            toLevelInclusive: targetLevel,
            currentLevel: previousLevel,
            currentExp: previousExp,
            experienceDelta: 0);
        if (preflightFailure is not null)
        {
            return preflightFailure;
        }

        List<string> grantedAbilities;
        var revokedAbilities = new List<string>();

        if (targetLevel >= previousLevel)
        {
            if (!TrySyncGrowthAndGrantLevels(
                    _abilitySystem,
                    _profile,
                    targetGrowth,
                    fromLevelExclusive: previousLevel,
                    toLevelInclusive: targetLevel,
                    out grantedAbilities,
                    out string? syncError))
            {
                return ProgressionOperationResult.Failure(
                    ProgressionFailureReason.GasSyncFailed,
                    syncError,
                    previousLevel,
                    previousExp);
            }
        }
        else
        {
            grantedAbilities = [];
            if (!TrySyncGrowthAndRevokeLevels(
                    _abilitySystem,
                    targetGrowth,
                    fromLevelExclusive: targetLevel,
                    toLevelInclusive: previousLevel,
                    out revokedAbilities,
                    out string? revokeError))
            {
                return ProgressionOperationResult.Failure(
                    ProgressionFailureReason.GasSyncFailed,
                    revokeError,
                    previousLevel,
                    previousExp);
            }
        }

        _level = targetLevel;
        _currentExp = 0;

        return ProgressionOperationResult.Success(
            previousLevel,
            _level,
            previousExp,
            newExp: 0,
            wasCappedAtMaxLevel: _level == MaxLevel,
            grantedAbilityIds: Array.AsReadOnly(grantedAbilities.ToArray()),
            revokedAbilityIds: Array.AsReadOnly(revokedAbilities.ToArray()));
    }

    public ProgressionStateSnapshot CaptureState() => new(_profile.CharacterId, _level, _currentExp);

    /// <summary>
    /// Fail-closed preflight validation reusable by initialization and #870 snapshot restoration.
    /// </summary>
    public static ProgressionOperationResult ValidateStateForRestore(
        CharacterProgressionCatalogSpec catalog,
        AbilitySystem targetAbilitySystem,
        string characterId,
        int level,
        int currentExp,
        out CharacterProgressionProfileSpec? profile)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(targetAbilitySystem);

        if (string.IsNullOrWhiteSpace(characterId) || !catalog.TryGetProfile(characterId, out profile))
        {
            profile = null;
            return ProgressionOperationResult.Failure(
                ProgressionFailureReason.UnknownCharacter,
                characterId,
                currentLevel: 0,
                currentExp: 0);
        }

        if (level < 1 || level > profile.MaxLevel)
        {
            return ProgressionOperationResult.Failure(
                ProgressionFailureReason.LevelOutOfRange,
                level.ToString(System.Globalization.CultureInfo.InvariantCulture),
                currentLevel: 0,
                currentExp: 0);
        }

        CharacterGrowthSpec growth = profile.GetLevel(level);
        bool expValid = level == profile.MaxLevel
            ? currentExp == 0
            : currentExp >= 0 && currentExp < growth.ExpToNext;

        if (!expValid)
        {
            return ProgressionOperationResult.Failure(
                currentExp < 0 ? ProgressionFailureReason.NegativeExperience : ProgressionFailureReason.InvalidExperience,
                currentExp.ToString(System.Globalization.CultureInfo.InvariantCulture),
                currentLevel: level,
                currentExp: currentExp);
        }

        ProgressionOperationResult? syncFailure = ValidateGrowthSyncTargets(
            targetAbilitySystem,
            profile,
            growth,
            fromLevelExclusive: 0,
            toLevelInclusive: level,
            currentLevel: level,
            currentExp: currentExp,
            experienceDelta: 0);

        return syncFailure ?? ProgressionOperationResult.Success(level, level, currentExp, currentExp);
    }

    /// <summary>
    /// Rebuilds growth base attributes and <c>1..level</c> <c>Progression</c> ability grants inside
    /// <see cref="AbilitySystem.RestoreState"/>'s <c>rebuildExternalGrants</c> callback (#870).
    /// Throws <see cref="InvalidOperationException"/> on any GAS failure to trigger atomic GAS rollback.
    /// </summary>
    public static void ApplyRestoredProgressionInGasCallback(
        CharacterProgressionProfileSpec profile,
        int level,
        AbilitySystem targetAbilitySystem)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(targetAbilitySystem);

        CharacterGrowthSpec growth = profile.GetLevel(level);
        if (!TryWriteGrowthBaseAttributes(targetAbilitySystem, growth, out string? attrError))
        {
            throw new InvalidOperationException($"Failed to restore progression base attributes: {attrError}");
        }

        for (int lv = 1; lv <= level; lv++)
        {
            GrantSource source = CreateLevelGrantSource(lv);
            foreach (string abilityId in profile.GetLevel(lv).UnlockAbilityIds)
            {
                GrantResult grantResult = targetAbilitySystem.Abilities.GrantAbility(abilityId, source);
                if (grantResult.IsFailure)
                {
                    throw new InvalidOperationException(
                        $"Failed to restore progression ability '{abilityId}' for level {lv}: {grantResult.Message}");
                }
            }
        }
    }

    /// <summary>
    /// Commits restored in-memory progression state after <see cref="AbilitySystem.RestoreState"/> succeeds (#870).
    /// </summary>
    public void CommitRestoredState(CharacterProgressionProfileSpec profile, int level, int currentExp)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!_catalog.TryGetProfile(profile.CharacterId, out CharacterProgressionProfileSpec? catalogProfile))
        {
            throw new KeyNotFoundException($"Character '{profile.CharacterId}' does not exist in progression catalog.");
        }

        if (level < 1 || level > catalogProfile.MaxLevel)
        {
            throw new ArgumentOutOfRangeException(nameof(level), level, "Restored level is out of range.");
        }

        CharacterGrowthSpec growth = catalogProfile.GetLevel(level);
        bool expValid = level == catalogProfile.MaxLevel
            ? currentExp == 0
            : currentExp >= 0 && currentExp < growth.ExpToNext;
        if (!expValid)
        {
            throw new ArgumentOutOfRangeException(nameof(currentExp), currentExp, "Restored CurrentExp is invalid.");
        }

        _profile = catalogProfile;
        _level = level;
        _currentExp = currentExp;
    }

    private static ProgressionOperationResult? ValidateGrowthSyncTargets(
        AbilitySystem abilitySystem,
        CharacterProgressionProfileSpec profile,
        CharacterGrowthSpec targetGrowth,
        int fromLevelExclusive,
        int toLevelInclusive,
        int currentLevel,
        int currentExp,
        int experienceDelta)
    {
        foreach (string attributeId in targetGrowth.BaseAttributes.Keys)
        {
            if (string.Equals(attributeId, HpAttributeId, StringComparison.Ordinal) ||
                string.Equals(attributeId, MpAttributeId, StringComparison.Ordinal))
            {
                return ProgressionOperationResult.Failure(
                    ProgressionFailureReason.GasSyncFailed,
                    $"Growth table must not overwrite vital attribute '{attributeId}'.",
                    currentLevel,
                    currentExp,
                    experienceDelta);
            }

            if (!abilitySystem.Attributes.Contains(attributeId))
            {
                return ProgressionOperationResult.Failure(
                    ProgressionFailureReason.MissingAttributeDefinition,
                    attributeId,
                    currentLevel,
                    currentExp,
                    experienceDelta);
            }
        }

        if (toLevelInclusive > fromLevelExclusive)
        {
            for (int lv = fromLevelExclusive + 1; lv <= toLevelInclusive; lv++)
            {
                foreach (string abilityId in profile.GetLevel(lv).UnlockAbilityIds)
                {
                    if (!abilitySystem.Registry.ContainsAbility(abilityId))
                    {
                        return ProgressionOperationResult.Failure(
                            ProgressionFailureReason.MissingAbilityDefinition,
                            abilityId,
                            currentLevel,
                            currentExp,
                            experienceDelta);
                    }
                }
            }
        }

        return null;
    }

    private static Dictionary<string, double> CaptureGrowthBaseValues(
        AbilitySystem abilitySystem,
        CharacterGrowthSpec growth)
    {
        var previous = new Dictionary<string, double>(growth.BaseAttributes.Count, StringComparer.Ordinal);
        foreach (string attributeId in growth.BaseAttributes.Keys)
        {
            if (abilitySystem.Attributes.TryGetBaseValue(attributeId, out double value))
            {
                previous[attributeId] = value;
            }
        }

        return previous;
    }

    private static bool TryWriteGrowthBaseAttributes(
        AbilitySystem abilitySystem,
        CharacterGrowthSpec growth,
        out string? errorMessage)
    {
        foreach (KeyValuePair<string, double> pair in growth.BaseAttributes)
        {
            // Strictly write growth baseline columns only; never overwrite HP/MP.
            if (string.Equals(pair.Key, HpAttributeId, StringComparison.Ordinal) ||
                string.Equals(pair.Key, MpAttributeId, StringComparison.Ordinal))
            {
                errorMessage = $"Growth sync refuses to overwrite vital attribute '{pair.Key}'.";
                return false;
            }

            GasResult setResult = abilitySystem.Attributes.SetBaseValue(pair.Key, pair.Value);
            if (setResult.IsFailure)
            {
                errorMessage = setResult.Message;
                return false;
            }
        }

        errorMessage = null;
        return true;
    }

    private static void RestoreGrowthBaseValues(
        AbilitySystem abilitySystem,
        Dictionary<string, double> previousBaseValues)
    {
        foreach (KeyValuePair<string, double> pair in previousBaseValues)
        {
            _ = abilitySystem.Attributes.SetBaseValue(pair.Key, pair.Value);
        }
    }

    private static bool TrySyncGrowthAndGrantLevels(
        AbilitySystem abilitySystem,
        CharacterProgressionProfileSpec profile,
        CharacterGrowthSpec targetGrowth,
        int fromLevelExclusive,
        int toLevelInclusive,
        out List<string> grantedAbilities,
        out string? errorMessage)
    {
        grantedAbilities = [];
        var grantedHandles = new List<GrantHandle>();
        Dictionary<string, double> previousBaseValues = CaptureGrowthBaseValues(abilitySystem, targetGrowth);

        using (abilitySystem.BeginBatch())
        {
            if (!TryWriteGrowthBaseAttributes(abilitySystem, targetGrowth, out string? attrError))
            {
                RestoreGrowthBaseValues(abilitySystem, previousBaseValues);
                errorMessage = attrError;
                return false;
            }

            for (int lv = fromLevelExclusive + 1; lv <= toLevelInclusive; lv++)
            {
                GrantSource source = CreateLevelGrantSource(lv);
                foreach (string abilityId in profile.GetLevel(lv).UnlockAbilityIds)
                {
                    GrantResult grantResult = abilitySystem.Abilities.GrantAbility(abilityId, source);
                    if (grantResult.IsFailure)
                    {
                        RollbackGrantedHandles(abilitySystem, grantedHandles);
                        RestoreGrowthBaseValues(abilitySystem, previousBaseValues);
                        grantedAbilities.Clear();
                        errorMessage = grantResult.Message;
                        return false;
                    }

                    grantedHandles.Add(grantResult.Handle);
                    grantedAbilities.Add(abilityId);
                }
            }
        }

        errorMessage = null;
        return true;
    }

    private static bool TrySyncGrowthAndRevokeLevels(
        AbilitySystem abilitySystem,
        CharacterGrowthSpec targetGrowth,
        int fromLevelExclusive,
        int toLevelInclusive,
        out List<string> revokedAbilities,
        out string? errorMessage)
    {
        revokedAbilities = [];
        var revokedByLevel = new List<(GrantSource Source, List<string> AbilityIds)>();
        Dictionary<string, double> previousBaseValues = CaptureGrowthBaseValues(abilitySystem, targetGrowth);

        using (abilitySystem.BeginBatch())
        {
            if (!TryWriteGrowthBaseAttributes(abilitySystem, targetGrowth, out string? attrError))
            {
                RestoreGrowthBaseValues(abilitySystem, previousBaseValues);
                errorMessage = attrError;
                return false;
            }

            for (int lv = fromLevelExclusive + 1; lv <= toLevelInclusive; lv++)
            {
                GrantSource source = CreateLevelGrantSource(lv);
                IReadOnlyList<AbilityGrantRecord> existingGrants = abilitySystem.Abilities.GetGrantsBySource(source);
                var levelAbilityIds = new List<string>(existingGrants.Count);
                foreach (AbilityGrantRecord grant in existingGrants)
                {
                    levelAbilityIds.Add(grant.AbilityId);
                }

                AbilitySystemRevocationResult revokeResult = abilitySystem.RevokeBySource(source);
                if (revokeResult.IsFailure)
                {
                    for (int r = revokedByLevel.Count - 1; r >= 0; r--)
                    {
                        (GrantSource prevSource, List<string> prevAbilityIds) = revokedByLevel[r];
                        foreach (string abilityId in prevAbilityIds)
                        {
                            _ = abilitySystem.Abilities.GrantAbility(abilityId, prevSource);
                        }
                    }

                    RestoreGrowthBaseValues(abilitySystem, previousBaseValues);
                    revokedAbilities.Clear();
                    errorMessage = revokeResult.Message;
                    return false;
                }

                revokedByLevel.Add((source, levelAbilityIds));
                revokedAbilities.AddRange(levelAbilityIds);
            }
        }

        errorMessage = null;
        return true;
    }

    private static void RollbackGrantedHandles(
        AbilitySystem abilitySystem,
        List<GrantHandle> handles)
    {
        for (int i = handles.Count - 1; i >= 0; i--)
        {
            _ = abilitySystem.Revoke(handles[i]);
        }
    }
}
