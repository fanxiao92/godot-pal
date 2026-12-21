using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Game.Battle;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;
using static Pal.Game.Tests.WorldScriptWordSaveTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldScriptEquipmentHandoffTests
{
    [TestCase(0, 2, 1, 0, 1, Timeout = 25000)]
    [TestCase(160, 1, 1, 160, 0, Timeout = 25000)]
    [TestCase(160, 1, 2, 0, 0, Timeout = 25000)]
    public async Task Search_battle_return_and_cold_rematch_keep_actual_gear_and_stock(
        int initialCap, int stock, int cost, int remainingCap, int remainingStock)
    {
        using var fixture = Campaign(initialCap, stock, cost);
        string saves = $"user://battle-equipment-{Guid.NewGuid():N}";
        try
        {
            using (var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves, battleSeed: 1)))
            {
                await host.AwaitUpdates(1);
                var main = host.Main;
                var first = await SearchBattle(host, initialCap, stock);
                AssertThat(first.State.Roles[0].Level).IsEqual(100);
                host.Tap(Key.Enter);
                await host.AwaitUpdates(1);
                AssertThat(main.WorldBattleMode).IsEqual(StoryBattlePresentation.TargetMenu);
                host.Tap(Key.Enter);
                while (main.WorldBattleActive)
                {
                    if (main.WorldBattleMode == StoryBattlePresentation.Settlement) host.Tap(Key.Enter);
                    await host.AwaitUpdates(1);
                }
                await host.WaitFor(() => !main.Dynamic!.BlocksSceneUpdates, "exploration after victory");
                AssertThat(first.Result!.Outcome).IsEqual(ClassicBattlePhase.Won);
                AssertThat(first.Result.State.Equipment.Items[0][0]).IsEqual(remainingCap);
                AssertThat(BattleEquipmentState.FromSnapshot(first.Result.State.Equipment).PoisonResistanceBonus(0)).IsEqual(0);
                AssertThat(main.RoleLiveState!.Roles[0].Level).IsEqual(99);
                AssertThat(main.RoleLiveState.Roles[0].Equipment[0]).IsEqual(remainingCap);
                AssertThat(main.WorldInventory!.GetAmount(160)).IsEqual(remainingStock);
                AssertThat(main.Dynamic!.World.Objects[0].TriggerEntry).IsEqual(7);
                var saved = await Save(host, fixture);
                AssertThat(saved.PartyRoleIds.ToArray()).ContainsExactly(0);
                AssertThat(saved.Roles[0].Equipment[0]).IsEqual(remainingCap);
                AssertThat(saved.Inventory.Where(s => s.ItemId == 160).Sum(s => s.Amount)).IsEqual(remainingStock);
                host.AssertHealthy();
            }

            using var cold = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves, titleMenu: true, battleSeed: 1));
            await LoadFromTitle(cold);
            AssertThat(cold.Main.Dynamic!.World.PartyRoles.ToArray()).ContainsExactly(0);
            AssertThat(cold.Main.RoleLiveState!.Roles[0].Equipment[0]).IsEqual(remainingCap);
            AssertThat(cold.Main.WorldInventory!.GetAmount(160)).IsEqual(remainingStock);
            var next = await SearchBattle(cold, remainingCap, remainingStock);
            AssertThat(next.State.Roles[0].Level).IsEqual(99);
            cold.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    private static async Task<BattleSession> SearchBattle(WorldBoundaryHost host, int cap, int stock)
    {
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu,
            "search reaches battle input");
        var battle = host.Main.WorldBattle!;
        var hooks = host.Main.Dynamic!.World.ObjectScripts;
        for (int role = 0; role < 6; role++)
        {
            AssertThat(hooks[(36 + role, 0)]).IsEqual(0);
            AssertThat(hooks[(36 + role, 1)]).IsEqual(0);
        }
        var state = battle.State;
        AssertThat(state.Roles[0].Equipment[0]).IsEqual(cap);
        AssertThat(state.Equipment.Items[0][0]).IsEqual(cap);
        AssertThat(state.Inventory!.Where(s => s.ItemId == 160).Sum(s => s.Amount)).IsEqual(stock);
        AssertThat(battle.Current.Players[0].Attack).IsEqual(cap == 0 ? 90 : 115);
        AssertThat(state.Roles[0].PoisonResistance).IsEqual(40);
        AssertThat(BattleEquipmentState.FromSnapshot(state.Equipment).PoisonResistanceBonus(0)).IsEqual(0);
        return battle;
    }

    private static SyntheticCampaignFixture Campaign(int cap, int stock, int cost) => SyntheticCampaignFixture.Create()
        .WithEventObject1Trigger(1)
        .WithRoles(roles =>
        {
            roles[0].Equipment[0] = 160;
            foreach (var role in roles) role.NameWord = 36 + role.RoleId;
        })
        .WithWords("en", words =>
        {
            words[160] = "Cap";
            for (int role = 0; role < 6; role++) words[36 + role] = ((char)('A' + role)).ToString();
        })
        .WithObjects(objects =>
        {
            for (int role = 0; role < 6; role++)
                objects.Add(new() { ObjectId = 36 + role, View = "player", RawWords = new int[7] });
            objects.Add(new() { ObjectId = 160, View = "item", RawWords = [0, 0, 0, 9, 0, 0, 66] });
            objects.Add(new() { ObjectId = 301, View = "enemy", RawWords = [1, 0, 0, 0, 12, 0, 0] });
        })
        .WithEnemyTeams(teams => teams[0].Enemies = [301])
        .WithEnemies(enemies => enemies[0].Dexterity = 200)
        .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"addItem","itemId":160,"count":{{{stock}}},"next":"L0002","source":{"index":1,"opcode":31,"operands":[160,{{{stock}}},0]}},
              {"label":"L0002","op":"setPlayerStat","field":11,"value":{{{cap}}},"roleOperand":1,"next":"L0003","source":{"index":2,"opcode":26,"operands":[11,{{{cap}}},1]}},
              {"label":"L0003","op":"setPlayerStat","field":22,"value":40,"roleOperand":1,"next":"L0004","source":{"index":3,"opcode":26,"operands":[22,40,1]}},
              {"label":"L0004","op":"setPlayerStat","field":6,"value":100,"roleOperand":1,"next":"L0005","source":{"index":4,"opcode":26,"operands":[6,100,1]}},
              {"label":"L0005","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0006","source":{"index":5,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0006","op":"end","mode":"advance","next":"L0007","source":{"index":6,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0007","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0008","source":{"index":7,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":"L0009","source":{"index":8,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0009","op":"equipItem","equipPartWord":11,"itemId":160,"next":"L000A","source":{"index":9,"opcode":24,"operands":[11,160,0]}},
              {"label":"L000A","op":"setExtraAttr","equipPartWord":11,"field":17,"value":25,"next":"L000B","source":{"index":10,"opcode":23,"operands":[11,17,25]}},
              {"label":"L000B","op":"end","mode":"keep","next":"L000C","source":{"index":11,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000C","op":"removeItem","itemId":160,"count":{{{cost}}},"shortageTarget":null,"next":"L000D","source":{"index":12,"opcode":32,"operands":[160,{{{cost}}},0]}},
              {"label":"L000D","op":"boostStat","field":22,"percent":50,"roleOperand":1,"next":"L000E","source":{"index":13,"opcode":48,"operands":[22,50,1]}},
              {"label":"L000E","op":"end","mode":"keep","next":null,"source":{"index":14,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
}
