using System.Collections.ObjectModel;

namespace Pal.Core.State;

/// <summary>Host-owned live role records, seeded once. Role identity is independent of party
/// order or combat capacity; outer content loading owns reconstruction and rebinding.</summary>
public sealed class RoleLiveState
{
    private readonly Dictionary<int, BattleRoleSnapshot> roles;
    public IReadOnlyDictionary<int, BattleRoleSnapshot> Roles { get; }
    // A setup executor may keep its classic lifecycle's participating rows in sync with script
    // writes. Host-owned instances have no subscriber; publishing settled rows is not a script write.
    internal event Action<BattleRoleSnapshot, BattleRoleSnapshot>? ScriptRoleChanged;

    public RoleLiveState(IReadOnlyCollection<BattleRoleSnapshot> initialRoles)
    {
        ArgumentNullException.ThrowIfNull(initialRoles);
        roles = new();
        foreach (var role in initialRoles)
        {
            if (role is null || role.RoleId is < 0 or > 5 || roles.ContainsKey(role.RoleId)
                || !Word(role.Hp) || !Word(role.MaxHp) || !Word(role.Mp) || !Word(role.MaxMp))
                throw new InvalidDataException("Live roles require unique RoleId 0..5 and valid HP/MP WORD values.");
            roles.Add(role.RoleId, BattleRoleSnapshotHelper.Freeze(role));
        }
        Roles = new ReadOnlyDictionary<int, BattleRoleSnapshot>(roles);
    }

    internal void SetVitals(int roleId, int hp, int mp) => SetScriptRole(roleId, roles[roleId] with { Hp = hp, Mp = mp });

    private void SetScriptRole(int roleId, BattleRoleSnapshot next)
    {
        var previous = roles[roleId];
        roles[roleId] = next;
        ScriptRoleChanged?.Invoke(previous, next);
    }

    internal void UpdateRole(int roleId, Func<BattleRoleSnapshot, BattleRoleSnapshot> updater)
    {
        if (!roles.TryGetValue(roleId, out var current))
            throw new InvalidDataException($"Live role {roleId} is not present in RoleLiveState.");
        SetScriptRole(roleId, BattleRoleSnapshotHelper.Freeze(updater(current)));
    }

    /// <summary>global.c PAL_IncreaseHPMP: alive roles only, WORD wrap then signed SHORT clamp to [0, Max].</summary>
    public bool IncreaseHpMp(int roleId, int deltaHp, int deltaMp)
    {
        if (!roles.TryGetValue(roleId, out var current) || current.Hp == 0) return false;
        int origHp = current.Hp, origMp = current.Mp;
        int nextHp = ClampWordDelta(origHp, deltaHp, current.MaxHp);
        int nextMp = ClampWordDelta(origMp, deltaMp, current.MaxMp);
        if (nextHp == origHp && nextMp == origMp) return false;
        SetScriptRole(roleId, current with { Hp = nextHp, Mp = nextMp });
        return true;
    }

    /// <summary>Reads one PLAYERROLES field word (0..74) from a role snapshot.</summary>
    public int GetField(int roleId, int field) => ReadField(roles[roleId], field);

    internal static int ReadField(BattleRoleSnapshot r, int field)
    {
        return field switch
        {
            0 => r.Avatar,
            1 => r.BattleSprite,
            2 => r.SpriteNum,
            3 => r.NameWord,
            4 => r.AttackAll,
            6 => r.Level,
            7 => r.MaxHp,
            8 => r.MaxMp,
            9 => r.Hp,
            10 => r.Mp,
            >= 11 and <= 16 => field - 11 < r.Equipment.Count ? r.Equipment[field - 11] : 0,
            17 => r.Attack,
            18 => r.MagicPower,
            19 => r.Defense,
            20 => r.Dexterity,
            21 => r.FleeRate,
            22 => r.PoisonResistance,
            >= 23 and <= 27 => field - 23 < r.ElementalResistance.Count ? r.ElementalResistance[field - 23] : 0,
            31 => r.CoveredByRoleId,
            >= 32 and <= 63 => field - 32 < r.Magics.Count ? r.Magics[field - 32] : 0,
            64 => r.WalkFrames,
            65 => r.CooperativeMagic,
            68 => r.DeathSound ?? 0,
            69 => r.AttackSound ?? 0,
            70 => r.WeaponSound ?? 0,
            71 => r.CriticalSound ?? 0,
            72 => r.MagicSound ?? 0,
            73 => r.CoverSound ?? 0,
            74 => r.DyingSound ?? 0,
            _ => 0,
        };
    }

    /// <summary>Writes one PLAYERROLES field word (script.c 0x001A when g_iCurEquipPart == -1).</summary>
    public void SetField(int roleId, int field, int value)
    {
        int word = unchecked((ushort)value);
        UpdateRole(roleId, r => ApplyField(r, field, word));
    }

    /// <summary>Adds signed SHORT delta to one PLAYERROLES field word (script.c 0x0019).</summary>
    public void AddField(int roleId, int field, int delta)
    {
        int current = GetField(roleId, field);
        int next = unchecked((ushort)(current + (short)delta));
        UpdateRole(roleId, r => ApplyField(r, field, next));
    }

    /// <summary>global.c PAL_AddMagic: appends magicId into first 0 slot of rgwMagic[32] if absent.</summary>
    public bool AddMagic(int roleId, int magicId)
    {
        var r = roles[roleId];
        int word = unchecked((ushort)magicId);
        if (word == 0) return false;
        for (int i = 0; i < r.Magics.Count; i++)
            if (r.Magics[i] == word) return false;
        int empty = -1;
        for (int i = 0; i < r.Magics.Count; i++)
            if (r.Magics[i] == 0) { empty = i; break; }
        if (empty < 0) return false;
        int[] next = r.Magics.ToArray();
        next[empty] = word;
        SetScriptRole(roleId, r with { Magics = Array.AsReadOnly(next) });
        return true;
    }

    /// <summary>global.c PAL_RemoveMagic: clears first matching slot in rgwMagic[32].</summary>
    public void RemoveMagic(int roleId, int magicId)
    {
        var r = roles[roleId];
        int word = unchecked((ushort)magicId);
        for (int i = 0; i < r.Magics.Count; i++)
        {
            if (r.Magics[i] == word)
            {
                int[] next = r.Magics.ToArray();
                next[i] = 0;
                SetScriptRole(roleId, r with { Magics = Array.AsReadOnly(next) });
                return;
            }
        }
    }

    /// <summary>script.c 0x005A: rgwHP[roleId] /= 2.</summary>
    public void HalveHp(int roleId) => UpdateRole(roleId, r => r with { Hp = r.Hp / 2 });

    /// <summary>script.c 0x005F: rgwHP[roleId] = 0.</summary>
    public void Kill(int roleId) => UpdateRole(roleId, r => r with { Hp = 0 });

    /// <summary>global.c PAL_PlayerLevelUp (lines 2347-2409).</summary>
    public void LevelUp(int roleId, int levels, Func<int, int, int> nextInclusive)
    {
        ArgumentNullException.ThrowIfNull(nextInclusive);
        if (levels < 0) throw new ArgumentOutOfRangeException(nameof(levels));
        UpdateRole(roleId, r =>
        {
            int newLevel = Math.Min(99, r.Level + levels);
            int maxHp = r.MaxHp, maxMp = r.MaxMp;
            int atk = r.Attack, mag = r.MagicPower, def = r.Defense, dex = r.Dexterity, flee = r.FleeRate;
            for (int i = 0; i < levels; i++)
            {
                maxHp += 10 + nextInclusive(0, 7);
                maxMp += 8 + nextInclusive(0, 5);
                atk += 4 + nextInclusive(0, 1);
                mag += 4 + nextInclusive(0, 1);
                def += 2 + nextInclusive(0, 1);
                dex += 2 + nextInclusive(0, 1);
                flee += 2;
            }
            return r with
            {
                Level = newLevel,
                MaxHp = Math.Min(999, maxHp),
                MaxMp = Math.Min(999, maxMp),
                Attack = Math.Min(999, atk),
                MagicPower = Math.Min(999, mag),
                Defense = Math.Min(999, def),
                Dexterity = Math.Min(999, dex),
                FleeRate = Math.Min(999, flee),
                PrimaryExperience = r.PrimaryExperience with { Value = 0, Level = newLevel }
            };
        });
    }

    /// <summary>global.c PAL_SetPlayerStatus (PAL_CLASSIC mode, lines 2173-2277).
    /// Returns false only when applying kStatusPuppet (4) to a living role.</summary>
    public bool SetStatus(int roleId, int statusId, int rounds)
    {
        if (statusId is < 0 or >= 9) return false;
        var r = roles[roleId];
        int word = unchecked((ushort)rounds);
        int[] next = r.Statuses.Count == 9 ? r.Statuses.ToArray() : new int[9];
        switch (statusId)
        {
            case 0: // kStatusConfused
            case 1: // kStatusParalyzed (PAL_CLASSIC)
            case 2: // kStatusSleep
            case 3: // kStatusSilence
                if (next[statusId] == 0) next[statusId] = word;
                break;
            case 4: // kStatusPuppet: only allowed for dead players
                if (r.Hp != 0) return false;
                if (next[statusId] < word) next[statusId] = word;
                break;
            case 5: // kStatusBravery
            case 6: // kStatusProtect
            case 7: // kStatusHaste
            case 8: // kStatusDualAttack
                if (r.Hp != 0 && next[statusId] < word) next[statusId] = word;
                break;
            default:
                return false;
        }
        SetScriptRole(roleId, r with { Statuses = Array.AsReadOnly(next) });
        return true;
    }

    /// <summary>global.c PAL_RemovePlayerStatus (lines 2280-2308): preserves equipment persistent
    /// statuses (> 999, i.e., >= 1000).</summary>
    public void RemoveStatus(int roleId, int statusId)
    {
        if (statusId is < 0 or >= 9) return;
        var r = roles[roleId];
        if (r.Statuses.Count != 9 || r.Statuses[statusId] > 999) return;
        if (r.Statuses[statusId] == 0) return;
        int[] next = r.Statuses.ToArray();
        next[statusId] = 0;
        SetScriptRole(roleId, r with { Statuses = Array.AsReadOnly(next) });
    }

    /// <summary>global.c PAL_RemovePlayerStatus across all 9 status slots (0..8), respecting >= 1000.</summary>
    public void RemoveAllClearableStatuses(int roleId)
    {
        for (int s = 0; s < 9; s++) RemoveStatus(roleId, s);
    }

    private static int ClampWordDelta(int current, int delta, int maximum)
    {
        int word = unchecked((ushort)(current + (short)delta));
        return (short)word < 0 ? 0 : Math.Min(word, maximum);
    }

    internal static BattleRoleSnapshot ApplyField(BattleRoleSnapshot r, int field, int word) => field switch
    {
        0 => r with { Avatar = word },
        1 => r with { BattleSprite = word },
        2 => r with { SpriteNum = word },
        3 => r with { NameWord = word },
        4 => r with { AttackAll = word },
        6 => r with { Level = word },
        7 => r with { MaxHp = word },
        8 => r with { MaxMp = word },
        9 => r with { Hp = word },
        10 => r with { Mp = word },
        >= 11 and <= 16 => ReplaceAt(r.Equipment, field - 11, word, arr => r with { Equipment = arr }),
        17 => r with { Attack = word },
        18 => r with { MagicPower = word },
        19 => r with { Defense = word },
        20 => r with { Dexterity = word },
        21 => r with { FleeRate = word },
        22 => r with { PoisonResistance = word },
        >= 23 and <= 27 => ReplaceAt(r.ElementalResistance, field - 23, word, arr => r with { ElementalResistance = arr }),
        31 => r with { CoveredByRoleId = word },
        >= 32 and <= 63 => ReplaceAt(r.Magics, field - 32, word, arr => r with { Magics = arr }),
        64 => r with { WalkFrames = word },
        65 => r with { CooperativeMagic = word },
        68 => r with { DeathSound = word },
        69 => r with { AttackSound = word },
        70 => r with { WeaponSound = word },
        71 => r with { CriticalSound = word },
        72 => r with { MagicSound = word },
        73 => r with { CoverSound = word },
        74 => r with { DyingSound = word },
        _ => r,
    };

    private static BattleRoleSnapshot ReplaceAt(IReadOnlyList<int> source, int index, int word, Func<IReadOnlyList<int>, BattleRoleSnapshot> build)
    {
        if (index < 0 || index >= source.Count) return build(source);
        int[] copy = source.ToArray();
        copy[index] = word;
        return build(Array.AsReadOnly(copy));
    }

    // Freeze and validate every participant before publishing any row; spectators remain untouched.
    internal void MergeSettledRoles(IReadOnlyCollection<BattleRoleSnapshot> settledRoles)
    {
        var settled = new RoleLiveState(settledRoles);
        if (settled.Roles.Keys.Any(roleId => !roles.ContainsKey(roleId)))
            throw new InvalidDataException("Settled roles must already belong to the live owner.");
        foreach (var (roleId, role) in settled.Roles)
            if (!BattleRoleSnapshotHelper.SameValues(roles[roleId], role)) roles[roleId] = role;
    }

    private static bool Word(int value) => value is >= 0 and <= 65535;
}
