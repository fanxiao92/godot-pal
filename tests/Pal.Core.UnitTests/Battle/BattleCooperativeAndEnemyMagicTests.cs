using Pal.Core.Battle;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests.Battle;

public sealed class BattleCooperativeAndEnemyMagicTests
{
    private sealed class ScriptedRandom(params int[] ints) : IBattleRandom
    {
        private readonly Queue<int> _ints = new(ints);
        public int NextInclusive(int from, int to)
        {
            if (from == to) return from;
            return _ints.Count > 0 ? Math.Clamp(_ints.Dequeue(), from, to) : from;
        }
        public float NextInclusive(float from, float to) => from;
    }

    private static RuntimeObjectUnionTable BuildObjectTable(params (int ObjectId, int MagicId, int Flags)[] magics)
    {
        int maxId = magics.Max(m => m.ObjectId) + 1;
        var records = new ObjectUnionRecord[maxId];
        for (int i = 0; i < maxId; i++)
            records[i] = new ObjectUnionRecord(i, ObjectUnionKind.Undetermined);
        foreach (var (objId, magicId, flags) in magics)
            records[objId] = new ObjectUnionRecord(objId, ObjectUnionKind.Magic,
                Magic: new MagicObjectInfo(magicId, 0, 0, 0, flags));
        return new RuntimeObjectUnionTable(records);
    }

    [Fact]
    public void Classic_battle_unblocks_nonzero_cooperative_magic_and_enemy_magicId()
    {
        var player = new ClassicBattlePlayer(0, Hp: 120, MaxHp: 120, Attack: 60, Defense: 20, Dexterity: 50)
        {
            MagicPower = 40,
            CooperativeMagic = 50
        };
        var enemy = new ClassicBattleEnemy(1, Level: 5, Hp: 200, Attack: 30, Defense: 10, Dexterity: 20, PhysicalResistance: 1)
        {
            MagicId = 60,
            MagicRate = 5,
            MagicStrength = 25
        };

        var session = new ClassicBattleSession(new ClassicBattleDefinition([player], [enemy]), new ScriptedRandom());

        Assert.Equal(50, session.Current.Players[0].CooperativeMagic);
        Assert.Equal(60, session.Current.Enemies[0].MagicId);
        Assert.Equal(5, session.Current.Enemies[0].MagicRate);
    }

    [Fact]
    public void Cooperative_magic_deducts_hp_with_floor_1_and_deals_party_combined_magic_damage()
    {
        var p0 = new ClassicBattlePlayer(0, Hp: 100, MaxHp: 100, Attack: 80, Defense: 20, Dexterity: 60)
        {
            MagicPower = 40,
            CooperativeMagic = 50
        };
        var p1 = new ClassicBattlePlayer(1, Hp: 15, MaxHp: 100, Attack: 60, Defense: 20, Dexterity: 50)
        {
            MagicPower = 20,
            CooperativeMagic = 50
        };
        var e0 = new ClassicBattleEnemy(1, Level: 2, Hp: 500, Attack: 20, Defense: 10, Dexterity: 10, PhysicalResistance: 1);
        var e1 = new ClassicBattleEnemy(2, Level: 2, Hp: 500, Attack: 20, Defense: 10, Dexterity: 10, PhysicalResistance: 1);

        var objectTable = BuildObjectTable((50, 7, 0x1A)); // IsApplyToAll = true
        var magicTable = new BattleMagicTable([
            new BattleMagicRecord(magicNumber: 7, baseDamage: 100, elemental: 0, costMp: 25, soundId: 88,
                effect: 12, type: (int)BattleMagicType.AttackAll)
        ]);

        var session = new ClassicBattleSession(new ClassicBattleDefinition([p0, p1], [e0, e1]), new ScriptedRandom());
        session.BindMagicContext(objectTable, magicTable);

        // Execute cooperative magic via SelectCooperativeMagic -> ResolveNextAction
        session.SelectCooperativeMagic(0, targetSlot: -1);
        session.SelectDefend(1);
        Assert.Equal(ClassicBattlePhase.Resolving, session.Current.Phase);

        // Step until p0's cooperative magic executes
        bool coopRan = false;
        while (session.Current.Phase == ClassicBattlePhase.Resolving)
        {
            session.ResolveNextAction();
            if (session.Current.LastCooperativeMagic is not null)
            {
                coopRan = true;
                break;
            }
        }

        Assert.True(coopRan);
        var result = session.Current.LastCooperativeMagic!;
        Assert.Equal(50, result.MagicObjectId);
        Assert.Equal([0, 1], result.ContributorPartyIndices);

        // HP cost = 25 per contributor; p0: 100-25=75, p1: max(1, 15-25)=1 (floor 1 per fight.c:3964-3967)
        Assert.Equal(75, session.Current.Players[0].Hp);
        Assert.Equal(1, session.Current.Players[1].Hp);

        // Combined str = ((80+40) + (60+20)) / 4 = 200 / 4 = 50; def = 10 + (2+6)*4 = 42
        // BaseDamage(50, 42) = (short)(50*2 - 42*1.6 + 0.5) = (short)(100 - 67.2 + 0.5) = 33; /4 = 8; + 100 = 108
        Assert.Equal(108, result.DamageByEnemySlot[0]);
        Assert.Equal(108, result.DamageByEnemySlot[1]);
        Assert.Equal(392, session.Current.Enemies[0].Hp);
        Assert.Equal(392, session.Current.Enemies[1].Hp);

        var sfx = session.DrainSfxEvents();
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.CooperativeMagic && e.SoundId == BattleSfxIds.CooperativeMagic);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.MagicEffect && e.SoundId == 88);
    }

    [Fact]
    public void Enemy_magic_ffff_sentinel_skips_attack_when_magic_rate_triggers()
    {
        var p0 = new ClassicBattlePlayer(0, Hp: 100, MaxHp: 100, Attack: 20, Defense: 10, Dexterity: 10);
        var e0 = new ClassicBattleEnemy(1, Level: 5, Hp: 200, Attack: 80, Defense: 10, Dexterity: 90, PhysicalResistance: 1)
        {
            MagicId = 0xFFFF,
            MagicRate = 10
        };

        var session = new ClassicBattleSession(new ClassicBattleDefinition([p0], [e0]), new ScriptedRandom(0));
        session.SelectDefend(0);

        while (session.Current.Phase == ClassicBattlePhase.Resolving)
            session.ResolveNextAction();

        // Enemy rolled 0 < 10 -> wMagic == 0xFFFF -> does nothing, player takes 0 damage.
        Assert.Equal(100, session.Current.Players[0].Hp);
    }

    [Fact]
    public void Enemy_magic_deals_all_party_magic_damage_and_emits_enemy_magic_sfx()
    {
        var p0 = new ClassicBattlePlayer(0, Hp: 200, MaxHp: 200, Attack: 20, Defense: 20, Dexterity: 10);
        var p1 = new ClassicBattlePlayer(1, Hp: 200, MaxHp: 200, Attack: 20, Defense: 20, Dexterity: 10);
        var e0 = new ClassicBattleEnemy(1, Level: 4, Hp: 200, Attack: 30, Defense: 10, Dexterity: 100, PhysicalResistance: 1)
        {
            MagicId = 60,
            MagicRate = 10,
            MagicStrength = 40,
            MagicSound = 112
        };

        var objectTable = BuildObjectTable((60, 9, 0x0A));
        var magicTable = new BattleMagicTable([
            new BattleMagicRecord(magicNumber: 9, baseDamage: 50, elemental: 0, costMp: 0, soundId: 133,
                effect: 22, type: (int)BattleMagicType.AttackAll)
        ]);

        // Random draws: 0 (magicRate roll < 10), 1 (p0 autoDefend != 0 -> false), 1 (p1 autoDefend != 0 -> false)
        var session = new ClassicBattleSession(new ClassicBattleDefinition([p0, p1], [e0]), new ScriptedRandom(0, 1, 1));
        session.BindMagicContext(objectTable, magicTable);
        session.SelectDefend(0);
        session.SelectDefend(1);

        // Step through the round
        while (session.Current.Phase == ClassicBattlePhase.Resolving)
            session.ResolveNextAction();

        // Both players took damage from enemy all-target magic
        Assert.True(session.Current.Players[0].Hp < 200);
        Assert.True(session.Current.Players[1].Hp < 200);

        var sfx = session.DrainSfxEvents();
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.EnemyMagicCast && e.SoundId == 112);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.MagicEffect && e.SoundId == 133);
    }
}
