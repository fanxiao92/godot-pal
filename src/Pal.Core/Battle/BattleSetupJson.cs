using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Diagnostics.CodeAnalysis;

namespace Pal.Core.Battle;

/// <summary>Text-only codec. The host owns files; canonical ordering also defines event hashes.</summary>
public static class BattleSetupJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize(BattleSetup setup) => Canonical(setup);
    internal static T? Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
    public static BattleSetup Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        BattleSetup setup;
        try
        {
            setup = JsonSerializer.Deserialize<BattleSetup>(json, Options)
                ?? throw new InvalidDataException("Battle setup is null.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"Battle setup JSON is malformed at {error.Path ?? "$"}.", error);
        }
        if (setup.FormatVersion != 1 || string.IsNullOrWhiteSpace(setup.DataVersion))
            throw new InvalidDataException("Battle setup requires formatVersion 1 and a dataVersion.");
        Validate(setup);
        return setup;
    }

    private static void Validate(BattleSetup setup)
    {
        static void Require([DoesNotReturnIf(false)] bool valid, string path)
        {
            if (!valid) throw new InvalidDataException($"Battle setup {path} is missing or invalid.");
        }
        static void Rows<T>(IReadOnlyList<T>? rows, string path) =>
            Require(rows is not null && rows.All(row => row is not null), path);

        Require(setup.Configuration is not null, "configuration");
        Require(Enum.IsDefined(setup.Configuration.Source), "configuration.source");
        Require(Enum.IsDefined(setup.Configuration.Goal), "configuration.goal");
        Require(setup.State is not null, "state");
        var state = setup.State;
        Rows(state.PartyRoleIds, "state.partyRoleIds");
        Rows(state.Roles, "state.roles");
        Require(state.PartyRoleIds.Count is >= 1 and <= 5 && state.PartyRoleIds.Distinct().Count() == state.PartyRoleIds.Count
            && state.PartyRoleIds.Contains(state.LeaderRoleId), "state.partyRoleIds");
        Require(state.Roles.Select(role => role.RoleId).Distinct().Count() == state.Roles.Count
            && state.PartyRoleIds.All(id => state.Roles.Any(role => role.RoleId == id)), "state.roles");
        Rows(setup.CombatRoleIds, "combatRoleIds");
        var combat = setup.CombatRoleIds.Count == 0 ? state.PartyRoleIds : setup.CombatRoleIds;
        Require(combat.Count is >= 1 and <= 3 && combat.Distinct().Count() == combat.Count
            && combat.All(id => state.Roles.Any(role => role.RoleId == id)), "combatRoleIds");
        foreach (var role in state.Roles)
        {
            Require(role.HiddenExperience is not null && role.PrimaryExperience is not null, "state.roles.experience");
            Rows(role.Equipment, "state.roles.equipment");
            Rows(role.Magics, "state.roles.magics");
            Rows(role.Statuses, "state.roles.statuses");
        }
        Require(state.Equipment is not null, "state.equipment");
        Rows(state.Equipment.Items, "state.equipment.items");
        Rows(state.Equipment.Statuses, "state.equipment.statuses");
        Rows(state.Equipment.Registers, "state.equipment.registers");
        Require(state.Equipment.Registers.All(row => row.Fields is not null), "state.equipment.registers.fields");
        Rows(state.Poisons, "state.poisons");
        Require(state.Poisons.Select(row => row.RoleId).Order().SequenceEqual(state.PartyRoleIds.Order()), "state.poisons");
        foreach (var row in state.Poisons) Rows(row.Slots, "state.poisons.slots");
        if (state.Inventory is not null) Rows(state.Inventory, "state.inventory");
        Rows(state.ObjectScripts, "state.objectScripts");
        Require(state.ObjectScripts.Select(row => (row.ObjectId, row.SlotIndex)).Distinct().Count() == state.ObjectScripts.Count,
            "state.objectScripts");
        Rows(state.MagicDamage, "state.magicDamage");
        Require(state.MagicDamage.Select(row => row.MagicNumber).Distinct().Count() == state.MagicDamage.Count, "state.magicDamage");
        Rows(state.PoisonLevels, "state.poisonLevels");
        Require(state.PoisonLevels.Select(row => row.PoisonId).Distinct().Count() == state.PoisonLevels.Count, "state.poisonLevels");
        Require(state.Script is not null, "state.script");
        Rows(state.Script.Objects, "state.script.objects");
        Require(state.Script.Objects.Select(row => row.Id).Distinct().Count() == state.Script.Objects.Count, "state.script.objects");
        Rows(state.Script.SceneScripts, "state.script.sceneScripts");
        Require(state.Script.SceneScripts.Select(row => row.SceneId).Distinct().Count() == state.Script.SceneScripts.Count,
            "state.script.sceneScripts");
        Rows(state.Script.ActiveObjectIds, "state.script.activeObjectIds");
        Rows(state.Script.PartyTrail, "state.script.partyTrail");
        Require(Enum.IsDefined(state.Script.UpdatePolicy), "state.script.updatePolicy");
        Require(state.Script.Objects.All(row => row.Id is > 0 and <= 65535
            && row.SpriteFrames is >= 0 and <= 65535 && row.SpriteNumber is >= 0 and <= 65535), "state.script.objects");
        Require(state.Script.ActiveObjectIds.Distinct().Count() == state.Script.ActiveObjectIds.Count
            && state.Script.ActiveObjectIds.All(id => state.Script.Objects.Any(row => row.Id == id)), "state.script.activeObjectIds");
        Require(state.Script.DialogueContext is not null, "state.script.dialogueContext");
        Require(state.Script.Audio is not null && state.Script.Audio.BattleMusicId >= 0
            && (state.Script.Audio.Music is null || state.Script.Audio.Music.MusicId >= 0), "state.script.audio");
        Rows(state.Script.SoundRequests, "state.script.soundRequests");
        Require(state.Script.Screen is not null, "state.script.screen");
        Rows(state.Script.Screen.BufferOperations, "state.script.screen.bufferOperations");
        Require(state.Script.Screen.Animation.ShakeTime >= 0 && state.Script.Screen.Animation.Wave is >= 0 and <= 65535
            && state.Script.Screen.Animation.WavePhase is >= 0 and < 32, "state.script.screen.animation");
        Require(state.Script.Palette is not null && state.Script.Palette.PaletteId is >= 0 and <= 65535,
            "state.script.palette");
        Require(state.Script.DialogueContext.Box is "upper" or "lower" or "center" or "centerWindow"
            && state.Script.DialogueContext.PortraitId is >= 0 and <= 65535
            && state.Script.DialogueContext.Color is >= 0 and <= 65535
            && state.Script.DialogueContext.DelayMilliseconds >= 0, "state.script.dialogueContext");
        Rows(state.Script.Followers, "state.script.followers");
        Rows(state.Script.PartyMemberPoses, "state.script.partyMemberPoses");
        Rows(state.Script.SceneMaps, "state.script.sceneMaps");
        Require(state.Script.SceneMaps.Select(row => row.SceneId).Distinct().Count() == state.Script.SceneMaps.Count,
            "state.script.sceneMaps");
        Rows(state.Script.PlayerSprites, "state.script.playerSprites");
        Require(state.Script.PlayerSprites.Select(row => row.RoleId).Distinct().Count() == state.Script.PlayerSprites.Count,
            "state.script.playerSprites");
        if (state.Script.Collision is { } collision)
        {
            Rows(collision.MapCells, "state.script.collision.mapCells");
            Require(collision.MapCells.Count == 16384, "state.script.collision.mapCells");
            Rows(collision.Objects, "state.script.collision.objects");
            Require(collision.Objects.Select(row => row.Id).Distinct().Count() == collision.Objects.Count
                && collision.Objects.All(row => row.Id is > 0 and <= 65535), "state.script.collision.objects");
        }
    }

    internal static string Canonical<T>(T value)
    {
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(value, Options));
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) Write(writer, document.RootElement);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(value))));

    private static void Write(Utf8JsonWriter writer, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                writer.WritePropertyName(property.Name);
                Write(writer, property.Value);
            }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var element in value.EnumerateArray()) Write(writer, element);
            writer.WriteEndArray();
        }
        else value.WriteTo(writer);
    }
}
