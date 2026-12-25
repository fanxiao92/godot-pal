using Xunit;
using Pal.Core.State;
using Pal.Core.Battle;

namespace Pal.Core.Tests;

public sealed class ClassicBattleLifecycleSessionTests
{
    [Fact]
    public void First_turn_hooks_run_in_slot_order_and_stop_on_result_before_selection()
    {
        var calls = new List<(int Address, int Slot)>();
        var session = ClassicBattleLifecycleSession.CreateWithCombatScripts(
            [Role()], [new(1, 100, 150, 40, 20, 100)],
            [new(7, 0, 43, 0, 0, 0, 1) { TurnStartScript = 30 },
             new(8, 0, 43, 0, 0, 0, 1) { TurnStartScript = 10 },
             new(9, 0, 43, 0, 0, 0, 1) { TurnStartScript = 20 }],
            new Dictionary<int, ClassicBattleGrowthData> { [1] = Growth() }, new ScriptedRandom([]),
            runEnemyScript: (combat, address, slot) =>
            {
                calls.Add((address, slot));
                if (slot == 1) combat.SetScriptBattleResult(1);
                return 0;
            });

        Assert.Equal(new[] { (30, 0), (10, 1) }, calls);
        Assert.Equal(ClassicBattlePhase.Lost, session.Current.Combat.Phase);
        Assert.Equal(0, session.Current.Combat.Round);
        Assert.NotNull(session.Completion);
    }

    [Fact]
    public void Victory_cures_local_poison_slots_using_object_levels_without_a_world_party()
    {
        var session = ClassicBattleLifecycleSession.CreateWithCombatScripts(
            [Role()], [new(1, 100, 150, 40, 20, 100) { Poisons = [1, 2] }],
            [new(7, 0, 43, 0, 0, 0, 1)],
            new Dictionary<int, ClassicBattleGrowthData> { [1] = Growth() }, WinningRandom());
        session.BindMagicContext(new RuntimeObjectUnionTable([
            new(0, ObjectUnionKind.Undetermined),
            new(1, ObjectUnionKind.Poison, Poison: new(3, 0, 0, 0)),
            new(2, ObjectUnionKind.Poison, Poison: new(4, 0, 0, 0))]), null);
        Assert.Equal(new[] { 1, 2 }, session.Current.Combat.Players[0].PoisonIds);
        session.SelectAttack(7);
        Assert.True(session.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Won, session.Completion!.Outcome);
        Assert.Equal(new[] { 2 }, session.Current.Combat.Players[0].PoisonIds);
    }

    [Theory]
    [InlineData(100, 150, 20, 50, 125, 35)]
    [InlineData(101, 150, 21, 50, 125, 35)]
    public void Real_won_settles_half_missing_hp_mp_and_keeps_action_counts(
        int hp, int maxHp, int mp, int maxMp, int finalHp, int finalMp)
    {
        var role = Role() with { Hp = hp, MaxHp = maxHp, Mp = mp, MaxMp = maxMp };
        var random = WinningRandom();
        var session = Start(role, random);
        Assert.Null(session.Completion);
        Assert.False(session.OwnsCompletion(null));
        Assert.True(session.Current.IsInBattle);
        Assert.All(session.Current.Role.HiddenExperience.Values, xp => Assert.Equal(0, xp.Count));
        session.SelectAttack(7);
        Assert.True(session.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Won, session.Completion!.Outcome);
        Assert.True(session.OwnsCompletion(session.Completion));
        Assert.False(session.Current.IsInBattle);
        Assert.Equal(finalHp, session.Current.Role.Hp);
        Assert.Equal(finalMp, session.Current.Role.Mp);
        Assert.Equal(new BattleExperienceSnapshot(5, 2, 17), session.Current.Role.PrimaryExperience);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 1), session.Current.Role.HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 2), session.Current.Role.HiddenExperience["health"]);
        Assert.Equal(2, session.Current.Role.Level);
        Assert.Equal(9, session.Current.Role.Magics[0]);
        Assert.Equal(43, session.Current.Combat.LastAction!.Damage);
        Assert.Equal(hp, role.Hp);
        random.AssertExhausted();
    }

    [Fact]
    public void Lost_keeps_zero_hp_no_mp_recovery_and_real_counts_then_next_start_revives_and_resets()
    {
        var random = new ScriptedRandom([F(.9f, 1.1f, 1), F(.9f, 1.1f, 1),
            I(1, 2, 1), I(0, 5, 1), F(1, 1.125f, 1), I(2, 3, 3),
            I(0, 0, 0), I(0, 16, 9), I(0, 2, 0), I(0, 1, 1), I(1, 10, 10)]);
        var session = Start(Role() with { Hp = 20 }, random, enemy: new(7, 0, 100, 0, 0, 0, 1));
        session.SelectAttack(7);
        session.ResolveNextAction();
        Assert.Null(session.Completion);
        Assert.Equal(1, session.Current.Role.HiddenExperience["attack"].Count);
        session.ResolveNextAction();
        Assert.Equal(ClassicBattlePhase.Lost, session.Completion!.Outcome);
        Assert.Equal(0, session.Current.Role.Hp);
        Assert.Equal(20, session.Current.Role.Mp);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 3), session.Current.Role.HiddenExperience["health"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 1), session.Current.Role.HiddenExperience["attack"]);
        Assert.False(session.Current.IsInBattle);
        Assert.All(session.Current.Role.Statuses, value => Assert.Equal(0, value));
        random.AssertExhausted();

        var nextRandom = WinningRandom();
        var next = Start(session.Current.Role, nextRandom);
        Assert.Equal(1, next.Current.Role.Hp);
        Assert.Equal(0, session.Current.Role.Hp);
        Assert.All(next.Current.Role.HiddenExperience.Values, xp => Assert.Equal(0, xp.Count));
        Assert.Equal(17, next.Current.Role.PrimaryExperience.Count);
        Assert.False(next.OwnsCompletion(session.Completion));
        next.SelectAttack(7);
        next.ResolveNextAction();
        Assert.Equal(75, next.Current.Role.Hp);
        Assert.Equal(35, next.Current.Role.Mp);
        nextRandom.AssertExhausted();
    }

    [Fact]
    public void Completed_lifecycle_is_immutable_idempotent_and_session_bound()
    {
        var random = WinningRandom();
        var session = Start(Role(), random);
        ClassicBattleLifecycleView initial = session.Current;
        Assert.False(session.ResolveNextAction());
        Assert.Throws<ArgumentOutOfRangeException>(() => session.SelectAttack(8));
        Assert.Same(initial, session.Current);
        session.SelectAttack(7);
        Assert.Throws<InvalidOperationException>(() => session.SelectAttack(7));
        session.ResolveNextAction();
        var terminal = session.Current;
        var receipt = session.Completion;
        Assert.False(session.ResolveNextAction());
        Assert.Throws<InvalidOperationException>(() => session.SelectAttack(7));
        Assert.Same(terminal, session.Current);
        Assert.Same(receipt, session.Completion);
        Assert.Equal(100, initial.Role.Hp);
        Assert.Equal(0, initial.Role.HiddenExperience["attack"].Count);
        var otherRandom = WinningRandom();
        var other = Start(terminal.Role, otherRandom);
        Assert.Equal(125, other.Current.Role.Hp);
        other.SelectAttack(7);
        other.ResolveNextAction();
        Assert.False(session.OwnsCompletion(other.Completion));
        Assert.False(other.OwnsCompletion(receipt));
        Assert.Equal(137, other.Current.Role.Hp);
        random.AssertExhausted();
        otherRandom.AssertExhausted();
    }

    [Fact]
    public void Cancel_selection_reopens_the_member_through_the_lifecycle_view_and_closes_after_the_settlement()
    {
        // uibattle.c 1225-1252: the cancel revert is a real selection edit through the lifecycle's
        // active combat owner; the finished lifecycle no longer accepts any selection input.
        var random = new ScriptedRandom([F(.9f, 1.1f, 1), F(.9f, 1.1f, 1), F(.9f, 1.1f, 1), .. PlayerStrike()]);
        var session = new ClassicBattleLifecycleSession([Role(4), Role(2)],
            [new(4, 100, 150, 40, 20, 100), new(2, 100, 150, 40, 20, 90)],
            [new(7, 0, 43, 0, 0, 0, 1)],
            new Dictionary<int, ClassicBattleGrowthData> { [4] = Growth(), [2] = Growth() }, random);
        session.SelectAttack(0, 0);
        Assert.Equal(1, session.Current.Combat.SelectingPlayerIndex);
        Assert.True(session.CancelSelection(), "Classic cancel must reopen the newest committed member selection.");
        Assert.Equal(0, session.Current.Combat.SelectingPlayerIndex);
        Assert.Null(session.Current.Combat.Players[0].SelectedEnemySlot);
        Assert.True(session.Current.IsInBattle);
        session.SelectAttack(0, 0);
        session.SelectAttack(1, 0);
        Assert.Equal(ClassicBattlePhase.Resolving, session.Current.Combat.Phase);
        Assert.Throws<InvalidOperationException>(() => session.CancelSelection());
        Assert.True(session.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Won, session.Completion!.Outcome);
        Assert.Throws<InvalidOperationException>(() => session.CancelSelection()); // finished lifecycle
        random.AssertExhausted();
    }

    [Fact]
    public void Role_and_growth_inputs_and_old_views_are_deeply_isolated()
    {
        BattleRoleSnapshot role = Role();
        ClassicBattleGrowthData growth = Growth();
        var random = WinningRandom();
        var session = Start(role, random, growth);
        ((int[])role.Equipment)[0] = 99;
        ((int[])role.Magics)[0] = 88;
        ((int[])role.Statuses)[0] = 1000;
        ((Dictionary<string, BattleExperienceSnapshot>)role.HiddenExperience)["attack"] = new(600, 99, 500);
        ((int[])growth.LevelUpExperience)[2] = 1;
        ((BattleLevelUpMagic[])growth.LevelUpMagics)[0] = new(1, 77);
        var before = session.Current;
        Assert.Throws<NotSupportedException>(() => ((IList<int>)before.Role.Magics)[0] = 66);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, BattleExperienceSnapshot>)before.Role.HiddenExperience)["health"] = new(0, 0, 0));
        session.SelectAttack(7);
        session.ResolveNextAction();
        Assert.Equal(9, session.Current.Role.Magics[0]);
        Assert.Equal(0, session.Current.Role.Equipment[0]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 1), session.Current.Role.HiddenExperience["attack"]);
        Assert.Equal(0, before.Role.HiddenExperience["attack"].Count);
        random.AssertExhausted();
    }

    [Theory]
    [InlineData("attack", "ATTACK")]
    [InlineData("magicPower", "magicpower")]
    public void Noncanonical_hidden_names_are_rejected_before_random_regardless_of_dictionary_comparer(string canonical, string alias)
    {
        var source = Role();
        var hidden = source.HiddenExperience.ToDictionary(pair => pair.Key == canonical ? alias : pair.Key,
            pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        var role = source with { HiddenExperience = hidden };
        var random = new ScriptedRandom([]);
        Assert.Throws<InvalidDataException>(() => Start(role, random));
        Assert.Equal(100, role.Hp);
        Assert.Equal(55, hidden[alias].Count);
        random.AssertExhausted();
    }

    [Fact]
    public void Canonical_hidden_names_remain_supported_with_case_insensitive_input_dictionary()
    {
        var source = Role();
        var role = source with { HiddenExperience = source.HiddenExperience.ToDictionary(pair => pair.Key,
            pair => pair.Value, StringComparer.OrdinalIgnoreCase) };
        var random = new ScriptedRandom([]);
        var session = Start(role, random);
        Assert.Equal(0, session.Current.Role.HiddenExperience["attack"].Count);
        Assert.Equal(55, role.HiddenExperience["attack"].Count);
        Assert.True(session.Current.IsInBattle);
        random.AssertExhausted();
    }

    [Theory]
    [InlineData("level"), InlineData("empty-thresholds"), InlineData("short-thresholds")]
    [InlineData("excess-mp"), InlineData("no-magics"), InlineData("status-overflow")]
    [InlineData("living-puppet"), InlineData("dead-status"), InlineData("gear"), InlineData("attack-overflow")]
    [InlineData("health"), InlineData("magic"), InlineData("attack"), InlineData("magicPower")]
    [InlineData("defense"), InlineData("dexterity"), InlineData("flee")]
    public void Unsupported_growth_rejected_before_start_changes_or_random(string scenario)
    {
        var role = Role();
        var growth = Growth();
        switch (scenario)
        {
            case "level": role = role with { Level = 100 }; break;
            case "empty-thresholds": growth = growth with { LevelUpExperience = new int[100] }; break;
            case "short-thresholds": growth = growth with { LevelUpExperience = new int[99] }; break;
            case "excess-mp": role = role with { Mp = 51 }; break;
            case "no-magics": role = role with { Magics = [] }; break;
            case "status-overflow": role = role with { Statuses = [0, 0, 0, 0, 0, 0, 0, 0, 1000] }; break;
            // #139: only a zero-HP member's puppet word may enter (it is cleared at battle start).
            case "living-puppet": role = role with { Statuses = [0, 0, 0, 0, 7, 0, 0, 0, 0] }; break;
            case "dead-status": role = role with { Hp = 0, Statuses = [3, 0, 0, 0, 0, 0, 0, 0, 0] }; break;
            case "gear": role = role with { Equipment = [1, 0, 0, 0, 0, 0] }; break;
            case "attack-overflow": role = role with { Attack = 65536 }; break;
            default:
                Assert.True(role.HiddenExperience.ContainsKey(scenario));
                var hidden = role.HiddenExperience.ToDictionary(x => x.Key, x => x.Value);
                hidden[scenario] = new(7, 100, 55);
                role = role with { HiddenExperience = hidden };
                break;
        }
        var random = new ScriptedRandom([]);
        int hp = role.Hp;
        BattleExperienceSnapshot primary = role.PrimaryExperience;
        var counts = role.HiddenExperience.Values.Select(x => x.Count).ToArray();
        Assert.Throws<InvalidDataException>(() => Start(role, random, growth));
        Assert.Equal(hp, role.Hp);
        Assert.Equal(primary, role.PrimaryExperience);
        Assert.Equal(counts, role.HiddenExperience.Values.Select(x => x.Count));
        random.AssertExhausted();
    }

    [Fact]
    public void Thresholds_use_role_level_for_primary_and_independent_hidden_levels()
    {
        var table = Enumerable.Repeat(1, 100).ToArray();
        table[2] = 6;
        table[3] = 8;
        var random = WinningRandom();
        var session = Start(Role() with { PrimaryExperience = new(5, 90, 17) }, random, Growth() with { LevelUpExperience = table });
        session.SelectAttack(7);
        session.ResolveNextAction();
        Assert.Equal(new BattleExperienceSnapshot(5, 90, 17), session.Current.Role.PrimaryExperience);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 0), session.Current.Role.HiddenExperience["magicPower"]);
        random.AssertExhausted();
    }

    [Fact]
    public void Two_round_won_keeps_real_weights_and_does_not_confuse_raw_hp_with_settled_hp()
    {
        var random = new ScriptedRandom([
            F(.9f, 1.1f, 1.1f), F(.9f, 1.1f, .9f), I(0, 0, 0), I(0, 16, 0), I(0, 2, 0), I(0, 1, 0), I(1, 10, 10),
            I(1, 2, 1), I(0, 5, 1), F(1, 1.125f, 1), I(2, 3, 2),
            F(.9f, 1.1f, .9f), F(.9f, 1.1f, 1.1f), I(1, 2, 2), I(0, 5, 0), F(1, 1.125f, 1), I(2, 3, 3)]);
        var session = Start(Role() with { Hp = 200, MaxHp = 200 }, random, dexterity: 22, enemy: new(7, 0, 100, 0, 0, 0, 1));
        session.SelectAttack(7);
        session.ResolveNextAction();
        session.ResolveNextAction();
        Assert.Null(session.Completion);
        Assert.Equal(180, session.Current.Role.Hp);
        Assert.Equal(57, session.Current.Combat.EnemyHp);
        session.SelectAttack(7);
        session.ResolveNextAction();
        Assert.Equal(180, session.Current.Combat.PlayerHp);
        Assert.Equal(190, session.Current.Role.Hp);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 2), session.Current.Role.HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 5), session.Current.Role.HiddenExperience["health"]);
        foreach (string name in new[] { "magic", "magicPower", "defense", "dexterity", "flee" })
            Assert.Equal(new BattleExperienceSnapshot(7, 3, 0), session.Current.Role.HiddenExperience[name]);
        Assert.Equal(200, session.Current.Role.MaxHp);
        Assert.Equal(50, session.Current.Role.MaxMp);
        random.AssertExhausted();
    }

    [Fact]
    public void Full_magic_slots_cannot_learn_and_current_known_future_and_zero_rows_are_legal()
    {
        var role = Role() with { Magics = Enumerable.Range(1, 32).ToArray() };
        var random = WinningRandom();
        var session = Start(role, random, Growth() with { LevelUpMagics = [new(1, 9), new(2, 0), new(3, 90), new(2, 91)] });
        session.SelectAttack(7);
        session.ResolveNextAction();
        Assert.Equal(Enumerable.Range(1, 32), session.Current.Role.Magics);
        random.AssertExhausted();
    }

    [Fact]
    public void Zero_hp_member_enters_at_one_hp_with_puppet_cleared_and_counts_reset_at_start()
    {
        // battle.c 1568-1583 (PAL_StartBattle): a zero-HP party member revives at exactly 1 HP and
        // loses its puppet status at the real battle start, together with the whole party's hidden
        // count reset; the authored snapshots stay untouched and no random is consumed.
        var dead = Role(4) with { Hp = 0, Statuses = [0, 0, 0, 0, 7, 0, 0, 0, 0] };
        var survivor = Role(2);
        var random = new ScriptedRandom([]);
        var session = new ClassicBattleLifecycleSession([dead, survivor],
            [new(4, 0, 150, 40, 20, 100), new(2, 100, 150, 40, 20, 90)],
            [new(7, 0, 43, 0, 0, 0, 1)],
            new Dictionary<int, ClassicBattleGrowthData> { [4] = Growth(), [2] = Growth() }, random);
        Assert.True(session.Current.IsInBattle);
        var roles = session.Current.Roles;
        Assert.Equal(1, roles[4].Hp);
        Assert.Equal(1, session.Current.Combat.Players[0].Hp);
        Assert.All(roles[4].Statuses, value => Assert.Equal(0, value));
        Assert.All(roles[2].Statuses, value => Assert.Equal(0, value));
        Assert.All(roles[4].HiddenExperience.Values, xp => Assert.Equal(0, xp.Count));
        Assert.All(roles[2].HiddenExperience.Values, xp => Assert.Equal(0, xp.Count));
        Assert.Equal(17, roles[4].PrimaryExperience.Count); // battle.c 1581: primary counts survive
        Assert.Equal(0, dead.Hp);
        Assert.Equal(7, dead.Statuses[4]);
        Assert.Equal(55, dead.HiddenExperience["attack"].Count);
        random.AssertExhausted();
    }

    [Fact]
    public void Hp_zero_with_unsupported_combat_is_rejected_without_reviving_or_resetting_source()
    {
        var role = Role() with { Hp = 0 };
        var random = new ScriptedRandom([]);
        Assert.Throws<InvalidDataException>(() => new ClassicBattleLifecycleSession(role,
            new(1, 0, 150, 40, 20, 100), new(7, 0, 43, 0, 0, 0, 1) { DualMove = 1 }, Growth(), random));
        Assert.Equal(0, role.Hp);
        Assert.Equal(55, role.HiddenExperience["health"].Count);
        random.AssertExhausted();
    }

    // The victory settlement below is hand-derived from PAL_BattleWon (battle.c 1003-1349) and
    // PAL_PlayerLevelUp (global.c 2347): every KO accumulates its WORD reward exactly once, only
    // a Won outcome grants them, each surviving member gains the full experience, and the primary
    // level-up consumes its six draws (10+0..7, 8+0..5, 4+0..1, 4+0..1, 2+0..1, 2+0..1) before the
    // hidden tracks distribute (exp*count/total)*2 in the health, magic, attack, magicPower,
    // defense, dexterity, flee order with one 1..2 draw per crossed hidden threshold.
    [Fact]
    public void Won_grants_ko_rewards_with_full_primary_growth_hidden_ratios_and_magic_learning()
    {
        // primary 5+120 crosses the level-2 threshold 100 once (remainder 25); hidden counts 2/1
        // over total 3 carry 7 into (120*2/3)*2=160 and (120*1/3)*2=80; the level-3 row learns at
        // the first free magic slot; the level-up recovery then covers all battle damage.
        var random = new ScriptedRandom([.. WinningDraws(),
            I(0, 7, 7), I(0, 5, 5), I(0, 1, 1), I(0, 1, 0), I(0, 1, 1), I(0, 1, 0), I(1, 2, 2)]);
        var session = Start(Role(), random, enemy: new(7, 0, 43, 0, 0, 0, 1) { Experience = 120, Cash = 250 });
        session.SelectAttack(7);
        Assert.True(session.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Won, session.Completion!.Outcome);
        BattleRoleSnapshot settled = session.Current.Role;
        Assert.Equal(3, settled.Level);
        var report = Assert.Single(session.VictorySettlement!.Growth);
        Assert.Equal(new BattleGrowthPanel(2, 100, 150, 20, 50, 0, 0, 0, 0, 0), report.BeforeLevelUp);
        Assert.Equal(new BattleGrowthPanel(3, 167, 167, 63, 63, 5, 4, 3, 2, 2), report.AfterLevelUp);
        Assert.Equal(new[] { 10 }, report.LearnedMagics);
        Assert.Equal(169, settled.MaxHp); // 150 +10+7, hidden health +2
        Assert.Equal(169, settled.Hp);
        Assert.Equal(63, settled.MaxMp); // 50 +8+5
        Assert.Equal(63, settled.Mp);
        Assert.Equal(new BattleExperienceSnapshot(25, 3, 17), settled.PrimaryExperience);
        Assert.Equal(new BattleExperienceSnapshot(67, 4, 2), settled.HiddenExperience["health"]);
        Assert.Equal(new BattleExperienceSnapshot(87, 3, 1), settled.HiddenExperience["attack"]);
        foreach (string name in new[] { "magic", "magicPower", "defense", "dexterity", "flee" })
            Assert.Equal(new BattleExperienceSnapshot(7, 3, 0), settled.HiddenExperience[name]);
        Assert.Equal(new[] { 9, 10 }, settled.Magics.Take(2).ToArray());
        random.AssertExhausted();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void In_battle_death_stays_dead_with_correct_identity_at_every_party_position(int dyingIndex)
    {
        // #139: a member killed by a real enemy strike stays dead at every party position — never
        // revived per action — and settles with its own RoleId, frozen counts and half recovery.
        int[] roleIds = [4, 2, 5];
        int firstLiving = Enumerable.Range(0, 3).First(i => i != dyingIndex);
        int secondLiving = Enumerable.Range(0, 3).Last(i => i != dyingIndex);
        var random = new ScriptedRandom([
            F(.9f, 1.1f, 1), F(.9f, 1.1f, 1), F(.9f, 1.1f, 1), F(.9f, 1.1f, 1),
            I(0, 2, dyingIndex), I(0, 16, 0), I(0, 2, 0), I(0, 1, 0), I(1, 10, 1),
            .. PlayerStrike(), .. PlayerStrike(),
            F(.9f, 1.1f, 1), F(.9f, 1.1f, 1), F(.9f, 1.1f, 1),
            I(0, 2, firstLiving), I(0, 16, 15),
            .. PlayerStrike(), .. PlayerStrike()]);
        var session = new ClassicBattleLifecycleSession(roleIds.Select(id => Role(id) with { Hp = 20 }).ToArray(),
            roleIds.Select(id => new ClassicBattlePlayer(id, 20, 150, 40, 20, 100)).ToArray(),
            [new(7, 0, 172, 100, 0, 500, 1)],
            roleIds.ToDictionary(id => id, _ => Growth()), random);
        int dyingRole = roleIds[dyingIndex];
        session.SelectAttack(0, 0);
        session.SelectAttack(1, 0);
        session.SelectAttack(2, 0);
        // The dex500 enemy strikes first and its clamped 20 hit kills the designated member.
        Assert.True(session.ResolveNextAction());
        Assert.Equal(0, session.Current.Combat.Players[dyingIndex].Hp);
        Assert.Equal((ClassicBattleSide.Enemy, dyingRole, dyingIndex, 20, false),
            (session.Current.Combat.LastAction!.Attacker, session.Current.Combat.LastAction.TargetId,
                session.Current.Combat.LastAction.TargetIndex, session.Current.Combat.LastAction.Damage,
                session.Current.Combat.LastAction.Evaded));
        // The party entries keep their queue positions (all were alive at the same halved speed
        // when the round was built): each living member answers at its own party index while the
        // dead member's own entry is a pass that draws nothing, presents nothing and never
        // revives it to 1 HP.
        var lastPresented = session.Current.Combat.LastAction;
        foreach (int index in new[] { 0, 1, 2 })
        {
            Assert.True(session.ResolveNextAction());
            var action = session.Current.Combat.LastAction;
            if (index == dyingIndex)
            {
                Assert.Same(lastPresented, action);
                Assert.Equal(0, session.Current.Combat.Players[dyingIndex].Hp);
            }
            else
            {
                Assert.Equal((index, roleIds[index], 43), (action!.ActorIndex,
                    session.Current.Combat.Players[action.ActorIndex].RoleId, action.Damage));
                lastPresented = action;
            }
        }
        // The next round's selection skips the dead member; it cannot become the selecting player.
        Assert.Equal(ClassicBattlePhase.Selecting, session.Current.Combat.Phase);
        Assert.Equal(firstLiving, session.Current.Combat.SelectingPlayerIndex);
        Assert.Throws<ArgumentOutOfRangeException>(() => session.SelectAttack(dyingIndex, 0));
        session.SelectAttack(firstLiving, 0);
        session.SelectAttack(secondLiving, 0);
        // The enemy's second strike is evaded; the survivors finish the 86hp remainder and the
        // dead member keeps 0 HP through every later action until the Won half recovery.
        Assert.True(session.ResolveNextAction());
        Assert.True(session.Current.Combat.LastAction!.Evaded);
        Assert.Equal(0, session.Current.Combat.Players[dyingIndex].Hp);
        Assert.True(session.ResolveNextAction());
        Assert.True(session.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Won, session.Completion!.Outcome);
        Assert.True(session.OwnsCompletion(session.Completion));
        var settled = session.Current.Roles;
        Assert.Equal(75, settled[dyingRole].Hp); // 0 + (150-0)/2: recovery, not a per-action revive
        Assert.Equal(35, settled[dyingRole].Mp);
        Assert.Equal(0, settled[dyingRole].HiddenExperience["attack"].Count);
        Assert.Equal(0, settled[dyingRole].HiddenExperience["health"].Count);
        foreach (int living in new[] { firstLiving, secondLiving })
        {
            Assert.Equal(85, settled[roleIds[living]].Hp);
            Assert.Equal(35, settled[roleIds[living]].Mp);
            Assert.Equal(2, settled[roleIds[living]].HiddenExperience["attack"].Count);
            Assert.Equal(4, settled[roleIds[living]].HiddenExperience["health"].Count);
        }
        Assert.All(settled.Values, role => Assert.All(role.Statuses, value => Assert.Equal(0, value)));
        random.AssertExhausted();
    }

    [Fact]
    public void Dead_member_skips_growth_but_gets_half_recovery_and_survivor_gains_full_experience()
    {
        // Two KO'd enemies grant 2x50 exp and 2x30 cash; only the surviving member grows (the full
        // total, not a share), while the dead one is still covered by the party-wide half recovery.
        var random = new ScriptedRandom([
            F(.9f, 1.1f, 1), F(.9f, 1.1f, 1), F(.9f, 1.1f, 1), F(.9f, 1.1f, 1),
            I(0, 1, 0), I(0, 16, 0), I(0, 2, 0), I(0, 1, 0), I(1, 10, 1),
            I(0, 1, 0), I(0, 1, 1), I(0, 16, 0), I(0, 2, 0), I(0, 1, 0), I(1, 10, 1),
            I(1, 2, 1), I(0, 5, 1), F(1, 1.125f, 1), I(2, 3, 2),
            F(.9f, 1.1f, 1), F(.9f, 1.1f, 1),
            I(0, 1, 0), I(0, 1, 1), I(0, 16, 0), I(0, 2, 0), I(0, 1, 0), I(1, 10, 1),
            I(1, 2, 1), I(0, 5, 1), F(1, 1.125f, 1), I(2, 3, 2),
            I(0, 7, 7), I(0, 5, 5), I(0, 1, 1), I(0, 1, 0), I(0, 1, 1), I(0, 1, 0), I(1, 2, 2)]);
        var dead = Role(4) with { Hp = 20, Mp = 10 };
        var survivor = Role(2) with { Hp = 150 };
        var session = new ClassicBattleLifecycleSession([dead, survivor],
            [new(4, 20, 150, 40, 20, 100), new(2, 150, 150, 40, 20, 90)],
            [new(7, 0, 43, 0, 0, 100, 1) { Experience = 50, Cash = 30 }, new(7, 0, 43, 0, 0, 90, 1) { Experience = 50, Cash = 30 }],
            new Dictionary<int, ClassicBattleGrowthData> { [4] = Growth() with { LevelUpMagics = [new(2, 11)] }, [2] = Growth() with { LevelUpMagics = [new(3, 11)] } },
            random);
        session.SelectAttack(0, 0);
        session.SelectAttack(1, 0);
        session.ResolveNextAction();
        session.ResolveNextAction();
        session.ResolveNextAction();
        session.ResolveNextAction();
        session.SelectAttack(1, 1);
        session.ResolveNextAction();
        session.ResolveNextAction();
        session.ResolveNextAction();
        Assert.Equal(ClassicBattlePhase.Won, session.Completion!.Outcome);
        var roles = session.Current.Roles;
        Assert.Equal(75, roles[4].Hp); // 0 + (150-0)/2: recovery includes the dead member
        Assert.Equal(30, roles[4].Mp); // 10 + (50-10)/2
        Assert.Equal(2, roles[4].Level);
        Assert.Equal(new BattleExperienceSnapshot(5, 2, 17), roles[4].PrimaryExperience);
        Assert.Equal(new[] { 9 }, roles[4].Magics.Take(1).ToArray()); // dead members learn nothing
        Assert.Equal(3, roles[2].Level);
        Assert.Equal(169, roles[2].MaxHp); // 150 +10+7, hidden health (100*4/6)*2+7 crosses once
        Assert.Equal(169, roles[2].Hp);
        Assert.Equal(63, roles[2].MaxMp);
        Assert.Equal(63, roles[2].Mp);
        Assert.Equal(new BattleExperienceSnapshot(5, 3, 17), roles[2].PrimaryExperience);
        Assert.Equal(new BattleExperienceSnapshot(39, 4, 4), roles[2].HiddenExperience["health"]);
        Assert.Equal(new BattleExperienceSnapshot(73, 3, 2), roles[2].HiddenExperience["attack"]);
        Assert.Equal(new[] { 9, 11 }, roles[2].Magics.Take(2).ToArray());
        random.AssertExhausted();
    }

    [Fact]
    public void Lost_after_a_partial_kill_accumulates_no_grant_and_keeps_every_growth_record()
    {
        // The first enemy is KO'd (its rewards exist in the battle) before the party loses; a
        // non-Won settlement grants nothing and changes no experience record.
        var random = new ScriptedRandom([
            F(.9f, 1.1f, 1), F(.9f, 1.1f, 1), F(.9f, 1.1f, 1),
            I(0, 0, 0), I(0, 16, 0), I(0, 2, 0), I(0, 1, 0), I(1, 10, 1),
            I(1, 2, 1), I(0, 5, 1), F(1, 1.125f, 1), I(2, 3, 2),
            I(0, 0, 0), I(0, 16, 0), I(0, 2, 0), I(0, 1, 0), I(1, 10, 1),
            F(.9f, 1.1f, 1), F(.9f, 1.1f, 1),
            I(1, 2, 1), I(0, 5, 1), F(1, 1.125f, 1), I(2, 3, 2),
            I(0, 0, 0), I(0, 16, 0), I(0, 2, 0), I(0, 1, 0), I(1, 10, 1)]);
        var session = Start(Role() with { Hp = 44 }, random,
            enemy: null, enemies:
            [new(7, 0, 43, 0, 0, 200, 1) { Experience = 50, Cash = 30 }, new(7, 0, 100, 0, 0, 0, 1) { Experience = 70, Cash = 40 }]);
        session.SelectAttack(0, 0);
        session.ResolveNextAction();
        session.ResolveNextAction();
        session.ResolveNextAction();
        session.SelectAttack(0, 1);
        session.ResolveNextAction();
        session.ResolveNextAction();
        Assert.Equal(ClassicBattlePhase.Lost, session.Completion!.Outcome);
        BattleRoleSnapshot settled = session.Current.Role;
        Assert.Equal(0, settled.Hp);
        Assert.Equal(20, settled.Mp);
        Assert.Equal(2, settled.Level);
        Assert.Equal(150, settled.MaxHp);
        Assert.Equal(new BattleExperienceSnapshot(5, 2, 17), settled.PrimaryExperience);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 2), settled.HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 4), settled.HiddenExperience["health"]);
        Assert.All(settled.Statuses, value => Assert.Equal(0, value));
        random.AssertExhausted();
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("multi")]
    [InlineData("max")]
    [InlineData("hidden-max")]
    public void Threshold_crossings_follow_the_reference_remainder_and_level_rules(string kind)
    {
        BattleRoleSnapshot role;
        ClassicBattleEnemy enemy;
        Draw[] growthDraws;
        BattleRoleSnapshot expected;
        switch (kind)
        {
            case "exact": // 95+5 hits 100 exactly: one level, zero remainder, 15+exp stays below.
                role = Role() with { PrimaryExperience = new(95, 2, 17) };
                enemy = new(7, 0, 43, 0, 0, 0, 1) { Experience = 5 };
                growthDraws = [I(0, 7, 7), I(0, 5, 5), I(0, 1, 1), I(0, 1, 0), I(0, 1, 1), I(0, 1, 0)];
                expected = Role() with { Level = 3, Hp = 167, MaxHp = 167, Mp = 63, MaxMp = 63,
                    PrimaryExperience = new(0, 3, 17) };
                break;
            case "multi": // 5+295 crosses three consecutive thresholds; hidden health/attack cross too.
                role = Role();
                enemy = new(7, 0, 43, 0, 0, 0, 1) { Experience = 295 };
                growthDraws = [I(0, 7, 7), I(0, 5, 5), I(0, 1, 1), I(0, 1, 1), I(0, 1, 1), I(0, 1, 1),
                    I(0, 7, 7), I(0, 5, 5), I(0, 1, 1), I(0, 1, 1), I(0, 1, 1), I(0, 1, 1),
                    I(0, 7, 7), I(0, 5, 5), I(0, 1, 1), I(0, 1, 1), I(0, 1, 1), I(0, 1, 1),
                    I(1, 2, 2), I(1, 2, 2), I(1, 2, 2), I(1, 2, 2), I(1, 2, 2)];
                expected = Role() with { Level = 5, Hp = 207, MaxHp = 207, Mp = 89, MaxMp = 89,
                    PrimaryExperience = new(0, 5, 17) };
                break;
            case "max": // level 99 wastes the crossing without a level-up, stat draw or restore.
                role = Role() with { Level = 99, PrimaryExperience = new(50, 99, 17) };
                enemy = new(7, 0, 43, 0, 0, 0, 1) { Experience = 50 };
                growthDraws = [];
                expected = Role() with { Level = 99, Hp = 125, Mp = 35, PrimaryExperience = new(0, 99, 17) };
                break;
            default: // hidden track already at level 99 still grows the stat and keeps its level.
                role = Role();
                enemy = new(7, 0, 43, 0, 0, 0, 1) { Experience = 10 };
                growthDraws = [I(1, 2, 2)];
                expected = Role() with { Hp = 126, MaxHp = 152, Mp = 35, PrimaryExperience = new(15, 2, 17) };
                break;
        }
        if (kind == "hidden-max")
        {
            var hidden = role.HiddenExperience.ToDictionary(x => x.Key, x => x.Value);
            hidden["health"] = new(95, 99, 2);
            role = role with { HiddenExperience = hidden };
        }
        var random = new ScriptedRandom([.. WinningDraws(), .. growthDraws]);
        var session = Start(role, random, enemy: enemy);
        session.SelectAttack(7);
        Assert.True(session.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Won, session.Completion!.Outcome);
        BattleRoleSnapshot settled = session.Current.Role;
        Assert.Equal(expected.Level, settled.Level);
        Assert.Equal(expected.MaxHp, settled.MaxHp);
        Assert.Equal(expected.Hp, settled.Hp);
        Assert.Equal(expected.MaxMp, settled.MaxMp);
        Assert.Equal(expected.Mp, settled.Mp);
        Assert.Equal(expected.PrimaryExperience, settled.PrimaryExperience);
        var report = Assert.Single(session.VictorySettlement!.Growth);
        if (kind == "multi")
        {
            Assert.Equal(201, report.AfterLevelUp!.MaxHp);
            Assert.Equal(new[] { new BattleHiddenGain("health", 6), new BattleHiddenGain("attack", 4) }, report.HiddenGains);
        }
        else if (kind == "hidden-max")
        {
            Assert.Null(report.BeforeLevelUp);
            Assert.Null(report.AfterLevelUp);
            Assert.Equal(new BattleHiddenGain("health", 2), Assert.Single(report.HiddenGains));
        }
        else Assert.Empty(report.HiddenGains);
        random.AssertExhausted();
    }

    [Fact]
    public void Magic_scan_dedupes_rows_skips_zero_and_future_levels_and_fills_the_first_free_slot()
    {
        var role = Role() with { Magics = new[] { 9, 0, 11 }.Concat(new int[29]).ToArray() };
        var random = WinningRandom();
        var session = Start(role, random, Growth() with { LevelUpMagics = [new(2, 10), new(2, 10), new(0, 7), new(4, 12)] });
        session.SelectAttack(7);
        Assert.True(session.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Won, session.Completion!.Outcome);
        // The duplicate row learns once at the first free slot; magicId 0 and future-level rows never learn.
        Assert.Equal(new[] { 9, 10, 11 }, session.Current.Role.Magics.Take(3).ToArray());
        random.AssertExhausted();
    }

    [Fact]
    public void Battle_end_script_enemy_still_rejects_at_construction_without_the_capable_executor()
    {
        // The gate moved from raw combat to the lifecycle: only the capable trigger executor
        // (which preflighted the closure) may construct a session that will run the scripts.
        var role = Role();
        Assert.Throws<InvalidDataException>(() => Start(role, WinningRandom(),
            enemies: [new(7, 0, 43, 0, 0, 0, 1) { BattleEndScript = 20 }]));
    }

    [Fact]
    public void Won_battle_end_scripts_pause_between_growth_and_recovery_in_slot_order()
    {
        // battle.c 1334-1337/1332-1349: both enemy slots declare scripts; the settlement publishes
        // growth first, then pauses per slot with no recovery yet, and the last acknowledgement
        // applies the half recovery and cleanup before the completion receipt. The weak enemies'
        // one-point strikes keep the pre/post-recovery HP visibly different.
        var role = Role() with { Hp = 101, MaxHp = 150, Mp = 21, MaxMp = 50 };
        Draw[] Strike() => [I(0, 0, 0), I(0, 16, 5), I(0, 2, 0), I(0, 1, 0), I(1, 10, 1)];
        Draw[] Hit() => [I(1, 2, 2), I(0, 5, 5), F(1, 1.125f, 1), I(2, 3, 2)];
        var random = new ScriptedRandom([
            F(.9f, 1.1f, 1), F(.9f, 1.1f, 1), F(.9f, 1.1f, 1),
            .. Strike(), .. Strike(), .. Hit(),
            F(.9f, 1.1f, 1), F(.9f, 1.1f, 1), .. Strike(), .. Hit()]);
        var session = new ClassicBattleLifecycleSession([role],
            [new(1, role.Hp, role.MaxHp, 40, 20, 100)],
            [new(7, 0, 43, -36, 0, 500, 1) { BattleEndScript = 20 }, new(7, 0, 43, -36, 0, 500, 1) { BattleEndScript = 21 }],
            new Dictionary<int, ClassicBattleGrowthData> { [role.RoleId] = Growth() }, random, runEnemyBattleEndScripts: true);
        session.SelectAttack(0, 0);
        while (session.Completion is null && session.PendingBattleEndScript is null)
            if (!session.ResolveNextAction()) break;
        if (session.PendingBattleEndScript is null && session.Completion is null) session.SelectAttack(0, 1);
        while (session.Completion is null && session.PendingBattleEndScript is null)
            if (!session.ResolveNextAction()) break;
        Assert.Equal(ClassicBattlePhase.Won, session.Current.Combat.Phase);
        Assert.Null(session.Completion);
        Assert.Equal(new ClassicBattleEndScript(0, 7, 20), session.PendingBattleEndScript);
        var settlement = session.VictorySettlement!;
        Assert.Equal(0, settlement.ExperienceGranted);
        Assert.Equal(0, settlement.CashGranted);
        var report = Assert.Single(settlement.Growth);
        Assert.Equal(new ClassicBattleRoleGrowth(1, 2, 2, Array.Empty<int>()).LevelBefore, report.LevelBefore);
        Assert.Equal(2, report.LevelAfter);
        Assert.Empty(report.LearnedMagics);
        int hpBeforeScripts = session.Current.Role.Hp; // growth settled, recovery not applied yet
        Assert.Equal(98, hpBeforeScripts);
        session.AcknowledgeBattleEndScript();
        Assert.Equal(new ClassicBattleEndScript(1, 7, 21), session.PendingBattleEndScript);
        Assert.Null(session.Completion);
        Assert.Equal(hpBeforeScripts, session.Current.Role.Hp);
        session.AcknowledgeBattleEndScript();
        Assert.Null(session.PendingBattleEndScript);
        Assert.Equal(ClassicBattlePhase.Won, session.Completion!.Outcome);
        Assert.Equal(hpBeforeScripts + (150 - hpBeforeScripts) / 2, session.Current.Role.Hp);
        Assert.Throws<InvalidOperationException>(session.AcknowledgeBattleEndScript);
        random.AssertExhausted();
    }

    [Fact]
    public void Defend_count_lands_in_the_hidden_defense_track_through_the_lifecycle()
    {
        // fight.c 4113-4115: the performed defend adds the hidden defense experience count; the
        // lifecycle syncs it into the role's defense track exactly like attack/health/flee,
        // and the round end clears the runtime flag with the next selection.
        var random = new ScriptedRandom([F(.9f, 1.1f, 1), F(.9f, 1.1f, 1), I(0, 0, 0), I(0, 16, 10)]);
        var session = Start(Role(), random);
        session.SelectDefend(0);
        Assert.Equal(ClassicBattlePhase.Resolving, session.Current.Combat.Phase);
        session.ResolveNextAction();
        Assert.Equal(2, session.Current.Role.HiddenExperience["defense"].Count);
        Assert.Equal(0, session.Current.Role.HiddenExperience["attack"].Count);
        Assert.True(session.Current.Combat.Players[0].IsDefending);
        session.ResolveNextAction(); // the evaded enemy strike ends the round
        Assert.Equal(ClassicBattlePhase.Selecting, session.Current.Combat.Phase);
        Assert.Equal(2, session.Current.Role.HiddenExperience["defense"].Count);
        Assert.False(session.Current.Combat.Players[0].IsDefending);
        random.AssertExhausted();
    }

    [Fact]
    public void Escaped_battle_settles_with_cleanup_only_no_rewards_growth_or_recovery()
    {
        // battle.c 1804-1830: kBattleResultFleed skips PAL_BattleWon entirely (no cash, growth,
        // half recovery or enemy post-victory scripts) but still runs the common cleanup and
        // releases the combat owner with a terminal completion receipt.
        var role = Role();
        var random = new ScriptedRandom([F(.9f, 1.1f, 1), F(.9f, 1.1f, 1), I(0, 24, 24)]);
        var session = new ClassicBattleLifecycleSession(role,
            new(1, role.Hp, role.MaxHp, 40, 20, 100) { FleeRate = 25 },
            new(7, 0, 43, 0, 0, 0, 1) { Experience = 120, Cash = 250 }, Growth(), random);
        session.SelectFlee(0);
        Assert.True(session.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Escaped, session.Completion!.Outcome);
        Assert.True(session.OwnsCompletion(session.Completion));
        Assert.Null(session.VictorySettlement);
        Assert.Null(session.PendingBattleEndScript);
        Assert.False(session.Current.IsInBattle);
        // No victory half-recovery or reward grant: the settled role keeps its battle HP/MP and
        // level, and a successful escape adds no hidden flee count (fight.c 4171 is failure-only).
        Assert.Equal(100, session.Current.Role.Hp);
        Assert.Equal(20, session.Current.Role.Mp);
        Assert.Equal(2, session.Current.Role.Level);
        Assert.Equal(0, session.Current.Role.HiddenExperience["flee"].Count);
        Assert.Equal(0, session.Current.Role.HiddenExperience["attack"].Count);
        Assert.All(session.Current.Role.Statuses, value => Assert.Equal(0, value));
        Assert.Throws<InvalidOperationException>(() => session.SelectFlee(0));
        random.AssertExhausted();
    }

    private static BattleRoleSnapshot Role(int roleId = 1) => new(roleId, 2, 100, 150, 20, 50, new(5, 2, 17),
        new Dictionary<string, BattleExperienceSnapshot> {
            ["health"] = new(7, 3, 55), ["magic"] = new(7, 3, 55), ["attack"] = new(7, 3, 55),
            ["magicPower"] = new(7, 3, 55), ["defense"] = new(7, 3, 55), ["dexterity"] = new(7, 3, 55), ["flee"] = new(7, 3, 55)
        }, new int[6], new[] { 9 }.Concat(new int[31]).ToArray(), new int[9], 0);
    private static ClassicBattleGrowthData Growth() => new(Enumerable.Repeat(100, 100).ToArray(), new BattleLevelUpMagic[] { new(2, 9), new(3, 10) });
    private static ClassicBattleLifecycleSession Start(BattleRoleSnapshot role, IBattleRandom random,
        ClassicBattleGrowthData? growth = null, int dexterity = 100, ClassicBattleEnemy? enemy = null,
        IReadOnlyList<ClassicBattleEnemy>? enemies = null) => enemies is null
        ? new ClassicBattleLifecycleSession(role, new(1, role.Hp, role.MaxHp, 40, 20, dexterity),
            enemy ?? new(7, 0, 43, 0, 0, 0, 1), growth ?? Growth(), random)
        : new ClassicBattleLifecycleSession([role], [new(1, role.Hp, role.MaxHp, 40, 20, dexterity)],
            enemies, new Dictionary<int, ClassicBattleGrowthData> { [role.RoleId] = growth ?? Growth() }, random);
    private static ScriptedRandom WinningRandom() => new(WinningDraws());
    private static Draw[] WinningDraws() => [F(.9f, 1.1f, 1), F(.9f, 1.1f, 1), I(1, 2, 1), I(0, 5, 1), F(1, 1.125f, 1), I(2, 3, 2)];
    // One surviving player strike: +1 damage, no critical, scale 1, health count +2 (43 total).
    private static Draw[] PlayerStrike() => [I(1, 2, 1), I(0, 5, 1), F(1, 1.125f, 1), I(2, 3, 2)];
    private sealed record Draw(bool Floating, float From, float To, float Value);
    private static Draw F(float from, float to, float value) => new(true, from, to, value);
    private static Draw I(int from, int to, int value) => new(false, from, to, value);
    private sealed class ScriptedRandom(IEnumerable<Draw> draws) : IBattleRandom
    {
        private readonly Queue<Draw> remaining = new(draws);
        public int NextInclusive(int from, int to) => (int)Take(false, from, to);
        public float NextInclusive(float from, float to) => Take(true, from, to);
        private float Take(bool floating, float from, float to)
        {
            Assert.NotEmpty(remaining);
            Draw next = remaining.Dequeue();
            Assert.Equal((next.Floating, next.From, next.To), (floating, from, to));
            Assert.InRange(next.Value, from, to);
            return next.Value;
        }
        public void AssertExhausted() => Assert.Empty(remaining);
    }
}
