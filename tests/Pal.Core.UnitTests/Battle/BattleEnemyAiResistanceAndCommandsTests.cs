using Pal.Core.Battle;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests.Battle;

public sealed class BattleEnemyAiResistanceAndCommandsTests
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

    private static RuntimeObjectUnionTable BuildObjectTable(params ObjectUnionRecord[] entries)
    {
        int maxId = entries.Length == 0 ? 1 : entries.Max(e => e.ObjectId) + 1;
        var records = new ObjectUnionRecord[maxId];
        for (int i = 0; i < maxId; i++)
            records[i] = new ObjectUnionRecord(i, ObjectUnionKind.Undetermined);
        foreach (var entry in entries)
            records[entry.ObjectId] = entry;
        return new RuntimeObjectUnionTable(records);
    }

    private static void ResolveFullRound(ClassicBattleSession session)
    {
        int guard = 0;
        while (session.Current.Phase == ClassicBattlePhase.Resolving)
        {
            Assert.True(session.ResolveNextAction());
            Assert.True(++guard < 64, "Round did not settle within 64 actions.");
        }
    }

    [Fact]
    public void Enemy_dual_move_enqueues_and_executes_two_actions_in_one_round()
    {
        var player = new ClassicBattlePlayer(0, Hp: 300, MaxHp: 300, Attack: 10, Defense: 10, Dexterity: 5);
        var dualEnemy = new ClassicBattleEnemy(1, Level: 5, Hp: 200, Attack: 40, Defense: 10, Dexterity: 60, PhysicalResistance: 1)
        {
            DualMove = 1
        };

        // Two enemy physical strikes: each draws target(0), evade(0 < 10 -> hit), strVar(0), hitVar(0), itemRateRoll(10)
        var random = new ScriptedRandom(
            0, 0, 0, 10, // strike 1 (single player -> NextInclusive(0,0) consumes no queue item!)
            0, 0, 0, 10  // strike 2
        );
        var session = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([player], [dualEnemy]), random);

        session.SelectDefend(0);
        Assert.Equal(ClassicBattlePhase.Resolving, session.Current.Phase);

        int enemyQueueEntries = session.Current.ActionQueue.Count(e => e.Side == ClassicBattleSide.Enemy && e.ActorIndex == 0);
        Assert.Equal(2, enemyQueueEntries);

        int enemyHits = 0;
        ClassicBattleAction? lastSeen = null;
        while (session.Current.Phase == ClassicBattlePhase.Resolving)
        {
            session.ResolveNextAction();
            var act = session.Current.LastAction;
            if (act is not null && !ReferenceEquals(act, lastSeen) && act.Attacker == ClassicBattleSide.Enemy)
            {
                enemyHits++;
                lastSeen = act;
            }
        }

        Assert.Equal(2, enemyHits);
        Assert.True(session.Current.Players[0].Hp < 300);
    }

    [Fact]
    public void Enemy_attack_equiv_item_executes_on_hit_when_rate_and_poison_resistance_pass_and_resists_with_high_poison_resistance()
    {
        const int equivItemId = 40;
        const int itemUseScript = 701;

        var objectTable = BuildObjectTable(
            new ObjectUnionRecord(equivItemId, ObjectUnionKind.Item,
                Item: new ItemObjectInfo(0, 0, ScriptOnUse: itemUseScript, ScriptOnEquip: 0, ScriptOnThrow: 0, ScriptDesc: 0, Flags: 1)));

        var enemy = new ClassicBattleEnemy(1, Level: 4, Hp: 200, Attack: 40, Defense: 10, Dexterity: 80, PhysicalResistance: 1)
        {
            AttackEquivItem = equivItemId,
            AttackEquivItemRate = 5
        };

        // Case 1: Low poison resistance (10) vs poisonRoll=50 -> triggers item script!
        var vulnerablePlayer = new ClassicBattlePlayer(0, Hp: 300, MaxHp: 300, Attack: 10, Defense: 10, Dexterity: 5)
        {
            PoisonResistance = 10
        };
        var ranScriptsLowRes = new List<(int Addr, int Caller)>();
        // Draws: evade(0 -> hit), strVar(0), hitVar(0), itemRateRoll(3 <= 5 -> pass), poisonRoll(50 > 10 -> trigger!)
        var sessionLow = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([vulnerablePlayer], [enemy]),
            new ScriptedRandom(0, 0, 0, 3, 50));
        sessionLow.BindMagicContext(objectTable, null);
        sessionLow.BindCommandContext(runTriggerScript: (addr, caller) =>
        {
            ranScriptsLowRes.Add((addr, caller));
            return (addr, true);
        });
        sessionLow.SelectDefend(0);
        ResolveFullRound(sessionLow);

        Assert.Single(ranScriptsLowRes);
        Assert.Equal((itemUseScript, 0), ranScriptsLowRes[0]);

        // Case 2: High poison resistance (80) vs identical poisonRoll=50 -> resisted, script does NOT run!
        var resistantPlayer = new ClassicBattlePlayer(0, Hp: 300, MaxHp: 300, Attack: 10, Defense: 10, Dexterity: 5)
        {
            PoisonResistance = 80
        };
        var ranScriptsHighRes = new List<(int Addr, int Caller)>();
        var sessionHigh = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([resistantPlayer], [enemy]),
            new ScriptedRandom(0, 0, 0, 3, 50));
        sessionHigh.BindMagicContext(objectTable, null);
        sessionHigh.BindCommandContext(runTriggerScript: (addr, caller) =>
        {
            ranScriptsHighRes.Add((addr, caller));
            return (addr, true);
        });
        sessionHigh.SelectDefend(0);
        ResolveFullRound(sessionHigh);

        Assert.Empty(ranScriptsHighRes);
    }

    [Fact]
    public void Enemy_non_damage_magic_executes_real_use_and_success_scripts_without_physical_fallback()
    {
        const int buffMagicObjId = 55;
        const int magicNum = 12;
        const int useScript = 801;
        const int successScript = 802;

        var objectTable = BuildObjectTable(
            new ObjectUnionRecord(buffMagicObjId, ObjectUnionKind.Magic,
                Magic: new MagicObjectInfo(magicNum, ScriptOnSuccess: successScript, ScriptOnUse: useScript, ScriptDesc: 0, Flags: 0x0A)));
        var magicTable = new BattleMagicTable([
            new BattleMagicRecord(magicNumber: magicNum, baseDamage: 0, elemental: 0, costMp: 0, soundId: 120,
                effect: 5, type: (int)BattleMagicType.Normal)
        ]);

        var player = new ClassicBattlePlayer(0, Hp: 200, MaxHp: 200, Attack: 10, Defense: 10, Dexterity: 5);
        var enemy = new ClassicBattleEnemy(1, Level: 5, Hp: 200, Attack: 80, Defense: 10, Dexterity: 90, PhysicalResistance: 1)
        {
            MagicId = buffMagicObjId,
            MagicRate = 10,
            MagicStrength = 30
        };

        // Draws: magicRateRoll(0 < 10 -> cast), autoDefend(1 != 0)
        var session = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([player], [enemy]),
            new ScriptedRandom(0, 1));
        session.BindMagicContext(objectTable, magicTable);

        var executed = new List<(int Addr, int Caller)>();
        session.BindCommandContext(runTriggerScript: (addr, caller) =>
        {
            executed.Add((addr, caller));
            if (addr == successScript)
                session.TrySetPlayerStatusByRole(caller, (int)BattleStatus.Silence, 3);
            return (addr, true);
        });

        session.SelectDefend(0);
        ResolveFullRound(session);

        Assert.Equal([(useScript, 0), (successScript, 0)], executed);
        // Player took 0 physical/magic damage (did not fall back to physical attack) and received Silence status (3 -> 2 at round end).
        Assert.Equal(200, session.Current.Players[0].Hp);
        Assert.Equal(2, session.GetPlayerStatus(0, BattleStatus.Silence));
        Assert.Equal(buffMagicObjId, session.Current.LastAction?.MagicObjectId);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(2, 5)]
    public void Enemy_party_spell_reuses_one_random_living_role_for_both_scripts(int livingSlot, int expectedRole)
    {
        var enemy = new ClassicBattleEnemy(1, 1, 500, 10, 10, 90, 1) { MagicId = 55, MagicRate = 1 };
        // Target draw hits dead slot 1, then a living slot; only then roll 0 for magic and 1 for each defense.
        var session = ClassicBattleSession.CreateWithCombatScripts(new(
            [new(4, 200, 200, 10, 20, 5), new(1, 200, 200, 10, 20, 5), new(5, 200, 200, 10, 20, 5)],
            [enemy]), new ScriptedRandom(1, livingSlot, 0, 1, 1));
        session.BindMagicContext(BuildObjectTable(new ObjectUnionRecord(55, ObjectUnionKind.Magic,
            Magic: new MagicObjectInfo(12, 802, 801, 0, 0x1A))),
            new BattleMagicTable([new(12, 10, type: (int)BattleMagicType.AttackAll)]));
        var calls = new List<(int Address, int Role)>();
        session.BindCommandContext(runTriggerScript: (address, role) =>
        {
            calls.Add((address, role));
            return (address, true);
        });
        session.InflictDamageToPlayer(1, 200);
        session.SelectDefend(0);
        session.SelectDefend(2);
        Assert.True(session.ResolveNextAction());
        Assert.Equal([(801, expectedRole), (802, expectedRole)], calls);
        Assert.Equal([4, 5], session.Current.LastActionTargets.Select(hit => hit.TargetId));
        Assert.All(session.Current.LastActionTargets, hit => Assert.True(hit.Damage > 0));
    }

    [Fact]
    public void Player_real_elemental_and_poison_resistance_reduce_enemy_magic_damage_by_exact_formula()
    {
        const int fireMagicObjId = 60;
        const int poisonMagicObjId = 61;

        var objectTable = BuildObjectTable(
            new ObjectUnionRecord(fireMagicObjId, ObjectUnionKind.Magic,
                Magic: new MagicObjectInfo(10, 0, 0, 0, 0x0A)),
            new ObjectUnionRecord(poisonMagicObjId, ObjectUnionKind.Magic,
                Magic: new MagicObjectInfo(11, 0, 0, 0, 0x0A)));
        var magicTable = new BattleMagicTable([
            // Elemental = 1 (Wind/elem index 0), BaseDamage = 100
            new BattleMagicRecord(magicNumber: 10, baseDamage: 100, elemental: 1, costMp: 0, soundId: 0, effect: 0, type: (int)BattleMagicType.AttackAll),
            // Elemental = 6 (Poison > 5), BaseDamage = 100
            new BattleMagicRecord(magicNumber: 11, baseDamage: 100, elemental: 6, costMp: 0, soundId: 0, effect: 0, type: (int)BattleMagicType.AttackAll)
        ]);

        // Enemy MagicStrength=0, Level=4 -> str = (4+6)*6 = 60; Player Def=200 -> BaseDamage(60, 200) = 0 -> sDamage = 100 before resistance.
        // With elemRes=0:  (short)(100 * (10 - 100/20f)) / 5 = (short)(500) / 5 = 100.
        // With elemRes=50: (short)(100 * (10 - 150/20f)) / 5 = (short)(250) / 5 = 50.
        int RunEnemyMagicDamage(int magicObjId, int[] elemRes, int poisonRes)
        {
            var p = new ClassicBattlePlayer(0, Hp: 500, MaxHp: 500, Attack: 10, Defense: 200, Dexterity: 5)
            {
                ElementalResistance = elemRes,
                PoisonResistance = poisonRes
            };
            var e = new ClassicBattleEnemy(1, Level: 4, Hp: 500, Attack: 10, Defense: 10, Dexterity: 100, PhysicalResistance: 1)
            {
                MagicId = magicObjId,
                MagicRate = 10,
                MagicStrength = 0
            };
            // Draws: magicRateRoll(0), autoDefend(1 -> false)
            var session = ClassicBattleSession.CreateWithCombatScripts(
                new ClassicBattleDefinition([p], [e]),
                new ScriptedRandom(0, 1));
            session.BindMagicContext(objectTable, magicTable);
            // Use SelectAttack (not Defend!) so defending divisor is 1.
            session.SelectAttack(0, 0);
            // Enemy has Dex 100 vs Player Dex 5 -> enemy acts first.
            session.ResolveNextAction();
            return 500 - session.Current.Players[0].Hp;
        }

        int fireDmgZeroRes = RunEnemyMagicDamage(fireMagicObjId, [0, 0, 0, 0, 0], 0);
        int fireDmgHighRes = RunEnemyMagicDamage(fireMagicObjId, [50, 0, 0, 0, 0], 0);
        Assert.Equal(100, fireDmgZeroRes);
        Assert.Equal(50, fireDmgHighRes);

        // Poison magic (elem = 6):
        // With poisonRes=0:  (short)(100 * (10 - 100/20f)) / 5 = 100.
        // With poisonRes=60: (short)(100 * (10 - 160/20f)) / 5 = (short)(200) / 5 = 40.
        int poisonDmgZeroRes = RunEnemyMagicDamage(poisonMagicObjId, [0, 0, 0, 0, 0], 0);
        int poisonDmgHighRes = RunEnemyMagicDamage(poisonMagicObjId, [0, 0, 0, 0, 0], 60);
        Assert.Equal(100, poisonDmgZeroRes);
        Assert.Equal(40, poisonDmgHighRes);
    }

    [Fact]
    public void Player_select_magic_validates_and_executes_offensive_and_defensive_spells_with_mp_cost()
    {
        const int offMagicId = 70;
        const int healMagicId = 71;
        const int healSuccessScript = 901;

        var objectTable = BuildObjectTable(
            new ObjectUnionRecord(offMagicId, ObjectUnionKind.Magic,
                Magic: new MagicObjectInfo(20, ScriptOnSuccess: 0, ScriptOnUse: 0, ScriptDesc: 0, Flags: 0x0A)),
            new ObjectUnionRecord(healMagicId, ObjectUnionKind.Magic,
                Magic: new MagicObjectInfo(21, ScriptOnSuccess: healSuccessScript, ScriptOnUse: 0, ScriptDesc: 0, Flags: 0x03)));
        var magicTable = new BattleMagicTable([
            new BattleMagicRecord(magicNumber: 20, baseDamage: 80, elemental: 0, costMp: 15, soundId: 133,
                effect: 10, type: (int)BattleMagicType.Normal),
            new BattleMagicRecord(magicNumber: 21, baseDamage: 0, elemental: 0, costMp: 10, soundId: 134,
                effect: 11, type: (int)BattleMagicType.ApplyToPlayer)
        ]);

        var p0 = new ClassicBattlePlayer(0, Hp: 60, MaxHp: 200, Attack: 20, Defense: 20, Dexterity: 90)
        {
            Mp = 30,
            MaxMp = 50,
            MagicPower = 60,
            Magics = [offMagicId, healMagicId]
        };
        var enemy = new ClassicBattleEnemy(1, Level: 1, Hp: 400, Attack: 10, Defense: 10, Dexterity: 10, PhysicalResistance: 1);

        var session = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([p0], [enemy]),
            new ScriptedRandom(2, 16, 2, 16)); // R1: magic exp +2, enemy evade; R2: magic exp +2, enemy evade
        session.BindMagicContext(objectTable, magicTable);
        session.BindCommandContext(runTriggerScript: (addr, caller) =>
        {
            if (addr == healSuccessScript)
                session.HealPlayer(0, 50);
            return (addr, true);
        });

        // Unlearned spell rejected
        Assert.Throws<InvalidOperationException>(() => session.SelectMagic(0, 999, 0));

        // Round 1: Cast offensive magic (cost 15 MP) on enemy slot 0
        session.SelectMagic(0, offMagicId, targetSlot: 0);
        ResolveFullRound(session);

        Assert.Equal(15, session.Current.Players[0].Mp);
        Assert.True(session.Current.Enemies[0].Hp < 400);
        Assert.Equal(2, session.Current.Players[0].Counts.Magic);
        Assert.Equal(1, session.Current.Players[0].Counts.MagicPower);

        // Round 2: Cast defensive heal magic (cost 10 MP) on ally 0
        session.SelectMagic(0, healMagicId, targetSlot: 0);
        ResolveFullRound(session);

        Assert.Equal(5, session.Current.Players[0].Mp);
        Assert.Equal(110, session.Current.Players[0].Hp);

        // Round 3: Insufficient MP (5 < 15) rejected
        Assert.Throws<InvalidOperationException>(() => session.SelectMagic(0, offMagicId, targetSlot: 0));

        // Silence rejects SelectMagic
        session.TrySetPlayerStatus(0, (int)BattleStatus.Silence, 2);
        Assert.False(session.CanCastMagic(0));
        Assert.Throws<InvalidOperationException>(() => session.SelectMagic(0, healMagicId, targetSlot: 0));
    }

    [Fact]
    public void Player_select_item_consumes_inventory_and_executes_use_and_throw_scripts()
    {
        const int healHerbId = 101;
        const int throwDartId = 102;
        const int herbUseScript = 950;
        const int dartThrowScript = 951;

        var objectTable = BuildObjectTable(
            new ObjectUnionRecord(healHerbId, ObjectUnionKind.Item,
                Item: new ItemObjectInfo(0, 50, ScriptOnUse: herbUseScript, ScriptOnEquip: 0, ScriptOnThrow: 0, ScriptDesc: 0,
                    Flags: (1 << 0) | (1 << 3))), // Usable | Consuming
            new ObjectUnionRecord(throwDartId, ObjectUnionKind.Item,
                Item: new ItemObjectInfo(0, 80, ScriptOnUse: 0, ScriptOnEquip: 0, ScriptOnThrow: dartThrowScript, ScriptDesc: 0,
                    Flags: (1 << 2) | (1 << 3)))); // Throwable | Consuming

        var inventory = new InventoryLiveState([new InventorySlot(healHerbId, 2, 0), new InventorySlot(throwDartId, 1, 0)]);
        var p0 = new ClassicBattlePlayer(0, Hp: 80, MaxHp: 200, Attack: 20, Defense: 20, Dexterity: 90);
        var enemy = new ClassicBattleEnemy(1, Level: 1, Hp: 300, Attack: 10, Defense: 10, Dexterity: 10, PhysicalResistance: 1);

        var session = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([p0], [enemy]),
            new ScriptedRandom(16, 16)); // enemy attacks evaded
        session.BindMagicContext(objectTable, null);
        session.BindCommandContext(
            inventory: inventory,
            runTriggerScript: (addr, caller) =>
            {
                if (addr == herbUseScript) session.HealPlayer(0, 40);
                else if (addr == dartThrowScript) session.InflictDamageToEnemy(0, caller, 75);
                return (addr, true);
            });

        // Round 1: Use healing herb on ally 0
        session.SelectItem(0, healHerbId, targetSlot: 0, isThrow: false);
        ResolveFullRound(session);

        Assert.Equal(120, session.Current.Players[0].Hp);
        Assert.Equal(1, inventory.GetAmount(healHerbId));

        // Round 2: Throw dart at enemy 0
        session.SelectItem(0, throwDartId, targetSlot: 0, isThrow: true);
        ResolveFullRound(session);

        Assert.Equal(225, session.Current.Enemies[0].Hp);
        Assert.Equal(0, inventory.GetAmount(throwDartId));

        // Out-of-stock throw dart is now rejected
        Assert.Throws<InvalidOperationException>(() => session.SelectItem(0, throwDartId, targetSlot: 0, isThrow: true));
    }

    [Fact]
    public void Auto_battle_progresses_across_multiple_rounds_and_can_be_disabled()
    {
        var p0 = new ClassicBattlePlayer(0, Hp: 200, MaxHp: 200, Attack: 40, Defense: 30, Dexterity: 80);
        var enemy = new ClassicBattleEnemy(1, Level: 1, Hp: 400, Attack: 10, Defense: 10, Dexterity: 10, PhysicalResistance: 1);

        var session = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([p0], [enemy]),
            new ScriptedRandom());

        // Enable auto-battle: immediately transitions to Resolving (Round 1)
        session.SelectAutoBattle();
        Assert.True(session.Current.AutoBattle);
        Assert.Equal(ClassicBattlePhase.Resolving, session.Current.Phase);
        Assert.Equal(1, session.Current.Round);

        // Advance until Round 2 begins automatically without manual selection
        int steps = 0;
        while (session.Current.Round < 2 && session.Current.Phase == ClassicBattlePhase.Resolving)
        {
            session.ResolveNextAction();
            Assert.True(++steps < 32);
        }

        Assert.Equal(2, session.Current.Round);
        Assert.Equal(ClassicBattlePhase.Resolving, session.Current.Phase);

        // Disable auto-battle mid-round -> if battle survives Round 2, returns to Selecting; or let's finish if enemy dies.
        session.DisableAutoBattle();
        Assert.False(session.Current.AutoBattle);
        while (session.Current.Phase == ClassicBattlePhase.Resolving)
        {
            session.ResolveNextAction();
            Assert.True(++steps < 64);
        }

        Assert.True(session.Current.Phase is ClassicBattlePhase.Selecting or ClassicBattlePhase.Won);
    }
}
