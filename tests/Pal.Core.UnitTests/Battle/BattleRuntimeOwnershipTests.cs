using System.Text.Json.Nodes;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.Tests;

public sealed class BattleRuntimeOwnershipTests
{
    [Fact]
    public void Won_battle_keeps_shared_wallet_unchanged_until_its_owned_result_is_merged()
    {
        var fixture = new EventFixture();
        fixture.Commands[1] = JsonNode.Parse("""
            {"label":"L0001","op":"startBattle","enemyTeamId":18,"isBoss":true,"lossTarget":null,"fleeTarget":null,"next":"L0002",
             "source":{"index":1,"opcode":7,"operands":[18,0,0]}}
            """);
        fixture.Commands[2] = JsonNode.Parse("""
            {"label":"L0002","op":"end","mode":"keep","next":"L0003",
             "source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            """);
        var role = new BattleRoleSnapshot(0, 1, 100, 100, 20, 20, new(0, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>
            {
                ["health"] = new(0, 1, 0), ["magic"] = new(0, 1, 0), ["attack"] = new(0, 1, 0),
                ["magicPower"] = new(0, 1, 0), ["defense"] = new(0, 1, 0),
                ["dexterity"] = new(0, 1, 0), ["flee"] = new(0, 1, 0)
            }, new int[6], new int[32], new int[9], 0, 1000, 0, 1000, 1000);
        var content = new TriggerBattleContent(role, new(0, 100, 100, 1000, 1000, 1000),
            new(Enumerable.Repeat(100, 100).ToArray(), []),
            new Dictionary<int, ClassicBattleEnemy> { [18] = new(7, 0, 1, 0, 0, 0, 1) { Cash = 7 } });
        var roles = new RoleLiveState([role]);
        var world = DynamicEventWorld.ForHost(new StaticSceneRules(new SceneMap(2, new uint[16384]), []),
            new StaticLeader(320, 320, 0, 0, 0, 3, new SceneSprite(17, [new SceneFrame(0, 20, 30)])),
            2, 0, 0, roles, [0]);
        var cash = new CashLiveState(123);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var trigger = TriggerScriptSession.ForSharedRoles(fixture.Load(), new DialogueLanguagePackage("zh-Hans", []),
            content, random, roles, world, cashLiveState: cash, equipmentState: BattleEquipmentState.Initialize(content),
            partyPoisons: new PartyPoisonState([0], [Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()],
                new Dictionary<int, int>()));
        trigger.StartAtAddress(1, 60);
        var request = trigger.PendingBattle!;
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.True(cash.Cash == 123, "Battle rewards must remain private until the owned result is merged.");
        Assert.True(trigger.AcknowledgeBattle(request.Id, request.Session.Result));
        Assert.Equal(130u, cash.Cash);
        Assert.False(trigger.AcknowledgeBattle(request.Id, request.Session.Result));
        Assert.Equal(130u, cash.Cash);
    }
}
