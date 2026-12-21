using Pal.Core.Dialogue;
using Pal.Core.Events;
using Xunit;

namespace Pal.Core.Tests;

public class DialogueControlBoundaryTests
{
    [Fact]
    public void Duplicate_blocks_fail_at_construction_but_incomplete_spans_fail_at_trigger_preflight()
    {
        var first = new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("A")]);
        var second = new DialogueMessageBlock(62, 62, [DialogueMessagePart.FromText("B")]);
        var duplicate = Assert.Throws<InvalidDataException>(() => new DialogueLanguagePackage("en", [first, first]));
        Assert.Contains("Duplicate message range 61+0", duplicate.Message);

        var events = new EventFixture().Load();
        var script = new TriggerScriptSession(events, new DialogueLanguagePackage("en", [first, second]));
        var missing = Assert.Throws<InvalidDataException>(() => script.GetCurrentEntryRequirements("shared", "npc", 60));
        Assert.Contains("shared.json#L0002 @0002", missing.Message);
        Assert.Contains("'en' is missing message range 61+1", missing.Message);
        Assert.Null(script.PendingDisplay);

        var complete = new DialogueMessageBlock(61, 62, [DialogueMessagePart.FromText("$1AB")]);
        var valid = new TriggerScriptSession(events, new DialogueLanguagePackage("en", [complete]));
        var preview = Assert.Single(valid.GetCurrentEntryRequirements("shared", "npc", 60).DisplayBlocks);
        Assert.Equal(1, Assert.Single(preview.MessageReferences).Span);
        Assert.Null(valid.PendingDisplay);
        valid.Start("shared", "npc", 60);
        var request = Assert.IsType<TriggerDialogueRequest>(valid.PendingDisplay);
        request.Display.Update(8, false, false);
        Assert.Equal("B", request.Display.Current.VisibleText);
        Assert.False(valid.AcknowledgeDisplay(request.Id));
        request.Display.Update(100, true, false);
        Assert.True(valid.AcknowledgeDisplay(request.Id));
        Assert.False(valid.AcknowledgeDisplay(request.Id));
        Assert.Equal(TriggerScriptPhase.Completed, valid.Phase);
    }

    [Theory]
    [InlineData("$7A")]
    [InlineData("$7B")]
    public void Two_characters_after_speed_are_sufficient_even_without_a_body(string text)
    {
        var block = new DialogueMessageBlock(61, 62, [DialogueMessagePart.FromText(text)]);
        var script = new TriggerScriptSession(new EventFixture().Load(), new DialogueLanguagePackage("en", [block]));
        Assert.Single(script.GetCurrentEntryRequirements("shared", "npc", 60).DisplayBlocks);
        script.Start("shared", "npc", 60);
        var request = Assert.IsType<TriggerDialogueRequest>(script.PendingDisplay);
        Assert.Equal(80, request.Display.DelayMilliseconds);
        request.Display.Update(0, false, false);
        Assert.Empty(request.Display.Current.VisibleText);
        Assert.Equal(DialogueDisplayPhase.WaitingForAdvance, request.Display.Current.Phase);
        request.Display.Update(100, true, false);
        Assert.True(script.AcknowledgeDisplay(request.Id));
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
    }

    [Theory]
    [InlineData("A\\", "A")]
    [InlineData("\\", "")]
    [InlineData("\\$", "$")]
    public void Escape_cannot_consume_the_next_message_or_bypass_the_wait(string text, string expected)
    {
        var block = new DialogueMessageBlock(1, 2, [DialogueMessagePart.FromText(text), DialogueMessagePart.Clear,
            DialogueMessagePart.FromText("Z")]);
        var display = new DialogueDisplaySession(block, 7, 0);
        display.Update(24, false, false);
        Assert.Equal(expected, display.Current.VisibleText);
        Assert.Single(display.Current.VisibleLines);
        Assert.Equal(DialogueDisplayPhase.WaitingForAdvance, display.Current.Phase);
        display.Update(100, true, false);
        display.Update(24, false, false);
        Assert.Equal("Z", display.Current.VisibleText);
        Assert.Equal(DialogueDisplayPhase.WaitingForAdvance, display.Current.Phase);
        display.Update(100, true, false);
        Assert.Equal(DialogueDisplayPhase.Completed, display.Current.Phase);
    }

    [Theory]
    [InlineData(true, 100u)]
    [InlineData(false, 1400u)]
    public void Popup_waits_for_the_next_key_poll_or_its_own_deadline(bool press, uint deadline)
    {
        var block = new DialogueMessageBlock(1, 1, [DialogueMessagePart.FromText("Gift")]);
        var display = new DialogueDisplaySession(block, 7, 0, box: "centerWindow");
        Assert.Equal("Gift", display.Current.VisibleText);
        display.Update(deadline - 1, press, false);
        Assert.Equal(DialogueDisplayPhase.TimedPause, display.Current.Phase);
        Assert.Equal(0, display.Current.PaletteRotation);
        display.Update(1, false, false);
        Assert.Equal(DialogueDisplayPhase.Completed, display.Current.Phase);
    }

    [Theory]
    [InlineData("$")]
    [InlineData("$7")]
    [InlineData("$-1")]
    [InlineData("$+1")]
    [InlineData("$ 1")]
    [InlineData("$999999999999")]
    [InlineData("$214748365")]
    [InlineData("$187904820")]
    [InlineData("~26843546")]
    public void Invalid_controls_are_rejected_before_the_first_glyph(string text)
    {
        var block = new DialogueMessageBlock(1, 1, [DialogueMessagePart.FromText(text)]);
        Assert.Throws<InvalidDataException>(() => new DialogueDisplaySession(block, 7, 0));
    }

    [Theory]
    [InlineData("A~123B(", 1405u)]
    [InlineData("A~12B", 137u)]
    [InlineData("A~B", 0u)]
    public void Pause_reads_the_whole_prefix_and_ends_the_line(string text, uint pause)
    {
        var display = new DialogueDisplaySession(new DialogueMessageBlock(1, 1, [DialogueMessagePart.FromText(text)]), 7, 0);
        display.Update(23, false, false);
        Assert.Equal("A", display.Current.VisibleText);
        display.Update(pause, false, false);
        Assert.Equal("A", display.Current.VisibleText);
        Assert.Equal(0, display.Current.PromptFrame);
        display.Update(1, false, false);
        Assert.Equal(DialogueDisplayPhase.Completed, display.Current.Phase);
    }

    [Theory]
    [InlineData("$1ABC", "BC", 8u)]
    [InlineData("$x7A", "A", 0u)]
    [InlineData("$12AB", "AB", 136u)]
    [InlineData("$123A", "3A", 1400u)]
    public void Speed_reads_the_decimal_prefix_but_consumes_only_two_characters(string text, string body, uint delay)
    {
        var display = new DialogueDisplaySession(new DialogueMessageBlock(1, 1, [DialogueMessagePart.FromText(text)]), 7, 0);
        display.Update(0, false, false);
        Assert.Equal((int)delay, display.DelayMilliseconds);
        if (delay != 0)
        {
            display.Update(delay - 1, false, false);
            Assert.Equal(body[..1], display.Current.VisibleText);
            display.Update(1, false, false);
            Assert.Equal(DialogueDisplayPhase.Typing, display.Current.Phase);
            display.Update(delay, false, false);
        }
        Assert.Equal(body, display.Current.VisibleText);
        Assert.Equal(DialogueDisplayPhase.WaitingForAdvance, display.Current.Phase);
    }
}
