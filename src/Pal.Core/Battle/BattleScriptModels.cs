namespace Pal.Core.Battle;

/// <summary>Mutable runtime row of DATA.MKF chunk 4 (gpGlobals->g.lprgMagic[wMagicNumber]).
/// script.c 0x0057 (setMagicBaseDamageByMp) and 0x0088 (setMagicBaseDamageByCash) mutate BaseDamage
/// in-place, which fight.c PAL_CalcMagicDamage then consumes during 0x0042/0x0066 and magic casts.</summary>
public sealed class BattleMagicRecord
{
    public int MagicNumber { get; }
    public int BaseDamage { get; set; }
    public int Elemental { get; }
    public int CostMp { get; }
    public int SoundId { get; }

    public BattleMagicRecord(int magicNumber, int baseDamage, int elemental = 0, int costMp = 0, int soundId = 0)
    {
        if (magicNumber is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(magicNumber));
        MagicNumber = magicNumber;
        BaseDamage = unchecked((ushort)baseDamage);
        Elemental = elemental;
        CostMp = costMp;
        SoundId = soundId;
    }
}

/// <summary>Runtime lookup table for lprgMagic rows keyed by wMagicNumber.</summary>
public sealed class BattleMagicTable
{
    private readonly Dictionary<int, BattleMagicRecord> records = new();

    public BattleMagicTable(IEnumerable<BattleMagicRecord>? initial = null)
    {
        if (initial is null) return;
        foreach (var record in initial)
        {
            ArgumentNullException.ThrowIfNull(record);
            records[record.MagicNumber] = record;
        }
    }

    public bool TryGet(int magicNumber, out BattleMagicRecord? record) => records.TryGetValue(magicNumber, out record);

    public BattleMagicRecord GetOrCreate(int magicNumber)
    {
        if (!records.TryGetValue(magicNumber, out var record))
        {
            record = new BattleMagicRecord(magicNumber, 0);
            records[magicNumber] = record;
        }
        return record;
    }
}

/// <summary>Read-only runtime lookup of enemy templates (DATA.MKF chunk 1, lprgEnemy) keyed by EnemyId.
/// Consumed by script.c 0x0064 (enemyHpAboveJump), 0x009E (enemySummon), and 0x009F (enemyTransform).</summary>
public sealed class BattleEnemyTemplateTable
{
    private readonly Dictionary<int, ClassicBattleEnemy> templates = new();

    public BattleEnemyTemplateTable(IEnumerable<ClassicBattleEnemy>? initial = null)
    {
        if (initial is null) return;
        foreach (var enemy in initial)
        {
            ArgumentNullException.ThrowIfNull(enemy);
            templates[enemy.Id] = enemy;
        }
    }

    public bool TryGet(int enemyId, out ClassicBattleEnemy? template) => templates.TryGetValue(enemyId, out template);
}

/// <summary>Observable result of PAL_BattleSimulateMagic (0x0042 simulateMagic / 0x0066 throwWeapon).</summary>
public sealed record BattleSimulatedMagicEvent(
    int TargetSlot,
    int MagicObjectId,
    int BaseDamage,
    IReadOnlyDictionary<int, int> DamageBySlot);

/// <summary>Observable result of PAL_BattleStealFromEnemy (0x006A stealFromEnemy).</summary>
public sealed record BattleStealResult(
    int EnemySlot,
    bool Succeeded,
    int StolenCash,
    int StolenItemId);
