using Pal.Core.Cutscene;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Pal.Core.Tests;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class CutsceneOpcodesAndRngDialogTests
{
    private static DialogueLanguagePackage MinimalLanguage() =>
        new("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("Cutscene line.")])]);

    private static TriggerEventCollection BuildCollection(params string[] commandJsons)
    {
        int count = commandJsons.Length + 2; // L0000 raw + commands + final end
        var commands = new List<string>
        {
            """{"label":"L0000","op":"raw","next":"L0001","source":{"index":0,"opcode":134,"operands":[0,65535,8]}}"""
        };
        commands.AddRange(commandJsons);
        int endIndex = commandJsons.Length + 1;
        commands.Add($$$"""{"label":"L{{{endIndex:X4}}}","op":"end","mode":"keep","next":null,"source":{"index":{{{endIndex}}},"opcode":0,"operands":[0,0,0]}}""");

        string sharedJson = $$$"""
        {
          "formatVersion": 1,
          "profile": "faithful",
          "fileId": "shared",
          "entries": [
            {"id":"cutsceneEntry","owner":{"type":"eventObject","id":5},"slot":"wTriggerScript","kind":"trigger","target":"L0001","sourceAddress":1}
          ],
          "commands": [
            {{{string.Join(",\n    ", commands)}}}
          ]
        }
        """;
        string indexJson = $$$"""
        {
          "formatVersion": 1,
          "profile": "faithful",
          "source": {"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{{count}}},"byteLength":{{{count * 8}}},"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},
          "files": ["shared"]
        }
        """;
        return TriggerEventCollection.Parse(indexJson, new Dictionary<string, string> { ["shared"] = sharedJson });
    }

    private static DynamicEventWorld CreateWorld()
    {
        var baseFixture = new DynamicEventSessionTests.DynamicFixture();
        return new DynamicEventSession(baseFixture.Rules(), DynamicEventSessionTests.DynamicFixture.Leader(),
            baseFixture.Load(), MinimalLanguage(), baseFixture.Load().GetEntry("scene", "npc"), 1, 0, 0).World;
    }

    [Fact]
    public void SetPlayingRng_and_PlayRng_normalize_end_zero_and_speed_zero_and_park_non_skippable()
    {
        var events = BuildCollection(
            """{"label":"L0001","op":"setPlayingRng","rngId":4,"next":"L0002","source":{"index":1,"opcode":54,"operands":[4,0,0]}}""",
            """{"label":"L0002","op":"playRng","startFrame":2,"endFrame":0,"speed":0,"next":"L0003","source":{"index":2,"opcode":55,"operands":[2,0,0]}}""");

        var world = CreateWorld();
        var session = new TriggerScriptSession(events, MinimalLanguage(), world);
        session.Start("shared", "cutsceneEntry", 5);

        Assert.Equal(4, world.CurrentPlayingRng);
        Assert.Equal(TriggerScriptPhase.WaitingForTransition, session.Phase);
        Assert.NotNull(session.PendingTransition);
        Assert.Equal("playRng", session.PendingTransition!.Kind);
        Assert.NotNull(session.PendingTransition.RngPlayback);
        Assert.Equal(4, session.PendingTransition.RngPlayback!.RngId);
        Assert.Equal(2, session.PendingTransition.RngPlayback.StartFrame);
        Assert.Equal(-1, session.PendingTransition.RngPlayback.EndFrame);
        Assert.Equal(16, session.PendingTransition.RngPlayback.SpeedFps);
        Assert.False(session.PendingTransition.RngPlayback.IsSkippable);

        session.AcknowledgeTransition(session.PendingTransition.Id);
        Assert.Equal(TriggerScriptPhase.Completed, session.Phase);
    }

    [Fact]
    public void ShowFbp_clears_64k_canvas_to_black_and_win95_dos_only_opcodes_are_named_noops()
    {
        var events = BuildCollection(
            """{"label":"L0001","op":"showFbp","fbpId":65535,"fade":0,"next":"L0002","source":{"index":1,"opcode":118,"operands":[65535,0,0]}}""",
            """{"label":"L0002","op":"showEndingAnimation","next":"L0003","source":{"index":2,"opcode":150,"operands":[0,0,0]}}""",
            """{"label":"L0003","op":"scrollFbp","fbpId":74,"speed":15,"next":"L0004","source":{"index":3,"opcode":164,"operands":[74,0,15]}}""",
            """{"label":"L0004","op":"showFbpWithEffectSprite","fbpId":76,"effectSprite":635,"fade":7,"next":"L0005","source":{"index":4,"opcode":165,"operands":[76,635,7]}}""");

        var world = CreateWorld();
        world.CutsceneCanvas.ApplyRngFrame([0x06, 42, 43, 0x00]);
        Assert.Equal(42, world.CutsceneCanvas.Pixels[0]);

        var session = new TriggerScriptSession(events, MinimalLanguage(), world);
        session.Start("shared", "cutsceneEntry", 5);

        Assert.Equal(TriggerScriptPhase.Completed, session.Phase);
        Assert.Equal(0, world.CutsceneCanvas.Pixels[0]);
        Assert.Equal(0, world.CutsceneCanvas.Pixels[1]);
        Assert.Equal(1, world.ScreenClearRevision);
        Assert.True(world.ScreenRefreshRevision >= 1);
    }

    [Fact]
    public void QuitGame_parks_WaitingForEnding_with_data_driven_PAL_EndingScreen_excluding_additional_credits()
    {
        var events = BuildCollection(
            """{"label":"L0001","op":"setPlayingRng","rngId":9,"next":"L0002","source":{"index":1,"opcode":54,"operands":[9,0,0]}}""",
            """{"label":"L0002","op":"quitGame","next":"L0003","source":{"index":2,"opcode":160,"operands":[0,0,0]}}""");

        var world = CreateWorld();
        var session = new TriggerScriptSession(events, MinimalLanguage(), world);
        session.Start("shared", "cutsceneEntry", 5);

        Assert.Equal(TriggerScriptPhase.WaitingForEnding, session.Phase);
        Assert.True(session.BlocksSceneUpdates);
        Assert.NotNull(session.PendingEnding);
        Assert.False(session.PendingEnding!.Session.IncludesAdditionalCredits);

        // Cannot acknowledge before ending session completes
        Assert.Throws<InvalidOperationException>(() => session.AcknowledgeEnding(session.PendingEnding.Id));

        // Drive ending session to completion (simulate all AVIs playing for fast test)
        while (!session.PendingEnding.Session.IsCompleted)
            session.PendingEnding.Session.AcknowledgeStep(succeeded: true);

        session.AcknowledgeEnding(session.PendingEnding.Id);
        Assert.Equal(TriggerScriptPhase.Completed, session.Phase);
        Assert.True(session.EndingCompleted);
        Assert.Null(session.PendingEnding);
    }

    [Fact]
    public void SetDialog_with_RngWord_nonzero_backs_up_RNG_frame_redraw_restores_it_and_EndDialog_exits_RNG_mode()
    {
        var events = BuildCollection(
            """{"label":"L0001","op":"setDialog","box":"upper","portraitId":5,"color":0,"rngWord":1,"next":"L0002","source":{"index":1,"opcode":60,"operands":[5,0,1]}}""",
            """{"label":"L0002","op":"showDialog","messageId":61,"descriptionLineWord":0,"next":"L0003","source":{"index":2,"opcode":65535,"operands":[61,0,0]}}""",
            """{"label":"L0003","op":"redraw","delayUnits":1,"updateGestures":0,"next":"L0004","source":{"index":3,"opcode":5,"operands":[0,1,0]}}""",
            """{"label":"L0004","op":"playRng","startFrame":1,"endFrame":2,"speed":10,"next":"L0005","source":{"index":4,"opcode":55,"operands":[1,2,10]}}""");

        var world = CreateWorld();
        // Seed RNG still frame on the 64 KB canvas before dialog starts
        world.CutsceneCanvas.ApplyRngFrame([0x07, 11, 22, 33, 44, 0x00]);
        int backupsBefore = world.ScreenBackupRevision;

        var session = new TriggerScriptSession(events, MinimalLanguage(), world);
        session.Start("shared", "cutsceneEntry", 5);

        // Parked at showDialog: PlayingRng must be true, and RNG still frame must be backed up
        Assert.Equal(TriggerScriptPhase.WaitingForDisplay, session.Phase);
        Assert.True(session.Context.PlayingRng);
        Assert.True(session.PendingDisplay!.Context.PlayingRng);
        Assert.Equal(backupsBefore + 1, world.ScreenBackupRevision);
        Assert.True(world.CutsceneCanvas.HasBackup);

        // Simulate portrait/dialog overwriting pixels on canvas during display
        world.CutsceneCanvas.ApplyRngFrame([0x06, 99, 99, 0x00]);
        Assert.Equal(99, world.CutsceneCanvas.Pixels[0]);

        // Finish dialog display -> executes 0x0005 redraw
        while (session.PendingDisplay.Display.Current.Phase != DialogueDisplayPhase.Completed)
            session.PendingDisplay.Display.Update(1000, true, true);
        session.AcknowledgeDisplay(session.PendingDisplay.Id);

        // Parked at 0x0005 redraw: MUST restore RNG backup frame instead of redrawing map
        Assert.Equal(TriggerScriptPhase.WaitingForTransition, session.Phase);
        Assert.Equal("redraw", session.PendingTransition!.Kind);
        Assert.True(session.PendingTransition.RestoreRngBackup);
        Assert.Equal(0, session.PendingTransition.Parameter);
        Assert.Equal(new byte[] { 11, 22, 33, 44 }, world.CutsceneCanvas.Pixels[..4].ToArray());

        // Acknowledge redraw -> parks at 0x0037 playRng (ready for differential overlay on restored still frame)
        session.AcknowledgeTransition(session.PendingTransition.Id);
        Assert.Equal(TriggerScriptPhase.WaitingForTransition, session.Phase);
        Assert.Equal("playRng", session.PendingTransition!.Kind);

        // Apply differential frame on restored canvas and complete script (PAL_EndDialog)
        world.CutsceneCanvas.ApplyRngFrame([0x02, 0x06, 77, 88, 0x00]);
        Assert.Equal(new byte[] { 11, 22, 77, 88 }, world.CutsceneCanvas.Pixels[..4].ToArray());

        session.AcknowledgeTransition(session.PendingTransition.Id);
        Assert.Equal(TriggerScriptPhase.Completed, session.Phase);
        // PAL_EndDialog exits RNG mode
        Assert.False(session.Context.PlayingRng);
    }

    [Theory]
    [InlineData("center", 59, 0, 1, false)]
    [InlineData("upper", 60, 0, 1, false)]
    [InlineData("lower", 61, 0, 1, false)]
    [InlineData("lower", 61, 3, 0, false)]
    [InlineData("lower", 61, 3, 1, true)]
    public void Rng_backup_and_restore_require_both_flag_and_portrait(string box, int opcode, int portrait, int rng, bool backup)
    {
        string cmdJson = box == "center"
            ? """{"label":"L0001","op":"setDialog","box":"center","color":0,"rngWord":1,"next":"L0002","source":{"index":1,"opcode":59,"operands":[0,0,1]}}"""
            : $$$"""{"label":"L0001","op":"setDialog","box":"{{{box}}}","portraitId":{{{portrait}}},"color":0,"rngWord":{{{rng}}},"next":"L0002","source":{"index":1,"opcode":{{{opcode}}},"operands":[{{{portrait}}},0,{{{rng}}}]}}""";

        var events = BuildCollection(
            cmdJson,
            """{"label":"L0002","op":"showDialog","messageId":61,"descriptionLineWord":0,"next":"L0003","source":{"index":2,"opcode":65535,"operands":[61,0,0]}}""",
            """{"label":"L0003","op":"redraw","delayUnits":2,"updateGestures":1,"next":"L0004","source":{"index":3,"opcode":5,"operands":[0,2,1]}}""");

        var world = CreateWorld();
        world.CutsceneCanvas.ApplyRngFrame([0x06, 5, 6, 0x00]);

        var session = new TriggerScriptSession(events, MinimalLanguage(), world);
        session.Start("shared", "cutsceneEntry", 5);

        Assert.Equal(TriggerScriptPhase.WaitingForDisplay, session.Phase);
        Assert.Equal(backup, session.Context.PlayingRng);
        Assert.Equal(backup, world.CutsceneCanvas.HasBackup);
        var display = session.PendingDisplay!;
        while (display.Display.Current.Phase != DialogueDisplayPhase.Completed)
            display.Display.Update(1000, true, true);
        Assert.True(session.AcknowledgeDisplay(display.Id));
        Assert.Equal(backup, session.PendingTransition!.RestoreRngBackup);
        Assert.Equal(backup ? 0 : 120, session.PendingTransition.Parameter);
        Assert.Equal(backup ? (1, 1, 0) : (0, 0, 2),
            (world.ScreenBackupRevision, world.ScreenRestoreRevision, world.Leader.StepPhase));
    }
}
