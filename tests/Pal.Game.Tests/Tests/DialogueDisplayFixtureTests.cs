using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Godot.Collections;
using Pal.Core;
using Pal.Game.Dialogue;
using Pal.Game.Resources;
using static GdUnit4.Assertions;
using Pal.Core.Dialogue;
using Pal.Game.Tests.Synthetic;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Dialogue")]
public class DialogueDisplayFixtureTests
{
    private static ISceneRunner LoadDisplayRunner()
    {
        var paletteController = new Pal.Game.Rendering.PalLutPaletteController();
        var lutContext = new Pal.Game.Rendering.PalUiLutContext(paletteController);
        var display = new PalDialogueDisplay(lutContext)
        {
            Name = "DialogueDisplayFixture",
        };
        var bg = new PalDialoguePaletteSurface { Name = "IndexedBackground" };
        display.AddChild(bg);
        display.TreeExiting += () =>
        {
            lutContext.Dispose();
            paletteController.Dispose();
        };
        return ISceneRunner.Load(display, true);
    }

    [TestCase(Timeout = 15000)]
    public async Task Native_language_resources_render_wait_for_input_and_recover_in_default_and_explicit_english()
    {
        using var runner = LoadDisplayRunner();
        var display = runner.Scene() as PalDialogueDisplay;
        AssertThat(display is not null).IsTrue();
        using var updates = new DisplayUpdates(display!);
        var chinese = CreateLanguage("zh-Hans", "synthetic-fixture-zh", "A)");
        var english = CreateLanguage("en", "synthetic-fixture-en", "B(");
        var font = CreateFont();
        var portrait = CreatePortrait();
        var prompts = CreatePrompts();
        AssertThat(prompts.Select(prompt => prompt.PaletteIndices[0]).Distinct().Count()).IsEqual(3);
        var palette = Enumerable.Repeat(Colors.White, 256).ToArray();
        palette[10] = Colors.Yellow; palette[11] = Colors.Magenta; palette[12] = Colors.Cyan;
        palette[0xF9] = Colors.Red; palette[0xFA] = Colors.Green; palette[0xFB] = Colors.Blue;

        var surface = runner.Scene()!.GetNode<PalDialoguePaletteSurface>("IndexedBackground");
        surface.SetImage(CreateBackground());
        surface.SetPalette(palette);
        display!.ActivePaletteChanged += surface.SetPalette;
        try
        {
            display.Start(chinese, font, portrait, prompts, palette, 61, 1, 59, 0, 79);
            foreach (var frame in updates.Waiting()) await frame;
            AssertThat(display.Current!.VisibleText).IsEqual("A");
            AssertThat(display.Current.Color).IsEqual(79);
            AssertThat(display.Current.PromptFrame).IsEqual(1);
            foreach (var frame in updates.Until(s => s.PaletteRotation != 0)) await frame;
            AssertThat(display.Current.PaletteRotation >= 1 && display.Current.PaletteRotation <= 5).IsTrue();
            AssertThat(surface.GetRenderedPixel(0, 0)).IsEqual(Colors.Green);
            using (new PressedKey(runner, Key.Space))
            {
                foreach (var frame in updates.Completed()) await frame;
                AssertThat(surface.GetRenderedPixel(0, 0)).IsEqual(Colors.Red);
                AssertThat(display.Current!.Phase).IsEqual(DialogueDisplayPhase.Completed);
                AssertThat(display.Current.ClearDisplay).IsTrue();
                AssertThat(display.Current.PaletteRotation).IsEqual(0);
            }
            display.Start(english, font, portrait, prompts, palette, 61, 1, 59, 0, 79);
            foreach (var frame in updates.Waiting()) await frame;
            AssertThat(display.Current!.VisibleText).IsEqual("B");
            AssertThat(display.Current.PromptFrame).IsEqual(2);
            using (new PressedKey(runner, Key.Escape))
            {
                foreach (var frame in updates.Completed()) await frame;
                AssertThat(display.Current!.Phase).IsEqual(DialogueDisplayPhase.Completed);
            }
        }
        finally { display.ActivePaletteChanged -= surface.SetPalette; }
    }

    [TestCase(Timeout = 15000)]
    public async Task Direct_start_rejects_a_missing_span_before_attachment_then_accepts_a_complete_range()
    {
        using var runner = LoadDisplayRunner();
        var display = (PalDialogueDisplay)runner.Scene()!;
        using var updates = new DisplayUpdates(display);
        var language = CreateLanguage("en", "synthetic-fixture-span", "$1AB");
        var font = CreateFont();
        var portrait = CreatePortrait();
        var prompts = CreatePrompts();
        var palette = Enumerable.Repeat(Colors.White, 256).ToArray();
        void Start(int span) => display.Start(language, font, portrait, prompts, palette, 61, span, 59, 0, 79);

        AssertThrown(() => Start(0)).IsInstanceOf<System.IO.InvalidDataException>();
        AssertThat(display.Current).IsNull();
        Start(1);
        foreach (var frame in updates.Waiting()) await frame;
        AssertThat(display.Current!.VisibleText).IsEqual("B");
        using var enter = new PressedKey(runner, Key.Enter);
        foreach (var frame in updates.Completed()) await frame;
    }

    [TestCase(Timeout = 15000)]
    public async Task Native_speaker_title_stays_separate_from_body_and_is_cleared_on_completion()
    {
        using var runner = LoadDisplayRunner();
        var display = (PalDialogueDisplay)runner.Scene()!;
        using var updates = new DisplayUpdates(display);
        display.Start(CreateLanguage("zh-Hans", "synthetic-fixture-title", "A\\B-@:", "B)"),
            CreateFont(),
            CreatePortrait(),
            CreatePrompts(),
            Enumerable.Repeat(Colors.White, 256).ToArray(), 61, 1, 59, 0, 0x4F);
        AssertThat(display.Current!.TitleText).IsEqual("AB:");
        AssertThat(display.Current.VisibleLines.Count).IsEqual(0);
        foreach (var frame in updates.Waiting()) await frame;
        AssertThat(display.Current!.TitleText).IsEqual("AB:");
        AssertThat(display.Current.VisibleText).IsEqual("B");
        AssertThat(display.Current.VisibleLines.Count).IsEqual(1);
        AssertThat(display.Current.VisibleLines[0].LineIndex).IsEqual(0);
        AssertThat(display.Current.PromptFrame).IsEqual(1);
        using (new PressedKey(runner, Key.Space))
        {
            foreach (var frame in updates.Completed()) await frame;
            AssertThat(display.Current!.Phase).IsEqual(DialogueDisplayPhase.Completed);
            AssertThat(display.Current.TitleText).IsEqual("");
            AssertThat(display.Current.VisibleLines.Count).IsEqual(0);
        }
    }

    [TestCase(Key.Space, Timeout = 15000)]
    [TestCase(Key.Escape, Timeout = 15000)]
    public async Task Owned_press_is_released_when_checks_after_the_real_update_throw(Key key)
    {
        using var runner = LoadDisplayRunner();
        var display = (PalDialogueDisplay)runner.Scene()!;
        using var updates = new DisplayUpdates(display);
        StartText(display, "A");
        foreach (var frame in updates.Waiting()) await frame;
        bool observedFailure = false;
        try
        {
            using var pressed = new PressedKey(runner, key);
            foreach (var frame in updates.Completed()) await frame;
            AssertThat(Input.IsKeyPressed(key)).IsTrue();
            AssertThrown(() => new PressedKey(runner, key)).IsInstanceOf<InvalidOperationException>();
            AssertThat(Input.IsKeyPressed(key)).IsTrue();
            throw new InvalidOperationException("P2_EXPECTED_CHECK_FAILURE");
        }
        catch (InvalidOperationException exception) when (exception.Message == "P2_EXPECTED_CHECK_FAILURE")
        {
            observedFailure = true;
        }
        AssertThat(observedFailure).IsTrue();
        AssertThat(Input.IsKeyPressed(key)).IsFalse();
        using var afterCompletion = updates.Next().GetEnumerator();
        AssertThrown(() => afterCompletion.MoveNext()).IsInstanceOf<InvalidOperationException>();
    }

    [TestCase(Timeout = 15000)]
    public void Tracked_synthetic_resources_load_as_native_dialogue_resources()
    {
        var language = CreateLanguage("zh-Hans", "synthetic-fixture-zh", "A)");
        var font = CreateFont();
        var portrait = CreatePortrait();
        var prompt = CreatePrompts()[0];
        AssertThat(language.ToCorePackage().Resolve(61, 1).Parts[0].Text).IsEqual("A)");
        AssertThat(font.GetGlyph('A').Width).IsEqual(8);
        portrait.Validate(); prompt.Validate();
    }

    [TestCase(Timeout = 15000)]
    public async Task Starting_search_held_before_attachment_does_not_accelerate_the_first_actual_update()
    {
        using var runner = LoadDisplayRunner();
        var display = (PalDialogueDisplay)runner.Scene()!;
        using var updates = new DisplayUpdates(display);
        using var held = new PressedKey(runner, Key.Space);
        StartText(display, "$99" + new string('A', 100));
        foreach (var frame in updates.Next()) await frame;
        AssertThat(updates.Count).IsEqual(1);
        AssertThat(Input.IsKeyPressed(Key.Space)).IsTrue();
        var first = display.Current!;
        AssertThat(first.Phase).IsEqual(DialogueDisplayPhase.Typing);
        // Exact glyph deadlines belong to deterministic Core tests. 100*$99 cannot
        // naturally finish within the unchanged 15s test liveness bound.
        AssertThat(first.VisibleText.Length > 0 && first.VisibleText.Length < 100).IsTrue();
    }

    [TestCase(Timeout = 15000)]
    public async Task Fresh_short_tap_latches_skip_across_body_lines_without_consuming_the_wait() =>
        await CheckShortTap();

    [TestCase(120, Timeout = 15000)]
    [TestCase(121, Timeout = 15000)]
    public async Task Short_tap_shares_the_frame_limit_even_when_the_display_publishes_no_updates(int waitingFrame) =>
        await CheckShortTap(waitingFrame);

    private static async Task CheckShortTap(int? waitingFrame = null)
    {
        using var runner = LoadDisplayRunner();
        var display = (PalDialogueDisplay)runner.Scene()!;
        using var updates = new DisplayUpdates(display);
        StartText(display, "$12" + new string('A', 100), "BB");
        int delivered = 0;
        ulong productionFrame = 0;
        void AfterUpdate()
        {
            delivered++;
            productionFrame = Engine.GetProcessFrames();
        }
        // A later subscriber must already have received update one when the tap is sent.
        display.UpdateCompleted += AfterUpdate;
        try
        {
            var budget = new FrameBudget();
            int frames = 0;
            foreach (var frame in updates.Next(budget)) { await frame; frames++; }
            int completedBeforeTap = delivered;
            Tap(runner, Key.Space);
            AssertThat(completedBeforeTap).IsEqual(1);
            AssertThat(Engine.GetProcessFrames() > productionFrame).IsTrue();
            foreach (var frame in updates.Until(s => s is { Phase: DialogueDisplayPhase.Typing, LineIndex: 1 }, budget))
            {
                await frame;
                frames++;
            }
            int lineUpdate = delivered;
            AssertThat(display.Current!.VisibleLines[0].Runs[0].Text).IsEqual(new string('A', 100));

            // Only the boundary cases withhold the final update. Count real handoffs
            // independently of both the observer's budget and UpdateCompleted.
            if (waitingFrame.HasValue) display.SetSimulationPaused(true);
            bool expired = false;
            try
            {
                foreach (var frame in updates.Next(budget))
                {
                    await frame;
                    if (++frames == waitingFrame - 1) display.SetSimulationPaused(false);
                }
            }
            catch (TimeoutException) when (waitingFrame == 121) { expired = true; }
            if (waitingFrame.HasValue) AssertThat(frames).IsEqual(120);
            AssertThat(expired).IsEqual(waitingFrame == 121);
            if (expired)
            {
                AssertThat(delivered).IsEqual(lineUpdate);
                // Prove the excluded update really arrives on frame 121, outside the wait.
                foreach (var frame in updates.Next()) { await frame; frames++; }
                AssertThat(frames).IsEqual(121);
            }
            AssertThat(delivered).IsEqual(lineUpdate + 1);
            AssertThat(display.Current.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
            AssertThat(display.Current.VisibleText).IsEqual("BB");
            for (int i = 0; i < 2; i++)
            {
                foreach (var frame in updates.Next()) await frame;
                AssertThat(display.Current.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
            }
            // A pending advance would be consumed at the next palette tick.
            int rotation = display.Current.PaletteRotation;
            foreach (var frame in updates.Until(s => s.PaletteRotation != rotation || s.Phase == DialogueDisplayPhase.Completed)) await frame;
            AssertThat(display.Current.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
        }
        finally { display.UpdateCompleted -= AfterUpdate; }
    }

    [TestCase(Key.Up, Timeout = 15000)]
    [TestCase(Key.Pageup, Timeout = 15000)]
    public async Task Mapped_non_confirm_short_press_advances_the_wait_on_a_real_update(Key key)
    {
        using var runner = LoadDisplayRunner();
        var display = (PalDialogueDisplay)runner.Scene()!;
        using var updates = new DisplayUpdates(display);
        StartText(display, "A");
        foreach (var frame in updates.Waiting()) await frame;
        Tap(runner, key);
        foreach (var frame in updates.Completed()) await frame;
        AssertThat(display.Current!.Phase).IsEqual(DialogueDisplayPhase.Completed);
    }

    [TestCase(Timeout = 15000)]
    public async Task Unmapped_echo_and_right_control_do_not_advance_but_left_control_does()
    {
        using var runner = LoadDisplayRunner();
        var display = (PalDialogueDisplay)runner.Scene()!;
        using var updates = new DisplayUpdates(display);
        StartText(display, "A");
        foreach (var frame in updates.Waiting()) await frame;
        foreach (var key in new[] { (Key.Shift, false, KeyLocation.Unspecified), (Key.Ctrl, false, KeyLocation.Right),
            (Key.Up, true, KeyLocation.Unspecified), (Key.Space, true, KeyLocation.Unspecified) })
        {
            int rotation = display.Current!.PaletteRotation;
            Tap(runner, key.Item1, key.Item2, key.Item3);
            foreach (var frame in updates.Until(s => s.Phase != DialogueDisplayPhase.WaitingForAdvance
                || s.PaletteRotation != rotation)) await frame;
            AssertThat(display.Current.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
            AssertThat(display.Current.PaletteRotation != rotation).IsTrue();
        }
        Tap(runner, Key.Ctrl, location: KeyLocation.Left);
        foreach (var frame in updates.Completed()) await frame;
        AssertThat(display.Current!.Phase).IsEqual(DialogueDisplayPhase.Completed);
    }

    [TestCase(Timeout = 15000)]
    public async Task Display_observation_returns_the_first_match_and_detaches_before_the_runner_exits()
    {
        using var runner = LoadDisplayRunner();
        var display = (PalDialogueDisplay)runner.Scene()!;
        using var updates = new DisplayUpdates(display);
        StartText(display, "A");
        var observed = new List<int>();
        bool Match(DialogueDisplaySnapshot _)
        {
            observed.Add(updates.Count);
            return updates.Count >= 2;
        }
        foreach (var frame in updates.Until(Match)) await frame;
        AssertThat(observed.ToArray()).ContainsExactly(1, 2);
        AssertThat(updates.Count).IsEqual(2);
        updates.Dispose();
        using var next = new DisplayUpdates(display);
        foreach (var frame in next.Next()) await frame;
        AssertThat(updates.Count).IsEqual(2);
        AssertThat(next.Count).IsEqual(1);
        display.SetProcess(false);
        using var stopped = next.Next().GetEnumerator();
        AssertThrown(() => stopped.MoveNext()).IsInstanceOf<InvalidOperationException>();
    }

    [TestCase(Timeout = 15000)]
    public async Task Only_the_active_display_enumerator_can_consume_an_update_and_release_ownership()
    {
        using var runner = LoadDisplayRunner();
        var display = (PalDialogueDisplay)runner.Scene()!;
        using var updates = new DisplayUpdates(display);
        StartText(display, "A");
        using var unstarted = updates.Next().GetEnumerator();
        foreach (var frame in updates.Next()) await frame;
        AssertThat(updates.Count).IsEqual(1);
        foreach (var frame in updates.Next())
        {
            await frame;
            AssertThat(updates.Count).IsEqual(2);
            for (int i = 0; i < 2; i++)
            {
                using var competitor = updates.Next().GetEnumerator();
                AssertThrown(() => competitor.MoveNext()).IsInstanceOf<InvalidOperationException>();
            }
            break;
        }
        // Break releases the owner without consuming the pending update.
        AssertThat(unstarted.MoveNext()).IsFalse();
        var failure = new InvalidOperationException("Expected predicate failure");
        Exception? observed = null;
        try
        {
            foreach (var frame in updates.Until(_ => throw failure)) await frame;
        }
        catch (InvalidOperationException error) { observed = error; }
        AssertThat(ReferenceEquals(observed, failure)).IsTrue();
        foreach (var frame in updates.Next()) await frame;
        AssertThat(updates.Count).IsEqual(4);
    }

    [TestCase(Timeout = 15000)]
    public async Task Display_failure_reaches_the_observer_even_when_no_more_updates_are_published()
    {
        using var runner = LoadDisplayRunner();
        var display = (PalDialogueDisplay)runner.Scene()!;
        using var updates = new DisplayUpdates(display);
        StartText(display, "A");
        foreach (var frame in updates.Waiting()) await frame;
        var failure = new InvalidOperationException("Expected palette consumer failure");
        void RejectPalette(Color[] _) => throw failure;
        display.ActivePaletteChanged += RejectPalette;
        Exception? observed = null;
        try
        {
            foreach (var frame in updates.Until(s => s.PaletteRotation != 0)) await frame;
        }
        catch (InvalidOperationException error) { observed = error; }
        finally { display.ActivePaletteChanged -= RejectPalette; }
        AssertThat(ReferenceEquals(observed, failure)).IsTrue();
        AssertThat(display.IsProcessing()).IsFalse();
    }

    private static void StartText(PalDialogueDisplay display, params string[] lines)
    {
        var language = new PalDialogueLanguage { Language = "en", SourceIdentity = "reference-input-fixture",
            Messages = new Array<PalDialogueMessageRange> { new() { StartMessageId = 61, EndMessageId = 62,
                Entries = new Array<PalDialogueMessageEntry>(lines.Select(text => new PalDialogueMessageEntry { Text = text })) } } };
        display.Start(language, CreateFont(), CreatePortrait(), CreatePrompts(),
            Enumerable.Repeat(Colors.White, 256).ToArray(), 61, 1, 59, 0, 79);
    }

    private static void Send(ISceneRunner runner, Key key, bool pressed, bool echo = false, KeyLocation location = KeyLocation.Unspecified) =>
        SceneRunnerInput.Send(runner, key, pressed, echo, location);

    private static void Tap(ISceneRunner runner, Key key, bool echo = false, KeyLocation location = KeyLocation.Unspecified)
    {
        try { Send(runner, key, true, echo, location); }
        finally { Send(runner, key, false, false, location); }
    }

    private sealed class PressedKey : IDisposable
    {
        private readonly ISceneRunner runner;
        private readonly Key key;
        private bool released;

        public PressedKey(ISceneRunner runner, Key key)
        {
            if (Input.IsKeyPressed(key)) throw new InvalidOperationException($"Key {key} is already held.");
            this.runner = runner;
            this.key = key;
            try { Send(runner, key, true); }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            if (released) return;
            Send(runner, key, false);
            released = true;
        }
    }

    private sealed class FrameBudget
    {
        public int Remaining = 120;
    }

    private sealed class DisplayUpdates : IDisposable
    {
        private readonly PalDialogueDisplay display;
        private bool enumerating;
        private Exception? failure;
        private int observed;
        private bool disposed;
        public int Count { get; private set; }

        public DisplayUpdates(PalDialogueDisplay display)
        {
            this.display = display;
            display.UpdateCompleted += OnUpdated;
            display.Failed += OnFailed;
        }

        private void OnUpdated() => Count++;
        private void OnFailed(Exception error) => failure = error;

        public IEnumerable<SignalAwaiter> Next(FrameBudget? budget = null) => Until(_ => true, budget);
        public IEnumerable<SignalAwaiter> Waiting() => Until(s => s.Phase == DialogueDisplayPhase.WaitingForAdvance);
        public IEnumerable<SignalAwaiter> Completed() => Until(s => s.Phase == DialogueDisplayPhase.Completed);

        // Yield native signals directly to the test: the previous _Process has returned,
        // and neither a predicate nor input can run in its production try/catch.
        public IEnumerable<SignalAwaiter> Until(Func<DialogueDisplaySnapshot, bool> matches, FrameBudget? budget = null)
        {
            if (enumerating) throw new InvalidOperationException("Only one display wait may consume updates.");
            enumerating = true;
            try
            {
                budget ??= new FrameBudget();
                while (true)
                {
                    ObjectDisposedException.ThrowIf(disposed, this);
                    if (failure is not null) ExceptionDispatchInfo.Throw(failure);
                    if (!GodotObject.IsInstanceValid(display) || !display.IsInsideTree() || display.IsQueuedForDeletion()
                        || !display.IsProcessing() || display.Current is not { } current)
                        throw new InvalidOperationException("Dialogue display stopped processing.");
                    if (Count != observed)
                    {
                        if (++observed != Count) throw new InvalidOperationException("Missed a dialogue update.");
                        if (matches(current)) yield break;
                    }
                    if (current.Phase == DialogueDisplayPhase.Completed)
                        throw new InvalidOperationException("Dialogue completed before the requested update.");
                    if (budget.Remaining == 0) throw new TimeoutException($"Dialogue did not reach the requested update; phase={current.Phase}, updates={Count}.");
                    budget.Remaining--;
                    var tree = display.GetTree();
                    yield return tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                }
            }
            finally { enumerating = false; }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            display.UpdateCompleted -= OnUpdated;
            display.Failed -= OnFailed;
        }
    }

    private static PalDialogueLanguage CreateLanguage(string lang, string identity, params string[] lines) =>
        new()
        {
            Language = lang,
            SourceIdentity = identity,
            Messages = new Array<PalDialogueMessageRange>
            {
                new()
                {
                    StartMessageId = 61,
                    EndMessageId = 62,
                    Entries = new Array<PalDialogueMessageEntry>(lines.Select(text => new PalDialogueMessageEntry { Text = text })),
                },
            },
        };

    private static PalDialogueFont CreateFont() =>
        SyntheticFont.Create(["A", "B", ")", "(", "\\", "-", "@", ":"]);

    private static PalDialogueIndexedImage CreatePortrait() =>
        SyntheticIndexedFrame.CreateDialogueImage(48, 48, colorIndex: 10);

    private static PalDialogueIndexedImage[] CreatePrompts() =>
    [
        SyntheticIndexedFrame.CreateDialogueImage(16, 16, colorIndex: 10),
        SyntheticIndexedFrame.CreateDialogueImage(16, 16, colorIndex: 11),
        SyntheticIndexedFrame.CreateDialogueImage(16, 16, colorIndex: 12),
    ];

    private static PalDialogueIndexedImage CreateBackground() =>
        SyntheticIndexedFrame.CreateDialogueImage(320, 200, colorIndex: 0xF9);
}
