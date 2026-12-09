using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Legacy;
using Pal.Core.State;
using Pal.Game.Dialogue;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

internal static partial class TriggerDialogueCurrentHookContracts
{
    // Same PalTriggerDialogue + same narrow loaded font for Start/glyph priority. The
    // legal Original Session completion below is ONLY a precondition for this warmup;
    // its direct Core acknowledgements are never reported as a rendered Game bridge.
    internal static async Task NarrowFontAndStart(bool first, string mode)
    {
        using var input = new TriggerDialogueCurrentHookInput(first, mode);
        if (mode is not ("warmup" or "live-zero")) throw new ArgumentOutOfRangeException(nameof(mode));
        var roles = new RoleLiveState(input.Content.InitialRoles.Values.ToArray());
        using var random = input.CreateOriginal();
        var scene = first ? input.StaticFiles!.Static.Scene : input.StoryFiles!.Static.Scene;
        FirstMandatoryBattleSession? facade = null;
        NpcInteractionSession? interaction = null;
        DynamicEventWorld world;
        if (first)
        {
            var exploration = NativeExplorationProfile.Load(input.FirstProfile!.StaticProfile, scene);
            input.FirstProfile.ValidateStatic(scene, exploration);
            facade = input.FirstProfile.CreateSession(scene.SceneId, exploration);
            var ids = facade.Rules.Objects.Select(obj => (int)obj.Id).ToHashSet();
            var rules = facade.Rules.WithObjects(facade.Rules.Objects.Concat(input.FirstResources!.GlobalObjects.Where(obj => !ids.Contains(obj.Id))));
            world = DynamicEventWorld.ForHost(rules, facade.Current.Leader, scene.SceneId,
                scene.WScriptOnEnter, scene.WScriptOnTeleport, roles, [0, 1]);
        }
        else
        {
            world = DynamicEventWorld.ForHost(input.Story!.Exploration.Rules, input.Story.Exploration.Leader,
                scene.SceneId, scene.WScriptOnEnter, scene.WScriptOnTeleport, roles, [0, 1]);
            interaction = NpcInteractionSession.ForSelectedEntry(input.Story.Exploration.Rules, input.Story.Exploration.Leader, input.Story.Entry);
        }
        if (input.Zero) input.Font.Glyphs.Remove(input.Font.GetGlyph(first ? 85 : 69));
        var setter = new TriggerScriptSession(input.Events, input.Language, world);
        setter.Start(input.FileId, "setter", input.Caller);
        AssertThat(setter.Phase).IsEqual(TriggerScriptPhase.Completed);
        AssertThat(world.ObjectScripts.Count).IsEqual(1);
        AssertThat(world.ObjectScripts[(0, 1)]).IsEqual(0);
        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        var trigger = new PalTriggerDialogue { FirstBattleWorld = world, PaletteFromScene = Palette(input) };
        display.AddChild(trigger);
        var surface = display.GetNode<PalDialoguePaletteSurface>("IndexedBackground");
        var background = ResourceLoader.Load<PalDialogueIndexedImage>("res://Tests/Fixtures/DialogueSyntheticBackground.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
        surface.SetPalette(Palette(input)); surface.SetImage(background);
        Exception? failure = null;
        int updates = 0, palettes = 0, restores = 0;
        void Updated() => updates++;
        void Failed(Exception error) => failure ??= error;
        void PaletteChanged(Color[] palette) { palettes++; surface.SetPalette(palette); }
        void Restore() { restores++; surface.SetImage(background); }
        try
        {
            if (first) trigger.Initialize(display, input.FirstResources!, "en", random, scene);
            else trigger.Initialize(display, input.Story!, random);
            display.UpdateCompleted += Updated; display.Failed += Failed;
            display.ActivePaletteChanged += PaletteChanged; display.BackgroundRestoreRequested += Restore;
            var outer = trigger.Session!;
            if (first) { AssertThat(facade!.InitializeTrigger(outer)).IsTrue(); facade.PressSearch(); AssertThat(facade.Update(0)).IsTrue(); }
            else { interaction!.PressSearch(); AssertThat(interaction.Update(0)).IsTrue(); }
            Guid source = first ? facade!.PendingRequestId : interaction!.PendingTrigger!.Id;
            AssertThat(source == Guid.Empty).IsFalse();
            trigger.Start(input.FileId, input.EntryId, input.Caller, source);
            AssertThat(first ? facade!.BindTrigger(source, outer) : interaction!.BindTrigger(source, outer)).IsTrue();
            Guid call = outer.CallId;
            string CaptureWords() => JsonSerializer.Serialize(new
            {
                World = new { world.SceneId, world.Leader, world.Battlefield, world.Objects, world.PartyRoles,
                    world.PartyVitals, Bank = BankWords(world.ObjectScripts), Scenes = world.SceneScripts.OrderBy(pair => pair.Key).Select(pair => pair.ToString()).ToArray() },
                Roles = RoleWords(roles), Random = random.CurrentState,
                Owner = first ? JsonSerializer.Serialize(new { facade!.Current, facade.PendingTrigger, facade.PendingRequestId }) :
                    JsonSerializer.Serialize(new { interaction!.Current, interaction.Phase, interaction.PendingTrigger, interaction.BlocksSceneUpdates })
            });
            object Capture() => (outer.Phase, outer.BlocksSceneUpdates, outer.CallId, outer.SourceRequestId, outer.StartedEntry,
                outer.Caller, outer.ReturnEntry, outer.CurrentPosition, outer.Context, outer.ScriptSuccess, outer.Music,
                outer.FadedToRed, outer.PendingDisplay, outer.PendingBattle, outer.PendingLostReload, outer.PendingSceneWait,
                outer.PendingMovement, outer.PendingTransition, outer.PendingBattleHook, outer.RunningBattleHook,
                outer.RunningBattleEndScript, outer.BattleRoles, roles.Roles[0], roles.Roles[1], display.Session, display.Current,
                CaptureWords(), string.Join(",", display.GetChildren().Concat(trigger.GetChildren()).Select(node => node.GetInstanceId())),
                surface.GetRenderedPixel(0, 0), updates, palettes, restores, failure);
            void Rejected(Action operation, Type type, string diagnostic)
            {
                object before = Capture(); Exception? error = null;
                try { operation(); } catch (Exception rejected) { error = rejected; }
                AssertThat(error is not null && error.GetType() == type).IsTrue();
                AssertThat(error!.Message.Contains(diagnostic, StringComparison.Ordinal)).IsTrue();
                AssertThat(Capture().Equals(before)).IsTrue();
            }
            Rejected(() => trigger.Start(input.FileId, "missing-entry", 65536, source), typeof(InvalidOperationException), "A trigger call is already active.");
            Rejected(() => trigger.Start(input.FileId, "missing-entry", 65536, Guid.Empty), typeof(ArgumentException), "A source request ID must be nonempty.");
            async Task Display(string text)
            {
                var pending = outer.PendingDisplay!;
                using var observed = new DisplayPollObserver(display);
                await Wait(runner, () => observed.FirstNonTyping is not null, () => failure);
                AssertThat(observed.FirstNonTyping!.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
                AssertThat(observed.FirstNonTyping.VisibleText).IsEqual(text);
                observed.Arm(() => (Roles: RoleWords(roles), Bank: BankWords(world.ObjectScripts), Random: random.CurrentState));
                runner.SimulateKeyPress(Key.Space); runner.SimulateKeyRelease(Key.Space);
                await Wait(runner, () => observed.Eligible is not null, () => failure);
                observed.AssertCompleted(pending.Display);
                AssertThat(outer.AcknowledgeDisplay(pending.Id)).IsFalse();
            }
            await Display(input.Prelude);
            var request = outer.PendingBattle ?? throw new InvalidOperationException("Missing actual Original warmup request.");
            var battle = request.Session;
            var zero = roles.Roles[0]; var one = roles.Roles[1];
            string parked = BattleSetupJson.Serialize(outer.CaptureBattleSetup(request.Setup.DataVersion, request.Setup.Configuration));
            battle.SelectAttack(0, 0); battle.SelectAttack(1, first ? 1 : 0);
            for (int step = 0; step < 64 && battle.Result is null; step++)
            {
                AssertThat(BattleSetupJson.Serialize(outer.CaptureBattleSetup(request.Setup.DataVersion, request.Setup.Configuration))).IsEqual(parked);
                AssertThat(ReferenceEquals(roles.Roles[0], zero) && ReferenceEquals(roles.Roles[1], one)).IsTrue();
                AssertThat(trigger.AcknowledgeBattle(request.Id, null)).IsFalse();
                AssertThat(first ? facade!.CompleteTrigger(source, outer, 0) : interaction!.CompleteTrigger(source, outer, 0)).IsFalse();
                if (battle.PendingPause is { } pause) AssertThat(battle.Acknowledge(pause.Sequence)).IsTrue();
                else AssertThat(battle.Advance()).IsTrue();
            }
            var result = battle.Result ?? throw new InvalidOperationException("Original warmup did not complete within its bounded input prefix.");
            AssertThat(result.Outcome).IsEqual(ClassicBattlePhase.Won);
            AssertThat(battle.OwnsResult(result)).IsTrue();
            AssertThat(result.State.ObjectScripts.Single(row => row.ObjectId == 0 && row.SlotIndex == 1).Entry).IsEqual(input.Dying);
            AssertThat(result.ScriptOutcomes.Count(outcome => outcome.Context == "roleHook")).IsEqual(input.Zero ? 0 : 1);
            if (!input.Zero)
            {
                var hook = result.ScriptOutcomes.Single(outcome => outcome.Context == "roleHook");
                AssertThat((hook.ScriptAddress, hook.Caller, hook.ReturnEntry)).IsEqual((24, 1, (int?)24));
                AssertThat(result.State.Script.LastCaller).IsEqual(1);
            }
            AssertThat(trigger.AcknowledgeBattle(call, result)).IsFalse();
            AssertThat(trigger.AcknowledgeBattle(request.Id, result)).IsTrue();
            AssertThat(ReferenceEquals(roles.Roles[0], zero) || ReferenceEquals(roles.Roles[1], one)).IsFalse();
            AssertThat(random.CurrentState).IsEqual(result.RandomState);
            AssertThat(trigger.AcknowledgeBattle(request.Id, result)).IsFalse();
            await Display(input.Victory);
            AssertThat((outer.Caller, outer.ReturnEntry, outer.CallId, outer.SourceRequestId).Equals((input.Caller, input.RootEntry, call, (Guid?)source))).IsTrue();
            AssertThat(outer.CurrentPosition!.SourceAddress).IsEqual(first ? 0x0A32 : input.Future ? 7 : 6);
            AssertThat(first ? facade!.CompleteTrigger(source, outer, 0) : interaction!.CompleteTrigger(source, outer, 0)).IsTrue();
            AssertThat(first ? facade!.CompleteTrigger(source, outer, 0) : interaction!.CompleteTrigger(source, outer, 0)).IsFalse();
            AssertThat(world.Objects.Single(obj => obj.Id == input.Caller).TriggerEntry).IsEqual(input.RootEntry);
            if (first)
            {
                AssertThat(facade!.Update(49)).IsFalse(); AssertThat(facade.Update(50)).IsTrue();
                AssertThat(facade.Update(100)).IsFalse(); AssertThat(facade.Update(150)).IsTrue();
                AssertThat(world.Leader).IsEqual(facade.Current.Leader);
            }
            else
            {
                AssertThat(interaction!.Update(49)).IsFalse(); AssertThat(interaction.Update(50)).IsFalse();
                AssertThat(interaction.Update(100)).IsTrue();
                AssertThat(interaction.Phase).IsEqual(NpcInteractionPhase.Exploring);
            }
            AssertThat(ReferenceEquals(world.RoleLiveState, roles)).IsTrue();
            if (input.Zero) return;
            if (first) { facade!.PressSearch(); AssertThat(facade.Update(250)).IsTrue(); }
            else { interaction!.PressSearch(); AssertThat(interaction.Update(200)).IsTrue(); }
            Guid next = first ? facade!.PendingRequestId : interaction!.PendingTrigger!.Id;
            AssertThat(next == Guid.Empty || next == source).IsFalse();
            AssertThat(first ? facade!.PendingTrigger!.OwnerId : interaction!.PendingTrigger!.Caller).IsEqual(input.Caller);
            AssertThat(first ? facade!.PendingTrigger!.EntryAddress : interaction!.PendingTrigger!.SourceAddress).IsEqual(input.RootEntry);
            var glyph = input.Font.GetGlyph(first ? 85 : 69);
            input.Font.Glyphs.Remove(glyph); // EXACT same fresh instance retained by PalTriggerDialogue
            Rejected(() => trigger.Start(input.FileId, input.EntryId, 65536, Guid.Empty), typeof(ArgumentException), "A source request ID must be nonempty.");
            Rejected(() => trigger.Start(input.FileId, "setter", 65536, next), typeof(System.IO.InvalidDataException), first
                ? "owner eventObject:28/wTriggerScript does not match the bound native scene." : "Story adapter only supports its checked selected entry.");
            if (!first) Rejected(() => trigger.Start(input.FileId, input.EntryId, 65536), typeof(InvalidOperationException), "A story trigger requires its source interaction request.");
            Rejected(() => trigger.Start(input.FileId, input.EntryId, 65536, next), typeof(ArgumentOutOfRangeException), "caller");
            Rejected(() => trigger.Start(input.FileId, input.EntryId, 65535, next), typeof(System.IO.InvalidDataException), first ? "no glyph for U+0055" : "no glyph for U+0045");
            if (first)
            {
                var language = ResourceLoader.Load<PalDialogueLanguage>(input.FirstResources!.ResourceSha256.Keys.Single(uri => uri.EndsWith("/Language.en.tres", StringComparison.Ordinal)), cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
                display.Start(language, input.Font, background, Prompts(input), Palette(input), 1, 0, 0, 0, 0);
            }
            else display.Start(input.StoryFiles!.English, input.Font, input.Story!.Portraits[7], Prompts(input), Palette(input), 61, 0, 7, 0, 0);
            Rejected(() => trigger.Start(input.FileId, "missing-entry", 65536, next), typeof(InvalidOperationException), "The display is already in use.");
            if (!first) Rejected(() => trigger.Start(input.FileId, input.EntryId, 65536), typeof(InvalidOperationException), "The display is already in use.");
            else Rejected(() => trigger.Start(input.FileId, input.EntryId, 65536, next), typeof(InvalidOperationException), "The display is already in use.");
            Rejected(() => trigger.Start(input.FileId, "missing-entry", 65536, Guid.Empty), typeof(ArgumentException), "A source request ID must be nonempty.");
            await Wait(runner, () => display.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance, () => failure);
            runner.SimulateKeyPress(Key.Space); runner.SimulateKeyRelease(Key.Space);
            await Wait(runner, () => display.Current?.Phase == DialogueDisplayPhase.Completed, () => failure);
            input.Font.Glyphs.Add(glyph); // restore only this case's original bound leaf
            trigger.Start(input.FileId, input.EntryId, 65535, next);
            AssertThat(outer.Caller).IsEqual(1); // formal private LastCaller, not restored outer owner
            AssertThat(outer.CallId == call || outer.CallId == Guid.Empty).IsFalse();
            AssertThat(outer.SourceRequestId).IsEqual(next);
            object beforeBind = Capture();
            AssertThat(first ? facade!.BindTrigger(next, outer) : interaction!.BindTrigger(next, outer)).IsFalse();
            AssertThat(Capture().Equals(beforeBind)).IsTrue();
            AssertThat(outer.PendingDisplay!.MessageReferences[0].StartMessageId).IsEqual(first ? 1 : 61);
            AssertThat(outer.PendingDisplay.Display.Current.Phase).IsEqual(DialogueDisplayPhase.Typing);
            Rejected(() => trigger.Start(input.FileId, "missing-entry", 65536, next), typeof(InvalidOperationException), "A trigger call is already active.");
            Rejected(() => trigger.Start(input.FileId, "missing-entry", 65536, Guid.Empty), typeof(ArgumentException), "A source request ID must be nonempty.");
        }
        finally
        {
            runner.SimulateKeyRelease(Key.Space);
            display.UpdateCompleted -= Updated; display.Failed -= Failed;
            display.ActivePaletteChanged -= PaletteChanged; display.BackgroundRestoreRequested -= Restore;
            var children = display.GetChildren().Concat(trigger.GetChildren()).ToArray(); runner.Dispose();
            AssertThat(GodotObject.IsInstanceValid(display)).IsFalse(); AssertThat(GodotObject.IsInstanceValid(trigger)).IsFalse();
            foreach (var child in children) AssertThat(GodotObject.IsInstanceValid(child)).IsFalse();
        }
    }
}
