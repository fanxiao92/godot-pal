using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Pal.Game.Battle;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class StoryBattlePrivatePresentationTests
{
    [TestCase(Timeout = 60000)]
    public async Task Receipted_hook_then_dead_slot_does_not_restart_feedback_or_damage_numbers()
    {
        using var fixture = new AuthoredStoryFixture("Midbattle", hookThenPass: true);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.FromArguments(
            "--story-profile", fixture.StoryUri, "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "615934122"));
        int previousMaxFps = Engine.MaxFps;
        TriggerBattleRequest? request = null;
        bool hookDisplayObserved = false, passObserved = false;
        StoryBattlePresentation? passMode = null;
        StoryBattlePoseSnapshot? passPose = null;
        var priorDigits = new HashSet<(int Slot, uint BornAt)>();
        var newPassDigits = new HashSet<(int Slot, uint BornAt)>();
        void Sample()
        {
            if (request is null) return;
            hookDisplayObserved |= request.Session.PendingPause is { Dialogue: not null }
                && host.Main.StoryBattleMode == StoryBattlePresentation.HookDialogue;
            var actions = request.Session.Events.Where(item => item.Kind == "action").ToArray();
            bool deadPass = hookDisplayObserved && request.Session.Events.Any(item => item.Kind == "roleHookCompleted")
                && actions.Length >= 3 && ReferenceEquals(actions[^1].Combat.LastAction, actions[^2].Combat.LastAction)
                && actions[^1].Combat.Players[1].Hp == 0;
            if (deadPass && !passObserved)
            {
                passObserved = true;
                passMode = host.Main.StoryBattleMode;
                passPose = host.Main.StoryBattlePose;
            }
            foreach (var digit in host.Main.StoryBattleView?.NumberDigits ?? [])
            {
                var identity = (digit.Slot, digit.BornAt);
                if (!passObserved) priorDigits.Add(identity);
                else if (!priorDigits.Contains(identity)) newPassDigits.Add(identity);
            }
        }
        host.Main.UpdateCompleted += Sample;
        try
        {
            Engine.MaxFps = 60;
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
            request = host.Main.Dialogue!.Session!.PendingBattle!;
            AssertThat(request.Setup.RandomState).IsEqual(1u);
            var offline = BattleSession.FromJson(BattleSetupJson.Serialize(request.Setup), request.Data.ExportJson());
            offline.SelectAttack(0, 0); offline.SelectAttack(1, 0);
            AssertThat(offline.Current.ActionQueue.Select(entry => (entry.Side, entry.ActorIndex)).ToArray())
                .IsEqual(new[] { (ClassicBattleSide.Player, 0), (ClassicBattleSide.Enemy, 0), (ClassicBattleSide.Player, 1) });
            offline.Advance(); offline.Advance();
            AssertThat((offline.PendingPause?.Kind, offline.Current.Players[1].Hp))
                .OverrideFailureMessage("428_PUBLIC_HOOK_DEAD_SLOT_FIXTURE_NOT_REACHED").IsEqual(("roleHook", 0));
            for (int member = 0; member < 2; member++)
            {
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.TargetMenu);
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.StoryBattleMode == (member == 0
                    ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving));
            }
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.Feedback);
            await host.Wait(() => host.Main.StoryBattleMode != StoryBattlePresentation.Feedback);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.Feedback);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.HookDialogue);
            await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
            host.Tap(Key.Enter);
            await host.Wait(() => passObserved);
            await host.Wait(() => host.Main.StoryBattleMode != StoryBattlePresentation.Feedback);
            AssertThat(hookDisplayObserved && passObserved).OverrideFailureMessage(
                "428_PUBLIC_PASS_AFTER_ACK_NOT_OBSERVED").IsTrue();
            AssertThat((passMode, passPose is null, newPassDigits.Count)).OverrideFailureMessage(
                "428_PASS_REPLAYED_PREVIOUS_FEEDBACK_OR_RESPAWNED_DAMAGE_NUMBER")
                .IsEqual(((StoryBattlePresentation?)StoryBattlePresentation.RoundBoundary, true, 0));
            host.AssertHealthy();
        }
        finally { host.Main.UpdateCompleted -= Sample; Engine.MaxFps = previousMaxFps; }
    }

    [TestCase(Timeout = 60000)]
    public async Task Checked_story_adjacent_battle_captures_the_owned_collision_projection_before_continuation()
    {
        using var fixture = new AuthoredStoryFixture("Win", battleExplorationEgress: true, adjacentBattle: true);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.FromArguments(
            "--story-profile", fixture.StoryUri, "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "1"));
        int previousMaxFps = Engine.MaxFps;
        TriggerScriptSession? outer = null;
        TriggerBattleRequest? first = null;
        var starts = new List<(TriggerBattleRequest Request, StoryProjectionSnapshot Projection,
            bool Owned, bool DisplayPending, NpcInteractionPhase InteractionPhase)>();
        void CaptureNext(TriggerBattleRequest accepted)
        {
            if (first is null || ReferenceEquals(accepted, first)) return;
            starts.Add((accepted, CaptureStoryProjection(host.Main), first.Session.OwnsResult(first.Session.Result),
                outer!.PendingDisplay is not null, host.Main.Interaction!.Phase));
        }
        try
        {
            Engine.MaxFps = 60;
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Dialogue?.Session?.PendingDisplay is not null);
            await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
            outer = host.Main.Dialogue!.Session!;
            first = outer.PendingBattle!;
            Guid originalSource = outer.SourceRequestId!.Value;
            var originalObject = first.Setup.State.Script.Objects.Single(row => row.Id == 1);
            AssertThat((originalObject.X, originalObject.Y, originalObject.State)).IsEqual((304, 328, 2));
            outer.BattleStarted += CaptureNext;
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.Resolving);
            for (int stage = 0; stage < 16 && starts.Count == 0; stage++)
            {
                bool feedback = host.Main.StoryBattleMode == StoryBattlePresentation.Feedback;
                await host.Wait(() => starts.Count != 0 || (feedback
                    ? host.Main.StoryBattleMode != StoryBattlePresentation.Feedback
                    : host.Main.StoryBattleMode is StoryBattlePresentation.Feedback or StoryBattlePresentation.Settlement));
                if (host.Main.StoryBattleMode == StoryBattlePresentation.Settlement) host.Tap(Key.Enter);
            }
            AssertThat(starts.Count).IsEqual(1);
            var observed = starts.Single();
            var second = observed.Request;
            AssertThat(first.Session.Result is not null).IsTrue();
            AssertThat(observed.Owned).IsTrue();
            AssertThat(first.Session.OwnsResult(first.Session.Result!)).IsTrue();
            AssertThat(second.Id == first.Id).IsFalse();
            AssertThat(ReferenceEquals(outer.PendingBattle, second)).IsTrue();
            AssertThat(outer.SourceRequestId).IsEqual((Guid?)originalSource);
            AssertThat((outer.Caller, outer.ReturnEntry, outer.StartedEntry!.SourceAddress)).IsEqual((1, 1, 1));
            AssertThat(observed.DisplayPending).IsFalse();
            AssertThat(observed.InteractionPhase == NpcInteractionPhase.Returning).IsFalse();
            var world = host.Main.Dialogue.FirstBattleWorld!;
            var committedObject = world.Objects.Single(row => row.Id == 1);
            AssertThat((committedObject.X, committedObject.Y, committedObject.State)).IsEqual((416, 320, 2));
            var secondObject = second.Setup.State.Script.Objects.Single(row => row.Id == 1);
            AssertThat((secondObject.X, secondObject.Y, secondObject.State)).IsEqual((416, 320, 2));
            AssertThat(second.Setup.State.Script.RefreshCollisionObjects).IsFalse();
            AssertThat(second.Setup.State.Script.Collision is not null).IsTrue();
            var collision = second.Setup.State.Script.Collision!.Objects.Single(row => row.Id == 1);
            AssertThat((collision.X, collision.Y, collision.State)).OverrideFailureMessage(
                "Checked Story adjacent battle must capture the owned collision projection before synchronous continuation.")
                .IsEqual((416, 320, 2));
            AssertThat(observed.Projection.IsExpected).IsTrue();
            var offline = BattleSession.FromJson(BattleSetupJson.Serialize(first.Setup), first.Data.ExportJson());
            offline.SelectAttack(0, 0);
            for (int step = 0; step < 100 && offline.Result is null; step++)
            {
                if (offline.PendingPause is { } pause) AssertThat(offline.Acknowledge(pause.Sequence)).IsTrue();
                else AssertThat(offline.Advance()).IsTrue();
            }
            AssertThat(offline.Result is not null).IsTrue();
            AssertThat(offline.Result!.EventHash).IsEqual(first.Session.Result!.EventHash);
            AssertThat(System.Text.Json.JsonSerializer.Serialize(offline.Result))
                .IsEqual(System.Text.Json.JsonSerializer.Serialize(first.Session.Result));
            host.AssertHealthy();
        }
        finally
        {
            if (outer is not null) outer.BattleStarted -= CaptureNext;
            Engine.MaxFps = previousMaxFps;
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task Checked_story_owned_result_preserves_exploration_coordinates_and_plan_through_parked_return()
    {
        using var fixture = new AuthoredStoryFixture("Win", battleExplorationEgress: true);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.FromArguments(
            "--story-profile", fixture.StoryUri, "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "1"));
        int previousMaxFps = Engine.MaxFps;
        TriggerScriptSession? outer = null;
        int ownedUpdate = -1;
        var samples = new List<StoryProjectionSnapshot>();
        bool parkedAtNextUpdate = false;
        void Sample()
        {
            if (outer is null) return;
            if (ownedUpdate < 0 && host.Main.StoryBattle is null && outer.PendingBattle is null
                && outer.PendingDisplay is { Content.StartMessageId: 2 })
            {
                ownedUpdate = host.Updates;
                samples.Add(CaptureStoryProjection(host.Main));
            }
            else if (samples.Count == 1 && host.Updates == ownedUpdate + 1)
            {
                parkedAtNextUpdate = outer.PendingDisplay is { Content.StartMessageId: 2 };
                samples.Add(CaptureStoryProjection(host.Main));
            }
        }
        host.Main.UpdateCompleted += Sample;
        try
        {
            Engine.MaxFps = 60;
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Dialogue?.Session?.PendingDisplay is not null);
            await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
            outer = host.Main.Dialogue!.Session!;
            var request = outer.PendingBattle!;
            Guid originalSource = outer.SourceRequestId!.Value;
            AssertThat(request.Setup.State.Script.Objects.Single(row => row.Id == 1).Layer).IsEqual(0);
            AssertThat(request.Setup.State.Script.Objects.Single(row => row.Id == 1).State).IsEqual(2);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.Resolving);
            for (int stage = 0; stage < 16 && samples.Count < 2; stage++)
            {
                bool feedback = host.Main.StoryBattleMode == StoryBattlePresentation.Feedback;
                await host.Wait(() => samples.Count == 2 || (feedback
                    ? host.Main.StoryBattleMode != StoryBattlePresentation.Feedback
                    : host.Main.StoryBattleMode is StoryBattlePresentation.Feedback or StoryBattlePresentation.Settlement));
                if (host.Main.StoryBattleMode == StoryBattlePresentation.Settlement) host.Tap(Key.Enter);
            }
            AssertThat(samples.Count).IsEqual(2);
            GD.Print($"Story egress owned={samples[0]}; next={samples[1]}");
            AssertThat(parkedAtNextUpdate).IsTrue();
            AssertThat(samples.All(sample => sample.IsExpected)).OverrideFailureMessage(
                "Checked Story must retain the owned world coordinates in its exploration owner and draw plan.").IsTrue();
            AssertThat(request.Session.Result is not null).IsTrue();
            AssertThat(request.Session.OwnsResult(request.Session.Result!)).IsTrue();
            await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance
                && ReferenceEquals(host.Main.Display.Session, outer.PendingDisplay!.Display));
            host.Tap(Key.Enter);
            await host.Wait(() => outer.Phase == TriggerScriptPhase.Completed
                && host.Main.Interaction!.Phase == NpcInteractionPhase.Returning);
            AssertThat(CaptureStoryProjection(host.Main).IsExpected).IsTrue();
            AssertThat(host.Main.Dialogue.FirstBattleWorld!.Objects.Single(row => row.Id == 1).TriggerEntry).IsEqual((ushort)7);
            AssertThat(host.Main.Interaction!.Objects.Single(row => row.Id == 1).TriggerEntry).IsEqual((ushort)1);
            await host.Wait(() => !host.Main.Interaction.BlocksSceneUpdates);
            int returnedUpdates = host.Updates;
            await host.Wait(() => host.Updates >= returnedUpdates + 2);
            AssertThat(CaptureStoryProjection(host.Main).IsExpected).IsTrue();
            var offline = BattleSession.FromJson(BattleSetupJson.Serialize(request.Setup), request.Data.ExportJson());
            offline.SelectAttack(0, 0);
            for (int step = 0; step < 100 && offline.Result is null; step++)
            {
                if (offline.PendingPause is { } pause) AssertThat(offline.Acknowledge(pause.Sequence)).IsTrue();
                else AssertThat(offline.Advance()).IsTrue();
            }
            AssertThat(offline.Result is not null).IsTrue();
            AssertThat(offline.Result!.EventHash).IsEqual(request.Session.Result!.EventHash);
            AssertThat(System.Text.Json.JsonSerializer.Serialize(offline.Result))
                .IsEqual(System.Text.Json.JsonSerializer.Serialize(request.Session.Result));
            host.Tap(Key.Enter);
            await host.Wait(() => outer.PendingDisplay is { Content.StartMessageId: 1 }
                && outer.SourceRequestId != originalSource);
            AssertThat((outer.Caller, outer.ReturnEntry, outer.StartedEntry!.SourceAddress)).IsEqual((1, 1, 1));
            AssertThat(host.Main.Dialogue.FirstBattleWorld.Objects.Single(row => row.Id == 1).TriggerEntry).IsEqual((ushort)7);
            await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance
                && ReferenceEquals(host.Main.Display.Session, outer.PendingDisplay!.Display));
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
            var nextRequest = outer.PendingBattle!;
            AssertThat(ReferenceEquals(nextRequest, request)).IsFalse();
            AssertThat(nextRequest.Setup.State.Script.Collision is not null).IsTrue();
            var collision = nextRequest.Setup.State.Script.Collision!.Objects.Single(row => row.Id == 1);
            AssertThat((collision.X, collision.Y, collision.State)).IsEqual((416, 320, 2));
            AssertThat(nextRequest.Setup.State.Script.RefreshCollisionObjects).IsFalse();
            AssertThat((nextRequest.Setup.State.Script.LeaderX, nextRequest.Setup.State.Script.LeaderY,
                nextRequest.Setup.State.Script.LeaderDirection)).IsEqual((400, 328, 2));
            host.AssertHealthy();
        }
        finally { host.Main.UpdateCompleted -= Sample; Engine.MaxFps = previousMaxFps; }
    }

    private sealed record StoryProjectionSnapshot((int X, int Y, int Direction) World,
        (int X, int Y, int Direction) Explorer, (int X, int Y, int Direction) WorldObject,
        (int X, int Y, int Direction, int Trigger) ViewObject,
        (int CameraX, int CameraY, int LeaderFrame, int ObjectFrame, int ObjectX, int ObjectY) Plan)
    {
        internal bool IsExpected => World == (400, 328, 2) && Explorer == (400, 328, 2)
            && WorldObject == (416, 320, 3) && ViewObject == (416, 320, 3, 1)
            && Plan == (240, 216, 6, 9, 168, 87);
    }

    private static StoryProjectionSnapshot CaptureStoryProjection(Main main)
    {
        var world = main.Dialogue!.FirstBattleWorld!;
        var current = main.Exploration!;
        var worldObject = world.Objects.Single(row => row.Id == 1);
        var viewObject = main.Interaction!.Objects.Single(row => row.Id == 1);
        var draw = current.Plan.Commands.Single(row => row.Source == SceneDrawSource.Object && row.ObjectId == 1);
        return new((world.Leader.X, world.Leader.Y, world.Leader.Direction),
            (current.Leader.X, current.Leader.Y, current.Leader.Direction),
            (worldObject.X, worldObject.Y, worldObject.Direction),
            (viewObject.X, viewObject.Y, viewObject.Direction, viewObject.TriggerEntry),
            (current.Plan.CameraX, current.Plan.CameraY, current.Plan.LeaderFrameIndex, draw.FrameIndex, draw.Left, draw.Top));
    }

    [TestCase(Timeout = 60000)]
    public async Task Checked_story_binds_Basic_and_receipts_private_wait_before_owned_world_merge()
    {
        using var fixture = new AuthoredStoryFixture("Win", battleBasicWait: true);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.FromArguments(
            "--story-profile", fixture.StoryUri, "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "1"));
        int previousMaxFps = Engine.MaxFps;
        TriggerBattleRequest? request = null;
        int initialStep = -1;
        var observedPrivateSteps = new HashSet<int>();
        bool prematureWorldWrite = false;
        void Sample()
        {
            if (request is null && host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu
                && host.Main.Dialogue?.Session?.PendingBattle is { } accepted)
            {
                request = accepted;
                initialStep = accepted.Setup.State.Script.LeaderStepPhase;
            }
            if (request is null || !ReferenceEquals(host.Main.Dialogue?.Session?.PendingBattle, request)) return;
            prematureWorldWrite |= host.Main.Dialogue!.FirstBattleWorld!.Leader.StepPhase != initialStep;
            if (request.Session.PendingPause?.Kind == "sceneWait")
                observedPrivateSteps.Add(request.Session.State.Script.LeaderStepPhase);
        }
        host.Main.UpdateCompleted += Sample;
        try
        {
            Engine.MaxFps = 60;
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Dialogue?.Session?.PendingDisplay is not null);
            await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
            var outer = host.Main.Dialogue!.Session!;
            var world = host.Main.Dialogue.FirstBattleWorld!;
            AssertThat(ReferenceEquals(request, outer.PendingBattle)).IsTrue();
            AssertThat(request!.Setup.State.Script.UpdatePolicy == BattleScriptUpdatePolicy.Basic).OverrideFailureMessage(
                "Checked Story must bind the actual Basic battle update owner before capture.").IsTrue();
            // Exploration idle commits alternate the source pose between 0 and 2.
            // These are independent three-tick traces for the actually accepted input.
            AssertThat(initialStep is 0 or 2).IsTrue();
            int[] expectedSteps = initialStep switch
            {
                0 => [1, 2, 3],
                2 => [3, 0, 1],
                _ => throw new InvalidOperationException("Unexpected idle pose in the authored Win input.")
            };
            AssertThat(world.Leader.StepPhase).IsEqual(initialStep);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.Resolving);
            await host.Wait(() => request.Session.PendingPause?.Kind == "display"
                && host.Main.StoryBattleMode == StoryBattlePresentation.HookDialogue);
            AssertThat(expectedSteps.Take(2).All(observedPrivateSteps.Contains)
                && observedPrivateSteps.All(step => step == initialStep || expectedSteps.Take(2).Contains(step))).IsTrue();
            AssertThat(request.Session.Events.Count(item => item.Pause?.Kind == "sceneWait")).IsEqual(3);
            AssertThat(request.Session.State.Script.LeaderStepPhase).IsEqual(expectedSteps[2]);
            AssertThat(world.Leader.StepPhase).IsEqual(initialStep);
            AssertThat(prematureWorldWrite).IsFalse();
            AssertThat(request.Session.Result is null).IsTrue();
            await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattle is null && outer.PendingDisplay is not null);
            AssertThat(outer.PendingBattle is null).IsTrue();
            AssertThat(request.Session.Result is not null).IsTrue();
            AssertThat(request.Session.OwnsResult(request.Session.Result!)).IsTrue();
            AssertThat(world.Leader.StepPhase).IsEqual(expectedSteps[2]);
            AssertThat(request.Session.Result!.State.Script.LeaderStepPhase).IsEqual(expectedSteps[2]);
            AssertThat(prematureWorldWrite).IsFalse();
            var offline = BattleSession.FromJson(BattleSetupJson.Serialize(request.Setup), request.Data.ExportJson());
            offline.SelectAttack(0, 0);
            for (int step = 0; step < 100 && offline.Result is null; step++)
            {
                if (offline.PendingPause is { } pause) AssertThat(offline.Acknowledge(pause.Sequence)).IsTrue();
                else AssertThat(offline.Advance()).IsTrue();
            }
            AssertThat(offline.Result is not null).IsTrue();
            AssertThat(offline.Result!.EventHash).IsEqual(request.Session.Result.EventHash);
            AssertThat(System.Text.Json.JsonSerializer.Serialize(offline.Result))
                .IsEqual(System.Text.Json.JsonSerializer.Serialize(request.Session.Result));
            host.AssertHealthy();
        }
        finally { host.Main.UpdateCompleted -= Sample; Engine.MaxFps = previousMaxFps; }
    }

    [TestCase(0, Timeout = 60000)]
    [TestCase(7, Timeout = 60000)]
    public async Task Story_red_fade_is_rendered_to_completion_on_its_bound_native_bank_before_owned_return(int paletteId)
    {
        using var fixture = new AuthoredStoryFixture("Win", battleScreenPaletteId: paletteId, battleScreenRed: true);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.FromArguments(
            "--story-profile", fixture.StoryUri, "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "1"));
        int previousMaxFps = Engine.MaxFps;
        ScreenTransitionSession? driver = null;
        PaletteRgb? shown42 = null, shown79 = null;
        bool earlyWorldWrite = false;
        void Sample()
        {
            if (host.Main.ActiveStoryBattleTransition is not { Spec.Kind: ScreenTransitionKind.FadeToRed } current) return;
            driver ??= current;
            if (!current.IsCompleted && host.Main.Dialogue?.FirstBattleWorld?.LastFadeToRedSpec is not null) earlyWorldWrite = true;
            if (current.IsCompleted && host.Main.StoryBattleView?.Compositor is { } screen)
            {
                var palette = screen.Palette.CopyActivePalette();
                shown42 = palette[42]; shown79 = palette[79];
            }
        }
        host.Main.UpdateCompleted += Sample;
        try
        {
            Engine.MaxFps = 60;
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Dialogue?.Session?.PendingDisplay is not null);
            await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
            var outer = host.Main.Dialogue!.Session!;
            var request = outer.PendingBattle!;
            var initialContext = outer.Context;
            var palette = host.Main.StoryBattleView!.Compositor!.Palette.CopyActivePalette();
            PaletteRgb native42 = palette[42], native79 = palette[79];
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.Resolving);
            await host.Wait(() => request.Session.PendingPause?.Kind == "waitForAnyKey"
                && host.Main.StoryBattleMode == StoryBattlePresentation.HookDialogue);
            host.Tap(Key.Up);
            int started = host.Updates;
            await host.Wait(() => host.Updates >= started + 4);
            AssertThat(driver is { IsCompleted: false }).OverrideFailureMessage(
                "Story private red fade must keep its actual native driver before owned return.").IsTrue();
            AssertThat(request.Session.Result is not null).IsTrue(); // numerical completion has no presentation clock
            AssertThat(ReferenceEquals(outer.PendingBattle, request)).IsTrue();
            AssertThat(outer.Context).IsEqual(initialContext);
            AssertThat(host.Main.Dialogue.FirstBattleWorld!.LastFadeToRedSpec is null).IsTrue();
            AssertThat((driver!.Spec.PaletteId, driver.Spec.StepCount, driver.Spec.StepIntervalMs)).IsEqual((paletteId, 32, 75));
            await host.Wait(() => host.Main.StoryBattle is null && outer.PendingDisplay is not null);
            AssertThat(driver.IsCompleted).IsTrue();
            AssertThat(earlyWorldWrite).IsFalse();
            // The documented PAL convergence is bound to this actual native input palette;
            // it preserves index0x4F rather than loading an unbound palette bank.
            AssertThat(shown42 == new PaletteRgb((byte)((native42.R + native42.G + native42.B) / 4 + 64), 0, 0)).IsTrue();
            AssertThat(shown79 == native79).IsTrue();
            AssertThat(outer.FadedToRed).IsTrue();
            AssertThat(outer.PendingDisplay!.Context.Color).IsEqual(42);
            var offline = BattleSession.FromJson(BattleSetupJson.Serialize(request.Setup), request.Data.ExportJson());
            offline.SelectAttack(0, 0);
            for (int step = 0; step < 100 && offline.Result is null; step++)
            {
                if (offline.PendingPause is { } pause) AssertThat(offline.Acknowledge(pause.Sequence)).IsTrue();
                else AssertThat(offline.Advance()).IsTrue();
            }
            AssertThat(offline.Result!.EventHash).IsEqual(request.Session.Result!.EventHash);
            AssertThat(System.Text.Json.JsonSerializer.Serialize(offline.Result)).IsEqual(System.Text.Json.JsonSerializer.Serialize(request.Session.Result));
            host.AssertHealthy();
        }
        finally { host.Main.UpdateCompleted -= Sample; Engine.MaxFps = previousMaxFps; }
    }

    [TestCase(0, Timeout = 60000)]
    [TestCase(7, Timeout = 60000)]
    public async Task Story_reports_an_unbound_palette_bank_before_receipting_or_merging_the_private_script(int paletteId)
    {
        using var fixture = new AuthoredStoryFixture("Win", battleScreenPaletteId: paletteId, battleScreenNight: true);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.FromArguments(
            "--story-profile", fixture.StoryUri, "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "1"));
        int previousMaxFps = Engine.MaxFps;
        try
        {
            Engine.MaxFps = 60;
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Dialogue?.Session?.PendingDisplay is not null);
            await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
            var trigger = host.Main.Dialogue!.Session!;
            var request = trigger.PendingBattle!;
            var initialContext = trigger.Context;
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.Resolving);
            await host.Wait(() => request.Session.PendingPause?.Kind == "waitForAnyKey"
                && host.Main.StoryBattleMode == StoryBattlePresentation.HookDialogue);
            host.Tap(Key.Up);
            string? failure = null;
            try { await host.Wait(() => host.Main.Failure is not null); }
            catch (InvalidOperationException error) { failure = error.Message; }
            AssertThat(failure is not null && failure.Contains($"Story battle screen palette {paletteId}/night is not bound by the native story profile.", StringComparison.Ordinal)).IsTrue();
            AssertThat(request.Session.PendingPause!.Kind).IsEqual("toggleDayNightPalette");
            AssertThat(request.Session.Result is null).IsTrue();
            AssertThat(trigger.Context).IsEqual(initialContext);
            AssertThat(ReferenceEquals(trigger.PendingBattle, request)).IsTrue();
        }
        finally { Engine.MaxFps = previousMaxFps; }
    }

    [TestCase(0, Timeout = 60000)]
    [TestCase(7, Timeout = 60000)]
    public async Task Story_uses_its_native_palette_and_real_screen_completion_before_owned_dialogue(int paletteId)
    {
        using var fixture = new AuthoredStoryFixture("Win", battleScreenPaletteId: paletteId);
#if DEBUG
        string exportDirectory = ".artifacts/427/story-export/" + Guid.NewGuid().ToString("N");
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.FromArguments(
            "--story-profile", fixture.StoryUri, "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "1",
            "--battle-export-directory", exportDirectory));
#else
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.FromArguments(
            "--story-profile", fixture.StoryUri, "--battle-visual-profile", fixture.VisualUri, "--battle-seed", "1"));
#endif
        int previousMaxFps = Engine.MaxFps;
        ScreenTransitionSession? fade = null;
        bool completed = false, premature = false;
#if DEBUG
        AcceptedBattleExportAssertions.Export? exported = null;
        Exception? exportError = null;
#endif
        void Sample()
        {
#if DEBUG
            if (exported is null && exportError is null && host.Main.StoryBattle is not null
                && host.Main.Dialogue?.Session?.PendingBattle is { } accepted)
            {
                try { exported = AcceptedBattleExportAssertions.Read(host.Main, accepted, exportDirectory); }
                catch (Exception error) { exportError = error; }
            }
#endif
            if (host.Main.ActiveStoryBattleTransition is { Spec.Kind: ScreenTransitionKind.FadeOut } current)
                fade ??= current;
            completed |= fade?.IsCompleted == true;
            if (fade is { IsCompleted: false } && host.Main.StoryBattle?.PendingPause?.Kind != "fadeOut") premature = true;
        }
        host.Main.UpdateCompleted += Sample;
        try
        {
            Engine.MaxFps = 60;
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Dialogue?.Session?.PendingDisplay is not null);
            await host.Wait(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
#if DEBUG
            if (exportError is not null) throw exportError;
            AssertThat(exported is not null).IsTrue();
#endif
            var trigger = host.Main.Dialogue!.Session!;
            var request = trigger.PendingBattle!;
            var session = request.Session;
            var outerContext = trigger.Context;
            AssertThat(request.Setup.State.Script.Palette.PaletteId == paletteId).OverrideFailureMessage(
                "Story setup must capture the actually bound native palette identity.").IsTrue();
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.TargetMenu);
            AssertThat(session.Current.Phase).IsEqual(ClassicBattlePhase.Selecting);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.Resolving);
            AssertThat(session.Current.Phase).IsEqual(ClassicBattlePhase.Resolving);
            await host.Wait(() => session.PendingPause?.Kind == "waitForAnyKey"
                && host.Main.StoryBattleMode == StoryBattlePresentation.HookDialogue);
            host.Tap(Key.Up);
            int before = host.Updates;
            await host.Wait(() => host.Updates >= before + 4);
            AssertThat(host.Main.ActiveStoryBattleTransition is not null).OverrideFailureMessage(
                "Story battle fades must use the existing real screen transition driver before ACK.").IsTrue();
            AssertThat(session.PendingPause!.Kind).IsEqual("fadeOut");
            AssertThat(host.Main.ActiveStoryBattleTransition!.Spec.PaletteId).IsEqual(paletteId);
            await host.Wait(() => session.PendingPause?.Kind == "display");
            AssertThat(completed).IsTrue();
            AssertThat(premature).IsFalse();
            AssertThat(trigger.Context).IsEqual(outerContext);
            AssertThat(session.PendingPause!.Dialogue!.Context.Box).IsEqual("lower");
            AssertThat(host.Main.Display!.DisplayBox).IsEqual("lower");
            AssertThat(host.Main.Display.Session!.TextColor).IsEqual(42);
            AssertThat(host.Main.Display.Session.DelayMilliseconds).IsEqual(24);
            await host.Wait(() => host.Main.Display.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.StoryBattle is null && trigger.PendingDisplay is not null);
            AssertThat(trigger.PendingDisplay!.Context.Color).IsEqual(42);
            AssertThat(host.Main.Display.Session!.TextColor).IsEqual(42);
#if DEBUG
            var offline = BattleSession.FromJson(exported!.SetupJson, exported.FixedJson);
            offline.SelectAttack(0, 0);
            for (int action = 0; action < 100 && offline.Result is null; action++)
            {
                if (offline.PendingPause is { } pause) AssertThat(offline.Acknowledge(pause.Sequence)).IsTrue();
                else AssertThat(offline.Advance()).IsTrue();
            }
            AssertThat(offline.Result is not null).IsTrue();
            AssertThat(offline.Result!.EventHash).IsEqual(session.Result!.EventHash);
            AssertThat(System.Text.Json.JsonSerializer.Serialize(offline.Result)).IsEqual(System.Text.Json.JsonSerializer.Serialize(session.Result));
#endif
            host.AssertHealthy();
        }
        finally
        {
            host.Main.UpdateCompleted -= Sample;
            Engine.MaxFps = previousMaxFps;
        }
    }
}
