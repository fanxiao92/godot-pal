using Pal.Core.Battle;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.Tests;

public sealed class ScriptBattleAdmissionTests
{
    private readonly TriggerBattleContent content = MidbattleRoleHookTests.Content(60);

    [Theory]
    [InlineData(99)]
    [InlineData(100)]
    [InlineData(65535)]
    public void Script_level_is_preserved_until_victory_clamps_the_growth_index(int level)
    {
        var roles = new RoleLiveState([content.InitialRoles[0]]);
        roles.SetField(0, 6, level);
        var role = roles.Roles[0];
        using var random = OriginalBattleRandom.FromState(12345);
        var enemy = content.EnemyTeams[18][0] with { Hp = 1, Dexterity = 0 };
        if (level > 99)
            Assert.Throws<InvalidDataException>(() => new ClassicBattleLifecycleSession(role, content.Players[0], enemy, content.GrowthByRole[0], random));
        var battle = Start(role, enemy, random);
        Assert.Equal(level, battle.Current.Roles[0].Level);
        battle.SelectAttack(0, 0);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Won, battle.Completion!.Outcome);
        Assert.Equal(99, battle.Current.Roles[0].Level);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(65536)]
    public void Non_word_levels_are_not_script_inputs(int level)
    {
        using var random = OriginalBattleRandom.FromState(12345);
        Assert.Throws<InvalidDataException>(() => Start(content.InitialRoles[0] with { Level = level }, content.EnemyTeams[18][0], random));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(999, true)]
    public void Living_script_sleep_skips_one_action_and_ticks_once(int rounds, bool declared)
    {
        using var random = OriginalBattleRandom.FromState(12345);
        var roles = new RoleLiveState([content.InitialRoles[0]]);
        Assert.True(roles.SetStatus(0, 2, rounds));
        var role = roles.Roles[0];
        var enemy = content.EnemyTeams[18][0];
        var equipment = declared ? BattleEquipmentState.Initialize(
            Enumerable.Range(0, 6).Select(_ => (IReadOnlyList<int>)new int[6]).ToArray(), new Dictionary<int, BattleEquipmentObject>()) : null;
        if (rounds > 0)
            Assert.Throws<InvalidDataException>(() => new ClassicBattleLifecycleSession(role, Project(role, equipment), enemy, content.GrowthByRole[0], random, equipment));
        var battle = Start(role, enemy, random, equipment);
        if (rounds > 0)
        {
            Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Combat.Phase);
            Assert.Equal(rounds, battle.Current.Combat.Players[0].Statuses[2]);
            Assert.True(battle.ResolveNextAction());
            Assert.True(battle.ResolveNextAction());
            Assert.Equal(rounds - 1, battle.Current.Roles[0].Statuses[2]);
            Assert.Equal(0, battle.Current.Combat.Players[0].Counts.Attack);
            Assert.Equal(enemy.Hp, battle.Current.Combat.Enemies[0].Hp);
        }
        Assert.Equal(rounds > 1 ? ClassicBattlePhase.Resolving : ClassicBattlePhase.Selecting, battle.Current.Combat.Phase);
        if (rounds <= 1) battle.SelectAttack(0, 0);
    }

    [Theory]
    [InlineData(2, 1000, 100)]
    [InlineData(2, 1, 0)]
    [InlineData(4, 1, 100)]
    [InlineData(3, 1, 100)]
    public void Other_unsettled_statuses_stay_outside_the_entry_domain(int status, int value, int hp)
    {
        using var random = OriginalBattleRandom.FromState(12345);
        int[] statuses = new int[9];
        statuses[status] = value;
        var role = content.InitialRoles[0] with { Hp = hp, Statuses = statuses };
        Assert.Throws<InvalidDataException>(() => Start(role, content.EnemyTeams[18][0], random));
    }

    private ClassicBattlePlayer Project(BattleRoleSnapshot role, BattleEquipmentState? equipment) => content.Players[0] with
    {
        Hp = role.Hp, Statuses = role.Statuses,
        Equipment = equipment is null ? content.Players[0].Equipment : role.Equipment
    };

    private ClassicBattleLifecycleSession Start(BattleRoleSnapshot role, ClassicBattleEnemy enemy, IBattleRandom random,
        BattleEquipmentState? equipment = null) => ClassicBattleLifecycleSession.CreateWithCombatScripts([role],
            [Project(role, equipment)], [enemy],
            new Dictionary<int, ClassicBattleGrowthData> { [0] = content.GrowthByRole[0] }, random, equipment);
}
