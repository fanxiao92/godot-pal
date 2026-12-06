using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core;
using Pal.Game.Dialogue;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using static GdUnit4.Assertions;
using Pal.Core.State;
using Pal.Core.Dialogue;
using Pal.Core.Battle;
using Pal.Core.Events;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Dialogue")]
public class TriggerDialogueFixtureTests
{
    private const string Root = "res://Tests/Fixtures/TriggerDialogue";

    [TestCase("zh-Hans", 2, Timeout = 15000)]
    [TestCase("en", 1, Timeout = 15000)]
    public async Task Complete_modern_collection_drives_same_display_wait_completion_and_repeat(string language, int lines)
    {
        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        var trigger = new PalTriggerDialogue(); display.AddChild(trigger);
        trigger.Initialize(display, Root + "/index.json", Root, Palette(), Scene(), language);
        // This callback runs at the end of the display's actual _Process, after the receipt
        // consumer subscribed by Initialize. Coroutine resumption/SimulateFrames is not our evidence.
        DialogueDisplaySnapshot? updated = null;
        TriggerScriptPhase? scriptPhase = null;
        ulong updateFrame = 0;
        display.UpdateCompleted += () => { updated = display.Current; scriptPhase = trigger.Session!.Phase; updateFrame = Engine.GetProcessFrames(); };
        trigger.Start("scene-004", "npc", 60);
        var request = trigger.Session!.PendingDisplay!;
        AssertThat(ReferenceEquals(display.Session, request.Display)).IsTrue();
        AssertThat(trigger.Session.CurrentPosition!.SourceAddress).IsEqual(0x018B);
        AssertThat(trigger.Session.ReturnEntry).IsEqual(0x0188);
        AssertThat(request.MessageReferences[0].StartMessageId).IsEqual(61);
        AssertThat(request.MessageReferences[0].Span).IsEqual(1);
        AssertThat(request.Context.PortraitId).IsEqual(59);
        AssertThat(request.Context.Color).IsEqual(0x4F);
        AssertThat(request.Context.DelayMilliseconds).IsEqual(24);
        var window = display.GetWindow();
        int focusSignals = 0;
        void OnFocus() => focusSignals++;
        window.FocusExited += OnFocus;
        try { AssertThat(window.EmitSignal(Window.SignalName.FocusExited)).IsEqual(Error.Ok); }
        finally { window.FocusExited -= OnFocus; }
        AssertThat(focusSignals).IsEqual(1);
        await Until(runner, () => updated?.Phase == DialogueDisplayPhase.WaitingForAdvance);
        AssertThat(updated!.VisibleLines.Count).IsEqual(lines);
        AssertThat(updated.VisibleLines[0].Runs[0].Text).IsEqual(language == "en" ? "B" : "AB");
        AssertThat(trigger.Session.BlocksSceneUpdates).IsTrue();
        ulong waitingFrame = updateFrame;
        await Key(runner, Godot.Key.Space, true);
        await Until(runner, () => scriptPhase == TriggerScriptPhase.Completed);
        AssertThat(updateFrame > waitingFrame).IsTrue();
        AssertThat(scriptPhase).IsEqual(TriggerScriptPhase.Completed);
        AssertThat(updated!.ClearDisplay).IsTrue();
        AssertThat(trigger.Session.Context.PortraitId).IsEqual(0);
        AssertThat(trigger.Session.Context.Color).IsEqual(0x4F);
        await Key(runner, Godot.Key.Space, false);
        // Idle/completed key delivery must not be queued into the next request.
        SendKey(runner, Godot.Key.Space, true); SendKey(runner, Godot.Key.Space, false);
        updated = null;
        trigger.Start("scene-004", "npc", 65535);
        AssertThat(trigger.Session.Caller).IsEqual(60);
        AssertThat(trigger.Session.PendingDisplay!.Id == request.Id).IsFalse();
        AssertThat(trigger.Session.PendingDisplay!.Display.Current.Phase).IsEqual(DialogueDisplayPhase.Typing);
        await Until(runner, () => updated?.Phase == DialogueDisplayPhase.WaitingForAdvance);
        await Key(runner, Godot.Key.Escape, true);
        await Until(runner, () => scriptPhase == TriggerScriptPhase.Completed);
        AssertThat(scriptPhase).IsEqual(TriggerScriptPhase.Completed);
        AssertThat(trigger.Session.ReturnEntry).IsEqual(0x0188);
    }

    [TestCase(Timeout = 15000)]
    public void Native_display_preflight_reports_font_resource_and_source_before_any_display()
    {
        using var files = new SyntheticFiles();
        files.Edit("Font.tres", text => text.Replace("Codepoint = 66", "Codepoint = 67"));
        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        var trigger = new PalTriggerDialogue(); display.AddChild(trigger);
        trigger.Initialize(display, files.Root + "/index.json", files.Root, Palette(), Scene());
        string error = Failure(() => trigger.Start("scene-004", "npc", 60));
        AssertThat(error.Contains("Font.tres")).IsTrue();
        AssertThat(error.Contains("scene-004.json") && error.Contains("L0189") && error.Contains("0189")).IsTrue();
        AssertThat(display.Session is null).IsTrue();
        AssertThat(trigger.Session!.Phase).IsEqual(TriggerScriptPhase.Ready);
    }

    [TestCase("missing-file", Timeout = 15000)]
    [TestCase("missing-identity", Timeout = 15000)]
    [TestCase("later-glyph", Timeout = 15000)]
    [TestCase("clean-control", Timeout = 15000)]
    public async Task Basic_required_portrait_uses_native_file_identity_and_transactional_staging(string fault)
    {
        using var files = new SyntheticFiles();
        var scene = Scene();
        switch (fault)
        {
            case "missing-file": File.Delete(files.PathFor("Portrait-059.tres")); break;
            case "missing-identity": files.Edit("Portrait-059.tres", text => text.Replace("SourceIdentity = \"synthetic-fixture-portrait\"", "SourceIdentity = \"\"")); break;
            case "later-glyph": files.Edit("Font.tres", text => text.Replace("Codepoint = 66", "Codepoint = 67")); break;
            case "clean-control": break;
            default: throw new ArgumentOutOfRangeException(nameof(fault));
        }
        var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        var trigger = new PalTriggerDialogue(); display.AddChild(trigger);
        var surface = display.GetNode<PalDialoguePaletteSurface>("IndexedBackground");
        var palette = Palette();
        TriggerScriptSession session = null!; // Assigned by Initialize before observers or snapshots run.
        int palettes = 0, restores = 0, updates = 0, failures = 0;
        DialogueDisplaySnapshot? firstNonTyping = null;
        TriggerScriptPhase? observedPhase = null;
        bool observeNonTyping = false;
        void OnPalette(Color[] colors) { palettes++; surface.SetPalette(colors); }
        void OnRestore() => restores++;
        void OnFailure(Exception error) => failures++;
        // Initialize subscribed the actual receipt consumer before this observer.
        void OnUpdate()
        {
            updates++;
            observedPhase = session.Phase;
            if (observeNonTyping && firstNonTyping is null && display.Current is { } sample && sample.Phase != DialogueDisplayPhase.Typing)
                firstNonTyping = sample;
        }
        object SessionState() => (session.Phase, session.BlocksSceneUpdates, session.CallId,
            session.SourceRequestId, session.StartedEntry, session.Caller, session.ReturnEntry,
            session.CurrentPosition, session.Context, session.ScriptSuccess, session.Music, session.FadedToRed,
            session.PendingDisplay, session.PendingBattle, session.PendingLostReload, session.PendingSceneWait,
            session.PendingMovement, session.PendingTransition, session.PendingBattleHook,
            session.RunningBattleHook, session.RunningBattleEndScript, session.BattleRoles);
        object SceneState() => (scene.SceneId, scene.MapId, scene.WScriptOnEnter, scene.WScriptOnTeleport,
            scene.WEventObjectIndex, scene.NextEventObjectIndex, scene.BundleSha256, scene.Source,
            scene.ObjectsSource, scene.Positioning, scene.ArchiveSources, scene.SpriteIds, scene.Sprites,
            scene.Objects, scene.DefaultParty, scene.Map, scene.Palette);
        object ObjectState(PalSceneObject obj) => (obj.Id, obj.SVanishTime, obj.X, obj.Y, obj.SLayer,
            obj.WTriggerScript, obj.WAutoScript, obj.SState, obj.WTriggerMode, obj.WSpriteNum,
            obj.NSpriteFrames, obj.WDirection, obj.WCurrentFrameNum, obj.NScriptIdleFrame,
            obj.WSpritePtrOffset, obj.NSpriteFramesAuto, obj.WScriptIdleFrameCountAuto,
            obj.InitialFrameIndex, obj.InitiallyVisible, obj.Sprite);
        void Reject(params string[] diagnostics)
        {
            var beforeSession = SessionState();
            var beforeContext = session.Context;
            var beforeScene = SceneState();
            var beforeObjects = scene.Objects.ToArray();
            var beforeObjectWords = scene.Objects.Select(ObjectState).ToArray();
            var beforeSource = scene.Source.ToArray();
            var beforeObjectsSource = scene.ObjectsSource.ToArray();
            var beforePositioning = scene.Positioning.ToArray();
            var beforeArchives = scene.ArchiveSources.ToArray();
            var beforeSpriteIds = scene.SpriteIds.ToArray();
            var beforeSprites = scene.Sprites.ToArray();
            var beforeParty = scene.DefaultParty.ToArray();
            var beforeDisplay = display.Session;
            var beforeCurrent = display.Current;
            var beforeChildren = display.GetChildren().ToArray();
            var beforeOwned = trigger.GetChildren().ToArray();
            var beforePixel = surface.GetRenderedPixel(0, 0);
            var beforePalette = palette.ToArray();
            var beforeEvents = (palettes, restores, updates, failures);
            string error = Failure(() => trigger.Start("scene-004", "npc", 60));
            foreach (string diagnostic in diagnostics) AssertThat(error.Contains(diagnostic, StringComparison.Ordinal)).IsTrue();
            AssertThat(SessionState().Equals(beforeSession)).IsTrue();
            AssertThat(ReferenceEquals(session.Context, beforeContext)).IsTrue();
            AssertThat(SceneState().Equals(beforeScene)).IsTrue();
            AssertThat(scene.Objects.SequenceEqual(beforeObjects)).IsTrue();
            AssertThat(scene.Objects.Select(ObjectState).SequenceEqual(beforeObjectWords)).IsTrue();
            AssertThat(scene.Source.SequenceEqual(beforeSource)).IsTrue();
            AssertThat(scene.ObjectsSource.SequenceEqual(beforeObjectsSource)).IsTrue();
            AssertThat(scene.Positioning.SequenceEqual(beforePositioning)).IsTrue();
            AssertThat(scene.ArchiveSources.SequenceEqual(beforeArchives)).IsTrue();
            AssertThat(scene.SpriteIds.SequenceEqual(beforeSpriteIds)).IsTrue();
            AssertThat(scene.Sprites.SequenceEqual(beforeSprites)).IsTrue();
            AssertThat(scene.DefaultParty.SequenceEqual(beforeParty)).IsTrue();
            AssertThat(ReferenceEquals(display.Session, beforeDisplay)).IsTrue();
            AssertThat(ReferenceEquals(display.Current, beforeCurrent)).IsTrue();
            AssertThat(display.GetChildren().SequenceEqual(beforeChildren)).IsTrue();
            AssertThat(trigger.GetChildren().SequenceEqual(beforeOwned)).IsTrue();
            AssertThat(surface.GetRenderedPixel(0, 0)).IsEqual(beforePixel);
            AssertThat(palette.SequenceEqual(beforePalette)).IsTrue();
            AssertThat((palettes, restores, updates, failures).Equals(beforeEvents)).IsTrue();
        }
        try
        {
            surface.SetPalette(palette);
            surface.SetImage(ResourceLoader.Load<PalDialogueIndexedImage>("res://Tests/Fixtures/DialogueSyntheticBackground.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep));
            trigger.Initialize(display, files.Root + "/index.json", files.Root, palette, scene);
            session = trigger.Session!;
            display.ActivePaletteChanged += OnPalette;
            display.BackgroundRestoreRequested += OnRestore;
            display.UpdateCompleted += OnUpdate;
            display.Failed += OnFailure;
            if (fault == "missing-file")
                Reject($"Missing native dialogue resource: {files.Root}/Portrait-059.tres");
            else if (fault == "missing-identity")
                Reject($"{files.Root}/Portrait-059.tres: missing source identity.");
            else if (fault == "later-glyph")
            {
                Reject(files.Root + "/Font.tres", "scene-004.json#L0189 @0189", "Dialogue font has no glyph for U+0042.");
                File.Delete(files.PathFor("Portrait-059.tres"));
                // If the rejected first Start published portrait59, a second Start would
                // bypass the real-file check and repeat the glyph error instead. Font stays bad;
                // the required missing-file diagnostic is the public cache witness.
                Reject($"Missing native dialogue resource: {files.Root}/Portrait-059.tres");
            }
            else
            {
                observeNonTyping = true;
                trigger.Start("scene-004", "npc", 60);
                var request = session.PendingDisplay!;
                AssertThat(ReferenceEquals(display.Session, request.Display)).IsTrue();
                AssertThat(session.SourceRequestId is null).IsTrue(); // Actual basic legacy entry, not a fabricated world origin.
                AssertThat(session.Caller).IsEqual(60);
                AssertThat(session.ReturnEntry).IsEqual(0x0188);
                AssertThat(session.CurrentPosition!.SourceAddress).IsEqual(0x018B);
                AssertThat(request.Context.PortraitId).IsEqual(59);
                AssertThat(request.MessageReferences[0].StartMessageId).IsEqual(61);
                AssertThat(request.MessageReferences[0].Span).IsEqual(1);
                await Until(runner, () => firstNonTyping is not null || failures != 0);
                AssertThat(failures).IsEqual(0);
                AssertThat(firstNonTyping!.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
                AssertThat(firstNonTyping.VisibleLines[0].Runs[0].Text).IsEqual("AB");
                AssertThat(observedPhase).IsEqual(TriggerScriptPhase.WaitingForDisplay);
                AssertThat(ReferenceEquals(session.PendingDisplay, request)).IsTrue();
                await Key(runner, Godot.Key.Space, true);
                await Until(runner, () => observedPhase == TriggerScriptPhase.Completed || failures != 0);
                AssertThat(failures).IsEqual(0);
                AssertThat(session.Phase).IsEqual(TriggerScriptPhase.Completed);
                AssertThat(display.Current!.Phase).IsEqual(DialogueDisplayPhase.Completed);
                AssertThat(display.Current.ClearDisplay).IsTrue();
                AssertThat(session.PendingDisplay is null).IsTrue();
                AssertThat(session.BlocksSceneUpdates).IsFalse();
                AssertThat(session.ReturnEntry).IsEqual(0x0188);
                AssertThat(session.Context.PortraitId).IsEqual(0);
                var completed = SessionState();
                AssertThat(session.AcknowledgeDisplay(request.Id)).IsFalse();
                AssertThat(SessionState().Equals(completed)).IsTrue();
            }
        }
        finally
        {
            SendKey(runner, Godot.Key.Space, false);
            display.ActivePaletteChanged -= OnPalette;
            display.BackgroundRestoreRequested -= OnRestore;
            display.UpdateCompleted -= OnUpdate;
            display.Failed -= OnFailure;
            var ownedNodes = display.GetChildren().Concat(trigger.GetChildren()).ToArray();
            runner.Dispose();
            AssertThat(GodotObject.IsInstanceValid(display)).IsFalse();
            AssertThat(GodotObject.IsInstanceValid(trigger)).IsFalse();
            foreach (var node in ownedNodes) AssertThat(GodotObject.IsInstanceValid(node)).IsFalse();
        }
    }

    [TestCase(Timeout = 15000)]
    public void Undersized_glyph_row_stride_is_rejected_before_display_attachment()
    {
        using var files = new SyntheticFiles();
        files.Edit("Font.tres", text => text.Replace("Width = 8", "Width = 16"));
        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        var trigger = new PalTriggerDialogue(); display.AddChild(trigger);
        var scene = Scene();
        trigger.Initialize(display, files.Root + "/index.json", files.Root, Palette(), scene);
        InvalidDataException? failure = null;
        try { trigger.Start("scene-004", "npc", 60); }
        catch (InvalidDataException error) { failure = error; }
        // Synchronous preflight only: never wait for a malformed glyph to reach _Draw.
        AssertThat(failure is not null).IsTrue();
        AssertThat(failure!.Message.Contains(files.Root + "/Font.tres")).IsTrue();
        AssertThat(failure.Message.Contains("scene-004.json") && failure.Message.Contains("0189")).IsTrue();
        AssertThat(failure.InnerException?.InnerException?.GetType() == typeof(InvalidDataException)).IsTrue();
        AssertThat(failure.InnerException!.InnerException!.Message).IsEqual("Dialogue glyph U+0041 has invalid bitmap dimensions.");
        AssertThat(display.Session is null).IsTrue();
        AssertThat(trigger.Session!.Phase).IsEqual(TriggerScriptPhase.Ready);
    }

    [TestCase(8, 1, Timeout = 15000)]
    [TestCase(9, 2, Timeout = 15000)]
    [TestCase(16, 2, Timeout = 15000)]
    public void Valid_glyph_row_stride_boundaries_pass_normal_trigger_preflight(int width, int rowBytes)
    {
        using var files = new SyntheticFiles();
        files.Edit("Font.tres", text => System.Text.RegularExpressions.Regex.Replace(
            text.Replace("Width = 8", $"Width = {width}").Replace("RowBytes = 1", $"RowBytes = {rowBytes}"),
            @"Bitmap = PackedByteArray\([^)]*\)",
            "Bitmap = PackedByteArray(" + string.Join(", ", Enumerable.Repeat("255", rowBytes * 15)) + ")"));
        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        var trigger = new PalTriggerDialogue(); display.AddChild(trigger);
        var scene = Scene();
        trigger.Initialize(display, files.Root + "/index.json", files.Root, Palette(), scene);
        trigger.Start("scene-004", "npc", 60);
        AssertThat(display.Session is not null).IsTrue();
        AssertThat(trigger.Session!.Phase).IsEqual(TriggerScriptPhase.WaitingForDisplay);
        var font = ResourceLoader.Load<PalDialogueFont>(files.Root + "/Font.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        AssertThat(font.GetGlyph(65).IsSet(width - 1, 14)).IsTrue();
    }

    [TestCase(Timeout = 15000)]
    public async Task Leading_CLEAR_restores_real_background_before_typing_without_input()
    {
        using var files = new SyntheticFiles();
        const string clear = """
            [sub_resource type="Resource" id="Clear"]
            script = ExtResource("3")
            Kind = 1

            [sub_resource type="Resource" id="Range"]
            """;
        files.Edit("Language.zh-Hans.tres", text => text
            .Replace("[sub_resource type=\"Resource\" id=\"Range\"]", clear)
            .Replace("Entries = Array[Resource]([", "Entries = Array[Resource]([SubResource(\"Clear\"), "));
        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        var surface = display.GetNode<PalDialoguePaletteSurface>("IndexedBackground");
        var palette = Palette(); palette[0xF9] = Colors.Red; palette[0xFA] = Colors.Green;
        surface.SetPalette(palette);
        surface.SetImage(ResourceLoader.Load<PalDialogueIndexedImage>(Root + "/Portrait-059.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep));
        var savedBackground = ResourceLoader.Load<PalDialogueIndexedImage>("res://Tests/Fixtures/DialogueSyntheticBackground.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        int restores = 0;
        display.BackgroundRestoreRequested += () => { restores++; surface.SetImage(savedBackground); };
        display.ActivePaletteChanged += surface.SetPalette;
        var trigger = new PalTriggerDialogue(); display.AddChild(trigger);
        trigger.Initialize(display, files.Root + "/index.json", files.Root, palette, Scene());
        DialogueDisplaySnapshot? updated = null;
        display.UpdateCompleted += () => updated = display.Current;
        trigger.Start("scene-004", "npc", 60);
        AssertThat(restores).IsEqual(1);
        AssertThat(surface.GetRenderedPixel(0, 0)).IsEqual(Colors.Red);
        AssertThat(display.Current!.Phase).IsEqual(DialogueDisplayPhase.Typing);
        AssertThat(display.Current.VisibleText).IsEqual("");
        await Until(runner, () => updated?.Phase == DialogueDisplayPhase.WaitingForAdvance && updated.PaletteRotation == 1);
        AssertThat(surface.GetRenderedPixel(0, 0)).IsEqual(Colors.Green);
        AssertThat(trigger.Session!.Phase).IsEqual(TriggerScriptPhase.WaitingForDisplay);
        await Key(runner, Godot.Key.Space, true);
        await Until(runner, () => updated?.Phase == DialogueDisplayPhase.Completed);
        AssertThat(updated!.Phase).IsEqual(DialogueDisplayPhase.Completed);
        AssertThat(trigger.Session.Phase).IsEqual(TriggerScriptPhase.Completed);
        AssertThat(restores).IsEqual(2);
        AssertThat(surface.GetRenderedPixel(0, 0)).IsEqual(Colors.Red);
    }

    [TestCase(Timeout = 15000)]
    public async Task One_input_batch_cannot_advance_new_request_and_context_survives_setDialog()
    {
        using var files = new SyntheticFiles();
        files.Json("index.json", root => { root["source"]!["instructionCount"] = 398; root["source"]!["byteLength"] = 3184; });
        files.Json("scene-004.json", root =>
        {
            var commands = root["commands"]!.AsArray();
            commands[3] = JsonNode.Parse("""{"label":"L018B","op":"setDialog","box":"upper","portraitId":0,"color":0,"rngWord":0,"next":"L018C","source":{"index":395,"opcode":60,"operands":[0,0,0]}}""");
            commands.Add(JsonNode.Parse("""{"label":"L018C","op":"showDialog","messageId":63,"descriptionLineWord":0,"next":"L018D","source":{"index":396,"opcode":65535,"operands":[63,0,0]}}"""));
            commands.Add(JsonNode.Parse("""{"label":"L018D","op":"end","mode":"keep","next":null,"source":{"index":397,"opcode":0,"operands":[0,0,0]}}"""));
        });
        const string nextRange = """
            [sub_resource type="Resource" id="NextEntry"]
            script = ExtResource("3")
            Text = "B"

            [sub_resource type="Resource" id="NextRange"]
            script = ExtResource("2")
            StartMessageId = 63
            EndMessageId = 63
            Entries = Array[Resource]([SubResource("NextEntry")])

            [resource]
            """;
        files.Edit("Language.zh-Hans.tres", text => text.Replace("Text = \"A\"", "Text = \"A'$12\"")
            .Replace("[resource]", nextRange).Replace("Messages = Array[Resource]([SubResource(\"Range\")])", "Messages = Array[Resource]([SubResource(\"Range\"), SubResource(\"NextRange\")])"));
        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        var trigger = new PalTriggerDialogue(); display.AddChild(trigger);
        trigger.Initialize(display, files.Root + "/index.json", files.Root, Palette(), Scene());
        DialogueDisplaySnapshot? updated = null;
        Guid? updatedRequest = null;
        display.UpdateCompleted += () => { updated = display.Current; updatedRequest = trigger.Session!.PendingDisplay?.Id; };
        trigger.Start("scene-004", "npc", 60);
        Guid first = trigger.Session!.PendingDisplay!.Id;
        await Until(runner, () => updated?.Phase == DialogueDisplayPhase.WaitingForAdvance);
        SendKey(runner, Godot.Key.Space, true); SendKey(runner, Godot.Key.Escape, true);
        // Capture at the first actual completion callback, not after an arbitrary frame count.
        DialogueDisplaySnapshot? newRequestSnapshot = null;
        display.UpdateCompleted += () =>
        {
            if (newRequestSnapshot is null && trigger.Session!.PendingDisplay is { } pending && pending.Id != first)
                newRequestSnapshot = display.Current;
        };
        await Until(runner, () => newRequestSnapshot is not null);
        AssertThat(newRequestSnapshot!.Phase).IsEqual(DialogueDisplayPhase.Typing);
        AssertThat(newRequestSnapshot.VisibleText).IsEqual("");
        AssertThat(trigger.Session.PendingDisplay!.Context.Color).IsEqual(0x1A);
        AssertThat(trigger.Session.PendingDisplay.Context.DelayMilliseconds).IsEqual(136);
        AssertThat(trigger.Session.PendingDisplay.Context.PortraitId).IsEqual(0);
        AssertThat(trigger.Session.CurrentPosition!.SourceAddress).IsEqual(0x018D);
        SendKey(runner, Godot.Key.Space, false); SendKey(runner, Godot.Key.Escape, false);
        await Until(runner, () => updated?.Phase == DialogueDisplayPhase.WaitingForAdvance && updatedRequest != first);
        await Key(runner, Godot.Key.Space, true);
        await Until(runner, () => trigger.Session.Phase == TriggerScriptPhase.Completed);
        AssertThat(trigger.Session.Phase).IsEqual(TriggerScriptPhase.Completed);
    }

    [TestCase("missing-file", "shared.json", Timeout = 15000)]
    [TestCase("cross-file", "scene-004#Missing", Timeout = 15000)]
    [TestCase("raw", "shared.json#L0001 @0001", Timeout = 15000)]
    [TestCase("language", "Language.en.tres", Timeout = 15000)]
    [TestCase("language-identity", "identity differs", Timeout = 15000)]
    [TestCase("portrait", "Portrait-059.tres", Timeout = 15000)]
    [TestCase("portrait-shape", "Portrait-059.tres", Timeout = 15000)]
    [TestCase("owner", "does not match", Timeout = 15000)]
    [TestCase("utf8", "invalid UTF-8", Timeout = 15000)]
    [TestCase("duplicate", "Duplicate", Timeout = 15000)]
    public void Missing_invalid_and_unsupported_resources_reject_without_display(string fault, string diagnostic)
    {
        using var files = new SyntheticFiles();
        var scene = Scene();
        string language = "zh-Hans";
        switch (fault)
        {
            case "missing-file": File.Delete(files.PathFor("shared.json")); break;
            case "cross-file": files.Edit("shared.json", text => text.Replace("scene-004#L0188", "scene-004#Missing")); break;
            case "raw":
                files.Json("scene-004.json", root => { root["entries"]![0]!["target"] = "shared#L0001"; root["entries"]![0]!["sourceAddress"] = 1; });
                scene.Objects[0].WTriggerScript = 1; break;
            case "language": File.Delete(files.PathFor("Language.en.tres")); language = "en"; break;
            case "language-identity": files.Edit("Language.zh-Hans.tres", text => text.Replace("Language = \"zh-Hans\"", "Language = \"en\"")); break;
            case "portrait": File.Delete(files.PathFor("Portrait-059.tres")); break;
            case "portrait-shape": files.Edit("Portrait-059.tres", text => text.Replace("Width = 1", "Width = 2")); break;
            case "owner": scene.Objects[0].Id = 61; break;
            case "utf8": File.WriteAllBytes(files.PathFor("shared.json"), [0xFF]); break;
            case "duplicate": files.Edit("shared.json", text => text.Replace("\"fileId\":\"shared\"", "\"fileId\":\"shared\",\"fileId\":\"shared\"")); break;
        }
        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        var trigger = new PalTriggerDialogue(); display.AddChild(trigger);
        string error = Failure(() =>
        {
            trigger.Initialize(display, files.Root + "/index.json", files.Root, Palette(), scene, language);
            trigger.Start("scene-004", "npc", 60);
        });
        AssertThat(error.Contains(diagnostic, StringComparison.OrdinalIgnoreCase)).IsTrue();
        AssertThat(display.Session is null).IsTrue();
        AssertThat(trigger.Session is null || trigger.Session.Phase == TriggerScriptPhase.Ready).IsTrue();
    }

    [TestCase("Prompt-01.tres", "Dialogue indexed image has invalid dimensions or planes.", Timeout = 15000)]
    [TestCase("Language.zh-Hans.tres", "Dialogue language resource has an unsupported version or identity.", Timeout = 15000)]
    public void Invalid_initialization_resource_reports_exact_path_reason_and_inner_exception(string fileName, string reason)
    {
        using var files = new SyntheticFiles();
        files.Edit(fileName, text => fileName == "Prompt-01.tres"
            ? text.Replace("Width = 1", "Width = 2")
            : text.Replace("Language = \"zh-Hans\"", "FormatVersion = 2\nLanguage = \"zh-Hans\""));
        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        var trigger = new PalTriggerDialogue(); display.AddChild(trigger);
        var scene = Scene();
        InvalidDataException? failure = null;
        try { trigger.Initialize(display, files.Root + "/index.json", files.Root, Palette(), scene); }
        catch (InvalidDataException error) { failure = error; }

        AssertThat(failure is not null).IsTrue();
        AssertThat(failure!.Message).IsEqual($"{files.Root}/{fileName}: {reason}");
        AssertThat(failure.InnerException?.GetType() == typeof(InvalidDataException)).IsTrue();
        AssertThat(failure.InnerException?.Message).IsEqual(reason);
        AssertThat(display.Session is null).IsTrue();
        AssertThat(trigger.Session is null).IsTrue();
    }

    [TestCase("clear", Timeout = 15000)]
    [TestCase("name", Timeout = 15000)]
    public void No_wait_restore_content_is_applied_and_receipted_synchronously(string content)
    {
        using var files = new SyntheticFiles();
        files.Edit("Language.zh-Hans.tres", text => text
            .Replace("Text = \"AB)\"", content == "clear" ? "Kind = 1" : "Text = \"AB:\"")
            .Replace("Entries = Array[Resource]([SubResource(\"Entry0\"), SubResource(\"Entry1\")])", "Entries = Array[Resource]([SubResource(\"Entry0\")])"));
        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        var surface = display.GetNode<PalDialoguePaletteSurface>("IndexedBackground");
        var palette = Palette(); palette[0xF9] = Colors.Red;
        surface.SetPalette(palette);
        surface.SetImage(ResourceLoader.Load<PalDialogueIndexedImage>(Root + "/Portrait-059.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep));
        var background = ResourceLoader.Load<PalDialogueIndexedImage>("res://Tests/Fixtures/DialogueSyntheticBackground.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        int restores = 0;
        display.BackgroundRestoreRequested += () => { restores++; surface.SetImage(background); };
        var trigger = new PalTriggerDialogue(); display.AddChild(trigger);
        trigger.Initialize(display, files.Root + "/index.json", files.Root, palette, Scene());
        trigger.Start("scene-004", "npc", 60);
        AssertThat(restores).IsEqual(1);
        AssertThat(surface.GetRenderedPixel(0, 0)).IsEqual(Colors.Red);
        AssertThat(display.Current!.Phase).IsEqual(DialogueDisplayPhase.Completed);
        AssertThat(trigger.Session!.Phase).IsEqual(TriggerScriptPhase.Completed);
        AssertThat(trigger.Session.PendingDisplay is null).IsTrue();
        AssertThat(trigger.Session.BlocksSceneUpdates).IsFalse();
    }

    [TestCase(Timeout = 15000)]
    public async Task Multiple_no_wait_restore_requests_drain_in_Start_before_first_real_body_wait()
    {
        using var files = new SyntheticFiles();
        files.Json("index.json", root => { root["source"]!["instructionCount"] = 399; root["source"]!["byteLength"] = 3192; });
        files.Json("scene-004.json", root => root["commands"] = JsonNode.Parse("""
            [
              {"label":"L0188","op":"setDialog","box":"upper","portraitId":59,"color":0,"rngWord":0,"next":"L0189","source":{"index":392,"opcode":60,"operands":[59,0,0]}},
              {"label":"L0189","op":"showDialog","messageId":61,"descriptionLineWord":0,"next":"L018A","source":{"index":393,"opcode":65535,"operands":[61,0,0]}},
              {"label":"L018A","op":"setDialog","box":"upper","portraitId":0,"color":0,"rngWord":0,"next":"L018B","source":{"index":394,"opcode":60,"operands":[0,0,0]}},
              {"label":"L018B","op":"showDialog","messageId":62,"descriptionLineWord":0,"next":"L018C","source":{"index":395,"opcode":65535,"operands":[62,0,0]}},
              {"label":"L018C","op":"setDialog","box":"upper","portraitId":0,"color":0,"rngWord":0,"next":"L018D","source":{"index":396,"opcode":60,"operands":[0,0,0]}},
              {"label":"L018D","op":"showDialog","messageId":63,"descriptionLineWord":0,"next":"L018E","source":{"index":397,"opcode":65535,"operands":[63,0,0]}},
              {"label":"L018E","op":"end","mode":"keep","next":null,"source":{"index":398,"opcode":0,"operands":[0,0,0]}}
            ]
            """));
        const string language = """
            [gd_resource type="Resource" script_class="PalDialogueLanguage" format=3]
            [ext_resource type="Script" path="res://Scripts/Resources/PalDialogueLanguage.cs" id="1"]
            [ext_resource type="Script" path="res://Scripts/Resources/PalDialogueMessageRange.cs" id="2"]
            [ext_resource type="Script" path="res://Scripts/Resources/PalDialogueMessageEntry.cs" id="3"]
            [sub_resource type="Resource" id="Clear"]
            script = ExtResource("3")
            Kind = 1
            [sub_resource type="Resource" id="Name"]
            script = ExtResource("3")
            Text = "AB:"
            [sub_resource type="Resource" id="Body"]
            script = ExtResource("3")
            Text = "AB"
            [sub_resource type="Resource" id="Range61"]
            script = ExtResource("2")
            StartMessageId = 61
            EndMessageId = 61
            Entries = Array[Resource]([SubResource("Clear")])
            [sub_resource type="Resource" id="Range62"]
            script = ExtResource("2")
            StartMessageId = 62
            EndMessageId = 62
            Entries = Array[Resource]([SubResource("Name")])
            [sub_resource type="Resource" id="Range63"]
            script = ExtResource("2")
            StartMessageId = 63
            EndMessageId = 63
            Entries = Array[Resource]([SubResource("Body")])
            [resource]
            script = ExtResource("1")
            Language = "zh-Hans"
            SourceIdentity = "synthetic-multiple-restore-blocks"
            Messages = Array[Resource]([SubResource("Range61"), SubResource("Range62"), SubResource("Range63")])
            """;
        File.WriteAllText(files.PathFor("Language.zh-Hans.tres"), language);
        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        int restores = 0; display.BackgroundRestoreRequested += () => restores++;
        var trigger = new PalTriggerDialogue(); display.AddChild(trigger);
        trigger.Initialize(display, files.Root + "/index.json", files.Root, Palette(), Scene());
        DialogueDisplaySnapshot? updated = null;
        display.UpdateCompleted += () => updated = display.Current;
        trigger.Start("scene-004", "npc", 60);
        AssertThat(restores).IsEqual(2);
        AssertThat(trigger.Session!.Phase).IsEqual(TriggerScriptPhase.WaitingForDisplay);
        AssertThat(trigger.Session.PendingDisplay!.Display.Current.Phase).IsEqual(DialogueDisplayPhase.Typing);
        AssertThat(display.Current!.VisibleText).IsEqual("");
        AssertThat(trigger.Session.CurrentPosition!.SourceAddress).IsEqual(0x018E);
        await Until(runner, () => updated?.Phase == DialogueDisplayPhase.WaitingForAdvance);
        await Key(runner, Godot.Key.Space, true);
        await Until(runner, () => trigger.Session.Phase == TriggerScriptPhase.Completed);
        AssertThat(trigger.Session.Phase).IsEqual(TriggerScriptPhase.Completed);
        AssertThat(restores).IsEqual(3);
    }

    [TestCase(Timeout = 15000)]
    public void Story_current_world_hidden_glyph_is_rejected_before_production_Start() =>
        AssertStoryResourceRejection("hidden-current-glyph");

    [TestCase("missing-used-glyph", Timeout = 15000)]
    [TestCase("duplicate-used-glyph", Timeout = 15000)]
    [TestCase("bad-used-stride", Timeout = 15000)]
    [TestCase("prompt-0", Timeout = 15000)]
    [TestCase("prompt-1", Timeout = 15000)]
    [TestCase("prompt-2", Timeout = 15000)]
    [TestCase("portrait-7", Timeout = 15000)]
    [TestCase("future-portrait-10", Timeout = 15000)]
    public void Story_current_world_bound_resource_faults_reject_before_production_Start(string fault) =>
        AssertStoryResourceRejection(fault);

    [TestCase(Timeout = 15000)]
    public void Story_missing_name_key_rejects_seed_glyph_before_production_Start() =>
        AssertStoryResourceRejection("missing-seed-glyph");

    [TestCase(Timeout = 15000)]
    public void Story_future_literal_0090_glyph_rejects_before_Start() =>
        AssertStoryResourceRejection("future-write-glyph");

    [TestCase(Timeout = 15000)]
    public void Story_second_order_literal_0090_glyph_rejects_before_Start() =>
        AssertStoryResourceRejection("second-order-write-glyph");

    [TestCase("random-miss-glyph", Timeout = 15000)]
    [TestCase("random-target-glyph", Timeout = 15000)]
    public void Story_random_hook_branch_glyphs_reject_before_Start(string fault) =>
        AssertStoryResourceRejection(fault);

    [TestCase("title-missing-glyph", Timeout = 15000)]
    [TestCase("title-duplicate-glyph", Timeout = 15000)]
    [TestCase("title-bad-stride", Timeout = 15000)]
    public void Story_title_only_glyph_faults_reject_before_Start(string fault) =>
        AssertStoryResourceRejection(fault);

    [TestCase(Timeout = 15000)]
    public void Story_hidden_portrait_without_bound_mapping_rejects_before_Start() =>
        AssertStoryResourceRejection("missing-hidden-portrait");

    [TestCase("no-portrait", Timeout = 15000)]
    [TestCase("valid-portrait", Timeout = 15000)]
    [TestCase("bad-portrait", Timeout = 15000)]
    public void Story_zero_display_ignores_unused_font_and_prompts_but_validates_portrait(string mode)
    {
        using var files = new NativeStoryProfileFixture(currentHookPositive: true);
        // Independent physical WORD layout: setDialog@1 -> keep@2, no display or reachable battle.
        var document = System.Text.Json.Nodes.JsonNode.Parse(files.Read("shared.json"))!.AsObject();
        var commands = document["commands"]!.AsArray();
        int portraitId = mode == "no-portrait" ? 0 : 7;
        var dialog = commands.Single(node => (int)node!["source"]!["index"]! == 1)!;
        dialog["portraitId"] = portraitId;
        dialog["source"]!["operands"] = new System.Text.Json.Nodes.JsonArray(portraitId, 0, 0);
        commands[2] = System.Text.Json.Nodes.JsonNode.Parse("""
            {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            """);
        files.Write("shared.json", document.ToJsonString());
        foreach (int id in new[] { 7, 8, 9, 10 })
            if (id != portraitId) files.Profile.Portraits.Remove(id);
        files.RefreshHashes();
        foreach (int id in new[] { 7, 8, 9, 10 })
            if (id != portraitId) files.Profile.ResourceSha256.Remove(files.Root + $"/Portrait-{id}.tres");
        files.SaveProfile();
        var story = NativeStoryProfile.Load(files.Uri, "en"); // Preserve strict bilingual/static validation.
        AssertThat(story.Portraits.Count).IsEqual(portraitId == 0 ? 0 : 1);
        var roles = new RoleLiveState(story.BattleContent.InitialRoles.Values.ToArray());
        var world = DynamicEventWorld.ForHost(story.Exploration.Rules, story.Exploration.Leader,
            files.Static.Scene.SceneId, files.Static.Scene.WScriptOnEnter, files.Static.Scene.WScriptOnTeleport,
            roles, story.BattleContent.Players.Select(player => player.RoleId).ToArray());
        var interaction = NpcInteractionSession.ForSelectedEntry(story.Exploration.Rules,
            story.Exploration.Leader, story.Entry);
        interaction.PressSearch();
        AssertThat(interaction.Update(0)).IsTrue();
        var request = interaction.PendingTrigger ?? throw new InvalidOperationException("Missing real zero-display Story search.");
        AssertThat(request.Caller).IsEqual(60);
        AssertThat(request.SourceAddress).IsEqual(1);
        AssertThat(request.Id == Guid.Empty).IsFalse();
        var random = new CountingStoryRandom();
        var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        var trigger = new PalTriggerDialogue { FirstBattleWorld = world };
        display.AddChild(trigger);
        var surface = display.GetNode<PalDialoguePaletteSurface>("IndexedBackground");
        int updates = 0, palettes = 0, restores = 0, failures = 0;
        void OnUpdate() => updates++;
        void OnPalette(Color[] _) => palettes++;
        void OnRestore() => restores++;
        void OnFailure(Exception _) => failures++;
        try
        {
            surface.SetPalette(story.Palette.ToArray());
            surface.SetImage(ResourceLoader.Load<PalDialogueIndexedImage>("res://Tests/Fixtures/DialogueSyntheticBackground.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep));
            trigger.Initialize(display, story, random);
            display.UpdateCompleted += OnUpdate;
            display.ActivePaletteChanged += OnPalette;
            display.BackgroundRestoreRequested += OnRestore;
            display.Failed += OnFailure;
            // Controlled faults in this fresh, already strictly loaded artificial binding only.
            story.Font.FormatVersion = 0;
            foreach (var prompt in story.Prompts) prompt.Alpha = [];
            if (mode == "bad-portrait") story.Portraits[7].Alpha = [];
            var session = trigger.Session!;
            var Capture = () => (
                Call: (session.Phase, session.BlocksSceneUpdates, session.CallId, session.SourceRequestId,
                    session.StartedEntry, session.Caller, session.ReturnEntry, session.CurrentPosition, session.Context,
                    session.ScriptSuccess, session.Music, session.FadedToRed, session.PendingDisplay, session.PendingBattle,
                    session.PendingLostReload, session.PendingSceneWait, session.PendingMovement, session.PendingTransition,
                    session.PendingBattleHook, session.RunningBattleHook, session.RunningBattleEndScript, session.BattleRoles),
                World: (world.Leader, world.Objects, world.PartyRoles, world.RoleLiveState, roles.Roles[0], roles.Roles[1]),
                Words: System.Text.Json.JsonSerializer.Serialize(new {
                    world.SceneId, world.Battlefield, world.Objects, world.PartyRoles, world.PartyVitals, Roles = roles.Roles,
                    Bank = world.ObjectScripts.OrderBy(pair => pair.Key).ToArray(),
                    Scenes = world.SceneScripts.OrderBy(pair => pair.Key).ToArray() }),
                Display: (display.Session, display.Current),
                Nodes: string.Join(",", display.GetChildren().Concat(trigger.GetChildren()).Select(node => node.GetInstanceId())),
                Pixel: surface.GetRenderedPixel(0, 0),
                Outer: (interaction.Phase, interaction.Current, interaction.PendingTrigger, interaction.BlocksSceneUpdates),
                Events: (updates, palettes, restores, failures),
                Random: (random.IntCalls, random.FloatCalls, random.IntDraws, random.FloatDraws));
            var before = Capture();
            if (mode == "bad-portrait")
            {
                string error = Failure(() => trigger.Start(request.FileId, request.EntryId, request.Caller, request.Id));
                AssertThat(error.Contains(story.Portraits[7].ResourcePath, StringComparison.Ordinal)).IsTrue();
                AssertThat(error.Contains("Dialogue indexed image has invalid dimensions or planes.", StringComparison.Ordinal)).IsTrue();
                AssertThat(Capture().Equals(before)).IsTrue();
            }
            else
            {
                trigger.Start(request.FileId, request.EntryId, request.Caller, request.Id);
                AssertThat(session.Phase).IsEqual(TriggerScriptPhase.Completed);
                AssertThat(session.CallId == Guid.Empty).IsFalse();
                AssertThat(session.SourceRequestId).IsEqual(request.Id);
                AssertThat(session.Caller).IsEqual(60);
                AssertThat(session.ReturnEntry).IsEqual(1);
                AssertThat(session.CurrentPosition == new TriggerPosition("shared", "L0002", 2)).IsTrue();
                AssertThat(session.BlocksSceneUpdates).IsFalse();
                AssertThat(session.PendingDisplay is null && session.PendingBattle is null).IsTrue();
                AssertThat(interaction.BindTrigger(request.Id, session)).IsTrue();
                AssertThat(interaction.CompleteTrigger(request.Id, session, 0)).IsTrue();
                AssertThat(interaction.PendingTrigger is null).IsTrue();
                AssertThat(interaction.Phase).IsEqual(NpcInteractionPhase.Returning);
                AssertThat(interaction.Update(49)).IsFalse();
                AssertThat(interaction.Update(50)).IsFalse();
                AssertThat(interaction.Update(100)).IsTrue();
                AssertThat(interaction.Phase).IsEqual(NpcInteractionPhase.Exploring);
            }
            AssertThat(world.ObjectScripts.Count).IsEqual(0); // Unreachable mapped battle must not seed its names.
            AssertThat(display.Session is null && display.Current is null).IsTrue();
            AssertThat((updates, palettes, restores, failures).Equals((0, 0, 0, 0))).IsTrue();
            AssertThat((random.IntCalls, random.FloatCalls, random.IntDraws, random.FloatDraws).Equals((0, 0, 0, 0))).IsTrue();
            AssertThat(story.Font.FormatVersion).IsEqual(0);
            foreach (var prompt in story.Prompts) AssertThat(prompt.Alpha.Length).IsEqual(0);
        }
        finally
        {
            display.UpdateCompleted -= OnUpdate;
            display.ActivePaletteChanged -= OnPalette;
            display.BackgroundRestoreRequested -= OnRestore;
            display.Failed -= OnFailure;
            var ownedNodes = display.GetChildren().Concat(trigger.GetChildren()).ToArray();
            runner.Dispose();
            AssertThat(GodotObject.IsInstanceValid(display)).IsFalse();
            AssertThat(GodotObject.IsInstanceValid(trigger)).IsFalse();
            foreach (var node in ownedNodes) AssertThat(GodotObject.IsInstanceValid(node)).IsFalse();
        }
    }

    private void AssertStoryResourceRejection(string fault)
    {
        bool hidden = fault == "hidden-current-glyph";
        bool missingSeed = fault == "missing-seed-glyph";
        bool secondOrderWrite = fault == "second-order-write-glyph";
        bool randomBranch = fault is "random-miss-glyph" or "random-target-glyph";
        bool titleGlyph = fault is "title-missing-glyph" or "title-duplicate-glyph" or "title-bad-stride";
        bool futureWrite = titleGlyph || randomBranch || fault is "future-write-glyph" or "second-order-write-glyph";
        using var files = new NativeStoryProfileFixture(hiddenCurrentGlyph: hidden, currentHookPositive: !hidden,
            seedDyingGlyph: missingSeed, futureDyingWrite: futureWrite, secondOrderDyingWrite: secondOrderWrite,
            randomDyingBranch: randomBranch, titleDyingGlyph: titleGlyph);
        if (fault == "missing-hidden-portrait")
        {
            files.Edit("shared.json", "\"label\":\"L0014\",\"op\":\"setDialog\",\"box\":\"upper\",\"portraitId\":7",
                "\"label\":\"L0014\",\"op\":\"setDialog\",\"box\":\"upper\",\"portraitId\":11");
            files.Edit("shared.json", "\"index\":20,\"opcode\":60,\"operands\":[7,0,0]",
                "\"index\":20,\"opcode\":60,\"operands\":[11,0,0]");
            files.RefreshHashes(); files.SaveProfile();
        }
        if (futureWrite)
        {
            files.Edit("shared.json", "\"value\":20,\"slotIndex\":1", "\"value\":0,\"slotIndex\":1");
            files.Edit("shared.json", "\"opcode\":144,\"operands\":[0,20,1]", "\"opcode\":144,\"operands\":[0,0,1]");
            files.RefreshHashes(); files.SaveProfile();
        }
        var story = NativeStoryProfile.Load(files.Uri, "en");
        // Strict Load succeeds first. These are controlled faults in this example's artificial
        // bound Resource, not shared assets or a guarantee against arbitrary hot reload.
        // Existing live20 uses U47; the seed negative has a separate fresh absent-seed full-return control.
        switch (fault)
        {
            case "hidden-current-glyph":
            case "missing-hidden-portrait": break;
            case "missing-seed-glyph":
            case "future-write-glyph": story.Font.Glyphs.Remove(story.Font.GetGlyph(69)); break;
            case "second-order-write-glyph": story.Font.Glyphs.Remove(story.Font.GetGlyph(70)); break;
            case "random-miss-glyph": story.Font.Glyphs.Remove(story.Font.GetGlyph(69)); break;
            case "random-target-glyph": story.Font.Glyphs.Remove(story.Font.GetGlyph(71)); break;
            case "title-missing-glyph": story.Font.Glyphs.Remove(story.Font.GetGlyph(71)); break;
            case "title-duplicate-glyph": story.Font.Glyphs.Add(story.Font.GetGlyph(71)); break;
            case "title-bad-stride": story.Font.GetGlyph(71).RowBytes = 0; break;
            case "missing-used-glyph": story.Font.Glyphs.Remove(story.Font.GetGlyph(65)); break;
            case "duplicate-used-glyph": story.Font.Glyphs.Add(story.Font.GetGlyph(65)); break;
            case "bad-used-stride": story.Font.GetGlyph(65).RowBytes = 0; break;
            case "prompt-0": story.Prompts[0].Width = 2; break;
            case "prompt-1": story.Prompts[1].Width = 2; break;
            case "prompt-2": story.Prompts[2].Width = 2; break;
            case "portrait-7": story.Portraits[7].Width = 2; break;
            case "future-portrait-10": story.Portraits[10].Width = 2; break;
            default: throw new ArgumentOutOfRangeException(nameof(fault));
        }
        (string Resource, string Diagnostic, string? Position) expected = fault switch
        {
            "hidden-current-glyph" => ("Font.tres", "no glyph for U+0045", "shared.json#L0015 @0015"),
            "missing-hidden-portrait" => ("", "shared.json entry npc @0001: missing bound dialogue portrait 11.", (string?)null),
            "missing-seed-glyph" => ("Font.tres", "no glyph for U+0045", "shared.json#L0029 @0029"),
            "future-write-glyph" => ("Font.tres", "no glyph for U+0045", "shared.json#L0019 @0019"),
            "second-order-write-glyph" => ("Font.tres", "no glyph for U+0046", "shared.json#L0021 @0021"),
            "random-miss-glyph" => ("Font.tres", "no glyph for U+0045", "shared.json#L001A @001A"),
            "random-target-glyph" => ("Font.tres", "no glyph for U+0047", "shared.json#L0021 @0021"),
            "title-missing-glyph" => ("Font.tres", "no glyph for U+0047", "shared.json#L0019 @0019"),
            "title-duplicate-glyph" => ("Font.tres", "duplicate glyphs for U+0047", "shared.json#L0019 @0019"),
            "title-bad-stride" => ("Font.tres", "invalid bitmap dimensions", "shared.json#L0019 @0019"),
            "missing-used-glyph" => ("Font.tres", "no glyph for U+0041", "shared.json#L0002 @0002"),
            "duplicate-used-glyph" => ("Font.tres", "duplicate glyphs for U+0041", "shared.json#L0002 @0002"),
            "bad-used-stride" => ("Font.tres", "invalid bitmap dimensions", "shared.json#L0002 @0002"),
            "prompt-0" => ("Prompt-00.tres", "invalid dimensions or planes", "shared.json#L0002 @0002"),
            "prompt-1" => ("Prompt-01.tres", "invalid dimensions or planes", "shared.json#L0002 @0002"),
            "prompt-2" => ("Prompt-02.tres", "invalid dimensions or planes", "shared.json#L0002 @0002"),
            // PortraitIds have no exact command positions: require the real mapped URI instead.
            "portrait-7" => ("Portrait-7.tres", "invalid dimensions or planes", (string?)null),
            "future-portrait-10" => ("Portrait-10.tres", "invalid dimensions or planes", (string?)null),
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        var roles = new RoleLiveState(story.BattleContent.InitialRoles.Values.ToArray());
        var scene = files.Static.Scene;
        var world = DynamicEventWorld.ForHost(story.Exploration.Rules, story.Exploration.Leader,
            scene.SceneId, scene.WScriptOnEnter, scene.WScriptOnTeleport, roles,
            story.BattleContent.Players.Select(player => player.RoleId).ToArray());
        var random = new CountingStoryRandom();
        // Missing-key rejection must not seed; other faults retain their real live20 preparation.
        if (missingSeed)
            AssertThat(world.ObjectScripts.Count).IsEqual(0);
        else
        {
            var setter = new TriggerScriptSession(story.Events, story.Language, world);
            setter.Start("shared", "setter", 60);
            AssertThat(setter.Phase).IsEqual(TriggerScriptPhase.Completed);
            AssertThat(world.ObjectScripts.Count).IsEqual(1);
            AssertThat(world.ObjectScripts[(0, 1)]).IsEqual(futureWrite ? 0 : 20);
            AssertThat(world.ObjectScripts.ContainsKey((0, 0))).IsFalse();
        }
        var interaction = NpcInteractionSession.ForSelectedEntry(story.Exploration.Rules,
            story.Exploration.Leader, story.Entry);
        interaction.PressSearch();
        AssertThat(interaction.Update(0)).IsTrue();
        var request = interaction.PendingTrigger
            ?? throw new InvalidOperationException("The authored owner60 geometry did not produce a search request.");
        AssertThat(request.Caller).IsEqual(60);
        AssertThat(request.SourceAddress).IsEqual(1);

        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        var trigger = new PalTriggerDialogue { FirstBattleWorld = world };
        display.AddChild(trigger);
        trigger.Initialize(display, story, random);
        var session = trigger.Session!;
        var surface = display.GetNode<PalDialoguePaletteSurface>("IndexedBackground");
        surface.SetPalette(story.Palette.ToArray());
        surface.SetImage(ResourceLoader.Load<PalDialogueIndexedImage>("res://Tests/Fixtures/DialogueSyntheticBackground.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep));
        int palettes = 0, restores = 0, updates = 0, failures = 0;
        void OnPalette(Color[] _) => palettes++;
        void OnRestore() => restores++;
        void OnUpdate() => updates++;
        void OnFailure(Exception _) => failures++;
        display.ActivePaletteChanged += OnPalette;
        display.BackgroundRestoreRequested += OnRestore;
        display.UpdateCompleted += OnUpdate;
        display.Failed += OnFailure;
        try
        {
            object SessionState() => (session.Phase, session.BlocksSceneUpdates, session.CallId,
                session.SourceRequestId, session.StartedEntry, session.Caller, session.ReturnEntry,
                session.CurrentPosition, session.Context, session.ScriptSuccess, session.Music, session.FadedToRed,
                session.PendingDisplay, session.PendingBattle, session.PendingLostReload, session.PendingSceneWait,
                session.PendingMovement, session.PendingTransition, session.PendingBattleHook,
                session.RunningBattleHook, session.RunningBattleEndScript, session.BattleRoles);
            object ObjectState(DynamicEventObject obj) => (obj.Id, obj.X, obj.Y, obj.Direction, obj.CurrentFrame,
                obj.State, obj.VanishTime, obj.TriggerMode, obj.TriggerEntry, obj.AutoEntry, obj.AutoIdleCount);
            if (missingSeed || futureWrite)
            {
                AssertThat(world.ObjectScripts.Count).IsEqual(missingSeed ? 0 : 1);
                if (futureWrite) AssertThat(world.ObjectScripts[(0, 1)]).IsEqual(0);
                AssertThat((random.IntCalls, random.FloatCalls, random.IntDraws, random.FloatDraws).Equals((0, 0, 0, 0))).IsTrue();
            }
            var beforeSession = SessionState();
            var beforeContext = session.Context;
            var beforeBank = world.ObjectScripts.OrderBy(pair => pair.Key).ToArray();
            var beforeScenes = world.SceneScripts.OrderBy(pair => pair.Key).ToArray();
            var beforeWorld = (world.SceneId, world.Leader, world.Battlefield);
            var beforeParty = world.PartyRoles.ToArray();
            var beforePartyReference = world.PartyRoles;
            var beforeObjects = world.Objects.ToArray();
            var beforeObjectWords = world.Objects.Select(ObjectState).ToArray();
            var beforeVitals = world.PartyVitals.OrderBy(pair => pair.Key).ToArray();
            var beforeVitalWords = beforeVitals.Select(pair => (pair.Key, pair.Value.Hp, pair.Value.MaxHp, pair.Value.Mp, pair.Value.MaxMp)).ToArray();
            var beforeRoles = roles.Roles.OrderBy(pair => pair.Key).ToArray();
            var beforeBattleRoles = session.BattleRoles!.OrderBy(pair => pair.Key).ToArray();
            var beforeDisplay = display.Session;
            var beforeCurrent = display.Current;
            var beforeChildren = display.GetChildren().ToArray();
            var beforeOwned = trigger.GetChildren().ToArray();
            var beforePixel = surface.GetRenderedPixel(0, 0);
            var beforeEvents = (palettes, restores, updates, failures);
            var beforeRandom = (random.IntCalls, random.FloatCalls, random.IntDraws, random.FloatDraws);
            var beforeInteraction = (interaction.Current, interaction.Phase, interaction.BlocksSceneUpdates, interaction.PendingTrigger);

            string error = Failure(() => trigger.Start(request.FileId, request.EntryId, request.Caller, request.Id));
            if (expected.Resource.Length != 0)
                AssertThat(error.Contains(files.Root + "/" + expected.Resource, StringComparison.Ordinal)).IsTrue();
            AssertThat(error.Contains(expected.Diagnostic, StringComparison.Ordinal)).IsTrue();
            if (expected.Position is not null)
                AssertThat(error.Contains(expected.Position, StringComparison.Ordinal)).IsTrue();
            AssertThat(Equals(SessionState(), beforeSession)).IsTrue();
            AssertThat(ReferenceEquals(session.Context, beforeContext)).IsTrue();
            AssertThat(world.ObjectScripts.OrderBy(pair => pair.Key).SequenceEqual(beforeBank)).IsTrue();
            AssertThat(world.SceneScripts.OrderBy(pair => pair.Key).SequenceEqual(beforeScenes)).IsTrue();
            AssertThat((world.SceneId, world.Leader, world.Battlefield).Equals(beforeWorld)).IsTrue();
            AssertThat(ReferenceEquals(world.RoleLiveState, roles)).IsTrue();
            AssertThat(ReferenceEquals(world.PartyRoles, beforePartyReference)).IsTrue();
            AssertThat(world.PartyRoles.SequenceEqual(beforeParty)).IsTrue();
            AssertThat(world.Objects.SequenceEqual(beforeObjects)).IsTrue();
            AssertThat(world.Objects.Select(ObjectState).SequenceEqual(beforeObjectWords)).IsTrue();
            AssertThat(world.PartyVitals.OrderBy(pair => pair.Key).SequenceEqual(beforeVitals)).IsTrue();
            AssertThat(world.PartyVitals.OrderBy(pair => pair.Key)
                .Select(pair => (pair.Key, pair.Value.Hp, pair.Value.MaxHp, pair.Value.Mp, pair.Value.MaxMp)).SequenceEqual(beforeVitalWords)).IsTrue();
            AssertThat(roles.Roles.Count).IsEqual(beforeRoles.Length);
            foreach (var pair in beforeRoles) AssertThat(ReferenceEquals(roles.Roles[pair.Key], pair.Value)).IsTrue();
            AssertThat(session.BattleRoles!.Count).IsEqual(beforeBattleRoles.Length);
            foreach (var pair in beforeBattleRoles) AssertThat(ReferenceEquals(session.BattleRoles[pair.Key], pair.Value)).IsTrue();
            AssertThat(ReferenceEquals(display.Session, beforeDisplay)).IsTrue();
            AssertThat(ReferenceEquals(display.Current, beforeCurrent)).IsTrue();
            AssertThat(display.GetChildren().SequenceEqual(beforeChildren)).IsTrue();
            AssertThat(trigger.GetChildren().SequenceEqual(beforeOwned)).IsTrue();
            AssertThat(surface.GetRenderedPixel(0, 0)).IsEqual(beforePixel);
            AssertThat((palettes, restores, updates, failures).Equals(beforeEvents)).IsTrue();
            AssertThat((random.IntCalls, random.FloatCalls, random.IntDraws, random.FloatDraws).Equals(beforeRandom)).IsTrue();
            AssertThat((interaction.Current, interaction.Phase, interaction.BlocksSceneUpdates, interaction.PendingTrigger).Equals(beforeInteraction)).IsTrue();
            AssertThat(ReferenceEquals(interaction.PendingTrigger, request)).IsTrue();
            if (hidden)
            {
                var CapturePriority = () => (
                    Call: SessionState(),
                    World: (world.Leader, world.RoleLiveState, world.PartyRoles, world.Objects),
                    Words: System.Text.Json.JsonSerializer.Serialize(new { world.SceneId, world.Battlefield,
                        world.Objects, world.PartyRoles, world.PartyVitals, Roles = roles.Roles, BattleRoles = session.BattleRoles,
                        Bank = world.ObjectScripts.OrderBy(pair => pair.Key).Select(pair => new { Key = pair.Key.ToString(), pair.Value }),
                        Scenes = world.SceneScripts.OrderBy(pair => pair.Key).Select(pair => new { Key = pair.Key.ToString(), pair.Value }) }),
                    Roles: (roles.Roles[0], roles.Roles.ContainsKey(1) ? roles.Roles[1] : null,
                        session.BattleRoles![0], session.BattleRoles!.ContainsKey(1) ? session.BattleRoles![1] : null),
                    Display: (display.Session, display.Current),
                    Nodes: string.Join(",", display.GetChildren().Concat(trigger.GetChildren()).Select(node => node.GetInstanceId())),
                    Pixel: surface.GetRenderedPixel(0, 0), Events: (palettes, restores, updates, failures),
                    Random: (random.IntCalls, random.FloatCalls, random.IntDraws, random.FloatDraws),
                    Producer: (interaction.Current, interaction.Phase, interaction.BlocksSceneUpdates, interaction.PendingTrigger));
                var uninitialized = new PalTriggerDialogue();
                try
                {
                    AssertStartRejection(CapturePriority, () => uninitialized.Start("shared", "missing-entry", 65536, Guid.Empty),
                        typeof(ArgumentException), "A source request ID must be nonempty.");
                    AssertStartRejection(CapturePriority, () => uninitialized.Start("shared", "missing-entry", 65536, request.Id),
                        typeof(InvalidOperationException), "Initialize trigger dialogue before starting an entry.");
                    AssertThat(uninitialized.Session is null).IsTrue();
                }
                finally { uninitialized.Free(); }
                AssertStartRejection(CapturePriority, () => trigger.Start("shared", "setter", 65536, Guid.Empty),
                    typeof(ArgumentException), "A source request ID must be nonempty.");
                AssertStartRejection(CapturePriority, () => trigger.Start("shared", "setter", 65536),
                    typeof(InvalidDataException), "Story adapter only supports its checked selected entry.");
                AssertStartRejection(CapturePriority, () => trigger.Start(request.FileId, request.EntryId, 65536),
                    typeof(InvalidOperationException), "A story trigger requires its source interaction request.");
                AssertStartRejection(CapturePriority, () => trigger.Start(request.FileId, request.EntryId, 65536, request.Id),
                    typeof(ArgumentOutOfRangeException), "caller");
                // A real independent public display producer, not a fabricated request/phase.
                display.Start(files.English, story.Font, story.Portraits[7], story.Prompts.ToArray(),
                    story.Palette.ToArray(), 61, 0, 7, 0, 0);
                AssertThat(display.Current!.Phase).IsEqual(DialogueDisplayPhase.Typing);
                AssertStartRejection(CapturePriority, () => trigger.Start("shared", "missing-entry", 65536, request.Id),
                    typeof(InvalidOperationException), "The display is already in use.");
                AssertStartRejection(CapturePriority, () => trigger.Start(request.FileId, request.EntryId, 65536),
                    typeof(InvalidOperationException), "The display is already in use.");
                AssertStartRejection(CapturePriority, () => trigger.Start("shared", "setter", 65536, Guid.Empty),
                    typeof(ArgumentException), "A source request ID must be nonempty.");
            }
        }
        finally
        {
            display.ActivePaletteChanged -= OnPalette;
            display.BackgroundRestoreRequested -= OnRestore;
            display.UpdateCompleted -= OnUpdate;
            display.Failed -= OnFailure;
            runner.Dispose();
            AssertThat(GodotObject.IsInstanceValid(display)).IsFalse();
            AssertThat(GodotObject.IsInstanceValid(trigger)).IsFalse();
        }
    }

    [TestCase(Timeout = 15000)]
    public async Task First_battle_current_world_hidden_glyph_is_rejected_before_production_Start() =>
        await AssertFirstBattleResource("hidden-current-glyph");

    [TestCase(Timeout = 15000)]
    public async Task First_battle_current_world_bound_palette_is_rejected_before_production_Start() =>
        await AssertFirstBattleResource("palette-255");

    [TestCase(Timeout = 15000)]
    public async Task First_battle_missing_name_key_rejects_seed_glyph_before_production_Start() =>
        await AssertFirstBattleResource("missing-seed-glyph");

    [TestCase(Timeout = 15000)]
    public async Task First_battle_future_literal_0090_glyph_rejects_before_Start() =>
        await AssertFirstBattleResource("future-write-glyph");

    [TestCase(Timeout = 15000)]
    public async Task First_battle_second_order_literal_0090_glyph_rejects_before_Start() =>
        await AssertFirstBattleResource("second-order-write-glyph");

    [TestCase("clean-control", Timeout = 15000)]
    [TestCase("missing-used-glyph", Timeout = 15000)]
    [TestCase("duplicate-used-glyph", Timeout = 15000)]
    [TestCase("bad-used-stride", Timeout = 15000)]
    [TestCase("prompt-0", Timeout = 15000)]
    [TestCase("prompt-1", Timeout = 15000)]
    [TestCase("prompt-2", Timeout = 15000)]
    public async Task First_battle_current_world_bound_resources_validate_before_production_Start(string fault) =>
        await AssertFirstBattleResource(fault);

    [TestCase("random-miss-glyph", Timeout = 15000)]
    [TestCase("random-target-glyph", Timeout = 15000)]
    public async Task First_battle_random_hook_branch_glyphs_reject_before_Start(string fault) =>
        await AssertFirstBattleResource(fault);

    [TestCase("title-missing-glyph", Timeout = 15000)]
    [TestCase("title-duplicate-glyph", Timeout = 15000)]
    [TestCase("title-bad-stride", Timeout = 15000)]
    public async Task First_battle_title_only_glyph_faults_reject_before_Start(string fault) =>
        await AssertFirstBattleResource(fault);

    [TestCase(Timeout = 15000)]
    public async Task First_battle_hidden_portrait_without_bound_mapping_rejects_before_Start() =>
        await AssertFirstBattleResource("missing-hidden-portrait");

    [TestCase(Timeout = 15000)]
    public async Task First_battle_portrait_without_showDialog_still_requires_bound_mapping() =>
        await AssertFirstBattleResource("portrait-only-mapping");

    private async Task AssertFirstBattleResource(string fault)
    {
        bool hidden = fault == "hidden-current-glyph";
        bool seedGlyph = fault == "missing-seed-glyph";
        bool secondOrderWrite = fault == "second-order-write-glyph";
        bool randomBranch = fault is "random-miss-glyph" or "random-target-glyph";
        bool titleGlyph = fault is "title-missing-glyph" or "title-duplicate-glyph" or "title-bad-stride";
        bool futureWrite = titleGlyph || randomBranch || fault is "future-write-glyph" or "second-order-write-glyph";
        using var battleFixture = new NativeBattleProfileFixture();
        var statics = battleFixture.Static;
        foreach (var frame in statics.MapScene.Data.Map.Tiles.Frames)
        {
            frame.Indices = Enumerable.Repeat((byte)0, frame.Width * frame.Height).ToArray();
            frame.Alpha = Enumerable.Repeat((byte)255, frame.Width * frame.Height).ToArray();
        }
        foreach (var sprite in statics.MapScene.Data.Sprites)
            foreach (var frame in sprite.Frames)
            {
                frame.Indices = Enumerable.Repeat((byte)0, frame.Width * frame.Height).ToArray();
                frame.Alpha = Enumerable.Repeat((byte)255, frame.Width * frame.Height).ToArray();
            }
        statics.MapScene.Data.Palette = ResourceLoader.Load<PalPalette>(
            "res://Samples/AuthoredBattle/Static/Palette.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
        statics.SavePacked();
        string staticProfile = statics.ResourceRoot + "/Profile.tres";
        NativeProfileFixture.SaveResource(statics.Profile, staticProfile);
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(statics.ResourceRoot + "/Palettes"));
        File.Copy(GameProjectMount.GameSamplePath("Samples/AuthoredBattle/Static/Palette.tres"),
            ProjectSettings.GlobalizePath(statics.ResourceRoot + "/Palettes/Palette.tres"));
        using var files = new SyntheticFirstBattleFixture(statics, statics.ResourceRoot, staticProfile,
            lost: false, hiddenCurrentGlyph: hidden, currentHookPositive: !hidden,
            forceCurrentDying: seedGlyph || futureWrite, seedDyingGlyph: seedGlyph, futureDyingWrite: futureWrite,
            secondOrderDyingWrite: secondOrderWrite, randomDyingBranch: randomBranch, titleDyingGlyph: titleGlyph,
            currentHookPortrait: fault is "missing-hidden-portrait" or "portrait-only-mapping" ? 11 : 0,
            currentHookPortraitOnly: fault == "portrait-only-mapping");
        var profile = NativeFirstMandatoryBattleProfile.Load(files.ProfileUri);
        var resources = profile.Resources ?? throw new InvalidOperationException("The synthetic real closure has no resources.");
        // Strict Load succeeded first; fault only this example's actually bound artificial inputs.
        switch (fault)
        {
            case "hidden-current-glyph":
            case "clean-control":
            case "palette-255":
            case "missing-hidden-portrait":
            case "portrait-only-mapping": break;
            case "missing-seed-glyph":
            case "future-write-glyph": resources.Font.Glyphs.Remove(resources.Font.GetGlyph(85)); break;
            case "second-order-write-glyph": resources.Font.Glyphs.Remove(resources.Font.GetGlyph(90)); break;
            case "random-miss-glyph": resources.Font.Glyphs.Remove(resources.Font.GetGlyph(85)); break;
            case "random-target-glyph": resources.Font.Glyphs.Remove(resources.Font.GetGlyph(90)); break;
            case "title-missing-glyph": resources.Font.Glyphs.Remove(resources.Font.GetGlyph(90)); break;
            case "title-duplicate-glyph": resources.Font.Glyphs.Add(resources.Font.GetGlyph(90)); break;
            case "title-bad-stride": resources.Font.GetGlyph(90).RowBytes = 0; break;
            case "missing-used-glyph": resources.Font.Glyphs.Remove(resources.Font.GetGlyph(70)); break;
            case "duplicate-used-glyph": resources.Font.Glyphs.Add(resources.Font.GetGlyph(70)); break;
            case "bad-used-stride": resources.Font.GetGlyph(70).RowBytes = 0; break;
            case "prompt-0": resources.Prompts[0].Width = 2; break;
            case "prompt-1": resources.Prompts[1].Width = 2; break;
            case "prompt-2": resources.Prompts[2].Width = 2; break;
            default: throw new ArgumentOutOfRangeException(nameof(fault));
        }
        (string Resource, string Diagnostic) expected = fault switch
        {
            "hidden-current-glyph" => (resources.Font.ResourcePath, "no glyph for U+0051"),
            "missing-hidden-portrait" or "portrait-only-mapping" => ("", "story.json entry owner28 @09C3: missing bound dialogue portrait 11."),
            "missing-seed-glyph" => (resources.Font.ResourcePath, "no glyph for U+0055"),
            "future-write-glyph" => (resources.Font.ResourcePath, "no glyph for U+0055"),
            "second-order-write-glyph" => (resources.Font.ResourcePath, "no glyph for U+005A"),
            "random-miss-glyph" => (resources.Font.ResourcePath, "no glyph for U+0055"),
            "random-target-glyph" => (resources.Font.ResourcePath, "no glyph for U+005A"),
            "title-missing-glyph" => (resources.Font.ResourcePath, "no glyph for U+005A"),
            "title-duplicate-glyph" => (resources.Font.ResourcePath, "duplicate glyphs for U+005A"),
            "title-bad-stride" => (resources.Font.ResourcePath, "invalid bitmap dimensions"),
            "missing-used-glyph" => (resources.Font.ResourcePath, "no glyph for U+0046"),
            "duplicate-used-glyph" => (resources.Font.ResourcePath, "duplicate glyphs for U+0046"),
            "bad-used-stride" => (resources.Font.ResourcePath, "invalid bitmap dimensions"),
            "prompt-0" => (resources.Prompts[0].ResourcePath, "invalid dimensions or planes"),
            "prompt-1" => (resources.Prompts[1].ResourcePath, "invalid dimensions or planes"),
            "prompt-2" => (resources.Prompts[2].ResourcePath, "invalid dimensions or planes"),
            // The host palette is an array, not a Resource with a diagnostic URI.
            "palette-255" => ("", "Dialogue rendering requires the active 256-color scene palette."),
            "clean-control" => ("", ""),
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        var scene = statics.Scene;
        var exploration = NativeExplorationProfile.Load(profile.StaticProfile, scene);
        profile.ValidateStatic(scene, exploration);
        var facade = profile.CreateSession(scene.SceneId, exploration);
        AssertThat(resources.BattleContent.Players.Single(player => player.RoleId == 0).NameObjectId).IsEqual(37);
        AssertThat(resources.BattleContent.Players.Single(player => player.RoleId == 1).NameObjectId).IsEqual(0);
        AssertThat(resources.BattleContent.Players.Single(player => player.RoleId == 0).FriendDeathScript).IsEqual(0xA9B5);
        AssertThat(resources.BattleContent.Players.Single(player => player.RoleId == 1).DyingScript).IsEqual(0xA96E);
        var staticIds = facade.Rules.Objects.Select(obj => (int)obj.Id).ToHashSet();
        var rules = facade.Rules.WithObjects(facade.Rules.Objects
            .Concat(resources.GlobalObjects.Where(obj => !staticIds.Contains(obj.Id))));
        var roles = new RoleLiveState(resources.BattleContent.InitialRoles.Values.ToArray());
        var world = DynamicEventWorld.ForHost(rules, facade.Current.Leader, scene.SceneId,
            scene.WScriptOnEnter, scene.WScriptOnTeleport, roles,
            resources.BattleContent.Players.Select(player => player.RoleId).ToArray());
        byte[] rgb = scene.Palette.Rgb;
        var palette = Enumerable.Range(0, 256).Select(index => new Color(
            rgb[index * 3] / 255f, rgb[index * 3 + 1] / 255f, rgb[index * 3 + 2] / 255f)).ToArray();
        var random = new CountingStoryRandom();
        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        // Keep the background's valid palette separate from the deliberately damaged binding.
        Color[] boundPalette = fault == "palette-255" ? palette[..255] : palette;
        var trigger = new PalTriggerDialogue { FirstBattleWorld = world, PaletteFromScene = boundPalette };
        display.AddChild(trigger);
        int palettes = 0, restores = 0, updates = 0, failures = 0;
        void OnPalette(Color[] _) => palettes++;
        void OnRestore() => restores++;
        DialogueDisplaySnapshot? firstNonTyping = null;
        void OnUpdate()
        {
            updates++;
            // Capture the first non-Typing result, including an incorrect Completed phase.
            if (firstNonTyping is null && display.Current is { Phase: not DialogueDisplayPhase.Typing } sample)
                firstNonTyping = sample;
        }
        void OnFailure(Exception _) => failures++;
        display.ActivePaletteChanged += OnPalette;
        display.BackgroundRestoreRequested += OnRestore;
        display.UpdateCompleted += OnUpdate;
        display.Failed += OnFailure;
        try
        {
            trigger.Initialize(display, resources, "en", random, scene);
            var session = trigger.Session!;
            AssertThat(facade.InitializeTrigger(session)).IsTrue();
            AssertThat(session.CallId).IsEqual(Guid.Empty);
            AssertThat(world.ObjectScripts.Count).IsEqual(0);
            if (!seedGlyph)
            {
                var setter = new TriggerScriptSession(resources.Events, resources.English, world);
                setter.Start("story", "setter", 28);
                AssertThat(setter.Phase).IsEqual(TriggerScriptPhase.Completed);
                AssertThat(world.ObjectScripts.Count).IsEqual(1);
                AssertThat(world.ObjectScripts[(0, 1)]).IsEqual(futureWrite ? 0 : 20);
            }
            AssertThat(world.ObjectScripts.ContainsKey((37, 0))).IsFalse();
            facade.PressSearch();
            AssertThat(facade.Update(0)).IsTrue();
            var request = facade.PendingTrigger
                ?? throw new InvalidOperationException("The authored owner28 geometry did not produce a search request.");
            AssertThat(request.OwnerId).IsEqual(28);
            AssertThat(request.EntryAddress).IsEqual(0x09C3);
            AssertThat(facade.PendingRequestId == Guid.Empty).IsFalse();
            var requestId = facade.PendingRequestId;
            AssertThat(session.CallId).IsEqual(Guid.Empty);
            var surface = display.GetNode<PalDialoguePaletteSurface>("IndexedBackground");
            surface.SetPalette(palette);
            surface.SetImage(ResourceLoader.Load<PalDialogueIndexedImage>("res://Tests/Fixtures/DialogueSyntheticBackground.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep));

            if (fault == "clean-control")
            {
                // A separate clean fresh-load resource control, not a battle/hook/return receipt.
                trigger.Start("story", "owner28", request.OwnerId, facade.PendingRequestId);
                AssertThat(facade.BindTrigger(facade.PendingRequestId, session)).IsTrue();
                AssertThat(session.SourceRequestId).IsEqual(facade.PendingRequestId);
                AssertThat(session.Caller).IsEqual(28);
                AssertThat(session.ReturnEntry).IsEqual(0x09C3);
                var pending = session.PendingDisplay!;
                AssertThat(pending.MessageReferences[0].StartMessageId).IsEqual(1);
                AssertThat(ReferenceEquals(display.Session, pending.Display)).IsTrue();
                await Until(runner, () => firstNonTyping is not null || failures != 0);
                AssertThat(failures).IsEqual(0);
                AssertThat(firstNonTyping!.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
                AssertThat(firstNonTyping.VisibleText).IsEqual("FIGHT");
                AssertThat(session.Phase).IsEqual(TriggerScriptPhase.WaitingForDisplay);
                AssertThat(ReferenceEquals(session.PendingDisplay, pending)).IsTrue();
                AssertThat(ReferenceEquals(display.Session, pending.Display)).IsTrue();
                AssertThat(ReferenceEquals(facade.PendingTrigger, request)).IsTrue();
                AssertThat(world.ObjectScripts.Count).IsEqual(4);
                AssertThat(world.ObjectScripts[(0, 1)]).IsEqual(20);
                AssertThat(world.ObjectScripts[(0, 0)]).IsEqual(0);
                AssertThat(world.ObjectScripts[(37, 0)]).IsEqual(0xA9B5);
                AssertThat(world.ObjectScripts[(37, 1)]).IsEqual(0);
                AssertThat((random.IntCalls, random.FloatCalls, random.IntDraws, random.FloatDraws).Equals((0, 0, 0, 0))).IsTrue();
                return;
            }

            object SessionState() => (session.Phase, session.BlocksSceneUpdates, session.CallId,
                session.SourceRequestId, session.StartedEntry, session.Caller, session.ReturnEntry,
                session.CurrentPosition, session.Context, session.ScriptSuccess, session.Music, session.FadedToRed,
                session.PendingDisplay, session.PendingBattle, session.PendingLostReload, session.PendingSceneWait,
                session.PendingMovement, session.PendingTransition, session.PendingBattleHook,
                session.RunningBattleHook, session.RunningBattleEndScript, session.BattleRoles);
            object ObjectState(DynamicEventObject obj) => (obj.Id, obj.X, obj.Y, obj.Direction, obj.CurrentFrame,
                obj.State, obj.VanishTime, obj.TriggerMode, obj.TriggerEntry, obj.AutoEntry, obj.AutoIdleCount);
            var beforeSession = SessionState();
            var beforeContext = session.Context;
            var beforeBank = world.ObjectScripts.OrderBy(pair => pair.Key).ToArray();
            var beforeScenes = world.SceneScripts.OrderBy(pair => pair.Key).ToArray();
            var beforeWorld = (world.SceneId, world.Leader, world.Battlefield);
            var beforeParty = world.PartyRoles.ToArray();
            var beforePartyReference = world.PartyRoles;
            var beforeObjectsReference = world.Objects;
            var beforeObjects = world.Objects.ToArray();
            var beforeObjectWords = world.Objects.Select(ObjectState).ToArray();
            var beforeVitals = world.PartyVitals.OrderBy(pair => pair.Key).ToArray();
            var beforeVitalWords = beforeVitals.Select(pair => (pair.Key, pair.Value.Hp, pair.Value.MaxHp, pair.Value.Mp, pair.Value.MaxMp)).ToArray();
            var beforeRoles = roles.Roles.OrderBy(pair => pair.Key).ToArray();
            string beforeRoleWords = System.Text.Json.JsonSerializer.Serialize(roles.Roles);
            var beforeBattleRoles = session.BattleRoles!.OrderBy(pair => pair.Key).ToArray();
            var beforeDisplay = display.Session;
            var beforeCurrent = display.Current;
            var beforeChildren = display.GetChildren().ToArray();
            var beforeOwned = trigger.GetChildren().ToArray();
            var beforePixel = surface.GetRenderedPixel(0, 0);
            var beforeEvents = (palettes, restores, updates, failures);
            var beforeRandom = (random.IntCalls, random.FloatCalls, random.IntDraws, random.FloatDraws);
            var beforeFacade = (facade.State, facade.Current, facade.Objects, facade.PendingTrigger, facade.PendingRequestId, facade.Rules);
            var beforeFacadeObjects = facade.Objects.ToArray();
            var beforeFacadeRoles = facade.State.Roles.ToArray();
            var beforeFacadeSceneEntries = facade.State.World.SceneEntries.ToArray();
            var beforeFacadeEventObjects = facade.State.World.EventObjects.ToArray();
            string beforeFacadeState = System.Text.Json.JsonSerializer.Serialize(facade.State);

            if (seedGlyph || futureWrite)
            {
                AssertThat(world.ObjectScripts.Count).IsEqual(seedGlyph ? 0 : 1);
                if (futureWrite) AssertThat(world.ObjectScripts[(0, 1)]).IsEqual(0);
                AssertThat((random.IntCalls, random.FloatCalls, random.IntDraws, random.FloatDraws).Equals((0, 0, 0, 0))).IsTrue();
            }
            Color[]? beforeInvalidPalette = fault == "palette-255" ? boundPalette.ToArray() : null;
            string error = Failure(() => trigger.Start("story", "owner28", request.OwnerId, facade.PendingRequestId));
            if (beforeInvalidPalette is not null)
            {
                AssertThat(palette.Length).IsEqual(256);
                AssertThat(boundPalette.Length).IsEqual(255);
                AssertThat(boundPalette.SequenceEqual(beforeInvalidPalette)).IsTrue();
            }
            else AssertThat(error.Contains(expected.Resource, StringComparison.Ordinal)).IsTrue();
            AssertThat(error.Contains(expected.Diagnostic, StringComparison.Ordinal)).IsTrue();
            if (fault is not ("missing-hidden-portrait" or "portrait-only-mapping"))
                AssertThat(error.Contains(hidden ? "story.json#L0015 @0015" : seedGlyph
                ? "story.json#LA96F @A96F" : fault == "random-miss-glyph" ? "story.json#L001A @001A"
                : secondOrderWrite || fault == "random-target-glyph" ? "story.json#L0021 @0021"
                : futureWrite ? "story.json#L0019 @0019"
                : "story.json#L09C4 @09C4", StringComparison.Ordinal)).IsTrue();
            AssertThat(ReferenceEquals(trigger.Session, session)).IsTrue();
            AssertThat(Equals(SessionState(), beforeSession)).IsTrue();
            AssertThat(ReferenceEquals(session.Context, beforeContext)).IsTrue();
            AssertThat(world.ObjectScripts.OrderBy(pair => pair.Key).SequenceEqual(beforeBank)).IsTrue();
            AssertThat(world.ObjectScripts.ContainsKey((37, 0))).IsFalse();
            AssertThat(world.SceneScripts.OrderBy(pair => pair.Key).SequenceEqual(beforeScenes)).IsTrue();
            AssertThat((world.SceneId, world.Leader, world.Battlefield).Equals(beforeWorld)).IsTrue();
            AssertThat(ReferenceEquals(world.Leader, beforeWorld.Leader)).IsTrue();
            AssertThat(ReferenceEquals(world.RoleLiveState, roles)).IsTrue();
            AssertThat(ReferenceEquals(world.PartyRoles, beforePartyReference)).IsTrue();
            AssertThat(world.PartyRoles.SequenceEqual(beforeParty)).IsTrue();
            AssertThat(ReferenceEquals(world.Objects, beforeObjectsReference)).IsTrue();
            AssertThat(world.Objects.SequenceEqual(beforeObjects)).IsTrue();
            AssertThat(world.Objects.Select(ObjectState).SequenceEqual(beforeObjectWords)).IsTrue();
            AssertThat(world.PartyVitals.OrderBy(pair => pair.Key).SequenceEqual(beforeVitals)).IsTrue();
            AssertThat(world.PartyVitals.OrderBy(pair => pair.Key)
                .Select(pair => (pair.Key, pair.Value.Hp, pair.Value.MaxHp, pair.Value.Mp, pair.Value.MaxMp)).SequenceEqual(beforeVitalWords)).IsTrue();
            AssertThat(roles.Roles.Count).IsEqual(beforeRoles.Length);
            AssertThat(System.Text.Json.JsonSerializer.Serialize(roles.Roles)).IsEqual(beforeRoleWords);
            foreach (var pair in beforeRoles) AssertThat(ReferenceEquals(roles.Roles[pair.Key], pair.Value)).IsTrue();
            AssertThat(session.BattleRoles!.Count).IsEqual(beforeBattleRoles.Length);
            foreach (var pair in beforeBattleRoles) AssertThat(ReferenceEquals(session.BattleRoles[pair.Key], pair.Value)).IsTrue();
            AssertThat(ReferenceEquals(display.Session, beforeDisplay)).IsTrue();
            AssertThat(ReferenceEquals(display.Current, beforeCurrent)).IsTrue();
            AssertThat(display.GetChildren().SequenceEqual(beforeChildren)).IsTrue();
            AssertThat(trigger.GetChildren().SequenceEqual(beforeOwned)).IsTrue();
            AssertThat(surface.GetRenderedPixel(0, 0)).IsEqual(beforePixel);
            AssertThat((palettes, restores, updates, failures).Equals(beforeEvents)).IsTrue();
            AssertThat((random.IntCalls, random.FloatCalls, random.IntDraws, random.FloatDraws).Equals(beforeRandom)).IsTrue();
            AssertThat((facade.State, facade.Current, facade.Objects, facade.PendingTrigger, facade.PendingRequestId, facade.Rules).Equals(beforeFacade)).IsTrue();
            AssertThat(ReferenceEquals(facade.Current, beforeFacade.Current)).IsTrue();
            AssertThat(ReferenceEquals(facade.Objects, beforeFacade.Objects)).IsTrue();
            AssertThat(ReferenceEquals(facade.PendingTrigger, request)).IsTrue();
            AssertThat(facade.Objects.SequenceEqual(beforeFacadeObjects)).IsTrue();
            AssertThat(System.Text.Json.JsonSerializer.Serialize(facade.State)).IsEqual(beforeFacadeState);
            for (int index = 0; index < beforeFacadeRoles.Length; index++)
                AssertThat(ReferenceEquals(facade.State.Roles[index], beforeFacadeRoles[index])).IsTrue();
            for (int index = 0; index < beforeFacadeSceneEntries.Length; index++)
                AssertThat(ReferenceEquals(facade.State.World.SceneEntries[index], beforeFacadeSceneEntries[index])).IsTrue();
            for (int index = 0; index < beforeFacadeEventObjects.Length; index++)
                AssertThat(ReferenceEquals(facade.State.World.EventObjects[index], beforeFacadeEventObjects[index])).IsTrue();
            if (hidden)
            {
                var CapturePriority = () => (
                    Call: SessionState(),
                    World: (world.Leader, world.RoleLiveState, world.PartyRoles, world.Objects),
                    Words: System.Text.Json.JsonSerializer.Serialize(new { world.SceneId, world.Battlefield,
                        world.Objects, world.PartyRoles, world.PartyVitals, Roles = roles.Roles, BattleRoles = session.BattleRoles,
                        Bank = world.ObjectScripts.OrderBy(pair => pair.Key).Select(pair => new { Key = pair.Key.ToString(), pair.Value }),
                        Scenes = world.SceneScripts.OrderBy(pair => pair.Key).Select(pair => new { Key = pair.Key.ToString(), pair.Value }) }),
                    Roles: (roles.Roles[0], roles.Roles[1], session.BattleRoles![0], session.BattleRoles![1]),
                    Display: (display.Session, display.Current),
                    Nodes: string.Join(",", display.GetChildren().Concat(trigger.GetChildren()).Select(node => node.GetInstanceId())),
                    Pixel: surface.GetRenderedPixel(0, 0), Events: (palettes, restores, updates, failures),
                    Random: (random.IntCalls, random.FloatCalls, random.IntDraws, random.FloatDraws),
                    Producer: (facade.PendingTrigger, facade.PendingRequestId, facade.Current, facade.Objects, facade.Rules),
                    ProducerWords: System.Text.Json.JsonSerializer.Serialize(facade.State));
                var uninitialized = new PalTriggerDialogue();
                try
                {
                    AssertStartRejection(CapturePriority, () => uninitialized.Start("story", "missing-entry", 65536, Guid.Empty),
                        typeof(ArgumentException), "A source request ID must be nonempty.");
                    AssertStartRejection(CapturePriority, () => uninitialized.Start("story", "missing-entry", 65536, requestId),
                        typeof(InvalidOperationException), "Initialize trigger dialogue before starting an entry.");
                    AssertThat(uninitialized.Session is null).IsTrue();
                }
                finally { uninitialized.Free(); }
                AssertStartRejection(CapturePriority, () => trigger.Start("story", "setter", 65536, Guid.Empty),
                    typeof(ArgumentException), "A source request ID must be nonempty.");
                AssertStartRejection(CapturePriority, () => trigger.Start("story", "setter", 65536, requestId),
                    typeof(InvalidDataException), "owner eventObject:28/wTriggerScript does not match the bound native scene.");
                AssertStartRejection(CapturePriority, () => trigger.Start("story", "owner28", 65536, requestId),
                    typeof(ArgumentOutOfRangeException), "caller");
                var busyLanguage = ResourceLoader.Load<PalDialogueLanguage>(resources.ResourceSha256.Keys.Single(
                    uri => uri.EndsWith("/Language.en.tres", StringComparison.Ordinal)), cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
                display.Start(busyLanguage, resources.Font,
                    ResourceLoader.Load<PalDialogueIndexedImage>("res://Tests/Fixtures/DialogueSyntheticBackground.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep),
                    resources.Prompts.ToArray(), palette, 1, 0, 0, 0, 0);
                AssertThat(display.Current!.Phase).IsEqual(DialogueDisplayPhase.Typing);
                AssertStartRejection(CapturePriority, () => trigger.Start("story", "missing-entry", 65536, requestId),
                    typeof(InvalidOperationException), "The display is already in use.");
                AssertStartRejection(CapturePriority, () => trigger.Start("story", "owner28", 65536, requestId),
                    typeof(InvalidOperationException), "The display is already in use.");
                AssertStartRejection(CapturePriority, () => trigger.Start("story", "setter", 65536, Guid.Empty),
                    typeof(ArgumentException), "A source request ID must be nonempty.");
            }
        }
        finally
        {
            display.ActivePaletteChanged -= OnPalette;
            display.BackgroundRestoreRequested -= OnRestore;
            display.UpdateCompleted -= OnUpdate;
            display.Failed -= OnFailure;
            var ownedNodes = display.GetChildren().Concat(trigger.GetChildren()).ToArray();
            runner.Dispose();
            AssertThat(GodotObject.IsInstanceValid(display)).IsFalse();
            AssertThat(GodotObject.IsInstanceValid(trigger)).IsFalse();
            foreach (var node in ownedNodes) AssertThat(GodotObject.IsInstanceValid(node)).IsFalse();
        }
    }

    [TestCase("no-portrait", Timeout = 15000)]
    [TestCase("valid-portrait", Timeout = 15000)]
    [TestCase("bad-portrait", Timeout = 15000)]
    public void First_battle_zero_display_ignores_unused_resources_but_validates_bound_portrait(string mode)
    {
        int portraitId = mode == "no-portrait" ? 0 : 7;
        using var battleFixture = new NativeBattleProfileFixture();
        var statics = battleFixture.Static;
        foreach (var frame in statics.MapScene.Data.Map.Tiles.Frames)
        {
            frame.Indices = Enumerable.Repeat((byte)0, frame.Width * frame.Height).ToArray();
            frame.Alpha = Enumerable.Repeat((byte)255, frame.Width * frame.Height).ToArray();
        }
        foreach (var sprite in statics.MapScene.Data.Sprites)
            foreach (var frame in sprite.Frames)
            {
                frame.Indices = Enumerable.Repeat((byte)0, frame.Width * frame.Height).ToArray();
                frame.Alpha = Enumerable.Repeat((byte)255, frame.Width * frame.Height).ToArray();
            }
        statics.MapScene.Data.Palette = ResourceLoader.Load<PalPalette>(
            "res://Samples/AuthoredBattle/Static/Palette.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
        statics.SavePacked();
        string staticProfile = statics.ResourceRoot + "/Profile.tres";
        NativeProfileFixture.SaveResource(statics.Profile, staticProfile);
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(statics.ResourceRoot + "/Palettes"));
        File.Copy(GameProjectMount.GameSamplePath("Samples/AuthoredBattle/Static/Palette.tres"),
            ProjectSettings.GlobalizePath(statics.ResourceRoot + "/Palettes/Palette.tres"));
        using var files = new SyntheticFirstBattleFixture(statics, statics.ResourceRoot, staticProfile,
            lost: false, currentHookPositive: true, currentHookPortrait: portraitId, zeroDisplay: true);
        var profile = NativeFirstMandatoryBattleProfile.Load(files.ProfileUri);
        var resources = profile.Resources ?? throw new InvalidOperationException("Missing strict zero-display closure.");
        AssertThat(resources.BattleContent.Players.Single(player => player.RoleId == 0).FriendDeathScript).IsEqual(0xA9B5);
        AssertThat(resources.BattleContent.Players.Single(player => player.RoleId == 1).DyingScript).IsEqual(0xA96E);
        AssertThat(resources.Portraits.Keys.SequenceEqual(portraitId == 0 ? Array.Empty<int>() : new[] { 7 })).IsTrue();
        var scene = statics.Scene;
        var exploration = NativeExplorationProfile.Load(profile.StaticProfile, scene);
        profile.ValidateStatic(scene, exploration);
        var facade = profile.CreateSession(scene.SceneId, exploration);
        var ids = facade.Rules.Objects.Select(obj => (int)obj.Id).ToHashSet();
        var rules = facade.Rules.WithObjects(facade.Rules.Objects.Concat(resources.GlobalObjects.Where(obj => !ids.Contains(obj.Id))));
        var roles = new RoleLiveState(resources.BattleContent.InitialRoles.Values.ToArray());
        var world = DynamicEventWorld.ForHost(rules, facade.Current.Leader, scene.SceneId,
            scene.WScriptOnEnter, scene.WScriptOnTeleport, roles, [0, 1]);
        byte[] rgb = scene.Palette.Rgb;
        var palette = Enumerable.Range(0, 256).Select(index => new Color(
            rgb[index * 3] / 255f, rgb[index * 3 + 1] / 255f, rgb[index * 3 + 2] / 255f)).ToArray();
        TriggerDialogueCurrentHookContracts.ZeroDrawConstruction(resources.Events, resources.English, resources.BattleContent);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        uint initialRandomState = random.CurrentState;
        using var runner = ISceneRunner.Load("res://Tests/DialogueDisplayFixture.tscn", true);
        var display = (PalDialogueDisplay)runner.Scene()!;
        // The no-portrait control also has a genuinely invalid bound255 palette. Never displayed.
        var trigger = new PalTriggerDialogue { FirstBattleWorld = world, PaletteFromScene = portraitId == 0 ? palette[..255] : palette };
        display.AddChild(trigger);
        trigger.Initialize(display, resources, "en", random, scene);
        var session = trigger.Session!;
        AssertThat(facade.InitializeTrigger(session)).IsTrue();
        var setter = new TriggerScriptSession(resources.Events, resources.English, world);
        setter.Start("story", "setter", 28);
        AssertThat(setter.Phase).IsEqual(TriggerScriptPhase.Completed);
        AssertThat(world.ObjectScripts.Count).IsEqual(1);
        AssertThat(world.ObjectScripts[(0, 1)]).IsEqual(20);
        facade.PressSearch();
        AssertThat(facade.Update(0)).IsTrue();
        var request = facade.PendingTrigger ?? throw new InvalidOperationException("Missing genuine zero-display owner28 request.");
        Guid origin = facade.PendingRequestId;
        AssertThat(origin == Guid.Empty).IsFalse();
        AssertThat(request.OwnerId).IsEqual(28);
        AssertThat(request.EntryAddress).IsEqual(0x09C3);
        // Controlled damage only after strict bilingual Load/Initialize, never shared/retail files.
        resources.Font.FormatVersion = 0;
        foreach (var prompt in resources.Prompts) prompt.Alpha = [];
        if (mode == "bad-portrait") resources.Portraits[7].Alpha = [];
        var surface = display.GetNode<PalDialoguePaletteSurface>("IndexedBackground");
        surface.SetPalette(palette);
        surface.SetImage(ResourceLoader.Load<PalDialogueIndexedImage>("res://Tests/Fixtures/DialogueSyntheticBackground.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep));
        int updates = 0, palettes = 0, restores = 0, failures = 0;
        void OnUpdate() => updates++;
        void OnPalette(Color[] _) => palettes++;
        void OnRestore() => restores++;
        void OnFailure(Exception _) => failures++;
        display.UpdateCompleted += OnUpdate;
        display.ActivePaletteChanged += OnPalette;
        display.BackgroundRestoreRequested += OnRestore;
        display.Failed += OnFailure;
        try
        {
            var Capture = () => (
                Call: (session.Phase, session.BlocksSceneUpdates, session.CallId, session.SourceRequestId,
                    session.StartedEntry, session.Caller, session.ReturnEntry, session.CurrentPosition, session.Context,
                    session.ScriptSuccess, session.Music, session.FadedToRed, session.PendingDisplay, session.PendingBattle,
                    session.PendingLostReload, session.PendingSceneWait, session.PendingMovement, session.PendingTransition,
                    session.PendingBattleHook, session.RunningBattleHook, session.RunningBattleEndScript, session.BattleRoles),
                World: (world.SceneId, world.Leader, world.Battlefield, world.RoleLiveState, world.PartyRoles, world.Objects),
                Words: System.Text.Json.JsonSerializer.Serialize(new { world.Objects, world.PartyRoles, world.PartyVitals,
                    Roles = roles.Roles, Bank = world.ObjectScripts.OrderBy(pair => pair.Key).Select(pair => new { Key = pair.Key.ToString(), pair.Value }),
                    Scenes = world.SceneScripts.OrderBy(pair => pair.Key).Select(pair => new { Key = pair.Key.ToString(), pair.Value }) }),
                Roles: (roles.Roles[0], roles.Roles[1]), Display: (display.Session, display.Current),
                Nodes: string.Join(",", display.GetChildren().Concat(trigger.GetChildren()).Select(node => node.GetInstanceId())),
                Pixel: surface.GetRenderedPixel(0, 0), Events: (updates, palettes, restores, failures),
                Producer: (facade.PendingTrigger, facade.PendingRequestId, facade.Current, facade.Objects, facade.Rules),
                ProducerWords: System.Text.Json.JsonSerializer.Serialize(facade.State),
                Random: random.CurrentState);
            if (mode == "bad-portrait")
            {
                AssertStartRejection(Capture, () => trigger.Start("story", "owner28", request.OwnerId, origin),
                    typeof(InvalidDataException), resources.Portraits[7].ResourcePath + ": Dialogue indexed image has invalid dimensions or planes.");
                AssertThat(world.ObjectScripts.Count).IsEqual(1); // Rejection did not seed other Name/slot keys.
            }
            else
            {
                trigger.Start("story", "owner28", request.OwnerId, origin);
                AssertThat(session.Phase).IsEqual(TriggerScriptPhase.WaitingForBattle);
                AssertThat(session.SourceRequestId).IsEqual(origin);
                AssertThat(session.Caller).IsEqual(28);
                AssertThat(session.CallId == Guid.Empty).IsFalse();
                AssertThat(session.PendingDisplay is null && display.Session is null && display.Current is null).IsTrue();
                AssertThat(world.ObjectScripts.Count).IsEqual(4);
                AssertThat(world.ObjectScripts[(0, 0)]).IsEqual(0);
                AssertThat(world.ObjectScripts[(0, 1)]).IsEqual(20);
                AssertThat(world.ObjectScripts[(37, 0)]).IsEqual(0xA9B5);
                AssertThat(world.ObjectScripts[(37, 1)]).IsEqual(0);
                AssertThat(facade.BindTrigger(origin, session)).IsTrue();
                var battle = session.PendingBattle ?? throw new InvalidOperationException("Zero-display graph must preserve its real battle.");
                AssertThat(battle.Session.Current.Enemies.Count).IsEqual(2);
                AssertThat(battle.Session.State.Roles.Count).IsEqual(2);
                AssertThat(battle.Session.Result is null).IsTrue();
                var before = Capture();
                AssertThat(facade.CompleteTrigger(origin, session, 0)).IsFalse();
                AssertThat(trigger.AcknowledgeBattle(battle.Id, null)).IsFalse();
                AssertThat(Capture().Equals(before)).IsTrue();
            }
            AssertThat((updates, palettes, restores, failures).Equals((0, 0, 0, 0))).IsTrue();
            AssertThat(random.CurrentState).IsEqual(initialRandomState);
        }
        finally
        {
            display.UpdateCompleted -= OnUpdate;
            display.ActivePaletteChanged -= OnPalette;
            display.BackgroundRestoreRequested -= OnRestore;
            display.Failed -= OnFailure;
            var owned = display.GetChildren().Concat(trigger.GetChildren()).ToArray();
            runner.Dispose();
            AssertThat(GodotObject.IsInstanceValid(display)).IsFalse();
            AssertThat(GodotObject.IsInstanceValid(trigger)).IsFalse();
            foreach (var node in owned) AssertThat(GodotObject.IsInstanceValid(node)).IsFalse();
        }
    }

#if DEBUG
    [TestCase(0, 37, Timeout = 15000)]
    [TestCase(65535, 0, Timeout = 15000)]
    [TestCase(37, 0, Timeout = 15000)]
    public async Task Modern_author_names_reach_first_Main_owner_and_accepted_export(int firstName, int secondName) =>
        await TriggerDialogueCurrentHookContracts.MainInitialName(firstName, secondName);
#endif

    [TestCase(Timeout = 15000)]
    public async Task First_battle_current_world_hook_uses_live_entry_and_owned_display_ack() =>
        await AssertFirstBattleCurrentHookReturn("live20");

    [TestCase("absent-seed", Timeout = 15000)]
    [TestCase("live-zero", Timeout = 15000)]
    public async Task First_battle_declared_seed_and_live_zero_reach_owned_outer_return(string bankMode) =>
        await AssertFirstBattleCurrentHookReturn(bankMode);

    [TestCase(Timeout = 15000)]
    public async Task First_battle_future_literal_0090_reaches_owned_outer_return() =>
        await AssertFirstBattleCurrentHookReturn("future-write");

    [TestCase(Timeout = 15000)]
    public async Task First_battle_second_order_literal_0090_reaches_owned_outer_return() =>
        await AssertFirstBattleCurrentHookReturn("second-order-write");

    [TestCase(Timeout = 15000)]
    public async Task First_battle_second_order_0090_executes_real_coverer_friend_death_and_owned_ack() =>
        await AssertFirstBattleCurrentHookReturn("friend-death");

    [TestCase(Timeout = 15000)]
    public async Task First_battle_random_hook_target_reaches_owned_outer_return() =>
        await AssertFirstBattleCurrentHookReturn("random-target");

    [TestCase(Timeout = 15000)]
    public async Task First_battle_title_and_body_reach_owned_outer_return() =>
        await AssertFirstBattleCurrentHookReturn("title");

    [TestCase(Timeout = 15000)]
    public async Task First_battle_completed_warmup_preserves_rejection_priority_and_caller() =>
        await AssertFirstBattleCurrentHookReturn("warmup");

    private async Task AssertFirstBattleCurrentHookReturn(string bankMode) =>
        await TriggerDialogueCurrentHookContracts.MainBridge(first: true, bankMode);
    [TestCase(Timeout = 15000)]
    public async Task Story_current_world_hook_uses_live_entry_and_owned_display_ack() =>
        await AssertStoryCurrentHookReturn("live20");

    [TestCase("absent-seed", Timeout = 15000)]
    [TestCase("live-zero", Timeout = 15000)]
    public async Task Story_declared_seed_and_live_zero_reach_owned_outer_return(string bankMode) =>
        await AssertStoryCurrentHookReturn(bankMode);

    [TestCase(Timeout = 15000)]
    public async Task Story_future_literal_0090_reaches_owned_outer_return() =>
        await AssertStoryCurrentHookReturn("future-write");

    [TestCase(Timeout = 15000)]
    public async Task Story_second_order_literal_0090_reaches_owned_outer_return() =>
        await AssertStoryCurrentHookReturn("second-order-write");

    [TestCase(Timeout = 15000)]
    public async Task Story_second_order_0090_executes_real_coverer_friend_death_and_owned_ack() =>
        await AssertStoryCurrentHookReturn("friend-death");

    [TestCase(Timeout = 15000)]
    public async Task Story_random_hook_target_reaches_owned_outer_return() =>
        await AssertStoryCurrentHookReturn("random-target");

    [TestCase(Timeout = 15000)]
    public async Task Story_title_and_body_reach_owned_outer_return() =>
        await AssertStoryCurrentHookReturn("title");

    [TestCase(Timeout = 15000)]
    public async Task Story_completed_warmup_preserves_rejection_priority_and_caller() =>
        await AssertStoryCurrentHookReturn("warmup");

    private async Task AssertStoryCurrentHookReturn(string bankMode) =>
        await TriggerDialogueCurrentHookContracts.MainBridge(first: false, bankMode);

    // Exact Classic/ForBattleScript + native-resource transport, not a formal Game bridge.
    [TestCase(false, "live20", Timeout = 15000)]
    [TestCase(false, "absent-seed", Timeout = 15000)]
    [TestCase(false, "live-zero", Timeout = 15000)]
    [TestCase(false, "future-write", Timeout = 15000)]
    [TestCase(false, "second-order-write", Timeout = 15000)]
    [TestCase(false, "friend-death", Timeout = 15000)]
    [TestCase(false, "random-target", Timeout = 15000)]
    [TestCase(false, "title", Timeout = 15000)]
    [TestCase(false, "warmup", Timeout = 15000)]
    [TestCase(true, "live20", Timeout = 15000)]
    [TestCase(true, "absent-seed", Timeout = 15000)]
    [TestCase(true, "live-zero", Timeout = 15000)]
    [TestCase(true, "future-write", Timeout = 15000)]
    [TestCase(true, "second-order-write", Timeout = 15000)]
    [TestCase(true, "friend-death", Timeout = 15000)]
    [TestCase(true, "random-target", Timeout = 15000)]
    [TestCase(true, "title", Timeout = 15000)]
    [TestCase(true, "warmup", Timeout = 15000)]
    public async Task Current_hook_exact_draw_and_native_transport_companion(bool first, string bankMode) =>
        await TriggerDialogueCurrentHookContracts.ExactRule(first, bankMode);

    [TestCase(false, "live-zero", Timeout = 15000)]
    [TestCase(false, "warmup", Timeout = 15000)]
    [TestCase(true, "live-zero", Timeout = 15000)]
    [TestCase(true, "warmup", Timeout = 15000)]
    public async Task Current_hook_same_narrow_font_and_Start_priority_companion(bool first, string bankMode) =>
        await TriggerDialogueCurrentHookContracts.NarrowFontAndStart(first, bankMode);
    private sealed class CurrentHookPositiveRandom : IBattleRandom
    {
        // Independent Queue3 + EnemyHit1 literals; do not replay another executor.
        private readonly (bool Float, float From, float To, float Value)[] draws =
        [
            (true, .9f, 1.1f, 1), (true, .9f, 1.1f, 1), (true, .9f, 1.1f, 1),
            (false, 0, 1, 1), (false, 0, 16, 0), (false, 0, 2, 0), (false, 0, 1, 0), (false, 1, 10, 1),
            // Saved player0 strike: damage43 kills the one43HP enemy, then health count+2.
            (false, 1, 2, 1), (false, 0, 5, 1), (false, 0, 11, 11), (true, 1, 1.125f, 1), (false, 2, 3, 2)
        ];
        public CurrentHookPositiveRandom((bool Float, float From, float To, float Value)[]? orderedDraws = null,
            bool randomTarget = false)
        {
            if (orderedDraws is not null) draws = orderedDraws;
            if (randomTarget)
            {
                // One actual hook draw after initiative + enemy hit: Story8 / first-battle9.
                int hookOffset = orderedDraws is null ? 8 : 9;
                draws = [.. draws[..hookOffset], (false, 1, 100, 50), .. draws[hookOffset..]];
            }
        }
        private int next;
        public int IntCalls { get; private set; }
        public int FloatCalls { get; private set; }
        public int IntDraws { get; private set; }
        public int FloatDraws { get; private set; }
        public int Remaining => draws.Length - next;
        public int NextInclusive(int from, int to)
        {
            IntCalls++;
            if (from == to) return from;
            IntDraws++;
            return (int)Take(false, from, to);
        }
        public float NextInclusive(float from, float to)
        {
            FloatCalls++;
            if (from == to) return from;
            FloatDraws++;
            return Take(true, from, to);
        }
        private float Take(bool floating, float from, float to)
        {
            if (next >= draws.Length || draws[next].Float != floating || draws[next].From != from || draws[next].To != to)
                throw new InvalidOperationException($"Unexpected Story positive RNG draw {next}: {floating}/{from}..{to}.");
            return draws[next++].Value;
        }
    }

    private sealed class CountingStoryRandom : IBattleRandom
    {
        public int IntCalls { get; private set; }
        public int FloatCalls { get; private set; }
        public int IntDraws { get; private set; }
        public int FloatDraws { get; private set; }
        public int NextInclusive(int from, int to)
        {
            IntCalls++;
            if (from != to) IntDraws++;
            return from;
        }
        public float NextInclusive(float from, float to)
        {
            FloatCalls++;
            if (from != to) FloatDraws++;
            return from;
        }
    }

    private static void AssertStartRejection<T>(Func<T> capture, Action operation, Type exceptionType, string diagnostic)
    {
        T before = capture();
        Exception? rejected = null;
        try { operation(); } catch (Exception error) { rejected = error; }
        if (rejected is null || rejected.GetType() != exceptionType)
            throw new InvalidOperationException($"Expected {exceptionType.Name}: {diagnostic}; actual: {rejected}", rejected);
        AssertThat(rejected.Message.Contains(diagnostic, StringComparison.Ordinal)).IsTrue();
        AssertThat(Equals(capture(), before)).IsTrue();
    }

    private static string Failure(Action action)
    {
        try { action(); }
        catch (InvalidDataException error) { return error.Message; }
        throw new InvalidOperationException("Expected a resource/entry rejection, but operation succeeded.");
    }

    private sealed class SyntheticFiles : IDisposable
    {
        public string Root { get; } = "res://Assets/RuntimeTests/" + Guid.NewGuid().ToString("N");
        public string PathFor(string name) => ProjectSettings.GlobalizePath(Root + "/" + name);
        public SyntheticFiles()
        {
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(Root));
            foreach (string path in Directory.EnumerateFiles(ProjectSettings.GlobalizePath(TriggerDialogueFixtureTests.Root)))
                File.Copy(path, PathFor(System.IO.Path.GetFileName(path)));
        }
        public void Edit(string name, Func<string, string> edit) => File.WriteAllText(PathFor(name), edit(File.ReadAllText(PathFor(name))));
        public void Json(string name, Action<JsonNode> edit)
        {
            var root = JsonNode.Parse(File.ReadAllText(PathFor(name)))!;
            edit(root); File.WriteAllText(PathFor(name), root.ToJsonString());
        }
        public void Dispose() => Directory.Delete(ProjectSettings.GlobalizePath(Root), true);
    }

    private static PalSceneData Scene() => new() { SceneId = 4, Objects = new() { new PalSceneObject { Id = 60, WTriggerScript = 0x0188 } } };
    private static Color[] Palette() => Enumerable.Repeat(Colors.White, 256).ToArray();
    private static async Task Until(ISceneRunner runner, Func<bool> condition)
    {
        for (int frame = 0; frame < 120 && !condition(); frame++) await runner.SimulateFrames(1);
        AssertThat(condition()).IsTrue();
    }
    private static void SendKey(ISceneRunner runner, Godot.Key key, bool pressed) =>
        SceneRunnerInput.Send(runner, key, pressed);
    private static async Task Key(ISceneRunner runner, Godot.Key key, bool pressed)
    {
        SendKey(runner, key, pressed);
        await runner.SimulateFrames(2);
    }
}
