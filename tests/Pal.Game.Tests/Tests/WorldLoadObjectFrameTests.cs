using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Exploration;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Extract;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldLoadObjectFrameTests
{
    [TestCase(6, false, 0, true, Timeout = 20000)]  // Offset alias.
    [TestCase(9, true, 0, true, Timeout = 20000)]   // Distinct third image.
    [TestCase(0, false, 0, false, Timeout = 20000)] // Empty terminal slot.
    [TestCase(9, false, 0, false, Timeout = 20000)] // End of buffer.
    [TestCase(6, false, 1, false, Timeout = 20000)] // Frame 3 is outside even the extended table.
    public async Task First_script_frame_uses_the_addressable_slot_not_the_animation_length(
        int lastWord, bool thirdImage, int frame, bool drawable)
    {
        using var fixture = SyntheticCampaignFixture.Create().WithEventObjects(
            new() { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 1, SpriteId = 10, SpriteFrames = 1 },
            new() { OwnerId = 2, X = 224, Y = 160, State = 1, SpriteId = 11, SpriteFrames = 2 })
            .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setObjectFacing","eventObjectId":2,"direction":1,"frame":{{{frame}}},"next":"L0002","source":{"index":1,"opcode":22,"operands":[2,1,{{{frame}}}]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
        byte[] raw = [3, 0, 6, 0, (byte)lastWord, 0, 1, 0, 1, 0, 1, 11, 1, 0, 1, 0, 1, 22];
        if (thirdImage) raw = [.. raw, 1, 0, 1, 0, 1, 33];
        var sprite = new PalSprite { SpriteId = 11, FrameCount = SpriteDecoder.GetFrameCount(raw), DecodedByteLength = raw.Length };
        for (int i = 0; i <= 2; i++)
        {
            if (!SpriteDecoder.TryDecodeFrame(raw, i, out var image)) continue;
            sprite.Frames.Add(new PalFrame { Index = i, SourceOffset = image!.SourceOffset, Width = image.Width,
                Height = image.Height, Indices = image.Pixels, Alpha = image.Alpha });
        }
        AssertThat(ResourceSaver.Save(sprite, $"{fixture.RootUri}/World/Sprites/Sprite-11.tres")).IsEqual(Error.Ok);
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", $"user://script-frame-{fixture.Guid}"));
        var main = host.Main;
        await host.AwaitUpdates(1);
        var obj = main.Dynamic!.World.Objects[1];
        AssertThat(main.WorldRenderPlan!.Commands.Single(c => c.ObjectId == 2).FrameIndex).IsEqual(0);
        AssertThat(main.ActiveScene!.SceneSprites[11].FrameCount).IsEqual(2);
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.Failure is not null || obj.Direction == 1, "first scripted facing update");
        AssertThat((obj.Direction, obj.CurrentFrame)).IsEqual((1, frame));
        if (!drawable)
        {
            AssertThat(main.Failure!).Contains($"Object 2 sprite 11 is missing frame {2 + frame}.");
            return;
        }
        host.AssertHealthy();
        var draw = main.WorldRenderPlan!.Commands.Single(c => c.ObjectId == 2);
        AssertThat((draw.ResourceId, draw.FrameIndex)).IsEqual((11, 2));
        AssertThat(main.ActiveScene!.IndexedTextureFor(draw)).IsNotNull();
    }

    [TestCase("visible", 4, false, Timeout = 25000)]
    [TestCase("offscreen", 4, false, Timeout = 25000)]
    [TestCase("hidden", 4, true, Timeout = 25000)]
    [TestCase("visible", 0, true, Timeout = 25000)]
    [TestCase("offscreen", 0, true, Timeout = 25000)]
    [TestCase("tail alias", 1, true, Timeout = 25000)]
    [TestCase("automatic three", 2, true, Timeout = 25000)]
    [TestCase("directional three", 2, true, Timeout = 25000)]
    public async Task Equipment_replay_must_leave_a_drawable_candidate_before_swap(string scenario, int frame, bool accepted)
    {
        int stride = scenario switch { "automatic three" => 0, "directional three" => 3, _ => 1 };
        int nominal = stride == 1 ? 1 : 3;
        using var fixture = CreateCampaign(frame, stride, scenario == "offscreen" ? 640 : 224, scenario == "hidden" ? 0 : 1);
        // A prepared tail alias is addressable without extending the automatic animation cycle.
        var sprite = SyntheticIndexedFrame.CreateSprite(11, scenario == "tail alias" ? 2 : nominal, createRgbaTexture: true);
        sprite.FrameCount = nominal;
        AssertThat(ResourceSaver.Save(sprite, $"{fixture.RootUri}/World/Sprites/Sprite-11.tres")).IsEqual(Error.Ok);
        string saves = $"user://world-load-frame-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: saves, battleSeed: 0));
            await host.AwaitUpdates(1);
            var main = host.Main;
            var scope = main.ActiveScene!;
            var session = main.Dynamic!;
            var menu = main.Menu!;
            AssertThat(scope.SceneSprites[11].FrameCount).IsEqual(nominal);
            await Search(host);
            AssertThat(main.WorldCash!.Cash).IsEqual(300u);
            await SaveAndSelectFirstSlot(host, saveBoth: true);
            var saved = PlayerSaveJson.Decode(main.SaveStorage!.ReadSlot(1)!, fixture.SourceIdentity);
            AssertThat(saved.World.ObjectScripts.Single(s => s.ObjectId == 161 && s.SlotIndex == 1).Entry).IsEqual(16);
            AssertThat(saved.World.Objects.SingleOrDefault(o => o.ObjectId == 2)?.CurrentFrame ?? 0).IsEqual(0);
            AssertThat(session.World.Objects.Single(o => o.Id == 2).CurrentFrame).IsEqual(0);
            int textures = scope.IndexedTextureCount;
            var oldPlan = main.WorldRenderPlan;
            await Press(host, Key.Enter);
            AssertThat(main.WorldLoadFailureTerminal).IsEqual(!accepted);
            AssertThat(menu.PendingLoad).IsNull();
            AssertThat(scope.IsDisposed).IsEqual(accepted);
            AssertThat(ReferenceEquals(main.ActiveScene, scope)).IsEqual(!accepted);
            AssertThat(ReferenceEquals(main.Dynamic, session)).IsEqual(!accepted);
            AssertThat(ReferenceEquals(main.Menu, menu)).IsEqual(!accepted);
            AssertThat(main.CurrentRecoverySlot).IsEqual(accepted ? 1 : 2);
            if (!accepted)
            {
                AssertThat(main.WorldLoadFailure!).Contains("Object 2 sprite 11 is missing frame 4");
                AssertThat(scope.IndexedTextureCount).IsEqual(textures);
                AssertThat(ReferenceEquals(oldPlan, main.WorldRenderPlan)).IsTrue();
                await DismissAndRedraw(host);
            }
            AssertThat(main.WorldLoadFailureTerminal).IsFalse();
            AssertThat(main.WorldLoadFailure).IsNull();
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
            var world = main.Dynamic!.World;
            AssertThat(world.PartyRoles.ToArray()).ContainsExactly(0);
            AssertThat(main.RoleLiveState!.Roles[0].Equipment.ToArray()).ContainsExactly(160, 161, 0, 0, 0, 0);
            var obj = world.Objects.Single(o => o.Id == 2);
            AssertThat(obj.CurrentFrame).IsEqual(accepted ? frame : 0);
            AssertThat(obj.SpriteFramesAuto).IsEqual(nominal);
            AssertDrawnFrames(main, scenario);

            // Seed 0 draws 78 then 32. Only a committed candidate may consume the first draw.
            await Search(host);
            AssertThat(main.WorldCash.Cash).IsEqual(accepted ? 301u : 310u);
            AssertThat(world.ObjectScripts[(161, 1)]).IsEqual(2);
            // From raw pose 2, the first NPC step wraps modulo 3 only for the automatic fallback.
            if (scenario == "automatic three") AssertThat(obj.CurrentFrame).IsEqual(0);
            if (scenario == "directional three") AssertThat(obj.CurrentFrame).IsEqual(3);

            // WaitFor may span several world ticks. Release at the first committed move, not at the next poll.
            var mode = main.Dynamic!.MovementMode;
            var start = (world.Leader.X, world.Leader.Y);
            AssertThat(start).IsEqual(((short)160, (short)112));
            uint? releaseFrame = null;
            (short X, short Y) first = default;
            (uint Frame, short X, short Y, bool Walking)? next = null;
            void ObserveEastStep()
            {
                var position = (world.Leader.X, world.Leader.Y);
                if (releaseFrame is { } released)
                {
                    if (world.FrameNumber != released)
                        next ??= (world.FrameNumber, position.X, position.Y, world.IsPartyWalking);
                    return;
                }
                if (position == start) return;
                first = position;
                releaseFrame = world.FrameNumber;
                host.Release(Key.Right);
            }
            main.UpdateCompleted += ObserveEastStep;
            try
            {
                host.Press(Key.Right);
                await host.WaitFor(() => next.HasValue, "world tick after releasing Right on the first east step");
            }
            finally
            {
                main.UpdateCompleted -= ObserveEastStep;
                if (!releaseFrame.HasValue) host.Release(Key.Right);
            }
            string trace = $"{mode}: Right at {start}, first move and release at frame {releaseFrame}: {first}, next: {next}";
            AssertThat(first).OverrideFailureMessage(trace).IsEqual(((short)176, (short)120));
            AssertThat(next.GetValueOrDefault()).OverrideFailureMessage(trace)
                .IsEqual((unchecked(releaseFrame.GetValueOrDefault() + 1u), (short)176, (short)120, false));
            AssertThat(world.IsPartyWalking).OverrideFailureMessage(trace).IsFalse();
            AssertThat((world.Leader.X, world.Leader.Y)).IsEqual(((short)176, (short)120));
            if (!accepted)
            {
                await SaveAndSelectFirstSlot(host, saveBoth: false);
                await Press(host, Key.Enter);
                AssertThat(main.WorldLoadFailure).IsNull();
                AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
                AssertThat(scope.IsDisposed).IsTrue();
                AssertThat(main.CurrentRecoverySlot).IsEqual(1);
                AssertThat(main.WorldCash!.Cash).IsEqual(310u);
                var restored = main.Dynamic!.World.Leader;
                AssertThat((restored.X, restored.Y)).IsEqual(((short)176, (short)120));
            }
            host.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    private static async Task DismissAndRedraw(WorldBoundaryHost host)
    {
        var main = host.Main;
        await Press(host, Key.Enter);
        AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.SystemMenu);
        foreach (var mode in new[] { ExplorationMenuMode.SystemItems, ExplorationMenuMode.MainMenu, ExplorationMenuMode.Closed })
        {
            await Press(host, Key.Escape);
            AssertThat(main.Menu.Mode).IsEqual(mode);
        }
        var previous = main.WorldRenderPlan;
        uint frame = main.Dynamic!.World.FrameNumber;
        await host.WaitFor(() => !ReferenceEquals(previous, main.WorldRenderPlan), "first old-world redraw");
        AssertThat(main.Dynamic.World.FrameNumber).IsNotEqual(frame);
    }

    private static void AssertDrawnFrames(Main main, string scenario)
    {
        var commands = main.WorldRenderPlan!.Commands;
        var leader = commands.Single(c => c.Source == SceneDrawSource.Leader);
        AssertThat((leader.ResourceId, leader.FrameIndex)).IsEqual((1, 0));
        AssertThat(main.ActiveScene!.IndexedTextureFor(leader)).IsNotNull();
        if (scenario is "hidden" or "offscreen")
        {
            AssertThat(commands.Any(c => c.ObjectId == 2)).IsFalse();
            return;
        }
        var npc = commands.Single(c => c.ObjectId == 2);
        int drawn = scenario switch { "tail alias" => 1, "automatic three" => 2, _ => 0 };
        AssertThat((npc.ResourceId, npc.FrameIndex)).IsEqual((11, drawn));
        AssertThat(main.ActiveScene.IndexedTextureFor(npc)).IsNotNull();
    }

    private static async Task Search(WorldBoundaryHost host)
    {
        var cash = host.Main.WorldCash!;
        uint before = cash.Cash;
        host.Tap(Key.Enter);
        await host.WaitFor(() => cash.Cash != before && !host.Main.Dynamic!.BlocksSceneUpdates, "search returns to exploration");
    }

    private static async Task Press(WorldBoundaryHost host, Key key)
    {
        host.Tap(key);
        await host.AwaitUpdates(1);
        host.AssertHealthy();
    }

    private static async Task SaveAndSelectFirstSlot(WorldBoundaryHost host, bool saveBoth)
    {
        var menu = host.Main.Menu!;
        await Press(host, Key.Escape);
        if (menu.Entries[menu.SelectedEntry].Page != ExplorationMenuPage.System) await Press(host, Key.Up);
        await Press(host, Key.Enter);
        if (menu.SelectedSystemItem != 0) await Press(host, Key.Up);
        await Press(host, Key.Enter);
        AssertThat(menu.SystemIntent).IsEqual(ExplorationSystemIntent.Save);
        await Press(host, Key.Enter);
        AssertThat(host.Main.CurrentRecoverySlot).IsEqual(1);
        if (saveBoth)
        {
            await Press(host, Key.Down);
            await Press(host, Key.Enter);
            AssertThat(host.Main.CurrentRecoverySlot).IsEqual(2);
        }
        await Press(host, Key.Escape);
        await Press(host, Key.Down);
        await Press(host, Key.Enter);
        if (saveBoth) await Press(host, Key.Up);
        AssertThat(menu.SystemIntent).IsEqual(ExplorationSystemIntent.Load);
        AssertThat(menu.SelectedSaveSlot).IsEqual(1);
    }

    private static SyntheticCampaignFixture CreateCampaign(int frame, int stride, int x, int state) => SyntheticCampaignFixture.Create()
        .WithObjects(objects =>
        {
            objects.Add(new() { ObjectId = 160, View = "item", RawWords = [0, 0, 0, 1, 0, 0, 66] });
            objects.Add(new() { ObjectId = 161, View = "item", RawWords = [0, 0, 0, 2, 0, 0, 66] });
        })
        .WithWords("en", words => { words[160] = "Cap"; words[161] = "Ring"; })
        .WithRoles(roles => { roles[0].Equipment[0] = 160; roles[0].Equipment[1] = 161; })
        .WithEventObjects(
            new() { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 3, SpriteId = 10, SpriteFrames = 1 },
            new() { OwnerId = 2, X = x, Y = 160, State = state, SpriteId = 11, SpriteFrames = stride })
        // The first search arms A/B for restore only. A draws; B writes the pose after the early plan.
        // The next search disarms B and pays the random reward, allowing a fresh save and reload.
        .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"end","mode":"keep","next":"L0002","source":{"index":1,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"setObjectScript","objectId":160,"value":14,"slotIndex":1,"next":"L0004","source":{"index":3,"opcode":144,"operands":[160,14,1]}},
              {"label":"L0004","op":"setObjectScript","objectId":161,"value":16,"slotIndex":1,"next":"L0005","source":{"index":4,"opcode":144,"operands":[161,16,1]}},
              {"label":"L0005","op":"changeCash","amount":300,"to":"L0000","next":"L0006","source":{"index":5,"opcode":30,"operands":[300,0,0]}},
              {"label":"L0006","op":"end","mode":"advance","next":"L0007","source":{"index":6,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0007","op":"setObjectScript","objectId":161,"value":2,"slotIndex":1,"next":"L0008","source":{"index":7,"opcode":144,"operands":[161,2,1]}},
              {"label":"L0008","op":"walkNpcStep","eventObjectId":2,"xOffset":0,"yOffset":0,"next":"L0009","source":{"index":8,"opcode":108,"operands":[2,0,0]}},
              {"label":"L0009","op":"randomJump","rate":50,"to":"L000C","next":"L000A","source":{"index":9,"opcode":6,"operands":[50,12,0]}},
              {"label":"L000A","op":"changeCash","amount":1,"to":"L0000","next":"L000B","source":{"index":10,"opcode":30,"operands":[1,0,0]}},
              {"label":"L000B","op":"end","mode":"keep","next":"L000C","source":{"index":11,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000C","op":"changeCash","amount":10,"to":"L0000","next":"L000D","source":{"index":12,"opcode":30,"operands":[10,0,0]}},
              {"label":"L000D","op":"end","mode":"keep","next":"L000E","source":{"index":13,"opcode":0,"operands":[0,0,0]}},
              {"label":"L000E","op":"randomJump","rate":50,"to":"L000F","next":"L000F","source":{"index":14,"opcode":6,"operands":[50,15,0]}},
              {"label":"L000F","op":"end","mode":"keep","next":"L0010","source":{"index":15,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0010","op":"setObjectFacing","eventObjectId":2,"direction":0,"frame":{{{frame}}},"next":"L0011","source":{"index":16,"opcode":22,"operands":[2,0,{{{frame}}}]}},
              {"label":"L0011","op":"end","mode":"keep","next":null,"source":{"index":17,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
}
