using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Game.Battle;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class WorldBattleRoundEndPoisonTests
{
    [TestCase(1, true, false, Timeout = 30000)]
    [TestCase(20, true, false, Timeout = 30000)]
    [TestCase(20, true, true, Timeout = 30000)]
    [TestCase(20, false, false, Timeout = 30000)]
    public async Task Turn_start_dialogue_precedes_rescue_or_the_story_loss_branch(int hp, bool poisoned, bool revive)
    {
        using var fixture = Campaign(hp, poisoned, revive);
        var data = ResourceLoader.Load<PalCampaignData>(fixture.CampaignDataUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        AssertThat(data.ObjectVariant).IsEqual("win95");
        AssertThat(data.SourceSha256).IsEqual(fixture.SourceIdentity);
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en",
            saveDirectory: $"user://battle-poison-{fixture.Guid}", battleSeed: 1));
        var main = host.Main;
        await host.AwaitUpdates(1);
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.AttackMenu, "story battle command");
        var trigger = main.Dynamic!.Trigger!;
        var request = trigger.PendingBattle!;
        var battle = request.Session;
        AssertThat(battle.Current.Players.Single().Hp).IsEqual(hp);
        AssertThat(battle.State.Poisons.Single().Slots[0].ScriptEntry).IsEqual(poisoned ? 10 : 0);
        host.Tap(Key.D);
        await host.WaitFor(() => !main.WorldBattleActive || (main.WorldBattleMode == StoryBattlePresentation.HookDialogue
            && main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance), "turn-start dialogue or defeat");
        AssertThat(main.WorldBattleActive).IsTrue();
        var boundary = battle.Events.Single(e => e.Pause?.Category == BattlePauseCategory.RoundBoundary);
        int afterTick = poisoned ? 0 : hp;
        AssertThat(boundary.Combat.Players.Single().Hp).IsEqual(afterTick);
        AssertThat(boundary.State.Roles.Single(r => r.RoleId == 0).Hp).IsEqual(afterTick);
        AssertThat(boundary.State.Poisons.Single().Slots[0].ScriptEntry).IsEqual(poisoned ? 12 : 0);
        AssertThat(boundary.Combat.HidingTime).IsEqual(0);
        AssertThat(boundary.Combat.Enemies[0].Hp).IsEqual(1);
        AssertThat(boundary.Combat.ScriptBattleResult.HasValue).IsFalse();
        AssertThat(battle.Events.Count(e => e.Script?.Op == "changeHp")).IsEqual(poisoned ? 1 : 0);
        AssertThat(battle.PendingPause!.ScriptAddress).IsEqual(15);
        int receipt = battle.PendingPause.Sequence;
        AssertThat(battle.Result is null).IsTrue();
        AssertThat(battle.State.Cash!.Value).IsEqual(7u);
        AssertThat(main.WorldCash!.Cash).IsEqual(0u);
        AssertThat(main.RoleLiveState!.Roles[0].Hp).IsEqual(hp);
        AssertThat(main.WorldBattlesCompleted).IsEqual(0);
        host.Tap(Key.Enter);
        await host.WaitFor(() => !main.WorldBattleActive || main.WorldBattleMode == StoryBattlePresentation.AttackMenu,
            "dialogue released to commands or world");
        AssertThat(battle.Acknowledge(receipt)).IsFalse();
        bool survives = revive || !poisoned;
        AssertThat(main.WorldBattleActive).IsEqual(survives);
        if (survives)
        {
            AssertThat(battle.Current.Round).IsEqual(1);
            AssertThat(battle.Current.Players.Single().Hp).IsEqual(revive ? 1 : hp);
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.TargetMenu, "choose surviving enemy");
            host.Tap(Key.Enter);
        }
        await host.WaitFor(() => !main.WorldBattleActive && main.Dynamic?.Phase == DynamicEventPhase.Exploring,
            "battle result published to world");
        var result = battle.Result!;
        AssertThat(battle.OwnsResult(result)).IsTrue();
        AssertThat(result.Outcome).IsEqual(survives ? ClassicBattlePhase.Won : ClassicBattlePhase.Lost);
        AssertThat(result.BranchAddress).IsEqual(survives ? 3 : 5);
        AssertThat(battle.Current.Round).IsEqual(survives ? 2 : 1);
        AssertThat(result.State.Cash!.Value).IsEqual(7u);
        AssertThat(main.WorldCash.Cash).IsEqual(survives ? 17u : 107u);
        AssertThat(main.RoleLiveState.Roles[0].Hp).IsEqual(survives ? (revive ? 50 : 60) : 0);
        AssertThat(trigger.PartyPoisons!.Slots(0)[0].ScriptEntry).IsEqual(poisoned ? 12 : 0);
        AssertThat(trigger.AcknowledgeBattle(request.Id, result)).IsFalse();
        int x = main.Exploration!.Leader.X;
        host.Press(Key.Right);
        await host.WaitFor(() => main.Exploration.Leader.X > x, "move after battle");
        host.Release(Key.Right);
        AssertThat(main.WorldBattlesCompleted).IsEqual(1);
        host.AssertHealthy();
    }

    private const string Rescue = """{"label":"L0010","op":"incPlayerAttr","field":9,"delta":1,"roleOperand":1,"next":"L0011","source":{"index":16,"opcode":25,"operands":[9,1,1]}}""";
    private const string NoRescue = """{"label":"L0010","op":"end","mode":"keep","next":"L0011","source":{"index":16,"opcode":0,"operands":[0,0,0]}}""";

    private static SyntheticCampaignFixture Campaign(int hp, bool poisoned, bool revive) => SyntheticCampaignFixture.Create()
        .WithEventObject1Trigger(poisoned ? 1 : 2)
        .WithRoles(roles => roles[0].Hp = hp)
        .WithEnemies(enemies =>
        {
            enemies[0].Health = 1;
            enemies[0].Exp = enemies[0].Cash = 0;
            enemies[0].MagicId = 0xFFFF;
            enemies[0].MagicRate = 10;
        })
        .WithEnemyTeams(teams => teams[0].Enemies = [301])
        .WithObjects(objects =>
        {
            objects.Add(new() { ObjectId = 161, View = "poison", RawWords = [4, 0, 9, 0, 0, 0, 0] });
            objects.Add(new() { ObjectId = 301, View = "enemy", RawWords = [1, 0, 13, 0, 0, 0, 0] });
        })
        .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"applyPoisonToPlayer","scope":1,"objectId":161,"next":"L0002","source":{"index":1,"opcode":41,"operands":[1,161,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":"L0005","isBoss":false,"fleeTarget":"L0007","next":"L0003","source":{"index":2,"opcode":7,"operands":[1,5,7]}},
              {"label":"L0003","op":"changeCash","amount":10,"to":"L0004","next":"L0004","source":{"index":3,"opcode":30,"operands":[10,4,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"changeCash","amount":100,"to":"L0006","next":"L0006","source":{"index":5,"opcode":30,"operands":[100,6,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":"L0007","source":{"index":6,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0007","op":"changeCash","amount":200,"to":"L0008","next":"L0008","source":{"index":7,"opcode":30,"operands":[200,8,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":"L0009","source":{"index":8,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0009","op":"end","mode":"advance","next":"L000A","source":{"index":9,"opcode":1,"operands":[0,0,0]}},
              {"label":"L000A","op":"changeHp","scope":0,"amount":-25,"next":"L000B","source":{"index":10,"opcode":27,"operands":[0,65511,0]}},
              {"label":"L000B","op":"end","mode":"advance","next":"L000C","source":{"index":11,"opcode":1,"operands":[0,0,0]}},
              {"label":"L000C","op":"end","mode":"keep","next":"L000D","source":{"index":12,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000D","op":"end","mode":"advance","next":"L000E","source":{"index":13,"opcode":1,"operands":[0,0,0]}},
              {"label":"L000E","op":"changeCash","amount":7,"to":"L000F","next":"L000F","source":{"index":14,"opcode":30,"operands":[7,15,0]}},
              {"label":"L000F","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0010","source":{"index":15,"opcode":65535,"operands":[1,0,0]}},
              {{{(revive ? Rescue : NoRescue)}}},
              {"label":"L0011","op":"end","mode":"keep","next":null,"source":{"index":17,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
}
