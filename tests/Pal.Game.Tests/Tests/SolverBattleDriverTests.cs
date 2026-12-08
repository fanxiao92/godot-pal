using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.BattleSolver;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Game.Battle;
using Pal.Game.Tests.E2E;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class SolverBattleDriverTests
{
    [TestCase(Timeout = 60000)]
    public async Task Battle_driver_does_not_advance_a_plain_display_without_a_verified_owner()
    {
        using var fixture = new AuthoredStoryFixture("Win");
        using var host = new DriverHost(GameSceneConfiguration.FromArguments("--story-profile", fixture.StoryUri,
            "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "1"));
        await host.Tap(Key.Enter);
        await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
        var owner = host.Main.Dialogue!.Session!;
        var display = owner.PendingDisplay;
        AssertThat(display).IsNotNull();
        AssertThat(owner.PendingBattle).IsNull();
        int keysBefore = host.Keys.Count, updatesBefore = host.Updates;
        string artifacts = NewArtifacts("unverified-dialogue-owner");
        await host.Driver(artifacts).RunPolicyAsync(new ScriptedYamlPolicy("unverified-dialogue", [new YamlScenarioStep
        {
            Action = "battle_attack_rounds", TimeoutMs = 15000, BattleTimeoutMs = 15000,
            Condition = $"updates >= {updatesBefore + 2}"
        }]), "unverified-dialogue", "single", "preserve other display", Time.GetTicksMsec() + 15000UL, maxSteps: 2);
        AssertThat(host.Updates >= updatesBefore + 2).IsTrue();
        AssertThat(host.Keys.Count).IsEqual(keysBefore);
        AssertThat(ReferenceEquals(owner.PendingDisplay, display)).IsTrue();
        AssertThat(display!.Display.Current.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
        AssertThat(owner.Phase).IsEqual(TriggerScriptPhase.WaitingForDisplay);
        AssertThat(Directory.GetFiles(artifacts, "solve-report.json", SearchOption.AllDirectories).Length).IsEqual(0);
    }

    [TestCase(Timeout = 60000)]
    public async Task Owned_battle_completion_advances_its_plain_dialogue_before_returning_to_exploration()
    {
        using var fixture = new AuthoredStoryFixture("Win");
        using var host = new DriverHost(GameSceneConfiguration.FromArguments("--story-profile", fixture.StoryUri,
            "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "1"));
        await host.Tap(Key.Enter);
        await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
        await host.Tap(Key.Enter);
        await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
        var owner = host.Main.Dialogue!.Session!;
        var request = owner.PendingBattle!;
        int? keysAtOwned = null;
        int waitingUpdates = 0;
        bool inputDeliveredAtUpdate = false;
        void SampleCompletedUpdate()
        {
            if (ReferenceEquals(owner.PendingBattle, request) || ReferenceEquals(host.Main.StoryBattle, request.Session)) return;
            keysAtOwned ??= host.Keys.Count;
            if (owner.PendingDisplay?.Display.Current.Phase != DialogueDisplayPhase.WaitingForAdvance) return;
            waitingUpdates++;
            inputDeliveredAtUpdate = host.Keys.Skip(keysAtOwned.Value).Contains(Key.Enter);
        }
        void AssertDriverFrame()
        {
            if (waitingUpdates >= 2)
                AssertThat(inputDeliveredAtUpdate)
                    .OverrideFailureMessage("The verified battle's own ordinary WaitingForAdvance display must receive Enter after the observed update.")
                    .IsTrue();
        }
        string artifacts = NewArtifacts("owned-dialogue-egress");
        host.Main.UpdateCompleted += SampleCompletedUpdate;
        try
        {
            await host.Driver(artifacts, AssertDriverFrame).RunPolicyAsync(new ScriptedYamlPolicy("owned-dialogue", [new YamlScenarioStep
            {
                Action = "battle_attack_rounds", BattleGoal = "win", TimeoutMs = 15000, BattleTimeoutMs = 15000,
                Condition = "battle.active == false && dialogue.active == false && interaction.phase == Exploring"
            }]), "owned-dialogue", "single", "return to exploration", Time.GetTicksMsec() + 15000UL, maxSteps: 2);
        }
        finally { host.Main.UpdateCompleted -= SampleCompletedUpdate; }
        AssertThat(keysAtOwned.HasValue).IsTrue();
        AssertThat(host.Keys.Skip(keysAtOwned.Value).Contains(Key.Enter)).IsTrue();
        AssertThat(owner.PendingBattle).IsNull();
        AssertThat(owner.PendingDisplay).IsNull();
        AssertThat(host.Main.StoryBattle).IsNull();
        AssertThat(host.Main.Interaction!.Phase).IsEqual(NpcInteractionPhase.Exploring);
        AssertThat(request.Session.OwnsResult(request.Session.Result!)).IsTrue();
        AssertThat(request.Session.Result!.Outcome).IsEqual(ClassicBattlePhase.Won);
        string actualPath = Directory.GetFiles(artifacts, "actual-result.json", SearchOption.AllDirectories).Single();
        string expectedPath = Directory.GetFiles(artifacts, "expected-result.json", SearchOption.AllDirectories).Single();
        AssertThat(File.ReadAllText(actualPath)).IsEqual(File.ReadAllText(expectedPath));
        using var verification = JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(artifacts, "replay-verification.json", SearchOption.AllDirectories).Single()));
        AssertThat(verification.RootElement.GetProperty("Passed").GetBoolean()).IsTrue();
    }

    [TestCase(false, Timeout = 60000)]
    [TestCase(true, Timeout = 60000)]
    public async Task Completed_round_control_waits_for_final_feedback_and_resumes_on_the_next_real_update(bool world)
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var storyFixture = world ? null : new AuthoredStoryFixture("Win", enemyHp: 30000);
        using var worldFixture = world ? new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(1, commands) : null;
        var main = new Main();
        main.Configure(world
            ? GameSceneConfiguration.FromArguments("--world-manifest", worldFixture!.ManifestUri,
                "--campaign-data", worldFixture.CampaignDataUri, "--battle-seed", "1")
            : GameSceneConfiguration.FromArguments("--story-profile", storyFixture!.StoryUri,
                "--battle-visual-profile", storyFixture.VisualUri, "--battle-seed", "1"));
        using var runner = ISceneRunner.Load(main, autoFree: true);
        StoryBattlePresentation? Mode() => world ? main.WorldBattleMode : main.StoryBattleMode;
        async Task Frame() { await runner.AwaitIdleFrame(); }
        async Task Tap(Key key)
        {
            runner.SimulateKeyPress(key); await Frame();
            runner.SimulateKeyRelease(key); await Frame();
        }
        async Task Wait(Func<bool> condition)
        {
            bool matched = false;
            void Sample() { if (condition()) matched = true; }
            main.UpdateCompleted += Sample;
            try
            {
                for (int frame = 0; frame < 240 && !matched; frame++)
                { AssertThat(main.Failure).IsNull(); await Frame(); }
                AssertThat(matched).IsTrue();
            }
            finally { main.UpdateCompleted -= Sample; }
        }
        if (world) await Wait(() => main.Dynamic is { Phase: DynamicEventPhase.Exploring });
        await Tap(Key.Enter);
        if (!world)
        {
            await Wait(() => main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
            await Tap(Key.Enter);
        }
        await Wait(() => Mode() == StoryBattlePresentation.AttackMenu);
        var request = world ? main.Dynamic!.Trigger!.PendingBattle! : main.Dialogue!.Session!.PendingBattle!;
        var session = request.Session;
        bool finalFeedback = false, controlObserved = false, resumed = false;
        int controlSequence = 0, actionSequence = 0;
        uint controlFrame = 0, resumedFrame = 0;
        StoryBattlePresentation? resumedMode = null;
        void Observe()
        {
            if (session.PendingPause is { Kind: "roundBoundary" } pause)
            {
                finalFeedback |= Mode() == StoryBattlePresentation.Feedback;
                if (Mode()?.ToString() != "RoundBoundary") return;
                controlObserved = true;
                controlSequence = pause.Sequence;
                controlFrame = session.State.Script.FrameNumber;
                actionSequence = session.Events.Last(item => item.Kind == "action").Sequence;
            }
            else if (controlObserved && !resumed)
            {
                resumed = true;
                resumedFrame = session.State.Script.FrameNumber;
                resumedMode = Mode();
            }
        }
        main.UpdateCompleted += Observe;
        try
        {
            await Tap(Key.D);
            for (int frame = 0; frame < 240 && !resumed && main.Failure is null; frame++) await Frame();
            AssertThat(main.Failure).OverrideFailureMessage(
                "A completed round must expose a pure control boundary after final feedback, without treating it as script content.").IsNull();
            AssertThat(finalFeedback).IsTrue();
            AssertThat(controlObserved).OverrideFailureMessage(
                "The completed-round control must survive an UpdateCompleted before the next real update acknowledges it.").IsTrue();
            AssertThat(resumed).IsTrue();
            var controlEvent = session.Events.Single(item => item.Pause?.Sequence == controlSequence);
            AssertThat(session.Events.Any(item => item.Kind == "roundContinued" && item.Sequence > controlEvent.Sequence)).IsTrue();
            AssertThat(resumedFrame).OverrideFailureMessage("Acknowledging a round control must not add a Basic business update.").IsEqual(controlFrame);
            // Round counts committed Core queues; the next selection has not committed one.
            AssertThat(session.Current.Round).IsEqual(1);
            AssertThat(session.Current.Phase).IsEqual(ClassicBattlePhase.Selecting);
            AssertThat(session.Current.SelectingPlayerIndex.HasValue).IsTrue();
            AssertThat(session.Current.SelectingPlayerIndex.Value).IsEqual(0);
            AssertThat(session.Events.Last(item => item.Kind == "action").Sequence).IsEqual(actionSequence);
            AssertThat(resumedMode).IsEqual((StoryBattlePresentation?)StoryBattlePresentation.AttackMenu);
            AssertThat(session.Current.Players[0].Hp).IsEqual(session.State.Roles.Single(role => role.RoleId == 0).Hp);
            for (int frame = 0; frame < 3; frame++)
            {
                await Frame();
                AssertThat(Mode()).OverrideFailureMessage("A control ACK must not replay the previous action's feedback.")
                    .IsEqual((StoryBattlePresentation?)StoryBattlePresentation.AttackMenu);
            }
        }
        finally { main.UpdateCompleted -= Observe; }
    }

    [TestCase(false, Timeout = 60000)]
    [TestCase(true, Timeout = 60000)]
    public async Task Real_driver_round_limit_stops_only_after_complete_feedback_at_its_owned_control(bool world)
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        var objects = new RuntimeObjectUnionTable(Enumerable.Range(0, 301).Select(id => id switch
        {
            101 => new ObjectUnionRecord(id, ObjectUnionKind.Item,
                Item: new(0, 0, 0, 0, 0, 0, 13), RawWords: [0, 0, 0, 0, 0, 0, 13]),
            300 => new ObjectUnionRecord(id, ObjectUnionKind.Magic,
                Magic: new(30, 0, 0, 0, 10), RawWords: [30, 0, 0, 0, 0, 0, 10]),
            _ => new ObjectUnionRecord(id, ObjectUnionKind.Undetermined, RawWords: [0, 0, 0, 0, 0, 0, 0])
        }).ToArray());
        using var storyFixture = world ? null : new AuthoredStoryFixture("Win", enemyHp: 500,
            battleMagics: [new BattleMagicRecord(30, 1000, costMp: 5)], battleObjects: objects, battleCatalog: true);
        using var worldFixture = world ? new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(1, commands,
            authorRole: role => { role.AttackStrength = 999; role.Magic = new int[32]; }) : null;
        using var host = new DriverHost(world
            ? GameSceneConfiguration.FromArguments("--world-manifest", worldFixture!.ManifestUri,
                "--campaign-data", worldFixture.CampaignDataUri, "--battle-seed", "1")
            : GameSceneConfiguration.FromArguments("--story-profile", storyFixture!.StoryUri,
                "--battle-visual-profile", storyFixture.VisualUri, "--battle-seed", "1"));
        StoryBattlePresentation? Mode() => world ? host.Main.WorldBattleMode : host.Main.StoryBattleMode;
        if (world) await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
        await host.Tap(Key.Enter);
        if (!world)
        {
            await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
            await host.Tap(Key.Enter);
        }
        await host.Wait(() => Mode() == StoryBattlePresentation.AttackMenu);
        var owner = world ? host.Main.Dynamic!.Trigger! : host.Main.Dialogue!.Session!;
        var request = owner.PendingBattle!;
        var plan = new Pal.BattleSolver.BattleSolver().Solve(new(request.Setup, request.Data, BattleGoal.Win,
            new SearchBudget(RoundLimit: 1)), new SolverClock());
        AssertThat(plan.Conclusion).IsEqual("found");
        bool finalFeedback = false;
        void Observe()
        {
            finalFeedback |= request.Session.PendingPause is { Kind: "roundBoundary" }
                && Mode() == StoryBattlePresentation.Feedback;
        }
        host.Main.UpdateCompleted += Observe;
        try
        {
            // A real command already committed before the solver takes ownership. Its plan
            // still wins in one round from Setup, but this actual round must finish first.
            await host.Tap(Key.D);
            string artifacts = NewArtifacts("driver-round-limit");
            Exception? failure = null;
            try
            {
                await host.Driver(artifacts).RunPolicyAsync(new ScriptedYamlPolicy("round-limit", [new YamlScenarioStep
                {
                    Action = world ? "world_battle_rounds" : "battle_attack_rounds", MaxRounds = 1,
                    TimeoutMs = 15000, BattleTimeoutMs = 15000, BattleGoal = "win"
                }]), "round-limit", "single", "cap", Time.GetTicksMsec() + 15000UL, maxSteps: 2);
            }
            catch (InvalidOperationException error) { failure = error; }
            AssertThat(failure is not null).IsTrue();
            AssertThat(host.Main.Failure).IsNull();
            AssertThat(finalFeedback).IsTrue();
            AssertThat(!host.Main.IsProcessing() && ReferenceEquals(owner.PendingBattle, request)
                && Mode() == StoryBattlePresentation.RoundBoundary
                && request.Session.PendingPause is { Kind: "roundBoundary" } && request.Session.Current.Round == 1)
                .OverrideFailureMessage("The real driver must stop at its owned round control after complete feedback, before next-turn start.").IsTrue();
            AssertThat(request.Session.Events.Any(item => item.Kind == "roundContinued")).IsFalse();
            AssertThat(request.Session.Result).IsNull();
            AssertThat(request.Session.Current.Players[0].Hp).IsEqual(request.Session.State.Roles.Single(role => role.RoleId == 0).Hp);
            AssertThat(Directory.GetFiles(artifacts, "replay-failure.json", SearchOption.AllDirectories).Length).IsEqual(1);
        }
        finally { host.Main.UpdateCompleted -= Observe; }
    }

    [TestCase(BattleCommandKind.UseItem, false, Timeout = 60000)]
    [TestCase(BattleCommandKind.UseItem, true, Timeout = 60000)]
    [TestCase(BattleCommandKind.ThrowItem, false, Timeout = 60000)]
    [TestCase(BattleCommandKind.ThrowItem, true, Timeout = 60000)]
    public async Task Story_item_targets_confirm_through_real_menus_and_match_the_complete_owned_result(BattleCommandKind kind, bool all)
    {
        int flags = all ? 21 : 13;
        var objects = new RuntimeObjectUnionTable(Enumerable.Range(0, 301).Select(id => id switch
        {
            101 => new ObjectUnionRecord(id, ObjectUnionKind.Item,
                Item: new(0, 0, 0, 0, 0, 0, flags), RawWords: [0, 0, 0, 0, 0, 0, flags]),
            300 => new ObjectUnionRecord(id, ObjectUnionKind.Magic,
                Magic: new(30, 0, 0, 0, 10), RawWords: [30, 0, 0, 0, 0, 0, 10]),
            _ => new ObjectUnionRecord(id, ObjectUnionKind.Undetermined, RawWords: [0, 0, 0, 0, 0, 0, 0])
        }).ToArray());
        using var fixture = new AuthoredStoryFixture("PartyWin", threePlayer: true, battleCatalog: true,
            battleObjects: objects, battleMagics: [new BattleMagicRecord(30, 25, costMp: 5)]);
        var main = new Main();
        main.Configure(GameSceneConfiguration.FromArguments("--story-profile", fixture.StoryUri,
            "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "1"));
        using var runner = ISceneRunner.Load(main, autoFree: true);
        bool legalItemConfirmed = false;
        async Task Frame()
        {
            await runner.AwaitIdleFrame();
            AssertThat(main.Failure).OverrideFailureMessage(legalItemConfirmed
                ? $"A legal story item target must complete real menu presentation without indexing the opposite side's slots. Main.Failure: {main.Failure}"
                : $"The authored story fixture must load before the item command is tested. Main.Failure: {main.Failure}").IsNull();
        }
        async Task Tap(Key key)
        {
            runner.SimulateKeyPress(key); await Frame();
            runner.SimulateKeyRelease(key); await Frame();
        }
        async Task Wait(Func<bool> condition)
        {
            bool matched = false;
            void Sample() { if (condition()) matched = true; }
            main.UpdateCompleted += Sample;
            try
            {
                for (int frame = 0; frame < 240 && !matched; frame++) await Frame();
                AssertThat(matched).IsTrue();
            }
            finally { main.UpdateCompleted -= Sample; }
        }
        await Tap(Key.Enter);
        await Wait(() => main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
        await Tap(Key.Enter);
        await Wait(() => main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
        var owner = main.Dialogue!.Session!;
        var request = owner.PendingBattle!;
        var session = request.Session;
        AssertThat(session.Current.Players.Select(player => player.RoleId).ToArray()).ContainsExactly(0, 1, 2);
        AssertThat(session.Current.Enemies.Count).IsEqual(2);
        int target = all ? -1 : kind == BattleCommandKind.UseItem ? 2 : 1;
        var first = session.QueryCommands(0).Options.Single(option => option.Command.Kind == kind
            && option.Command.ObjectId == 101 && option.Command.TargetSlot == target);
        AssertThat(first.Target).IsEqual(all
            ? kind == BattleCommandKind.UseItem ? BattleCommandTarget.AllAllies : BattleCommandTarget.AllEnemies
            : kind == BattleCommandKind.UseItem ? BattleCommandTarget.Ally : BattleCommandTarget.Enemy);
        var expected = BattleSession.FromJson(BattleSetupJson.Serialize(request.Setup), request.Data.ExportJson());
        async Task Deliver(BattleCommand command)
        {
            var option = session.QueryCommands(command.PartyIndex).Options.Single(row => row.Command == command);
            await Tap(command.Kind == BattleCommandKind.UseItem ? Key.I : command.Kind == BattleCommandKind.ThrowItem ? Key.T : Key.Enter);
            if (command.Kind is BattleCommandKind.UseItem or BattleCommandKind.ThrowItem)
            {
                AssertThat(main.StoryBattleMode == StoryBattlePresentation.ItemMenu).IsTrue();
                AssertThat(main.StoryBattleItemChoices[main.StoryBattleSelectedItemIndex]).IsEqual(101);
                await Tap(Key.Enter);
            }
            if (option.Target is BattleCommandTarget.Ally or BattleCommandTarget.Enemy)
            {
                bool ally = option.Target == BattleCommandTarget.Ally;
                AssertThat(main.StoryBattleMode == (ally ? StoryBattlePresentation.AllyTargetMenu : StoryBattlePresentation.TargetMenu)).IsTrue();
                for (int move = 0; (ally ? main.StoryBattleSelectedAllySlot : main.StoryBattleSelectedTargetSlot) != command.TargetSlot; move++)
                {
                    AssertThat(move < session.Current.Players.Count + session.Current.Enemies.Count).IsTrue();
                    await Tap(Key.Down);
                }
                await Tap(Key.Enter);
            }
            expected.Select(command);
            for (int progress = 0; progress < 64 && expected.Result is null && expected.Current.SelectingPlayerIndex is null; progress++)
            {
                if (expected.PendingPause is { } pause) AssertThat(expected.Acknowledge(pause.Sequence)).IsTrue();
                else AssertThat(expected.Advance()).IsTrue();
            }
            AssertThat(expected.Result is not null || expected.Current.SelectingPlayerIndex is not null).IsTrue();
        }
        legalItemConfirmed = true;
        await Deliver(first.Command);
        for (int boundary = 0; boundary < 64 && (ReferenceEquals(owner.PendingBattle, request) || ReferenceEquals(main.StoryBattle, session)); boundary++)
        {
            if (main.StoryBattleMode == StoryBattlePresentation.AttackMenu && session.Current.SelectingPlayerIndex is int party)
                await Deliver(session.QueryCommands(party).Options.First(option => option.Command.Kind is BattleCommandKind.Attack or BattleCommandKind.AttackAll).Command);
            else if (main.StoryBattleMode is StoryBattlePresentation.Settlement or StoryBattlePresentation.HookDialogue)
                await Tap(Key.Enter);
            else
            {
                var mode = main.StoryBattleMode;
                int events = session.Events.Count;
                await Wait(() => main.StoryBattleMode != mode || session.Events.Count != events || !ReferenceEquals(owner.PendingBattle, request));
            }
        }
        AssertThat(ReferenceEquals(owner.PendingBattle, request) || ReferenceEquals(main.StoryBattle, session)).IsFalse();
        AssertThat(session.OwnsResult(session.Result)).IsTrue();
        AssertThat(expected.Result is not null).IsTrue();
        var action = session.Events.First(item => item.Kind == "action" && item.Combat.LastAction?.ItemObjectId == 101).Combat.LastAction!;
        AssertThat(action.TargetsAlly).IsEqual(kind == BattleCommandKind.UseItem);
        AssertThat(action.AttackAll).IsEqual(all);
        if (!all) AssertThat(action.TargetIndex).IsEqual(target);
        AssertThat(JsonSerializer.Serialize(session.Result)).IsEqual(JsonSerializer.Serialize(expected.Result));
        AssertThat(session.Result!.EventHash).IsEqual(expected.Result!.EventHash);
        AssertThat(owner.InventoryLiveState!.GetAmount(101)).IsEqual(expected.Result.State.Inventory!.Single(row => row.ItemId == 101).Amount);
    }

    [TestCase(false, false, 15000, Timeout = 60000)]
    [TestCase(true, false, 15000, Timeout = 60000)]
    [TestCase(true, true, 15000, Timeout = 60000)]
    [TestCase(false, false, 200, Timeout = 60000)]
    public async Task Solver_plan_drives_story_magic_menu_and_matches_complete_owned_result(bool cooperative, bool all, int stepTimeoutMs)
    {
        int magicFlags = all ? 26 : 10;
        var objects = new RuntimeObjectUnionTable(Enumerable.Range(0, 301).Select(id => id switch
        {
            101 => new ObjectUnionRecord(id, ObjectUnionKind.Item,
                Item: new(0, 0, 0, 0, 0, 0, 13), RawWords: [0, 0, 0, 0, 0, 0, 13]),
            300 => new ObjectUnionRecord(id, ObjectUnionKind.Magic,
                Magic: new(30, 0, 0, 0, magicFlags), RawWords: [30, 0, 0, 0, 0, 0, magicFlags]),
            _ => new ObjectUnionRecord(id, ObjectUnionKind.Undetermined, RawWords: [0, 0, 0, 0, 0, 0, 0])
        }).ToArray());
        using var fixture = new AuthoredStoryFixture("Win", enemyHp: 500,
            cooperativeMagic: cooperative ? 300 : null,
            battleMagics: [new BattleMagicRecord(30, 1000, costMp: 5, type: all ? 1 : 0)],
            battleObjects: objects, battleCatalog: !cooperative);
        var main = new Main();
        main.Configure(GameSceneConfiguration.FromArguments("--story-profile", fixture.StoryUri,
            "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "1"));
        int updates = 0;
        var runBudget = new PlaytestRunBudget(Time.GetTicksMsec(), 60_000, battleCapacity: 1, maximumBattleMilliseconds: 15_000);
        using var budgetBinding = runBudget.Bind(main, NewArtifacts("driver-story-observer"));
        TriggerScriptSession? observedOwner = null;
        TriggerBattleRequest? observedRequest = null;
        string? battleArtifactDirectory = null;
        bool prematureVerification = false;
        void OnUpdated()
        {
            updates++;
            if (observedRequest is not null && ReferenceEquals(observedOwner?.PendingBattle, observedRequest)
                && battleArtifactDirectory is not null && File.Exists(Path.Combine(battleArtifactDirectory, "replay-verification.json")))
                prematureVerification = true;
        }
        main.UpdateCompleted += OnUpdated;
        using var runner = ISceneRunner.Load(main, autoFree: true);
        var keys = new List<Key>();
        async Task AwaitFrame()
        {
            AssertThat(main.Failure).IsNull();
            await runner.AwaitIdleFrame();
            AssertThat(main.Failure).IsNull();
        }
        async Task Tap(Key key)
        {
            keys.Add(key);
            runner.SimulateKeyPress(key);
            await AwaitFrame();
            runner.SimulateKeyRelease(key);
            await AwaitFrame();
        }
        async Task Wait(Func<bool> condition)
        {
            bool matched = false;
            void Sample() { if (condition()) matched = true; }
            main.UpdateCompleted += Sample;
            try
            {
                for (int frame = 0; frame < 240 && !matched; frame++) await AwaitFrame();
                AssertThat(matched).OverrideFailureMessage("The expected production update must complete within the synthetic fixture bound.").IsTrue();
            }
            finally { main.UpdateCompleted -= Sample; }
        }
        try
        {
            await Tap(Key.Enter);
            await Wait(() => main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
            await Tap(Key.Enter);
            await Wait(() => main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
            var request = main.Dialogue!.Session!.PendingBattle!;
            observedOwner = main.Dialogue.Session;
            observedRequest = request;
            var independent = new Pal.BattleSolver.BattleSolver().Solve(new(request.Setup, request.Data,
                BattleGoal.Win, Budget: new SearchBudget(RoundLimit: 1)), new SolverClock());
            string repository = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../.."));
            string artifacts = Path.Combine(repository, ".artifacts", "429", "driver-story-" + Guid.NewGuid().ToString("N"));
            battleArtifactDirectory = Path.Combine(artifacts, "battles", request.Id.ToString("N"));
            string precondition = Path.Combine(artifacts, "precondition");
            Directory.CreateDirectory(precondition);
            File.WriteAllText(Path.Combine(precondition, "setup.json"), BattleSetupJson.Serialize(request.Setup));
            File.WriteAllText(Path.Combine(precondition, "data.json"), request.Data.ExportJson());
            File.WriteAllText(Path.Combine(precondition, "independent-report.json"), JsonSerializer.Serialize(independent));
            AssertThat(independent.Conclusion).IsEqual("found");
            AssertThat(independent.Rounds.SelectMany(round => round.Commands)
                .Any(command => command.Kind == (cooperative ? BattleCommandKind.CooperativeMagic : BattleCommandKind.Magic)
                    && (!all || command.TargetSlot == -1))).IsTrue();
            keys.Clear();
            var driver = new GameplayDriver(main, runner, () => updates, () => 0,
                () => AssertThat(main.Failure).IsNull(), AwaitFrame, Tap,
                (key, pressed) => { if (pressed) runner.SimulateKeyPress(key); else runner.SimulateKeyRelease(key); },
                artifacts, artifacts, false, "synthetic", runBudget);
            var policy = new ScriptedYamlPolicy("solver-story", [new YamlScenarioStep
            {
                Action = "battle_attack_rounds", MaxRounds = 1, TimeoutMs = stepTimeoutMs, BattleTimeoutMs = 15000, BattleGoal = "win",
                Condition = "battle.active == false"
            }]);
            Exception? replayFailure = null;
            try { await driver.RunPolicyAsync(policy, "solver-story", "single", "win", Time.GetTicksMsec() + 15000UL, maxSteps: 2); }
            catch (TimeoutException error) { replayFailure = error; }
            AssertThat(replayFailure).OverrideFailureMessage(
                "The battle must retain its declared 15-second scope when the exploration step has only 200 milliseconds.").IsNull();
            AssertThat(prematureVerification).OverrideFailureMessage(
                "A replay verification must wait for the original trigger's owned acknowledgement, including its presentation.")
                .IsFalse();
            AssertThat(keys.Contains(cooperative ? Key.C : Key.M)).OverrideFailureMessage(
                "Solver replay must deliver the planned magic command through its real M/C menu.").IsTrue();
            AssertThat(request.Session.OwnsResult(request.Session.Result)).IsTrue();
            var expected = BattleSession.Start(request.Setup, request.Data);
            foreach (var round in independent.Rounds)
            {
                foreach (var command in round.Commands) expected.Select(command);
                for (int action = 0; action < 200 && expected.Result is null && expected.Current.SelectingPlayerIndex is null; action++)
                {
                    if (expected.PendingPause is { } pause) AssertThat(expected.Acknowledge(pause.Sequence)).IsTrue();
                    else AssertThat(expected.Advance()).IsTrue();
                }
            }
            AssertThat(expected.Result is not null).IsTrue();
            AssertThat(JsonSerializer.Serialize(request.Session.Result)).OverrideFailureMessage(
                "Real menu replay must match the independent replay's complete owned battle result.")
                .IsEqual(JsonSerializer.Serialize(expected.Result));
            AssertThat(Directory.GetFiles(artifacts, "battle-setup.json", SearchOption.AllDirectories).Length).IsEqual(1);
            string reportFile = Directory.GetFiles(artifacts, "solve-report.json", SearchOption.AllDirectories).Single();
            var report = JsonSerializer.Deserialize<SolveReport>(File.ReadAllText(reportFile))!;
            AssertThat(report.Conclusion).IsEqual("found");
            AssertThat(report.Replay!.Passed).IsTrue();
            AssertThat(report.Replay.EventHash).IsEqual(request.Session.Result!.EventHash);
        }
        finally { budgetBinding.Dispose(); main.UpdateCompleted -= OnUpdated; }
    }

    private sealed class SolverClock : ISolverClock
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        public long ElapsedMilliseconds => clock.ElapsedMilliseconds;
    }

    [TestCase("win", 0, "not_found_within_scope", Timeout = 60000)]
    [TestCase("not-a-goal", 1, "invalid_input", Timeout = 60000)]
    public async Task Missing_or_invalid_plan_keeps_accepted_inputs_and_report_without_fallback_keys(
        string goal, int rounds, string conclusion)
    {
        using var fixture = new AuthoredStoryFixture("Win");
        using var host = new DriverHost(GameSceneConfiguration.FromArguments("--story-profile", fixture.StoryUri,
            "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "1"));
        await host.Tap(Key.Enter);
        await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
        await host.Tap(Key.Enter);
        await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
        var request = host.Main.Dialogue!.Session!.PendingBattle!;
        host.Keys.Clear();
        string artifacts = NewArtifacts("failed-plan");
        var policy = new ScriptedYamlPolicy("failed-plan", [new YamlScenarioStep
        {
            Action = "battle_attack_rounds", BattleGoal = goal, MaxRounds = rounds, TimeoutMs = 15000, BattleTimeoutMs = 15000
        }]);
        Exception? failure = null;
        try
        {
            await host.Driver(artifacts).RunPolicyAsync(policy, "failed-plan", "single", "fail closed",
                Time.GetTicksMsec() + 15000UL, maxSteps: 2);
        }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException) { failure = error; }
        AssertThat(failure is not null).IsTrue();
        AssertThat(Directory.GetFiles(artifacts, "battle-setup.json", SearchOption.AllDirectories).Length).IsEqual(1);
        AssertThat(Directory.GetFiles(artifacts, "data-*.json", SearchOption.AllDirectories).Length).IsEqual(1);
        string[] reports = Directory.GetFiles(artifacts, "solve-report.json", SearchOption.AllDirectories);
        AssertThat(reports.Length).OverrideFailureMessage(
            "A missing or invalid plan must retain its solve report before any fallback input.").IsEqual(1);
        var report = JsonSerializer.Deserialize<SolveReport>(File.ReadAllText(reports.Single()))!;
        AssertThat(report.Conclusion).IsEqual(conclusion);
        AssertThat(host.Keys.Count).IsEqual(0);
        AssertThat(request.Session.Current.Round).IsEqual(0);
        AssertThat(request.Session.Result).IsNull();
    }

    private static string NewArtifacts(string name) => Path.Combine(
        Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../..")),
        ".artifacts", "429", name + "-" + Guid.NewGuid().ToString("N"));

    [TestCase(251, 15000, Timeout = 60000)]
    [TestCase(250, 3600001, Timeout = 60000)]
    public async Task Host_scope_rejection_preserves_inputs_without_fabricating_a_solver_conclusion(int rounds, int battleTimeoutMs)
    {
        using var fixture = new AuthoredStoryFixture("Win");
        using var host = new DriverHost(GameSceneConfiguration.FromArguments("--story-profile", fixture.StoryUri,
            "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "1"));
        await host.Tap(Key.Enter);
        await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
        await host.Tap(Key.Enter);
        await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
        var request = host.Main.Dialogue!.Session!.PendingBattle!;
        host.Keys.Clear();
        string artifacts = NewArtifacts("host-scope-rejection");
        var policy = new ScriptedYamlPolicy("host-scope-rejection", [new YamlScenarioStep
        {
            Action = "battle_attack_rounds", MaxRounds = rounds, BattleTimeoutMs = battleTimeoutMs, TimeoutMs = 15000
        }]);
        Exception? failure = null;
        try
        {
            await host.Driver(artifacts).RunPolicyAsync(policy, "host-scope-rejection", "single", "reject host scope",
                Time.GetTicksMsec() + 15000UL, maxSteps: 2);
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException) { failure = error; }
        AssertThat(failure is not null).IsTrue();
        AssertThat(host.Keys.Count).IsEqual(0);
        AssertThat(request.Session.Current.Round).IsEqual(0);
        AssertThat(request.Session.Result).IsNull();
        AssertThat(Directory.GetFiles(artifacts, "battle-setup.json", SearchOption.AllDirectories).Length).IsEqual(1);
        AssertThat(Directory.GetFiles(artifacts, "data-*.json", SearchOption.AllDirectories).Length).IsEqual(1);
        AssertThat(Directory.GetFiles(artifacts, "solve-report.json", SearchOption.AllDirectories).Length)
            .OverrideFailureMessage("Rejecting the host execution scope before solving must not fabricate an algorithm conclusion.").IsEqual(0);
        string metadata = Directory.GetFiles(artifacts, "execution-budget-rejection.json", SearchOption.AllDirectories).Single();
        using var rejection = JsonDocument.Parse(File.ReadAllText(metadata));
        AssertThat(rejection.RootElement.GetProperty("SolverAttempted").GetBoolean()).IsFalse();
        AssertThat(rejection.RootElement.GetProperty("Diagnostic").GetString()).IsEqual("未尝试：执行预算");
        AssertThat(failure is InvalidDataException).IsTrue();
    }

    [TestCase("world_battle_rounds", true, 15000, Timeout = 60000)]
    [TestCase("walk_to", true, 15000, Timeout = 60000)]
    [TestCase("walk_to", false, 15000, Timeout = 60000)]
    [TestCase("walk_to", true, 200, Timeout = 60000)]
    public async Task World_policy_and_both_walk_interrupt_routes_use_solver_and_owned_replay(string action, bool automatic, int stepTimeoutMs)
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(1, commands,
            authorRole: role => { role.AttackStrength = 999; role.Magic = new int[32]; });
        using var host = new DriverHost(GameSceneConfiguration.FromArguments(
            "--world-manifest", fixture.ManifestUri, "--campaign-data", fixture.CampaignDataUri, "--battle-seed", "1"));
        await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
        await host.Tap(Key.Enter);
        await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
        var owner = host.Main.Dynamic!.Trigger!;
        var request = owner.PendingBattle!;
        var before = ProbeSnapshot.Capture(host.Main, 0);
        string artifacts = NewArtifacts("world-driver");
        var policy = new ScriptedYamlPolicy("world-driver", [new YamlScenarioStep
        {
            Action = action, AutoBattleOnEncounter = automatic, MaxRounds = 250, TimeoutMs = stepTimeoutMs, BattleTimeoutMs = 15000,
            TargetX = before.LeaderX!.Value, TargetY = before.LeaderY!.Value
        }]);
        ulong startedAt = Time.GetTicksMsec();
        TimeoutException? shortenedBattle = null;
        try
        {
            await host.Driver(artifacts).RunPolicyAsync(policy, "world-driver", "single", "win",
                startedAt + 15000UL, maxSteps: 2);
        }
        catch (TimeoutException error) when (stepTimeoutMs == 200 && Time.GetTicksMsec() < startedAt + 15000UL
            && error.Message == "The battle solve and real menu replay exceeded its declared deadline.")
        {
            shortenedBattle = error;
        }
        AssertThat(shortenedBattle).OverrideFailureMessage(
            "An interrupted walk must retain its battle's 15-second scope and resume within its separate 200-millisecond exploration allowance.").IsNull();
        AssertThat(host.Main.WorldBattlesCompleted).IsEqual(1);
        AssertThat(ReferenceEquals(owner.PendingBattle, request)).IsFalse();
        AssertThat(request.Session.OwnsResult(request.Session.Result)).IsTrue();
        string[] reports = Directory.GetFiles(artifacts, "solve-report.json", SearchOption.AllDirectories);
        AssertThat(reports.Length).OverrideFailureMessage(
            "Every world battle entry, including both walk interrupt routes, must retain its solver report.").IsEqual(1);
        var report = JsonSerializer.Deserialize<SolveReport>(File.ReadAllText(reports.Single()))!;
        AssertThat(report.Replay!.Passed).IsTrue();
        var replay = BattleSession.FromJson(BattleSetupJson.Serialize(request.Setup), request.Data.ExportJson());
        foreach (var round in report.Rounds)
        {
            foreach (var command in round.Commands) replay.Select(command);
            for (int step = 0; step < 500 && replay.Result is null && replay.Current.SelectingPlayerIndex is null
                && replay.Current.Round <= round.Round; step++)
            {
                if (replay.PendingPause is { } pause) AssertThat(replay.Acknowledge(pause.Sequence)).IsTrue();
                else AssertThat(replay.Advance()).IsTrue();
            }
        }
        AssertThat(replay.Result is not null).IsTrue();
        AssertThat(JsonSerializer.Serialize(request.Session.Result)).IsEqual(JsonSerializer.Serialize(replay.Result));
        AssertThat(report.Goal).IsEqual(request.Setup.Configuration.Goal);
        AssertThat(report.Replay.EventHash).IsEqual(request.Session.Result!.EventHash);
    }

    [TestCase("story", null, BattleGoal.ContinueGame, ClassicBattlePhase.Won, Timeout = 60000)]
    [TestCase("encounter", null, BattleGoal.WinOrEscape, ClassicBattlePhase.Escaped, Timeout = 60000)]
    [TestCase("encounter", "win", BattleGoal.Win, ClassicBattlePhase.Won, Timeout = 60000)]
    public async Task Accepted_source_default_goal_and_script_override_control_the_real_solver_without_rewriting_setup(
        string source, string? goalOverride, BattleGoal expectedGoal, ClassicBattlePhase expectedOutcome)
    {
        string lossTarget = source == "story" ? "\"L0002\"" : "null";
        string commands = $$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","battleSource":"{{{source}}}","enemyTeamId":1,"lossTarget":{{{lossTarget}}},"isBoss":false,"fleeTarget":"L0002","next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new WorldBattleCommandsTests.SyntheticBattleCommandsFixture(1, commands,
            authorRole: role =>
            {
                role.AttackStrength = expectedOutcome == ClassicBattlePhase.Escaped ? 0 : 999;
                role.FleeRate = 999;
                role.Magic = new int[32];
            });
        using var host = new DriverHost(GameSceneConfiguration.FromArguments("--world-manifest", fixture.ManifestUri,
            "--campaign-data", fixture.CampaignDataUri, "--battle-seed", "1"));
        await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
        await host.Tap(Key.Enter);
        await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
        var owner = host.Main.Dynamic!.Trigger!;
        var request = owner.PendingBattle!;
        string originalSetup = BattleSetupJson.Serialize(request.Setup);
        AssertThat(request.Setup.Configuration.Source).IsEqual(source == "story" ? BattleSource.Story : BattleSource.Encounter);
        AssertThat(request.Setup.Configuration.Goal).IsEqual(source == "story" ? BattleGoal.ContinueGame : BattleGoal.WinOrEscape);
        var independent = new Pal.BattleSolver.BattleSolver().Solve(new(request.Setup, request.Data,
            goalOverride is null ? null : expectedGoal, new SearchBudget(RoundLimit: 1)), new SolverClock());
        string artifacts = NewArtifacts("source-goal-driver");
        string precondition = Path.Combine(artifacts, "precondition");
        Directory.CreateDirectory(precondition);
        File.WriteAllText(Path.Combine(precondition, "setup.json"), originalSetup);
        File.WriteAllText(Path.Combine(precondition, "data.json"), request.Data.ExportJson());
        File.WriteAllText(Path.Combine(precondition, "independent-report.json"), JsonSerializer.Serialize(independent));
        AssertThat(independent.Conclusion).IsEqual("found");
        AssertThat(independent.Replay!.Outcome).IsEqual(expectedOutcome);
        host.Keys.Clear();
        await host.Driver(artifacts).RunPolicyAsync(new ScriptedYamlPolicy("source-goal", [new YamlScenarioStep
        {
            Action = "world_battle_rounds", BattleGoal = goalOverride, MaxRounds = 1, BattleTimeoutMs = 15000
        }]), "source-goal", "single", "accepted goal", Time.GetTicksMsec() + 15000UL, maxSteps: 2);
        AssertThat(ReferenceEquals(owner.PendingBattle, request)).IsFalse();
        AssertThat(request.Session.OwnsResult(request.Session.Result)).IsTrue();
        AssertThat(BattleSetupJson.Serialize(request.Setup)).IsEqual(originalSetup);
        AssertThat(BattleSetupJson.Serialize(request.Session.Setup)).IsEqual(originalSetup);
        string reportPath = Directory.GetFiles(artifacts, "solve-report.json", SearchOption.AllDirectories).Single();
        var report = JsonSerializer.Deserialize<SolveReport>(File.ReadAllText(reportPath))!;
        AssertThat(report.Goal).IsEqual(expectedGoal);
        AssertThat(report.Scope.Strategy).IsEqual(expectedGoal == BattleGoal.ContinueGame ? "single_legal_playthrough" : "round_beam_search");
        AssertThat(report.Replay!.Outcome).IsEqual(expectedOutcome);
        AssertThat(report.Replay.EventHash).IsEqual(request.Session.Result!.EventHash);
        AssertThat(host.Keys.Contains(Key.Q)).IsEqual(expectedOutcome == ClassicBattlePhase.Escaped);
        string directory = Path.GetDirectoryName(reportPath)!;
        AssertThat(File.ReadAllText(Path.Combine(directory, "actual-result.json")))
            .IsEqual(File.ReadAllText(Path.Combine(directory, "expected-result.json")));
        if (expectedOutcome == ClassicBattlePhase.Escaped)
        {
            AssertThat(report.Scope.Phases.Select(phase => phase.Phase).ToArray()).ContainsExactly("Win", "escape");
            AssertThat(report.Rounds.SelectMany(round => round.Commands).All(command => command.Kind == BattleCommandKind.Flee)).IsTrue();
        }
        if (expectedGoal == BattleGoal.ContinueGame) AssertThat(report.Scope.PruningRules.Count).IsEqual(0);
    }

    private sealed class DriverHost : IDisposable
    {
        internal Main Main { get; } = new();
        internal List<Key> Keys { get; } = new();
        private readonly ISceneRunner runner;
        private readonly PlaytestRunBudget runBudget = new(Time.GetTicksMsec(), 60_000, battleCapacity: 1, maximumBattleMilliseconds: 15_000);
        private readonly IDisposable budgetBinding;
        private int updates;
        internal int Updates => updates;

        internal DriverHost(GameSceneConfiguration configuration)
        {
            Main.Configure(configuration);
            budgetBinding = runBudget.Bind(Main, NewArtifacts("driver-host-observer"));
            Main.UpdateCompleted += Updated;
            runner = ISceneRunner.Load(Main, autoFree: true);
        }

        private void Updated() => updates++;
        private void Healthy() => AssertThat(Main.Failure).IsNull();
        private async Task AwaitFrame() { Healthy(); await runner.AwaitIdleFrame(); Healthy(); }
        internal async Task Tap(Key key)
        {
            Keys.Add(key);
            runner.SimulateKeyPress(key);
            await AwaitFrame();
            runner.SimulateKeyRelease(key);
            await AwaitFrame();
        }

        internal async Task Wait(Func<bool> condition)
        {
            bool matched = false;
            void Sample() { if (condition()) matched = true; }
            Main.UpdateCompleted += Sample;
            try
            {
                for (int frame = 0; frame < 240 && !matched; frame++) await AwaitFrame();
                AssertThat(matched).OverrideFailureMessage("The expected production update must complete within the synthetic fixture bound.").IsTrue();
            }
            finally { Main.UpdateCompleted -= Sample; }
        }

        internal GameplayDriver Driver(string artifacts, Action? afterDriverFrame = null)
        {
            Func<Task> frame = AwaitFrame;
            if (afterDriverFrame is not null) frame = async () => { await AwaitFrame(); afterDriverFrame(); };
            return new(Main, runner, () => updates, () => 0, Healthy, frame, Tap,
                (key, pressed) => { if (pressed) runner.SimulateKeyPress(key); else runner.SimulateKeyRelease(key); },
                artifacts, artifacts, false, "synthetic", runBudget);
        }

        public void Dispose()
        {
            Main.UpdateCompleted -= Updated;
            budgetBinding.Dispose();
            runner.Dispose();
            AssertThat(GodotObject.IsInstanceValid(Main)).IsFalse();
        }
    }
}
