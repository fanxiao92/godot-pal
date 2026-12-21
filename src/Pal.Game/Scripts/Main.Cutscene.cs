using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.Cutscene;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Core.State;
using Pal.Game.Cutscene;
using Pal.Game.Logging;
using Pal.Game.Map;
using Pal.Game.Profiles;
using Pal.Game.Rendering;

namespace Pal.Game;

/// <summary>M9-9 (#314) cutscene player, WIN95 intro/Title Main Menu, RNG/dialog coordination,
/// and 0x00A0 ending host wiring for canonical world mode.</summary>
public partial class Main
{
    private NativeCutsceneManifest? worldCutsceneManifest;
    private PalCutscenePlayer? worldCutscenePlayer;
    private PalTitleMenuController? worldTitleMenu;
    private PalTitleMenuOverlay? worldTitleMenuOverlay;
    private bool worldTitleMenuEnabled;
    private MenuFrameInputLatch pendingTitleInput;
    private uint worldTitleLastTickMs;

    private Guid worldRngTransitionId;
    private uint worldRngLastTickMs;
    private bool pendingWorldRngSkip;
    private int worldLastClearScreenCount;

    private bool IsWorldRngPlaying =>
        worldRngTransitionId != Guid.Empty && worldCutscenePlayer is { IsRngPlaying: true };

    private TriggerEndingRequest? worldEndingRequest;
    private uint worldEndingLastTickMs;
    private bool pendingWorldEndingAnyKey;

    /// <summary>Active Route C cutscene player in canonical world mode.</summary>
    public PalCutscenePlayer? WorldCutscenePlayer => worldCutscenePlayer;
    /// <summary>Loaded native PalCutsceneManifest in canonical world mode, if configured.</summary>
    public NativeCutsceneManifest? WorldCutsceneManifest => worldCutsceneManifest;
    /// <summary>Active WIN95 Title Main Menu controller when launched with --title-menu.</summary>
    public PalTitleMenuController? WorldTitleMenu => worldTitleMenu;
    /// <summary>Visible Godot UI overlay for the WIN95 Title Main Menu and 5-slot Load Save list.</summary>
    public PalTitleMenuOverlay? WorldTitleMenuOverlay => worldTitleMenuOverlay;
    /// <summary>Read-only snapshot of the Title Main Menu, or null if not configured with --title-menu.</summary>
    public TitleMenuSnapshot? TitleMenuSnapshot => worldTitleMenu?.GetSnapshot();
    /// <summary>True while a 0x00A0 ending sequence is executing.</summary>
    public bool WorldEndingActive => worldEndingRequest is not null;
    /// <summary>True once a 0x00A0 ending sequence has completed.</summary>
    public bool WorldEndingCompleted { get; private set; }
    /// <summary>How many 0x00A0 ending sequences have completed in this host.</summary>
    public int WorldEndingCompletedCount { get; private set; }
    /// <summary>True when a 0x00A0 ending completed in direct world automation mode and the host stopped without calling GetTree().Quit().</summary>
    public bool WorldEndingStopped { get; private set; }
    /// <summary>Raised when a 0x00A0 ending sequence completes (both in title-menu mode and automation mode).</summary>
    public event Action? EndingCompleted;

    private static void ValidateRequiredCanonicalAssets(GameSceneConfiguration selected)
    {
        string dialogueDir = selected.WorldDialogueDirectory.TrimEnd('/');
        string[] requiredFiles =
        [
            selected.WorldManifest,
            $"{dialogueDir}/Font.tres",
            $"{dialogueDir}/Language.{selected.Language}.tres",
            selected.AudioManifest,
            selected.CutsceneManifest,
            selected.CampaignData,
        ];
        var missing = new List<string>();
        foreach (string uri in requiredFiles)
        {
            if (!ResourceLoader.Exists(uri))
                missing.Add(uri);
        }

        string uiSpriteRes = $"{selected.BattleUiSprites.TrimEnd('/')}/Sprites/9.res";
        string uiSpriteTres = $"{selected.BattleUiSprites.TrimEnd('/')}/Sprites/9.tres";
        if (!ResourceLoader.Exists(uiSpriteRes) && !ResourceLoader.Exists(uiSpriteTres))
            missing.Add(uiSpriteRes);

        string effectSpriteRes = $"{selected.BattleEffectSprites.TrimEnd('/')}/Sprites/10.res";
        string effectSpriteTres = $"{selected.BattleEffectSprites.TrimEnd('/')}/Sprites/10.tres";
        if (!ResourceLoader.Exists(effectSpriteRes) && !ResourceLoader.Exists(effectSpriteTres))
            missing.Add(effectSpriteRes);

        string[] requiredSpriteDirs =
        [
            $"{selected.BattleFireSprites.TrimEnd('/')}/Sprites",
            $"{selected.BattleFighterSprites.TrimEnd('/')}/Sprites",
            $"{selected.BattleEnemySprites.TrimEnd('/')}/Sprites",
            $"{selected.ItemBitmaps.TrimEnd('/')}/Sprites",
        ];
        foreach (string dirUri in requiredSpriteDirs)
        {
            if (!HasSpriteResourcesInDirectory(dirUri))
                missing.Add($"{dirUri}/*.res");
        }

        if (missing.Count > 0)
        {
            throw new InvalidDataException(
                $"Canonical campaign launch requires all 11 native asset domains under '{selected.AssetRootUri}', " +
                $"but missing: {string.Join(", ", missing)}. " +
                "Run `make assets-pack` (with PAL_RAW_DATA_DIR set) to generate them.");
        }
    }

    private static bool HasSpriteResourcesInDirectory(string dirUri)
    {
        if (HasSpriteResourcesInOpenedDir(DirAccess.Open(dirUri)))
            return true;
        string globalPath = ProjectSettings.GlobalizePath(dirUri);
        return !string.IsNullOrWhiteSpace(globalPath)
            && !string.Equals(globalPath, dirUri, StringComparison.Ordinal)
            && HasSpriteResourcesInOpenedDir(DirAccess.Open(globalPath));
    }

    private static bool HasSpriteResourcesInOpenedDir(DirAccess? dir)
    {
        if (dir is null)
            return false;
        dir.ListDirBegin();
        try
        {
            while (true)
            {
                string fileName = dir.GetNext();
                if (string.IsNullOrEmpty(fileName))
                    return false;
                if (dir.CurrentIsDir())
                    continue;
                if (fileName.EndsWith(".res", StringComparison.OrdinalIgnoreCase)
                    || fileName.EndsWith(".tres", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        finally
        {
            dir.ListDirEnd();
        }
    }

    private void InitializeWorldCutsceneAndTitle(
        GameSceneConfiguration selected,
        PalOffscreenCompositor compositor,
        DynamicEventWorld world,
        PlayerSaveStorage saveStorage)
    {
        worldCutsceneManifest = NativeCutsceneManifest.Load(selected.CutsceneManifest);
        worldCutscenePlayer = new PalCutscenePlayer(compositor, worldCutsceneManifest, selected.VideoDirectory);
        worldTitleMenuEnabled = selected.TitleMenu;
        worldLastClearScreenCount = world.ScreenClearRevision;
        worldRngTransitionId = Guid.Empty;
        pendingWorldRngSkip = false;
        worldEndingRequest = null;
        pendingWorldEndingAnyKey = false;
        WorldEndingCompleted = false;
        WorldEndingCompletedCount = 0;
        WorldEndingStopped = false;
        pendingTitleInput.Clear();

        if (selected.TitleMenu)
        {
            worldTitleMenu = CreateWorldTitleMenuController(worldCutscenePlayer, compositor, world.Audio, saveStorage);
            worldTitleMenuOverlay = new PalTitleMenuOverlay(worldUiLutContext!);
            worldTitleMenuOverlay.BindResources(dynamicFont, worldUiSpriteSheet);
            AddChild(worldTitleMenuOverlay);
            worldTitleMenu.StartIntroSequence(worldRandom!.CurrentState);
            SyncWorldTitleMenuOverlay();
            worldTitleLastTickMs = unchecked((uint)Time.GetTicksMsec());
            MainLog.TitleMenuStarted(logger, worldTitleMenu.Phase.ToString(), selected.CutsceneManifest ?? "none");
        }
        else
        {
            worldTitleMenu = null;
            worldTitleMenuOverlay = null;
        }
    }

    private PalTitleMenuController CreateWorldTitleMenuController(
        PalCutscenePlayer player,
        PalOffscreenCompositor compositor,
        AudioStateMachine audio,
        PlayerSaveStorage? saveStorage) => new(
        player,
        compositor,
        audio,
        slot =>
        {
            try { return saveStorage?.ReadSlot(slot) is not null; }
            catch (InvalidDataException) { return false; }
        },
        paletteLoader: LoadTitlePalette,
        getSlotSavedTimes: ReadSlotSavedTimes);

    private PaletteRgb[]? LoadTitlePalette(int paletteId, bool night)
    {
        if (paletteId == PalTitleMenuController.TitleSplashPaletteId && !worldManifest!.Manifest.PaletteUris.ContainsKey(paletteId))
        {
            MainLog.TitleSplashPaletteMissing(logger, paletteId);
            return null;
        }
        return LoadWorldPaletteRgbOrDefault(paletteId, night);
    }

    private void SyncWorldTitleMenuOverlay()
    {
        if (worldTitleMenuOverlay is null || !GodotObject.IsInstanceValid(worldTitleMenuOverlay))
            return;

        if (worldTitleMenu is null || worldCompositor is null)
        {
            worldTitleMenuOverlay.Visible = false;
            return;
        }

        worldTitleMenuOverlay.UpdateFromSnapshot(
            worldTitleMenu.GetSnapshot(),
            worldCompositor.Palette.CopyActivePalette(),
            unchecked((uint)Time.GetTicksMsec()));
    }

    private bool HandleWorldCutsceneOrTitleInput(InputEventKey key)
    {
        if (WorldEndingStopped)
        {
            if (key.Pressed) GetViewport().SetInputAsHandled();
            return true;
        }

        if (worldEndingRequest is not null)
        {
            if (key.Pressed)
            {
                if (!key.Echo) pendingWorldEndingAnyKey = true;
                GetViewport().SetInputAsHandled();
            }
            return true;
        }

        if (worldTitleMenu is { Phase: not TitleMenuPhase.Playing })
        {
            if (key.Pressed && !key.Echo)
            {
                if (key.Keycode is Key.Up or Key.W or Key.Left or Key.A)
                    pendingTitleInput.Record(ExplorationMenuKey.Up);
                else if (key.Keycode is Key.Down or Key.S or Key.Right or Key.D)
                    pendingTitleInput.Record(ExplorationMenuKey.Down);
                else if (IsConfirmKey(key))
                    pendingTitleInput.Record(ExplorationMenuKey.Confirm);
                else if (IsCancelKey(key))
                    pendingTitleInput.Record(ExplorationMenuKey.Cancel);
            }
            if (key.Pressed) GetViewport().SetInputAsHandled();
            return true;
        }

        if (IsWorldRngPlaying)
        {
            if (key.Pressed && !key.Echo && (IsConfirmKey(key) || IsCancelKey(key)))
                pendingWorldRngSkip = true;
            if (key.Pressed) GetViewport().SetInputAsHandled();
            return true;
        }

        return false;
    }

    private bool ProcessWorldTitleMenuIfActive()
    {
        if (worldTitleMenu is not { Phase: not TitleMenuPhase.Playing } title)
            return false;

        uint now = unchecked((uint)Time.GetTicksMsec());
        int deltaMs = Math.Max(0, unchecked((int)(now - worldTitleLastTickMs)));
        worldTitleLastTickMs = now;

        if (pendingTitleInput.ConsumeNext() is { } key)
        {
            switch (key)
            {
                case ExplorationMenuKey.Up: title.PressUp(); break;
                case ExplorationMenuKey.Down: title.PressDown(); break;
                case ExplorationMenuKey.Confirm: title.PressConfirm(); break;
                case ExplorationMenuKey.Cancel: title.PressCancel(); break;
            }
        }

        title.Advance(deltaMs);
        SyncWorldTitleMenuOverlay();

        if (title.NewGameRequested)
        {
            StartFreshNewGameFromTitleMenu();
            return true;
        }

        if (title.LoadSlotRequested is int slot)
        {
            TryLoadSlotFromTitleMenu(slot);
            SyncWorldTitleMenuOverlay();
            return true;
        }

        return true;
    }

    private void StartFreshNewGameFromTitleMenu()
    {
        if (worldManifest is null || worldTitleMenu is null) return;
        RebuildWorldToNewGameBaseline();
        worldTitleMenu.EnterPlaying();
        SyncWorldTitleMenuOverlay();
        RenderWorldScene(clearRestoreOverlay: true);
        MainLog.TitleNewGameStarted(logger, dynamicSession!.World.SceneId, worldActiveScene!.MapId);
    }

    private void TryLoadSlotFromTitleMenu(int slot)
    {
        if (worldManifest is null || worldTitleMenu is null || storySaveStorage is null) return;

        byte[]? bytes;
        try { bytes = storySaveStorage.ReadSlot(slot); }
        catch (InvalidDataException error)
        {
            worldTitleMenu.ReportLoadError(error.Message);
            MainLog.TitleLoadFailed(logger, slot, error.Message);
            return;
        }
        if (bytes is null)
        {
            worldTitleMenu.ReportLoadError("slot-missing");
            MainLog.TitleLoadFailed(logger, slot, "slot-missing");
            return;
        }

        PlayerSaveV2 save;
        try { save = PlayerSaveJson.Decode(bytes, worldManifest.SaveContentIdentity); }
        catch (InvalidDataException error)
        {
            worldTitleMenu.ReportLoadError(error.Message);
            MainLog.TitleLoadFailed(logger, slot, error.Message);
            return;
        }

        try
        {
            CommitWorldLoadedSession(slot, save);
        }
        catch (InvalidDataException error)
        {
            worldTitleMenu.ReportLoadError(error.Message);
            MainLog.TitleLoadFailed(logger, slot, error.Message);
            return;
        }

        worldTitleMenu.EnterPlaying();
        MainLog.TitleLoadStarted(logger, slot, dynamicSession!.World.SceneId, worldActiveScene!.MapId);
    }

    private void RebuildWorldToNewGameBaseline()
    {
        var manifest = worldManifest!;
        var baseline = manifest.Manifest.NewGameBaseline;
        var newGame = DynamicEventWorld.CreateNewGame(manifest.Campaign, ActiveLoggerFactory);
        var world = newGame.World;
        var roles = newGame.RoleLiveState;
        var cash = newGame.CashLiveState;
        var inventory = newGame.InventoryLiveState;
        var restoreContent = manifest.BuildSaveRestoreContent(worldCampaign?.BattleContent);
        var equipment = BattleEquipmentState.Initialize(
            roles.Roles.Keys.Order().Select(id => roles.Roles[id].Equipment).ToArray(),
            restoreContent.EquipmentObjects);
        var zeroPoisons = Enumerable.Repeat(new PoisonSlot(0, 0), PlayerSaveContract.PoisonCapacity).ToArray();
        var poisons = new PartyPoisonState(
            world.PartyRoles,
            world.PartyRoles.Select(_ => (IReadOnlyList<PoisonSlot>)zeroPoisons).ToArray(),
            restoreContent.PoisonLevels);

        var paletteRgb = manifest.LoadPaletteRgb(baseline.PaletteId, baseline.NightPalette);
        bool routeC = worldCompositor is not null;
        var candidateScope = ActiveSceneScope.Load(manifest, world.SceneId, overrideMapId: null);
        candidateScope.MapScene.Visible = false;
        DynamicEventSession newSession;
        ExplorationMenuSession newMenu;
        StaticScenePlan initialPlan;
        try
        {
            world.AttachActiveSceneSprites(candidateScope.SceneSprites);
            var language = worldDialogueLanguage ?? new DialogueLanguagePackage(SelectedLanguage ?? "zh-Hans", []);
            TriggerScriptSession.UpdateAllEquipments(
                manifest.Events, language, manifest.ObjectTable, roles, equipment, inventory, poisons, world, worldRandom);
            newSession = CreateWorldDynamicSession(
                world, candidateScope.Rules, manifest, language, worldRandom, cash, inventory, equipment, poisons);
            initialPlan = BuildWorldRenderPlan(manifest, candidateScope, newSession);
            ValidateIndexedPlanTextures(candidateScope, initialPlan);
            newMenu = BuildWorldMenu(world.PartyRoles, roles, equipment, poisons, inventory);
        }
        catch
        {
            candidateScope.Dispose();
            throw;
        }

        SwapActiveSceneScope(candidateScope);
        Display?.Clear();
        dynamicBoundDisplay = Guid.Empty;
        roleLiveState = roles;
        worldEquipment = equipment;
        worldPoisons = poisons;
        worldInventory = inventory;
        worldCash = cash;
        if (worldCompositor is not null)
        {
            worldCompositor.SetRedFadeRemap(false);
            worldCompositor.Palette.SetPalette(paletteRgb);
            worldCompositor.SetWave(0, 0);
            worldCompositor.SetShakeOffsetY(0);
            worldCompositor.SetFadeStep(-1);
            worldCompositor.SubmitScenePlan(initialPlan, candidateScope.IndexedTextureFor);
            SyncWorldPaletteColorsFromLut();
        }
        worldAppliedPaletteId = baseline.PaletteId;
        worldAppliedNightPalette = world.NightPalette;
        worldAppliedPartyCompositionVersion = world.PartyCompositionVersion;
        worldTransitionDeadline = 0;
        worldAutoTransitionDeadline = 0;
        worldTriggerTransition = null;
        worldAutoTransition = null;
        worldSceneFadeIn = null;
        worldFadeToRedSession = null;
        worldFadeToRedLastTickMs = 0;
        worldAppliedFadeToRedSpec = null;
        worldWaveActive = false;
        worldWaveLastTickMs = 0;
        worldRngTransitionId = Guid.Empty;
        pendingWorldRngSkip = false;
        worldLastClearScreenCount = world.ScreenClearRevision;
        worldCutscenePlayer?.Reset();
        worldSaveGate = new ExplorationSaveGate(roles, inventory, cash, world, ActiveLoggerFactory);
        worldSaveCount = 0;
        CurrentRecoverySlot = null;
        WorldSceneSwitches = 0;
        WorldMapReloads = 0;
        BindWorldSession(newSession);
        audioHost?.Bind(world.Audio, audioHost.Manifest);
        menu = newMenu;
        lastAppliedMenuSettingsRevision = 0;
        FreeWorldMenuView();
        ClearWorldMenuScript();
        WorldRenderPlan = initialPlan;
        WorldLoadFailureTerminal = false;
        WorldLoadFailure = null;
        pendingDismissWorldLoadFailure = false;
        worldDrawn = false;
        worldConfirmRequestId = Guid.Empty;
        WorldConfirmSelectionIsYes = false;
        pendingWorldConfirmDecision = null;
        pendingWorldAnyKey = false;
        pendingTitleInput.Clear();
        pendingWorldEndingAnyKey = false;
        pendingMenuInput.Clear();
        WorldBattlesCompleted = 0;
        LastWorldBattleOutcome = null;
        WorldLostReloadDiagnostics = 0;
        WorldLostReloadCompletions = 0;
        WorldLostReloadFailure = null;
        ResetWorldCampaignSessionState();
    }

    private bool StepWorldRngTransition(
        TriggerTransitionRequest transition,
        RngPlaybackSpec rngSpec,
        Func<Guid, bool> acknowledge,
        Action? onAcknowledged)
    {
        if (worldCutscenePlayer is null || dynamicSession is null)
            return false;

        uint now = unchecked((uint)Time.GetTicksMsec());
        var world = dynamicSession.World;

        if (worldRngTransitionId != transition.Id)
        {
            worldRngTransitionId = transition.Id;
            worldRngLastTickMs = now;
            pendingWorldRngSkip = false;
            ClearHeldExplorationDirections();
            bool running = worldCutscenePlayer.StartRngPlayback(rngSpec, world.CutsceneCanvas, world.NeedToFadeIn,
                world.NeedToFadeIn ? LoadWorldPaletteRgbOrDefault(world.PaletteId, world.NightPalette) : null);
            if (worldCutscenePlayer.IsRngFadingIn && world.ConsumeNeedToFadeIn())
            {
                SyncWorldPaletteColorsFromLut();
                worldAppliedPaletteId = world.PaletteId;
                worldAppliedNightPalette = world.NightPalette;
            }
            if (!running)
            {
                worldRngTransitionId = Guid.Empty;
                _ = acknowledge(transition.Id);
                onAcknowledged?.Invoke();
            }
            return true;
        }

        if (pendingWorldRngSkip)
        {
            pendingWorldRngSkip = false;
            worldCutscenePlayer.StopRngPlayback();
            SyncWorldPaletteColorsFromLut();
            worldRngTransitionId = Guid.Empty;
            _ = acknowledge(transition.Id);
            onAcknowledged?.Invoke();
            return true;
        }

        int deltaMs = Math.Max(0, unchecked((int)(now - worldRngLastTickMs)));
        worldRngLastTickMs = now;
        bool fading = worldCutscenePlayer.IsRngFadingIn;
        var step = worldCutscenePlayer.AdvanceRngPlayback(deltaMs);
        if (fading) SyncWorldPaletteColorsFromLut();
        if (step.Completed)
        {
            worldRngTransitionId = Guid.Empty;
            _ = acknowledge(transition.Id);
            onAcknowledged?.Invoke();
        }
        return true;
    }

    private void SyncWorldCutsceneClearAndOverlay(DynamicEventWorld world)
    {
        if (worldCutscenePlayer is null) return;

        // 0x0076 showFbp (WIN95 clear screen)
        if (world.ScreenClearRevision != worldLastClearScreenCount)
        {
            worldLastClearScreenCount = world.ScreenClearRevision;
            worldCutscenePlayer.PresentCanvas(world.CutsceneCanvas);
        }

        // When trigger finishes cleanly (not in ending, not in title menu, not playing RNG), hide cutscene overlay back to map
        if (dynamicSession?.Trigger is null
            && worldEndingRequest is null
            && !WorldEndingStopped
            && worldTitleMenu is not { Phase: not TitleMenuPhase.Playing }
            && !worldCutscenePlayer.IsRngPlaying
            && worldCutscenePlayer.IsOverlayVisible)
        {
            worldCutscenePlayer.ClearOverlay();
            RenderWorldScene(clearRestoreOverlay: true);
        }
    }

    /// <summary>Starts the production 0x00A0 WIN95 ending sequence on the active world host.</summary>
    public bool StartWorldEndingForHost(int rngId = 0)
    {
        if (worldCutscenePlayer is null || dynamicSession is null || worldEndingRequest is not null || WorldEndingStopped)
            return false;

        var session = new EndingSequenceSession(rngId);
        worldEndingRequest = new TriggerEndingRequest(Guid.NewGuid(), new TriggerPosition("host", "0x00A0", 0), session);
        worldEndingLastTickMs = unchecked((uint)Time.GetTicksMsec());
        pendingWorldEndingAnyKey = false;
        ClearHeldExplorationDirections();
        worldCutscenePlayer.StartEnding(
            session,
            dynamicSession.World.CutsceneCanvas,
            dynamicSession.World.Audio,
            LoadWorldPaletteRgbOrDefault);
        MainLog.WorldEndingStarted(logger, "0", rngId);
        return true;
    }

    /// <summary>Deterministically advances the active 0x00A0 ending sequence by <paramref name="deltaMs"/>
    /// through the exact production completion path (emits EndingCompleted and sets WorldEndingStopped).</summary>
    public bool StepWorldEndingForHost(int deltaMs, bool anyKeyPressed = false)
    {
        if (WorldEndingStopped || worldEndingRequest is null || worldCutscenePlayer is null)
            return false;

        worldEndingLastTickMs = unchecked((uint)Time.GetTicksMsec());
        bool completed = worldCutscenePlayer.AdvanceEnding(Math.Max(0, deltaMs), anyKeyPressed);
        if (completed)
            CompleteActiveWorldEnding();
        return completed;
    }

    private void CompleteActiveWorldEnding()
    {
        if (worldEndingRequest is null || worldCutscenePlayer is null) return;
        var finished = worldEndingRequest;
        worldEndingRequest = null;
        _ = ActiveWorldTriggerScript?.AcknowledgeEnding(finished.Id);
        if (worldMenuScript is not null) ClearWorldMenuScript();

        WorldEndingCompleted = true;
        WorldEndingCompletedCount++;
        string mode = worldTitleMenuEnabled ? "title-menu" : "automation";
        MainLog.WorldEndingCompleted(logger, mode, worldCutscenePlayer.EndingStepsExecuted);
        EndingCompleted?.Invoke();

        if (worldTitleMenuEnabled && worldTitleMenu is not null)
        {
            // Normal play: return cleanly to Title Main Menu
            TransitionWorldToTitleMenu();
        }
        else
        {
            // Direct world automation host: stop cleanly without calling GetTree().Quit()
            WorldEndingStopped = true;
        }
    }

    private void ReturnWorldToTitleMenu()
    {
        ReturnToTitleRequested?.Invoke();
        if (worldTitleMenuEnabled && worldTitleMenu is not null)
        {
            TransitionWorldToTitleMenu();
            MainLog.WorldReturnToTitle(logger, "title-menu");
        }
        else
        {
            RebuildWorldToNewGameBaseline();
            RenderWorldScene(clearRestoreOverlay: true);
            MainLog.WorldReturnToTitle(logger, "baseline-reset");
        }
    }

    private void TransitionWorldToTitleMenu()
    {
        ClearHeldExplorationDirections();
        RebuildWorldToNewGameBaseline();
        worldTitleMenu = CreateWorldTitleMenuController(
            worldCutscenePlayer!,
            worldCompositor!,
            dynamicSession!.World.Audio,
            storySaveStorage);
        worldTitleMenu.EnterMainMenu();
        SyncWorldTitleMenuOverlay();
        worldTitleLastTickMs = unchecked((uint)Time.GetTicksMsec());
    }

    private bool ProcessWorldEndingIfActive()
    {
        if (WorldEndingStopped)
            return true;

        if (worldEndingRequest is null)
        {
            if (dynamicSession is null) return false;
            var pending = ActiveWorldTriggerScript?.PendingEnding ?? dynamicSession.PendingAutoEnding;
            if (pending is null) return false;

            if (worldMenuScript is not null)
            {
                // The ending never returns to menu settlement. Keep only the script for its receipt.
                menu = null;
                FreeWorldMenuView();
            }
            worldEndingRequest = pending;
            worldEndingLastTickMs = unchecked((uint)Time.GetTicksMsec());
            pendingWorldEndingAnyKey = false;
            ClearHeldExplorationDirections();
            worldCutscenePlayer!.StartEnding(
                pending.Session,
                dynamicSession.World.CutsceneCanvas,
                dynamicSession.World.Audio,
                LoadWorldPaletteRgbOrDefault);
            MainLog.WorldEndingStarted(logger, pending.Position.ToString(), dynamicSession.World.CurrentPlayingRng);
        }

        uint now = unchecked((uint)Time.GetTicksMsec());
        int deltaMs = Math.Max(0, unchecked((int)(now - worldEndingLastTickMs)));
        worldEndingLastTickMs = now;
        bool anyKey = pendingWorldEndingAnyKey;
        pendingWorldEndingAnyKey = false;

        bool completed = worldCutscenePlayer!.AdvanceEnding(deltaMs, anyKey);
        if (!completed)
            return true;

        CompleteActiveWorldEnding();
        return true;
    }

    private void ReleaseWorldCutsceneAndTitle()
    {
        if (worldTitleMenuOverlay is not null && GodotObject.IsInstanceValid(worldTitleMenuOverlay))
        {
            worldTitleMenuOverlay.GetParent()?.RemoveChild(worldTitleMenuOverlay);
            worldTitleMenuOverlay.Free();
        }
        worldTitleMenuOverlay = null;
        worldCutscenePlayer?.Dispose();
        worldCutscenePlayer = null;
        worldCutsceneManifest = null;
        worldTitleMenu = null;
        worldTitleMenuEnabled = false;
        pendingTitleInput.Clear();
        worldRngTransitionId = Guid.Empty;
        pendingWorldRngSkip = false;
        worldLastClearScreenCount = 0;
        worldEndingRequest = null;
        pendingWorldEndingAnyKey = false;
    }
}
