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

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldSetPartyEquipmentTests
{
    [TestCase(0, 19, 0, 7, Timeout = 25000)]
    [TestCase(300, 19, 120, 7, Timeout = 25000)]
    [TestCase(300, 17, 120, 8, Timeout = 25000)]
    public async Task Search_changes_party_then_the_next_search_projects_the_replay_into_battle(
        int initial, int secondEntry, int damage, int battleCash)
    {
        using var fixture = CreateCampaign(initial, secondEntry);
        string saves = $"user://world-set-party-equipment-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: saves, battleSeed: 0));
            await host.AwaitUpdates(1);
            var main = host.Main;
            var session = main.Dynamic!;
            var actor = session.World.Objects.Single(o => o.Id == 1);
            AssertThat(session.World.PartyRoles.ToArray()).ContainsExactly(0);
            host.Tap(Key.Enter);
            await host.WaitFor(() => actor.TriggerEntry == 7 && !session.BlocksSceneUpdates, "party change returns control");
            AssertThat(session.World.PartyRoles.ToArray()).ContainsExactly(0, 1);
            AssertThat(session.World.ObjectScripts[(160, 1)]).IsEqual(16);
            AssertThat(session.World.ObjectScripts[(161, 1)]).IsEqual(21);
            AssertThat(main.WorldCash!.Cash).IsEqual(7u);
            AssertThat(main.RoleLiveState!.Roles[1].Attack).IsEqual(90);
            AssertThat(main.RoleLiveState.Roles[1].Statuses[7]).IsEqual(1200);
            AssertThat(main.WorldBattleActive).IsFalse();

            // Seed 0: 78 skips the extra coin; if item 161 drew first, 32 awards it.
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "next search reaches battle input");
            var battle = main.WorldBattle!;
            AssertThat(battle.State.Cash!.Value).IsEqual((uint)battleCash);
            AssertThat(battle.State.MagicDamage.Single(m => m.MagicNumber == 30).BaseDamage).IsEqual(damage);
            var player = battle.Current.Players.Single(p => p.RoleId == 1);
            AssertThat(player.Attack).IsEqual(115);
            AssertThat(player.Statuses[7]).IsEqual(1200);
            host.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    private static SyntheticCampaignFixture CreateCampaign(int initial, int secondEntry) => SyntheticCampaignFixture.Create()
        .WithObjects(objects =>
        {
            objects.Add(new() { ObjectId = 160, View = "item", RawWords = [0, 0, 0, 1, 0, 0, 130] });
            objects.Add(new() { ObjectId = 161, View = "item", RawWords = [0, 0, 0, 1, 0, 0, 130] });
            objects.Add(new() { ObjectId = 300, View = "magic", RawWords = [30, 0, 0, 0, 0, 0, 10] });
        })
        .WithMagics(magics => magics.Add(new() { MagicId = 30, BaseDamage = 99, Type = (int)BattleMagicType.Normal }))
        .WithWords("en", words => { words[160] = "Cap"; words[161] = "Ring"; words[300] = "Spell"; })
        .WithRoles(roles => { roles[1].Equipment[0] = 160; roles[1].Equipment[1] = 161; })
        .WithEventObject1Trigger(2)
        // Keep startup inert. Only the first search arms the two scripts and changes the party.
        .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"end","mode":"keep","next":"L0002","source":{"index":1,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0002","op":"changeCash","amount":{{{initial}}},"to":"L0000","next":"L0003","source":{"index":2,"opcode":30,"operands":[{{{initial}}},0,0]}},
              {"label":"L0003","op":"setObjectScript","objectId":160,"value":11,"slotIndex":1,"next":"L0004","source":{"index":3,"opcode":144,"operands":[160,11,1]}},
              {"label":"L0004","op":"setObjectScript","objectId":161,"value":{{{secondEntry}}},"slotIndex":1,"next":"L0005","source":{"index":4,"opcode":144,"operands":[161,{{{secondEntry}}},1]}},
              {"label":"L0005","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0006","source":{"index":5,"opcode":117,"operands":[1,2,0]}},
              {"label":"L0006","op":"end","mode":"advance","next":"L0007","source":{"index":6,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0007","op":"randomJump","rate":50,"to":"L0009","next":"L0008","source":{"index":7,"opcode":6,"operands":[50,9,0]}},
              {"label":"L0008","op":"changeCash","amount":1,"to":"L0000","next":"L0009","source":{"index":8,"opcode":30,"operands":[1,0,0]}},
              {"label":"L0009","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L000A","source":{"index":9,"opcode":7,"operands":[1,0,0]}},
              {"label":"L000A","op":"end","mode":"keep","next":"L000B","source":{"index":10,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000B","op":"setMagicBaseDamageByCash","magicId":300,"next":"L000C","source":{"index":11,"opcode":136,"operands":[300,0,0]}},
              {"label":"L000C","op":"equipItem","equipPartWord":11,"itemId":160,"next":"L000D","source":{"index":12,"opcode":24,"operands":[11,160,0]}},
              {"label":"L000D","op":"setPlayerStat","field":17,"value":25,"roleOperand":0,"next":"L000E","source":{"index":13,"opcode":26,"operands":[17,25,0]}},
              {"label":"L000E","op":"setStatusPlayer","status":7,"rounds":1200,"next":"L000F","source":{"index":14,"opcode":45,"operands":[7,1200,0]}},
              {"label":"L000F","op":"end","mode":"advance","next":"L0010","source":{"index":15,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0010","op":"end","mode":"keep","next":"L0011","source":{"index":16,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0011","op":"randomJump","rate":50,"to":"L0013","next":"L0012","source":{"index":17,"opcode":6,"operands":[50,19,0]}},
              {"label":"L0012","op":"changeCash","amount":50,"to":"L0000","next":"L0013","source":{"index":18,"opcode":30,"operands":[50,0,0]}},
              {"label":"L0013","op":"changeCash","amount":7,"to":"L0000","next":"L0014","source":{"index":19,"opcode":30,"operands":[7,0,0]}},
              {"label":"L0014","op":"end","mode":"advance","next":"L0015","source":{"index":20,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0015","op":"end","mode":"keep","next":null,"source":{"index":21,"opcode":0,"operands":[0,0,0]}}
            ]
            """)
        .Build();
}
