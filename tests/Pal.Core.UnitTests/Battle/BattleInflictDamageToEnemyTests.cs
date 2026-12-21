using Pal.Core.Battle;
using Xunit;

namespace Pal.Core.Tests;

public sealed class BattleInflictDamageToEnemyTests
{
    // script.c:1035-1048: the operand is a WORD, not a signed damage or a saturating debit.
    [Theory]
    [InlineData(0, 65535, 2, 8)]
    [InlineData(1, 65535, 2, 9)]
    [InlineData(0, 1, 0, 8)]
    [InlineData(1, 1, 0, 7)]
    [InlineData(0, 32769, 0, 8)]   // WORD 0x8000 reads as -32768
    [InlineData(0, 32770, 32767, 8)]
    public void Opcode_0021_checks_the_signed_result_only_for_occupied_targets(int scope, int damage, int hp, int other)
    {
        using var random = new OriginalBattleRandom(1);
        var battle = ClassicBattleSession.CreateWithCombatScripts(new([new(0, 100, 100, 45, 0, 5)],
            [new(7, 0, 1, 0, 0, 0, 1) { Experience = 17, Cash = 23, DeathSound = 29 },
             new(0, 0, 0, 0, 0, 0, 0) { IsEmpty = true }, new(8, 0, 8, 0, 0, 0, 1)]), random);

        battle.InflictDamageToEnemy(scope, 0, damage);

        Assert.Equal(new[] { (hp, hp == 0 ? 0 : 7), (0, 0), (other, 8) },
            battle.Current.Enemies.Select(e => (e.Hp, e.ObjectId)));
        Assert.Equal(hp == 0 ? (17, 23) : (0, 0), (battle.ExperienceGained, battle.CashGained));
        if (hp == 0)
        {
            Assert.Equal(new BattleSfxEvent(BattleSfxKind.EnemyDeath, 29, -1, 0), Assert.Single(battle.DrainSfxEvents()));
            battle.InflictDamageToEnemy(0, 0, 65535);
            Assert.Equal((0, 0), (battle.Current.Enemies[0].Hp, battle.Current.Enemies[0].ObjectId));
            Assert.Equal((17, 23), (battle.ExperienceGained, battle.CashGained));
        }
        Assert.Empty(battle.PendingSfxEvents);
    }
}
