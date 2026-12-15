using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pal.Core.Events;
using Pal.Core.Dialogue;
using Pal.Core.State;

namespace Pal.Core.Battle;

/// <summary>Versioned immutable content resolution. It performs no I/O and never carries live owners.</summary>
public sealed partial class BattleDataRepository
{
    private readonly BattleFixedData data;
    private readonly ILogger<BattleDataRepository> _logger;
    public string DataVersion { get; }
    public string ExportJson() => BattleSetupJson.Canonical(new BattleDataEnvelope(1, DataVersion, data.Capture()));
    public static BattleDataRepository ImportJson(string json, ILoggerFactory? loggerFactory = null)
    {
        var logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<BattleDataRepository>();
        BattleDataEnvelope? package;
        try { package = BattleSetupJson.Read<BattleDataEnvelope>(json); }
        catch (System.Text.Json.JsonException error)
        {
            BattleLog.BattleDataImportFailed(logger, "malformed_json");
            throw new InvalidDataException("Battle data package is malformed.", error);
        }
        if (package is not { FormatVersion: 1, Tables: not null } || string.IsNullOrWhiteSpace(package.DataVersion))
        {
            BattleLog.BattleDataImportFailed(logger, "unsupported_format");
            throw new InvalidDataException("Battle data package is incomplete or has an unsupported format.");
        }
        string expected = "sha256:" + BattleSetupJson.Hash(package.Tables);
        if (!StringComparer.Ordinal.Equals(expected, package.DataVersion))
        {
            BattleLog.BattleDataImportFailed(logger, "content_hash_mismatch");
            throw new InvalidDataException("Battle data package content hash mismatch.");
        }
        var repository = new BattleDataRepository(package.Tables.Restore(), loggerFactory);
        if (repository.DataVersion != package.DataVersion)
        {
            BattleLog.BattleDataImportFailed(logger, "reconstructed_hash_mismatch");
            throw new InvalidDataException("Battle data package content hash mismatch after reconstruction.");
        }
        BattleLog.BattleDataImported(logger, repository.DataVersion, repository.data.Content.EnemyTeams.Count, repository.data.Content.Players.Count);
        return repository;
    }
    public BattleDataRepository(TriggerBattleContent content,
        TriggerEventCollection? scripts = null, DialogueLanguagePackage? language = null,
        RuntimeObjectUnionTable? objects = null, IReadOnlyList<ClassicBattleEnemy>? enemyTemplates = null,
        IReadOnlyList<int>? battlefieldMagicEffects = null, IReadOnlyList<int>? storeZeroItems = null,
        ILoggerFactory? loggerFactory = null)
        : this(new BattleFixedData(content, scripts, language, objects, enemyTemplates, battlefieldMagicEffects, storeZeroItems), loggerFactory) { }

    private BattleDataRepository(BattleFixedData data, ILoggerFactory? loggerFactory = null)
    {
        this.data = data;
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<BattleDataRepository>();
        DataVersion = "sha256:" + BattleSetupJson.Hash(data.Capture());
        BattleLog.BattleDataRepositoryInitialized(_logger, DataVersion, data.Content.EnemyTeams.Count, data.Content.Players.Count);
    }
    internal BattleFixedData Resolve(string version)
    {
        if (StringComparer.Ordinal.Equals(version, DataVersion))
            return data;
        BattleLog.BattleDataVersionMismatch(_logger, version, DataVersion);
        throw new InvalidDataException($"Unknown battle data version '{version}'.");
    }

    /// <summary>Pure-recovery consumable summaries derived strictly from fixed item flags and scripts.</summary>
    public IReadOnlyDictionary<int, (int HpGain, int MpGain, bool IsPartyScope)> GetPureRecoveryConsumables()
    {
        if (data.Objects is null || data.Scripts is null)
            return new Dictionary<int, (int, int, bool)>();
        var result = new Dictionary<int, (int HpGain, int MpGain, bool IsPartyScope)>();
        foreach (var record in data.Objects.Records)
        {
            if (record.Item is not { IsUsable: true, IsConsuming: true } item || item.ScriptOnUse <= 0) continue;
            if (data.Scripts.TrySummarizePureRecoveryScript(item.ScriptOnUse, out int hp, out int mp, out bool party))
                result[record.ObjectId] = (hp, mp, party || item.IsApplyToAll);
        }
        return result;
    }

    /// <summary>Revive consumable object IDs derived strictly from fixed item flags and scripts.</summary>
    public IReadOnlySet<int> GetReviveConsumables()
    {
        var result = new HashSet<int>();
        if (data.Objects is null || data.Scripts is null) return result;
        foreach (var record in data.Objects.Records)
        {
            if (record.Item is not { IsUsable: true, IsConsuming: true } item || item.ScriptOnUse <= 0) continue;
            if (data.Scripts.SummarizeSupportScript(item.ScriptOnUse).IsRevive)
                result.Add(record.ObjectId);
        }
        return result;
    }

    /// <summary>Battle-hiding consumable object IDs (<c>setBattleHidingTime</c>, e.g. 隐蛊) derived from fixed scripts.</summary>
    public IReadOnlySet<int> GetHidingConsumables()
    {
        var result = new HashSet<int>();
        if (data.Objects is null || data.Scripts is null) return result;
        foreach (var record in data.Objects.Records)
        {
            if (record.Item is not { IsUsable: true, IsConsuming: true } item || item.ScriptOnUse <= 0) continue;
            if (data.Scripts.IsBattleHidingScript(item.ScriptOnUse))
                result.Add(record.ObjectId);
        }
        return result;
    }

    /// <summary>Maps magic object IDs to the usable/throwable item object ID required by their <c>ScriptOnUse</c>.</summary>
    public IReadOnlyDictionary<int, int> GetMagicRequiredBattleItems()
    {
        var result = new Dictionary<int, int>();
        if (data.Objects is null || data.Scripts is null) return result;
        var battleItemIds = new HashSet<int>();
        foreach (var record in data.Objects.Records)
        {
            if (record.Item is { IsUsable: true } or { IsThrowable: true })
                battleItemIds.Add(record.ObjectId);
        }
        foreach (var record in data.Objects.Records)
        {
            if (record.Magic is not { ScriptOnUse: > 0 } magic) continue;
            int req = data.Scripts.GetRequiredItemForScript(magic.ScriptOnUse);
            if (req > 0 && battleItemIds.Contains(req))
                result[record.ObjectId] = req;
        }
        return result;
    }

    /// <summary>Magic command summaries derived strictly from fixed object, magic, and script tables.</summary>
    public IReadOnlyDictionary<int, (int BaseDamage, int HealAmount, bool IsRevive, bool IsProtectBuff, bool IsPartyScope)> GetMagicSummaries()
    {
        var result = new Dictionary<int, (int, int, bool, bool, bool)>();
        if (data.Objects is null) return result;
        var magicByNumber = data.Content.Magics.ToDictionary(m => m.MagicNumber);
        foreach (var record in data.Objects.Records)
        {
            if (record.Magic is not { } magic) continue;
            short signedDamage = magicByNumber.TryGetValue(magic.MagicId, out var rec) ? unchecked((short)rec.BaseDamage) : (short)0;
            int baseDamage = magic.IsUsableToEnemy && signedDamage > 0 ? signedDamage : 0;
            bool isPartyScope = magic.IsApplyToAll;
            int healAmount = 0;
            bool isRevive = false;
            bool isProtectBuff = false;
            int effectScript = magic.ScriptOnSuccess > 0 ? magic.ScriptOnSuccess : magic.ScriptOnUse;
            if (data.Scripts is not null && effectScript > 0)
            {
                var summary = data.Scripts.SummarizeSupportScript(effectScript);
                healAmount = summary.HealAmount;
                isRevive = summary.IsRevive;
                isProtectBuff = summary.IsProtectBuff;
                isPartyScope |= summary.IsPartyScope;
            }
            result[record.ObjectId] = (baseDamage, healAmount, isRevive, isProtectBuff, isPartyScope);
        }
        return result;
    }
}

internal sealed class BattleFixedData
{
    internal TriggerBattleContent Content { get; }
    internal TriggerEventCollection? Scripts { get; }
    internal DialogueLanguagePackage? Language { get; }
    internal RuntimeObjectUnionTable? Objects { get; }
    internal BattleEnemyTemplateTable EnemyTemplates { get; }
    internal IReadOnlyList<int>? BattlefieldMagicEffects { get; }
    internal IReadOnlyList<int>? StoreZeroItems { get; }
    internal BattleFixedTables Capture() => BattleFixedTables.Capture(this);
    internal BattleFixedData(TriggerBattleContent content, TriggerEventCollection? scripts,
        DialogueLanguagePackage? language, RuntimeObjectUnionTable? objects,
        IReadOnlyList<ClassicBattleEnemy>? enemyTemplates, IReadOnlyList<int>? battlefieldMagicEffects,
        IReadOnlyList<int>? storeZeroItems = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        Content = new(content.InitialRoles.Values.ToArray(), content.Players.Select(player => player with
            { Magics = Array.AsReadOnly(player.Magics.ToArray()),
                ElementalResistance = Array.AsReadOnly(player.ElementalResistance.ToArray()) }).ToArray(),
            content.GrowthByRole, content.EnemyTeams.ToDictionary(pair => pair.Key,
                pair => (IReadOnlyList<ClassicBattleEnemy>)Array.AsReadOnly(pair.Value.Select(enemy => enemy with
                    { ElementalResistance = Array.AsReadOnly(enemy.ElementalResistance.ToArray()) }).ToArray())),
            content.RoleEquipment, content.EquipmentObjects.Values.ToArray(),
            content.PanelDeclaredRoles.ToArray(), content.InitialInventory, content.EquipMenu, content.UseMenu,
            content.MagicMenu, content.ShopObjects.Values.ToArray(),
            content.Stores.Values.Select(store => store with { Items = Array.AsReadOnly(store.Items.ToArray()) }).ToArray(), content.InitialCash,
            content.CreateMagicTable().CaptureRecords(), content.IsFullRoster, content.BoundEquipmentBattleSpriteIds);
        Scripts = scripts;
        Language = language;
        Objects = objects is null ? null : new(objects.Records);
        EnemyTemplates = new(enemyTemplates?.Select(e => e with
        {
            Statuses = Array.AsReadOnly(e.Statuses.ToArray()), Poisons = Array.AsReadOnly(e.Poisons.ToArray()),
            ElementalResistance = Array.AsReadOnly(e.ElementalResistance.ToArray())
        }));
        BattlefieldMagicEffects = battlefieldMagicEffects is null ? null : Array.AsReadOnly(battlefieldMagicEffects.ToArray());
        StoreZeroItems = storeZeroItems is null ? null : Array.AsReadOnly(storeZeroItems.ToArray());
    }
}
