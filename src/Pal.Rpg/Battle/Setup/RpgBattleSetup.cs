using System.Collections.ObjectModel;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Battle.Setup;

/// <summary>
/// Pure-memory, completely frozen 2.0 Battle Setup snapshot. Serves as the sole deterministic input
/// boundary into battle simulation without retaining any live world, container, or GAS runtime references.
/// </summary>
public sealed class RpgBattleSetup
{
    private const int MinWaveCount = 1;
    private const int MaxWaveCount = 10;
    private const int MinEnemySlotIndex = 0;
    private const int MaxEnemySlotIndex = 5;
    private const string BattlefieldRuleTagPrefix = "Battle.Rule.";
    private const string NoEscapeRuleTag = "Battle.Rule.NoEscape";

    public RpgBattleSetup(
        IEnumerable<BattlePartyMemberSetup>? partyMembers,
        IEnumerable<BattleItemStockEntry>? itemStock,
        BattleEncounterSpec? encounter,
        ulong battleSeed,
        IEnumerable<string>? additionalBattlefieldRuleTags = null)
    {
        PartyMembers = FreezeList(partyMembers);
        ItemStock = FreezeList(itemStock);
        Encounter = encounter;
        BattleSeed = battleSeed;
        AdditionalBattlefieldRuleTags = FreezeList(additionalBattlefieldRuleTags);
    }

    public IReadOnlyList<BattlePartyMemberSetup> PartyMembers { get; }

    public IReadOnlyList<BattleItemStockEntry> ItemStock { get; }

    public BattleEncounterSpec? Encounter { get; }

    public ulong BattleSeed { get; }

    public IReadOnlyList<string> AdditionalBattlefieldRuleTags { get; }

    /// <summary>
    /// Validates the entire frozen battle setup and any referenced battle scripts in a single pass.
    /// Returns an empty read-only list when valid.
    /// </summary>
    public IReadOnlyList<BattleSetupError> Validate(IBattleScriptCatalog? scriptCatalog = null)
    {
        var errors = new List<BattleSetupError>();

        ValidatePartyMembers(errors);
        ValidateItemStock(errors);
        HashSet<string> seenRuleTags = ValidateEncounter(errors);
        ValidateAdditionalBattlefieldRuleTags(seenRuleTags, errors);

        if (Encounter is not null)
        {
            BattleEncounterScriptValidator.ValidateInto(Encounter, scriptCatalog, errors);
        }

        return errors.Count == 0
            ? ReadOnlyCollection<BattleSetupError>.Empty
            : Array.AsReadOnly(errors.ToArray());
    }

    private void ValidatePartyMembers(List<BattleSetupError> errors)
    {
        if (PartyMembers.Count == 0)
        {
            errors.Add(new BattleSetupError(BattleSetupErrorCode.EmptyParty, "PartyMembers"));
            return;
        }

        var seenUnitIds = new HashSet<string>(StringComparer.Ordinal);
        var seenSlots = new HashSet<int>();

        for (int i = 0; i < PartyMembers.Count; i++)
        {
            BattlePartyMemberSetup? member = PartyMembers[i];
            if (member is null)
            {
                errors.Add(new BattleSetupError(BattleSetupErrorCode.NullPartyMemberEntry, $"PartyMembers[{i}]"));
                continue;
            }

            if (string.IsNullOrWhiteSpace(member.UnitId))
            {
                errors.Add(new BattleSetupError(
                    BattleSetupErrorCode.EmptyPartyMemberUnitId,
                    $"PartyMembers[{i}].UnitId"));
            }
            else if (!seenUnitIds.Add(member.UnitId))
            {
                errors.Add(new BattleSetupError(
                    BattleSetupErrorCode.DuplicatePartyMemberUnitId,
                    $"PartyMembers[{i}].UnitId"));
            }

            if (member.FormationSlot < 0)
            {
                errors.Add(new BattleSetupError(
                    BattleSetupErrorCode.NegativePartyFormationSlot,
                    $"PartyMembers[{i}].FormationSlot"));
            }
            else if (!seenSlots.Add(member.FormationSlot))
            {
                errors.Add(new BattleSetupError(
                    BattleSetupErrorCode.DuplicatePartyFormationSlot,
                    $"PartyMembers[{i}].FormationSlot"));
            }

            if (member.AbilitySystemDefinition is null)
            {
                errors.Add(new BattleSetupError(
                    BattleSetupErrorCode.MissingAbilitySystemDefinition,
                    $"PartyMembers[{i}].AbilitySystemDefinition"));
            }

            if (member.GasRuntimeStateSnapshot is null)
            {
                errors.Add(new BattleSetupError(
                    BattleSetupErrorCode.MissingGasRuntimeStateSnapshot,
                    $"PartyMembers[{i}].GasRuntimeStateSnapshot"));
            }

            if (member.AbilitySystemDefinition is not null && member.GasRuntimeStateSnapshot is not null)
            {
                string ownerId = string.IsNullOrWhiteSpace(member.UnitId)
                    ? $"__setup_validation_{i}"
                    : member.UnitId;
                var probe = new AbilitySystem(ownerId, member.AbilitySystemDefinition);
                GasResult restoreResult = probe.RestoreState(member.GasRuntimeStateSnapshot);
                if (restoreResult.IsFailure)
                {
                    errors.Add(new BattleSetupError(
                        BattleSetupErrorCode.IncompatibleGasRuntimeStateSnapshot,
                        $"PartyMembers[{i}].GasRuntimeStateSnapshot"));
                }
            }
        }
    }

    private void ValidateItemStock(List<BattleSetupError> errors)
    {
        if (ItemStock.Count == 0)
        {
            return;
        }

        var seenItemIds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < ItemStock.Count; i++)
        {
            BattleItemStockEntry? entry = ItemStock[i];
            if (entry is null)
            {
                errors.Add(new BattleSetupError(BattleSetupErrorCode.NullItemStockEntry, $"ItemStock[{i}]"));
                continue;
            }

            if (string.IsNullOrWhiteSpace(entry.ItemId))
            {
                errors.Add(new BattleSetupError(BattleSetupErrorCode.EmptyItemId, $"ItemStock[{i}].ItemId"));
            }
            else if (!seenItemIds.Add(entry.ItemId))
            {
                errors.Add(new BattleSetupError(BattleSetupErrorCode.DuplicateItemId, $"ItemStock[{i}].ItemId"));
            }

            if (entry.Quantity <= 0)
            {
                errors.Add(new BattleSetupError(
                    BattleSetupErrorCode.NonPositiveItemQuantity,
                    $"ItemStock[{i}].Quantity"));
            }

            if (!entry.IsBattleUsable)
            {
                errors.Add(new BattleSetupError(
                    BattleSetupErrorCode.ItemNotBattleUsable,
                    $"ItemStock[{i}].IsBattleUsable"));
            }
        }
    }

    private HashSet<string> ValidateEncounter(List<BattleSetupError> errors)
    {
        var seenRuleTags = new HashSet<string>(StringComparer.Ordinal);
        if (Encounter is null)
        {
            errors.Add(new BattleSetupError(BattleSetupErrorCode.MissingEncounter, "Encounter"));
            return seenRuleTags;
        }

        IReadOnlyList<EncounterWaveSpec>? waves = Encounter.Waves;
        if (waves is null || waves.Count < MinWaveCount || waves.Count > MaxWaveCount)
        {
            errors.Add(new BattleSetupError(BattleSetupErrorCode.InvalidEncounterWaveCount, "Encounter.Waves"));
        }

        if (waves is not null)
        {
            for (int w = 0; w < waves.Count; w++)
            {
                EncounterWaveSpec? wave = waves[w];
                if (wave is null)
                {
                    errors.Add(new BattleSetupError(
                        BattleSetupErrorCode.NullEncounterWaveEntry,
                        $"Encounter.Waves[{w}]"));
                    continue;
                }

                if (wave.WaveIndex != w)
                {
                    errors.Add(new BattleSetupError(
                        BattleSetupErrorCode.NonContiguousEncounterWaveIndex,
                        $"Encounter.Waves[{w}].WaveIndex"));
                }

                if (wave.Enemies is null || wave.Enemies.Count == 0)
                {
                    errors.Add(new BattleSetupError(
                        BattleSetupErrorCode.EmptyEncounterWave,
                        $"Encounter.Waves[{w}].Enemies"));
                    continue;
                }

                var usedSlots = new HashSet<int>();
                for (int s = 0; s < wave.Enemies.Count; s++)
                {
                    EncounterEnemyPlacementSpec? placement = wave.Enemies[s];
                    if (placement is null)
                    {
                        errors.Add(new BattleSetupError(
                            BattleSetupErrorCode.NullEncounterEnemyEntry,
                            $"Encounter.Waves[{w}].Enemies[{s}]"));
                        continue;
                    }

                    if (placement.SlotIndex < MinEnemySlotIndex || placement.SlotIndex > MaxEnemySlotIndex)
                    {
                        errors.Add(new BattleSetupError(
                            BattleSetupErrorCode.InvalidEncounterEnemySlot,
                            $"Encounter.Waves[{w}].Enemies[{s}].SlotIndex"));
                    }
                    else if (!usedSlots.Add(placement.SlotIndex))
                    {
                        errors.Add(new BattleSetupError(
                            BattleSetupErrorCode.DuplicateEncounterEnemySlot,
                            $"Encounter.Waves[{w}].Enemies[{s}].SlotIndex"));
                    }
                }
            }
        }

        if (Encounter.BattlefieldRuleTags is not null)
        {
            for (int t = 0; t < Encounter.BattlefieldRuleTags.Count; t++)
            {
                string tag = Encounter.BattlefieldRuleTags[t];
                string path = $"Encounter.BattlefieldRuleTags[{t}]";
                ValidateRuleTagEntry(tag, path, Encounter.CanEscape, seenRuleTags, errors);
            }
        }

        return seenRuleTags;
    }

    private void ValidateAdditionalBattlefieldRuleTags(
        HashSet<string> seenRuleTags,
        List<BattleSetupError> errors)
    {
        bool canEscape = Encounter is not null && Encounter.CanEscape;
        for (int i = 0; i < AdditionalBattlefieldRuleTags.Count; i++)
        {
            string tag = AdditionalBattlefieldRuleTags[i];
            string path = $"AdditionalBattlefieldRuleTags[{i}]";
            ValidateRuleTagEntry(tag, path, canEscape, seenRuleTags, errors);
        }
    }

    private static void ValidateRuleTagEntry(
        string? tag,
        string fieldPath,
        bool canEscape,
        HashSet<string> seenRuleTags,
        List<BattleSetupError> errors)
    {
        if (!IsValidBattlefieldRuleTag(tag))
        {
            errors.Add(new BattleSetupError(BattleSetupErrorCode.InvalidBattlefieldRuleTag, fieldPath));
            return;
        }

        if (!seenRuleTags.Add(tag!))
        {
            errors.Add(new BattleSetupError(BattleSetupErrorCode.DuplicateBattlefieldRuleTag, fieldPath));
            return;
        }

        if (canEscape && string.Equals(tag, NoEscapeRuleTag, StringComparison.Ordinal))
        {
            errors.Add(new BattleSetupError(BattleSetupErrorCode.ContradictoryEscapeRuleTag, fieldPath));
        }
    }

    private static bool IsValidBattlefieldRuleTag(string? tag)
        => !string.IsNullOrWhiteSpace(tag)
            && tag.StartsWith(BattlefieldRuleTagPrefix, StringComparison.Ordinal)
            && tag.Length > BattlefieldRuleTagPrefix.Length
            && GameplayTag.IsValidTagString(tag);

    private static IReadOnlyList<T> FreezeList<T>(IEnumerable<T>? source)
    {
        if (source is null)
        {
            return ReadOnlyCollection<T>.Empty;
        }

        T[] copy = source.ToArray();
        return copy.Length == 0
            ? ReadOnlyCollection<T>.Empty
            : Array.AsReadOnly(copy);
    }
}