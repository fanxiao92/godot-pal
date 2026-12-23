using System;
using System.Collections.Generic;
using System.Linq;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests.Battle;

public sealed class BattleDirectIntentTests
{
    [Fact]
    public void QueryDirectIntent_and_TrySubmitAttack_validate_living_enemy_slots_and_attack_all()
    {
        var enemies = new ClassicBattleEnemy[]
        {
            new(0, 0, 0, 0, 0, 0, 0) { IsEmpty = true },
            new(7, 1, 500, 10, 10, 10, 1),
            new(0, 0, 0, 0, 0, 0, 0) { IsEmpty = true },
            new(7, 1, 500, 10, 10, 10, 1),
        };
        var (setup, data) = CreateInput(enemies: enemies);
        var battle = BattleSession.StartHeadless(setup, data);

        var intent = battle.QueryDirectIntent();
        Assert.True(intent.IsSelecting);
        Assert.Equal(0, intent.PartyIndex);
        Assert.False(intent.CanAttackAll);
        Assert.Equal(BattleCommandTarget.Enemy, intent.AttackTarget);
        Assert.Equal(new[] { 1, 3 }, intent.ValidAttackTargetSlots);
        Assert.True(intent.CanDefend);
        Assert.True(intent.CanFlee);
        Assert.False(intent.CanCancelSelection);

        // Dead/empty or out-of-range enemy slots are rejected without mutating state.
        string snapshotBefore = System.Text.Json.JsonSerializer.Serialize(new { battle.Current, battle.State });
        Assert.Equal(BattleDirectIntentStatus.InvalidTarget, battle.TrySubmitAttack(0, 0).Status);
        Assert.Equal(BattleDirectIntentStatus.InvalidTarget, battle.TrySubmitAttack(0, 2).Status);
        Assert.Equal(BattleDirectIntentStatus.InvalidTarget, battle.TrySubmitAttack(0, 99).Status);
        Assert.Equal(BattleDirectIntentStatus.WrongPartyMember, battle.TrySubmitAttack(1, 1).Status);
        Assert.Equal(snapshotBefore, System.Text.Json.JsonSerializer.Serialize(new { battle.Current, battle.State }));

        // Valid living enemy slot succeeds and moves to resolving.
        var ok = battle.TrySubmitAttack(0, 3);
        Assert.True(ok.Accepted);
        Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);
        Assert.False(battle.QueryDirectIntent().IsSelecting);

        // AttackAll role exposes AllEnemies target and accepts direct submission without slot.
        var (allSetup, allData) = CreateInput(enemies: enemies, attackAll: true);
        var allBattle = BattleSession.StartHeadless(allSetup, allData);
        var allIntent = allBattle.QueryDirectIntent();
        Assert.True(allIntent.CanAttackAll);
        Assert.Equal(BattleCommandTarget.AllEnemies, allIntent.AttackTarget);
        Assert.Empty(allIntent.ValidAttackTargetSlots);
        Assert.True(allBattle.TrySubmitAttack(0).Accepted);
        Assert.Equal(ClassicBattlePhase.Resolving, allBattle.Current.Phase);
    }

    [Fact]
    public void QueryDirectIntent_exposes_mp_sufficiency_and_TrySubmitMagic_rejects_unaffordable_or_silenced_or_invalid_target()
    {
        var rows = new BattleMagicRecord[]
        {
            new(10, 10, costMp: 5),            // single enemy, affordable
            new(11, 0, costMp: 4, type: 4),    // single ally, affordable
            new(12, 10, costMp: 25, type: 1),  // all enemies, insufficient MP (mp = 10)
            new(13, 10, costMp: 2),            // non-battle-usable (filtered out)
        };
        var objects = Objects(new Dictionary<int, ObjectUnionRecord>
        {
            [40] = Magic(40, 10, flags: 10), // IsUsableInBattle | IsUsableToEnemy
            [41] = Magic(41, 11, flags: 2),  // IsUsableInBattle (ally)
            [42] = Magic(42, 12, flags: 10), // IsUsableInBattle | IsUsableToEnemy (cost 25 > 10)
            [43] = Magic(43, 13, flags: 1),  // IsUsableOutsideBattle only -> excluded!
        });

        var (setup, data) = CreateInput(learned: [40, 41, 42, 43], magics: rows, objects: objects, mp: 10);
        var battle = BattleSession.StartHeadless(setup, data);

        var intent = battle.QueryDirectIntent();
        Assert.True(intent.CanCastMagic);
        Assert.Equal(new[] { 40, 41, 42 }, intent.Magics.Select(m => m.MagicObjectId));
        Assert.DoesNotContain(intent.Magics, m => m.MagicObjectId == 43);

        var affordableEnemy = intent.Magics.Single(m => m.MagicObjectId == 40);
        Assert.True(affordableEnemy.HasEnoughMp);
        Assert.True(affordableEnemy.IsUsable);
        Assert.Equal(5, affordableEnemy.CostMp);
        Assert.Equal(BattleCommandTarget.Enemy, affordableEnemy.Target);
        Assert.Equal(new[] { 0, 1 }, affordableEnemy.ValidTargetSlots);

        var affordableAlly = intent.Magics.Single(m => m.MagicObjectId == 41);
        Assert.True(affordableAlly.HasEnoughMp);
        Assert.True(affordableAlly.IsUsable);
        Assert.Equal(BattleCommandTarget.Ally, affordableAlly.Target);
        Assert.Equal(new[] { 0 }, affordableAlly.ValidTargetSlots);

        var unaffordable = intent.Magics.Single(m => m.MagicObjectId == 42);
        Assert.False(unaffordable.HasEnoughMp);
        Assert.False(unaffordable.IsUsable);
        Assert.Equal(25, unaffordable.CostMp);
        Assert.Equal(BattleCommandTarget.AllEnemies, unaffordable.Target);

        // Insufficient MP is explicitly rejected with InsufficientMp.
        Assert.Equal(BattleDirectIntentStatus.InsufficientMp, battle.TrySubmitMagic(0, 42, -1).Status);
        // Invalid target slot is rejected with InvalidTarget.
        Assert.Equal(BattleDirectIntentStatus.InvalidTarget, battle.TrySubmitMagic(0, 40, 5).Status);
        Assert.Equal(BattleDirectIntentStatus.InvalidTarget, battle.TrySubmitMagic(0, 41, 2).Status);
        // Non-battle-usable magic is rejected with CommandUnavailable.
        Assert.Equal(BattleDirectIntentStatus.CommandUnavailable, battle.TrySubmitMagic(0, 43, 0).Status);

        // Valid single-ally magic succeeds.
        Assert.True(battle.TrySubmitMagic(0, 41, 0).Accepted);
        Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);

        // Silenced caster sees CanCastMagic == false and gets Silenced rejection.
        var (silSetup, silData) = CreateInput(
            learned: [40],
            magics: rows,
            objects: objects,
            mp: 20,
            scripts: StatusScript((int)BattleStatus.Silence));
        var silBattle = BattleSession.StartHeadless(silSetup, silData);
        silBattle.SelectDefend(0);
        for (int i = 0; i < 8 && silBattle.Current.Phase != ClassicBattlePhase.Selecting; i++)
        {
            silBattle.Advance();
            silBattle.AcknowledgeRoundBoundary();
        }
        var silIntent = silBattle.QueryDirectIntent();
        Assert.False(silIntent.CanCastMagic);
        Assert.All(silIntent.Magics, m => Assert.False(m.IsUsable));
        Assert.Equal(BattleDirectIntentStatus.Silenced, silBattle.TrySubmitMagic(0, 40, 0).Status);
    }

    [Fact]
    public void QueryDirectIntent_filters_nonbattle_and_zero_items_and_TryCancelSelection_refunds_reserved_consumables()
    {
        var objects = Objects(new Dictionary<int, ObjectUnionRecord>
        {
            [50] = Item(50, flags: 9),  // Usable | Consuming (amount 1)
            [51] = Item(51, flags: 4),  // Throwable (amount 1)
            [52] = Item(52, flags: 5),  // Usable | Throwable (non-consuming on use, throw still consumes)
            [53] = Item(53, flags: 0),  // Non-battle-usable (neither usable nor throwable)
            [54] = Item(54, flags: 9),  // Usable | Consuming, but amount == 0
        });
        InventorySlot[] stock =
        [
            new(50, 1, 0),
            new(51, 1, 0),
            new(52, 1, 0),
            new(53, 3, 0),
            new(54, 0, 0),
        ];

        var (setup, data) = CreateInput(objects: objects, inventory: stock, partyCount: 2);
        var battle = BattleSession.StartHeadless(setup, data);

        // Member 0 sees only battle-usable & available items; non-battle (53) and zero-amount (54) are filtered out.
        var p0 = battle.QueryDirectIntent(0);
        Assert.Equal(new[] { 50, 52 }, p0.UsableItems.Select(i => i.ItemObjectId));
        Assert.Equal(new[] { 51, 52 }, p0.ThrowableItems.Select(i => i.ItemObjectId));
        Assert.DoesNotContain(p0.UsableItems, i => i.ItemObjectId is 53 or 54);
        Assert.DoesNotContain(p0.ThrowableItems, i => i.ItemObjectId is 53 or 54);
        Assert.Equal(1, p0.UsableItems.Single(i => i.ItemObjectId == 50).AvailableAmount);
        Assert.False(p0.CanCancelSelection);
        Assert.Equal(BattleDirectIntentStatus.NothingToCancel, battle.TryCancelSelection().Status);

        // Non-battle or zero-stock items are rejected directly.
        Assert.Equal(BattleDirectIntentStatus.ItemUnavailable, battle.TrySubmitItem(0, 53, 0, isThrow: false).Status);
        Assert.Equal(BattleDirectIntentStatus.ItemUnavailable, battle.TrySubmitItem(0, 54, 0, isThrow: false).Status);

        // Member 0 reserves the single consuming herb (50).
        Assert.True(battle.TrySubmitItem(0, 50, 0, isThrow: false).Accepted);
        Assert.Equal(1, battle.Current.SelectingPlayerIndex);

        // Member 1 no longer sees item 50 because remaining available count == 0!
        var p1 = battle.QueryDirectIntent(1);
        Assert.DoesNotContain(p1.UsableItems, i => i.ItemObjectId == 50);
        Assert.Equal(BattleDirectIntentStatus.ItemUnavailable, battle.TrySubmitItem(1, 50, 0, isThrow: false).Status);
        Assert.True(p1.CanCancelSelection);

        // Cross-member cancel reverts member 0 and refunds reserved item 50.
        Assert.True(battle.TryCancelSelection().Accepted);
        Assert.Equal(0, battle.Current.SelectingPlayerIndex);
        var p0AfterRefund = battle.QueryDirectIntent(0);
        Assert.Contains(p0AfterRefund.UsableItems, i => i.ItemObjectId == 50 && i.AvailableAmount == 1 && i.ReservedAmount == 0);

        // Same reservation + refund check for throwable item (51).
        Assert.True(battle.TrySubmitItem(0, 51, 0, isThrow: true).Accepted);
        var p1AfterThrow = battle.QueryDirectIntent(1);
        Assert.DoesNotContain(p1AfterThrow.ThrowableItems, i => i.ItemObjectId == 51);
        Assert.Equal(BattleDirectIntentStatus.ItemUnavailable, battle.TrySubmitItem(1, 51, 0, isThrow: true).Status);

        Assert.True(battle.TryCancelSelection().Accepted);
        var p0AfterThrowRefund = battle.QueryDirectIntent(0);
        Assert.Contains(p0AfterThrowRefund.ThrowableItems, i => i.ItemObjectId == 51 && i.AvailableAmount == 1);
    }

    [Fact]
    public void QueryDirectIntent_and_CanCooperate_enforce_party_health_and_target_rules()
    {
        var objects = Objects(new Dictionary<int, ObjectUnionRecord>
        {
            [60] = Magic(60, 20, flags: 10), // single enemy coop magic
        });
        var rows = new BattleMagicRecord[] { new(20, 50, costMp: 0, type: 0) };

        // Solo party cannot cooperate even with CooperativeMagic configured.
        var (soloSetup, soloData) = CreateInput(magics: rows, objects: objects, partyCount: 1, cooperativeMagic: 60);
        var soloBattle = BattleSession.StartHeadless(soloSetup, soloData);
        Assert.False(soloBattle.CanCooperate(0));
        var soloIntent = soloBattle.QueryDirectIntent(0);
        Assert.False(soloIntent.CanCooperate);
        Assert.Null(soloIntent.CooperativeMagic);
        Assert.Equal(BattleDirectIntentStatus.CooperativeUnavailable, soloBattle.TrySubmitCooperativeMagic(0, 0).Status);

        // Two healthy members can cooperate and submit directly.
        var (duoSetup, duoData) = CreateInput(magics: rows, objects: objects, partyCount: 2, cooperativeMagic: 60);
        var duoBattle = BattleSession.StartHeadless(duoSetup, duoData);
        Assert.True(duoBattle.CanCooperate(0));
        var duoIntent = duoBattle.QueryDirectIntent(0);
        Assert.True(duoIntent.CanCooperate);
        Assert.NotNull(duoIntent.CooperativeMagic);
        Assert.Equal(60, duoIntent.CooperativeMagic!.MagicObjectId);
        Assert.Equal(BattleCommandTarget.Enemy, duoIntent.CooperativeMagic.Target);
        Assert.Equal(new[] { 0, 1 }, duoIntent.CooperativeMagic.ValidTargetSlots);
        Assert.Equal(BattleDirectIntentStatus.InvalidTarget, duoBattle.TrySubmitCooperativeMagic(0, 5).Status);
        Assert.True(duoBattle.TrySubmitCooperativeMagic(0, 1).Accepted);
        Assert.Equal(ClassicBattlePhase.Resolving, duoBattle.Current.Phase);
    }

    [Fact]
    public void TrySetAutoBattle_enables_and_cancels_cleanly_including_at_round_boundary()
    {
        var (setup, data) = CreateInput();
        var battle = BattleSession.StartHeadless(setup, data);

        Assert.False(battle.Current.AutoBattle);
        Assert.True(battle.TrySetAutoBattle(true).Accepted);
        Assert.True(battle.Current.AutoBattle);
        Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);

        for (int i = 0; i < 10 && battle.PendingPause is null && battle.Result is null; i++)
            battle.Advance();

        Assert.NotNull(battle.PendingPause);
        Assert.Equal(BattlePauseCategory.RoundBoundary, battle.PendingPause!.Category);
        Assert.True(battle.TrySetAutoBattle(false).Accepted);
        Assert.True(battle.Acknowledge(battle.PendingPause.Sequence));
        Assert.Equal(ClassicBattlePhase.Selecting, battle.Current.Phase);
        Assert.False(battle.Current.AutoBattle);
    }

    private static ObjectUnionRecord Item(int id, int flags) => new(id, ObjectUnionKind.Item, Item: new(0, 0, 0, 0, 0, 0, flags));
    private static ObjectUnionRecord Magic(int id, int number, int flags) => new(id, ObjectUnionKind.Magic, Magic: new(number, 0, 0, 0, flags));
    private static RuntimeObjectUnionTable Objects(IReadOnlyDictionary<int, ObjectUnionRecord> rows) =>
        new(Enumerable.Range(0, 70).Select(id => rows.GetValueOrDefault(id) ?? new(id, ObjectUnionKind.Undetermined)).ToArray());

    private static TriggerEventCollection StatusScript(int status) => TriggerEventCollection.Parse(
        """{"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":3,"byteLength":24,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"files":["shared"]}""",
        new Dictionary<string, string>
        {
            ["shared"] = $$$"""
            {"formatVersion":1,"profile":"faithful","fileId":"shared","entries":[],"commands":[
            {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
            {"label":"L0001","op":"setStatusPlayer","status":{{{status}}},"rounds":3,"next":"L0002","source":{"index":1,"opcode":45,"operands":[{{{status}}},3,0]}},
            {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}]}
            """,
        });

    private static (BattleSetup Setup, BattleDataRepository Data) CreateInput(
        IReadOnlyList<int>? learned = null,
        IReadOnlyList<BattleMagicRecord>? magics = null,
        RuntimeObjectUnionTable? objects = null,
        int mp = 20,
        TriggerEventCollection? scripts = null,
        IReadOnlyList<InventorySlot>? inventory = null,
        int partyCount = 1,
        IReadOnlyList<ClassicBattleEnemy>? enemies = null,
        bool attackAll = false,
        int cooperativeMagic = 0)
    {
        var role = new BattleRoleSnapshot(
            0, 1, 100, 100, mp, 20, new(0, 1, 0),
            new[] { "health", "magic", "attack", "magicPower", "defense", "dexterity", "flee" }
                .ToDictionary(key => key, _ => new BattleExperienceSnapshot(0, 1, 0)),
            new int[6],
            (learned ?? []).Concat(new int[32]).Take(32).ToArray(),
            new int[9],
            0,
            Attack: 30,
            MagicPower: 20,
            Defense: 20,
            Dexterity: 20,
            FleeRate: 999)
        {
            AttackAll = attackAll ? 1 : 0,
            CooperativeMagic = cooperativeMagic,
        };
        var roles = new[] { 0, 5, 2 }.Take(partyCount).Select(id => role with { RoleId = id }).ToArray();
        var players = roles.Select(r => new ClassicBattlePlayer(r.RoleId, 100, 100, 30, 20, 20)
        {
            AttackAll = attackAll,
            CooperativeMagic = cooperativeMagic,
        }).ToArray();
        var content = new TriggerBattleContent(
            roles,
            players,
            roles.ToDictionary(r => r.RoleId, _ => new ClassicBattleGrowthData(Enumerable.Repeat(100, 100).ToArray(), [])),
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>>
            {
                [18] = enemies ??
                [
                    new ClassicBattleEnemy(7, 1, 1000, 10, 10, 10, 1) { TurnStartScript = scripts is null ? 0 : 1 },
                    new(7, 1, 1000, 10, 10, 10, 1),
                ],
            },
            magics: magics);
        var data = new BattleDataRepository(content, scripts, new Pal.Core.Dialogue.DialogueLanguagePackage("zh-Hans", []), objects);
        var state = new BattleStateSnapshot(
            roles.Select(r => r.RoleId).ToArray(),
            0,
            roles,
            BattleEquipmentState.CreateEmpty().Capture(),
            roles.Select(r => new BattlePoisonRow(r.RoleId, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())).ToArray(),
            inventory ?? [],
            10,
            [],
            [],
            new(0, 0, false, 0, 0));
        return (new(1, data.DataVersion, new(18, true, 0, 20, 21, 22, BattleSource.Story, BattleGoal.Win), 123, state), data);
    }
}
