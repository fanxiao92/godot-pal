using System.Text.Json.Nodes;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Xunit;
using static Pal.Core.Tests.DynamicEventSessionTests;

namespace Pal.Core.UnitTests;

public sealed class NestedAutoWaitTests
{
    [Theory]
    [InlineData(11)] // synchronous
    [InlineData(10)] // wait for input
    [InlineData(9)]  // run a nested scene update before waiting for input
    public void Auto_call_writes_its_successor_after_the_child_edits_the_owners_entry(int childEntry)
    {
        var fixture = new DynamicFixture();
        Set(1, 0x0049, """{"op":"setState","eventObjectId":6,"state":1}""");
        Set(2, 0x0009, """{"op":"waitUpdate","frames":2,"runTriggers":0,"updateGestures":0}""");
        Set(3, 0x0001, """{"op":"end","mode":"advance"}""");
        Set(9, 0x0009, """{"op":"waitUpdate","frames":1,"runTriggers":0,"updateGestures":0}""");
        Set(10, 0x004D, """{"op":"waitForAnyKey"}""");
        Set(11, 0x0024, """{"op":"setAutoEntry","eventObjectId":6,"entry":18}""");
        Set(12, 0x0001, """{"op":"end","mode":"advance"}""");
        Set(15, 0x0004, $$"""{"op":"call","to":"L{{childEntry:D4}}","eventObjectId":5}""");
        Set(16, 0x0049, """{"op":"setState","eventObjectId":6,"state":2}""");
        Set(17, 0, """{"op":"end","mode":"keep"}""");
        var session = new DynamicEventSession(fixture.Rules(), DynamicFixture.Leader(), fixture.Load(),
            new DialogueLanguagePackage("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("A")])]), 1, 0, 0);
        var owner = session.World.Objects.Single(o => o.Id == 6);
        var npc = session.World.Objects.Single(o => o.Id == 5);
        session.PressSearch();
        Assert.True(session.Update(100));
        var request = session.PendingTrigger!;
        var parent = session.StartTrigger(request.Id);
        var wait = parent.PendingSceneWait!;
        Assert.True(session.Update(200));
        uint now = 200;
        if (childEntry != 11)
        {
            var child = session.Trigger!;
            Assert.NotSame(parent, child);
            Assert.Equal(5, child.Caller);
            if (childEntry == 9)
            {
                Assert.True(session.Update(now += 100));
                Assert.Same(child, session.Trigger);
                Assert.Equal((1, 15), (owner.State, owner.AutoEntry));
            }
            Assert.Equal("waitForAnyKey", child.PendingTransition!.Kind);
            var id = child.PendingTransition.Id;
            Assert.False(session.Update(now += 100));
            Assert.Equal(2, wait.FramesRemaining);
            int suspendedEntry = owner.AutoEntry;
            Assert.True(child.AcknowledgeTransition(id));
            Assert.False(child.AcknowledgeTransition(id));
            Assert.Equal((13, 18), (child.ReturnEntry, owner.AutoEntry));
            Assert.True(session.Update(now += 100));
            Assert.Equal((15, 16), (suspendedEntry, owner.AutoEntry));
        }
        Assert.Same(parent, session.Trigger);
        Assert.Same(request, session.PendingTrigger);
        Assert.Equal((1, 16, 0, 1), (wait.FramesRemaining, owner.AutoEntry, npc.AutoEntry, npc.TriggerEntry));
        Assert.True(session.Update(now += 100));
        Assert.Equal((2, 17, 4), (owner.State, owner.AutoEntry, parent.ReturnEntry));
        Assert.True(session.Update(now + 100));
        Assert.Equal((4, 0), (npc.TriggerEntry, owner.TriggerEntry));

        void Set(int address, int opcode, string body)
        {
            var node = JsonNode.Parse(body)!.AsObject();
            node["label"] = $"L{address:D4}";
            node["next"] = $"L{address + 1:D4}";
            node["source"] = JsonNode.Parse($$"""{"index":{{address}},"opcode":{{opcode}},"operands":[0,0,0]}""");
            fixture.Commands[address] = node;
        }
    }
}
