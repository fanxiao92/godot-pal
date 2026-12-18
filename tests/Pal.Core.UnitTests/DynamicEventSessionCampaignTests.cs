using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Save;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests;

public class DynamicEventSessionCampaignTests
{
    private sealed class FixedRandom(int value = 1) : IBattleRandom
    {
        public int NextInclusive(int from, int to) => Math.Clamp(value, from, to);
        public float NextInclusive(float from, float to) => Math.Clamp(value, from, to);
    }

    private static (CampaignWorldDefinition Campaign, StaticSceneRules Rules, TriggerBattleContent BattleContent) BuildSixRoleCampaign()
    {
        var sprite = new SceneSprite(1, Enumerable.Range(0, 4).Select(f => new SceneFrame(f, 16, 24)));
        var roles = Enumerable.Range(0, 6).Select(r =>
        {
            var exp = new BattleExperienceSnapshot(0, 1, 0);
            var hidden = PlayerSaveContract.HiddenExperienceTrackNames.ToDictionary(k => k, _ => exp, StringComparer.Ordinal);
            return new BattleRoleSnapshot(
                r, 1, 100, 100, 50, 50, exp, hidden,
                new int[6], new int[32], new int[9], 0,
                Attack: 80 + r * 5, MagicPower: 20, Defense: 20, Dexterity: 40, FleeRate: 90);
        }).ToArray();

        var players = roles.Select(r => new ClassicBattlePlayer(r.RoleId, r.Hp, r.MaxHp, r.Attack, r.Defense, r.Dexterity)
        {
            Equipment = r.Equipment,
            Statuses = r.Statuses,
            MagicPower = r.MagicPower,
            FleeRate = r.FleeRate,
        }).ToArray();

        var levelTable = Enumerable.Range(0, 100).Select(i => i * 100).ToArray();
        var growth = roles.ToDictionary(r => r.RoleId, _ => new ClassicBattleGrowthData(levelTable, []));

        var weakEnemy = new ClassicBattleEnemy(1, 1, 10, 5, 1, 1, 0) { Experience = 50, Cash = 120 };
        var teams = new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [1] = [weakEnemy] };

        var shopObjects = new[] { new BattleShopObjectBinding(101, 50, true, 0) };
        var stores = new[] { new BattleShopStoreBinding(1, [101]) };

        var battleContent = new TriggerBattleContent(
            roles, players, growth, teams,
            panelDeclaredRoles: roles.Select(r => r.RoleId).ToArray(),
            shopObjects: shopObjects, stores: stores,
            allowFullRoster: true);

        var obj1 = new SceneObject(1, 144, 120, 1, 0, 0, 1, 1, 0, 0, sprite) { TriggerMode = 1, TriggerEntry = 1 };
        var obj2 = new SceneObject(2, 224, 160, 2, 0, 0, 1, 1, 0, 0, sprite) { TriggerMode = 1, TriggerEntry = 0 };
        var scene = new CampaignSceneDefinition(1, 1, 0, 0, 0, 2);
        var campaign = new CampaignWorldDefinition([scene], [obj1, obj2], roles, sprite);

        var map = new SceneMap(1, new uint[64 * 128 * 2], [new SceneFrame(0, 32, 15)]);
        var rules = new StaticSceneRules(map, [obj1, obj2]);
        return (campaign, rules, battleContent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullRosterBattleContent_ProjectsDynamicPartyFromWorldAndResumesAfterWin(bool storyAuto)
    {
        var (campaign, rules, battleContent) = BuildSixRoleCampaign();
        var newGame = DynamicEventWorld.CreateNewGame(campaign);
        var world = newGame.World;
        var equipment = BattleEquipmentState.Initialize(
            newGame.RoleLiveState.Roles.Keys.Order().Select(id => newGame.RoleLiveState.Roles[id].Equipment).ToArray(),
            new Dictionary<int, BattleEquipmentObject>());
        var poisons = new PartyPoisonState(
            world.PartyRoles,
            world.PartyRoles.Select(_ => (IReadOnlyList<PoisonSlot>)Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()).ToArray(),
            new Dictionary<int, int>());

        // L0001: setParty [1, 4] (roles 0 and 3)
        // L0002: startBattle team=1, boss=false, loss=null, flee=L0005
        // L0003: setObjectState obj=2, state=0 (post-win marker)
        // L0004: end keep
        // L0005: setObjectState obj=2, state=9 (flee marker)
        // L0006: end keep
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":1,"roleId1":4,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,4,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":false,"fleeTarget":"L0005","next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,5]}},
              {"label":"L0003","op":"setState","eventObjectId":2,"state":0,"next":"L0004","source":{"index":3,"opcode":73,"operands":[2,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"setState","eventObjectId":2,"state":9,"next":"L0006","source":{"index":5,"opcode":73,"operands":[2,9,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        var events = TriggerEventCollection.Parse(
            """{"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":7,"byteLength":56,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"files":["world"]}""",
            new Dictionary<string, string> { ["world"] = $$"""{"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":{{commandsJson}}}""" });
        var language = new DialogueLanguagePackage("zh-Hans", []);
        using var random = OriginalBattleRandom.FromState(0x12345678);

        var session = new DynamicEventSession(
            world, rules, events, language, random,
            newGame.CashLiveState, newGame.InventoryLiveState, equipment, poisons,
            objectTable: null, storeZeroItems: [201, 202], battleContent: battleContent);

        Assert.Equal(0u, newGame.CashLiveState.Cash);
        // Clear initial EnteringScene tick
        session.Update(100);
        // Trigger search on Obj 1
        session.PressSearch();
        session.Update(200);
        Assert.NotNull(session.PendingTrigger);

        world.AutoBattle = storyAuto;
        var trigger = session.StartTrigger(session.PendingTrigger!.Id);
        Assert.Equal(TriggerScriptPhase.WaitingForBattle, trigger.Phase);
        Assert.Equal([0, 3], world.PartyRoles.ToArray());

        var req = trigger.PendingBattle!;
        Assert.Equal(2, req.Session.Current.Players.Count);
        Assert.Equal(0, req.Session.Current.Players[0].RoleId);
        Assert.Equal(3, req.Session.Current.Players[1].RoleId);

        Assert.Equal(storyAuto, req.Session.Current.AutoBattle);
        if (!storyAuto)
        {
            Assert.Equal(ClassicBattlePhase.Selecting, req.Session.Current.Phase);
            req.Session.SelectAttack(0, 0);
            req.Session.SelectAttack(1, 0);
        }
        Assert.Equal(ClassicBattlePhase.Resolving, req.Session.Current.Phase);
        Assert.All(req.Session.Current.Players, player => Assert.Equal(0, player.SelectedEnemySlot));
        Assert.True(req.Session.Advance());

        Assert.NotNull(req.Session.Result);
        Assert.Equal(ClassicBattlePhase.Won, req.Session.Result!.Outcome);
        Assert.Equal(0u, newGame.CashLiveState.Cash);
        Assert.Equal(120u, req.Session.Result.State.Cash);

        Assert.False(trigger.AcknowledgeBattle(Guid.NewGuid(), req.Session.Result));
        Assert.Equal(storyAuto, world.AutoBattle);
        Assert.True(trigger.AcknowledgeBattle(req.Id, req.Session.Result));
        Assert.False(world.AutoBattle);
        Assert.Equal(120u, newGame.CashLiveState.Cash);
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Equal(0, world.AllObjects.Single(o => o.Id == 2).State);
    }

    [Fact]
    public void DynamicEventSession_Alchemy0x0034_UsesInjectedStoreZeroItems()
    {
        var (campaign, rules, battleContent) = BuildSixRoleCampaign();
        var newGame = DynamicEventWorld.CreateNewGame(campaign);
        var world = newGame.World;
        world.CollectValue = 5;

        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"transformCollectedEnemies","to":"L0003","next":"L0002","source":{"index":1,"opcode":52,"operands":[3,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"setState","eventObjectId":2,"state":9,"next":"L0004","source":{"index":3,"opcode":73,"operands":[2,9,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        var events = TriggerEventCollection.Parse(
            """{"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":5,"byteLength":40,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"files":["world"]}""",
            new Dictionary<string, string> { ["world"] = $$"""{"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":{{commandsJson}}}""" });
        var language = new DialogueLanguagePackage("zh-Hans", []);
        var random = new FixedRandom(2); // draw = 2 -> index 1 -> item 202

        var session = new DynamicEventSession(
            world, rules, events, language, random,
            newGame.CashLiveState, newGame.InventoryLiveState,
            storeZeroItems: [201, 202, 203], battleContent: battleContent);

        session.Update(100);
        session.PressSearch();
        session.Update(200);
        var trigger = session.StartTrigger(session.PendingTrigger!.Id);

        Assert.Equal(TriggerScriptPhase.WaitingForTransition, trigger.Phase);
        var popup = Assert.IsType<TriggerTransitionRequest>(trigger.PendingTransition);
        Assert.Equal(("showCollectedItem", 202), (popup.Kind, popup.Parameter));
        Assert.Equal(1, newGame.InventoryLiveState.GetAmount(202));
        Assert.False(trigger.AcknowledgeTransition(Guid.NewGuid()));
        Assert.True(trigger.AcknowledgeTransition(popup.Id));
        Assert.False(trigger.AcknowledgeTransition(popup.Id));
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Equal(3, world.CollectValue);
        Assert.Equal(202, trigger.LastTransformedItemId);
        Assert.Equal(1, newGame.InventoryLiveState.GetAmount(202));
        Assert.Equal(2, world.AllObjects.Single(o => o.Id == 2).State); // did NOT jump to failure branch L0003
    }
}
