using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldRngHandoffTests
{
    [TestCase(2, 2, false, Timeout = 25000)]
    [TestCase(1, 2, false, Timeout = 25000)]
    [TestCase(2, 1, false, Timeout = 25000)]
    [TestCase(0, 2, false, Timeout = 25000)]
    [TestCase(2, 0, false, Timeout = 25000)]
    [TestCase(0, 0, false, Timeout = 25000)]
    [TestCase(2, 2, true, Timeout = 25000)]
    public async Task Last_wait_frame_plays_auto_then_parent_once_before_changing_scene(int autoFrames, int parentFrames, bool call)
    {
        using var fixture = Campaign(autoFrames, parentFrames, call, 0x0009);
        WorldNestedAutoWaitTests.InstallTwoFrameMovie(fixture);
        await WorldNestedAutoWaitTests.Run(fixture, async host =>
        {
            var main = host.Main;
            var session = main.Dynamic!;
            var world = session.World;
            var npc = world.Objects[0];
            var owner = world.Objects[1];
            var player = main.WorldCutscenePlayer!;
            TriggerScriptSession? parent = null;
            TriggerSceneWaitRequest? wait = null;

            // Keep every change, including a request changing identity without a new frame.
            var trace = new List<Sample>();
            void Capture()
            {
                if (wait is null)
                {
                    if (session.Trigger?.PendingSceneWait is not { } pending) return;
                    parent = session.Trigger;
                    wait = pending;
                }
                var auto = session.PendingAutoTransition;
                var trigger = session.Trigger?.PendingTransition;
                var sample = new Sample(auto?.Id, trigger?.Id, trigger?.Position.SourceAddress,
                    wait.FramesRemaining, player.IsRngPlaying, player.RngFramesPresented,
                    world.CutsceneCanvas.Pixels[0], main.WorldCash!.Cash);
                if (trace.Count == 0 || trace[^1] != sample) trace.Add(sample);
            }
            main.UpdateCompleted += Capture;
            try
            {
                host.Tap(Key.Enter);
                await host.WaitFor(() => player.RngFramesPresented > autoFrames + parentFrames
                    || (main.ActiveScene?.SceneId == 2 && !world.EnteringScene && !session.BlocksSceneUpdates),
                    "single handoff and destination entry");
            }
            finally { main.UpdateCompleted -= Capture; }

            AssertThat(parent).IsNotNull();
            AssertThat(trace.Count).IsGreaterEqual(2);
            AssertThat((parent!.Caller, trace[0].Remaining, trace[0].Frames)).IsEqual((1, 1, 0));
            AssertThat(player.RngFramesPresented).IsEqual(autoFrames + parentFrames);
            var expected = new List<Sample> { new(null, null, null, 1, false, 0, 0, 0) };
            Guid? firstId = null;
            if (autoFrames == 2)
            {
                firstId = call ? trace[1].TriggerId : trace[1].AutoId;
                AssertThat(firstId.GetValueOrDefault() != Guid.Empty).IsTrue();
                expected.Add(new(call ? null : firstId, call ? firstId : null, call ? 7 : null, 1, true, 1, 1, 0));
                if (call) expected.Add(new(null, null, null, 1, false, 2, 3, 0));
                else AssertThat(session.AcknowledgeAutoTransition(firstId!.Value)).IsFalse();
            }
            if (parentFrames > 0)
            {
                var parentId = trace.Find(sample => sample.TriggerAddress == 3).TriggerId;
                AssertThat(parentId.GetValueOrDefault() != Guid.Empty && parentId != firstId).IsTrue();
                if (autoFrames > 0 && !call) expected.Add(new(null, parentId, 3, 0, false, autoFrames, 3, 0));
                if (parentFrames == 2) expected.Add(new(null, parentId, 3, 0, true, autoFrames + 1, 1, 0));
                AssertThat(parent.AcknowledgeTransition(parentId!.Value)).IsFalse();
            }
            expected.Add(new(null, null, null, 0, false, autoFrames + parentFrames, (byte)(autoFrames + parentFrames == 0 ? 0 : 3), 7));
            AssertThat(trace.ToArray()).ContainsExactly(expected.ToArray());
            AssertThat((parent.ReturnEntry, npc.TriggerEntry, owner.AutoEntry)).IsEqual((7, 7, autoFrames == 0 ? 0 : call ? 10 : 8));
            AssertThat(player.IsOverlayVisible).IsFalse();
            AssertThat(world.SceneId).IsEqual(2);
            host.Press(Key.Right);
            await host.WaitFor(() => main.Exploration!.Leader.X > 160, "movement on scene 2");
            host.Release(Key.Right);
            AssertThat(main.WorldCash!.Cash).IsEqual(7u);
            AssertThat(player.RngFramesPresented).IsEqual(autoFrames + parentFrames);
        });
    }

    private readonly record struct Sample(Guid? AutoId, Guid? TriggerId, int? TriggerAddress,
        int Remaining, bool Playing, int Frames, byte FirstIndex, uint Cash);

    [TestCase(0x0080, 32, Timeout = 25000)]
    [TestCase(0x0085, 0, Timeout = 25000)]
    public async Task Only_the_scene_updating_fade_plays_the_old_objects_movie_before_departure(int opcode, int steps)
    {
        using var fixture = Campaign(2, 2, false, opcode);
        WorldNestedAutoWaitTests.InstallTwoFrameMovie(fixture);
        await WorldNestedAutoWaitTests.Run(fixture, async host =>
        {
            var main = host.Main;
            var session = main.Dynamic!;
            var owner = session.World.Objects[1];
            var player = main.WorldCutscenePlayer!;
            TriggerTransitionRequest? pause = null;
            var frames = new List<(int Index, int Steps, int AutoAddress)>();
            void Capture()
            {
                pause ??= session.Trigger?.PendingTransition;
                if (player.RngFramesPresented > frames.Count)
                    frames.Add((session.World.CutsceneCanvas.Pixels[0], pause!.SceneFramesCompleted,
                        session.PendingAutoTransition?.Position.SourceAddress ?? 0));
            }
            main.UpdateCompleted += Capture;
            try
            {
                host.Tap(Key.Enter);
                await host.WaitFor(() => main.ActiveScene?.SceneId == 2 && !session.BlocksSceneUpdates
                    && !session.World.EnteringScene, "fade or delay followed by parent movie and scene 2");
            }
            finally { main.UpdateCompleted -= Capture; }
            AssertThat((pause!.Position.SourceAddress, pause.SceneFramesCompleted)).IsEqual((2, steps));
            if (steps > 0)
                AssertThat(frames.ToArray()).ContainsExactly((1, 0, 7), (3, 1, 0), (1, 32, 0), (3, 32, 0));
            else
                AssertThat(frames.ToArray()).ContainsExactly((1, 0, 0), (3, 0, 0));
            AssertThat(player.RngFramesPresented).IsEqual(frames.Count);
            AssertThat(owner.AutoEntry).IsEqual(steps > 0 ? 8 : 7);
            AssertThat(main.WorldCash!.Cash).IsEqual(7u);
        });
    }

    // Both routes select the same two-frame movie. Starting on frame 1 finishes in StartRngPlayback.
    private static SyntheticCampaignFixture Campaign(int autoFrames, int parentFrames, bool call, int pause)
    {
        var commands = new JsonArray();
        void Add(int opcode, string body, bool last = false)
        {
            int index = commands.Count;
            var node = JsonNode.Parse(body)!.AsObject();
            node["label"] = $"L{index:D4}";
            node["next"] = last ? null : $"L{index + 1:D4}";
            node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""");
            commands.Add(node);
        }
        static string Movie(int frames) => $$"""{"op":"playRng","startFrame":{{(frames == 1 ? 1 : 0)}},"endFrame":1,"speed":16}""";
        const string keep = """{"op":"end","mode":"keep"}""";
        int entry = autoFrames == 0 ? 0 : call ? 9 : 7;
        Add(0, keep);
        Add(0x0024, $$"""{"op":"setAutoEntry","eventObjectId":2,"entry":{{entry}}}""");
        Add(pause, pause switch
        {
            0x0009 => """{"op":"waitUpdate","frames":1,"runTriggers":0,"updateGestures":0}""",
            0x0080 => """{"op":"toggleDayNightPalette","paletteOnly":0}""",
            0x0085 => """{"op":"delay","delayUnits":5}""",
            _ => throw new ArgumentOutOfRangeException(nameof(pause))
        });
        if (parentFrames > 0) Add(0x0037, Movie(parentFrames));
        else Add(0x0053, """{"op":"useDayPalette"}""");
        Add(0x001E, """{"op":"changeCash","amount":7,"to":"L0000"}""");
        Add(0x0059, """{"op":"changeScene","sceneId":2}""");
        Add(1, """{"op":"end","mode":"advance"}""");
        Add(0x0037, Movie(autoFrames));
        Add(0, keep);
        Add(0x0004, """{"op":"call","to":"L0007","eventObjectId":0}""");
        Add(0, keep, last: true);
        return SyntheticCampaignFixture.Create().WithEventObject1Trigger(1)
            .WithAdditionalScene(new SyntheticSceneSpec(2, 2, WEventObjectIndex: 2, NextEventObjectIndex: 2))
            .WithCommandsJson(commands.ToJsonString()).Build();
    }
}
