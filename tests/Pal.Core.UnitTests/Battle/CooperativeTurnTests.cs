using Pal.Core.Battle;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests.Battle;

public sealed class CooperativeTurnTests
{
    private sealed class FixedRandom : IBattleRandom
    {
        public int Draws { get; private set; }
        public int NextInclusive(int from, int to) { Draws++; return Math.Clamp(1, from, to); }
        public float NextInclusive(float from, float to) { Draws++; return from; }
    }

    private static ClassicBattlePlayer Member(int role, int dexterity = 5) =>
        new(role, 100, 200, 80, 10, dexterity) { MagicPower = 40, CooperativeMagic = 50 };

    private static ClassicBattleEnemy Enemy(int dexterity = 2) =>
        new(1, 0, 5000, 10, 10, dexterity, 1) { MagicId = 0xFFFF, MagicRate = 10 };

    private static void BindSpell(ClassicBattleSession battle, int flags = 10, BattleMagicType type = BattleMagicType.Normal, int cost = 10)
    {
        var rows = Enumerable.Range(0, 51).Select(i => new ObjectUnionRecord(i, ObjectUnionKind.Undetermined)).ToArray();
        rows[20] = new(20, ObjectUnionKind.Item, Item: new ItemObjectInfo(0, 0, 8, 0, 0, 0, 9));
        rows[50] = new(50, ObjectUnionKind.Magic, Magic: new MagicObjectInfo(7, 0, 0, 0, flags));
        battle.BindMagicContext(new RuntimeObjectUnionTable(rows), new BattleMagicTable([
            new BattleMagicRecord(7, 100, costMp: cost, type: (int)type)]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Silence_after_commit_excludes_the_role_but_two_healthy_members_still_cast_once(bool silenceCaster)
    {
        ClassicBattleSession battle = null!;
        battle = ClassicBattleSession.CreateWithCombatScripts(new ClassicBattleDefinition(
            [Member(silenceCaster ? 2 : 0), Member(1), Member(silenceCaster ? 0 : 2, 10)],
            [Enemy(182) with { ReadyScript = 7 }]), new FixedRandom(), runEnemyScript: (entry, caller) =>
        {
            Assert.Equal((7, 0), (entry, caller));
            Assert.True(battle.TrySetPlayerStatusByRole(caller, (int)BattleStatus.Silence, 2));
            return 0;
        });
        BindSpell(battle);
        battle.SelectAttack(0, 0);
        battle.SelectAttack(1, 0);
        battle.SelectPlayerCommand(new(BattleCommandKind.CooperativeMagic, 2, 0));
        Assert.Equal([180, 90, 4, 4], battle.Current.ActionQueue.Select(q => q.Dexterity));
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(2, battle.GetPlayerStatus(silenceCaster ? 2 : 0, BattleStatus.Silence));
        Assert.True(battle.ResolveNextAction());
        var cast = Assert.IsType<BattleCooperativeMagicResult>(battle.Current.LastCooperativeMagic);
        Assert.Equal((2, 50), (cast.CasterPartyIndex, cast.MagicObjectId));
        Assert.Equal(silenceCaster ? new[] { 0, 1 } : new[] { 1, 2 }, cast.ContributorPartyIndices);
        Assert.Equal(silenceCaster ? new[] { 90, 90, 100 } : new[] { 100, 90, 90 }, battle.Current.Players.Select(p => p.Hp));
        Assert.Equal(116, cast.DamageByEnemySlot[0]);
        var action = battle.Current.LastAction;
        Assert.True(battle.ResolveNextAction());
        Assert.True(battle.ResolveNextAction());
        Assert.Same(action, battle.Current.LastAction);
        Assert.Equal(4884, battle.Current.EnemyHp);
        Assert.Equal(ClassicBattlePhase.Selecting, battle.Current.Phase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_killed_caster_only_keeps_the_committed_cast_if_a_faster_item_grants_puppet(bool puppet)
    {
        var battle = new ClassicBattleSession(new ClassicBattleDefinition(
            [Member(0, 70), Member(1, 10), Member(2)],
            [Enemy(382) with { MagicId = 0, MagicRate = 0, Attack = 120 }]), new FixedRandom());
        BindSpell(battle);
        var inventory = new InventoryLiveState([new(20, 1, 0)]);
        battle.BindCommandContext(inventory, (address, role) =>
        {
            Assert.Equal((8, 1), (address, role));
            if (puppet) Assert.True(battle.TrySetPlayerStatusByRole(role, (int)BattleStatus.Puppet, 2));
            return (address, true);
        });
        battle.SelectPlayerCommand(new(BattleCommandKind.UseItem, 0, 1, 20));
        battle.SelectPlayerCommand(new(BattleCommandKind.CooperativeMagic, 1, 0));
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(0, battle.Current.Players[1].Hp);
        Assert.Equal(ClassicBattleSide.Enemy, battle.Current.LastAction!.Attacker);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(20, battle.Current.LastAction!.ItemObjectId);
        Assert.Equal(0, inventory.GetAmount(20));
        Assert.Equal(puppet ? 2 : 0, battle.GetPlayerStatus(1, BattleStatus.Puppet));
        Assert.True(battle.ResolveNextAction());
        if (puppet)
        {
            Assert.Equal([0, 2], Assert.IsType<BattleCooperativeMagicResult>(battle.Current.LastCooperativeMagic).ContributorPartyIndices);
            Assert.Equal(1, battle.Current.LastAction!.ActorIndex);
            Assert.Equal(50, battle.Current.LastAction.MagicObjectId);
        }
        else Assert.Null(battle.Current.LastCooperativeMagic);
        Assert.Equal(puppet ? 4884 : 5000, battle.Current.EnemyHp);
        Assert.Equal(puppet ? new[] { 90, 0, 90 } : new[] { 100, 0, 100 }, battle.Current.Players.Select(p => p.Hp));
    }

    [Theory]
    [InlineData(18, BattleMagicType.AttackAll, BattleCommandTarget.AllAllies, -1)]
    [InlineData(10, BattleMagicType.AttackAll, BattleCommandTarget.Enemy, 1)]
    [InlineData(10, BattleMagicType.ApplyToPlayer, BattleCommandTarget.Enemy, 1)]
    [InlineData(2, BattleMagicType.Normal, BattleCommandTarget.Ally, 1)]
    public void Cooperative_catalog_uses_object_flags_before_the_spell_type(int flags, BattleMagicType type, BattleCommandTarget side, int slot)
    {
        ClassicBattleEnemy[] enemies = side == BattleCommandTarget.Enemy ? [Enemy(), Enemy() with { Id = 2 }] : [Enemy()];
        var battle = new ClassicBattleSession(new ClassicBattleDefinition([Member(0, 10), Member(1)], enemies), new FixedRandom());
        BindSpell(battle, flags, type);
        var options = battle.QueryCommands(0).Options.Where(o => o.Command.Kind == BattleCommandKind.CooperativeMagic).ToArray();
        Assert.All(options, option => Assert.Equal(side, option.Target));
        Assert.Equal(slot < 0 ? new[] { -1 } : new[] { 0, 1 }, options.Select(o => o.Command.TargetSlot));
        battle.SelectPlayerCommand(new(BattleCommandKind.CooperativeMagic, 0, slot));
        Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);
        Assert.Equal(90, battle.Current.ActionQueue[0].Dexterity);
    }

    [Theory]
    [InlineData(26, BattleMagicType.Normal, -1, 0, 4884, 5000)]
    [InlineData(10, BattleMagicType.Normal, 1, 1, 5000, 4884)]
    [InlineData(10, BattleMagicType.ApplyToPlayer, 1, 1, 5000, 4884)]
    [InlineData(10, BattleMagicType.AttackAll, 1, -1, 4884, 4884)]
    [InlineData(18, BattleMagicType.AttackAll, -1, -1, 4884, 4884)]
    public void Cooperative_hit_uses_spell_type_on_enemies_even_for_friendly_flags(
        int flags, BattleMagicType type, int selected, int resolved, int firstHp, int secondHp)
    {
        var battle = new ClassicBattleSession(new ClassicBattleDefinition(
            [Member(0, 10), Member(1)], [Enemy(), Enemy() with { Id = 2 }]), new FixedRandom());
        BindSpell(battle, flags, type);
        battle.SelectPlayerCommand(new(BattleCommandKind.CooperativeMagic, 0, selected));
        Assert.True(battle.ResolveNextAction());
        var cast = Assert.IsType<BattleCooperativeMagicResult>(battle.Current.LastCooperativeMagic);
        Assert.Equal(resolved, cast.TargetSlot);
        Assert.Equal([firstHp, secondHp], battle.Current.Enemies.Select(e => e.Hp));
        Assert.Equal(resolved < 0 ? new[] { 0, 1 } : new[] { resolved }, battle.Current.LastActionTargets.Select(a => a.TargetIndex));
        Assert.All(battle.Current.LastActionTargets, a => Assert.False(a.TargetsAlly));
        Assert.All(battle.Current.Players, p => Assert.Equal(90, p.Hp));
    }

    [Theory]
    [InlineData(1, 1, 2)]
    [InlineData(2, 2, 0)]
    [InlineData(1, 2, 1)]
    [InlineData(-1, 1, 0)]
    public void Fallback_searches_from_the_selected_enemy_after_a_faster_kill(int selected, int killed, int hit)
    {
        var random = new FixedRandom();
        ClassicBattleEnemy[] enemies = [Enemy(182) with { ReadyScript = 9 }, Enemy() with { Id = 2 }, Enemy() with { Id = 3 }];
        enemies[killed] = enemies[killed] with { Hp = 1 };
        ClassicBattleSession battle = null!;
        battle = ClassicBattleSession.CreateWithCombatScripts(new ClassicBattleDefinition([Member(1, 400), Member(0, 10)], enemies),
            random, runEnemyScript: (_, caller) =>
            {
                Assert.True(battle.TrySetPlayerStatusByRole(caller, (int)BattleStatus.Silence, 2));
                return 0;
            });
        BindSpell(battle, flags: selected < 0 ? 26 : 10);
        battle.SelectAttack(0, killed);
        battle.SelectPlayerCommand(new(BattleCommandKind.CooperativeMagic, 1, selected));
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(0, battle.Current.Enemies[killed].Hp);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(2, battle.GetPlayerStatus(1, BattleStatus.Silence));
        int before = random.Draws;
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(hit, battle.Current.LastAction!.TargetIndex);
        Assert.Equal(4893, battle.Current.Enemies[hit].Hp);
        Assert.Equal(5000, battle.Current.Enemies[3 - killed - hit].Hp);
        Assert.Null(battle.Current.LastCooperativeMagic);
        Assert.All(battle.Current.Players, p => Assert.Equal(100, p.Hp));
        Assert.Equal(5, random.Draws - before); // damage, critical, role 0, scale, health count
    }

    [Theory]
    [InlineData(1, 100, false, false)]
    [InlineData(2, 100, false, true)]
    [InlineData(3, 39, false, false)]
    [InlineData(3, 40, false, true)]
    [InlineData(3, 100, true, false)]
    public void Selection_requires_a_healthy_initiator_and_at_least_one_partner(int size, int hp, bool silence, bool allowed)
    {
        var battle = new ClassicBattleSession(new ClassicBattleDefinition(
            new[] { Member(0) with { Hp = hp }, Member(1), Member(2) }.Take(size).ToArray(), [Enemy()]), new FixedRandom());
        if (silence) Assert.True(battle.TrySetPlayerStatus(0, (int)BattleStatus.Silence, 2));
        var command = new BattleCommand(BattleCommandKind.CooperativeMagic, 0, 0);
        Assert.Equal(allowed, battle.QueryCommands(0).Options.Any(o => o.Command == command));
        if (allowed) battle.SelectPlayerCommand(command);
        else Assert.Throws<InvalidOperationException>(() => battle.SelectPlayerCommand(command));
        Assert.Equal(allowed ? ClassicBattlePhase.Resolving : ClassicBattlePhase.Selecting, battle.Current.Phase);
    }

    [Theory]
    [InlineData(BattleStatus.Sleep, true)]
    [InlineData(BattleStatus.Sleep, false)]
    [InlineData(BattleStatus.Silence, true)]
    [InlineData(BattleStatus.Silence, false)]
    public void Two_members_losing_one_contributor_pass_or_fall_back_without_a_free_partner_attack(BattleStatus status, bool caster)
    {
        ClassicBattleSession battle = null!;
        battle = ClassicBattleSession.CreateWithCombatScripts(new ClassicBattleDefinition(
            [Member(caster ? 0 : 1, 10), Member(caster ? 1 : 0)], [Enemy(182) with { ReadyScript = 4 }]), new FixedRandom(),
            runEnemyScript: (_, caller) =>
            {
                Assert.True(battle.TrySetPlayerStatusByRole(caller, (int)status, 2));
                return 0;
            });
        BindSpell(battle);
        battle.SelectPlayerCommand(new(BattleCommandKind.CooperativeMagic, 0, 0));
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(2, battle.GetPlayerStatus(caster ? 0 : 1, status));
        Assert.True(battle.ResolveNextAction());
        Assert.Null(battle.Current.LastCooperativeMagic);
        if (caster && status == BattleStatus.Sleep) Assert.Null(battle.Current.LastAction);
        else Assert.True(battle.Current.LastAction is { ActorIndex: 0, MagicObjectId: null, Attacker: ClassicBattleSide.Player });
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(caster && status == BattleStatus.Sleep ? 5000 : 4893, battle.Current.EnemyHp);
        Assert.All(battle.Current.Players, p => Assert.Equal(100, p.Hp));
    }

    [Theory]
    [InlineData(30, 40, true)]
    [InlineData(31, 39, true)]
    [InlineData(30, 40, false)]
    [InlineData(31, 39, false)]
    [InlineData(120, 0, false)]
    public void The_enemy_strike_sets_the_contribution_boundary_before_payment(int attack, int remaining, bool casterHit)
    {
        var battle = new ClassicBattleSession(new ClassicBattleDefinition(
            [Member(0), Member(1, 10), Member(2, 10)],
            [Enemy(182) with { MagicId = 0, MagicRate = 0, Attack = attack }]), new FixedRandom());
        BindSpell(battle);
        battle.SelectAttack(0, 0);
        if (!casterHit) battle.SelectAttack(1, 0);
        battle.SelectPlayerCommand(new(BattleCommandKind.CooperativeMagic, casterHit ? 1 : 2, 0));
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(1, battle.Current.LastAction!.TargetIndex);
        Assert.Equal(remaining, battle.Current.Players[1].Hp);
        Assert.Null(battle.Current.PendingRoleHook);
        Assert.True(battle.ResolveNextAction());
        var cast = Assert.IsType<BattleCooperativeMagicResult>(battle.Current.LastCooperativeMagic);
        Assert.Equal(remaining == 40 ? new[] { 0, 1, 2 } : new[] { 0, 2 }, cast.ContributorPartyIndices);
        Assert.Equal([90, remaining == 40 ? 30 : remaining, 90], battle.Current.Players.Select(p => p.Hp));
        Assert.Equal(remaining == 40 ? 131 : 116, cast.DamageByEnemySlot[0]);
    }

    [Theory]
    [InlineData(31, 39, false)]
    [InlineData(30, 40, true)]
    public void A_two_member_caster_below_the_threshold_attacks_instead(int attack, int hp, bool casts)
    {
        var battle = new ClassicBattleSession(new ClassicBattleDefinition(
            [Member(0), Member(1, 10)], [Enemy(182) with { MagicId = 0, MagicRate = 0, Attack = attack }]), new FixedRandom());
        BindSpell(battle);
        battle.SelectAttack(0, 0);
        battle.SelectPlayerCommand(new(BattleCommandKind.CooperativeMagic, 1, 0));
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(hp, battle.Current.Players[1].Hp);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(casts, battle.Current.LastCooperativeMagic is not null);
        Assert.Equal(casts ? 30 : 39, battle.Current.Players[1].Hp);
        Assert.Equal(casts ? 90 : 100, battle.Current.Players[0].Hp);
        Assert.Equal(1, battle.Current.LastAction!.ActorIndex);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(casts ? 4884 : 4786, battle.Current.EnemyHp);
    }

    [Fact]
    public void Already_confused_members_still_take_their_forced_action_before_the_cast()
    {
        var battle = new ClassicBattleSession(new ClassicBattleDefinition(
            [Member(0, 10), Member(1), Member(2, 200) with { Attack = 10 }], [Enemy()]), new FixedRandom());
        BindSpell(battle);
        Assert.True(battle.TrySetPlayerStatus(2, (int)BattleStatus.Confused, 2));
        battle.SelectPlayerCommand(new(BattleCommandKind.CooperativeMagic, 0, 0));
        Assert.True(battle.ResolveNextAction());
        Assert.True(battle.Current.LastAction is { FriendlyFire: true, ActorIndex: 2, TargetIndex: 1 });
        Assert.Equal(98, battle.Current.Players[1].Hp);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal([0, 1], battle.Current.LastCooperativeMagic!.ContributorPartyIndices);
        Assert.Equal([90, 88, 100], battle.Current.Players.Select(p => p.Hp));
    }

    [Fact]
    public void Confirmation_closes_selection_without_giving_the_faster_uncommitted_partner_an_attack()
    {
        var battle = new ClassicBattleSession(new ClassicBattleDefinition(
            [Member(0, 10), Member(1, 200)], [Enemy()]), new FixedRandom());
        battle.SelectPlayerCommand(new(BattleCommandKind.CooperativeMagic, 0, 0));
        Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);
        Assert.Null(battle.Current.SelectingPlayerIndex);
        Assert.Empty(battle.QueryCommands(1).Options);
        Assert.True(battle.ResolveNextAction());
        Assert.Null(battle.Current.LastAction);
        Assert.Equal(5000, battle.Current.EnemyHp);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal([0, 1], battle.Current.LastCooperativeMagic!.ContributorPartyIndices);
    }
}
