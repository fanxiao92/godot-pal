using System.Text.Json;
using System.Text.Unicode;

namespace Pal.Core.Save;

/// <summary>M8-5 (#289; evolved from M6-C #223): the versioned, fail-closed v2 player-save JSON
/// codec over <see cref="PlayerSaveV2"/>. <see cref="EncodeToUtf8"/> writes deterministic compact
/// UTF-8 JSON (no BOM, frozen field order, Ordinal-sorted hidden experience tracks, absent music
/// omitted). <see cref="Decode"/> is fail-closed and applies nothing partially: it enforces the
/// 1 MiB pre-decode byte cap and strict UTF-8, rejects nesting beyond <see cref="MaxJsonDepth"/>,
/// validates <c>$.formatVersion == 2</c> FIRST on the root object (immediately rejecting v1 or any
/// non-2 version without migration), rejects duplicate keys and unknown/missing fields (explicitly
/// excluding Classic-excluded <c>bBattleSpeed</c> and transient <c>sWaveProgression</c>), binds the
/// save to <paramref name="expectedContentIdentity"/> with an Ordinal exact comparison, and builds
/// <see cref="PlayerSaveV2"/> whose constructor re-validates every value domain.</summary>
public static class PlayerSaveJson
{
    /// <summary>The frozen maximum JSON nesting depth of a legal v2 save. The deepest legal
    /// path is <c>$.roles[i].hiddenExperience.&lt;track&gt;</c> = five nested containers;
    /// deeper files reject during parse with no unbounded allocation.</summary>
    public const int MaxJsonDepth = 5;

    private static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = MaxJsonDepth };

    private static readonly string[] RootFields =
        { "formatVersion", "saveSlot", "savedTimes", "contentIdentity", "roles", "partyRoleIds", "inventory", "cash", "world" };
    private static readonly string[] RoleFields =
    {
        "roleId", "level", "hp", "maxHp", "mp", "maxMp", "primaryExperience", "hiddenExperience",
        "equipment", "magics", "coveredByRoleId", "attack", "magicPower", "defense", "dexterity", "fleeRate",
    };
    private static readonly string[] RoleOptionalFields =
    {
        "spriteNum", "battleSprite", "avatar", "nameWord", "attackAll", "poisonResistance",
        "elementalResistance", "walkFrames", "cooperativeMagic", "deathSound", "attackSound",
        "weaponSound", "criticalSound", "magicSound", "coverSound", "dyingSound"
    };
    private static readonly string[] ExperienceFields = { "value", "level", "count" };
    private static readonly string[] InventorySlotFields = { "itemId", "amount", "amountInUse" };
    private static readonly string[] LeaderFields = { "x", "y", "direction", "layer", "stepPhase" };
    private static readonly string[] TrailSlotFields = { "x", "y", "direction" };
    private static readonly string[] ObjectFields =
    {
        "objectId", "x", "y", "direction", "currentFrame", "state", "vanishTime",
        "triggerMode", "triggerEntry", "autoEntry", "autoIdleCount", "triggerIdleCount",
    };
    private static readonly string[] ObjectOptionalFields = { "layer" };
    private static readonly string[] SceneScriptFields = { "sceneId", "mapId", "onEnterEntry", "onTeleportEntry" };
    private static readonly string[] ObjectScriptFields = { "objectId", "slotIndex", "entry" };
    private static readonly string[] MusicFields = { "musicId", "mode" };
    private static readonly string[] WorldFields =
    {
        "sceneId", "leader", "objects", "sceneScripts", "objectScripts", "battlefield",
        "battleMusic", "collectValue", "screenWave", "chaseRange", "chaseSpeedChangeCycles",
        "nightPalette", "followers", "trail",
    };
    private static readonly string[] WorldOptionalFields = { "music", "partyOffsetX", "partyOffsetY" };

    /// <summary>Encodes the frozen v2 snapshot as deterministic compact UTF-8 JSON (no BOM) in the
    /// frozen field order; hidden experience tracks are written in Ordinal key order so two equal
    /// snapshots always produce identical bytes.</summary>
    public static byte[] EncodeToUtf8(PlayerSaveV2 save)
    {
        ArgumentNullException.ThrowIfNull(save);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", save.FormatVersion);
            writer.WriteNumber("saveSlot", save.SaveSlot);
            writer.WriteNumber("savedTimes", save.SavedTimes);
            writer.WriteString("contentIdentity", save.ContentIdentity);
            writer.WriteStartArray("roles");
            foreach (PlayerSaveRole role in save.Roles)
            {
                writer.WriteStartObject();
                writer.WriteNumber("roleId", role.RoleId);
                writer.WriteNumber("level", role.Level);
                writer.WriteNumber("hp", role.Hp);
                writer.WriteNumber("maxHp", role.MaxHp);
                writer.WriteNumber("mp", role.Mp);
                writer.WriteNumber("maxMp", role.MaxMp);
                WriteExperience(writer, "primaryExperience", role.PrimaryExperience);
                writer.WriteStartObject("hiddenExperience");
                foreach (string track in role.HiddenExperience.Keys.OrderBy(name => name, StringComparer.Ordinal))
                    WriteExperience(writer, track, role.HiddenExperience[track]);
                writer.WriteEndObject();
                writer.WriteStartArray("equipment");
                foreach (int word in role.Equipment) writer.WriteNumberValue(word);
                writer.WriteEndArray();
                writer.WriteStartArray("magics");
                foreach (int word in role.Magics) writer.WriteNumberValue(word);
                writer.WriteEndArray();
                writer.WriteNumber("coveredByRoleId", role.CoveredByRoleId);
                writer.WriteNumber("attack", role.Attack);
                writer.WriteNumber("magicPower", role.MagicPower);
                writer.WriteNumber("defense", role.Defense);
                writer.WriteNumber("dexterity", role.Dexterity);
                writer.WriteNumber("fleeRate", role.FleeRate);
                if (role.SpriteNum is { } spriteNum)
                    writer.WriteNumber("spriteNum", spriteNum);
                if (role.BattleSprite is { } battleSprite)
                    writer.WriteNumber("battleSprite", battleSprite);
                if (role.Avatar is { } avatar) writer.WriteNumber("avatar", avatar);
                if (role.NameWord is { } nameWord) writer.WriteNumber("nameWord", nameWord);
                if (role.AttackAll is { } attackAll) writer.WriteNumber("attackAll", attackAll);
                if (role.PoisonResistance is { } poisonResistance) writer.WriteNumber("poisonResistance", poisonResistance);
                if (role.ElementalResistance is { } elementalResistance)
                {
                    writer.WriteStartArray("elementalResistance");
                    foreach (int word in elementalResistance) writer.WriteNumberValue(word);
                    writer.WriteEndArray();
                }
                if (role.WalkFrames is { } walkFrames) writer.WriteNumber("walkFrames", walkFrames);
                if (role.CooperativeMagic is { } cooperativeMagic) writer.WriteNumber("cooperativeMagic", cooperativeMagic);
                if (role.DeathSound is { } deathSound) writer.WriteNumber("deathSound", deathSound);
                if (role.AttackSound is { } attackSound) writer.WriteNumber("attackSound", attackSound);
                if (role.WeaponSound is { } weaponSound) writer.WriteNumber("weaponSound", weaponSound);
                if (role.CriticalSound is { } criticalSound) writer.WriteNumber("criticalSound", criticalSound);
                if (role.MagicSound is { } magicSound) writer.WriteNumber("magicSound", magicSound);
                if (role.CoverSound is { } coverSound) writer.WriteNumber("coverSound", coverSound);
                if (role.DyingSound is { } dyingSound) writer.WriteNumber("dyingSound", dyingSound);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteStartArray("partyRoleIds");
            foreach (int roleId in save.PartyRoleIds) writer.WriteNumberValue(roleId);
            writer.WriteEndArray();
            writer.WriteStartArray("inventory");
            foreach (PlayerSaveInventorySlot slot in save.Inventory)
            {
                writer.WriteStartObject();
                writer.WriteNumber("itemId", slot.ItemId);
                writer.WriteNumber("amount", slot.Amount);
                writer.WriteNumber("amountInUse", slot.AmountInUse);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteNumber("cash", save.Cash);
            writer.WriteStartObject("world");
            writer.WriteNumber("sceneId", save.World.SceneId);
            writer.WriteStartObject("leader");
            writer.WriteNumber("x", save.World.Leader.X);
            writer.WriteNumber("y", save.World.Leader.Y);
            writer.WriteNumber("direction", save.World.Leader.Direction);
            writer.WriteNumber("layer", save.World.Leader.Layer);
            writer.WriteNumber("stepPhase", save.World.Leader.StepPhase);
            writer.WriteEndObject();
            writer.WriteStartArray("objects");
            foreach (PlayerSaveObject obj in save.World.Objects)
            {
                writer.WriteStartObject();
                writer.WriteNumber("objectId", obj.ObjectId);
                writer.WriteNumber("x", obj.X);
                writer.WriteNumber("y", obj.Y);
                writer.WriteNumber("direction", obj.Direction);
                writer.WriteNumber("currentFrame", obj.CurrentFrame);
                writer.WriteNumber("state", obj.State);
                writer.WriteNumber("vanishTime", obj.VanishTime);
                writer.WriteNumber("triggerMode", obj.TriggerMode);
                writer.WriteNumber("triggerEntry", obj.TriggerEntry);
                writer.WriteNumber("autoEntry", obj.AutoEntry);
                writer.WriteNumber("autoIdleCount", obj.AutoIdleCount);
                writer.WriteNumber("triggerIdleCount", obj.TriggerIdleCount);
                if (obj.Layer is { } layer)
                    writer.WriteNumber("layer", layer);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteStartArray("sceneScripts");
            foreach (PlayerSaveSceneScript sceneScript in save.World.SceneScripts)
            {
                writer.WriteStartObject();
                writer.WriteNumber("sceneId", sceneScript.SceneId);
                writer.WriteNumber("mapId", sceneScript.MapId);
                writer.WriteNumber("onEnterEntry", sceneScript.OnEnterEntry);
                writer.WriteNumber("onTeleportEntry", sceneScript.OnTeleportEntry);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteStartArray("objectScripts");
            foreach (PlayerSaveObjectScript objectScript in save.World.ObjectScripts)
            {
                writer.WriteStartObject();
                writer.WriteNumber("objectId", objectScript.ObjectId);
                writer.WriteNumber("slotIndex", objectScript.SlotIndex);
                writer.WriteNumber("entry", objectScript.Entry);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteNumber("battlefield", save.World.Battlefield);
            writer.WriteNumber("battleMusic", save.World.BattleMusic);
            writer.WriteNumber("collectValue", save.World.CollectValue);
            writer.WriteNumber("screenWave", save.World.ScreenWave);
            writer.WriteNumber("chaseRange", save.World.ChaseRange);
            writer.WriteNumber("chaseSpeedChangeCycles", save.World.ChaseSpeedChangeCycles);
            writer.WriteBoolean("nightPalette", save.World.NightPalette);
            writer.WriteStartArray("followers");
            foreach (int follower in save.World.Followers) writer.WriteNumberValue(follower);
            writer.WriteEndArray();
            writer.WriteStartArray("trail");
            foreach (PlayerSaveTrailSlot trailSlot in save.World.Trail)
            {
                writer.WriteStartObject();
                writer.WriteNumber("x", trailSlot.X);
                writer.WriteNumber("y", trailSlot.Y);
                writer.WriteNumber("direction", trailSlot.Direction);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            if (save.World.Music is { } music)
            {
                writer.WriteStartObject("music");
                writer.WriteNumber("musicId", music.MusicId);
                writer.WriteNumber("mode", music.Mode);
                writer.WriteEndObject();
            }
            if (save.World.PartyOffsetX is { } partyOffsetX)
                writer.WriteNumber("partyOffsetX", partyOffsetX);
            if (save.World.PartyOffsetY is { } partyOffsetY)
                writer.WriteNumber("partyOffsetY", partyOffsetY);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return buffer.ToArray();
    }

    /// <summary>Strictly decodes and validates a v2 save from its UTF-8 bytes against the
    /// prepared gameplay <paramref name="expectedContentIdentity"/>. Validates
    /// <c>$.formatVersion == 2</c> FIRST on the root object so v1 or any non-2 payload rejects
    /// immediately without migration, partial application, or fallback.</summary>
    public static PlayerSaveV2 Decode(ReadOnlyMemory<byte> utf8Bytes, string expectedContentIdentity)
    {
        if (utf8Bytes.Length > PlayerSaveContract.MaxFileBytes)
            throw new InvalidDataException(
                $"$ : the save is {utf8Bytes.Length} bytes, over the frozen {PlayerSaveContract.MaxFileBytes}-byte pre-decode cap; rejected before decoding.");
        if (!Utf8.IsValid(utf8Bytes.Span))
            throw new InvalidDataException("$ : the save bytes are not valid UTF-8; rejected before decoding.");
        if (string.IsNullOrWhiteSpace(expectedContentIdentity)
            || expectedContentIdentity.Length > PlayerSaveContract.MaxContentIdentityChars)
            throw new InvalidDataException(
                "$.contentIdentity: the expected gameplay content identity is missing or malformed; a save is never validated against an empty context.");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8Bytes, DocumentOptions);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException(
                $"$ : the save is not well-formed JSON within depth {MaxJsonDepth}: {error.Message}", error);
        }
        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("$ : the save root must be a JSON object.");

            // First-priority root version gate (#289 / #283 3A): $.formatVersion MUST be exactly 2;
            // v1 or any non-2 value rejects immediately before any other field validation.
            if (!root.TryGetProperty("formatVersion", out JsonElement versionElement))
                throw new InvalidDataException("$.formatVersion: the field is required; a missing version never migrates.");
            int formatVersion = Integer(versionElement, "$.formatVersion");
            if (formatVersion != PlayerSaveContract.CurrentVersion)
                throw new InvalidDataException(
                    $"$.formatVersion: expected exactly {PlayerSaveContract.CurrentVersion}; version {formatVersion} is unsupported and never migrates.");
            RejectDuplicateKeys(root, "$");
            Keys(root, "$", RootFields);

            int saveSlot = Integer(root.GetProperty("saveSlot"), "$.saveSlot");
            int savedTimes = Integer(root.GetProperty("savedTimes"), "$.savedTimes");
            string contentIdentity = Text(root.GetProperty("contentIdentity"), "$.contentIdentity");
            if (!string.Equals(contentIdentity, expectedContentIdentity, StringComparison.Ordinal))
                throw new InvalidDataException(
                    $"$.contentIdentity: the save is bound to gameplay content '{contentIdentity}', which is not the prepared context '{expectedContentIdentity}'.");

            JsonElement rolesElement = ArrayField(root, "roles", "$", PlayerSaveContract.RoleCount);
            var roles = new List<PlayerSaveRole>(rolesElement.GetArrayLength());
            int roleIndex = 0;
            foreach (JsonElement roleElement in rolesElement.EnumerateArray())
                roles.Add(Role(roleElement, $"$.roles[{roleIndex++}]"));
            if (roles.Count != PlayerSaveContract.RoleCount)
                throw new InvalidDataException(
                    $"$.roles: expected exactly {PlayerSaveContract.RoleCount} role records, found {roles.Count}.");

            int[] partyRoleIds = WordArrayField(root, "partyRoleIds", "$", 1, PlayerSaveContract.MaxPartyMembers);

            JsonElement inventoryElement = ArrayField(root, "inventory", "$", PlayerSaveContract.InventoryCapacity);
            var inventory = new List<PlayerSaveInventorySlot>(inventoryElement.GetArrayLength());
            int inventoryIndex = 0;
            foreach (JsonElement slotElement in inventoryElement.EnumerateArray())
            {
                string path = $"$.inventory[{inventoryIndex++}]";
                Keys(slotElement, path, InventorySlotFields);
                inventory.Add(new PlayerSaveInventorySlot(
                    Integer(slotElement.GetProperty("itemId"), path + ".itemId"),
                    Integer(slotElement.GetProperty("amount"), path + ".amount"),
                    Integer(slotElement.GetProperty("amountInUse"), path + ".amountInUse")));
            }

            JsonElement cashElement = root.GetProperty("cash");
            if (cashElement.ValueKind != JsonValueKind.Number || !cashElement.TryGetInt64(out long cash)
                || cash is < 0 or > uint.MaxValue)
                throw new InvalidDataException("$.cash: expected an integer in 0..4294967295 (DWORD).");

            return new PlayerSaveV2(formatVersion, saveSlot, savedTimes, contentIdentity, roles, partyRoleIds,
                inventory, (uint)cash, World(root.GetProperty("world")));
        }
    }

    private static void WriteExperience(Utf8JsonWriter writer, string name, PlayerSaveExperience experience)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("value", experience.Value);
        writer.WriteNumber("level", experience.Level);
        writer.WriteNumber("count", experience.Count);
        writer.WriteEndObject();
    }

    private static void RejectDuplicateKeys(JsonElement element, string context)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!keys.Add(property.Name))
                    throw new InvalidDataException($"{context}: duplicate JSON key '{property.Name}'.");
                RejectDuplicateKeys(property.Value, context + "." + property.Name);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
                RejectDuplicateKeys(item, $"{context}[{index++}]");
        }
    }

    private static void Keys(JsonElement element, string context, string[] required, string[]? optional = null)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{context}: expected a JSON object.");
        foreach (JsonProperty property in element.EnumerateObject())
            if (!required.Contains(property.Name, StringComparer.Ordinal)
                && (optional is null || !optional.Contains(property.Name, StringComparer.Ordinal)))
                throw new InvalidDataException($"{context}: unknown field '{property.Name}'.");
        foreach (string key in required)
            if (!element.TryGetProperty(key, out _))
                throw new InvalidDataException($"{context}: the field '{key}' is required.");
    }

    private static int Integer(JsonElement element, string path) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int value)
            ? value
            : throw new InvalidDataException($"{path}: expected an integer.");

    private static bool Boolean(JsonElement element, string path) =>
        element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new InvalidDataException($"{path}: expected a boolean."),
        };

    private static string Text(JsonElement element, string path) =>
        element.ValueKind == JsonValueKind.String
            ? element.GetString()!
            : throw new InvalidDataException($"{path}: expected a string.");

    private static short Short(JsonElement element, string path) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int value)
            && value is >= short.MinValue and <= short.MaxValue
            ? (short)value
            : throw new InvalidDataException($"{path}: expected a signed SHORT (-32768..32767).");

    private static JsonElement ObjectField(JsonElement parent, string name, string parentPath)
    {
        JsonElement element = parent.GetProperty(name);
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{parentPath}.{name}: expected a JSON object.");
        return element;
    }

    private static JsonElement ArrayField(JsonElement parent, string name, string parentPath, int maxCount)
    {
        string path = parentPath + "." + name;
        JsonElement element = parent.GetProperty(name);
        if (element.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"{path}: expected a JSON array.");
        if (element.GetArrayLength() > maxCount)
            throw new InvalidDataException($"{path}: expected at most {maxCount} entries, found {element.GetArrayLength()}.");
        return element;
    }

    private static int[] WordArrayField(JsonElement parent, string name, string parentPath, int minCount, int maxCount)
    {
        JsonElement element = ArrayField(parent, name, parentPath, maxCount);
        int length = element.GetArrayLength();
        if (length < minCount)
            throw new InvalidDataException(
                $"{parentPath}.{name}: expected {(minCount == maxCount ? $"exactly {minCount}" : $"at least {minCount}")} entries, found {length}.");
        var words = new int[length];
        int index = 0;
        foreach (JsonElement item in element.EnumerateArray())
        {
            words[index] = Integer(item, $"{parentPath}.{name}[{index}]");
            index++;
        }
        return words;
    }

    private static PlayerSaveExperience Experience(JsonElement element, string path)
    {
        Keys(element, path, ExperienceFields);
        return new PlayerSaveExperience(
            Integer(element.GetProperty("value"), path + ".value"),
            Integer(element.GetProperty("level"), path + ".level"),
            Integer(element.GetProperty("count"), path + ".count"));
    }

    private static PlayerSaveRole Role(JsonElement element, string path)
    {
        Keys(element, path, RoleFields, RoleOptionalFields);
        JsonElement hiddenElement = ObjectField(element, "hiddenExperience", path);
        var hidden = new Dictionary<string, PlayerSaveExperience>(StringComparer.Ordinal);
        foreach (JsonProperty property in hiddenElement.EnumerateObject())
        {
            if (hidden.Count >= PlayerSaveContract.MaxHiddenExperienceTracks)
                throw new InvalidDataException(
                    $"{path}.hiddenExperience: expected at most {PlayerSaveContract.MaxHiddenExperienceTracks} named tracks.");
            hidden.Add(property.Name, Experience(property.Value, $"{path}.hiddenExperience.{property.Name}"));
        }
        int? Optional(string name) => element.TryGetProperty(name, out var value) ? Integer(value, path + "." + name) : null;
        return new PlayerSaveRole(
            Integer(element.GetProperty("roleId"), path + ".roleId"),
            Integer(element.GetProperty("level"), path + ".level"),
            Integer(element.GetProperty("hp"), path + ".hp"),
            Integer(element.GetProperty("maxHp"), path + ".maxHp"),
            Integer(element.GetProperty("mp"), path + ".mp"),
            Integer(element.GetProperty("maxMp"), path + ".maxMp"),
            Experience(element.GetProperty("primaryExperience"), path + ".primaryExperience"),
            hidden,
            WordArrayField(element, "equipment", path, PlayerSaveContract.EquipmentSlotCount, PlayerSaveContract.EquipmentSlotCount),
            WordArrayField(element, "magics", path, 0, PlayerSaveContract.MaxLearnedMagics),
            Integer(element.GetProperty("coveredByRoleId"), path + ".coveredByRoleId"),
            Integer(element.GetProperty("attack"), path + ".attack"),
            Integer(element.GetProperty("magicPower"), path + ".magicPower"),
            Integer(element.GetProperty("defense"), path + ".defense"),
            Integer(element.GetProperty("dexterity"), path + ".dexterity"),
            Integer(element.GetProperty("fleeRate"), path + ".fleeRate"),
            Optional("spriteNum"), Optional("battleSprite"), Optional("avatar"), Optional("nameWord"),
            Optional("attackAll"), Optional("poisonResistance"),
            element.TryGetProperty("elementalResistance", out _) ? WordArrayField(element, "elementalResistance", path, 5, 5) : null,
            Optional("walkFrames"), Optional("cooperativeMagic"),
            new PlayerSaveRoleSounds
            {
                Death = Optional("deathSound"), Attack = Optional("attackSound"), Weapon = Optional("weaponSound"),
                Critical = Optional("criticalSound"), Magic = Optional("magicSound"),
                Cover = Optional("coverSound"), Dying = Optional("dyingSound")
            });
    }

    private static PlayerSaveWorld World(JsonElement element)
    {
        Keys(element, "$.world", WorldFields, WorldOptionalFields);
        JsonElement leaderElement = ObjectField(element, "leader", "$.world");
        Keys(leaderElement, "$.world.leader", LeaderFields);

        JsonElement objectsElement = ArrayField(element, "objects", "$.world", PlayerSaveContract.MaxEventObjects);
        var objects = new List<PlayerSaveObject>(objectsElement.GetArrayLength());
        int objectIndex = 0;
        foreach (JsonElement objectElement in objectsElement.EnumerateArray())
        {
            string path = $"$.world.objects[{objectIndex++}]";
            Keys(objectElement, path, ObjectFields, ObjectOptionalFields);
            int? layer = objectElement.TryGetProperty("layer", out JsonElement layerElement)
                ? Integer(layerElement, path + ".layer")
                : null;
            objects.Add(new PlayerSaveObject(
                Integer(objectElement.GetProperty("objectId"), path + ".objectId"),
                Integer(objectElement.GetProperty("x"), path + ".x"),
                Integer(objectElement.GetProperty("y"), path + ".y"),
                Integer(objectElement.GetProperty("direction"), path + ".direction"),
                Integer(objectElement.GetProperty("currentFrame"), path + ".currentFrame"),
                Integer(objectElement.GetProperty("state"), path + ".state"),
                Integer(objectElement.GetProperty("vanishTime"), path + ".vanishTime"),
                Integer(objectElement.GetProperty("triggerMode"), path + ".triggerMode"),
                Integer(objectElement.GetProperty("triggerEntry"), path + ".triggerEntry"),
                Integer(objectElement.GetProperty("autoEntry"), path + ".autoEntry"),
                Integer(objectElement.GetProperty("autoIdleCount"), path + ".autoIdleCount"),
                Integer(objectElement.GetProperty("triggerIdleCount"), path + ".triggerIdleCount"),
                layer));
        }

        JsonElement sceneScriptsElement = ArrayField(element, "sceneScripts", "$.world", PlayerSaveContract.MaxSceneScriptEntries);
        var sceneScripts = new List<PlayerSaveSceneScript>(sceneScriptsElement.GetArrayLength());
        int sceneScriptIndex = 0;
        foreach (JsonElement sceneScriptElement in sceneScriptsElement.EnumerateArray())
        {
            string path = $"$.world.sceneScripts[{sceneScriptIndex++}]";
            Keys(sceneScriptElement, path, SceneScriptFields);
            sceneScripts.Add(new PlayerSaveSceneScript(
                Integer(sceneScriptElement.GetProperty("sceneId"), path + ".sceneId"),
                Integer(sceneScriptElement.GetProperty("mapId"), path + ".mapId"),
                Integer(sceneScriptElement.GetProperty("onEnterEntry"), path + ".onEnterEntry"),
                Integer(sceneScriptElement.GetProperty("onTeleportEntry"), path + ".onTeleportEntry")));
        }

        JsonElement objectScriptsElement = ArrayField(element, "objectScripts", "$.world", PlayerSaveContract.MaxObjectScriptEntries);
        var objectScripts = new List<PlayerSaveObjectScript>(objectScriptsElement.GetArrayLength());
        int objectScriptIndex = 0;
        foreach (JsonElement objectScriptElement in objectScriptsElement.EnumerateArray())
        {
            string path = $"$.world.objectScripts[{objectScriptIndex++}]";
            Keys(objectScriptElement, path, ObjectScriptFields);
            objectScripts.Add(new PlayerSaveObjectScript(
                Integer(objectScriptElement.GetProperty("objectId"), path + ".objectId"),
                Integer(objectScriptElement.GetProperty("slotIndex"), path + ".slotIndex"),
                Integer(objectScriptElement.GetProperty("entry"), path + ".entry")));
        }

        int[] followers = WordArrayField(element, "followers", "$.world", 0, PlayerSaveContract.MaxFollowers);

        JsonElement trailElement = ArrayField(element, "trail", "$.world", PlayerSaveContract.TrailLength);
        if (trailElement.GetArrayLength() != PlayerSaveContract.TrailLength)
            throw new InvalidDataException(
                $"$.world.trail: expected exactly {PlayerSaveContract.TrailLength} entries, found {trailElement.GetArrayLength()}.");
        var trail = new List<PlayerSaveTrailSlot>(PlayerSaveContract.TrailLength);
        int trailIndex = 0;
        foreach (JsonElement slotElement in trailElement.EnumerateArray())
        {
            string path = $"$.world.trail[{trailIndex++}]";
            Keys(slotElement, path, TrailSlotFields);
            trail.Add(new PlayerSaveTrailSlot(
                Short(slotElement.GetProperty("x"), path + ".x"),
                Short(slotElement.GetProperty("y"), path + ".y"),
                Integer(slotElement.GetProperty("direction"), path + ".direction")));
        }

        PlayerSaveMusic? music = null;
        if (element.TryGetProperty("music", out JsonElement musicElement))
        {
            if (musicElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("$.world.music: expected a JSON object; an absent word is the only null form.");
            Keys(musicElement, "$.world.music", MusicFields);
            music = new PlayerSaveMusic(
                Integer(musicElement.GetProperty("musicId"), "$.world.music.musicId"),
                Integer(musicElement.GetProperty("mode"), "$.world.music.mode"));
        }

        int? partyOffsetX = element.TryGetProperty("partyOffsetX", out JsonElement partyOffsetXElement)
            ? Integer(partyOffsetXElement, "$.world.partyOffsetX")
            : null;
        int? partyOffsetY = element.TryGetProperty("partyOffsetY", out JsonElement partyOffsetYElement)
            ? Integer(partyOffsetYElement, "$.world.partyOffsetY")
            : null;

        return new PlayerSaveWorld(
            Integer(element.GetProperty("sceneId"), "$.world.sceneId"),
            new PlayerSaveLeader(
                Short(leaderElement.GetProperty("x"), "$.world.leader.x"),
                Short(leaderElement.GetProperty("y"), "$.world.leader.y"),
                Integer(leaderElement.GetProperty("direction"), "$.world.leader.direction"),
                Integer(leaderElement.GetProperty("layer"), "$.world.leader.layer"),
                Integer(leaderElement.GetProperty("stepPhase"), "$.world.leader.stepPhase")),
            objects, sceneScripts, objectScripts,
            Integer(element.GetProperty("battlefield"), "$.world.battlefield"), music,
            Integer(element.GetProperty("battleMusic"), "$.world.battleMusic"),
            Integer(element.GetProperty("collectValue"), "$.world.collectValue"),
            Integer(element.GetProperty("screenWave"), "$.world.screenWave"),
            Integer(element.GetProperty("chaseRange"), "$.world.chaseRange"),
            Integer(element.GetProperty("chaseSpeedChangeCycles"), "$.world.chaseSpeedChangeCycles"),
            Boolean(element.GetProperty("nightPalette"), "$.world.nightPalette"),
            followers, trail, partyOffsetX, partyOffsetY);
    }
}
