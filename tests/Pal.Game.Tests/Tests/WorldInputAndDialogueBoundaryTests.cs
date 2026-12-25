using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Dialogue;
using Pal.Core.Exploration;
using Pal.Core.Input;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M15-2 (#455): Formal World + SyntheticCampaignFixture coverage for Godot input
/// priority/alias/echo/focus boundaries, walk-frame toggle, collision facing without slide,
/// and bilingual dialogue load/switch + held-key handoff (migrated from legacy Exploration/Npc slices).</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldInputAndDialogueBoundaryTests
{
    [TestCase(Timeout = 20000)]
    public async Task Direction_groups_use_latest_press_priority_and_release_fallback()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());

        // Start at (160, 112). Hold Right (East: +16, +8) -> then also press Up (North: +16, -8).
        host.Press(Key.Right);
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > 160, "initial east movement");
        short xBeforeNorth = host.Main.Exploration!.Leader.X;
        short yBeforeNorth = host.Main.Exploration!.Leader.Y;

        host.Press(Key.Up);
        await host.WaitFor(() => host.Main.Exploration!.Leader.Y < yBeforeNorth, "latest-press north priority");
        AssertThat(host.Main.Exploration!.Leader.Direction).IsEqual(2); // North

        // Release Up while Right is still held -> must fall back to East (+16, +8)
        short xAfterNorth = host.Main.Exploration!.Leader.X;
        short yAfterNorth = host.Main.Exploration!.Leader.Y;
        host.Release(Key.Up);
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > xAfterNorth && host.Main.Exploration!.Leader.Y > yAfterNorth,
            "release fallback to east");
        AssertThat(host.Main.Exploration!.Leader.Direction).IsEqual(3); // East
        host.Release(Key.Right);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Arrow_and_WASD_aliases_keep_independent_held_keys()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());

        host.Press(Key.Right);
        host.Press(Key.D);
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > 160, "alias east start");

        // Release Arrow Right while D is still held -> must continue walking East
        host.Release(Key.Right);
        short xMid = host.Main.Exploration!.Leader.X;
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > xMid, "D still drives east after Right release");

        AssertThat(host.Main.LogicalInput.CurrentDirection).IsEqual(LogicalDirection.East);
        AssertThat(host.Main.Exploration!.IsWalking).IsTrue();

        var world = host.Main.Dynamic!.World;
        host.Release(Key.D);
        var leaderAtRelease = host.Main.Exploration!.Leader;
        uint frameAtRelease = world.FrameNumber;
        await host.WaitFor(() => world.FrameNumber > frameAtRelease, "first exploration tick after releasing D");
        var stopped = host.Main.Exploration!;
        AssertThat(host.Main.LogicalInput.CurrentDirection).IsNull();
        AssertThat((stopped.Leader.X, stopped.Leader.Y)).IsEqual((leaderAtRelease.X, leaderAtRelease.Y));
        AssertThat(stopped.IsWalking).IsFalse();
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Key_echo_storm_does_not_reorder_or_corrupt_movement()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());

        host.Press(Key.Right);
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > 160, "initial east before echo storm");
        short yBefore = host.Main.Exploration!.Leader.Y;
        host.Press(Key.Up);
        // Send repeated echo events for Right while Up is active (must NOT steal priority from Up)
        for (int i = 0; i < 6; i++)
            host.SendRaw(Key.Right, pressed: true, echo: true);

        await host.WaitFor(() => host.Main.Exploration!.Leader.Y < yBefore, "north stays active during Right echo storm");
        AssertThat(host.Main.Exploration!.Leader.Direction).IsEqual(2);
        host.Release(Key.Up);
        host.Release(Key.Right);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Window_focus_signals_do_not_freeze_exploration_or_clear_held_input()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());

        host.Press(Key.Right);
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > 160, "move before focus out");
        short xBeforeFocusOut = host.Main.Exploration!.Leader.X;

        host.Main.Notification((int)Node.NotificationWMWindowFocusOut);
        host.Main.Notification((int)Node.NotificationApplicationFocusOut);

        await host.WaitFor(() => host.Main.Exploration!.Leader.X > xBeforeFocusOut, "movement continues after focus out");
        host.Release(Key.Right);
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Blocked_neighbor_turns_leader_without_sliding_or_displacement()
    {
        // Leader starts at (160, 112). Event object 1 is at (144, 120) with State=1 (blocking South).
        // Also block East neighbor (176, 120) via map Blocked cell:
        // cell(x, y, h) for (176, 120): x = 176/32 = 5, y = 120/16 = 7, h = 1 (since 176%32=16, 120%16=8) -> index = (7*64 + 5)*2 + 1 = 907.
        using var fixture = SyntheticCampaignFixture.Create()
            .WithBlockedCell(mapId: 1, cellIndex: (7 * 64 + 5) * 2 + 1)
            .Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());

        AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration.Leader.Y)).IsEqual(((short)160, (short)112));

        // Hold Right against blocked map cell -> turns East (3) without displacement
        host.Press(Key.Right);
        await host.WaitFor(() => host.Main.Exploration!.Leader.Direction == 3, "turn east against blocked map cell");
        await host.AwaitUpdates(2);
        AssertThat(host.Main.Exploration!.Leader.Direction).IsEqual(3);
        AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration.Leader.Y)).IsEqual(((short)160, (short)112));
        host.Release(Key.Right);

        // Hold Down against blocking event object 1 -> turns South (0) without displacement
        host.Press(Key.Down);
        await host.WaitFor(() => host.Main.Exploration!.Leader.Direction == 0, "turn south against blocking event object");
        await host.AwaitUpdates(2);
        AssertThat(host.Main.Exploration!.Leader.Direction).IsEqual(0);
        AssertThat((host.Main.Exploration!.Leader.X, host.Main.Exploration.Leader.Y)).IsEqual(((short)160, (short)112));
        host.Release(Key.Down);
        host.AssertHealthy();
    }

    [TestCase(0, Timeout = 20000)]
    [TestCase(4, Timeout = 20000)]
    public async Task WalkFrames_baseline_selects_three_or_four_frame_stride(int walkFrames)
    {
        using var fixture = SyntheticCampaignFixture.Create()
            .WithRoles(roles => roles[0].WalkFrames = walkFrames)
            .Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());

        var observedFrames = new HashSet<int>();
        void Capture()
        {
            if (host.Main.Exploration is { IsWalking: true } && host.Main.WorldRenderPlan is { } plan)
                observedFrames.Add(plan.LeaderFrameIndex);
        }
        host.Main.UpdateCompleted += Capture;
        try
        {
            host.Press(Key.Right);
            await host.WaitFor(() => host.Main.Exploration!.Leader.X >= 224, "walk several steps for frame stride");
            host.Release(Key.Right);
        }
        finally { host.Main.UpdateCompleted -= Capture; }

        int expectedStride = walkFrames == 4 ? 4 : 3;
        // East direction index = 3 -> base frame = 3 * stride
        int expectedBase = 3 * expectedStride;
        AssertThat(observedFrames.All(f => f >= expectedBase && f < expectedBase + expectedStride)).IsTrue();
        AssertThat(observedFrames.Count).IsGreaterEqual(2);
        host.AssertHealthy();
    }

    [TestCase("zh-Hans", "合成双语测试", Timeout = 20000)]
    [TestCase("en", "Synthetic bilingual", Timeout = 20000)]
    public async Task Bilingual_dialogue_loads_selected_language_and_preserves_held_direction_on_return(
        string language, string expectedText)
    {
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObject1Trigger(1)
            .WithDialogueMessages("zh-Hans", list =>
            {
                list.Clear();
                list.Add(new PalDialogueMessageRange
                {
                    StartMessageId = 1,
                    EndMessageId = 1,
                    Entries = [new PalDialogueMessageEntry { Kind = PalDialogueMessageEntry.EntryKind.Text, Text = "合成双语测试" }],
                });
            })
            .WithDialogueMessages("en", list =>
            {
                list.Clear();
                list.Add(new PalDialogueMessageRange
                {
                    StartMessageId = 1,
                    EndMessageId = 1,
                    Entries = [new PalDialogueMessageEntry { Kind = PalDialogueMessageEntry.EntryKind.Text, Text = "Synthetic bilingual" }],
                });
            })
            .Build();

        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: language));
        AssertThat(host.Main.SelectedLanguage).IsEqual(language);
        await host.AwaitUpdates(1);

        // Trigger event object 1 (facing South at (144,120))
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance,
            "dialogue waiting for advance");
        AssertThat(host.Main.Display!.Current!.VisibleText).IsEqual(expectedText);

        // Hold Right before advancing dialogue -> after dialogue completes, held Right moves leader East
        host.Press(Key.Right);
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.Display?.Current?.Phase is null or DialogueDisplayPhase.Completed,
            "dialogue completed");
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > 160,
            "held Right moves leader after dialogue return");
        host.Release(Key.Right);
        host.AssertHealthy();
    }

    [TestCase("upper", 5, Timeout = 20000)]
    [TestCase("lower", 5, Timeout = 20000)]
    [TestCase("upper", 0, Timeout = 20000)]
    [TestCase("lower", 6, Timeout = 20000)]
    public async Task First_dialogue_display_binds_the_requested_portrait_or_reports_its_id(string box, int portrait) =>
        await AssertFirstPortrait(box, portrait, mountAliases: false);

    [TestCase(Timeout = 20000)]
    public async Task MountedPortraitAliasesCannotSupplyOrReplaceCanonicalImages()
    {
        await AssertFirstPortrait("upper", 6, mountAliases: true);
        await AssertFirstPortrait("upper", 5, mountAliases: true);
        await AssertFirstPortrait("lower", 1005, mountAliases: true);
    }

    [TestCase(Timeout = 20000)]
    public async Task MountedInvalidPortraitFailsOnlyAtFirstUse()
    {
        try { await AssertFirstPortrait("upper", 999, mountAliases: false); }
        catch (System.InvalidOperationException error) when (error.Message.Contains("Startup failed (mode=campaign")
            && error.Message.Contains("Portrait-999.res:") && error.Message.Contains("RSCC"))
        {
            AssertThat(error.Message.Contains("Portrait-999.res:")).OverrideFailureMessage("Startup preloaded RSRC portrait 999").IsFalse();
            throw;
        }
    }

    private static async Task AssertFirstPortrait(string box, int portrait, bool mountAliases)
    {
        int opcode = box == "upper" ? 0x003C : 0x003D;
        using var fixture = SyntheticCampaignFixture.Create().WithPortraits(5, 1005).WithEventObject1Trigger(1)
            .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setDialog","box":"{{{box}}}","portraitId":{{{portrait}}},"color":0,"rngWord":0,"next":"L0002","source":{"index":1,"opcode":{{{opcode}}},"operands":[{{{portrait}}},0,0]}},
              {"label":"L0002","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0003","source":{"index":2,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
        if (portrait == 999)
        {
            string dir = fixture.DialogueDirectoryUri;
            string uri = dir + "/Portrait-999.res";
            var image = ResourceLoader.Load<PalDialogueIndexedImage>(dir + "/Portrait-005.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            AssertThat(ResourceSaver.Save(image, uri)).IsEqual(Error.Ok);
            string path = System.IO.Path.Combine(fixture.DiskRoot, "invalid-portrait.pck");
            var pack = new PckPacker();
            AssertThat(pack.PckStart(path)).IsEqual(Error.Ok);
            AssertThat(pack.AddFile(uri, ProjectSettings.GlobalizePath(uri))).IsEqual(Error.Ok);
            AssertThat(pack.Flush()).IsEqual(Error.Ok);
            AssertThat(ProjectSettings.LoadResourcePack(path)).IsTrue();
            AssertThat(ResourceLoader.ListDirectory(dir).Contains("Portrait-999.res")).IsTrue();
        }
        if (mountAliases)
        {
            string dir = fixture.DialogueDirectoryUri;
            System.IO.File.Delete(ProjectSettings.GlobalizePath(dir + "/Portrait-1005.res"));
            string path = System.IO.Path.Combine(fixture.DiskRoot, "aliases.pck");
            var pack = new PckPacker();
            AssertThat(pack.PckStart(path)).IsEqual(Error.Ok);
            // Aliases are 16x16, canonical portraits are 48x48. The alias-only ID always fails
            // on the old loader, even if a canonical entry happens to enumerate last for ID 5.
            foreach (string name in new[] { "6", "0006", "5", "0005" })
                AssertThat(pack.AddFile($"{dir}/Portrait-{name}.res", ProjectSettings.GlobalizePath(dir + "/Prompt-00.res"))).IsEqual(Error.Ok);
            AssertThat(pack.AddFile(dir + "/Portrait-005.res", ProjectSettings.GlobalizePath(dir + "/Portrait-005.res"))).IsEqual(Error.Ok);
            string remap = $"[remap]\n\npath=\"{dir}/Portrait-005.res\"\n";
            AssertThat(pack.AddFileFromBuffer(dir + "/Portrait-1005.res.remap", System.Text.Encoding.UTF8.GetBytes(remap))).IsEqual(Error.Ok);
            AssertThat(pack.Flush()).IsEqual(Error.Ok);
            AssertThat(ProjectSettings.LoadResourcePack(path)).IsTrue();
            var names = ResourceLoader.ListDirectory(dir);
            foreach (string id in new[] { "6", "0006", "5", "0005", "005" })
                AssertThat(names.Contains($"Portrait-{id}.res")).IsTrue();
        }
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", $"user://portrait-{fixture.Guid}"));
        await host.AwaitUpdates(1);
        host.AssertHealthy();
        var main = host.Main;
        host.Tap(Key.Enter);
        const string boundary = "first bound dialogue or missing portrait diagnostic";
        try
        {
            await host.WaitFor(() => main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance,
                boundary, expectFailure: portrait is 6 or 999);
        }
        catch (System.InvalidOperationException ex) when (mountAliases && portrait == 6 && ex.Message == "Expected Main.Failure before: " + boundary)
        {
            AssertThat(main.Failure is not null).OverrideFailureMessage("Alias supplied portrait 6").IsTrue();
            throw;
        }
        if (portrait == 999)
        {
            AssertThat(main.Failure!).Contains(fixture.DialogueDirectoryUri + "/Portrait-999.res:");
            AssertThat(main.Failure!).Contains("RSCC");
            AssertThat(main.Failure!.Split("make assets-pack").Length).IsEqual(2);
            return;
        }
        if (portrait == 6)
        {
            AssertThat(main.Failure!).Contains("missing bound dialogue portrait 6.");
            AssertThat(main.Failure!).Contains(fixture.DialogueDirectoryUri + "/Portrait-006.res");
            AssertThat(main.Failure!.Split("make assets-pack").Length).IsEqual(2);
            return;
        }
        host.AssertHealthy();
        var display = main.Display!;
        AssertThat(display.Current!.VisibleText).IsEqual("Synthetic dialogue");
        AssertThat(display.LastPortraitPosition).IsEqual(portrait == 0 ? Vector2I.Zero :
            box == "upper" ? new Vector2I(24, 31) : new Vector2I(246, 120));
        AssertThat(display.LastTextOrigin.X).IsEqual(portrait == 0 ? 44 : box == "upper" ? 96 : 20);
        host.Tap(Key.Enter);
        await host.WaitFor(() => display.Current?.Phase is null or DialogueDisplayPhase.Completed, "dialogue returned");
        host.AssertHealthy();
    }
}
