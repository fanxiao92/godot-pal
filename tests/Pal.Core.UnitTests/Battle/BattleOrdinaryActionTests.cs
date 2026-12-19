using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.Tests;

public sealed class BattleOrdinaryActionTests
{
    [Theory]
    [InlineData(BattleMagicType.AttackAll, 18, true, true)]
    [InlineData(BattleMagicType.AttackAll, 26, false, true)]
    [InlineData(BattleMagicType.ApplyToParty, 18, true, false)]
    [InlineData(BattleMagicType.ApplyToParty, 26, false, false)]
    public void Group_command_side_and_priority_follow_flags_but_success_follows_type(
        BattleMagicType type, int flags, bool allyCommand, bool damagesEnemies)
    {
        var calls = new List<(int Entry, int Caller)>();
        var battle = SpellBattle(type, flags, calls);
        var option = Assert.Single(battle.QueryCommands(0).Options, o => o.Command.Kind == BattleCommandKind.Magic);
        battle.SelectPlayerCommand(option.Command);
        Assert.Equal(allyCommand ? ClassicBattleSide.Player : ClassicBattleSide.Enemy, battle.Current.ActionQueue[0].Side);
        Assert.Equal(allyCommand ? BattleCommandTarget.AllAllies : BattleCommandTarget.AllEnemies, option.Target);
        if (!allyCommand) Assert.True(battle.ResolveNextAction());
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(41, battle.Current.LastAction?.MagicObjectId);
        Assert.Equal(!damagesEnemies, battle.Current.LastAction?.TargetsAlly);
        Assert.Equal(10, battle.Current.Players[0].Mp);
        Assert.Equal(new[] { (11, 5), (12, damagesEnemies ? 65535 : 0) }, calls);
        Assert.All(battle.Current.Enemies.Take(2), e => Assert.Equal(damagesEnemies, e.Hp < 1000));
        Assert.True(battle.ResolveNextAction());
        if (allyCommand) Assert.True(battle.ResolveNextAction());
        Assert.Equal(0, battle.Current.SelectingPlayerIndex);
        Assert.Equal(2, calls.Count);
    }

    [Theory]
    [InlineData(BattleMagicType.ApplyToParty, 26, true)]
    [InlineData(BattleMagicType.ApplyToParty, 18, false)]
    [InlineData(BattleMagicType.AttackAll, 26, true)]
    [InlineData(BattleMagicType.AttackAll, 18, false)]
    [InlineData(BattleMagicType.ApplyToPlayer, 10, true)]
    [InlineData(BattleMagicType.Normal, 2, false)]
    public void Faster_enemy_silence_replaces_a_paid_command_by_flag_without_running_scripts(
        BattleMagicType type, int flags, bool attacks)
    {
        var calls = new List<(int, int)>();
        var battle = SpellBattle(type, flags, calls, silence: true);
        battle.SelectPlayerCommand(Assert.Single(battle.QueryCommands(0).Options, o => o.Command.Kind == BattleCommandKind.Magic).Command);
        if (type == BattleMagicType.Normal) battle.SelectDefend(1);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(2, battle.GetPlayerStatus(0, BattleStatus.Silence));
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(!attacks, battle.Current.Players[0].IsDefending);
        Assert.Equal(attacks, battle.Current.EnemyHp < 1000);
        Assert.Equal(20, battle.Current.Players[0].Mp);
        Assert.Empty(calls);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(0, battle.Current.SelectingPlayerIndex);
        Assert.DoesNotContain(battle.QueryCommands(0).Options, o => o.Command.Kind == BattleCommandKind.Magic);
        battle.SelectDefend(0);
    }

    [Theory]
    [InlineData(BattleMagicType.ApplyToPlayer, 10, BattleCommandTarget.Ally, 5)]
    [InlineData(BattleMagicType.Normal, 2, BattleCommandTarget.Enemy, 0)]
    public void Mismatched_single_spell_keeps_the_effect_slot_domain(
        BattleMagicType type, int flags, BattleCommandTarget target, int successCaller)
    {
        var calls = new List<(int, int)>();
        var battle = SpellBattle(type, flags, calls);
        var option = Assert.Single(battle.QueryCommands(0).Options, o => o.Command.Kind == BattleCommandKind.Magic);
        Assert.Equal(target, option.Target);
        Assert.Equal(0, option.Command.TargetSlot);
        Assert.Throws<ArgumentOutOfRangeException>(() => battle.SelectMagic(0, 41, 1));
        battle.SelectPlayerCommand(option.Command);
        if (type == BattleMagicType.Normal) battle.SelectDefend(1);
        else Assert.True(battle.ResolveNextAction());
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(41, battle.Current.LastAction?.MagicObjectId);
        Assert.Equal(target == BattleCommandTarget.Ally, battle.Current.LastAction?.TargetsAlly);
        Assert.Equal(target == BattleCommandTarget.Enemy, battle.Current.EnemyHp < 1000);
        Assert.Equal(10, battle.Current.Players[0].Mp);
        Assert.Equal(new[] { (11, 5), (12, successCaller) }, calls);
    }

    [Theory]
    [InlineData(0, 11, null)]
    [InlineData(1, 11, 366)]
    [InlineData(2, 11, 183)]
    [InlineData(0, 1, 0)]
    public void Confused_enemy_hits_only_the_other_slot_or_passes_on_self(int resistance, int state, int? definedDamage)
    {
        var battle = ClassicBattleSession.CreateWithCombatScripts(new ClassicBattleDefinition(
            [new(0, 200, 200, 20, 20, 5)],
            [new(7, 1, 1000, 80, 10, 200, 1) { Statuses = [2, 0, 0, 0, 0, 0, 0, 0, 0] },
             new(8, 1, 1000, 10, 10, 1, resistance) { Statuses = [0, 0, 2, 0, 0, 0, 0, 0, 0] }]),
            OriginalBattleRandom.FromState((uint)state));
        battle.SelectDefend(0);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(1000, battle.Current.Enemies[0].Hp);
        if (definedDamage == 0) Assert.Null(battle.Current.LastAction);
        else
        {
            Assert.True(battle.Current.LastAction is { Attacker: ClassicBattleSide.Enemy, ActorIndex: 0, TargetIndex: 1, FriendlyFire: true });
            Assert.True(battle.Current.Enemies[1].Hp < 1000);
        }
        // fight.c 4638 has no defined quotient at zero resistance.
        if (definedDamage is int damage) Assert.Equal(1000 - damage, battle.Current.Enemies[1].Hp);
        Assert.True(battle.ResolveNextAction());
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(200, battle.Current.Players[0].Hp);
        Assert.Equal(0, battle.Current.SelectingPlayerIndex);
        battle.SelectAttack(0, 1);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Confusion_overrides_one_auto_action_then_story_casts_free_and_surround_attacks(bool story, bool confused)
    {
        var battle = ClassicBattleSession.CreateWithCombatScripts(new ClassicBattleDefinition(
            [new(0, 200, 200, 80, 50, 100) { Mp = 20, MaxMp = 20, Magics = [41] },
             new(5, 200, 200, 30, 50, 5) { Statuses = [0, 0, 2, 0, 0, 0, 0, 0, 0] }],
            [new(7, 1, 1000, 1, 10, 1, 1) { Statuses = [0, 0, 2, 0, 0, 0, 0, 0, 0] }]), new OriginalBattleRandom(123));
        battle.BindMagicContext(Objects(new ObjectUnionRecord(41, ObjectUnionKind.Magic, Magic: new(10, 0, 0, 0, 10))),
            new BattleMagicTable([new(10, 50, costMp: 10)]));
        if (story) battle.EnableAutoBattle();
        else battle.SelectAutoBattle();
        if (confused) Assert.True(battle.TrySetPlayerStatus(0, (int)BattleStatus.Confused, 1));
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(confused, battle.Current.LastAction?.FriendlyFire);
        Assert.Equal(confused ? 1 : 0, battle.Current.LastAction?.TargetIndex);
        Assert.Equal(confused, battle.Current.Players[1].Hp < 200);
        Assert.Equal(!confused, battle.Current.EnemyHp < 1000);
        Assert.Equal(story && !confused, battle.Current.LastAction?.MagicObjectId == 41);
        Assert.Equal(20, battle.Current.Players[0].Mp);
        Assert.True(battle.ResolveNextAction());
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(2, battle.Current.Round);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(story, battle.Current.LastAction?.MagicObjectId == 41);
        Assert.False(battle.Current.LastAction!.FriendlyFire);
        Assert.Equal(20, battle.Current.Players[0].Mp);
        Assert.Equal(story ? 0 : confused ? 1 : 2, battle.Current.Players[0].Counts.Attack);
    }

    private static ClassicBattleSession SpellBattle(BattleMagicType type, int flags, List<(int, int)> calls, bool silence = false)
    {
        var caster = new ClassicBattlePlayer(5, 200, 200, 80, 60, 100) { Mp = 20, MaxMp = 20, Magics = [41] };
        var enemy = new ClassicBattleEnemy(7, 1, 1000, 1, 10, silence ? 479 : 179, 1) { ReadyScript = silence ? 1 : 0 };
        ClassicBattleSession? session = null;
        var battle = ClassicBattleSession.CreateWithCombatScripts(new ClassicBattleDefinition(
            type == BattleMagicType.Normal ? [caster, new(0, 200, 200, 30, 60, 5)] : [caster],
            type == BattleMagicType.Normal ? [enemy] : [enemy, new(8, 1, 1000, 1, 10, 1, 1)]), new OriginalBattleRandom(123),
            runEnemyScript: (entry, _) =>
            {
                session!.TrySetPlayerStatus(0, (int)BattleStatus.Silence, 2);
                return entry;
            });
        session = battle;
        battle.BindMagicContext(Objects(new ObjectUnionRecord(41, ObjectUnionKind.Magic, Magic: new(10, 12, 11, 0, flags))),
            new BattleMagicTable([new(10, 50, costMp: 10, type: (int)type)]));
        battle.BindCommandContext(runTriggerScript: (entry, caller) =>
        {
            calls.Add((entry, caller));
            return (entry, true);
        });
        return battle;
    }

    [Theory]
    [InlineData(0, false, 1)]
    [InlineData(2, true, 0)]
    [InlineData(1, false, 0)]
    public void Killed_after_commit_then_puppeted_member_keeps_reserved_use_only_if_still_in_stock(
        int companionScript, bool performsUse, int remaining)
    {
        var battle = ItemScriptBattle(companionScript, new(7, 1, 1000, 500, 10, 400, 1));
        battle.SelectItem(0, 50, 1);
        battle.SelectItem(1, 51, 0);
        Assert.True(battle.Advance());
        Assert.Equal(ClassicBattleSide.Enemy, battle.Current.LastAction?.Attacker);
        Assert.Equal(0, battle.Current.Players[1].Hp);
        Assert.True(battle.Advance());
        Assert.Equal(50, battle.Current.LastAction?.ItemObjectId);
        var statuses = battle.Current.Players[1].Statuses;
        Assert.True(statuses.Count is 0 or BattleEquipmentState.StatusCount);
        Assert.Equal(companionScript != 0, statuses.ElementAtOrDefault((int)BattleStatus.Puppet) > 0);
        Assert.Equal(0, battle.State.Inventory!.Single(s => s.ItemId == 50).Amount);
        Assert.True(battle.Advance());
        Assert.Equal(1000, battle.Current.EnemyHp);
        Assert.Equal(performsUse, battle.Current.LastAction?.ItemObjectId == 51);
        Assert.Equal(companionScript == 1 ? 2 : 0, battle.Current.Players[1].Counts.Defense);
        Assert.Equal(remaining, battle.State.Inventory!.Single(s => s.ItemId == 51).Amount);
        Assert.All(battle.Current.Players, p => Assert.Equal(20, p.Mp));
        battle.AcknowledgeRoundBoundary();
        Assert.Equal(0, battle.Current.SelectingPlayerIndex);
        Assert.Equal(remaining == 1, battle.QueryCommands(0).Options.Any(o => o.Command.ObjectId == 51));
        battle.SelectDefend(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Zero_speed_puppet_keeps_item_only_when_alive_at_queue_build(bool killedBeforeQueue)
    {
        var stock = new InventoryLiveState([new(51, 1, 0)]);
        var battle = ClassicBattleSession.CreateWithCombatScripts(new ClassicBattleDefinition(
            [new(0, 100, 100, 80, 20, 0), new(5, 100, 100, 80, 20, 70)],
            [new(7, 1, 1000, 1, 10, 10, 1) { Statuses = [0, 0, 3, 0, 0, 0, 0, 0, 0] }]), new OriginalBattleRandom(123));
        battle.BindMagicContext(Objects(new ObjectUnionRecord(51, ObjectUnionKind.Item, Item: new(0, 0, 0, 0, 0, 0, 9))), null);
        battle.BindCommandContext(stock);
        battle.SelectItem(0, 51, 1);
        // Only the Core boundary can inject damage between two manual selections.
        if (!killedBeforeQueue) battle.SelectDefend(1);
        battle.InflictDamageToPlayer(0, 100);
        Assert.True(battle.TrySetPlayerStatus(0, (int)BattleStatus.Puppet, 3));
        if (killedBeforeQueue) battle.SelectDefend(1);
        Assert.Equal(new ClassicBattleQueueEntry(ClassicBattleSide.Player, 0, 0), battle.Current.ActionQueue[^1]);
        for (int i = 0; i < 3; i++) Assert.True(battle.ResolveNextAction());
        Assert.Equal(killedBeforeQueue, battle.Current.EnemyHp < 1000);
        Assert.Equal(killedBeforeQueue ? 1 : 0, stock.GetAmount(51));
        Assert.Equal(1, battle.Current.SelectingPlayerIndex);
        Assert.Equal(killedBeforeQueue, battle.QueryCommands(1).Options.Any(o => o.Command.ObjectId == 51));
    }

    [Theory]
    [InlineData(true, 41)]
    [InlineData(false, 41)]
    [InlineData(true, 42)]
    [InlineData(false, 42)]
    public void Earlier_item_forgetting_the_queued_spell_prevents_cast_cost_script_and_sound(bool offensive, int selected)
    {
        bool forgotten = selected == 41;
        var battle = ItemScriptBattle(4, new(7, 1, 1000, 1, 10, 1, 1), offensive, forgotten ? [41] : [41, 42]);
        battle.SelectItem(0, 50, 1);
        battle.SelectMagic(1, selected, 0);
        Assert.True(battle.Advance());
        Assert.Equal(50, battle.Current.LastAction?.ItemObjectId);
        var learned = battle.State.Roles.Single(r => r.RoleId == 5).Magics;
        Assert.Equal(32, learned.Count);
        Assert.DoesNotContain(41, learned);
        Assert.Equal(!forgotten, learned.Contains(selected));
        Assert.True(battle.Advance());
        Assert.Equal(forgotten ? 20 : 10, battle.Current.Players[1].Mp);
        Assert.Equal(!forgotten, battle.Current.LastAction?.MagicObjectId == selected);
        Assert.Equal(forgotten && !offensive, battle.Current.Players[1].IsDefending);
        Assert.Equal(offensive, battle.Current.EnemyHp < 1000);
        if (offensive) Assert.Equal(0, battle.Current.LastAction?.TargetIndex);
        Assert.Equal(!forgotten, battle.Events.Any(e => e.Script?.ScriptAddress == 6));
        Assert.Equal(!forgotten, battle.Events.SelectMany(e => e.Sounds).Any(s => s.Kind == BattleSfxKind.PlayerMagicCast));
        Assert.True(battle.Advance());
        battle.AcknowledgeRoundBoundary();
        Assert.Equal(0, battle.State.Inventory!.Single(s => s.ItemId == 50).Amount);
        battle.SelectDefend(0);
        Assert.Equal(!forgotten, battle.QueryCommands(1).Options.Any(o => o.Command.ObjectId == selected));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sleep_after_reserving_last_consumable_releases_it_for_the_next_command(bool sleep)
    {
        var stock = new InventoryLiveState([new(51, 1, 0)]);
        ClassicBattleSession? session = null;
        var battle = ClassicBattleSession.CreateWithCombatScripts(new ClassicBattleDefinition(
            [new(0, 200, 200, 80, 50, 50) { Mp = 20, MaxMp = 20 }, new(5, 200, 200, 30, 50, 5)],
            [new(7, 1, 1000, 1, 10, 400, 1) { ReadyScript = sleep ? 1 : 0 }]), new OriginalBattleRandom(123),
            runEnemyScript: (_, _) =>
            {
                session!.TrySetPlayerStatus(0, (int)BattleStatus.Sleep, 1);
                return 0;
            });
        session = battle;
        battle.BindMagicContext(Objects(new ObjectUnionRecord(51, ObjectUnionKind.Item, Item: new(0, 0, 0, 0, 0, 0, 13))), null);
        battle.BindCommandContext(stock);
        battle.SelectItem(0, 51, 1);
        Assert.Throws<InvalidOperationException>(() => battle.SelectItem(1, 51, 0, isThrow: true));
        Assert.Equal(1, stock.GetAmount(51));
        battle.SelectDefend(1);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(sleep ? 1 : 0, battle.GetPlayerStatus(0, BattleStatus.Sleep));
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(!sleep, battle.Current.LastAction?.ItemObjectId == 51);
        Assert.Equal(20, battle.Current.Players[0].Mp);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(sleep ? 1 : 0, stock.GetAmount(51));
        Assert.Equal(0, battle.Current.SelectingPlayerIndex);
        battle.SelectDefend(0);
        if (sleep) battle.SelectItem(1, 51, 0, isThrow: true);
        else Assert.Throws<InvalidOperationException>(() => battle.SelectItem(1, 51, 0, isThrow: true));
    }

    [Theory]
    [InlineData(false, 1, 0)]
    [InlineData(false, 1000, 1)]
    [InlineData(true, 1, 0)]
    [InlineData(true, 1000, 1)]
    public void Single_spell_or_throw_resolves_one_living_slot_after_the_faster_attack(bool throwing, int hp, int expectedSlot)
    {
        var stock = new InventoryLiveState([new(51, 1, 0)]);
        var calls = new List<int>();
        var battle = ClassicBattleSession.CreateWithCombatScripts(new ClassicBattleDefinition(
            [new(0, 200, 200, 80, 50, 250), new(5, 200, 200, 80, 50, 100) { Magics = [41], Mp = 20, MaxMp = 20 }],
            [new(7, 1, 1000, 1, 10, 1, 1), new(8, 1, hp, 1, 10, 1, 1)]), new OriginalBattleRandom(123));
        battle.BindMagicContext(Objects(new(41, ObjectUnionKind.Magic, Magic: new(10, 11, 0, 0, 10)),
            new(51, ObjectUnionKind.Item, Item: new(0, 0, 0, 0, 12, 0, 4))), new BattleMagicTable([new(10, 50, costMp: 10)]));
        battle.BindCommandContext(stock, (entry, caller) => { calls.Add(caller); return (entry, true); });
        battle.SelectAttack(0, 1);
        if (throwing) battle.SelectItem(1, 51, 1, isThrow: true);
        else battle.SelectMagic(1, 41, 1);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(expectedSlot == 0, battle.Current.Enemies[1].Hp == 0);
        int before = battle.Current.Enemies[expectedSlot].Hp;
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(expectedSlot, battle.Current.LastAction?.TargetIndex);
        Assert.Equal(expectedSlot, Assert.Single(calls));
        Assert.Equal(!throwing, battle.Current.Enemies[expectedSlot].Hp < before);
        Assert.Equal(throwing ? 0 : 1, stock.GetAmount(51));
        Assert.Equal(throwing ? 20 : 10, battle.Current.Players[1].Mp);
        Assert.True(battle.ResolveNextAction());
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(0, battle.Current.SelectingPlayerIndex);
        battle.SelectAttack(0, expectedSlot);
    }

    private static BattleSession ItemScriptBattle(int companionScript, ClassicBattleEnemy enemy,
        bool offensive = false, int[]? learned = null)
    {
        var events = TriggerEventCollection.Parse(
            """{"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":8,"byteLength":64,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"files":["shared"]}""",
            new Dictionary<string, string> { ["shared"] = """
            {"formatVersion":1,"profile":"faithful","fileId":"shared","entries":[],"commands":[
            {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
            {"label":"L0001","op":"removeItem","itemId":51,"count":1,"shortageTarget":null,"next":"L0002","source":{"index":1,"opcode":32,"operands":[51,1,0]}},
            {"label":"L0002","op":"setStatusPlayer","status":4,"rounds":3,"next":"L0003","source":{"index":2,"opcode":45,"operands":[4,3,0]}},
            {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
            {"label":"L0004","op":"removeMagic","magicId":41,"roleOperand":6,"next":"L0005","source":{"index":4,"opcode":86,"operands":[41,6,0]}},
            {"label":"L0005","op":"end","mode":"keep","next":"L0006","source":{"index":5,"opcode":0,"operands":[0,0,0]}},
            {"label":"L0006","op":"changeCash","amount":7,"to":"L0007","next":"L0007","source":{"index":6,"opcode":30,"operands":[7,7,0]}},
            {"label":"L0007","op":"end","mode":"keep","next":null,"source":{"index":7,"opcode":0,"operands":[0,0,0]}}]}
            """ });
        var spell = new MagicObjectInfo(10, 0, 6, 0, offensive ? 10 : 2);
        var objects = Objects(new(41, ObjectUnionKind.Magic, Magic: spell), new(42, ObjectUnionKind.Magic, Magic: spell),
            new(50, ObjectUnionKind.Item, Item: new(0, 0, companionScript, 0, 0, 0, 9)),
            new(51, ObjectUnionKind.Item, Item: new(0, 0, 0, 0, 0, 0, 9)));
        var roles = new[] { 0, 5 }.Select(id => new BattleRoleSnapshot(id, 1, 100, 100, 20, 20, new(0, 1, 0),
            new[] { "health", "magic", "attack", "magicPower", "defense", "dexterity", "flee" }.ToDictionary(key => key, _ => new BattleExperienceSnapshot(0, 1, 0)),
            new int[6], id == 5 && learned is not null ? learned.Concat(new int[32]).Take(32).ToArray() : new int[32],
            new int[9], 0, Attack: 80, Defense: 20, Dexterity: id == 0 ? 70 : learned is null ? 10 : 50)).ToArray();
        var content = new TriggerBattleContent(roles,
            roles.Select(r => new ClassicBattlePlayer(r.RoleId, 100, 100, 80, 20, r.Dexterity) { Mp = 20, MaxMp = 20 }).ToArray(),
            roles.ToDictionary(r => r.RoleId, _ => new ClassicBattleGrowthData(Enumerable.Repeat(100, 100).ToArray(), [])),
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = [enemy] },
            magics: [new(10, 50, costMp: 10, type: (int)(offensive ? BattleMagicType.Normal : BattleMagicType.ApplyToPlayer))]);
        var data = new BattleDataRepository(content, events, new Pal.Core.Dialogue.DialogueLanguagePackage("zh-Hans", []), objects);
        var state = new BattleStateSnapshot([0, 5], 0, roles, BattleEquipmentState.CreateEmpty().Capture(),
            roles.Select(r => new BattlePoisonRow(r.RoleId, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())).ToArray(),
            [new(50, 1, 0), new(51, 1, 0)], 10, [], [], new(0, 0, false, 0, 0));
        return BattleSession.StartHeadless(new(1, data.DataVersion, new(18, true, 0, 20, 21, 22, BattleSource.Story, BattleGoal.Win), 11, state), data);
    }

    private static RuntimeObjectUnionTable Objects(params ObjectUnionRecord[] rows) =>
        new(Enumerable.Range(0, 70).Select(id => rows.SingleOrDefault(row => row.ObjectId == id)
            ?? new(id, ObjectUnionKind.Undetermined)).ToArray());
}
