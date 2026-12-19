using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.State;
using static Pal.Core.Tests.PlayerSaveWorldRestorePlanTests;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class SetPartyEquipmentReplayTests
{
    [Theory]
    [InlineData(0, 0, 7)]
    [InlineData(300, 120, 7)]
    [InlineData(6000, 2000, 1007)]
    public void Trigger_replays_the_joining_roles_items_before_resuming(int initial, int damage, int remaining)
    {
        var cash = new CashLiveState((uint)initial);
        var magics = new BattleMagicTable([new BattleMagicRecord(31, 99)]);
        var session = CreateSession(cash, magics);
        var script = session.CreateScriptSession();
        Assert.Null(Record.Exception(() => script.StartAtAddress(1, 1)));
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.Equal(1, script.ReturnEntry);
        Assert.Equal([0, 1], session.World.PartyRoles.ToArray());
        Assert.Equal(6, session.World.ObjectScripts[(1, 1)]);
        Assert.Equal(8, session.World.ObjectScripts[(2, 1)]);
        Assert.Equal(damage, Assert.Single(magics.CaptureRecords()).BaseDamage);
        Assert.Equal((uint)remaining, cash.Cash);
        Assert.Equal(3, session.World.RoleLiveState!.Roles[1].Attack);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cash_magic_rejects_incomplete_bindings_before_spending_or_running_the_next_item(bool missingCash)
    {
        var cash = new CashLiveState(300);
        var magics = new BattleMagicTable([new BattleMagicRecord(31, 99)]);
        var session = CreateSession(missingCash ? null : cash, missingCash ? magics : null);
        var script = session.CreateScriptSession();
        var error = Assert.Throws<InvalidDataException>(() => script.StartAtAddress(1, 1));
        Assert.Contains("setMagicBaseDamageByCash", error.Message);
        Assert.Equal(300u, cash.Cash);
        Assert.Equal(99, Assert.Single(magics.CaptureRecords()).BaseDamage);
        Assert.Empty(session.World.ObjectScripts);
        Assert.Equal(0, session.World.RoleLiveState!.Roles[1].Attack);
    }

    [Fact]
    public void Auto_replays_both_items_in_one_tick_then_runs_its_own_next_instruction_only_once()
    {
        var cash = new CashLiveState(300);
        var magics = new BattleMagicTable([new BattleMagicRecord(31, 99)]);
        var session = CreateSession(cash, magics, auto: true);
        Assert.Null(Record.Exception(() => { session.Update(100); }));
        var world = session.World;
        Assert.Equal([0, 1], world.PartyRoles.ToArray());
        Assert.Equal(2, world.Objects[0].AutoEntry);
        Assert.Equal(6, world.ObjectScripts[(1, 1)]);
        Assert.Equal(8, world.ObjectScripts[(2, 1)]);
        Assert.Equal(120, Assert.Single(magics.CaptureRecords()).BaseDamage);
        Assert.Equal(7u, cash.Cash);
        Assert.Equal(0, world.RoleLiveState!.Roles[1].Attack);
        session.Update(200);
        session.Update(300);
        Assert.Equal(3, world.Objects[0].AutoEntry);
        Assert.Equal(3, world.RoleLiveState.Roles[1].Attack);
        Assert.Equal(7u, cash.Cash);
        Assert.False(session.BlocksSceneUpdates);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Wear_poison_runs_cash_magic_with_the_same_replay_bindings(bool hasMagicTable)
    {
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var cash = new CashLiveState(300);
        var magics = new BattleMagicTable([new BattleMagicRecord(31, 99)]);
        var poisons = new PartyPoisonState([0], [Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray()],
            new Dictionary<int, int> { [4] = 99 });
        var session = CreateSession(cash, hasMagicTable ? magics : null, poisons: poisons, random: random);
        var script = session.CreateScriptSession();
        if (!hasMagicTable)
        {
            var error = Assert.Throws<InvalidDataException>(() => script.StartAtAddress(1, 1));
            Assert.Contains("@0004: setMagicBaseDamageByCash requires a magic table", error.Message);
            // 0029 installs the poison before the immediate script starts.
            Assert.Equal(new PoisonSlot(4, 4), poisons.Slots(1)[0]);
            Assert.Equal(300u, cash.Cash);
            Assert.Empty(session.World.ObjectScripts);
            Assert.Equal(0, session.World.RoleLiveState!.Roles[1].Attack);
            return;
        }

        script.StartAtAddress(1, 1);
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.Equal(new PoisonSlot(4, 6), poisons.Slots(1)[0]);
        Assert.Equal(120, Assert.Single(magics.CaptureRecords()).BaseDamage);
        Assert.Equal(7u, cash.Cash);
        Assert.Equal(11, session.World.ObjectScripts[(1, 1)]);
        Assert.Equal(8, session.World.ObjectScripts[(2, 1)]);
        Assert.Equal(3, session.World.RoleLiveState!.Roles[1].Attack);
    }

    private static DynamicEventSession CreateSession(CashLiveState? cash, BattleMagicTable? magics, bool auto = false,
        PartyPoisonState? poisons = null, IBattleRandom? random = null)
    {
        var campaign = CampaignFixture.Definition();
        if (auto)
        {
            var scenes = campaign.Scenes.ToArray();
            scenes[0] = scenes[0] with { OnEnter = 0 };
            var actors = campaign.AllObjects.ToArray();
            actors[0] = actors[0] with { AutoEntry = 1 };
            campaign = campaign with { Scenes = scenes, AllObjects = actors };
        }
        var roles = campaign.InitialRoles.ToArray();
        roles[1] = roles[1] with { Equipment = [1, 2, 0, 0, 0, 0] };
        var game = DynamicEventWorld.CreateNewGame(campaign with { InitialRoles = roles });
        var objects = new RuntimeObjectUnionTable([
            new(0, ObjectUnionKind.Undetermined),
            new(1, ObjectUnionKind.Item, Item: new(0, 0, 0, poisons is null ? 4 : 9, 0, 0, 130)),
            new(2, ObjectUnionKind.Item, Item: new(0, 0, 0, 6, 0, 0, 130)),
            new(3, ObjectUnionKind.Magic, Magic: new(31, 0, 0, 0, 0)),
            new(4, ObjectUnionKind.Poison, Poison: new(99, 0, 4, 0))]);
        // 0075 adds role 1. The first item spends up to 5000, the next adds 7, the parent adds 3 attack.
        var events = TriggerEventCollection.Parse("""
            {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":12,"byteLength":96,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"files":["world"]}
            """, new Dictionary<string, string> { ["world"] = """
            {"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":[
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,0]}},
              {"label":"L0002","op":"incPlayerAttr","field":17,"delta":3,"roleOperand":2,"next":"L0003","source":{"index":2,"opcode":25,"operands":[17,3,2]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"setMagicBaseDamageByCash","magicId":3,"next":"L0005","source":{"index":4,"opcode":136,"operands":[3,0,0]}},
              {"label":"L0005","op":"end","mode":"advance","next":"L0006","source":{"index":5,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0006","op":"changeCash","amount":7,"to":"L0000","next":"L0007","source":{"index":6,"opcode":30,"operands":[7,0,0]}},
              {"label":"L0007","op":"end","mode":"advance","next":"L0008","source":{"index":7,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":"L0009","source":{"index":8,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0009","op":"applyPoisonToPlayer","scope":0,"objectId":4,"next":"L000A","source":{"index":9,"opcode":41,"operands":[0,4,0]}},
              {"label":"L000A","op":"end","mode":"advance","next":"L000B","source":{"index":10,"opcode":1,"operands":[0,0,0]}},
              {"label":"L000B","op":"end","mode":"keep","next":null,"source":{"index":11,"opcode":0,"operands":[0,0,0]}}
            ]}
            """ });
        return new DynamicEventSession(game.World, campaign.MinimalRules!, events, new DialogueLanguagePackage("en", []),
            random: random, cashLiveState: cash, equipmentState: BattleEquipmentState.CreateEmpty(),
            partyPoisons: poisons, objectTable: objects, magicTable: magics);
    }
}
