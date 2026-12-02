using Pal.Core.Battle;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests.Battle;

public sealed class BattleStatusAndPoisonTests
{
    private sealed class DeterministicRandom(params int[] ints) : IBattleRandom
    {
        private readonly Queue<int> _ints = new(ints);
        public int NextInclusive(int from, int to)
        {
            if (from == to) return from;
            return _ints.Count > 0 ? Math.Clamp(_ints.Dequeue(), from, to) : from;
        }
        public float NextInclusive(float from, float to) => 1.0f;
    }

    private static int[] StatusRow(BattleStatus status, int rounds)
    {
        var row = new int[BattleEquipmentState.StatusCount];
        row[(int)status] = rounds;
        return row;
    }

    private static void ResolveFullRound(ClassicBattleSession session)
    {
        int startRound = session.Current.Round;
        while (session.Current.Phase == ClassicBattlePhase.Resolving && session.Current.Round == startRound)
            session.ResolveNextAction();
    }

    [Fact]
    public void Sleep_skips_player_selection_and_action_blocks_evade_and_expires_after_decrement()
    {
        // Sole player starts asleep for 1 round -> auto-enters Resolving (Round 1) with dex 0.
        // Enemy attacks with evade roll = 16 (>=10), which would evade if awake, but asleep target cannot evade (fight.c:4975).
        var player = new ClassicBattlePlayer(0, Hp: 200, MaxHp: 200, Attack: 60, Defense: 20, Dexterity: 100)
        {
            Statuses = StatusRow(BattleStatus.Sleep, 1)
        };
        var enemy = new ClassicBattleEnemy(1, Level: 2, Hp: 300, Attack: 40, Defense: 10, Dexterity: 30, PhysicalResistance: 1);
        // Enemy AttackPlayer draws: target(0), evadeRoll(16 -> ignored because asleep!), str+rand(0), hit+rand(0), equiv(1)
        var random = new DeterministicRandom(0, 16, 0, 0, 1);

        var session = ClassicBattleSession.CreateWithCombatScripts(new ClassicBattleDefinition([player], [enemy]), random);

        Assert.Equal(ClassicBattlePhase.Resolving, session.Current.Phase);
        Assert.Equal(1, session.Current.Round);
        Assert.Equal((ushort)0, session.Current.ActionQueue.Single(e => e.Side == ClassicBattleSide.Player).Dexterity);

        ResolveFullRound(session);

        // Enemy hit landed (no evade despite roll=16); player skipped turn so enemy HP unchanged.
        Assert.True(session.Current.Players[0].Hp < 200);
        Assert.Equal(300, session.Current.Enemies[0].Hp);
        Assert.Equal(0, session.Current.Players[0].Counts.Attack);
        // Sleep decremented 1 -> 0 at round end, so Round 2 opens normal selection.
        Assert.Equal(0, session.GetPlayerStatus(0, BattleStatus.Sleep));
        Assert.Equal(ClassicBattlePhase.Selecting, session.Current.Phase);
        Assert.Equal(0, session.Current.SelectingPlayerIndex);

        // Next round player can act normally.
        session.SelectAttack(0, 0);
        ResolveFullRound(session);
        Assert.True(session.Current.Enemies[0].Hp < 300);
        Assert.Equal(1, session.Current.Players[0].Counts.Attack);
    }

    [Fact]
    public void Sleep_and_paralyze_skip_enemy_turn_and_decrement_at_round_end()
    {
        var player = new ClassicBattlePlayer(0, Hp: 200, MaxHp: 200, Attack: 20, Defense: 10, Dexterity: 10);
        var sleepingEnemy = new ClassicBattleEnemy(1, Level: 5, Hp: 300, Attack: 80, Defense: 10, Dexterity: 90, PhysicalResistance: 1)
        {
            Statuses = StatusRow(BattleStatus.Sleep, 1)
        };
        var paralyzedEnemy = new ClassicBattleEnemy(2, Level: 5, Hp: 300, Attack: 80, Defense: 10, Dexterity: 80, PhysicalResistance: 1)
        {
            Statuses = StatusRow(BattleStatus.Paralyzed, 2)
        };

        var session = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([player], [sleepingEnemy, paralyzedEnemy]),
            new DeterministicRandom(0, 0, 0, 0, 0, 0, 0, 0, 0, 0));

        // Round 1: both enemies skip turn, player defends.
        session.SelectDefend(0);
        ResolveFullRound(session);
        Assert.Equal(200, session.Current.Players[0].Hp);
        Assert.Equal(0, session.GetEnemyStatus(0, BattleStatus.Sleep));
        Assert.Equal(1, session.GetEnemyStatus(1, BattleStatus.Paralyzed));

        // Round 2: enemy 0 woke up and attacks; enemy 1 is still paralyzed (1 -> 0).
        session.SelectDefend(0);
        ResolveFullRound(session);
        Assert.True(session.Current.Players[0].Hp < 200);
        Assert.Equal(0, session.GetEnemyStatus(1, BattleStatus.Paralyzed));
    }

    [Fact]
    public void Paralyzed_player_skips_turn_even_if_paralyzed_mid_round_after_selecting()
    {
        var player = new ClassicBattlePlayer(0, Hp: 200, MaxHp: 200, Attack: 60, Defense: 10, Dexterity: 10);
        var enemy = new ClassicBattleEnemy(1, Level: 5, Hp: 300, Attack: 20, Defense: 10, Dexterity: 100, PhysicalResistance: 1)
        {
            ReadyScript = 0x100
        };

        ClassicBattleSession? session = null;
        session = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([player], [enemy]),
            new DeterministicRandom(0, 16, 0, 0, 1),
            runEnemyScript: (addr, slot) =>
            {
                if (addr == 0x100)
                    session!.TrySetPlayerStatus(0, (int)BattleStatus.Paralyzed, 2);
                return 0;
            });

        session.SelectAttack(0, 0);
        ResolveFullRound(session);

        // Faster enemy paralyzed player before player's turn -> player skipped attack.
        Assert.Equal(300, session.Current.Enemies[0].Hp);
        Assert.Equal(0, session.Current.Players[0].Counts.Attack);
        // Paralyzed decremented 2 -> 1 at round end, so Round 2 auto-resolves without player selection.
        Assert.Equal(1, session.GetPlayerStatus(0, BattleStatus.Paralyzed));
        Assert.Equal(ClassicBattlePhase.Resolving, session.Current.Phase);
        Assert.Equal(2, session.Current.Round);
    }

    [Fact]
    public void Confused_player_attacks_living_ally_and_returns_to_normal_after_expiration()
    {
        var confusedAlly = new ClassicBattlePlayer(0, Hp: 200, MaxHp: 200, Attack: 80, Defense: 20, Dexterity: 80)
        {
            Statuses = StatusRow(BattleStatus.Confused, 1)
        };
        var targetAlly = new ClassicBattlePlayer(1, Hp: 200, MaxHp: 200, Attack: 40, Defense: 20, Dexterity: 40);
        var enemy = new ClassicBattleEnemy(1, Level: 1, Hp: 500, Attack: 10, Defense: 10, Dexterity: 5, PhysicalResistance: 1);
        // Random: AttackMate picks index 1, enemy AttackPlayer evades (roll 16) on healthy target 1.
        var random = new DeterministicRandom(1, 1, 16);

        var session = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([confusedAlly, targetAlly], [enemy]), random);

        // Confused player 0 is skipped during selection; SelectingPlayerIndex starts at 1.
        Assert.Equal(ClassicBattlePhase.Selecting, session.Current.Phase);
        Assert.Equal(1, session.Current.SelectingPlayerIndex);

        session.SelectDefend(1);
        Assert.Equal(ClassicBattlePhase.Resolving, session.Current.Phase);

        // Step until confused player 0 resolves AttackMate.
        ClassicBattleAction? friendlyFireAction = null;
        int startRound = session.Current.Round;
        while (session.Current.Phase == ClassicBattlePhase.Resolving && session.Current.Round == startRound)
        {
            session.ResolveNextAction();
            if (session.Current.LastAction is { FriendlyFire: true } act)
                friendlyFireAction = act;
        }

        Assert.NotNull(friendlyFireAction);
        Assert.Equal(ClassicBattleSide.Player, friendlyFireAction!.Attacker);
        Assert.Equal(0, friendlyFireAction.ActorIndex);
        Assert.Equal(1, friendlyFireAction.TargetIndex);
        Assert.True(friendlyFireAction.Damage > 0);
        Assert.Equal(200 - friendlyFireAction.Damage, session.Current.Players[1].Hp);
        Assert.Equal(500, session.Current.Enemies[0].Hp);

        // Confused expired (1 -> 0); Round 2 lets player 0 select normally.
        Assert.Equal(0, session.GetPlayerStatus(0, BattleStatus.Confused));
        Assert.Equal(ClassicBattlePhase.Selecting, session.Current.Phase);
        Assert.Equal(0, session.Current.SelectingPlayerIndex);
    }

    [Fact]
    public void Confused_enemy_attacks_other_living_enemy_and_skips_when_picking_self()
    {
        var player = new ClassicBattlePlayer(0, Hp: 200, MaxHp: 200, Attack: 20, Defense: 20, Dexterity: 5);
        var confusedEnemy = new ClassicBattleEnemy(1, Level: 5, Hp: 300, Attack: 80, Defense: 10, Dexterity: 100, PhysicalResistance: 1)
        {
            Statuses = StatusRow(BattleStatus.Confused, 2)
        };
        var otherEnemy = new ClassicBattleEnemy(2, Level: 2, Hp: 300, Attack: 10, Defense: 10, Dexterity: 5, PhysicalResistance: 1)
        {
            Statuses = StatusRow(BattleStatus.Sleep, 2)
        };

        // Round 1: confusedEnemy rolls target 1 (otherEnemy) -> deals friendly fire damage!
        // Round 2: confusedEnemy rolls target 0 (self) -> skips without attacking player or ally!
        var session = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([player], [confusedEnemy, otherEnemy]),
            new DeterministicRandom(1, 0));

        session.SelectDefend(0);
        ResolveFullRound(session);

        Assert.Equal(200, session.Current.Players[0].Hp);
        Assert.True(session.Current.Enemies[1].Hp < 300);
        Assert.Equal(1, session.GetEnemyStatus(0, BattleStatus.Confused));

        int enemy1HpAfterR1 = session.Current.Enemies[1].Hp;
        session.SelectDefend(0);
        ResolveFullRound(session);

        // Self-target roll was a no-op; neither player nor otherEnemy took damage; status expired.
        Assert.Equal(200, session.Current.Players[0].Hp);
        Assert.Equal(enemy1HpAfterR1, session.Current.Enemies[1].Hp);
        Assert.Equal(0, session.GetEnemyStatus(0, BattleStatus.Confused));
    }

    [Fact]
    public void Silence_blocks_player_magic_and_falls_back_by_magic_polarity_and_blocks_enemy_magic()
    {
        var p0 = new ClassicBattlePlayer(0, Hp: 200, MaxHp: 200, Attack: 60, Defense: 20, Dexterity: 80)
        {
            Statuses = StatusRow(BattleStatus.Silence, 1)
        };
        var p1 = new ClassicBattlePlayer(1, Hp: 200, MaxHp: 200, Attack: 60, Defense: 20, Dexterity: 70)
        {
            Statuses = StatusRow(BattleStatus.Silence, 1)
        };
        var enemy = new ClassicBattleEnemy(1, Level: 4, Hp: 400, Attack: 20, Defense: 10, Dexterity: 10, PhysicalResistance: 1)
        {
            MagicId = 60,
            MagicRate = 10,
            MagicStrength = 50,
            Statuses = StatusRow(BattleStatus.Silence, 1)
        };

        var magicTable = new BattleMagicTable([
            new BattleMagicRecord(magicNumber: 60, baseDamage: 100, elemental: 0, costMp: 0, soundId: 133,
                effect: 22, type: (int)BattleMagicType.AttackAll)
        ]);
        var session = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([p0, p1], [enemy]),
            new DeterministicRandom(1, 1, 0, 16)); // p0 physical hit, enemy physical attack evaded
        session.BindMagicContext(null, magicTable);

        Assert.False(session.CanCastMagic(0));
        Assert.False(session.CanCastMagic(1));

        bool offensiveMagicRan = false;
        bool defensiveMagicRan = false;
        session.SelectScriptAction(0, 0, (_, _, _) => offensiveMagicRan = true, isMagic: true, isOffensiveMagic: true);
        session.SelectScriptAction(1, 1, (_, _, _) => defensiveMagicRan = true, isMagic: true, isOffensiveMagic: false);

        ResolveFullRound(session);

        // Both magic callbacks were blocked by Silence:
        // p0 fell back to physical attack; p1 fell back to Defend (Defense count +2).
        Assert.False(offensiveMagicRan);
        Assert.False(defensiveMagicRan);
        Assert.True(session.Current.Enemies[0].Hp < 400);
        Assert.Equal(1, session.Current.Players[0].Counts.Attack);
        Assert.Equal(2, session.Current.Players[1].Counts.Defense);
        // Silenced enemy could not cast magic (no EnemyMagicCast SFX).
        Assert.DoesNotContain(session.DrainSfxEvents(), e => e.Kind == BattleSfxKind.EnemyMagicCast);

        // After round-end decrement (1 -> 0), both players can cast magic again.
        Assert.True(session.CanCastMagic(0));
        Assert.True(session.CanCastMagic(1));
        session.SelectScriptAction(0, 0, (_, _, _) => offensiveMagicRan = true, isMagic: true, isOffensiveMagic: true);
        session.SelectScriptAction(1, 1, (_, _, _) => defensiveMagicRan = true, isMagic: true, isOffensiveMagic: false);
        ResolveFullRound(session);

        Assert.True(offensiveMagicRan);
        Assert.True(defensiveMagicRan);
    }

    [Fact]
    public void Puppet_makes_dead_ally_auto_attack_until_expired_and_only_applies_to_dead_player()
    {
        var aliveAlly = new ClassicBattlePlayer(0, Hp: 200, MaxHp: 200, Attack: 30, Defense: 20, Dexterity: 50);
        var puppetAlly = new ClassicBattlePlayer(1, Hp: 200, MaxHp: 200, Attack: 80, Defense: 20, Dexterity: 50);
        var enemy = new ClassicBattleEnemy(1, Level: 1, Hp: 500, Attack: 10, Defense: 10, Dexterity: 5, PhysicalResistance: 1)
        {
            Statuses = StatusRow(BattleStatus.Sleep, 3)
        };

        var session = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([aliveAlly, puppetAlly], [enemy]),
            new DeterministicRandom(1, 1, 2));

        // Puppet cannot be applied to a living player (global.c PAL_SetPlayerStatus).
        Assert.False(session.TrySetPlayerStatus(1, (int)BattleStatus.Puppet, 1));

        // Kill ally 1, then apply Puppet for 1 round.
        session.InflictDamageToPlayer(1, 200);
        Assert.Equal(0, session.Current.Players[1].Hp);
        Assert.True(session.TrySetPlayerStatus(1, (int)BattleStatus.Puppet, 1));

        // Only living ally 0 selects (Defend); dead puppet ally 1 auto-attacks enemy!
        session.SelectDefend(0);
        Assert.Equal(ClassicBattlePhase.Resolving, session.Current.Phase);
        ResolveFullRound(session);

        int enemyHpAfterPuppetRound = session.Current.Enemies[0].Hp;
        Assert.True(enemyHpAfterPuppetRound < 500);
        Assert.Equal(1, session.Current.Players[1].Counts.Attack);
        Assert.Equal(0, session.GetPlayerStatus(1, BattleStatus.Puppet));

        // Round 2: Puppet expired -> dead ally 1 passes and enemy HP stays unchanged.
        session.SelectDefend(0);
        ResolveFullRound(session);
        Assert.Equal(enemyHpAfterPuppetRound, session.Current.Enemies[0].Hp);
        Assert.Equal(1, session.Current.Players[1].Counts.Attack);
    }

    [Fact]
    public void Protect_haste_and_dual_attack_apply_effects_and_expire_while_persistent_equipment_status_stays()
    {
        // Player starts with timed Protect=1, Haste=1, DualAttack=1.
        // Base Dexterity=20 < Enemy speed=(5+6)*3+50=83, but Haste triples player dex to 60*... wait:
        // Use player Dex=40 -> Haste=120 > Enemy speed 83 -> Player acts FIRST in Round 1, SECOND in Round 2!
        var statuses = new int[BattleEquipmentState.StatusCount];
        statuses[(int)BattleStatus.Protect] = 1;
        statuses[(int)BattleStatus.Haste] = 1;
        statuses[(int)BattleStatus.DualAttack] = 1;
        statuses[(int)BattleStatus.Bravery] = 60000; // persistent equipment status (>= 1000)

        var player = new ClassicBattlePlayer(0, Hp: 500, MaxHp: 500, Attack: 50, Defense: 20, Dexterity: 40)
        {
            Statuses = statuses
        };
        var enemy = new ClassicBattleEnemy(1, Level: 5, Hp: 2000, Attack: 80, Defense: 10, Dexterity: 50, PhysicalResistance: 1);

        // Random draws:
        // Round 1: p0 strike1 (add=1, crit=1, role0=1), p0 strike2 (add=1, crit=1, role0=1),
        //          enemy hit (target=0, evade=0, strRand=0, hitRand=0, equiv=1)
        // Round 2: enemy hit (target=0, evade=0, strRand=0, hitRand=0, equiv=1),
        //          p0 single strike (add=1, crit=1, role0=1)
        var random = new DeterministicRandom(
            1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 1,
            0, 0, 0, 0, 1, 1, 1, 1);

        var session = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([player], [enemy]), random);

        // Round 1: Haste puts player ahead of enemy in ActionQueue; DualAttack executes 2 strikes.
        session.SelectAttack(0, 0);
        Assert.Equal(ClassicBattleSide.Player, session.Current.ActionQueue[0].Side);

        int r1PlayerStrikes = 0;
        int r1EnemyDamage = 0;
        while (session.Current.Phase == ClassicBattlePhase.Resolving && session.Current.Round == 1)
        {
            session.ResolveNextAction();
            if (session.Current.LastAction is { Attacker: ClassicBattleSide.Player }) r1PlayerStrikes++;
            if (session.Current.LastAction is { Attacker: ClassicBattleSide.Enemy } eAct) r1EnemyDamage = eAct.Damage;
        }

        Assert.Equal(2, r1PlayerStrikes);
        // Timed statuses expired (1 -> 0), persistent Bravery (60000) preserved!
        Assert.Equal(0, session.GetPlayerStatus(0, BattleStatus.Protect));
        Assert.Equal(0, session.GetPlayerStatus(0, BattleStatus.Haste));
        Assert.Equal(0, session.GetPlayerStatus(0, BattleStatus.DualAttack));
        Assert.Equal(60000, session.GetPlayerStatus(0, BattleStatus.Bravery));

        // Round 2: Haste expired -> Enemy acts FIRST; DualAttack expired -> 1 strike; Protect expired -> ~2x enemy damage.
        session.SelectAttack(0, 0);
        Assert.Equal(ClassicBattleSide.Enemy, session.Current.ActionQueue[0].Side);

        int r2PlayerStrikes = 0;
        int r2EnemyDamage = 0;
        while (session.Current.Phase == ClassicBattlePhase.Resolving && session.Current.Round == 2)
        {
            session.ResolveNextAction();
            if (session.Current.LastAction is { Attacker: ClassicBattleSide.Player }) r2PlayerStrikes++;
            if (session.Current.LastAction is { Attacker: ClassicBattleSide.Enemy } eAct) r2EnemyDamage = eAct.Damage;
        }

        Assert.Equal(1, r2PlayerStrikes);
        Assert.True(r2EnemyDamage >= r1EnemyDamage * 2 - 1,
            $"Expected un-protected damage ({r2EnemyDamage}) to be roughly double protected damage ({r1EnemyDamage}).");
    }

    [Fact]
    public void End_of_round_poison_ticks_ally_before_enemy_updates_script_entries_and_handles_lethal_enemy_poison()
    {
        var player = new ClassicBattlePlayer(0, Hp: 100, MaxHp: 100, Attack: 20, Defense: 20, Dexterity: 50);
        var enemy = new ClassicBattleEnemy(1, Level: 1, Hp: 30, Attack: 10, Defense: 10, Dexterity: 10, PhysicalResistance: 1)
        {
            Experience = 77,
            Cash = 55,
            Statuses = StatusRow(BattleStatus.Sleep, 2)
        };

        var poisonRow = Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray();
        poisonRow[0] = new PoisonSlot(201, 0x0500);
        var partyPoisons = new PartyPoisonState([0], [poisonRow], new Dictionary<int, int> { [201] = 1 });

        var tickOrder = new List<string>();
        ClassicBattleSession? session = null;
        session = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([player], [enemy]),
            new DeterministicRandom());
        session.BindPoisonContext(
            partyPoisons: partyPoisons,
            runPlayerPoisonScript: (scriptEntry, roleId) =>
            {
                tickOrder.Add($"player:{roleId}:0x{scriptEntry:X4}");
                session!.InflictDamageToPlayerByRole(roleId, 15);
                return scriptEntry + 1;
            },
            runEnemyPoisonScript: (scriptEntry, slot) =>
            {
                tickOrder.Add($"enemy:{slot}:0x{scriptEntry:X4}");
                session!.InflictDamageToEnemy(0, slot, 20);
                return scriptEntry + 1;
            });

        Assert.True(session.AddEnemyPoison(0, poisonId: 301, scriptEntry: 0x0600));
        Assert.Equal([201], session.Current.Players[0].PoisonIds);
        Assert.Equal([301], session.Current.Enemies[0].PoisonIds);

        // Round 1: player takes 15 poison damage (100 -> 85), enemy takes 20 poison damage (30 -> 10).
        session.SelectDefend(0);
        ResolveFullRound(session);

        Assert.Equal(["player:0:0x0500", "enemy:0:0x0600"], tickOrder);
        Assert.Equal(85, session.Current.Players[0].Hp);
        Assert.Equal(10, session.Current.Enemies[0].Hp);
        Assert.Equal(0x0501, partyPoisons.Slots(0)[0].ScriptEntry);
        Assert.Equal(ClassicBattlePhase.Selecting, session.Current.Phase);

        // Round 2: enemy takes another 20 poison damage (10 -> 0) -> battle settles Won with rewards!
        session.SelectDefend(0);
        ResolveFullRound(session);

        Assert.Equal(70, session.Current.Players[0].Hp);
        Assert.Equal(0, session.Current.Enemies[0].Hp);
        Assert.Equal(ClassicBattlePhase.Won, session.Current.Phase);
        Assert.NotNull(session.Completion);
        Assert.Equal(77, session.ExperienceGained);
        Assert.Equal(55, session.CashGained);
        Assert.Contains(session.DrainSfxEvents(), e => e.Kind == BattleSfxKind.PoisonTick);
    }

    [Fact]
    public void Lethal_ally_poison_at_round_end_settles_battle_lost()
    {
        var player = new ClassicBattlePlayer(0, Hp: 20, MaxHp: 100, Attack: 20, Defense: 20, Dexterity: 50);
        var enemy = new ClassicBattleEnemy(1, Level: 1, Hp: 200, Attack: 10, Defense: 10, Dexterity: 10, PhysicalResistance: 1)
        {
            Statuses = StatusRow(BattleStatus.Sleep, 2)
        };

        ClassicBattleSession? session = null;
        session = ClassicBattleSession.CreateWithCombatScripts(
            new ClassicBattleDefinition([player], [enemy]),
            new DeterministicRandom());
        session.BindPoisonContext(
            runPlayerPoisonScript: (scriptEntry, roleId) =>
            {
                session!.InflictDamageToPlayerByRole(roleId, 25);
                return scriptEntry;
            });
        Assert.True(session.ApplyPoisonToPlayer(0, poisonId: 202, scriptEntry: 0x0700));

        session.SelectDefend(0);
        ResolveFullRound(session);

        Assert.Equal(0, session.Current.Players[0].Hp);
        Assert.Equal(ClassicBattlePhase.Lost, session.Current.Phase);
        Assert.NotNull(session.Completion);
    }
}
