using Pal.Core.Battle;
using Xunit;

namespace Pal.Core.Tests;

public sealed class BattleSingleTargetDamageTests
{
    // fight.c:3628-3674, 4419, 748. Initial HP is a positive SHORT. With defense 24,
    // 10000 attack gives base 19962; both +1 and the final scale of 1 fit SHORT.
    [Theory]
    [InlineData(false, 0, ClassicBattlePhase.Won)]
    [InlineData(true, 26610, ClassicBattlePhase.Selecting)]
    public void Only_the_final_health_word_decides_the_kill(bool dual, int finalHp, ClassicBattlePhase phase)
    {
        var random = new StrikeRandom();
        var battle = Start(random, 10000, 1000, dual);
        battle.SelectAttack(0, 0);
        Assert.True(battle.ResolveNextAction()); // faster sleeping enemy
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(19963, battle.Current.LastAction!.Damage);
        Assert.False(battle.Current.LastAction.SecondStrike);
        if (dual)
        {
            Assert.Equal((46573, 301), (battle.Current.Enemies[0].Hp, battle.Current.Enemies[0].ObjectId));
            Assert.Equal((0, 0), (battle.ExperienceGained, battle.CashGained));
            Assert.DoesNotContain(battle.PendingSfxEvents, e => e.Kind == BattleSfxKind.EnemyDeath);
            Assert.Null(battle.Completion);
            Assert.True(battle.ResolveNextAction());
            Assert.True(battle.Current.LastAction!.SecondStrike);
            Assert.Equal((0, 19963), (battle.Current.LastAction.TargetIndex, battle.Current.LastAction.Damage));
        }
        Assert.Equal(phase, battle.Current.Phase);
        Assert.Equal((finalHp, dual ? 301 : 0), (battle.Current.Enemies[0].Hp, battle.Current.Enemies[0].ObjectId));
        Assert.Equal(dual ? (0, 0) : (17, 23), (battle.ExperienceGained, battle.CashGained));
        Assert.Equal(dual ? 0 : 1, battle.PendingSfxEvents.Count(e => e.Kind == BattleSfxKind.EnemyDeath));
        Assert.Equal(new ClassicBattleCounts(1, 2), battle.Current.Counts);
        Assert.Equal(dual ? "QQACRSACRSH" : "QQACRSH", random.Draws);
    }

    [Theory]
    [InlineData(54, false, 1, ClassicBattlePhase.Selecting)]
    [InlineData(53, false, 0, ClassicBattlePhase.Won)]
    [InlineData(43, false, 0, ClassicBattlePhase.Won)]
    [InlineData(54, true, 1, ClassicBattlePhase.Selecting)]
    [InlineData(53, true, 0, ClassicBattlePhase.Selecting)]
    [InlineData(43, true, 0, ClassicBattlePhase.Selecting)]
    public void Single_hit_checks_survival_exact_kill_and_overkill_before_the_next_command(
        int hp, bool reserve, int finalHp, ClassicBattlePhase phase)
    {
        var random = new StrikeRandom();
        var battle = Start(random, 45, hp, dual: false, reserve: reserve);
        battle.SelectAttack(0, 0);
        Assert.True(battle.ResolveNextAction());
        if (reserve) Assert.True(battle.ResolveNextAction());
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(53, battle.Current.LastAction!.Damage);
        Assert.Equal((finalHp, finalHp == 0 ? 0 : 301), (battle.Current.EnemyHp, battle.Current.Enemies[0].ObjectId));
        Assert.Equal(phase, battle.Current.Phase);
        Assert.Equal(finalHp == 0 ? (17, 23) : (0, 0), (battle.ExperienceGained, battle.CashGained));
        Assert.Equal(finalHp == 0 ? 1 : 0, battle.PendingSfxEvents.Count(e => e.Kind == BattleSfxKind.EnemyDeath));
        Assert.Equal(reserve ? "QQQACRSH" : "QQACRSH", random.Draws);
    }

    [Theory]
    [InlineData(45, 107, 53, 54, 1)]
    [InlineData(45, 106, 53, 53, 0)]
    [InlineData(45, 53, 53, 0, 0)]
    [InlineData(45, 43, 53, 65526, 0)]
    [InlineData(10000, 1000, 19963, 46573, 26610)]
    public void Dual_attack_keeps_the_first_slot_until_both_hits_even_with_another_living_enemy(
        int attack, int hp, int damage, int firstWord, int finalHp)
    {
        var random = new StrikeRandom();
        var battle = Start(random, attack, hp, dual: true, reserve: true);
        battle.SelectAttack(0, 0);
        Assert.True(battle.ResolveNextAction()); // both faster enemies sleep
        Assert.True(battle.ResolveNextAction());
        Assert.True(battle.ResolveNextAction());
        Assert.Equal((firstWord, 301), (battle.Current.EnemyHp, battle.Current.Enemies[0].ObjectId));
        Assert.Equal((0, damage, false), (battle.Current.LastAction!.TargetIndex, battle.Current.LastAction.Damage,
            battle.Current.LastAction.SecondStrike));
        Assert.Equal((0, 0), (battle.ExperienceGained, battle.CashGained));
        Assert.DoesNotContain(battle.DrainSfxEvents(), e => e.Kind == BattleSfxKind.EnemyDeath);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal((0, damage, true), (battle.Current.LastAction!.TargetIndex, battle.Current.LastAction.Damage,
            battle.Current.LastAction.SecondStrike));
        Assert.Equal((finalHp, finalHp == 0 ? 0 : 301), (battle.Current.EnemyHp, battle.Current.Enemies[0].ObjectId));
        Assert.Equal((hp, 302), (battle.Current.Enemies[1].Hp, battle.Current.Enemies[1].ObjectId));
        Assert.Equal(finalHp == 0 ? (17, 23) : (0, 0), (battle.ExperienceGained, battle.CashGained));
        var sounds = battle.DrainSfxEvents();
        Assert.DoesNotContain(sounds, e => e.Kind == BattleSfxKind.EnemiesCleared);
        if (finalHp == 0) Assert.Equal(new BattleSfxEvent(BattleSfxKind.EnemyDeath, 29, 0, 0), sounds[^1]);
        Assert.Equal(finalHp == 0 ? 1 : 0, sounds.Count(e => e.Kind == BattleSfxKind.EnemyDeath));
        Assert.Equal(ClassicBattlePhase.Selecting, battle.Current.Phase);
        Assert.Null(battle.Completion);
        Assert.Equal("QQQACRSACRSH", random.Draws);
    }

    private static ClassicBattleSession Start(StrikeRandom random, int attack, int hp, bool dual, bool reserve = false)
    {
        var player = new ClassicBattlePlayer(0, 100, 100, attack, 0, 5)
            { Statuses = [0, 0, 0, 0, 0, 0, 0, 0, dual ? 1 : 0] };
        var enemy = new ClassicBattleEnemy(7, 0, hp, 0, 0, 200, 1)
        {
            ObjectId = 301, Experience = 17, Cash = 23, DeathSound = 29,
            Statuses = [0, 0, 1, 0, 0, 0, 0, 0, 0]
        };
        return ClassicBattleSession.CreateWithCombatScripts(new([player], reserve
            ? [enemy, enemy with { ObjectId = 302 }] : [enemy]), random);
    }

    private sealed class StrikeRandom : IBattleRandom
    {
        public string Draws { get; private set; } = "";

        public int NextInclusive(int from, int to)
        {
            Draws += (from, to) switch
            {
                (1, 2) => "A", (0, 5) => "C", (0, 11) => "R", (2, 3) => "H",
                _ => throw new InvalidOperationException($"Unexpected roll {from}..{to}")
            };
            return Math.Max(1, from);
        }

        public float NextInclusive(float from, float to)
        {
            Draws += (from, to) switch
            {
                (.9f, 1.1f) => "Q", (1f, 1.125f) => "S",
                _ => throw new InvalidOperationException($"Unexpected scale {from}..{to}")
            };
            return 1f;
        }
    }
}
