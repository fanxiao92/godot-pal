using System;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.Input;
using Pal.Game.Battle;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class WorldBattleTurnStartScriptTests
{
    [TestCase(9, 15, 7, true, Timeout = 20000)]
    [TestCase(12, 15, 47, false, Timeout = 20000)]
    [TestCase(0, 0, 0, false, Timeout = 20000)]
    public async Task Opening_gates_the_first_attack_and_only_publishes_the_owned_result(
        int first, int second, int cash, bool lose)
    {
        using var fixture = Campaign(first, second);
        using var host = Start(fixture);
        var main = host.Main;
        await host.AwaitUpdates(1);
        OpeningSample? opening = null;
        bool inconsistentRequest = false;
        // A round-zero loss can enter and leave battle between two test-runner frames.
        void Sample()
        {
            if (!main.WorldBattleActive) return;
            if (main.Dynamic?.Trigger is not { PendingBattle: { } request } trigger
                || !ReferenceEquals(main.WorldBattle, request.Session))
            {
                inconsistentRequest = true;
                return;
            }
            if (opening is not null)
            {
                inconsistentRequest |= !ReferenceEquals(opening.Trigger, trigger) || !ReferenceEquals(opening.Request, request);
                return;
            }
            var session = request.Session;
            opening = new(trigger, request, session, session.Current.Round, session.State.Cash, main.WorldCash!.Cash,
                session.RandomState, main.WorldBattlesCompleted, host.UpdateCount, Engine.GetProcessFrames());
        }

        main.UpdateCompleted += Sample;
        try
        {
            host.Tap(Key.Enter);
            await host.WaitFor(() => opening is not null, "story battle request");
            var sample = opening!;
            AssertThat(host.UpdateCount).IsEqual(sample.Update);
            AssertThat(Engine.GetProcessFrames() > sample.ProcessFrame).IsTrue();
            AssertThat(main.LogicalInput.HasEdge(LogicalKey.Confirm)).IsFalse();
            host.Tap(Key.Enter);
            var battle = sample.Session;
            AssertThat(sample.Round).IsEqual(0);
            AssertThat(sample.Completed).IsEqual(0);
            AssertThat(sample.Cash!.Value).IsEqual((uint)cash);
            AssertThat(sample.WorldCash).IsEqual(0u);
            AssertThat(sample.RandomState).IsEqual(sample.Request.Setup.RandomState);
            if (lose)
            {
                await CheckReturn(host, sample.Trigger, sample.Request, ClassicBattlePhase.Lost, 4, 7, 107);
                AssertThat(battle.Current.Round).IsEqual(0);
                AssertThat(battle.Events.Any(e => e.Kind == "action")).IsFalse();
                AssertThat(battle.Result!.ScriptOutcomes.Count).IsEqual(1);
            }
            else
            {
                await host.WaitFor(() => main.WorldBattleMode == StoryBattlePresentation.TargetMenu, "attack target");
                AssertThat(ReferenceEquals(main.WorldBattle, battle)).IsTrue();
                host.Tap(Key.Enter);
                await host.WaitFor(() => battle.Current.Round == 1, "first attack accepted");
                AssertThat(battle.Result is null).IsTrue();
                AssertThat(battle.Current.Phase).IsEqual(ClassicBattlePhase.Resolving);
            }
            AssertThat(inconsistentRequest).IsFalse();
            host.AssertHealthy();
        }
        finally { main.UpdateCompleted -= Sample; }
    }

    private sealed record OpeningSample(TriggerScriptSession Trigger, TriggerBattleRequest Request, BattleSession Session,
        int Round, uint? Cash, uint WorldCash, uint RandomState, int Completed, int Update, ulong ProcessFrame);

    // Both slots only advance their entry at opening. At the next turn, 8 writes loss,
    // 17 kills both enemies; the second slot adds cash and optionally changes the outcome.
    [TestCase(8, 14, 47, 147, 4, Timeout = 20000)]
    [TestCase(8, 24, 47, 247, 6, Timeout = 20000)]
    [TestCase(17, 20, 70, 170, 4, Timeout = 20000)]
    public async Task Later_turn_uses_both_slots_before_returning_to_the_final_story_branch(
        int first, int second, int resultCash, int worldCash, int branch)
    {
        using var fixture = Campaign(first, second);
        using var host = Start(fixture);
        await EnterBattle(host);
        var trigger = host.Main.Dynamic!.Trigger!;
        var request = trigger.PendingBattle!;
        var battle = request.Session;
        AssertThat(battle.Current.Round).IsEqual(0);
        AssertThat(battle.State.Cash!.Value).IsEqual(0u);
        host.Tap(Key.D);
        await host.WaitFor(() => battle.Current.Round == 1, "defend accepted");
        await CheckReturn(host, trigger, request, branch == 4 ? ClassicBattlePhase.Lost : ClassicBattlePhase.Escaped,
            branch, (uint)resultCash, (uint)worldCash);
        AssertThat(battle.Current.Round).IsEqual(1);
        AssertThat(battle.Result!.ScriptOutcomes.Select(s => s.ScriptAddress).ToArray())
            .ContainsExactly(first, second, first + 1, second + 1);
    }

    private static WorldBoundaryHost Start(SyntheticCampaignFixture fixture) => new(fixture.CreateConfiguration(
        language: "en", saveDirectory: $"user://battle-turn-start-{fixture.Guid}", battleSeed: 1));

    private static async Task EnterBattle(WorldBoundaryHost host)
    {
        await host.AwaitUpdates(1);
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.WorldBattleActive, "story battle request");
    }

    private static async Task CheckReturn(WorldBoundaryHost host, TriggerScriptSession trigger, TriggerBattleRequest request,
        ClassicBattlePhase outcome, int branch, uint resultCash, uint worldCash)
    {
        var main = host.Main;
        await host.WaitFor(() => !main.WorldBattleActive && main.WorldBattlesCompleted == 1
            && main.Dynamic?.Phase == DynamicEventPhase.Exploring, "world continuation");
        var battle = request.Session;
        var result = battle.Result!;
        AssertThat(battle.OwnsResult(result)).IsTrue();
        AssertThat(result.Outcome).IsEqual(outcome);
        AssertThat(result.BranchAddress).IsEqual(branch);
        AssertThat(result.State.Cash!.Value).IsEqual(resultCash);
        AssertThat(main.WorldCash!.Cash).IsEqual(worldCash);
        AssertThrown(() => battle.SelectAttack(0, 0)).IsInstanceOf<InvalidOperationException>();
        AssertThat(trigger.AcknowledgeBattle(request.Id, result)).IsFalse();
        int x = main.Exploration!.Leader.X;
        host.Press(Key.Right);
        await host.WaitFor(() => main.Exploration!.Leader.X > x, "movement after battle");
        host.Release(Key.Right);
        AssertThat(main.WorldBattlesCompleted).IsEqual(1);
        AssertThat(main.WorldCash.Cash).IsEqual(worldCash);
        host.AssertHealthy();
    }

    private static SyntheticCampaignFixture Campaign(int first, int second) => SyntheticCampaignFixture.Create()
        .WithEventObject1Trigger(1)
        .WithEnemies(enemies => enemies[0].Health = 1)
        .WithEnemyTeams(teams => teams[0].Enemies = [301, 302])
        .WithObjects(objects =>
        {
            objects.Add(new() { ObjectId = 301, View = "enemy", RawWords = [1, 0, first, 0, 0, 0, 0] });
            objects.Add(new() { ObjectId = 302, View = "enemy", RawWords = [1, 0, second, 0, 0, 0, 0] });
        })
        .WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":"L0004","isBoss":false,"fleeTarget":"L0006","next":"L0002","source":{"index":1,"opcode":7,"operands":[1,4,6]}},
              {"label":"L0002","op":"changeCash","amount":10,"to":"L0003","next":"L0003","source":{"index":2,"opcode":30,"operands":[10,3,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"changeCash","amount":100,"to":"L0005","next":"L0005","source":{"index":4,"opcode":30,"operands":[100,5,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":"L0006","source":{"index":5,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0006","op":"changeCash","amount":200,"to":"L0007","next":"L0007","source":{"index":6,"opcode":30,"operands":[200,7,0]}},
              {"label":"L0007","op":"end","mode":"keep","next":"L0008","source":{"index":7,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0008","op":"end","mode":"advance","next":"L0009","source":{"index":8,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0009","op":"changeCash","amount":7,"to":"L000A","next":"L000A","source":{"index":9,"opcode":30,"operands":[7,10,0]}},
              {"label":"L000A","op":"setBattleResult","result":1,"next":"L000B","source":{"index":10,"opcode":137,"operands":[1,0,0]}},
              {"label":"L000B","op":"end","mode":"keep","next":"L000C","source":{"index":11,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000C","op":"changeCash","amount":7,"to":"L000D","next":"L000D","source":{"index":12,"opcode":30,"operands":[7,13,0]}},
              {"label":"L000D","op":"end","mode":"keep","next":"L000E","source":{"index":13,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000E","op":"end","mode":"advance","next":"L000F","source":{"index":14,"opcode":1,"operands":[0,0,0]}},
              {"label":"L000F","op":"changeCash","amount":40,"to":"L0010","next":"L0010","source":{"index":15,"opcode":30,"operands":[40,16,0]}},
              {"label":"L0010","op":"end","mode":"keep","next":"L0011","source":{"index":16,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0011","op":"end","mode":"advance","next":"L0012","source":{"index":17,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0012","op":"inflictDamageToEnemy","scope":1,"damage":1,"next":"L0013","source":{"index":18,"opcode":33,"operands":[1,1,0]}},
              {"label":"L0013","op":"end","mode":"keep","next":"L0014","source":{"index":19,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0014","op":"end","mode":"advance","next":"L0015","source":{"index":20,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0015","op":"changeCash","amount":70,"to":"L0016","next":"L0016","source":{"index":21,"opcode":30,"operands":[70,22,0]}},
              {"label":"L0016","op":"setBattleResult","result":1,"next":"L0017","source":{"index":22,"opcode":137,"operands":[1,0,0]}},
              {"label":"L0017","op":"end","mode":"keep","next":"L0018","source":{"index":23,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0018","op":"end","mode":"advance","next":"L0019","source":{"index":24,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0019","op":"changeCash","amount":40,"to":"L001A","next":"L001A","source":{"index":25,"opcode":30,"operands":[40,26,0]}},
              {"label":"L001A","op":"setBattleResult","result":65535,"next":"L001B","source":{"index":26,"opcode":137,"operands":[65535,0,0]}},
              {"label":"L001B","op":"end","mode":"keep","next":null,"source":{"index":27,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
}
