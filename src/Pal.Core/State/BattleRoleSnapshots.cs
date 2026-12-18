using System.Collections.ObjectModel;
using System.Text.Json;

namespace Pal.Core.State;

public sealed record BattleExperienceSnapshot(int Value, int Level, int Count);

public sealed record BattleRoleSnapshot(
    int RoleId, int Level, int Hp, int MaxHp, int Mp, int MaxMp,
    BattleExperienceSnapshot PrimaryExperience,
    IReadOnlyDictionary<string, BattleExperienceSnapshot> HiddenExperience,
    IReadOnlyList<int> Equipment, IReadOnlyList<int> Magics, IReadOnlyList<int> Statuses, int CoveredByRoleId,
    int Attack = 0, int MagicPower = 0, int Defense = 0, int Dexterity = 0, int FleeRate = 0)
{
    private static readonly IReadOnlyList<int> DefaultElementalResistance = Array.AsReadOnly(new int[5]);

    /// <summary>PLAYERROLES field 0 (rgwAvatar).</summary>
    public int Avatar { get; init; }
    /// <summary>PLAYERROLES field 1 (rgwSpriteNumInBattle).</summary>
    public int BattleSprite { get; init; }
    /// <summary>PLAYERROLES field 2 (rgwSpriteNum).</summary>
    public int SpriteNum { get; init; }
    /// <summary>PLAYERROLES field 3 (rgwName): object/word ID checked by 0x0079 roleInPartyJump.</summary>
    public int NameWord { get; init; }
    /// <summary>PLAYERROLES field 4 (rgwAttackAll).</summary>
    public int AttackAll { get; init; }
    /// <summary>PLAYERROLES field 22 (rgwPoisonResistance).</summary>
    public int PoisonResistance { get; init; }
    /// <summary>PLAYERROLES fields 23..27 (rgwElementalResistance[5]).</summary>
    public IReadOnlyList<int> ElementalResistance { get; init; } = DefaultElementalResistance;
    /// <summary>PLAYERROLES field 64 (rgwWalkFrames).</summary>
    public int WalkFrames { get; init; }
    /// <summary>PLAYERROLES field 65 (rgwCooperativeMagic).</summary>
    public int CooperativeMagic { get; init; }
    // PLAYERROLES 68..74. Older battle inputs carry sounds only on the fixed player.
    public int? DeathSound { get; init; }
    public int? AttackSound { get; init; }
    public int? WeaponSound { get; init; }
    public int? CriticalSound { get; init; }
    public int? MagicSound { get; init; }
    public int? CoverSound { get; init; }
    public int? DyingSound { get; init; }
}

public sealed class BattleExperienceState
{
    public int Value { get; set; }
    public int Level { get; set; }
    public int Count { get; set; }
    internal BattleExperienceState(BattleExperienceSnapshot source) => (Value, Level, Count) = (source.Value, source.Level, source.Count);
}

public sealed class BattleRoleState
{
    public int RoleId { get; }
    public int Level { get; set; }
    public int Hp { get; set; }
    public int MaxHp { get; set; }
    public int Mp { get; set; }
    public int MaxMp { get; set; }
    /// <summary>The five base PLAYERROLES panel words PAL_PlayerLevelUp and the hidden tracks grow
    /// (global.c 2347, battle.c 1258). Absent declarations carry zero, like the combat player's
    /// optional magicPower/fleeRate words.</summary>
    public int Attack { get; set; }
    public int MagicPower { get; set; }
    public int Defense { get; set; }
    public int Dexterity { get; set; }
    public int FleeRate { get; set; }
    public BattleExperienceState PrimaryExperience { get; }
    public Dictionary<string, BattleExperienceState> HiddenExperience { get; }
    public int[] Equipment { get; }
    public int[] Magics { get; set; }
    public int[] Statuses { get; }
    public int CoveredByRoleId { get; set; }
    public int Avatar { get; set; }
    public int BattleSprite { get; set; }
    public int SpriteNum { get; set; }
    public int NameWord { get; set; }
    public int AttackAll { get; set; }
    public int PoisonResistance { get; set; }
    public int[] ElementalResistance { get; }
    public int WalkFrames { get; set; }
    public int CooperativeMagic { get; set; }
    public int? DeathSound { get; }
    public int? AttackSound { get; }
    public int? WeaponSound { get; }
    public int? CriticalSound { get; }
    public int? MagicSound { get; }
    public int? CoverSound { get; }
    public int? DyingSound { get; }

    internal BattleRoleState(BattleRoleSnapshot source)
    {
        (RoleId, Level, Hp, MaxHp, Mp, MaxMp, CoveredByRoleId) =
            (source.RoleId, source.Level, source.Hp, source.MaxHp, source.Mp, source.MaxMp, source.CoveredByRoleId);
        (Attack, MagicPower, Defense, Dexterity, FleeRate) =
            (source.Attack, source.MagicPower, source.Defense, source.Dexterity, source.FleeRate);
        (Avatar, BattleSprite, SpriteNum, NameWord, AttackAll, PoisonResistance, WalkFrames, CooperativeMagic) =
            (source.Avatar, source.BattleSprite, source.SpriteNum, source.NameWord, source.AttackAll, source.PoisonResistance, source.WalkFrames, source.CooperativeMagic);
        ElementalResistance = source.ElementalResistance is { Count: 5 } elem ? elem.ToArray() : new int[5];
        (DeathSound, AttackSound, WeaponSound, CriticalSound, MagicSound, CoverSound, DyingSound) =
            (source.DeathSound, source.AttackSound, source.WeaponSound, source.CriticalSound, source.MagicSound, source.CoverSound, source.DyingSound);
        PrimaryExperience = new(source.PrimaryExperience);
        HiddenExperience = source.HiddenExperience.ToDictionary(pair => pair.Key, pair => new BattleExperienceState(pair.Value), StringComparer.Ordinal);
        Equipment = source.Equipment.ToArray();
        Magics = source.Magics.ToArray();
        Statuses = source.Statuses.ToArray();
    }
}

internal static class BattleRoleSnapshotHelper
{
    internal static bool SameValues(BattleRoleSnapshot first, BattleRoleSnapshot second) =>
        first == second with
        {
            Equipment = first.Equipment, Magics = first.Magics, Statuses = first.Statuses,
            HiddenExperience = first.HiddenExperience, ElementalResistance = first.ElementalResistance
        }
        && first.Equipment.SequenceEqual(second.Equipment)
        && first.Magics.SequenceEqual(second.Magics)
        && first.Statuses.SequenceEqual(second.Statuses)
        && first.ElementalResistance.SequenceEqual(second.ElementalResistance)
        && first.HiddenExperience.Count == second.HiddenExperience.Count
        && first.HiddenExperience.All(pair => second.HiddenExperience.TryGetValue(pair.Key, out var value) && pair.Value == value);

    internal static BattleRoleSnapshot Freeze(BattleRoleSnapshot role) => role with
    {
        HiddenExperience = new ReadOnlyDictionary<string, BattleExperienceSnapshot>(role.HiddenExperience.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal)),
        Equipment = Copy(role.Equipment),
        Magics = Copy(role.Magics),
        Statuses = Copy(role.Statuses),
        ElementalResistance = role.ElementalResistance is { Count: 5 } elem ? Copy(elem) : Array.AsReadOnly(new int[5])
    };

    internal static IReadOnlyList<int> Copy(IReadOnlyList<int> source) =>
        source is null ? throw new InvalidDataException("Required numeric array is null.") : Array.AsReadOnly(source.ToArray());

    internal static BattleRoleSnapshot ParseRole(JsonElement e)
    {
        var hidden = new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal);
        foreach (JsonProperty property in e.GetProperty("hiddenExperience").EnumerateObject())
            if (!property.Name.StartsWith('_')) hidden.Add(property.Name, ParseExperience(property.Value));
        return new(
            e.GetProperty("roleId").GetInt32(),
            e.GetProperty("level").GetInt32(),
            e.GetProperty("hp").GetInt32(),
            e.GetProperty("maxHp").GetInt32(),
            e.GetProperty("mp").GetInt32(),
            e.GetProperty("maxMp").GetInt32(),
            ParseExperience(e.GetProperty("primaryExperience")),
            new ReadOnlyDictionary<string, BattleExperienceSnapshot>(hidden),
            ReadOnlyInts(e.GetProperty("equipment")),
            ReadOnlyInts(e.GetProperty("magics")),
            ReadOnlyInts(e.GetProperty("statuses")),
            e.GetProperty("coveredByRoleId").GetInt32(),
            OptionalInt(e, "attack"),
            OptionalInt(e, "magicPower"),
            OptionalInt(e, "defense"),
            OptionalInt(e, "dexterity"),
            OptionalInt(e, "fleeRate"))
        {
            Avatar = OptionalInt(e, "avatar"),
            BattleSprite = OptionalInt(e, "battleSprite"),
            SpriteNum = OptionalInt(e, "spriteNum"),
            NameWord = OptionalInt(e, "nameWord"),
            AttackAll = OptionalInt(e, "attackAll"),
            PoisonResistance = OptionalInt(e, "poisonResistance"),
            ElementalResistance = e.TryGetProperty("elementalResistance", out JsonElement elem) ? ReadOnlyInts(elem) : Array.AsReadOnly(new int[5]),
            WalkFrames = OptionalInt(e, "walkFrames"),
            CooperativeMagic = OptionalInt(e, "cooperativeMagic")
        };
    }

    private static BattleExperienceSnapshot ParseExperience(JsonElement e) =>
        new(e.GetProperty("value").GetInt32(), e.GetProperty("level").GetInt32(), e.GetProperty("count").GetInt32());

    private static int OptionalInt(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement value) ? value.GetInt32() : 0;

    private static IReadOnlyList<int> ReadOnlyInts(JsonElement value) =>
        Array.AsReadOnly(value.EnumerateArray().Select(x => x.GetInt32()).ToArray());
}
