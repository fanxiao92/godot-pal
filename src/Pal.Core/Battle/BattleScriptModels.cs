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
    public int Effect { get; }
    public int Type { get; }
    public int XOffset { get; }
    public int YOffset { get; }
    public int LayerOffset { get; }
    public int SummonEffect { get; }
    public int Speed { get; }
    public int KeepEffect { get; }
    public int FireDelay { get; }
    public int EffectTimes { get; }
    public int Shake { get; }
    public int Wave { get; }

    public BattleMagicRecord(
        int magicNumber,
        int baseDamage,
        int elemental = 0,
        int costMp = 0,
        int soundId = 0,
        int effect = 0,
        int type = 0,
        int xOffset = 0,
        int yOffset = 0,
        int layerOffset = 0,
        int summonEffect = 0,
        int speed = 0,
        int keepEffect = 0,
        int fireDelay = 0,
        int effectTimes = 0,
        int shake = 0,
        int wave = 0)
    {
        if (magicNumber is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(magicNumber));
        MagicNumber = magicNumber;
        BaseDamage = unchecked((ushort)baseDamage);
        Elemental = elemental;
        CostMp = costMp;
        SoundId = unchecked((short)soundId);
        Effect = unchecked((ushort)effect);
        Type = unchecked((ushort)type);
        XOffset = unchecked((short)xOffset);
        YOffset = unchecked((short)yOffset);
        LayerOffset = unchecked((short)layerOffset);
        SummonEffect = unchecked((ushort)summonEffect);
        Speed = unchecked((short)speed);
        KeepEffect = unchecked((ushort)keepEffect);
        FireDelay = unchecked((ushort)fireDelay);
        EffectTimes = unchecked((short)effectTimes);
        Shake = unchecked((ushort)shake);
        Wave = unchecked((ushort)wave);
    }
}

/// <summary>Runtime lookup table for lprgMagic rows keyed by wMagicNumber.</summary>
public sealed class BattleMagicTable
{
    private readonly Dictionary<int, BattleMagicRecord> records = new();

    /// <summary>Owned values in stable table order, including rows created by scripts.</summary>
    public IReadOnlyList<BattleMagicRecord> CaptureRecords() => Array.AsReadOnly(records.Values
        .OrderBy(m => m.MagicNumber).Select(m => new BattleMagicRecord(m.MagicNumber, m.BaseDamage,
            m.Elemental, m.CostMp, m.SoundId, m.Effect, m.Type, m.XOffset, m.YOffset, m.LayerOffset,
            m.SummonEffect, m.Speed, m.KeepEffect, m.FireDelay, m.EffectTimes, m.Shake, m.Wave)).ToArray());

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
    public IReadOnlyList<ClassicBattleEnemy> CaptureRecords() => Array.AsReadOnly(templates.Values.OrderBy(e => e.Id)
        .Select(e => e with { Statuses = Array.AsReadOnly(e.Statuses.ToArray()),
            Poisons = Array.AsReadOnly(e.Poisons.ToArray()),
            ElementalResistance = Array.AsReadOnly(e.ElementalResistance.ToArray()) }).ToArray());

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

/// <summary>Observable result of a classic cooperative magic (合体技, fight.c:3856-4050) settlement.</summary>
public sealed record BattleCooperativeMagicResult(
    int CasterPartyIndex,
    int MagicObjectId,
    int TargetSlot,
    IReadOnlyList<int> ContributorPartyIndices,
    IReadOnlyDictionary<int, int> DamageByEnemySlot);

/// <summary>Observable result of PAL_BattleStealFromEnemy (0x006A stealFromEnemy).</summary>
public sealed record BattleStealResult(
    int EnemySlot,
    bool Succeeded,
    int StolenCash,
    int StolenItemId);
