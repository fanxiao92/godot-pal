using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Xunit;
using DynamicFixture = Pal.Core.Tests.DynamicEventSessionTests.DynamicFixture;

namespace Pal.Core.UnitTests.Events;

public sealed class DynamicEventPendingTriggerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_trigger_waits_for_host_start_across_due_and_late_updates(bool touchingObject)
    {
        var fixture = new DynamicFixture();
        var language = new DialogueLanguagePackage("en",
        [
            new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("Yes")])
        ]);
        var session = new DynamicEventSession(fixture.Rules(touchingObject), DynamicFixture.Leader(),
            fixture.Load(), language, 1, 0, 0);
        if (!touchingObject) session.PressSearch();

        Assert.True(session.Update(100));
        var request = Assert.IsType<DynamicEventTriggerRequest>(session.PendingTrigger);
        Assert.Equal(5, request.Caller);
        Assert.Equal(1, request.SourceAddress);
        var waitingLeader = session.Current.Leader;
        uint waitingFrame = session.World.FrameNumber;
        var autoObject = session.World.Objects.Single(obj => obj.Id == 6);

        // The host has not presented the searched/touched scene or called StartTrigger.
        // Due ticks and a late update must retain the same request without advancing it.
        session.Press(ExplorationKey.EastPrimary);
        foreach (uint tick in new uint[] { 199, 200, 300, 1100, 1199, 1200 })
        {
            Assert.False(session.Update(tick));
            Assert.Equal(DynamicEventPhase.Trigger, session.Phase);
            Assert.True(session.BlocksSceneUpdates);
            Assert.Same(request, session.PendingTrigger);
            Assert.Null(session.Trigger);
            Assert.Equal(waitingLeader, session.Current.Leader);
            Assert.Equal(waitingFrame, session.World.FrameNumber);
            Assert.Equal(0, autoObject.State);
            Assert.Equal(15, autoObject.AutoEntry);
        }
        session.Release(ExplorationKey.EastPrimary);

        // Only the host's explicit start executes the original request and opens dialogue.
        var trigger = session.StartTrigger(request.Id);
        Assert.Same(trigger, session.Trigger);
        Assert.Equal(TriggerScriptPhase.WaitingForDisplay, trigger.Phase);
        var display = Assert.IsType<TriggerDialogueRequest>(trigger.PendingDisplay);
        display.Display.Update(24, false, true);
        display.Display.Update(100, true, false);
        Assert.True(trigger.AcknowledgeDisplay(display.Id));
        Assert.Equal(TriggerScriptPhase.WaitingForSceneWait, trigger.Phase);
        Assert.Equal(1, autoObject.State);
        var wait = Assert.IsType<TriggerSceneWaitRequest>(trigger.PendingSceneWait);
        Assert.Equal(3, wait.FramesRemaining);

        // Resuming a delayed trigger keeps the public 100 ms update boundary intact.
        Assert.False(session.Update(1299));
        Assert.Equal(3, wait.FramesRemaining);
        Assert.True(session.Update(1300));
        Assert.Equal(2, wait.FramesRemaining);
        Assert.Equal(1, autoObject.Direction);
        Assert.Equal(16, autoObject.AutoEntry);
        Assert.False(session.Update(1300));
        Assert.Equal(2, wait.FramesRemaining);
    }
}
