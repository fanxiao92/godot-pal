using System.Text.Json.Nodes;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Xunit;
using static Pal.Core.Tests.DynamicEventSessionTests;

namespace Pal.Core.UnitTests;

public sealed class RngHandoffTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    public void Direct_auto_movie_owns_the_last_wait_frame_until_its_receipt(int autoStart, int parentStart)
    {
        var session = Start(0x0009, """{"op":"waitUpdate","frames":1,"runTriggers":0,"updateGestures":0}""", autoStart, parentStart);
        var parent = session.Trigger!;
        var wait = parent.PendingSceneWait!;
        uint frame = session.World.FrameNumber;
        Assert.True(session.Update(200));
        var auto = Assert.IsType<TriggerTransitionRequest>(session.PendingAutoTransition);
        Assert.Equal((15, autoStart), (auto.Position.SourceAddress, auto.RngPlayback!.StartFrame));
        Assert.False(parent.AcknowledgeTransition(auto.Id));
        Assert.False(session.Update(300));
        Assert.Same(auto, session.PendingAutoTransition);
        Assert.Same(wait, parent.PendingSceneWait);
        Assert.Null(parent.PendingTransition);
        Assert.Equal((1, frame), (wait.FramesRemaining, session.World.FrameNumber));

        Assert.True(session.AcknowledgeAutoTransition(auto.Id));
        var next = Assert.IsType<TriggerTransitionRequest>(parent.PendingTransition);
        Assert.NotEqual(auto.Id, next.Id);
        Assert.Equal((3, parentStart), (next.Position.SourceAddress, next.RngPlayback!.StartFrame));
        Assert.Equal((0, frame + 1), (wait.FramesRemaining, session.World.FrameNumber));
        Assert.Null(session.PendingAutoTransition);
        Assert.False(session.AcknowledgeAutoTransition(auto.Id));
        Assert.False(session.AcknowledgeAutoTransition(next.Id));
        Assert.False(parent.AcknowledgeTransition(auto.Id));
        Assert.False(session.Update(400));
        Assert.Same(next, parent.PendingTransition);
        Assert.Null(session.World.PendingSceneChange);
        Assert.True(parent.AcknowledgeTransition(next.Id));
        Assert.False(parent.AcknowledgeTransition(next.Id));
        Assert.Equal(2, session.World.PendingSceneChange!.TargetSceneId);
        Assert.Equal(6, parent.ReturnEntry);
    }

    [Theory]
    [InlineData(0x0080, "{\"op\":\"toggleDayNightPalette\",\"paletteOnly\":0}", 32)]
    [InlineData(0x0093, "{\"op\":\"sceneFade\",\"step\":16}", 4)]
    [InlineData(0x0080, "{\"op\":\"toggleDayNightPalette\",\"paletteOnly\":1}", 0)]
    [InlineData(0x0085, "{\"op\":\"delay\",\"delayUnits\":5}", 0)]
    [InlineData(0x004D, "{\"op\":\"waitForAnyKey\"}", 0)]
    public void Only_scene_updating_steps_run_the_old_scenes_movie_before_the_parent(int opcode, string command, int steps)
    {
        var session = Start(opcode, command, 0, 0);
        var parent = session.Trigger!;
        var pause = parent.PendingTransition!;
        var owner = session.World.Objects.Single(obj => obj.Id == 6);
        uint frame = session.World.FrameNumber;
        Assert.Equal(steps, pause.SceneFrameCount);
        Assert.Equal(steps > 0, session.Update(200));
        Assert.False(session.Update(300));
        Assert.Same(pause, parent.PendingTransition);
        Assert.Equal((0, frame), (pause.SceneFramesCompleted, session.World.FrameNumber));
        if (steps > 0)
        {
            var auto = Assert.IsType<TriggerTransitionRequest>(session.PendingAutoTransition);
            Assert.Equal((15, "playRng"), (auto.Position.SourceAddress, auto.Kind));
            Assert.False(session.AcknowledgeAutoTransition(pause.Id));
            Assert.True(session.AcknowledgeAutoTransition(auto.Id));
            Assert.False(session.AcknowledgeAutoTransition(auto.Id));
            for (int i = 1; i <= steps; i++)
            {
                Assert.Same(pause, parent.PendingTransition);
                Assert.Equal((i, frame + (uint)i), (pause.SceneFramesCompleted, session.World.FrameNumber));
                Assert.True(session.Update(300u + (uint)i * 100));
            }
            Assert.Equal(16, owner.AutoEntry);
        }
        else
        {
            if (opcode == 0x0085) Assert.Equal(400, pause.Parameter);
            Assert.Null(session.PendingAutoTransition);
            Assert.True(parent.AcknowledgeTransition(pause.Id));
            Assert.Equal(15, owner.AutoEntry);
        }
        Assert.Null(session.PendingAutoTransition);
        Assert.False(parent.AcknowledgeTransition(pause.Id));
        Assert.Equal(3, parent.PendingTransition!.Position.SourceAddress);
        Assert.True(parent.AcknowledgeTransition(parent.PendingTransition.Id));
        Assert.Equal(2, session.World.PendingSceneChange!.TargetSceneId);
    }

    private static DynamicEventSession Start(int opcode, string pause, int autoStart, int parentStart)
    {
        var fixture = new DynamicFixture();
        Set(1, 0x0049, """{"op":"setState","eventObjectId":6,"state":1}""");
        Set(2, opcode, pause);
        Set(3, 0x0037, Movie(parentStart));
        Set(4, 0x0059, """{"op":"changeScene","sceneId":2}""");
        Set(5, 1, """{"op":"end","mode":"advance"}""");
        Set(15, 0x0037, Movie(autoStart));
        Set(16, 0, """{"op":"end","mode":"keep"}""");
        var session = new DynamicEventSession(fixture.Rules(), DynamicFixture.Leader(), fixture.Load(),
            new DialogueLanguagePackage("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("A")])]), 1, 0, 0);
        session.PressSearch();
        Assert.True(session.Update(100));
        session.StartTrigger(session.PendingTrigger!.Id);
        return session;

        static string Movie(int start) => $$"""{"op":"playRng","startFrame":{{start}},"endFrame":1,"speed":16}""";

        void Set(int address, int op, string body)
        {
            var node = JsonNode.Parse(body)!.AsObject();
            node["label"] = $"L{address:D4}";
            node["next"] = $"L{address + 1:D4}";
            node["source"] = JsonNode.Parse($$"""{"index":{{address}},"opcode":{{op}},"operands":[0,0,0]}""");
            fixture.Commands[address] = node;
        }
    }
}
