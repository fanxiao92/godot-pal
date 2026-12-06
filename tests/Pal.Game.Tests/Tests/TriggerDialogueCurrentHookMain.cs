using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Game.Battle;
using Pal.Game.Dialogue;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

internal static partial class TriggerDialogueCurrentHookContracts
{
#if DEBUG
    internal static async Task MainInitialName(int firstName, int secondName)
    {
        string exportDirectory = ".artifacts/current-hook-name/" + Guid.NewGuid().ToString("N");
        string exportPath = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../..", exportDirectory));
        try
        {
            using var input = new TriggerDialogueCurrentHookInput(first: true, "live20", forMain: true, initialFirstName: firstName);
            using var host = new CurrentHookMainHost(input, exportDirectory);
            BattleSetup? accepted = null;
            int[]? ownerNames = null;
            Exception? boundaryFailure = null;
            void CaptureAccepted()
            {
                if (accepted is not null || boundaryFailure is not null
                    || host.Main.StoryBattleMode != StoryBattlePresentation.AttackMenu) return;
                try
                {
                    var request = host.Main.Dialogue!.Session!.PendingBattle!;
                    accepted = request.Session.Setup;
                    ownerNames = request.Setup.CombatRoleIds
                        .Select(role => host.Main.RoleLiveState!.GetField(role, 3)).ToArray();
                    _ = AcceptedBattleExportAssertions.Read(host.Main, request, exportDirectory);
                }
                catch (Exception error) { boundaryFailure = error; }
            }
            host.Main.UpdateCompleted += CaptureAccepted;
            try
            {
                await host.Wait(() => host.Main.Dialogue?.Session is not null && host.Main.Display is not null);
                var outer = host.Main.Dialogue!.Session!;
                host.Tap(Key.Enter);
                await host.WaitDisplay(() => outer.PendingDisplay is not null
                    && ReferenceEquals(host.Main.Display!.Session, outer.PendingDisplay.Display)
                    && host.Main.Display.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
                host.Tap(Key.Space);
                await host.Wait(() => accepted is not null || boundaryFailure is not null);
                if (boundaryFailure is not null) throw boundaryFailure;
                int[] expectedNames = [firstName, secondName];
                AssertThat(input.Content.Players.Select(player => player.NameObjectId!.Value).ToArray()).IsEqual(expectedNames);
                AssertThat(ownerNames!.SequenceEqual(expectedNames)
                    && accepted!.State.Roles.OrderBy(role => role.RoleId).Select(role => role.NameWord).SequenceEqual(expectedNames))
                    .OverrideFailureMessage("Standard authored Name must reach Main owner and accepted Setup.").IsTrue();
                AssertThat(ownerNames).IsEqual(expectedNames);
                AssertThat(accepted!.State.Roles.OrderBy(role => role.RoleId).Select(role => role.NameWord).ToArray()).IsEqual(expectedNames);
            }
            finally { host.Main.UpdateCompleted -= CaptureAccepted; }
        }
        finally { if (Directory.Exists(exportPath)) Directory.Delete(exportPath, recursive: true); }
    }
#endif

    // The only formal Game bridge proof. Every command/receipt in this method belongs to
    // Main's actual Input/Process owners; it never Selects, Advances or ACKs BattleSession.
    internal static async Task MainBridge(bool first, string mode)
    {
        using var input = new TriggerDialogueCurrentHookInput(first, mode, forMain: true);
        using var host = new CurrentHookMainHost(input);
        await host.Wait(() => host.Main.Dialogue?.Session is not null && host.Main.Display is not null);
        var trigger = host.Main.Dialogue!;
        var outer = trigger.Session!;
        var display = host.Main.Display!;
        using var effects = new DisplayEffectsObserver(display);
        var world = trigger.FirstBattleWorld ?? throw new InvalidOperationException("Main has no actual owner world.");
        // Mandatory native/runtime-name input check. Requires the writer's lossless native
        // role-metadata transport fix; do not weaken it to fixed player declarations,
        // project battle players, or add a production Name fallback.
        AssertThat(input.Content.Players.Select(player => player.NameObjectId).SequenceEqual(new int?[] { 37, 0 })).IsTrue();
        foreach (var player in input.Content.Players)
            AssertThat(host.Main.RoleLiveState!.GetField(player.RoleId, 3)).IsEqual(player.NameObjectId!.Value);
        AssertThat(world.ObjectScripts.Count).IsEqual(0);
        // A real setter invocation, with the actual Story/first-battle file key and owner.
        // It changes only the same explicit live bank word used by the original test.
        if (mode != "absent-seed")
        {
            var setter = new TriggerScriptSession(input.Events, input.Language, world);
            setter.Start(input.FileId, "setter", input.Caller);
            AssertThat(setter.Phase).IsEqual(TriggerScriptPhase.Completed);
            AssertThat(world.ObjectScripts.Count).IsEqual(1);
            AssertThat(world.ObjectScripts[(0, 1)]).IsEqual(input.Future ? 0 : input.Dying);
        }
        using var observer = new DisplayPollObserver(display);
        host.Tap(Key.Enter); // real Story/world search route
        await host.WaitDisplay(() => outer.PendingDisplay is not null);
        var prelude = outer.PendingDisplay!;
        Guid callId = outer.CallId;
        Guid source = outer.SourceRequestId ?? throw new InvalidOperationException("Missing actual interaction source.");
        AssertThat(source == Guid.Empty || callId == Guid.Empty).IsFalse();
        AssertThat((outer.Caller, outer.ReturnEntry)).IsEqual((input.Caller, input.RootEntry));
        AssertThat(prelude.MessageReferences[0].StartMessageId).IsEqual(first ? 1 : 61);
        AssertThat(prelude.Context.PortraitId).IsEqual(first ? 0 : 7);
        await host.WaitDisplay(() => ReferenceEquals(observer.ObservedProducer, prelude.Display)
            && observer.FirstNonTyping is not null);
        AssertThat(observer.FirstNonTyping!.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
        AssertThat(observer.FirstNonTyping.VisibleText).IsEqual(input.Prelude);
        string BeforePrelude() => JsonSerializer.Serialize(new { outer.Phase, outer.Caller, outer.ReturnEntry,
            outer.CallId, outer.SourceRequestId, outer.CurrentPosition, Bank = BankWords(world.ObjectScripts),
            Roles = RoleWords(host.Main.RoleLiveState!), Owner = OuterOwner(host, first) });
        observer.Arm(() => BeforePrelude());
        host.Tap(Key.Space);
        await host.WaitDisplay(() => observer.Eligible is not null);
        observer.AssertCompleted(prelude.Display);
        await host.Wait(() => host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
        var request = outer.PendingBattle ?? throw new InvalidOperationException("Main did not retain the real request.");
        var battle = request.Session;
        AssertThat(request.Caller).IsEqual(input.Caller);
        AssertThat(ReferenceEquals(host.Main.StoryBattle, battle)).IsTrue();
        using var expectedInitialRandom = input.CreateOriginal();
        AssertThat(battle.Setup.RandomState).IsEqual(expectedInitialRandom.CurrentState);
        AssertThat(battle.Setup.State.ObjectScripts.Single(row => row.ObjectId == 0 && row.SlotIndex == 1).Entry).IsEqual(input.Dying);
        AssertThat(battle.Setup.State.Roles.Single(role => role.RoleId == 0).Hp).IsEqual(first ? 97 : 100);
        AssertThat(battle.Setup.State.Roles.Single(role => role.RoleId == 1).Hp).IsEqual(first ? 57 : 60);
        string Parked() => BattleSetupJson.Serialize(outer.CaptureBattleSetup(request.Setup.DataVersion, request.Setup.Configuration));
        string parked = Parked();
        void Reject(Action operation)
        {
            var active = outer.PendingBattle?.Session;
            var activeCurrent = active?.Current;
            string? activeState = active is null ? null : BattleSetupJson.Serialize(active.Setup with { State = active.State });
            var prior = (BattleCurrent: battle.Current, State: BattleSetupJson.Serialize(request.Setup with { State = battle.State }),
                Owner: Parked(), Producer: display.Session, Snapshot: display.Current, OwnerRequest: OuterOwner(host, first),
                Effects: effects.Capture(), Updates: host.Updates);
            operation();
            AssertThat(ReferenceEquals(battle.Current, prior.BattleCurrent)).IsTrue();
            AssertThat(BattleSetupJson.Serialize(request.Setup with { State = battle.State })).IsEqual(prior.State);
            AssertThat(Parked()).IsEqual(prior.Owner);
            AssertThat(ReferenceEquals(display.Session, prior.Producer) && ReferenceEquals(display.Current, prior.Snapshot)).IsTrue();
            AssertThat(OuterOwner(host, first)).IsEqual(prior.OwnerRequest);
            AssertThat(effects.Capture().Equals(prior.Effects)).IsTrue();
            AssertThat(host.Updates).IsEqual(prior.Updates);
            AssertThat(ReferenceEquals(outer.PendingBattle?.Session, active)).IsTrue();
            AssertThat(ReferenceEquals(active?.Current, activeCurrent)).IsTrue();
            if (active is not null) AssertThat(BattleSetupJson.Serialize(active.Setup with { State = active.State })).IsEqual(activeState);
        }
        Reject(() => AssertThat(trigger.AcknowledgeBattle(request.Id, null)).IsFalse());
        Reject(() => AssertThat(CompleteOuter(host, first, source, outer)).IsFalse());
        // Preserve slot identity: the first fixture's second member targets slot1; Story both target0.
        await host.TapAtUpdate(Key.Enter, () => host.Main.StoryBattleMode == StoryBattlePresentation.TargetMenu);
        await host.TapAtUpdate(Key.Enter, () => host.Main.StoryBattleMode == StoryBattlePresentation.AttackMenu);
        await host.TapAtUpdate(Key.Enter, () => host.Main.StoryBattleMode == StoryBattlePresentation.TargetMenu);
        if (first) await host.TapAtUpdate(Key.Down, () => host.Main.StoryBattleMode == StoryBattlePresentation.TargetMenu);
        await host.TapAtUpdate(Key.Enter, () => host.Main.StoryBattleMode == StoryBattlePresentation.Resolving);
        DialogueDisplaySession? lastPrivateProducer = null;
        int? previousPrivateSequence = null;
        int privateDisplays = 0;
        if (!input.Zero)
        {
            await PrivateDisplay(input.HookText, false);
            if (input.Friend) await PrivateDisplay(input.FriendText, true);
        }
        else
        {
            bool dyingHook = false;
            void SampleNoHook() => dyingHook |= battle.PendingPause is { Kind: "roleHook" or "display" };
            host.Main.UpdateCompleted += SampleNoHook;
            try
            {
                await host.Wait(() => battle.Current.Players[1].Hp < (first ? 57 : 60));
                AssertThat(battle.Current.Players[1].Hp).IsGreater(0);
                AssertThat(battle.State.ObjectScripts.Single(row => row.ObjectId == 0 && row.SlotIndex == 1).Entry).IsEqual(0);
                AssertThat(dyingHook).IsFalse();
                AssertThat(outer.PendingDisplay is null && outer.PendingBattleHook is null && outer.RunningBattleHook is null).IsTrue();
            }
            finally { host.Main.UpdateCompleted -= SampleNoHook; }
        }
        if (input.Friend)
        {
            AssertThat(battle.Current.Phase).IsEqual(ClassicBattlePhase.Resolving);
            AssertThat(battle.Current.Players[1].Hp).IsEqual(0);
            AssertThat(battle.Current.Players[0].Hp).IsEqual(first ? 97 : 100);
            AssertThat(battle.Result is null).IsTrue();
            AssertThat(Parked()).IsEqual(parked);
            AssertThat(world.ObjectScripts[(37, 0)]).IsEqual(first ? 0xA9B5 : 0);
            AssertThat(battle.State.ObjectScripts.Single(row => row.ObjectId == 37 && row.SlotIndex == 0).Entry).IsEqual(32);
            Reject(() => AssertThat(CompleteOuter(host, first, source, outer)).IsFalse());
            AssertThat(privateDisplays).IsEqual(2);
            return; // original bounded friend-death case remains active
        }
        // Main owns feedback/settlement confirmations too; observe their real update boundaries.
        for (int stage = 0; stage < 16 && outer.PendingDisplay is null; stage++)
        {
            // Each action owns blocking feedback. Observe its real entry/exit within
            // the existing finite stage loop rather than awaiting a whole round at once.
            bool feedback = host.Main.StoryBattleMode == StoryBattlePresentation.Feedback;
            await host.Wait(() => outer.PendingDisplay is not null || (feedback
                ? host.Main.StoryBattleMode != StoryBattlePresentation.Feedback
                : host.Main.StoryBattleMode is StoryBattlePresentation.Feedback
                    or StoryBattlePresentation.Settlement or StoryBattlePresentation.AttackMenu));
            if (outer.PendingDisplay is not null) break;
            if (feedback || host.Main.StoryBattleMode == StoryBattlePresentation.Feedback) continue;
            AssertThat(host.Main.StoryBattleMode).IsEqual(StoryBattlePresentation.Settlement);
            await host.TapAtUpdate(Key.Enter, () => outer.PendingDisplay is not null
                || host.Main.StoryBattleMode == StoryBattlePresentation.Settlement);
        }
        var completion = battle.Result ?? throw new InvalidOperationException("Main has no actual completion.");
        AssertThat(battle.OwnsResult(completion)).IsTrue();
        AssertThat(completion.Outcome).IsEqual(ClassicBattlePhase.Won);
        AssertThat(completion.ExperienceGranted).IsEqual(0); AssertThat(completion.CashGranted).IsEqual(0);
        var hookOutcomes = completion.ScriptOutcomes.Where(outcome => outcome.Context == "roleHook").ToArray();
        AssertThat(hookOutcomes.Length).IsEqual(input.Zero ? 0 : 1);
        if (!input.Zero)
        {
            AssertThat((hookOutcomes[0].ScriptAddress, hookOutcomes[0].Caller, hookOutcomes[0].ReturnEntry, hookOutcomes[0].Success))
                .IsEqual((input.Dying, 1, (int?)input.Dying, true));
            AssertThat(completion.State.Script.LastCaller).IsEqual(1);
        }
        AssertThat(completion.ScriptOutcomes.Any(outcome => outcome.Context == "battleEnd")).IsFalse();
        AssertThat(BattleSetupJson.Serialize(request.Setup with { State = completion.State with
            { Roles = host.Main.RoleLiveState!.Roles.Values.OrderBy(role => role.RoleId).ToArray() } }))
            .IsEqual(BattleSetupJson.Serialize(request.Setup with { State = completion.State }));
        AssertThat(world.ObjectScripts[(0, 1)]).IsEqual(input.Dying);
        AssertThat(world.ObjectScripts[(37, 0)]).IsEqual(input.SecondOrder ? 32 : first ? 0xA9B5 : 0);
        AssertThat((outer.Caller, outer.ReturnEntry, outer.CallId, outer.SourceRequestId).Equals((input.Caller, input.RootEntry, callId, (Guid?)source))).IsTrue();
        AssertThat(outer.PendingBattle is null).IsTrue();
        var victory = outer.PendingDisplay ?? throw new InvalidOperationException("No real post-owned display.");
        AssertThat(victory.Id == prelude.Id || ReferenceEquals(victory.Display, lastPrivateProducer)).IsFalse();
        AssertThat(victory.MessageReferences[0].StartMessageId).IsEqual(first ? 2 : 62);
        AssertThat(victory.Context.PortraitId).IsEqual(first ? 0 : 8);
        Reject(() => AssertThat(trigger.AcknowledgeBattle(request.Id, completion)).IsFalse());
        Reject(() => AssertThat(CompleteOuter(host, first, source, outer)).IsFalse());
        await host.WaitDisplay(() => ReferenceEquals(display.Session, victory.Display)
            && ReferenceEquals(observer.ObservedProducer, victory.Display) && observer.FirstNonTyping is not null);
        AssertThat(observer.FirstNonTyping!.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
        AssertThat(observer.FirstNonTyping.VisibleText).IsEqual(input.Victory);
        observer.Arm(() => (Roles: RoleWords(host.Main.RoleLiveState!), Bank: BankWords(world.ObjectScripts)));
        host.Tap(Key.Space);
        await host.WaitDisplay(() => observer.Eligible is not null);
        observer.AssertCompleted(victory.Display);
        await host.Wait(() => outer.Phase == TriggerScriptPhase.Completed && OuterCleared(host, first));
        AssertThat(outer.CurrentPosition!.SourceAddress).IsEqual(first ? 0x0A32 : input.Future ? 7 : 6);
        AssertThat(world.Objects.Single(obj => obj.Id == input.Caller).TriggerEntry).IsEqual(input.RootEntry);
        AssertThat(outer.AcknowledgeDisplay(victory.Id)).IsFalse();
        AssertThat(trigger.AcknowledgeBattle(request.Id, completion)).IsFalse();
        AssertThat(CompleteOuter(host, first, source, outer)).IsFalse();
        AssertThat(privateDisplays).IsEqual(input.Zero ? 0 : 1);
        if (mode == "warmup")
        {
            // The next request is again created by actual Main search; old results cannot own it.
            // The exact50/100ms return policy remains asserted by NarrowFontAndStart.
            // Here the existing100ms floor is only a real-clock input precondition, observed
            // at Main.UpdateCompleted; no Core Update call drives the Game owner.
            ulong completedAt = Time.GetTicksMsec();
            await host.Wait(() => first ? Time.GetTicksMsec() - completedAt >= 100 : !host.Main.Interaction!.BlocksSceneUpdates);
            host.Tap(Key.Enter);
            await host.WaitDisplay(() => outer.PendingDisplay is not null && outer.SourceRequestId != source);
            var nextPrelude = outer.PendingDisplay!;
            Guid nextSource = outer.SourceRequestId!.Value;
            AssertThat(nextSource == Guid.Empty).IsFalse();
            await host.WaitDisplay(() => observer.FirstNonTyping is not null
                && ReferenceEquals(observer.ObservedProducer, nextPrelude.Display) && ReferenceEquals(display.Session, nextPrelude.Display));
            observer.Arm(() => RoleWords(host.Main.RoleLiveState!)); host.Tap(Key.Space);
            await host.WaitDisplay(() => observer.Eligible is not null); observer.AssertCompleted(nextPrelude.Display);
            await host.Wait(() => outer.PendingBattle is not null);
            var next = outer.PendingBattle!;
            AssertThat(next.Id == request.Id || ReferenceEquals(next.Session, battle)).IsFalse();
            AssertThat(next.Setup.RandomState).IsEqual(completion.RandomState);
            AssertThat(next.Session.OwnsResult(completion)).IsFalse();
            Reject(() => AssertThat(trigger.AcknowledgeBattle(next.Id, completion)).IsFalse());
            Reject(() => AssertThat(trigger.AcknowledgeBattle(request.Id, completion)).IsFalse());
        }

        async Task PrivateDisplay(string text, bool friend)
        {
            await host.Wait(() => battle.PendingPause is { Kind: "display" } && display.Session is not null
                && host.Main.StoryBattleMode == StoryBattlePresentation.HookDialogue);
            var pause = battle.PendingPause!;
            var producer = display.Session!; // the actual producer Main constructed and bound
            AssertThat(pause.Sequence == previousPrivateSequence || ReferenceEquals(producer, lastPrivateProducer)
                || ReferenceEquals(producer, prelude.Display)).IsFalse();
            int caller = friend ? 0 : 1;
            AssertThat(pause.Caller).IsEqual(caller);
            AssertThat(pause.Dialogue!.Context.PortraitId).IsEqual(first ? 0 : 7);
            AssertThat(display.DisplayBox).IsEqual(pause.Dialogue.Context.Box);
            AssertThat(producer.TextColor).IsEqual(pause.Dialogue.Context.Color);
            AssertThat(producer.DelayMilliseconds).IsEqual(pause.Dialogue.Context.DelayMilliseconds);
            int displayAddress = friend || input.RandomBranch ? 33 : input.Seed ? first ? 0xA96F : 41 : input.Future ? 25 : 21;
            AssertThat(pause.ScriptAddress).IsEqual(displayAddress);
            AssertThat(battle.Events.Any(item => item.Pause is { Kind: "roleHook" } entry
                && entry.ScriptAddress == (friend ? 32 : input.Dying) && entry.Caller == caller)).IsTrue();
            AssertThat(ReferenceEquals(outer.PendingBattle, request)).IsTrue();
            AssertThat(outer.PendingBattleHook is null && outer.RunningBattleHook is null && outer.PendingDisplay is null).IsTrue();
            AssertThat((outer.Caller, outer.ReturnEntry, outer.CallId, outer.SourceRequestId).Equals((input.Caller, input.RootEntry, callId, (Guid?)source))).IsTrue();
            AssertThat(Parked()).IsEqual(parked);
            AssertThat(world.ObjectScripts[(37, 0)]).IsEqual(first ? 0xA9B5 : 0);
            await host.WaitDisplay(() => ReferenceEquals(display.Session, producer)
                && ReferenceEquals(observer.ObservedProducer, producer) && observer.FirstNonTyping is not null);
            AssertThat(observer.FirstNonTyping!.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
            AssertThat(observer.FirstNonTyping.VisibleText).IsEqual(text);
            if (input.Title) AssertThat(observer.FirstNonTyping.TitleText).IsEqual(first ? "Z:" : "G:");
            Reject(() => AssertThat(outer.AcknowledgeDisplay(prelude.Id)).IsFalse());
            Reject(() => AssertThat(trigger.AcknowledgeBattle(request.Id, null)).IsFalse());
            Reject(() => AssertThat(CompleteOuter(host, first, source, outer)).IsFalse());
            // Foreign COMPLETED display is public view interference, never a Core receipt.
            var foreignProducer = new DialogueDisplaySession(pause.Dialogue.Content, pause.Dialogue.Context.Color, 0);
            while (foreignProducer.Current.Phase != DialogueDisplayPhase.Completed)
                foreignProducer.Update(int.MaxValue, advancePressed: true, acceleratePressed: true);
            var foreign = new TriggerDialogueRequest(Guid.NewGuid(), pause.Dialogue.Context,
                [new(new("battle", "setup", pause.ScriptAddress), 0, 1)], pause.Dialogue.Content, foreignProducer);
            display.Start(foreign, input.Font, Portrait(input, pause.Dialogue.Context.PortraitId), Prompts(input), Palette(input));
            int before = host.Updates;
            await host.Wait(() => host.Updates > before);
            AssertThat(ReferenceEquals(battle.PendingPause, pause)).IsTrue();
            AssertThat(producer.Current.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
            AssertThat(Parked()).IsEqual(parked);
            // Restore the exact Main-created producer through the existing public display API.
            // No pause is acknowledged here, and the producer is never manually advanced.
            display.Start(foreign with { Id = Guid.NewGuid(), Display = producer }, input.Font,
                Portrait(input, pause.Dialogue.Context.PortraitId), Prompts(input), Palette(input));
            await host.WaitDisplay(() => ReferenceEquals(display.Session, producer) && display.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance);
            var waiting = (Pause: battle.PendingPause, Current: battle.Current,
                State: BattleSetupJson.Serialize(request.Setup with { State = battle.State }), Outer: Parked(), Owner: OuterOwner(host, first));
            observer.Arm(() => (Pause: battle.PendingPause, Current: battle.Current,
                State: BattleSetupJson.Serialize(request.Setup with { State = battle.State }), Outer: Parked(), Owner: OuterOwner(host, first)));
            bool receiptCaptured = false;
            bool receiptWasOwned = false;
            void FirstMainReceipt()
            {
                if (observer.Eligible is null || receiptCaptured) return;
                receiptCaptured = true;
                receiptWasOwned = battle.PendingPause?.Sequence != pause.Sequence;
            }
            host.Main.UpdateCompleted += FirstMainReceipt;
            try { host.Tap(Key.Space); await host.Wait(() => receiptCaptured); }
            finally { host.Main.UpdateCompleted -= FirstMainReceipt; }
            observer.AssertCompleted(producer);
            AssertThat(observer.EligibleOwner!.Equals(waiting)).IsTrue(); // display completion precedes Main ACK
            AssertThat(receiptWasOwned).IsTrue();
            AssertThat(Parked()).IsEqual(parked);
            AssertThat(battle.State.Script.LastCaller).IsEqual(caller);
            int finalAddress = friend || input.RandomBranch ? 34 : input.SecondOrder ? 27 : input.Future ? 26 : input.Seed ? first ? 0xA970 : 42 : 22;
            AssertThat(battle.Events.Last(item => item.Script is not null).Script!.ScriptAddress).IsEqual(finalAddress);
            AssertThat(battle.State.ObjectScripts.Single(row => row.ObjectId == 0 && row.SlotIndex == 1).Entry).IsEqual(input.Dying);
            if (input.SecondOrder) AssertThat(battle.State.ObjectScripts.Single(row => row.ObjectId == 37 && row.SlotIndex == 0).Entry).IsEqual(32);
            AssertThat(world.ObjectScripts[(37, 0)]).IsEqual(first ? 0xA9B5 : 0);
            lastPrivateProducer = producer;
            previousPrivateSequence = pause.Sequence;
            privateDisplays++;
        }
    }

    private static bool CompleteOuter(CurrentHookMainHost host, bool first, Guid source, TriggerScriptSession session) => first
        ? host.Main.Battle!.CompleteTrigger(source, session, 0) : host.Main.Interaction!.CompleteTrigger(source, session, 0);
    private static string OuterOwner(CurrentHookMainHost host, bool first) => first
        ? JsonSerializer.Serialize(new { host.Main.Battle!.Current, host.Main.Battle.PendingTrigger, host.Main.Battle.PendingRequestId })
        : JsonSerializer.Serialize(new { host.Main.Interaction!.Current, host.Main.Interaction.Phase, host.Main.Interaction.PendingTrigger });
    private static bool OuterCleared(CurrentHookMainHost host, bool first) => first
        ? host.Main.Battle!.PendingTrigger is null && host.Main.Battle.PendingRequestId == Guid.Empty
        : host.Main.Interaction!.PendingTrigger is null;

    private sealed class DisplayEffectsObserver : IDisposable
    {
        private readonly PalDialogueDisplay display;
        private int updates, palettes, restores;
        private Exception? failure;
        internal DisplayEffectsObserver(PalDialogueDisplay display)
        {
            this.display = display; display.UpdateCompleted += Updated; display.ActivePaletteChanged += Palette;
            display.BackgroundRestoreRequested += Restored; display.Failed += Failed;
        }
        private void Updated() => updates++;
        private void Palette(Color[] _) => palettes++;
        private void Restored() => restores++;
        private void Failed(Exception error) => failure ??= error;
        internal object Capture() => (display.DisplayBox, updates, palettes, restores, failure,
            string.Join(",", display.GetChildren().Select(node => node.GetInstanceId())),
            display.GetNodeOrNull<PalDialoguePaletteSurface>("IndexedBackground")?.GetRenderedPixel(0, 0));
        public void Dispose()
        {
            display.UpdateCompleted -= Updated; display.ActivePaletteChanged -= Palette;
            display.BackgroundRestoreRequested -= Restored; display.Failed -= Failed;
        }
    }

    private sealed class CurrentHookMainHost : IDisposable
    {
        internal Main Main { get; } = new();
        private readonly ISceneRunner runner;
        private readonly int previousMaxFps = Engine.MaxFps;
        internal int Updates { get; private set; }
        private string? failure;
        internal CurrentHookMainHost(TriggerDialogueCurrentHookInput input, string? exportDirectory = null)
        {
            Engine.MaxFps = 60;
            try
            {
                string[] arguments = input.First ? ["--m4-first-battle-profile", input.ProfileUri,
                    "--m4-first-battle-language", "en"] : ["--story-profile", input.ProfileUri,
                    "--battle-visual-profile", input.VisualUri!, "--story-language", "en", "--battle-seed", input.ConfigurationSeed.ToString(System.Globalization.CultureInfo.InvariantCulture)];
                if (exportDirectory is not null) arguments = [.. arguments, "--battle-export-directory", exportDirectory];
                var selected = GameSceneConfiguration.FromArguments(arguments);
                if (input.First) Main.Configure(selected, input.ConfigurationSeed); else Main.Configure(selected);
                Main.Failed += Fail; Main.UpdateCompleted += Updated;
                var container = new Node(); container.AddChild(Main);
                runner = ISceneRunner.Load(container, autoFree: true);
            }
            catch
            {
                Engine.MaxFps = previousMaxFps;
                throw;
            }
        }
        private void Fail(string error) => failure ??= error;
        private void Updated() => Updates++;
        private void Healthy() { if (failure is not null || Main.Failure is not null) throw new InvalidOperationException(failure ?? Main.Failure); }
        internal void Tap(Key key) { runner.SimulateKeyPress(key); runner.SimulateKeyRelease(key); }
        internal Task Wait(Func<bool> condition) => Wait(condition, displayBoundary: false);
        internal Task WaitDisplay(Func<bool> condition) => Wait(condition, displayBoundary: true);
        private async Task Wait(Func<bool> condition, bool displayBoundary)
        {
            bool captured = false;
            void Sample() { if (condition()) captured = true; }
            var display = displayBoundary ? Main.Display ?? throw new InvalidOperationException("No actual display owner.") : null;
            if (display is not null) display.UpdateCompleted += Sample;
            else Main.UpdateCompleted += Sample;
            try
            {
                for (int i = 0; i < 120; i++) { Healthy(); if (captured) return; await runner.AwaitIdleFrame(); }
                Healthy(); AssertThat(captured).IsTrue();
            }
            finally
            {
                if (display is not null) display.UpdateCompleted -= Sample;
                else Main.UpdateCompleted -= Sample;
            }
        }
        internal async Task TapAtUpdate(Key key, Func<bool> expected)
        {
            bool captured = false, value = false;
            void First() { if (captured) return; value = expected(); captured = true; }
            Main.UpdateCompleted += First;
            try { Tap(key); await Wait(() => captured); AssertThat(value).IsTrue(); }
            finally { Main.UpdateCompleted -= First; }
        }
        public void Dispose()
        {
            try
            {
                foreach (var key in new[] { Key.Enter, Key.Space, Key.Down }) runner.SimulateKeyRelease(key);
                Main.Failed -= Fail; Main.UpdateCompleted -= Updated;
                var children = Main.GetChildren().ToArray(); runner.Dispose();
                AssertThat(GodotObject.IsInstanceValid(Main)).IsFalse();
                foreach (var child in children) AssertThat(GodotObject.IsInstanceValid(child)).IsFalse();
                GC.Collect(); GC.WaitForPendingFinalizers();
            }
            finally { Engine.MaxFps = previousMaxFps; }
        }
    }
}
