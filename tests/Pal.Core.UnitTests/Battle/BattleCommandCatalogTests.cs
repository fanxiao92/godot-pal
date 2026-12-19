using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.Tests;

public sealed class BattleCommandCatalogTests
{
    [Fact]
    public void Physical_choices_are_canonical_slot_commands_and_querying_is_observational()
    {
        var (setup, data) = Input();
        var battle = BattleSession.StartHeadless(setup, data);
        string before = System.Text.Json.JsonSerializer.Serialize(new { battle.Current, battle.State, battle.Events });
        var expected = new BattleCommand[]
        {
            new(BattleCommandKind.Attack, 0, 0), new(BattleCommandKind.Attack, 0, 1),
            new(BattleCommandKind.Defend), new(BattleCommandKind.Flee)
        };
        var options = battle.QueryCommands(0).Options;
        Assert.True(expected.SequenceEqual(options.Select(o => o.Command)),
            "Catalog must enumerate the two living enemy slots, defend, and boss flee in stable order.");
        Assert.Equal(new[] { BattleCommandTarget.Enemy, BattleCommandTarget.Enemy,
            BattleCommandTarget.None, BattleCommandTarget.None }, options.Select(o => o.Target));
        Assert.Equal(options, battle.QueryCommands(0).Options);
        Assert.Empty(battle.QueryCommands(1).Options);
        Assert.Empty(battle.QueryCommands(-1).Options);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(new { battle.Current, battle.State, battle.Events }));
        foreach (var command in expected)
        {
            var fresh = BattleSession.StartHeadless(setup, data);
            Assert.Null(Record.Exception(() => fresh.Select(command)));
            Assert.Null(fresh.Current.SelectingPlayerIndex);
        }
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(19, false)]
    [InlineData(1, false)]
    [InlineData(20, true)]
    public void Learned_battle_magic_uses_current_mp_silence_and_canonical_polarity(int mp, bool silenced)
    {
        var rows = new BattleMagicRecord[] { new(10, 10, costMp: 20), new(11, 0, costMp: 2, type: 4),
            new(12, 10, type: 1), new(13, 0, type: 5), new(14, 10, costMp: 21) };
        var objects = Objects(new Dictionary<int, ObjectUnionRecord>
        {
            [40] = Magic(40, 10, 10), [41] = Magic(41, 11, 2), [42] = Magic(42, 12, 10),
            [43] = Magic(43, 13, 2), [44] = Magic(44, 14, 10), [45] = Magic(45, 10, 8)
        });
        var (setup, data) = Input([40, 41, 42, 43, 44, 45, 40, 0], rows, objects, mp,
            scripts: silenced ? StatusScript((int)BattleStatus.Silence) : null);
        var expected = new List<BattleCommand>();
        if (!silenced)
        {
            if (mp == 20) { expected.Add(new(BattleCommandKind.Magic, 0, 0, 40)); expected.Add(new(BattleCommandKind.Magic, 0, 1, 40)); }
            if (mp >= 2) expected.Add(new(BattleCommandKind.Magic, 0, 0, 41));
            expected.Add(new(BattleCommandKind.Magic, 0, -1, 42));
            expected.Add(new(BattleCommandKind.Magic, 0, -1, 43));
        }
        var battle = BattleSession.StartHeadless(setup, data);
        if (silenced)
        {
            battle.SelectDefend(0);
            for (int i = 0; i < 8 && battle.Current.Phase != ClassicBattlePhase.Selecting; i++)
            {
                battle.Advance();
                battle.AcknowledgeRoundBoundary();
            }
            Assert.Equal(ClassicBattlePhase.Selecting, battle.Current.Phase);
            Assert.True(battle.Current.Players[0].Statuses[(int)BattleStatus.Silence] > 0);
        }
        var actual = battle.QueryCommands(0).Options.Where(o => o.Command.Kind == BattleCommandKind.Magic).ToArray();
        Assert.True(expected.SequenceEqual(actual.Select(o => o.Command)),
            "Magic catalog must match learned battle flags, current MP, silence, and canonical enemy/ally/all targets.");
        foreach (var command in expected)
            Assert.Null(Record.Exception(() => BattleSession.StartHeadless(setup, data).Select(command)));
        var rejected = new BattleCommand[] { new(BattleCommandKind.Magic, 0, 0, 39), new(BattleCommandKind.Magic, 0, 0, 44),
            new(BattleCommandKind.Magic, 0, 0, 45), new(BattleCommandKind.Magic, 0, 0, 42),
            new(BattleCommandKind.Magic, 0, -1, 41), new(BattleCommandKind.Magic, 0, 2, 40) };
        foreach (var command in rejected)
        {
            string before = System.Text.Json.JsonSerializer.Serialize(new { battle.Current, battle.State, battle.Events });
            Assert.Throws<InvalidOperationException>(() => battle.Select(command));
            Assert.DoesNotContain(actual, o => o.Command == command);
            Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(new { battle.Current, battle.State, battle.Events }));
        }
        var emptyLearned = setup with { State = setup.State with { Roles = setup.State.Roles.Select(r => r with { Magics = new int[32] }).ToArray() } };
        var noMagic = BattleSession.StartHeadless(emptyLearned, data);
        Assert.DoesNotContain(noMagic.QueryCommands(0).Options, o => o.Command.Kind == BattleCommandKind.Magic);
        Assert.Throws<InvalidOperationException>(() => noMagic.SelectMagic(0, 40, 0));
    }

    [Fact]
    public void Item_use_and_throw_are_distinct_and_ignore_stale_prebattle_reservations()
    {
        var objects = Objects(new Dictionary<int, ObjectUnionRecord>
        {
            [50] = Item(50, 9), [51] = Item(51, 4), [52] = Item(52, 5),
            [53] = Item(53, 21), [54] = Item(54, 0), [55] = Item(55, 1)
        });
        InventorySlot[] stock = [new(50, 1, 1), new(51, 2, 0), new(52, 1, 65535), new(53, 1, 0), new(54, 1, 0), new(55, 0, 0)];
        var (setup, data) = Input(objects: objects, inventory: stock);
        BattleCommand[] expected = [new(BattleCommandKind.UseItem, 0, 0, 50),
            new(BattleCommandKind.ThrowItem, 0, 0, 51), new(BattleCommandKind.ThrowItem, 0, 1, 51),
            new(BattleCommandKind.UseItem, 0, 0, 52), new(BattleCommandKind.ThrowItem, 0, 0, 52), new(BattleCommandKind.ThrowItem, 0, 1, 52),
            new(BattleCommandKind.UseItem, 0, -1, 53), new(BattleCommandKind.ThrowItem, 0, -1, 53)];
        var battle = BattleSession.StartHeadless(setup, data);
        var actual = battle.QueryCommands(0).Options.Where(o => o.Command.Kind is BattleCommandKind.UseItem or BattleCommandKind.ThrowItem).ToArray();
        Assert.True(expected.SequenceEqual(actual.Select(o => o.Command)),
            "Item catalog must expose owned use and throw separately, retain in-use WORDs, and use only flag-declared all targets.");
        foreach (var command in expected)
        {
            var fresh = BattleSession.StartHeadless(setup, data);
            fresh.Select(command);
            Assert.Equal(stock, fresh.State.Inventory);
            for (int action = 0; action < 4 && fresh.Current.LastAction?.ItemObjectId != command.ObjectId; action++) Assert.True(fresh.Advance());
            Assert.Equal(command.ObjectId, fresh.Current.LastAction?.ItemObjectId);
            int previous = stock.Single(s => s.ItemId == command.ObjectId).Amount;
            int spent = command.Kind == BattleCommandKind.ThrowItem || command.ObjectId == 50 ? 1 : 0;
            Assert.Equal(previous - spent, fresh.State.Inventory!.Single(s => s.ItemId == command.ObjectId).Amount);
            Assert.Equal(20, fresh.Current.Players[0].Mp);
        }
        BattleCommand[] rejected = [new(BattleCommandKind.UseItem, 0, 0, 51), new(BattleCommandKind.ThrowItem, 0, 0, 50),
            new(BattleCommandKind.UseItem, 0, 0, 54), new(BattleCommandKind.UseItem, 0, 0, 55), new(BattleCommandKind.UseItem, 0, 0, 56),
            new(BattleCommandKind.UseItem, 0, -1, 50), new(BattleCommandKind.ThrowItem, 0, -1, 52), new(BattleCommandKind.UseItem, 0, 0, 53)];
        foreach (var command in rejected) Assert.Throws<InvalidOperationException>(() => battle.Select(command));
        Assert.Equal(stock, battle.State.Inventory);
    }

    [Theory]
    [InlineData(100, 19, 0)]
    [InlineData(19, 100, 100)]
    [InlineData(100, 0, 0)]
    public void Cooperative_magic_requires_a_healthy_caster_and_partner(int casterHp, int allyHp, int thirdHp)
    {
        var battle = new ClassicBattleSession(new ClassicBattleDefinition(
            [new(0, casterHp, 100, 50, 10, 30) { CooperativeMagic = 50 },
             new(1, 100, 100, 50, 10, 30), new(2, 100, 100, 50, 10, 30)],
            [new(7, 1, 1000, 10, 10, 1, 1)]), new OriginalBattleRandom(123));
        battle.InflictDamageToPlayer(1, 100 - allyHp);
        battle.InflictDamageToPlayer(2, 100 - thirdHp);
        Assert.DoesNotContain(battle.QueryCommands(0).Options, o => o.Command.Kind == BattleCommandKind.CooperativeMagic);
        Assert.Throws<InvalidOperationException>(() => battle.SelectCooperativeMagic(0, 0));
        Assert.Throws<InvalidOperationException>(() => battle.ExecuteCooperativeMagic(0, 0));
        Assert.Null(battle.Current.LastCooperativeMagic);
        Assert.Equal(1000, battle.Current.EnemyHp);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Equipment_grants_all_attack_and_overrides_cooperative_magic_even_when_cost_exceeds_hp_and_mp(bool all)
    {
        var (setup, data) = Input(objects: Objects(new Dictionary<int, ObjectUnionRecord>
            { [40] = Magic(40, 10, 10), [42] = Magic(42, 12, 26) }),
            magics: [new(10, 10, costMp: 150), new(12, 10, costMp: 150, type: 1)], partyCount: 2);
        var equipment = BattleEquipmentState.FromSnapshot(setup.State.Equipment);
        equipment.SetEffectRegisterField(0, 0, 4, 1);
        equipment.SetEffectRegisterField(0, 0, 65, 40);
        if (all) equipment.SetEffectRegisterField(0, 6, 65, 42);
        setup = setup with { State = setup.State with { Equipment = equipment.Capture(),
            Roles = setup.State.Roles.Select(r => r with { CooperativeMagic = 41 }).ToArray() } };
        var battle = BattleSession.StartHeadless(setup, data);
        BattleCommand[] expected = all
            ? [new(BattleCommandKind.AttackAll), new(BattleCommandKind.CooperativeMagic), new(BattleCommandKind.Defend), new(BattleCommandKind.Flee)]
            : [new(BattleCommandKind.AttackAll), new(BattleCommandKind.CooperativeMagic, 0, 0), new(BattleCommandKind.CooperativeMagic, 0, 1), new(BattleCommandKind.Defend), new(BattleCommandKind.Flee)];
        Assert.True(expected.SequenceEqual(battle.QueryCommands(0).Options.Select(o => o.Command)),
            "Equipment catalog must expose canonical attack-all and the last nonzero cooperative override, even when its HP cost exceeds HP and MP.");
        foreach (var command in expected) Assert.Null(Record.Exception(() => BattleSession.StartHeadless(setup, data).Select(command)));
        Assert.Throws<InvalidOperationException>(() => battle.SelectAttack(0, 0));
        Assert.Throws<InvalidOperationException>(() => battle.Select(new(BattleCommandKind.CooperativeMagic, 0, all ? 0 : -1)));
        battle.Select(expected[1]);
        Assert.Null(battle.Current.SelectingPlayerIndex);
        Assert.True(battle.Advance());
        Assert.Equal(all ? 42 : 40, battle.Current.LastCooperativeMagic!.MagicObjectId);
        Assert.Equal(1, battle.Current.Players[0].Hp);
        Assert.Equal(20, battle.Current.Players[0].Mp);
    }

    [Fact]
    public void Only_first_of_three_members_can_commit_last_item_and_depleted_stock_disappears_next_round()
    {
        var (setup, data) = Input(objects: Objects(new Dictionary<int, ObjectUnionRecord> { [50] = Item(50, 9) }),
            inventory: [new(50, 1, 1)], partyCount: 3);
        var battle = BattleSession.StartHeadless(setup, data);
        for (int actor = 0; actor < 3; actor++)
        {
            var command = new BattleCommand(BattleCommandKind.UseItem, actor, 0, 50);
            Assert.Throws<InvalidOperationException>(() => battle.Select(new(BattleCommandKind.Defend, (actor + 1) % 3)));
            if (actor == 0)
            {
                Assert.Contains(battle.QueryCommands(actor).Options, o => o.Command == command);
                battle.Select(command);
            }
            else
            {
                Assert.DoesNotContain(battle.QueryCommands(actor).Options, o => o.Command.Kind == BattleCommandKind.UseItem);
                Assert.Throws<InvalidOperationException>(() => battle.Select(command));
                battle.SelectDefend(actor);
            }
            Assert.Equal(1, battle.State.Inventory!.Single().Amount);
            Assert.Empty(battle.QueryCommands(actor).Options);
        }
        Assert.Empty(battle.QueryCommands(0).Options);
        for (int action = 0; action < 8 && battle.Current.Phase != ClassicBattlePhase.Selecting; action++)
        {
            Assert.True(battle.Advance());
            battle.AcknowledgeRoundBoundary();
        }
        Assert.Equal(ClassicBattlePhase.Selecting, battle.Current.Phase);
        Assert.Equal(0, battle.State.Inventory!.Single().Amount);
        Assert.All(battle.Current.Players.Skip(1), p => Assert.Equal(2, p.Counts.Defense));
        Assert.DoesNotContain(battle.QueryCommands(0).Options, o => o.Command.Kind is BattleCommandKind.UseItem or BattleCommandKind.ThrowItem);
        Assert.Throws<InvalidOperationException>(() => battle.SelectItem(0, 50, 0));
    }

    [Fact]
    public void Boss_flee_is_selectable_but_fails_and_repeated_queries_do_not_change_replay_entropy()
    {
        var (setup, data) = Input();
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectFlee(0);
        for (int action = 0; action < 8 && battle.Current.Phase != ClassicBattlePhase.Selecting; action++)
        {
            Assert.True(battle.Advance());
            battle.AcknowledgeRoundBoundary();
        }
        Assert.Equal(ClassicBattlePhase.Selecting, battle.Current.Phase);
        Assert.False(battle.Current.LastFleeAttempt!.Escaped);
        Assert.Equal(2, battle.Current.Counts.Flee);
        Assert.Null(battle.Result);
        BattleResult Replay(bool inspect)
        {
            var session = BattleSession.StartHeadless(setup, data);
            if (inspect) for (int i = 0; i < 10; i++) Assert.Equal(4, session.QueryCommands(0).Options.Count);
            session.SelectAutoBattle();
            Assert.Empty(session.QueryCommands(0).Options);
            for (int action = 0; action < 1000 && session.Result is null; action++)
            {
                Assert.True(session.Advance());
                session.AcknowledgeRoundBoundary();
            }
            Assert.NotNull(session.Result);
            Assert.Empty(session.QueryCommands(0).Options);
            return session.Result!;
        }
        var plain = Replay(false);
        var inspected = Replay(true);
        Assert.Equal(plain.RandomState, inspected.RandomState);
        Assert.Equal(plain.EventHash, inspected.EventHash);
    }

    [Fact]
    public void Enemy_slots_keep_empty_corpse_and_repeated_object_id_distinct()
    {
        ClassicBattleEnemy[] enemies = [new ClassicBattleEnemy(0, 0, 0, 0, 0, 0, 0) { IsEmpty = true },
            new(7, 1, 1, 10, 10, 10, 1), new ClassicBattleEnemy(0, 0, 0, 0, 0, 0, 0) { IsEmpty = true }, new(7, 1, 1000, 10, 10, 10, 1)];
        var (setup, data) = Input(enemies: enemies);
        var battle = BattleSession.StartHeadless(setup, data);
        Assert.Equal(new[] { 1, 3 }, battle.QueryCommands(0).Options.Where(o => o.Command.Kind == BattleCommandKind.Attack).Select(o => o.Command.TargetSlot));
        foreach (int invalid in new[] { -1, 0, 2, 4, 7 }) Assert.Throws<InvalidOperationException>(() => battle.SelectAttack(0, invalid));
        battle.SelectAttack(0, 1);
        for (int action = 0; action < 8 && battle.Current.Phase != ClassicBattlePhase.Selecting; action++)
        {
            Assert.True(battle.Advance());
            battle.AcknowledgeRoundBoundary();
        }
        Assert.Equal(ClassicBattlePhase.Selecting, battle.Current.Phase);
        Assert.Equal(0, battle.Current.Enemies[1].Hp);
        Assert.False(battle.Current.Enemies[1].IsEmpty);
        Assert.Equal(new[] { 3 }, battle.QueryCommands(0).Options.Where(o => o.Command.Kind == BattleCommandKind.Attack).Select(o => o.Command.TargetSlot));
        Assert.Throws<InvalidOperationException>(() => battle.SelectAttack(0, 1));
    }

    [Fact]
    public void Dead_ally_and_full_hp_ally_remain_valid_nonoffensive_targets_after_real_script_execution()
    {
        var scripts = TriggerEventCollection.Parse(
            """{"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":3,"byteLength":24,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"files":["shared"]}""",
            new Dictionary<string, string> { ["shared"] = """
            {"formatVersion":1,"profile":"faithful","fileId":"shared","entries":[],"commands":[
            {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
            {"label":"L0001","op":"killPlayer","next":"L0002","source":{"index":1,"opcode":95,"operands":[0,0,0]}},
            {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}]}
            """ });
        var (setup, data) = Input([41], [new(11, 0, type: 4)], Objects(new Dictionary<int, ObjectUnionRecord>
            { [41] = Magic(41, 11, 2), [50] = new(50, ObjectUnionKind.Item, Item: new(0, 0, 1, 0, 0, 0, 1)) }),
            scripts: scripts, inventory: [new(50, 1, 0)], partyCount: 2);
        var battle = BattleSession.StartHeadless(setup, data);
        Assert.Contains(battle.QueryCommands(0).Options, o => o.Command == new BattleCommand(BattleCommandKind.UseItem, 0, 1, 50));
        Assert.Equal(100, battle.Current.Players[1].Hp);
        battle.SelectItem(0, 50, 0);
        battle.SelectDefend(1);
        for (int action = 0; action < 8 && battle.Current.Phase != ClassicBattlePhase.Selecting; action++)
        {
            Assert.True(battle.Advance());
            battle.AcknowledgeRoundBoundary();
        }
        Assert.Equal(ClassicBattlePhase.Selecting, battle.Current.Phase);
        Assert.Equal(0, battle.Current.Players[0].Hp);
        Assert.Equal(1, battle.Current.SelectingPlayerIndex);
        Assert.Empty(battle.QueryCommands(0).Options);
        var options = battle.QueryCommands(1).Options;
        Assert.Equal(new[] { 0, 1 }, options.Where(o => o.Command.Kind == BattleCommandKind.UseItem).Select(o => o.Command.TargetSlot));
        Assert.Equal(new[] { 0, 1 }, options.Where(o => o.Command.Kind == BattleCommandKind.Magic).Select(o => o.Command.TargetSlot));
        Assert.Contains(new BattleObjectScript(50, 0, 1), battle.State.ObjectScripts);
        Assert.Equal(1, battle.State.Inventory!.Single().Amount);
        Assert.Null(Record.Exception(() => battle.SelectMagic(1, 41, 0)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Losing_stock_after_selection_turns_use_into_defend_and_throw_into_attack(bool throwing)
    {
        var inventory = new InventoryLiveState([new(50, 1, 0)]);
        var battle = new ClassicBattleSession(new ClassicBattleDefinition(
            [new(0, 100, 100, 80, 20, 100)], [new(7, 1, 1000, 10, 10, 1, 1)]), new OriginalBattleRandom(123));
        battle.BindMagicContext(Objects(new Dictionary<int, ObjectUnionRecord> { [50] = Item(50, 1 | 4 | 8) }), null);
        battle.BindCommandContext(inventory);
        battle.SelectItem(0, 50, 0, isThrow: throwing);
        inventory.RemoveItem(50, 1);

        Assert.True(battle.ResolveNextAction());
        Assert.Null(battle.Current.LastAction?.ItemObjectId);
        Assert.Equal(!throwing, battle.Current.Players[0].IsDefending);
        Assert.Equal(throwing, battle.Current.EnemyHp < 1000);
        Assert.Equal(0, inventory.GetAmount(50));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Earlier_item_script_draining_mp_forces_attack_or_defend_instead_of_casting(bool defensive)
    {
        var (setup, _) = Input(partyCount: 2);
        var roles = new RoleLiveState(setup.State.Roles);
        var battle = new ClassicBattleSession(new ClassicBattleDefinition(
            [new(0, 100, 100, 30, 20, 100), new(5, 100, 100, 80, 20, 30) { Mp = 20, MaxMp = 20, Magics = [41] }],
            [new(7, 1, 1000, 10, 10, 1, 1)]), new OriginalBattleRandom(123));
        var objects = Objects(new Dictionary<int, ObjectUnionRecord>
        {
            [50] = new(50, ObjectUnionKind.Item, Item: new(0, 0, 1, 0, 0, 0, 9)),
            [41] = Magic(41, 10, defensive ? 2 : 10)
        });
        battle.BindMagicContext(objects, new BattleMagicTable([new(10, 50, costMp: 10,
            type: (int)(defensive ? BattleMagicType.ApplyToPlayer : BattleMagicType.Normal))]));
        battle.BindCommandContext(new InventoryLiveState([new(50, 1, 0)]), (address, caller) =>
        {
            roles.SetField(caller, 10, 9);
            return (address, true);
        }, roleLiveState: roles);
        battle.SelectItem(0, 50, 1);
        battle.SelectMagic(1, 41, 0);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(9, battle.Current.Players[1].Mp);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(9, battle.Current.Players[1].Mp);
        Assert.Null(battle.Current.LastAction?.MagicObjectId);
        Assert.Equal(defensive, battle.Current.Players[1].IsDefending);
        Assert.Equal(!defensive, battle.Current.EnemyHp < 1000);
    }

    [Fact]
    public void Story_auto_battle_picks_attack_when_silenced_before_the_command()
    {
        var battle = new ClassicBattleSession(new ClassicBattleDefinition(
            [new(0, 100, 100, 80, 20, 100) { Magics = [41], Mp = 20, MaxMp = 20 }],
            [new(7, 1, 1000, 10, 10, 1, 1)]), new OriginalBattleRandom(123));
        battle.BindMagicContext(Objects(new Dictionary<int, ObjectUnionRecord> { [41] = Magic(41, 10, 10) }),
            new BattleMagicTable([new(10, 50, costMp: 10)]));
        Assert.True(battle.TrySetPlayerStatus(0, (int)BattleStatus.Silence, 2));
        battle.EnableAutoBattle();
        battle.RemovePlayerStatus(0, (int)BattleStatus.Silence);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(1, battle.Current.Counts.Attack);
        Assert.Null(battle.Current.LastAction?.MagicObjectId);
    }

    [Theory]
    [InlineData(20, 41)]
    [InlineData(19, null)]
    public void Story_auto_battle_picks_affordable_damage_magic_for_free_or_attacks(int mp, int? expectedMagic)
    {
        var (setup, data) = Input(learned: [40, 41, 42, 43], mp: mp,
            magics: [new(9, 30000, costMp: 1), new(10, 30, costMp: 20, type: (int)BattleMagicType.AttackAll),
                new(11, 30000, costMp: 21), new(12, -1)],
            objects: Objects(new Dictionary<int, ObjectUnionRecord>
            {
                [40] = Magic(40, 9, 10), [41] = Magic(41, 10, 26), [42] = Magic(42, 11, 10), [43] = Magic(43, 12, 10)
            }));
        setup = setup with { State = setup.State with { Script = setup.State.Script with { AutoBattle = true } } };
        var battle = BattleSession.StartHeadless(setup, data);
        Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);
        battle.DisableAutoBattle();
        Assert.True(battle.Current.AutoBattle);
        Assert.True(battle.State.Script.AutoBattle);
        for (int i = 0; i < 3; i++) Assert.True(battle.Advance());
        Assert.Equal(ClassicBattleSide.Player, battle.Current.LastAction?.Attacker);
        Assert.Equal(expectedMagic, battle.Current.LastAction?.MagicObjectId);
        Assert.Equal(expectedMagic.HasValue ? 2 : 1, battle.Current.LastActionTargets.Count);
        Assert.Equal(mp, battle.Current.Players[0].Mp);
        battle.AcknowledgeRoundBoundary();
        Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);
        Assert.Equal(2, battle.Current.Round);
    }

    [Fact]
    public void Player_auto_attack_preserves_paid_manual_spell_and_only_attacks_with_the_remaining_member()
    {
        var (setup, data) = Input(learned: [41], magics: [new(10, 50, costMp: 10)],
            objects: Objects(new Dictionary<int, ObjectUnionRecord> { [41] = Magic(41, 10, 10) }), partyCount: 2,
            enemies: [new(7, 1, 1000, 1, 10, 1, 1)]);
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectMagic(0, 41, 0);
        battle.SelectAutoBattle();
        Assert.False(battle.State.Script.AutoBattle);
        for (int i = 0; i < 3; i++) Assert.True(battle.Advance());
        Assert.Equal(10, battle.Current.Players[0].Mp);
        Assert.Equal(1, battle.Current.Players[0].Counts.MagicPower);
        Assert.Equal(1, battle.Current.Players[1].Counts.Attack);
        Assert.Equal(0, battle.Current.Players[1].Counts.MagicPower);
        Assert.Equal(20, battle.Current.Players[1].Mp);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Throw_and_consuming_use_share_stock_but_reusable_use_does_not_reserve(bool consuming)
    {
        var (setup, data) = Input(objects: Objects(new Dictionary<int, ObjectUnionRecord>
            { [50] = Item(50, 1 | 4 | (consuming ? 8 : 0)) }), inventory: [new(50, 2, 0)], partyCount: 3);
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectItem(0, 50, 0, isThrow: true);
        battle.SelectItem(1, 50, 1);
        var options = battle.QueryCommands(2).Options;
        Assert.Equal(!consuming, options.Any(o => o.Command.Kind == BattleCommandKind.ThrowItem));
        Assert.Equal(!consuming, options.Any(o => o.Command.Kind == BattleCommandKind.UseItem));
        if (consuming)
        {
            Assert.Throws<InvalidOperationException>(() => battle.SelectItem(2, 50, 0, isThrow: true));
            battle.SelectDefend(2);
        }
        else battle.SelectItem(2, 50, 0, isThrow: true);
        Assert.Equal(2, battle.State.Inventory!.Single().Amount);
        for (int i = 0; i < 5; i++) Assert.True(battle.Advance());
        Assert.Equal(0, battle.State.Inventory!.Single().Amount);
    }

    [Fact]
    public void Last_consumable_cannot_be_selected_twice_and_cancel_releases_it_without_spending()
    {
        var inventory = new InventoryLiveState([new(50, 1, 0)]);
        var battle = new ClassicBattleSession(new ClassicBattleDefinition(
            [new(0, 100, 100, 30, 20, 20), new(1, 100, 100, 30, 20, 20)],
            [new(7, 1, 1000, 10, 10, 10, 1)]), new OriginalBattleRandom(123));
        battle.BindMagicContext(Objects(new Dictionary<int, ObjectUnionRecord> { [50] = Item(50, 1 | 8) }), null);
        battle.BindCommandContext(inventory: inventory);

        battle.SelectItem(0, 50, 0);
        Assert.Throws<InvalidOperationException>(() => battle.SelectItem(1, 50, 1));
        Assert.DoesNotContain(battle.QueryCommands(1).Options, o => o.Command.Kind == BattleCommandKind.UseItem);
        Assert.Equal(1, inventory.GetAmount(50));
        Assert.True(battle.CancelSelection());
        Assert.Contains(battle.QueryCommands(0).Options, o => o.Command.Kind == BattleCommandKind.UseItem);
        battle.SelectDefend(0);
        battle.SelectItem(1, 50, 1);
        Assert.Equal(1, inventory.GetAmount(50));
    }

    private static ObjectUnionRecord Item(int id, int flags) => new(id, ObjectUnionKind.Item, Item: new(0, 0, 0, 0, 0, 0, flags));
    private static ObjectUnionRecord Magic(int id, int number, int flags) => new(id, ObjectUnionKind.Magic, Magic: new(number, 0, 0, 0, flags));
    private static RuntimeObjectUnionTable Objects(IReadOnlyDictionary<int, ObjectUnionRecord> rows) =>
        new(Enumerable.Range(0, 70).Select(id => rows.GetValueOrDefault(id) ?? new(id, ObjectUnionKind.Undetermined)).ToArray());

    private static TriggerEventCollection StatusScript(int status) => TriggerEventCollection.Parse(
        """{"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":3,"byteLength":24,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"files":["shared"]}""",
        new Dictionary<string, string> { ["shared"] = $$$"""
        {"formatVersion":1,"profile":"faithful","fileId":"shared","entries":[],"commands":[
        {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
        {"label":"L0001","op":"setStatusPlayer","status":{{{status}}},"rounds":3,"next":"L0002","source":{"index":1,"opcode":45,"operands":[{{{status}}},3,0]}},
        {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}]}
        """ });

    private static (BattleSetup Setup, BattleDataRepository Data) Input(IReadOnlyList<int>? learned = null,
        IReadOnlyList<BattleMagicRecord>? magics = null, RuntimeObjectUnionTable? objects = null, int mp = 20,
        IReadOnlyList<int>? statuses = null, TriggerEventCollection? scripts = null, IReadOnlyList<InventorySlot>? inventory = null,
        int partyCount = 1, IReadOnlyList<ClassicBattleEnemy>? enemies = null)
    {
        var role = new BattleRoleSnapshot(0, 1, 100, 100, mp, 20, new(0, 1, 0),
            new[] { "health", "magic", "attack", "magicPower", "defense", "dexterity", "flee" }.ToDictionary(key => key, _ => new BattleExperienceSnapshot(0, 1, 0)), new int[6], (learned ?? []).Concat(new int[32]).Take(32).ToArray(), statuses ?? new int[9], 0,
            Attack: 30, MagicPower: 20, Defense: 20, Dexterity: 20, FleeRate: 999);
        var roles = new[] { 0, 5, 2 }.Take(partyCount).Select(id => role with { RoleId = id }).ToArray();
        var content = new TriggerBattleContent(roles, roles.Select(r => new ClassicBattlePlayer(r.RoleId, 100, 100, 30, 20, 20)).ToArray(),
            roles.ToDictionary(r => r.RoleId, _ => new ClassicBattleGrowthData(Enumerable.Repeat(100, 100).ToArray(), [])),
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>>
                { [18] = enemies ?? [new ClassicBattleEnemy(7, 1, 1000, 10, 10, 10, 1) { TurnStartScript = scripts is null ? 0 : 1 }, new(7, 1, 1000, 10, 10, 10, 1)] }, magics: magics);
        var data = new BattleDataRepository(content, scripts, new Pal.Core.Dialogue.DialogueLanguagePackage("zh-Hans", []), objects);
        var state = new BattleStateSnapshot(roles.Select(r => r.RoleId).ToArray(), 0, roles, BattleEquipmentState.CreateEmpty().Capture(),
            roles.Select(r => new BattlePoisonRow(r.RoleId, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())).ToArray(), inventory ?? [], 10, [], [],
            new(0, 0, false, 0, 0));
        return (new(1, data.DataVersion, new(18, true, 0, 20, 21, 22, BattleSource.Story, BattleGoal.Win), 123, state), data);
    }
}
