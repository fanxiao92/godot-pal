#if DEBUG
using System.Text.Json;
using System.Text.Json.Serialization;
using Pal.Core.State;
using Pal.Core.Events;

namespace Pal.Core.Battle;

/// <summary>Text-only diagnostic input. Hosts own local files and native visual resources.</summary>
public sealed record BattlePresentationRound(int Round, IReadOnlyList<BattleCommand> Commands);
public sealed record BattlePresentationCheckpoint(string Name, string Stage, int? MagicObjectId = null,
    int Frame = 0, int? Round = null, int? ActionOrdinal = null);
public sealed record BattlePresentationPlan(int FormatVersion, string InputSource, string EndCondition,
    string PaletteUri, string BackgroundUri, IReadOnlyList<BattlePresentationRound> Rounds)
{
    public int StepMilliseconds { get; init; } = 40;
    public int MaxUpdates { get; init; } = 15000;
    public int MaxReplayTransitions { get; init; } = 65536;
    public BattlePresentationTemplate? Template { get; init; }
    /// <summary>Native-table authoring is explicit and never claims captured world state.</summary>
    public string? NativeContext { get; init; }
    public IReadOnlyList<BattlePresentationCheckpoint> Checkpoints { get; init; } = [];

    /// <summary>Validate the entire finite sequence through the same public logic used by the live consumer.</summary>
    public BattleSession Validate(BattleSetup setup, BattleDataRepository data)
    {
        if (FormatVersion != 1 || InputSource is not ("handwritten" or "solver")
            || EndCondition is not ("sequence" or "battle") || Rounds is null || Rounds.Count is < 1 or > 250
            || StepMilliseconds is < 1 or > 1000 || MaxUpdates is < 1 or > 1000000
            || MaxReplayTransitions is < 1 or > 1000000)
            throw new InvalidDataException("Battle presentation plan requires a supported source, finite range, and explicit valid budgets.");
        if (Checkpoints is null || Checkpoints.Count > 16 || Checkpoints.Any(point => point is null
            || string.IsNullOrEmpty(point.Name) || point.Name.Length > 80
            || point.Name.Any(letter => !char.IsAsciiLetterOrDigit(letter) && letter is not ('_' or '-'))
            || point.Stage is not ("ready" or "fire" or "summon" or "complete")
            || point.Frame is < 0 or > 4095 || point.Round is < 0 or > 250 || point.ActionOrdinal is < 1
            || point.MagicObjectId is < 1 or > 65535)
            || Checkpoints.Select(point => point.Name).Distinct(StringComparer.Ordinal).Count() != Checkpoints.Count)
            throw new InvalidDataException("Battle presentation checkpoints require unique names and finite native frame selectors.");
        var replay = BattleSession.Start(setup, data);
        int transitions = 0;
        foreach (var round in Rounds)
        {
            if (round is null || round.Round != replay.Current.Round || replay.Result is not null
                || round.Commands is null || round.Commands.Count is < 1 or > 3)
                throw new InvalidDataException("Battle presentation plan has a missing, duplicate, or unreachable round.");
            foreach (var command in round.Commands)
            {
                if (command is null || replay.Current.SelectingPlayerIndex != command.PartyIndex
                    || !replay.QueryCommands(command.PartyIndex).Options.Any(option => option.Command == command))
                    throw new InvalidDataException($"Battle presentation plan contains an illegal command at round {round.Round}.");
                replay.Select(command);
            }
            if (replay.Current.SelectingPlayerIndex is not null)
                throw new InvalidDataException("Battle presentation plan does not select every active member.");
            while (replay.Result is null && replay.Current.SelectingPlayerIndex is null)
            {
                if (++transitions > MaxReplayTransitions)
                    throw new InvalidDataException("Battle presentation validation exceeded its declared transition budget.");
                if (replay.PendingPause is { } pause) replay.Acknowledge(pause.Sequence);
                else if (!replay.Advance()) throw new InvalidDataException("Battle presentation plan made no progress.");
            }
        }
        if (EndCondition == "battle" && replay.Result is null)
            throw new InvalidDataException("Battle presentation plan does not reach its declared whole-battle end.");
        if (Checkpoints.Any(point => point.MagicObjectId is int id && !replay.Events.Any(item =>
            item.Combat.LastAction?.MagicObjectId == id || item.Combat.LastSimulatedMagic?.MagicObjectId == id)))
            throw new InvalidDataException("Battle presentation checkpoint names a magic action outside its declared sequence.");
        return replay;
    }

    public static BattlePresentationPlan Deserialize(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<BattlePresentationPlan>(json, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                Converters = { new JsonStringEnumConverter() }
            }) ?? throw new InvalidDataException("Battle presentation plan is null.");
        }
        catch (JsonException error) { throw new InvalidDataException("Battle presentation plan JSON is malformed.", error); }
    }
}

public sealed record BattlePresentationMagic(int RoleId, IReadOnlyList<int> MagicObjectIds);

/// <summary>A diagnostic authoring template over an explicit basis. Other captured facts are preserved.</summary>
public sealed record BattlePresentationTemplate(IReadOnlyList<int> PartyRoleIds,
    IReadOnlyList<BattlePresentationMagic> Magics, int EnemyTeamId, int Battlefield, uint RandomState, bool Recover,
    bool MaxLevel = false)
{
    public const int PresentationMaxLevel = 99;
    public const int PresentationMaxStat = 999;

    public (BattleSetup Setup, BattleDataRepository Data) Create(BattleSetup basis, BattleDataRepository data,
        IReadOnlyList<int>? nativeBattlefieldMagicEffects)
    {
        // Authenticate the unchanged basis before generating a new, separately versioned input.
        BattleSession.Start(basis, data);
        if (PartyRoleIds is null || PartyRoleIds.Count is < 1 or > 3
            || PartyRoleIds.Distinct().Count() != PartyRoleIds.Count
            || PartyRoleIds.Any(id => !basis.State.Roles.Any(role => role.RoleId == id))
            || EnemyTeamId is < 0 or > 65535 || Battlefield is < 0 or > 65535 || Magics is null
            || Magics.Any(row => row is null || !PartyRoleIds.Contains(row.RoleId) || row.MagicObjectIds is null
                || row.MagicObjectIds.Count > 32 || row.MagicObjectIds.Any(id => id is < 1 or > 65535)
                || row.MagicObjectIds.Distinct().Count() != row.MagicObjectIds.Count)
            || Magics.Select(row => row.RoleId).Distinct().Count() != Magics.Count)
            throw new InvalidDataException("Battle presentation template has invalid party, magic, enemy, or battlefield selections.");
        var generatedData = data.ForPresentationBattlefield(nativeBattlefieldMagicEffects);
        var roles = basis.State.Roles.Select(role =>
        {
            var selected = Magics.SingleOrDefault(row => row.RoleId == role.RoleId);
            bool inParty = PartyRoleIds.Contains(role.RoleId);
            bool maxOut = MaxLevel && inParty;
            int maxHp = maxOut ? Math.Max(role.MaxHp, PresentationMaxStat) : role.MaxHp;
            int maxMp = maxOut ? Math.Max(role.MaxMp, PresentationMaxStat) : role.MaxMp;
            return role with
            {
                Level = maxOut ? Math.Max(role.Level, PresentationMaxLevel) : role.Level,
                MaxHp = maxHp,
                MaxMp = maxMp,
                Attack = maxOut ? Math.Max(role.Attack, PresentationMaxStat) : role.Attack,
                MagicPower = maxOut ? Math.Max(role.MagicPower, PresentationMaxStat) : role.MagicPower,
                Defense = maxOut ? Math.Max(role.Defense, PresentationMaxStat) : role.Defense,
                Dexterity = maxOut ? Math.Max(role.Dexterity, PresentationMaxStat) : role.Dexterity,
                FleeRate = maxOut ? Math.Max(role.FleeRate, PresentationMaxStat) : role.FleeRate,
                Magics = selected is null ? role.Magics : selected.MagicObjectIds.Concat(Enumerable.Repeat(0, 32 - selected.MagicObjectIds.Count)).ToArray(),
                Hp = (Recover || maxOut) && inParty ? maxHp : role.Hp,
                Mp = (Recover || maxOut) && inParty ? maxMp : role.Mp
            };
        }).ToArray();
        var generated = basis with
        {
            DataVersion = generatedData.DataVersion,
            Configuration = basis.Configuration with { EnemyTeamId = EnemyTeamId, Battlefield = Battlefield },
            RandomState = RandomState, CombatRoleIds = PartyRoleIds.ToArray(),
            State = basis.State with
            {
                PartyRoleIds = PartyRoleIds.ToArray(), LeaderRoleId = PartyRoleIds[0], Roles = roles,
                Poisons = PartyRoleIds.Select(id => basis.State.Poisons.SingleOrDefault(row => row.RoleId == id)
                    ?? new BattlePoisonRow(id, Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray())).ToArray(),
                Script = basis.State.Script with { Battlefield = Battlefield }
            }
        };
        var accepted = BattleSession.Start(generated, generatedData);
        foreach (var row in Magics.Where(row => row.MagicObjectIds.Count > 0))
        {
            if (row.MagicObjectIds.Any(id => accepted.ProjectMagicVisual(id) is null))
                throw new InvalidDataException("Battle presentation template contains an unknown native magic definition.");
            var single = generated with { CombatRoleIds = [row.RoleId], State = generated.State with
            {
                PartyRoleIds = [row.RoleId], LeaderRoleId = row.RoleId,
                Poisons = generated.State.Poisons.Where(poison => poison.RoleId == row.RoleId).ToArray()
            } };
            var catalog = BattleSession.Start(single, generatedData).QueryCommands(0);
            if (row.MagicObjectIds.Any(id => !catalog.Options.Any(option => option.Command.Kind == BattleCommandKind.Magic && option.Command.ObjectId == id)))
                throw new InvalidDataException("Battle presentation template contains an unavailable magic command.");
        }
        return (accepted.Setup, generatedData);
    }
}

public sealed partial class BattleDataRepository
{
    public BattleSetup CreatePresentationBasis(BattlePresentationTemplate template, int paletteId, bool night)
    {
        if (template.PartyRoleIds is null || template.PartyRoleIds.Count is < 1 or > 3
            || template.PartyRoleIds.Distinct().Count() != template.PartyRoleIds.Count
            || template.PartyRoleIds.Any(id => !data.Content.InitialRoles.ContainsKey(id)))
            throw new InvalidDataException("Battle presentation template requires known native roles.");
        var roles = data.Content.InitialRoles.Values.OrderBy(role => role.RoleId).ToArray();
        var poisonRows = template.PartyRoleIds.Select(id => new BattlePoisonRow(id,
            Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray())).ToArray();
        IReadOnlyList<InventorySlot> inventoryItems = data.Content.InitialInventory;
        BattleEquipmentState equipment;
        if (data.Content.RoleEquipment.Count == 0 && roles.Any(role => role.Equipment.Any(item => item != 0)))
        {
            if (data.Scripts is null || data.Language is null || data.Objects is null)
                throw new InvalidDataException("Native presentation equipment requires its exact scripts, language, and object table.");
            // Native fixed tables carry equipped items, not an authored effect closure. Reuse the
            // production six-role script initialization with private owners and no world or scene.
            var liveRoles = new RoleLiveState(roles);
            var inventory = new InventoryLiveState(inventoryItems);
            var poisons = new PartyPoisonState(template.PartyRoleIds,
                poisonRows.Select(row => row.Slots).ToArray(), data.Objects.ExtractPoisonLevels());
            equipment = BattleEquipmentState.CreateEmpty();
            using var random = OriginalBattleRandom.FromState(template.RandomState);
            TriggerScriptSession.UpdateAllEquipments(data.Scripts, data.Language, data.Objects,
                liveRoles, equipment, inventory, poisons, random: random);
            // This authored basis explicitly supplies every role, slot and effect register. Validate
            // the complete captured closure before declaring it to the unchanged combat entry.
            equipment = BattleEquipmentState.FromSnapshot(equipment.Capture() with { Declared = true });
            roles = liveRoles.Roles.Values.OrderBy(role => role.RoleId).ToArray();
            inventoryItems = inventory.Slots.Where(slot => slot.ItemId != 0).ToArray();
            poisonRows = poisons.PartyRoleIds.Select(id => new BattlePoisonRow(id, poisons.Slots(id).ToArray())).ToArray();
        }
        else equipment = BattleEquipmentState.Initialize(data.Content);
        var state = new BattleStateSnapshot(template.PartyRoleIds.ToArray(), template.PartyRoleIds[0],
            roles, equipment.Capture(), poisonRows,
            inventoryItems, data.Content.InitialCash, [], [],
            new(0, 0, false, 0, 0, [], [])
            {
                Battlefield = template.Battlefield,
                Palette = new(paletteId, night, false, 0, null)
            });
        return new(1, DataVersion, new(template.EnemyTeamId, false, template.Battlefield,
            0, null, null, BattleSource.Story), template.RandomState, state);
    }

    internal BattleDataRepository ForPresentationBattlefield(IReadOnlyList<int>? effects) => new(new BattleFixedData(
        data.Content, data.Scripts, data.Language, data.Objects, data.EnemyTemplates.CaptureRecords(), effects, data.StoreZeroItems));
}
#endif
