using System.Collections.ObjectModel;

namespace Pal.Core.Battle;

public sealed partial class BattleEquipmentState
{
    internal void RestoreFrom(BattleEquipmentState source)
    {
        foreach (var pair in new (Array Source, Array Target)[]
        {
            (source.equipment, equipment), (source.attack, attack), (source.defense, defense),
            (source.dexterity, dexterity), (source.battleSprite, battleSprite), (source.magicPower, magicPower),
            (source.fleeRate, fleeRate), (source.poisonResistance, poisonResistance),
            (source.elementalResistance, elementalResistance), (source.attackAll, attackAll),
            (source.cooperativeMagic, cooperativeMagic), (source.statuses, statuses)
        }) Array.Copy(pair.Source, pair.Target, pair.Source.Length);
        extraFieldRegisters.Clear();
        foreach (var pair in source.extraFieldRegisters) extraFieldRegisters.Add(pair.Key, pair.Value);
        LastUnequippedItem = source.LastUnequippedItem;
    }
    private static readonly int[] SnapshotFields = [1, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27];

    /// <summary>Captures every register, including unwritten nullable WORDs and non-panel fields.</summary>
    public BattleEquipmentSnapshot Capture()
    {
        var registers = new List<BattleEquipmentRegister>();
        for (int role = 0; role < RoleCount; role++)
            for (int register = 0; register < RegisterCount; register++)
            {
                var fields = SnapshotFields.ToDictionary(field => field, field => GetEffectRegisterField(role, register, field));
                foreach (var (key, value) in extraFieldRegisters.Where(p => p.Key.RoleId == role && p.Key.RegisterIndex == register))
                    fields.Add(key.Field, value);
                registers.Add(new(role, register, new ReadOnlyDictionary<int, int>(fields),
                    attackAll[role, register], cooperativeMagic[role, register]));
            }
        return new(Declared, LastUnequippedItem,
            Array.AsReadOnly(Enumerable.Range(0, RoleCount).Select(role => (IReadOnlyList<int>)
                Array.AsReadOnly(Enumerable.Range(0, SlotCount).Select(slot => equipment[role, slot]).ToArray())).ToArray()),
            registers.AsReadOnly(), Array.AsReadOnly(Enumerable.Range(0, RoleCount)
                .Select(role => StatusOverlay(role)).ToArray()));
    }

    /// <summary>Restores captured values directly; it never reruns equip scripts or recomputes effects.</summary>
    public static BattleEquipmentState FromSnapshot(BattleEquipmentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Items is not { Count: RoleCount } || snapshot.Statuses is not { Count: RoleCount }
            || snapshot.Registers is not { Count: RoleCount * RegisterCount })
            throw new InvalidDataException("Equipment snapshot requires all six roles and seven registers.");
        var result = new BattleEquipmentState { Declared = snapshot.Declared, LastUnequippedItem = snapshot.LastUnequippedItem };
        var seen = new HashSet<(int, int)>();
        foreach (var row in snapshot.Registers)
        {
            if (row.RoleId is < 0 or >= RoleCount || row.RegisterIndex is < 0 or >= RegisterCount
                || !seen.Add((row.RoleId, row.RegisterIndex))
                || row.Fields.Keys.Any(field => field is 4 or 65)
                || SnapshotFields.Any(field => !row.Fields.ContainsKey(field)))
                throw new InvalidDataException("Equipment snapshot has missing or duplicate registers.");
            foreach (var (field, value) in row.Fields)
            {
                if (!Word(value)) throw new InvalidDataException("Equipment register values must be WORDs.");
                result.SetEffectRegisterField(row.RoleId, row.RegisterIndex, field, value);
            }
            if (row.AttackAll is < 0 or > 65535 || row.CooperativeMagic is < 0 or > 65535)
                throw new InvalidDataException("Nullable equipment register values must be WORDs.");
            result.attackAll[row.RoleId, row.RegisterIndex] = row.AttackAll;
            result.cooperativeMagic[row.RoleId, row.RegisterIndex] = row.CooperativeMagic;
        }
        for (int role = 0; role < RoleCount; role++)
        {
            if (snapshot.Items[role] is not { Count: SlotCount } || snapshot.Statuses[role] is not { Count: StatusCount }
                || snapshot.Items[role].Any(x => !Word(x)) || snapshot.Statuses[role].Any(x => !Word(x)))
                throw new InvalidDataException("Equipment snapshot has invalid item or status rows.");
            for (int slot = 0; slot < SlotCount; slot++) result.equipment[role, slot] = snapshot.Items[role][slot];
            for (int status = 0; status < StatusCount; status++) result.statuses[role, status] = snapshot.Statuses[role][status];
        }
        return result;
    }
}
