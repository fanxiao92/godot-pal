using System.Collections.ObjectModel;
using System.Text.Json;
using Pal.Core.Shared;

namespace Pal.Core.State;

/// <summary>View discriminator of one SSS.MKF chunk 2 (rgObject) union record.</summary>
public enum ObjectUnionKind
{
    Undetermined,
    Player,
    Item,
    Magic,
    Enemy,
    Poison,
}

/// <summary>rgObject[id].player view (global.h OBJECT_PLAYER).</summary>
public sealed record PlayerObjectInfo(int ScriptOnFriendDeath, int ScriptOnDying);

/// <summary>rgObject[id].item view (global.h OBJECT_ITEM / ITEMFLAG).</summary>
public sealed record ItemObjectInfo(
    int Bitmap,
    int Price,
    int ScriptOnUse,
    int ScriptOnEquip,
    int ScriptOnThrow,
    int ScriptDesc,
    int Flags)
{
    public bool IsUsable => (Flags & (1 << 0)) != 0;
    public bool IsEquipable => (Flags & (1 << 1)) != 0;
    public bool IsThrowable => (Flags & (1 << 2)) != 0;
    public bool IsConsuming => (Flags & (1 << 3)) != 0;
    public bool IsApplyToAll => (Flags & (1 << 4)) != 0;
    public bool IsSellable => (Flags & (1 << 5)) != 0;
    public int EquipableRoleMask => (Flags >> 6) & 0x3F;
    public bool CanRoleEquip(int roleId) => roleId is >= 0 and <= 5 && ((Flags >> (6 + roleId)) & 1) != 0;
}

/// <summary>rgObject[id].magic view (global.h OBJECT_MAGIC / MAGICFLAG).</summary>
public sealed record MagicObjectInfo(
    int MagicId,
    int ScriptOnSuccess,
    int ScriptOnUse,
    int ScriptDesc,
    int Flags)
{
    public bool IsUsableOutsideBattle => (Flags & (1 << 0)) != 0;
    public bool IsUsableInBattle => (Flags & (1 << 1)) != 0;
    public bool IsUsableToEnemy => (Flags & (1 << 3)) != 0;
    public bool IsApplyToAll => (Flags & (1 << 4)) != 0;
}

/// <summary>rgObject[id].enemy view (global.h OBJECT_ENEMY).</summary>
public sealed record EnemyObjectInfo(
    int EnemyId,
    int ResistanceToSorcery,
    int ScriptOnTurnStart,
    int ScriptOnBattleEnd,
    int ScriptOnReady);

/// <summary>rgObject[id].poison view (global.h OBJECT_POISON).</summary>
public sealed record PoisonObjectInfo(
    int PoisonLevel,
    int Color,
    int PlayerScript,
    int EnemyScript);

/// <summary>One immutable record in the runtime rgObject union table.</summary>
public sealed record ObjectUnionRecord(
    int ObjectId,
    ObjectUnionKind Kind,
    PlayerObjectInfo? Player = null,
    ItemObjectInfo? Item = null,
    MagicObjectInfo? Magic = null,
    EnemyObjectInfo? Enemy = null,
    PoisonObjectInfo? Poison = null,
    IReadOnlyList<int>? RawWords = null);

/// <summary>Read-only runtime view of SSS.MKF chunk 2 (gpGlobals->g.rgObject) for Pal.Core.
/// Supports construction from either native resources or object.json text (pure .NET, zero I/O).</summary>
public sealed class RuntimeObjectUnionTable
{
    private readonly ObjectUnionRecord[] _records;

    public int Count => _records.Length;
    public IReadOnlyList<ObjectUnionRecord> Records { get; }

    public RuntimeObjectUnionTable(IReadOnlyList<ObjectUnionRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        _records = new ObjectUnionRecord[records.Count];
        for (int i = 0; i < records.Count; i++)
        {
            var rec = records[i] ?? throw new InvalidDataException($"object record {i} is null.");
            if (rec.ObjectId != i)
                throw new InvalidDataException($"object record {i} has mismatched ObjectId {rec.ObjectId}.");
            _records[i] = rec.RawWords is null ? rec : rec with { RawWords = Array.AsReadOnly(rec.RawWords.ToArray()) };
        }
        Records = Array.AsReadOnly(_records);
    }

    public ObjectUnionRecord this[int objectId] =>
        objectId >= 0 && objectId < _records.Length
            ? _records[objectId]
            : throw new ArgumentOutOfRangeException(nameof(objectId), objectId, "Object ID is outside the table.");

    public bool TryGet(int objectId, out ObjectUnionRecord? record)
    {
        if (objectId >= 0 && objectId < _records.Length)
        {
            record = _records[objectId];
            return true;
        }
        record = null;
        return false;
    }

    public PlayerObjectInfo? GetPlayer(int objectId) => TryGet(objectId, out var rec) ? rec!.Player : null;
    public ItemObjectInfo? GetItem(int objectId) => TryGet(objectId, out var rec) ? rec!.Item : null;
    public MagicObjectInfo? GetMagic(int objectId) => TryGet(objectId, out var rec) ? rec!.Magic : null;
    public EnemyObjectInfo? GetEnemy(int objectId) => TryGet(objectId, out var rec) ? rec!.Enemy : null;
    public PoisonObjectInfo? GetPoison(int objectId) => TryGet(objectId, out var rec) ? rec!.Poison : null;

    /// <summary>Resolves rgObject[objectId].rgwData[2 + slotIndex], preferring any runtime override
    /// written by 0x0090 setObjectScript (DynamicEventWorld.ObjectScripts).</summary>
    public int GetScriptSlot(
        int objectId,
        int slotIndex,
        IReadOnlyDictionary<(int ObjectId, int SlotIndex), int>? runtimeOverrides = null)
    {
        if (slotIndex is < 0 or > 5)
            throw new ArgumentOutOfRangeException(nameof(slotIndex), slotIndex, "Object script slot index must be 0..5.");
        if (runtimeOverrides is not null && runtimeOverrides.TryGetValue((objectId, slotIndex), out int overridden))
            return overridden;
        if (!TryGet(objectId, out var rec)) return 0;
        return rec!.Kind switch
        {
            ObjectUnionKind.Player => slotIndex switch
            {
                0 => rec.Player!.ScriptOnFriendDeath,
                1 => rec.Player!.ScriptOnDying,
                _ => 0,
            },
            ObjectUnionKind.Item => slotIndex switch
            {
                0 => rec.Item!.ScriptOnUse,
                1 => rec.Item!.ScriptOnEquip,
                2 => rec.Item!.ScriptOnThrow,
                3 => rec.Item!.ScriptDesc,
                _ => 0,
            },
            ObjectUnionKind.Magic => slotIndex switch
            {
                0 => rec.Magic!.ScriptOnSuccess,
                1 => rec.Magic!.ScriptOnUse,
                2 => rec.Magic!.ScriptDesc,
                _ => 0,
            },
            ObjectUnionKind.Enemy => slotIndex switch
            {
                0 => rec.Enemy!.ScriptOnTurnStart,
                1 => rec.Enemy!.ScriptOnBattleEnd,
                2 => rec.Enemy!.ScriptOnReady,
                _ => 0,
            },
            ObjectUnionKind.Poison => slotIndex switch
            {
                0 => rec.Poison!.PlayerScript,
                2 => rec.Poison!.EnemyScript,
                _ => 0,
            },
            ObjectUnionKind.Undetermined => rec.RawWords is not null && 2 + slotIndex < rec.RawWords.Count
                ? rec.RawWords[2 + slotIndex] : 0,
            _ => 0,
        };
    }

    /// <summary>Extracts poisonId -> poisonLevel dictionary for PartyPoisonState seeding.</summary>
    public IReadOnlyDictionary<int, int> ExtractPoisonLevels()
    {
        var dict = new Dictionary<int, int>();
        foreach (var rec in _records)
            if (rec.Kind == ObjectUnionKind.Poison && rec.ObjectId > 0)
                dict[rec.ObjectId] = rec.Poison!.PoisonLevel;
        return new ReadOnlyDictionary<int, int>(dict);
    }

    /// <summary>Parses a faithful object.json document (formatVersion=1, fileId="object").</summary>
    public static RuntimeObjectUnionTable ParseJson(string objectJsonText)
    {
        ArgumentNullException.ThrowIfNull(objectJsonText);
        using var doc = EventJson.Parse(objectJsonText, "object.json");
        JsonElement root = doc.RootElement;
        EventJson.Keys(root, "object.json", "formatVersion", "profile", "fileId", "records");
        EventJson.Version(root, "object.json");
        if (EventJson.Text(root, "fileId") != "object")
            throw new InvalidDataException("object.json: mismatched fileId.");
        var records = new List<ObjectUnionRecord>();
        int index = 0;
        foreach (JsonElement node in EventJson.Array(root, "records"))
        {
            string view = EventJson.Text(node, "view");
            records.Add(view switch
            {
                "player" => new ObjectUnionRecord(index, ObjectUnionKind.Player, Player: new PlayerObjectInfo(
                    EventJson.Word(node, "scriptOnFriendDeath"),
                    EventJson.Word(node, "scriptOnDying"))),
                "item" => new ObjectUnionRecord(index, ObjectUnionKind.Item, Item: new ItemObjectInfo(
                    EventJson.Word(node, "bitmap"),
                    EventJson.Word(node, "price"),
                    EventJson.Word(node, "scriptOnUse"),
                    EventJson.Word(node, "scriptOnEquip"),
                    EventJson.Word(node, "scriptOnThrow"),
                    node.TryGetProperty("scriptDesc", out _) ? EventJson.Word(node, "scriptDesc") : 0,
                    EventJson.Word(node, "flags"))),
                "magic" => new ObjectUnionRecord(index, ObjectUnionKind.Magic, Magic: new MagicObjectInfo(
                    EventJson.Word(node, "magicId"),
                    EventJson.Word(node, "scriptOnSuccess"),
                    EventJson.Word(node, "scriptOnUse"),
                    node.TryGetProperty("scriptDesc", out _) ? EventJson.Word(node, "scriptDesc") : 0,
                    EventJson.Word(node, "flags"))),
                "enemy" => new ObjectUnionRecord(index, ObjectUnionKind.Enemy, Enemy: new EnemyObjectInfo(
                    EventJson.Word(node, "enemyId"),
                    EventJson.Word(node, "resistanceToSorcery"),
                    EventJson.Word(node, "scriptOnTurnStart"),
                    EventJson.Word(node, "scriptOnBattleEnd"),
                    EventJson.Word(node, "scriptOnReady"))),
                "poison" => new ObjectUnionRecord(index, ObjectUnionKind.Poison, Poison: new PoisonObjectInfo(
                    EventJson.Word(node, "poisonLevel"),
                    EventJson.Word(node, "color"),
                    EventJson.Word(node, "playerScript"),
                    EventJson.Word(node, "enemyScript"))),
                "undetermined" => new ObjectUnionRecord(index, ObjectUnionKind.Undetermined,
                    RawWords: EventJson.Array(node, "data").Select(v => v.GetInt32()).ToArray()),
                _ => throw new InvalidDataException($"object.json record {index}: unknown view '{view}'."),
            });
            index++;
        }
        return new RuntimeObjectUnionTable(records);
    }
}
