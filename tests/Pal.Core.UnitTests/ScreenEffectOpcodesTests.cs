using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Save;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class ScreenEffectOpcodesTests
{
    private static DialogueLanguagePackage MinimalLanguage() =>
        new("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("A")])]);

    private static TriggerEventCollection BuildCollection(params (int Index, int Opcode, string BodyJson)[] commands)
    {
        int count = commands.Length + 2; // L0000 sentinel + commands + final end
        var list = new List<string>
        {
            """{"label":"L0000","op":"raw","next":"L0001","source":{"index":0,"opcode":134,"operands":[0,65535,8]}}"""
        };
        for (int i = 0; i < commands.Length; i++)
        {
            var (idx, op, body) = commands[i];
            string trimmed = body.Trim();
            string inner = trimmed[1..^1];
            string nextLabel = $"L{idx + 1:D4}";
            list.Add($$$"""{"label":"L{{{idx:D4}}}",{{{inner}}},"next":"{{{nextLabel}}}","source":{"index":{{{idx}}},"opcode":{{{op}}},"operands":[0,0,0]}}""");
        }
        int endIdx = count - 1;
        list.Add($$$"""{"label":"L{{{endIdx:D4}}}","op":"end","mode":"keep","next":null,"source":{"index":{{{endIdx}}},"opcode":0,"operands":[0,0,0]}}""");

        string sharedJson = $$$"""
        {
          "formatVersion": 1,
          "profile": "faithful",
          "fileId": "shared",
          "entries": [
            {"id":"testEntry","owner":{"type":"eventObject","id":1},"slot":"wTriggerScript","kind":"trigger","target":"L0001","sourceAddress":1}
          ],
          "commands": [
            {{{string.Join(",\n    ", list)}}}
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

    private static (CampaignWorldDefinition Def, StaticSceneRules Rules, NewGameWorldBundle Bundle) MakeCampaign()
    {
        var sprite = new SceneSprite(42, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 16, 24)));
        var obj1 = new SceneObject(1, 304, 328, 2, 0, 0, 42, 3, 0, 0, sprite) { TriggerMode = 1, TriggerEntry = 1, AutoEntry = 0 };
        var rules = new StaticSceneRules(
            new SceneMap(1, new uint[16384], [new SceneFrame(0, 32, 15)]),
            [obj1]);
        var roles = Enumerable.Range(0, 6).Select(id =>
            new BattleRoleSnapshot(id, 1, 100, 100, 50, 50, new BattleExperienceSnapshot(0, 1, 0),
                new Dictionary<string, BattleExperienceSnapshot>(), new int[6], new int[32], new int[9], 0)).ToArray();
        var def = new CampaignWorldDefinition(
            [
                new CampaignSceneDefinition(1, 1, 0, 0, 0, 1),
                new CampaignSceneDefinition(2, 2, 0, 0, 1, 1)
            ],
            [obj1],
            roles,
            sprite,
            rules);
        return (def, rules, DynamicEventWorld.CreateNewGame(def));
    }

    private static (DynamicEventWorld World, TriggerScriptSession Session) StartTrigger(TriggerEventCollection events)
    {
        var (_, _, bundle) = MakeCampaign();
        var session = new TriggerScriptSession(events, MinimalLanguage(), bundle.World);
        session.StartAtAddress(1, 1);
        return (bundle.World, session);
    }

    [Fact]
    public void Shake_refresh_preserves_elapsed_time_across_wrap_late_renders_and_replacement()
    {
        var clock = new ScreenShakeClock();
        Assert.Equal(0, clock.TakeSteps(uint.MaxValue - 49, 5));
        Assert.Equal(0, clock.TakeSteps(49, 5));
        Assert.Equal(1, clock.TakeSteps(50, 5));
        Assert.Equal(0, clock.TakeSteps(50, 4));
        Assert.Equal(2, clock.TakeSteps(349, 4));
        Assert.Equal(1, clock.TakeSteps(350, 2));
        clock.Reset();
        Assert.Equal(0, clock.TakeSteps(449, 3));
        Assert.Equal(0, clock.TakeSteps(548, 3));
        Assert.Equal(3, clock.TakeSteps(1500, 3));
    }

    [Fact]
    public void ShakeScreen_0x0035_defaults_zero_level_to_4_steps_parity_and_refreshes_on_zero_times()
    {
        var events = BuildCollection(
            (1, 0x0035, """{"op":"shakeScreen","times":3,"level":0}"""));
        var (world, session) = StartTrigger(events);

        Assert.Equal(TriggerScriptPhase.Completed, session.Phase);
        Assert.Equal(3, world.ShakeTime);
        Assert.Equal(4, world.ShakeLevel);

        var s1 = world.StepScreenShake(); // time=3 (odd) -> -4, remaining=2
        Assert.True(s1.Active);
        Assert.Equal(-4, s1.OffsetY);
        Assert.Equal(2, s1.RemainingTime);

        var s2 = world.StepScreenShake(); // time=2 (even) -> +4, remaining=1
        Assert.Equal(4, s2.OffsetY);
        Assert.Equal(1, s2.RemainingTime);

        var s3 = world.StepScreenShake(); // time=1 (odd) -> -4, remaining=0
        Assert.Equal(-4, s3.OffsetY);
        Assert.Equal(0, s3.RemainingTime);

        var s4 = world.StepScreenShake(); // inactive
        Assert.False(s4.Active);
        Assert.Equal(0, s4.OffsetY);

        int revBefore = world.ScreenRefreshRevision;
        var stopEvents = BuildCollection(
            (1, 0x0035, """{"op":"shakeScreen","times":0,"level":2}"""));
        var stopSession = new TriggerScriptSession(stopEvents, MinimalLanguage(), world);
        stopSession.StartAtAddress(1, 1);
        Assert.Equal(TriggerScriptPhase.Completed, stopSession.Phase);
        Assert.Equal(0, world.ShakeTime);
        Assert.Equal(2, world.ShakeLevel);
        Assert.Equal(revBefore + 1, world.ScreenRefreshRevision);
    }

    [Fact]
    public void UseDayAndNightPalette_0x0053_0x0054_flip_flag_without_flushing_and_respect_NeedToFadeIn_gate()
    {
        var events = BuildCollection(
            (1, 0x0054, """{"op":"useNightPalette"}"""),
            (2, 0x0050, """{"op":"fadeOut","delay":1}"""),
            (3, 0x0053, """{"op":"useDayPalette"}"""),
            (4, 0x0051, """{"op":"fadeIn","delay":2}"""));
        var (world, session) = StartTrigger(events);

        // Parked on fadeOut after useNightPalette
        Assert.Equal(TriggerScriptPhase.WaitingForTransition, session.Phase);
        Assert.True(world.NightPalette);
        Assert.True(world.NeedToFadeIn);
        Assert.False(world.CanApplyPaletteImmediately);
        Assert.Null(world.PendingPaletteApply);
        Assert.Equal(ScreenTransitionKind.FadeOut, session.PendingTransition?.ScreenTransition?.Kind);

        Assert.True(session.AcknowledgeTransition(session.PendingTransition!.Id));
        // Now executed useDayPalette and parked on fadeIn
        Assert.False(world.NightPalette);
        Assert.False(world.NeedToFadeIn);
        Assert.True(world.CanApplyPaletteImmediately);
        Assert.Equal(ScreenTransitionKind.FadeIn, session.PendingTransition?.ScreenTransition?.Kind);
        Assert.Equal(2, session.PendingTransition?.ScreenTransition?.Parameter);
        Assert.False(session.PendingTransition?.ScreenTransition?.TargetNightPalette);

        Assert.True(session.AcknowledgeTransition(session.PendingTransition!.Id));
        Assert.Equal(TriggerScriptPhase.Completed, session.Phase);
    }

    [Fact]
    public void WaveScreen_0x0071_updates_wave_and_progression_steps_resets_at_bounds_and_clears_on_scene_change()
    {
        var (_, rules, bundle) = MakeCampaign();
        var world = bundle.World;
        var events = BuildCollection(
            (1, 0x0071, """{"op":"waveScreen","level":10,"progression":-4}"""));
        var session = new TriggerScriptSession(events, MinimalLanguage(), world);
        session.StartAtAddress(1, 1);

        Assert.Equal(TriggerScriptPhase.Completed, session.Phase);
        Assert.Equal(10, world.ScreenWave);
        Assert.Equal(-4, world.ScreenWaveProgression);

        var f1 = world.StepScreenWave(); // 10 - 4 = 6, phase 0 -> 1
        Assert.True(f1.Active);
        Assert.Equal(6, f1.Level);
        Assert.Equal(0, f1.Phase);

        var f2 = world.StepScreenWave(); // 6 - 4 = 2, phase 1 -> 2
        Assert.True(f2.Active);
        Assert.Equal(2, f2.Level);
        Assert.Equal(1, f2.Phase);

        var f3 = world.StepScreenWave(); // 2 - 4 = 0xFFFE (>= 256) -> resets to 0
        Assert.False(f3.Active);
        Assert.Equal(0, world.ScreenWave);
        Assert.Equal(0, world.ScreenWaveProgression);

        // Re-arm wave and verify CommitSceneChange clears wave & progression & phase
        world.SetScreenWave(20, 2);
        _ = world.StepScreenWave();
        Assert.True(world.ScreenWave > 0);
        var changeEvents = BuildCollection((1, 0x0059, """{"op":"changeScene","sceneId":2}"""));
        var changeSession = new TriggerScriptSession(changeEvents, MinimalLanguage(), world);
        changeSession.StartAtAddress(1, 1);
        Assert.True(world.CommitSceneChange(rules));
        Assert.Equal(0, world.ScreenWave);
        Assert.Equal(0, world.ScreenWaveProgression);
        Assert.Equal(0, world.ScreenWavePhase);
    }

    [Fact]
    public void ToggleDayNightPalette_0x0080_flips_NightPalette_and_parks_32_step_transition()
    {
        var events = BuildCollection(
            (1, 0x0080, """{"op":"toggleDayNightPalette","paletteOnly":0}"""),
            (2, 0x0080, """{"op":"toggleDayNightPalette","paletteOnly":1}"""));
        var (world, session) = StartTrigger(events);

        Assert.Equal(TriggerScriptPhase.WaitingForTransition, session.Phase);
        Assert.True(world.NightPalette);
        var spec1 = session.PendingTransition?.ScreenTransition;
        Assert.NotNull(spec1);
        Assert.Equal(ScreenTransitionKind.ToggleDayNightPalette, spec1!.Kind);
        Assert.Equal(32, spec1.StepCount);
        Assert.Equal(100, spec1.StepIntervalMs);
        Assert.True(spec1.RequiresSceneUpdatePerStep);
        Assert.True(spec1.TargetNightPalette);

        Assert.True(session.AcknowledgeTransition(session.PendingTransition!.Id));
        Assert.False(world.NightPalette);
        var spec2 = session.PendingTransition?.ScreenTransition;
        Assert.NotNull(spec2);
        Assert.Equal(25, spec2!.StepIntervalMs);
        Assert.False(spec2.RequiresSceneUpdatePerStep);
        Assert.False(spec2.TargetNightPalette);

        Assert.True(session.AcknowledgeTransition(session.PendingTransition!.Id));
        Assert.Equal(TriggerScriptPhase.Completed, session.Phase);
    }

    [Fact]
    public void SetPalette_0x008B_applies_day_half_only_when_not_NeedToFadeIn()
    {
        // When !NeedToFadeIn (even if NightPalette is true), 0x008B emits immediate day-half apply.
        var events = BuildCollection(
            (1, 0x0054, """{"op":"useNightPalette"}"""),
            (2, 0x008B, """{"op":"setPalette","paletteId":5}"""),
            (3, 0x0050, """{"op":"fadeOut","delay":1}"""),
            (4, 0x008B, """{"op":"setPalette","paletteId":7}"""));
        var (world, session) = StartTrigger(events);

        Assert.Equal(TriggerScriptPhase.WaitingForTransition, session.Phase);
        Assert.Equal(5, world.PaletteId);
        Assert.NotNull(world.PendingPaletteApply);
        Assert.Equal(5, world.PendingPaletteApply!.PaletteId);
        Assert.False(world.PendingPaletteApply.NightPalette); // always day half per script.c:2580

        Assert.True(world.AcknowledgePaletteApply(world.PendingPaletteApply.Revision));
        Assert.Null(world.PendingPaletteApply);

        // Acknowledge fadeOut -> NeedToFadeIn is true -> 0x008B(7) updates PaletteId without immediate apply
        Assert.True(session.AcknowledgeTransition(session.PendingTransition!.Id));
        Assert.Equal(TriggerScriptPhase.Completed, session.Phase);
        Assert.Equal(7, world.PaletteId);
        Assert.True(world.NeedToFadeIn);
        Assert.Null(world.PendingPaletteApply);
    }

    [Fact]
    public void ColorFade_0x008C_clears_NeedToFadeIn_and_parks_64_step_color_fade_spec()
    {
        var events = BuildCollection(
            (1, 0x0050, """{"op":"fadeOut","delay":1}"""),
            (2, 0x008B, """{"op":"setPalette","paletteId":3}"""),
            (3, 0x008C, """{"op":"colorFade","color":26,"delay":4,"fromColor":65535}"""));
        var (world, session) = StartTrigger(events);

        Assert.True(session.AcknowledgeTransition(session.PendingTransition!.Id));
        Assert.Equal(TriggerScriptPhase.WaitingForTransition, session.Phase);
        Assert.False(world.NeedToFadeIn);
        var spec = session.PendingTransition?.ScreenTransition;
        Assert.NotNull(spec);
        Assert.Equal(ScreenTransitionKind.ColorFade, spec!.Kind);
        Assert.Equal(64, spec.StepCount);
        Assert.Equal(40, spec.StepIntervalMs);
        Assert.Equal((byte)26, spec.ColorIndex);
        Assert.True(spec.FromColor);
        Assert.Equal(3, spec.PaletteId);
    }

    [Fact]
    public void BackupScreen_0x00A6_and_RestoreScreen_0x008E_queue_ordered_screen_buffer_operations()
    {
        var events = BuildCollection(
            (1, 0x00A6, """{"op":"backupScreen"}"""),
            (2, 0x008E, """{"op":"restoreScreen"}"""));
        var (world, session) = StartTrigger(events);

        Assert.Equal(TriggerScriptPhase.Completed, session.Phase);
        Assert.True(world.HasScreenBackup);
        Assert.Equal(1, world.ScreenBackupRevision);
        Assert.Equal(1, world.ScreenRestoreRevision);
        Assert.Equal(1, session.ScreenRestoreCount);

        var ops = world.DrainScreenBufferOperations();
        Assert.Equal(2, ops.Count);
        Assert.Equal(ScreenBufferOperationKind.Backup, ops[0].Kind);
        Assert.Equal(ScreenBufferOperationKind.Restore, ops[1].Kind);
        Assert.Empty(world.DrainScreenBufferOperations());

        // Capability ledger truth: 0x008E is now Full
        Assert.Equal(OpcodeSupportLevel.Full, TriggerScriptSession.SupportedOpcodes[0x008E].Level);
    }

    [Fact]
    public void FadeToRed_0x004F_blocks_reload_until_the_red_transition_is_acknowledged()
    {
        var events = BuildCollection(
            (1, 0x008B, """{"op":"setPalette","paletteId":4}"""),
            (2, 0x004F, """{"op":"fadeToRed"}"""),
            (3, 0x004E, """{"op":"requestReload"}"""));
        var (world, session) = StartTrigger(events);

        Assert.Equal(TriggerScriptPhase.WaitingForTransition, session.Phase);
        Assert.Null(session.PendingLostReload);
        var transition = Assert.IsType<TriggerTransitionRequest>(session.PendingTransition);
        Assert.Same(world.LastFadeToRedSpec, transition.ScreenTransition);
        Assert.True(session.FadedToRed);
        Assert.NotNull(world.LastFadeToRedSpec);
        Assert.Equal(ScreenTransitionKind.FadeToRed, world.LastFadeToRedSpec!.Kind);
        Assert.Equal(4, world.LastFadeToRedSpec.PaletteId);
        Assert.Equal(32, world.LastFadeToRedSpec.StepCount);
        Assert.Equal(75, world.LastFadeToRedSpec.StepIntervalMs);
        Assert.False(session.AcknowledgeTransition(Guid.Empty));
        Assert.Null(session.PendingLostReload);
        Assert.True(session.AcknowledgeTransition(transition.Id));
        Assert.Equal(TriggerScriptPhase.WaitingForLostReload, session.Phase);
        Assert.NotNull(session.PendingLostReload);
    }

    [Fact]
    public void Save_and_restore_persists_NightPalette_and_ScreenWave_but_not_PaletteId_Shake_or_Progression()
    {
        var (def, rules, bundle) = MakeCampaign();
        var world = bundle.World;
        world.EnteringScene = false;

        var events = BuildCollection(
            (1, 0x0054, """{"op":"useNightPalette"}"""),
            (2, 0x0071, """{"op":"waveScreen","level":24,"progression":3}"""),
            (3, 0x008B, """{"op":"setPalette","paletteId":9}"""),
            (4, 0x0035, """{"op":"shakeScreen","times":5,"level":6}"""),
            (5, 0x00A6, """{"op":"backupScreen"}"""));
        var session = new TriggerScriptSession(events, MinimalLanguage(), world);
        session.StartAtAddress(1, 1);
        Assert.Equal(TriggerScriptPhase.Completed, session.Phase);

        Assert.True(world.NightPalette);
        Assert.Equal(24, world.ScreenWave);
        Assert.Equal(3, world.ScreenWaveProgression);
        Assert.Equal(9, world.PaletteId);
        Assert.Equal(5, world.ShakeTime);
        Assert.True(world.HasScreenBackup);

        var gate = new ExplorationSaveGate(bundle.RoleLiveState, bundle.InventoryLiveState, bundle.CashLiveState, world);
        gate.NotifyProductionUpdateCommitted();
        var request = gate.CreateRequest();
        var menu = new Pal.Core.Menu.ExplorationMenuSession(
            [new Pal.Core.Menu.ExplorationMenuEntry(Pal.Core.Menu.ExplorationMenuPage.System, Pal.Core.Menu.ExplorationMenuSession.SystemEntryWord)],
            [new Pal.Core.Menu.ExplorationMenuMember(0, 60100, false, 1, 1, 1, 1, 1)],
            bundle.RoleLiveState,
            BattleEquipmentState.CreateEmpty(),
            new Dictionary<int, ClassicBattleGrowthData> { [0] = new(Enumerable.Repeat(100, 100).ToArray(), []) },
            new Dictionary<int, string>
            {
                [Pal.Core.Menu.ExplorationMenuSession.SystemEntryWord] = "系统",
                [Pal.Core.Menu.ExplorationMenuSession.SaveItemWord] = "存档",
                [Pal.Core.Menu.ExplorationMenuSession.LoadItemWord] = "读取",
                [60100] = "李逍遥"
            });
        menu.Open();
        menu.Press(Pal.Core.Menu.ExplorationMenuKey.Confirm); // System
        menu.Press(Pal.Core.Menu.ExplorationMenuKey.Confirm); // Save
        var activity = new ExplorationSaveActivity(Battle: null, Trigger: null, Dialogue: null, Menu: menu);
        var saveOutcome = gate.TryCapture(request, activity, saveSlot: 1, savedTimes: 1, contentIdentity: "m9-1-test");
        Assert.Equal(ExplorationSaveRejection.None, saveOutcome.Rejection);
        Assert.NotNull(saveOutcome.Save);

        var roleCandidate = PlayerSaveRestorePlan.Build(saveOutcome.Save!,
            new PlayerSaveRestoreContent(
                new Dictionary<int, BattleEquipmentObject>(),
                new HashSet<int>(),
                new HashSet<int>(),
                new Dictionary<int, int>()));
        var worldCandidate = PlayerSaveWorldRestorePlan.BuildCampaignWorld(saveOutcome.Save!,
            new PlayerSaveCampaignRestoreContent(def, rules, world.Leader, new HashSet<int> { 1, 2 }, new HashSet<int>()),
            roleCandidate);

        var restored = worldCandidate.World;
        Assert.True(restored.NightPalette);
        Assert.Equal(24, restored.ScreenWave);
        Assert.Equal(0, restored.ScreenWaveProgression);
        Assert.Equal(0, restored.PaletteId);
        Assert.Equal(0, restored.ShakeTime);
        Assert.False(restored.HasScreenBackup);
    }
}
