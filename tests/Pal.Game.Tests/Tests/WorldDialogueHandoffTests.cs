using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldDialogueHandoffTests
{
    [TestCase(false, Key.Enter)]
    [TestCase(true, Key.Escape)]
    public async Task Automatic_page_then_confirmation_returns_to_a_distinct_key_wait(bool item, Key resume)
    {
        using var fixture = Campaign("upper", "$1AB~35ignored", "C").Build();
        using var host = new WorldBoundaryHost(Configuration(fixture));
        var main = host.Main;
        await host.AwaitUpdates(1);
        if (item) await SelectItemTarget(host);
        var display = main.Display!;
        var session = main.Dynamic!;
        var samples = new List<(DialogueDisplayPhase? Phase, string? Text, bool Focus, uint Cash,
            DynamicEventPhase WorldPhase, int Entry, uint Frame, int? Caller, int? Address)>();
        void Observe() => samples.Add((display.Current?.Phase, display.Current?.VisibleText,
            main.GetViewport().GuiGetFocusOwner() == display, main.WorldCash!.Cash,
            session.Phase, session.World.Objects[0].TriggerEntry, session.World.FrameNumber,
            session.PendingTrigger?.Caller, session.PendingTrigger?.SourceAddress));
        main.UpdateCompleted += Observe;
        try
        {
            host.Tap(Key.Enter);
            await host.WaitFor(() => display.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance, "ordinary page");
            var script = main.ActiveWorldTriggerScript!;
            var request = script.PendingDisplay!;
            AssertThat(request.MessageReferences.Single().Span).IsEqual(1);
            AssertThat(display.Current!.VisibleText).IsEqual("C");
            AssertThat(display.Current.VisibleLines.Single().LineIndex).IsEqual(0);
            AssertThat(main.WorldDialogueBackgroundRestoreCount).IsEqual(1);
            AssertThat(main.Menu!.Mode).IsEqual(item ? ExplorationMenuMode.ItemScript : ExplorationMenuMode.Closed);
            main.Notification((int)Node.NotificationWMWindowFocusOut);
            main.Notification((int)Node.NotificationApplicationFocusOut);
            await host.AwaitUpdates(1);
            main.Notification((int)Node.NotificationApplicationFocusIn);
            main.Notification((int)Node.NotificationWMWindowFocusIn);
            await host.AwaitUpdates(1);
            AssertThat(script.PendingDisplay!.Id).IsEqual(request.Id);
            var first = samples.First(s => s.Phase is not null);
            AssertThat(first.Focus).IsTrue();
            AssertThat(samples.First(s => !string.IsNullOrEmpty(s.Text)).Text).IsEqual("B");
            AssertThat(samples.Where(s => s.Phase == DialogueDisplayPhase.TimedPause).Select(s => s.Text).Distinct().ToArray()).ContainsExactly("B");
            AssertThat(samples.Where(s => s.Phase == DialogueDisplayPhase.WaitingForAdvance).Select(s => s.Text).Distinct().ToArray()).ContainsExactly("C");

            host.Tap(Key.Enter);
            await host.WaitFor(() => script.PendingTransition is not null, "0x004D after the page receipt");
            AssertThat(script.AcknowledgeDisplay(request.Id)).IsFalse();
            var wait = script.PendingTransition!;
            AssertThat(wait.Kind).IsEqual("waitForAnyKey");
            AssertThat(main.WorldDialogueBackgroundRestoreCount).IsEqual(2);
            host.Tap(Key.Down);
            await host.AwaitUpdates(1);
            host.Tap(Key.H);
            host.SendRaw(Key.Enter, pressed: true, echo: true);
            await host.AwaitUpdates(1);
            AssertThat(script.PendingTransition!.Id).IsEqual(wait.Id);
            AssertThat(samples.All(s => s.Cash == 0)).IsTrue();
            AssertThat(samples.Last().Phase).IsEqual(DialogueDisplayPhase.Completed);
            int beforeResume = samples.Count;
            host.Tap(resume);
            await host.WaitFor(() => main.ActiveWorldTriggerScript is null, "script returned to its owner");
            AssertThat(script.AcknowledgeTransition(wait.Id)).IsFalse();
            AssertThat(script.ReturnEntry).IsEqual(7);
            if (item)
            {
                AssertThat(session.World.ObjectScripts[(202, 0)]).IsEqual(7);
                AssertThat(main.WorldInventory!.GetAmount(202)).IsEqual(1);
            }
            else
            {
                // Search writes back before Returning clears transient keys on the next due world tick.
                var returned = samples.Skip(beforeResume).First(s => s.WorldPhase != DynamicEventPhase.Trigger);
                AssertThat((returned.WorldPhase, returned.Entry, returned.Cash)).IsEqual((DynamicEventPhase.Returning, 7, 1u));
                await host.WaitFor(() => !session.BlocksSceneUpdates, "exploration accepts a fresh search");
                AssertThat(session.Phase).IsEqual(DynamicEventPhase.Exploring);
            }
            AssertThat(main.WorldCash!.Cash).IsEqual(1u);
            AssertThat(main.Menu.Mode).IsEqual(item ? ExplorationMenuMode.ItemTargets : ExplorationMenuMode.Closed);
            uint frame = session.World.FrameNumber;
            int beforeAction = samples.Count;
            host.Tap(Key.Enter);
            if (item) await host.AwaitUpdates(1);
            else
            {
                await host.WaitFor(() => session.World.FrameNumber != frame, "first world tick after search");
                var hit = samples.Skip(beforeAction).First(s => s.Frame != frame);
                AssertThat((hit.Caller, hit.Address)).IsEqual(((int?)1, (int?)7));
                AssertThat(hit.Cash).IsEqual(8u);
            }
            AssertThat(main.WorldCash.Cash).IsEqual(8u);
            await host.AwaitUpdates(2);
            AssertThat(main.WorldCash.Cash).IsEqual(8u);
            AssertThat(main.WorldDialogueBackgroundRestoreCount).IsEqual(2);
            if (item) AssertThat(main.WorldInventory!.GetAmount(202)).IsEqual(0);
            host.AssertHealthy();
        }
        finally { main.UpdateCompleted -= Observe; }
    }

    [TestCase("upper", "empty")]
    [TestCase("lower", "empty")]
    [TestCase("upper", "clear")]
    [TestCase("lower", "clear")]
    [TestCase("upper", "after")]
    [TestCase("lower", "after")]
    public async Task Blank_body_counts_as_a_line_but_clear_alone_needs_no_confirmation(string box, string variant)
    {
        string?[] parts = variant switch { "empty" => [""], "clear" => [null], _ => ["A", ""] };
        using var fixture = Campaign(box, parts).Build();
        using var host = new WorldBoundaryHost(Configuration(fixture));
        var main = host.Main;
        await host.AwaitUpdates(1);
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.Display!.Current?.Phase is DialogueDisplayPhase.WaitingForAdvance or DialogueDisplayPhase.Completed,
            "body wait or immediate clear");
        var snapshot = main.Display!.Current!;
        AssertThat(main.Display.DisplayBox).IsEqual(box);
        AssertThat(snapshot.TitleText).IsEqual("");
        AssertThat(snapshot.VisibleLines.Count).IsEqual(variant switch { "empty" => 1, "clear" => 0, _ => 2 });
        if (variant == "clear") AssertThat(snapshot.Phase).IsEqual(DialogueDisplayPhase.Completed);
        else
        {
            AssertThat(snapshot.Phase).IsEqual(DialogueDisplayPhase.WaitingForAdvance);
            AssertThat(snapshot.VisibleLines.Last().Runs.Count).IsEqual(0);
            if (variant == "after") AssertThat(snapshot.VisibleLines[0].Runs.Single().Text).IsEqual("A");
            host.Tap(Key.Enter);
        }
        await host.WaitFor(() => main.ActiveWorldTriggerScript?.PendingTransition is not null, "clear returned to wait");
        await host.AwaitUpdates(1);
        AssertThat(main.WorldDialogueBackgroundRestoreCount).IsEqual(1);
        AssertThat(main.WorldCash!.Cash).IsEqual(0u);
        host.Tap(Key.Space);
        await host.WaitFor(() => main.ActiveWorldTriggerScript is null, "wait completed");
        AssertThat(main.WorldCash.Cash).IsEqual(1u);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Popup_is_complete_on_attachment_and_returns_once_by_timeout_or_new_press(bool press)
    {
        using var fixture = Campaign("centerWindow", "Gift").Build();
        using var host = new WorldBoundaryHost(Configuration(fixture));
        var main = host.Main;
        await host.AwaitUpdates(1);
        var frames = new List<DialogueDisplaySnapshot?>();
        void Observe() => frames.Add(main.Display!.Current);
        main.UpdateCompleted += Observe;
        try
        {
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.Display!.Current is not null, "popup attached");
            AssertThat(main.Display!.DisplayBox).IsEqual("centerWindow");
            if (press) host.Tap(Key.Space);
            await host.WaitFor(() => main.ActiveWorldTriggerScript?.PendingTransition is not null, "popup returned");
            var popup = frames.First(f => f is not null)!;
            AssertThat(popup.VisibleText).IsEqual("Gift");
            AssertThat(popup.Phase).IsEqual(DialogueDisplayPhase.TimedPause);
            AssertThat(frames.All(f => f is null || (f.PaletteRotation == 0 && f.Phase != DialogueDisplayPhase.WaitingForAdvance))).IsTrue();
            await host.AwaitUpdates(1);
            AssertThat(main.WorldCash!.Cash).IsEqual(0u);
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.ActiveWorldTriggerScript is null, "post-popup marker");
            AssertThat(main.WorldCash.Cash).IsEqual(1u);
            AssertThat(main.WorldDialogueBackgroundRestoreCount).IsEqual(1);
        }
        finally { main.UpdateCompleted -= Observe; }
    }

    [TestCase]
    public void Duplicate_range_rejects_world_initialization_before_an_input_can_start_the_trigger()
    {
        using var fixture = Campaign("upper", "A")
            .WithDialogueMessages("en", messages => messages.Add(messages.Single())).Build();
        var main = new Main();
        main.Configure(Configuration(fixture));
        using var runner = ISceneRunner.Load(main, autoFree: true);
        AssertThat(main.Failure!).Contains("Duplicate message range 1+1");
        AssertThat(main.Dynamic).IsNull();
        AssertThat(main.Display).IsNull();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Trigger_preflight_rejects_a_missing_span_or_short_speed_before_attachment(bool missing)
    {
        var campaign = Campaign("upper", missing ? "A" : "$7");
        if (missing) campaign.WithDialogueMessages("en", messages => messages.Single().EndMessageId = 1);
        using var fixture = campaign.Build();
        using var host = new WorldBoundaryHost(Configuration(fixture));
        await host.AwaitUpdates(1);
        var main = host.Main;
        var cash = main.WorldCash!;
        int failures = 0;
        void Failed(string _) => failures++;
        main.Failed += Failed;
        try
        {
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.Failure is not null || main.Display?.Current is not null, "first display or rejection");
            AssertThat(main.Failure!).Contains("L0002 @0002");
            AssertThat(main.Failure!).Contains(missing ? "missing message range 1+1" : "'$' delay control");
            AssertThat(main.WorldDialoguePaletteChangedCount).IsEqual(0);
            host.Tap(Key.Enter);
            AssertThat(failures).IsEqual(1);
            AssertThat(cash.Cash).IsEqual(0u);
        }
        finally { main.Failed -= Failed; }
    }

    private static async Task SelectItemTarget(WorldBoundaryHost host)
    {
        var menu = host.Main.Menu!;
        host.Main.WorldInventory!.AddItem(202, 2);
        host.Tap(Key.Escape);
        await host.AwaitUpdates(1);
        for (int i = 0; i < menu.Entries.Count && menu.Entries[menu.SelectedEntry].Page != ExplorationMenuPage.Items; i++)
        {
            host.Tap(Key.Down);
            await host.AwaitUpdates(1);
        }
        host.Tap(Key.Enter);
        await host.AwaitUpdates(1);
        host.Tap(Key.Enter);
        await host.AwaitUpdates(1);
        AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.ItemTargets);
    }

    private static GameSceneConfiguration Configuration(SyntheticCampaignFixture fixture) =>
        fixture.CreateConfiguration(language: "en", saveDirectory: $"user://dialogue-{fixture.Guid}", battleSeed: 1);

    private static SyntheticCampaignBuilder Campaign(string box, params string?[] parts)
    {
        string setBox = box == "centerWindow"
            ? """{"label":"L0001","op":"setDialog","box":"centerWindow","color":0,"next":"L0002","source":{"index":1,"opcode":62,"operands":[0,0,0]}}"""
            : $$$"""{"label":"L0001","op":"setDialog","box":"{{{box}}}","portraitId":0,"color":0,"rngWord":0,"next":"L0002","source":{"index":1,"opcode":{{{(box == "upper" ? 60 : 61)}}},"operands":[0,0,0]}}""";
        return SyntheticCampaignFixture.Create().WithEventObject1Trigger(1)
            .WithObjects(objects => objects.Single(o => o.ObjectId == 202).RawWords = [0, 30, 1, 0, 0, 0, 9])
            .WithDialogueMessages("en", messages =>
            {
                var range = messages.Single();
                range.EndMessageId = 2;
                range.Entries.Clear();
                foreach (string? text in parts)
                    range.Entries.Add(text is null ? new PalDialogueMessageEntry { Kind = PalDialogueMessageEntry.EntryKind.Clear }
                        : new PalDialogueMessageEntry { Kind = PalDialogueMessageEntry.EntryKind.Text, Text = text });
            })
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {{{setBox}}},
                  {"label":"L0002","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0003","source":{"index":2,"opcode":65535,"operands":[1,0,0]}},
                  {"label":"L0003","op":"showDialog","messageId":2,"descriptionLineWord":0,"next":"L0004","source":{"index":3,"opcode":65535,"operands":[2,0,0]}},
                  {"label":"L0004","op":"waitForAnyKey","next":"L0005","source":{"index":4,"opcode":77,"operands":[0,0,0]}},
                  {"label":"L0005","op":"changeCash","amount":1,"to":"L0000","next":"L0006","source":{"index":5,"opcode":30,"operands":[1,0,0]}},
                  {"label":"L0006","op":"end","mode":"advance","next":"L0007","source":{"index":6,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0007","op":"changeCash","amount":7,"to":"L0000","next":"L0008","source":{"index":7,"opcode":30,"operands":[7,0,0]}},
                  {"label":"L0008","op":"end","mode":"keep","next":null,"source":{"index":8,"opcode":0,"operands":[0,0,0]}}
                ]
                """);
    }
}
