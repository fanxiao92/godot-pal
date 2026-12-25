using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Input;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Core.State;
using Pal.Game.Battle;
using Pal.Game.Cutscene;
using Pal.Game.Dialogue;
using Pal.Game.Logging;
using Pal.Game.Map;
using Pal.Game.Profiles;
using Pal.Game.Rendering;
using Pal.Game.Resources;
using Pal.Game.UI;

namespace Pal.Game;

/// <summary>M8-7 (#291) multi-scene runtime host for canonical world mode:
/// - Normal New Game directly from PalWorldManifest.res + native event .res (zero MKF / JSON)
/// - Two-phase atomic scene switch (ActiveSceneScope fail-closed load -> deterministic unload -> CommitSceneChange)
/// - 0x0099 hot map reload (CommitMapReload without onEnter)
/// - 0x000A confirm dialog (WaitingForConfirm / AcknowledgeConfirm)
/// - Multi-party member &amp; follower rendering from PartyTrail
/// - PlayerSaveV2 cross-scene save/load and v1 fail-closed closable failure terminal.</summary>
public partial class Main
{
    private NativeWorldManifest? worldManifest;
    private ActiveSceneScope? worldActiveScene;
    private Action? worldMapReloadHandler;
    private PalOffscreenCompositor? worldCompositor;
    private OriginalBattleRandom? worldRandom;
    private BattleEquipmentState? worldEquipment;
    private PartyPoisonState? worldPoisons;
    private InventoryLiveState? worldInventory;
    private CashLiveState? worldCash;
    private ExplorationSaveGate? worldSaveGate;
    private DialogueLanguagePackage? worldDialogueLanguage;
    private readonly HashSet<int> worldPortraitIds = [];
    private PalDialogueDisplay? worldDialogueDisplay;
    private PalUiLutContext? worldUiLutContext;
    private PalUiSpriteSheet? worldUiSpriteSheet;
    private Color[]? worldPalette;
    private int worldAppliedPaletteId;
    private bool worldAppliedNightPalette;
    private int worldAppliedPartyCompositionVersion;
    private int worldSaveCount;
    private int[]? worldSlotSavedTimes;
    private string[]? worldSlotLabels;
    private bool worldRendererSubscribed;
    private bool worldDrawn;
    private uint worldTransitionDeadline;
    private uint worldAutoTransitionDeadline;
    private WorldTransitionDriver? worldTriggerTransition;
    private WorldTransitionDriver? worldAutoTransition;
    private WorldTransitionDriver? worldSceneFadeIn;
    private (TriggerSceneWaitRequest Request, int FramesRemaining)? worldSceneEntryWait;
    private ScreenTransitionSession? worldFadeToRedSession;
    private uint worldFadeToRedLastTickMs;
    private ScreenTransitionSpec? worldAppliedFadeToRedSpec;
    private uint worldWaveLastTickMs;
    private readonly ScreenShakeClock shakeClock = new();
    private int appliedShakeRevision;
    private bool worldWaveActive;
    private Guid worldConfirmRequestId;
    private PalConfirmDialogView? worldConfirmDialogView;
    private TriggerScriptSession? worldMenuScript;
    private Guid worldMenuScriptRequestId;
    private int worldMenuScriptEntryAddress;
    private readonly ScriptUpdateClock worldMenuScriptUpdates = new();
    private uint worldMenuTransitionDeadline;
    private WorldTransitionDriver? worldMenuTransition;
    private IReadOnlyList<BattleEquipMenuBinding>? worldEquipMenu;
    private IReadOnlyDictionary<int, BattleEquipmentObject>? worldEquipmentObjects;

    /// <summary>A nested auto call temporarily owns presentation even during a menu script.</summary>
    public TriggerScriptSession? ActiveWorldTriggerScript => dynamicSession?.Trigger ?? worldMenuScript;

    private sealed class WorldTransitionDriver(Guid transitionId, ScreenTransitionSession session, uint startedAtMs)
    {
        public Guid TransitionId { get; } = transitionId;
        public ScreenTransitionSession Session { get; } = session;
        public uint LastTickMs { get; set; } = startedAtMs;
    }

    /// <summary>Loaded NativeWorldManifest in canonical world mode.</summary>
    public NativeWorldManifest? WorldManifest => worldManifest;
    /// <summary>Currently active on-demand scene scope in canonical world mode.</summary>
    public ActiveSceneScope? ActiveScene => worldActiveScene;
    /// <summary>Route C 320x200 8-bit indexed offscreen compositor &amp; 256x1 LUT pipeline in canonical world mode.</summary>
    public PalOffscreenCompositor? WorldCompositor => worldCompositor;
    /// <summary>Shared live wallet in canonical world mode.</summary>
    public CashLiveState? WorldCash => worldCash;
    /// <summary>Shared live inventory in canonical world mode.</summary>
    public InventoryLiveState? WorldInventory => worldInventory;
    /// <summary>Currently active explicit-time screen/palette transition session, if any.</summary>
    public ScreenTransitionSession? ActiveWorldTransition =>
        worldBattleRequest is not null && worldBattleCursor?.Driver is { } battleDriver ? battleDriver.Session
            : worldBattleRequest is not null && worldBattleCursor?.FadeToRed is { } battleRed ? battleRed
            : worldSceneFadeIn?.Session ?? worldAutoTransition?.Session ?? worldMenuTransition?.Session ?? worldTriggerTransition?.Session ?? worldFadeToRedSession;
    /// <summary>Palette ID last applied to the Route C LUT.</summary>
    public int WorldAppliedPaletteId => worldAppliedPaletteId;
    /// <summary>Night-palette flag last applied to the Route C LUT.</summary>
    public bool WorldAppliedNightPalette => worldAppliedNightPalette;
    /// <summary>Applies the requested PAT.MKF palette directly to the Route C LUT (reused by 0x008B and E2E LUT probes).</summary>
    public void ApplyWorldPaletteNow(int paletteId, bool nightPalette)
    {
        if (worldCompositor is null) return;
        worldCompositor.SetRedFadeRemap(false);
        var rgb = LoadWorldPaletteRgbOrDefault(paletteId, nightPalette);
        worldCompositor.Palette.SetPalette(rgb);
        SyncWorldPaletteColorsFromLut();
        worldAppliedPaletteId = paletteId;
        worldAppliedNightPalette = nightPalette;
    }
    /// <summary>Total committed two-phase scene switches in this host.</summary>
    public int WorldSceneSwitches { get; private set; }
    /// <summary>Total committed 0x0099 hot map reloads in this host.</summary>
    public int WorldMapReloads { get; private set; }
    /// <summary>Total ActivePaletteChanged callbacks handled from the world PalDialogueDisplay.</summary>
    public int WorldDialoguePaletteChangedCount { get; private set; }
    /// <summary>Total BackgroundRestoreRequested callbacks handled from the world PalDialogueDisplay.</summary>
    public int WorldDialogueBackgroundRestoreCount { get; private set; }
    /// <summary>Total ActiveSceneScope instances deterministically disposed across scene switches, map reloads, save loads, and release.</summary>
    public int ActiveSceneDisposedCount { get; private set; }
    /// <summary>Elapsed wall-clock milliseconds of the last committed two-phase scene switch.</summary>
    public double LastSceneSwitchMs { get; private set; }
    /// <summary>Last rendered StaticScenePlan (includes multi-party members and followers).</summary>
    public StaticScenePlan? WorldRenderPlan { get; private set; }
    /// <summary>Currently parked 0x000A confirm dialog request, if any.</summary>
    public TriggerConfirmRequest? PendingWorldConfirm => ActiveWorldTriggerScript?.PendingConfirm;
    /// <summary>True while a 0x000A confirm dialog is actively parked and awaiting Yes/No input.</summary>
    public bool WorldConfirmDialogActive => worldBattleCursor?.ChoicePending == true
        || ActiveWorldTriggerScript is { Phase: TriggerScriptPhase.WaitingForConfirm, PendingConfirm: not null };
    /// <summary>Visible 98-style confirm box node for 0x000A prompts in canonical world mode.</summary>
    public PalConfirmDialogView? WorldConfirmDialogView => worldConfirmDialogView;
    /// <summary>Current cursor selection of the 0x000A confirm dialog (true = Yes, false = No).</summary>
    public bool WorldConfirmSelectionIsYes { get; private set; }
    /// <summary>True when a PlayerSave load (e.g. v1 save) entered the closable failure terminal.</summary>
    public bool WorldLoadFailureTerminal { get; private set; }
    /// <summary>Located failure reason while <see cref="WorldLoadFailureTerminal"/> is active.</summary>
    public string? WorldLoadFailure { get; private set; }

    private void InitializeWorld(GameSceneConfiguration selected)
    {
        var manifest = NativeWorldManifest.Load(selected.WorldManifest!);
        InitializeWorldCampaign(selected, manifest.Events);
        manifest.ApplyObjectTablePromotions(worldCampaign?.ObjectTable);
        manifest.BindRoleSounds(worldCampaign?.BattleContent);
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
        var random = CreateBattleRandom(selected.BattleSeed);
        var saveStorage = new PlayerSaveStorage(selected.SaveDirectory);
        ActivePlatform = ResolveRuntimePlatform(selected.PlatformOverride);
        var settingsStorage = new DesktopSettingsStorage(selected.SettingsPath);
        desktopSettingsStorage = settingsStorage;
        desktopSettings = settingsStorage.Load(DesktopSettings.Default);
        ApplyViewportScaleMode();
        if (IsMobilePlatform)
            InitializeMobileViewportLayer();
        else
            ApplyFullscreenMode(desktopSettings.Fullscreen, forceOnStartup: true);
        SelectedLanguage = selected.Language;
        var paletteRgb = manifest.LoadPaletteRgb(baseline.PaletteId, baseline.NightPalette);
        ActiveSceneScope? scope = null;
        PalOffscreenCompositor? compositor = null;
        PalDialogueDisplay? display = null;
        try
        {
            compositor = new PalOffscreenCompositor();
            compositor.Palette.SetPalette(paletteRgb);
            var palette = compositor.Palette.CopyActiveColors();
            var uiLut = new PalUiLutContext(compositor.Palette);

            try
            {
                scope = ActiveSceneScope.Load(manifest, world.SceneId, overrideMapId: null);
            }
            catch (InvalidDataException error) when (manifest.ScenesById.TryGetValue(world.SceneId, out var scene))
            {
                string detail = NativeContentDependencies.WithRebuildHint(error.Message);
                throw new InvalidDataException($"Initial scene={world.SceneId}, map={scene.MapId}: {detail}", error);
            }
            scope.MapScene.Visible = false;
            world.AttachActiveSceneSprites(scope.SceneSprites);

            var language = LoadWorldDialogueResources(selected.WorldDialogueDirectory, selected.Language, palette, uiLut, out display);
            if (worldCampaign is not null)
                (worldEquipMenu, worldEquipmentObjects) = worldCampaign.BuildEquipMenuContext(manifest.Events);
            else
            {
                worldEquipMenu = null;
                worldEquipmentObjects = null;
            }
            TriggerScriptSession.UpdateAllEquipments(
                manifest.Events, language, manifest.ObjectTable, roles, equipment, inventory, poisons, world, random);
            var session = CreateWorldDynamicSession(
                world, scope.Rules, manifest, language, random, cash, inventory, equipment, poisons);

            var initialPlan = BuildWorldRenderPlan(manifest, scope, session);
            compositor.SubmitScenePlan(initialPlan, scope.IndexedTextureFor);

            var worldMenu = BuildWorldMenu(world.PartyRoles, roles, equipment, poisons, inventory);
            var uiSheet = worldCampaign!.LoadUiSpriteSheet()
                ?? throw new InvalidDataException("Canonical campaign requires gpSpriteUI (DATA.MKF chunk 9).");
            display?.BindResources(uiSheet, compositor.Palette);
            var confirmView = new PalConfirmDialogView(uiLut);
            confirmView.BindResources(uiSheet);

            worldManifest = manifest;
            worldActiveScene = scope;
            worldCompositor = compositor;
            worldUiLutContext = uiLut;
            worldUiSpriteSheet = uiSheet;
            worldRandom = random;
            roleLiveState = roles;
            worldEquipment = equipment;
            worldPoisons = poisons;
            worldInventory = inventory;
            worldCash = cash;
            worldSaveGate = new ExplorationSaveGate(roles, inventory, cash, world, ActiveLoggerFactory);
            worldDialogueLanguage = language;
            worldPalette = palette;
            worldAppliedPaletteId = baseline.PaletteId;
            worldAppliedNightPalette = world.NightPalette;
            worldAppliedPartyCompositionVersion = world.PartyCompositionVersion;
            worldSaveCount = 0;
            SaveContentIdentity = manifest.SaveContentIdentity;
            storySaveStorage = saveStorage;
            SelectedLanguage = selected.Language;
            BindWorldSession(session);
            menu = worldMenu;
            lastAppliedMenuSettingsRevision = 0;
            worldConfirmDialogView = confirmView;
            mapScene = scope.MapScene;
            Display = display;
            WorldRenderPlan = initialPlan;
            WorldSceneSwitches = 0;
            WorldMapReloads = 0;
            WorldDialoguePaletteChangedCount = 0;
            WorldDialogueBackgroundRestoreCount = 0;
            ActiveSceneDisposedCount = 0;
            LastSceneSwitchMs = 0.0;
            WorldLoadFailureTerminal = false;
            WorldLoadFailure = null;

            AddGameCanvasChild(scope.MapScene);
            AddGameCanvasChild(compositor);
            if (display is not null) AddGameCanvasChild(display);
            AddGameCanvasChild(confirmView);
            if (IsMobilePlatform)
            {
                var explorationHud = new PalMobileExplorationHud(logicalInput, uiLut, dynamicFont);
                explorationHud.ApplySettings(desktopSettings.Mobile);
                mobileExplorationHud = explorationHud;
                AddGameCanvasChild(explorationHud);

                var outerHud = new PalMobileOuterHud(logicalInput);
                outerHud.ApplySettings(desktopSettings.Mobile);
                if (mobileLayout is { } initialLayout)
                    outerHud.ApplyLayout(initialLayout);
                outerHud.SettingsGearPressed += OpenMobileSettingsPanel;
                outerHud.ContextActionTriggered += OnMobileOuterContextActionTriggered;
                mobileOuterHud = outerHud;
                if (mobileOuterHudRoot is not null && GodotObject.IsInstanceValid(mobileOuterHudRoot))
                    mobileOuterHudRoot.AddChild(outerHud);
                else
                    AddChild(outerHud);

                var outerJoystickHud = new PalMobileOuterJoystickHud(logicalInput);
                outerJoystickHud.ApplySettings(desktopSettings.Mobile);
                if (mobileLayout is { } activeMobileLayout)
                    outerJoystickHud.ApplyLayout(activeMobileLayout);
                mobileOuterJoystickHud = outerJoystickHud;
                if (mobileOuterHudRoot is not null && GodotObject.IsInstanceValid(mobileOuterHudRoot))
                    mobileOuterHudRoot.AddChild(outerJoystickHud);
                else
                    AddChild(outerJoystickHud);

                var settingsPanel = new PalMobileSettingsPanel(uiLut, dynamicFont);
                settingsPanel.ApplySettings(desktopSettings);
                if (mobileLayout is { } settingsLayout)
                    settingsPanel.ApplyViewportLayout(settingsLayout);
                settingsPanel.CloseRequested += CloseMobileSettingsPanel;
                settingsPanel.SettingsChanged += OnMobileSettingsPanelChanged;
                mobileSettingsPanel = settingsPanel;
                // Mount modals directly on root Main above MobileOuterHudRoot (Z=100) so backdrops cover
                // the full physical screen and are never cropped by MobileGameSubViewport (#707).
                AddChild(settingsPanel);

                var exitConfirm = new PalMobileExitConfirmDialog(uiLut, dynamicFont);
                exitConfirm.SetHapticsEnabled(desktopSettings.Mobile.HapticsEnabled);
                if (mobileLayout is { } exitLayout)
                    exitConfirm.ApplyViewportLayout(exitLayout);
                exitConfirm.YesRequested += ConfirmMobileExit;
                exitConfirm.NoRequested += CloseMobileExitConfirmDialog;
                mobileExitConfirmDialog = exitConfirm;
                AddChild(exitConfirm);
            }
            string? audioManifestUri = ResourceLoader.Exists(selected.AudioManifest)
                ? selected.AudioManifest
                : null;
            InitializeAudioHost(world.Audio, audioManifestUri);
            InitializeWorldCutsceneAndTitle(selected, compositor, world, saveStorage);
            InitializeMobileDirectTouchOverlay();
            SyncMobileExplorationHud();
            SyncMobileDirectTouchOverlay();
            SyncMobileSettingsPanel();
            SyncMobileExitConfirmDialog();
            RenderingServer.FramePostDraw += StartWorldAfterSceneDraw;
            worldRendererSubscribed = true;

            ProtocolOutput.WriteLine($"PAL_WORLD_MANIFEST_LOADED:{selected.WorldManifest}; scene={world.SceneId}; map={scope.MapId}; language={selected.Language}");
            ProtocolOutput.WriteLine($"PAL_GAME_READY:{Pal.Core.Startup.Status}");
        }
        catch
        {
            UnbindWorldMapReload();
            UnbindWorldDialogueDisplay();
            ReleaseWorldCampaign();
            ReleaseWorldCutsceneAndTitle();
            ReleaseAudioHost();
            FreeMobileDirectTouchOverlay();
            FreeWorldMenuView();
            FreeWorldConfirmDialogView();
            FreeMobileExplorationHud();
            FreeMobileOuterHud();
            FreeMobileOuterJoystickHud();
            FreeMobileSettingsPanel();
            FreeMobileExitConfirmDialog();
            ReleaseMobileViewportLayer();
            worldEquipMenu = null;
            worldEquipmentObjects = null;
            if (display is not null && GodotObject.IsInstanceValid(display))
            {
                display.GetParent()?.RemoveChild(display);
                display.Free();
            }
            if (compositor is not null && GodotObject.IsInstanceValid(compositor))
            {
                compositor.GetParent()?.RemoveChild(compositor);
                compositor.Free();
            }
            scope?.Dispose();
            random.Dispose();
            worldManifest = null;
            worldActiveScene = null;
            worldCompositor = null;
            worldRandom = null;
            roleLiveState = null;
            worldEquipment = null;
            worldPoisons = null;
            worldInventory = null;
            worldCash = null;
            worldSaveGate = null;
            worldDialogueLanguage = null;
            worldPalette = null;
            dynamicSession = null;
            dynamicFont = null;
            dynamicPrompts = null;
            dynamicPortraits = null;
            worldPortraitIds.Clear();
            dynamicPalette = null;
            dynamicBoundDisplay = Guid.Empty;
            Display = null;
            menu = null;
            mapScene = null;
            storySaveStorage = null;
            SaveContentIdentity = null;
            desktopSettingsStorage = null;
            desktopSettings = DesktopSettings.Default;
            lastAppliedMenuSettingsRevision = 0;
            throw;
        }
    }

    private DialogueLanguagePackage LoadWorldDialogueResources(
        string? dialogueDirectory, string languageId, Color[] palette, PalUiLutContext uiLut, out PalDialogueDisplay? display)
    {
        worldPortraitIds.Clear();
        dynamicPortraits = null;
        if (string.IsNullOrWhiteSpace(dialogueDirectory))
        {
            display = null;
            return new DialogueLanguagePackage(languageId, []);
        }
        string dir = dialogueDirectory.TrimEnd('/');
        var langRes = NativeContentDependencies.LoadDomainResource<PalDialogueLanguage>(
            $"{dir}/Language.{languageId}.res", "Missing world dialogue language resource");
        var font = NativeContentDependencies.LoadDomainResource<PalDialogueFont>(
            $"{dir}/Font.res", "Missing world dialogue font resource");
        var prompts = new PalDialogueIndexedImage[3];
        for (int i = 0; i < 3; i++)
        {
            prompts[i] = NativeContentDependencies.LoadDomainResource<PalDialogueIndexedImage>(
                $"{dir}/Prompt-{i:00}.res", "Missing world dialogue prompt resource");
        }
        // Index logical names only; unused portraits must not be opened during startup.
        foreach (string file in DirAccess.Open(dir)?.GetFiles() ?? [])
        {
            string entry = file.EndsWith(".res.remap", StringComparison.Ordinal) ? file[..^6] : file;
            if (!entry.StartsWith("Portrait-", StringComparison.Ordinal) || !entry.EndsWith(".res", StringComparison.Ordinal)) continue;
            string numText = entry["Portrait-".Length..^".res".Length];
            if (!int.TryParse(numText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int pid)
                || !entry.Equals($"Portrait-{pid:D3}.res", StringComparison.Ordinal)) continue;
            worldPortraitIds.Add(pid);
        }
        dynamicFont = font;
        dynamicPrompts = prompts;
        dynamicPortraits = [];
        dynamicPalette = palette.ToArray();
        dynamicBoundDisplay = Guid.Empty;

        var dlgDisplay = new PalDialogueDisplay(uiLut);
        dlgDisplay.SetProcessInput(false);
        BindWorldDialogueDisplay(dlgDisplay);
        display = dlgDisplay;
        return langRes.ToCorePackage();
    }

    private void BindWorldDialogueDisplay(PalDialogueDisplay display)
    {
        UnbindWorldDialogueDisplay();
        worldDialogueDisplay = display;
        display.Failed += DisplayFailed;
        display.ActivePaletteChanged += OnWorldDialoguePaletteChanged;
        display.BackgroundRestoreRequested += OnWorldDialogueBackgroundRestoreRequested;
        display.UpdateCompleted += DynamicDisplayUpdated;
    }

    private void UnbindWorldDialogueDisplay()
    {
        if (worldDialogueDisplay is null) return;
        var display = worldDialogueDisplay;
        worldDialogueDisplay = null;
        display.Failed -= DisplayFailed;
        display.ActivePaletteChanged -= OnWorldDialoguePaletteChanged;
        display.BackgroundRestoreRequested -= OnWorldDialogueBackgroundRestoreRequested;
        display.UpdateCompleted -= DynamicDisplayUpdated;
    }

    private void OnWorldDialoguePaletteChanged(Color[] colors)
    {
        if (Failure is not null || exited || worldActiveScene is null) return;
        WorldDialoguePaletteChangedCount++;
        worldPalette = colors.ToArray();
        dynamicPalette = worldPalette;
        worldCompositor?.Palette.SetPalette(worldPalette);
    }

    private void OnWorldDialogueBackgroundRestoreRequested()
    {
        if (Failure is not null || exited) return;
        WorldDialogueBackgroundRestoreCount++;
        if (RestorePrivateBattleBackground()) return;
        if (dynamicSession?.Trigger?.Context.PlayingRng == true && worldCutscenePlayer is not null)
            worldCutscenePlayer.PresentCanvas(dynamicSession.World.CutsceneCanvas);
        else
            RenderWorldScene();
    }

    private void BindDynamicDisplay()
    {
        var activeTriggerSession = ActiveWorldTriggerScript;
        if (activeTriggerSession?.PendingDisplay is not { } request)
        {
            dynamicBoundDisplay = Guid.Empty;
            return;
        }
        // Attaching resets the display's input presses; bind each request exactly once.
        if (dynamicBoundDisplay == request.Id) return;
        dynamicBoundDisplay = request.Id;
        var display = Display!;
        try
        {
            var portrait = ResolveDialoguePortrait(request.Context.PortraitId);
            display.Start(request, dynamicFont!, portrait, dynamicPrompts!, dynamicPalette!);
        }
        catch (InvalidDataException error) { Fail($"{request.MessageReferences[0].Position}: {error.Message}"); return; }
        if (request.Display.Current.Phase != DialogueDisplayPhase.Completed) return;
        // A synchronously completed display still carries its restoration effect.
        if (activeTriggerSession.AcknowledgeDisplay(request.Id)) BindDynamicDisplay();
    }

    private void DynamicDisplayUpdated()
    {
        var activeTriggerSession = ActiveWorldTriggerScript;
        if (activeTriggerSession?.PendingDisplay is not { } request
            || request.Display.Current.Phase != DialogueDisplayPhase.Completed) return;
        if (activeTriggerSession.AcknowledgeDisplay(request.Id)) BindDynamicDisplay();
    }

    private bool FeedActiveDialogueInput()
    {
        if (Display is not { IsActive: true } display)
            return false;
        bool searchOrMenu = logicalInput.HasEdge(LogicalKey.Confirm) || logicalInput.HasEdge(LogicalKey.Cancel);
        bool advance = display.AcceptsAdvance && logicalInput.AnyKeyPressed;
        bool accelerate = !display.AcceptsAdvance && searchOrMenu;
        if (advance || accelerate)
            display.SubmitInput(advance, accelerate);
        logicalInput.ClearEdges();
        return true;
    }

    private bool? ConsumeConfirmDialogAction()
    {
        if (pendingDirectConfirmDecision is bool directDecision)
        {
            pendingDirectConfirmDecision = null;
            logicalInput.ClearEdges();
            return directDecision;
        }
        LogicalKey? action = logicalInput.ConsumeFirstEdge(
            [LogicalKey.Down, LogicalKey.Right, LogicalKey.Up, LogicalKey.Left, LogicalKey.Cancel, LogicalKey.Confirm]);
        switch (action)
        {
            case LogicalKey.Up or LogicalKey.Down or LogicalKey.Left or LogicalKey.Right:
                WorldConfirmSelectionIsYes = !WorldConfirmSelectionIsYes;
                SyncWorldConfirmView();
                return null;
            case LogicalKey.Cancel:
                return false;
            case LogicalKey.Confirm:
                return WorldConfirmSelectionIsYes;
            default:
                return null;
        }
    }

    private void ProcessWorldScene()
    {
        var dynamic = dynamicSession!;
        var world = dynamic.World;

        // 1. Closable load-failure terminal: freezes gameplay until explicitly dismissed.
        if (WorldLoadFailureTerminal)
        {
            ApplyDirectTouchToLoadFailure();
            bool dismiss = logicalInput.HasEdge(LogicalKey.Confirm) || logicalInput.HasEdge(LogicalKey.Cancel);
            logicalInput.ClearEdges();
            if (dismiss)
            {
                WorldLoadFailureTerminal = false;
                WorldLoadFailure = null;
            }
            return;
        }

        // 1b. WIN95 Intro / Title Main Menu owns input & display until New Game or Load Save starts.
        if (ProcessWorldTitleMenuIfActive())
            return;

        // 1c. 0x00A0 Ending sequence or automation-mode stopped state owns updates.
        if (ProcessWorldEndingIfActive())
            return;

        // 1d. 0x004E lost reload, 0x0007 battle, and 0x0026/0x0027 shop own updates while active.
        if (ProcessWorldLostReloadIfActive())
        {
            logicalInput.ClearEdges();
            return;
        }
        if (ProcessWorldBattleIfActive())
            return;
        if (ProcessWorldShopIfActive())
            return;

        // PAL_MakeScene holds the new scene while the palette rises. No script owns this fade.
        if (worldSceneFadeIn is { } fade)
        {
            logicalInput.ClearEdges();
            uint now = unchecked((uint)Time.GetTicksMsec());
            var step = fade.Session.Advance(Math.Max(0, unchecked((int)(now - fade.LastTickMs))));
            fade.LastTickMs = now;
            if (step.PaletteChanged)
            {
                worldCompositor!.Palette.SetPalette(fade.Session.CurrentPalette);
                SyncWorldPaletteColorsFromLut();
            }
            if (step.Completed) worldSceneFadeIn = null;
            StepWorldWaveAndShake(world, false);
            return;
        }

        // 2. Two-phase atomic scene switch (0x0059) or hot map reload (0x0099) before ticking
        if (TryCommitPendingWorldTransitions())
        {
            logicalInput.ClearEdges();
            return;
        }

        // 2b. Active dialogue/cutscene/confirm direct touch & frame edge input.
        ApplyDirectTouchToDialogueOrCutscene();
        FeedActiveDialogueInput();

        // 3. Apply parked 0x000A confirm dialog decision at the real update boundary
        ApplyWorldConfirmInput();

        // 4. Advance Core session when menu is closed
        bool changed = false;
        bool restoredThisTick = false;
        bool openMenu = false;
        uint frameBeforeUpdate = world.FrameNumber;
        if (menu is not { Mode: not ExplorationMenuMode.Closed })
        {
            var direction = logicalInput.CurrentDirection;
            bool menuOpenPressed = false;
            LogicalDirection? pressedDirection = null;
            if (!IsWorldRngPlaying && !IsWaitingForWorldAnyKey())
            {
                // PAL_StartFrame: menu wins over search. Resolve both edges before a search
                // can be latched for a later world tick, but check menu eligibility after it.
                var action = logicalInput.ConsumeExplorationAction(out var edgeDirection);
                // A press and release can both arrive before this display frame.
                if (dynamic.MovementMode == ExplorationMovementMode.Smooth && !dynamic.BlocksSceneUpdates)
                    pressedDirection = edgeDirection;
                menuOpenPressed = action == ExplorationMenuKey.Cancel;
                if (action == ExplorationMenuKey.Confirm && dynamic.Phase == DynamicEventPhase.Exploring)
                    dynamic.PressSearch();
            }
            dynamic.SetDirection((int?)direction, (int?)pressedDirection);
            bool wasStepping = dynamic.IsStepping;
            changed = dynamic.Update(unchecked((uint)Time.GetTicksMsec()), menuOpenPressed, out openMenu);
            if (world.PendingMapReload is not null && world.PendingSceneChange is null)
                TryCommitPendingWorldTransitions();
            if (Display is not null) BindDynamicDisplay();
            restoredThisTick |= DrainWorldScreenBufferOperations(world);
            CompleteWorldTransition();
            CompleteWorldAutoTransition();
            restoredThisTick |= DrainWorldScreenBufferOperations(world);
            SyncWorldCutsceneClearAndOverlay(world);

            // Battle and shop take over before the ordinary redraw. Freeze the committed pose, not a half-step.
            if (wasStepping && (dynamic.Trigger?.PendingBattle is not null || dynamic.Trigger?.PendingShopRequest is not null
                || dynamic.PendingAutoShopRequest is not null))
                RenderWorldScene(clearRestoreOverlay: !restoredThisTick);

            // Start 0x00A0 ending, 0x004E lost reload, 0x0007 battle, or 0x0026/0x0027 shop immediately if the tick just parked on one
            if (ProcessWorldEndingIfActive())
                return;
            if (ProcessWorldLostReloadIfActive())
                return;
            if (ProcessWorldBattleIfActive())
                return;
            if (ProcessWorldShopIfActive())
                return;

            // Check again if the tick armed a synchronous PendingSceneChange / PendingMapReload
            if (TryCommitPendingWorldTransitions())
            {
                worldSaveGate!.NotifyProductionUpdateCommitted();
                logicalInput.ClearEdges();
                return;
            }

            // Re-sync confirm dialog state if the tick just parked on 0x000A
            SyncWorldConfirmState();

            if (dynamic.PendingTrigger is null || dynamic.Trigger is not null)
                worldDrawn = false;
            else if (!worldDrawn)
            {
                if (DisplayServer.GetName() == "headless") StartWorldTrigger();
                else worldDrawn = true;
            }
        }

        // 5. Handle player/follower sprite reload (0x0065 / 0x0098), palette/fadeToRed, and wave/shake effects
        bool visualReloaded = SyncWorldResidentSpritesAndPalette();
        bool sceneTick = dynamic.MovementMode == ExplorationMovementMode.Classic || dynamic.BlocksSceneUpdates
            ? changed : world.FrameNumber != frameBeforeUpdate;
        StepWorldWaveAndShake(world, sceneTick || visualReloaded);

        // 6. Advance save gate boundary and apply menu input (Save/Load/Status)
        worldSaveGate!.NotifyProductionUpdateCommitted();
        var modeBeforeMenu = dynamic.MovementMode;
        ApplyWorldMenuInput(openMenu);
        changed |= modeBeforeMenu != dynamic.MovementMode;
        logicalInput.ClearEdges();
        if (Failure is not null || WorldLoadFailureTerminal) return;

        // 7. Re-render active scene if anything changed (preserve 0x008E restore overlay on the tick it fired)
        if (changed || visualReloaded || dynamic.IsStepping)
            RenderWorldScene(clearRestoreOverlay: !restoredThisTick);
    }

    private void BindWorldSession(DynamicEventSession session)
    {
        UnbindWorldMapReload();
        dynamicSession = session;
        var world = session.World;
        var observed = world.PendingMapReload;
        bool committing = false;

        // 0099(FFFF) publishes before the next instruction or auto object reads terrain.
        // Only a fresh request belongs to this notification: a battle result publishes its
        // own batch while PendingBattle is still set, and must keep the normal host receipt.
        void OnWorldChanged()
        {
            if (committing || dynamicSession != session || world.PendingMapReload is not { } reload
                || ReferenceEquals(observed, reload)) return;
            observed = reload;
            if (ActiveWorldTriggerScript?.PendingBattle is not null || world.PendingSceneChange is not null
                || reload.SceneId != world.SceneId || reload.SceneId != worldActiveScene?.SceneId) return;

            committing = true;
            try { TryCommitPendingWorldTransitions(); }
            finally { committing = false; }
        }

        worldMapReloadHandler = OnWorldChanged;
        world.WorldChanged += worldMapReloadHandler;
    }

    private void UnbindWorldMapReload()
    {
        if (dynamicSession is not null && worldMapReloadHandler is not null)
            dynamicSession.World.WorldChanged -= worldMapReloadHandler;
        worldMapReloadHandler = null;
    }

    private bool TryCommitPendingWorldTransitions()
    {
        var dynamic = dynamicSession!;
        var world = dynamic.World;
        if (world.PendingSceneChange is { } pending)
        {
            // A trigger-enabled 0x0009 calls PAL_GameUpdate(TRUE) in the destination scene.
            // Other script pauses still defer 0x0059 until return; 0x0099 reloads in place.
            if (dynamic.Trigger is { PendingSceneWait: not { RunTriggers: true } }) return false;
            SyncWorldPlayerSprites(world);
            var switchWatch = Stopwatch.StartNew();
            int targetSceneId = pending.TargetSceneId;
            int targetMapId = world.Scenes.TryGetValue(targetSceneId, out var row) ? row.MapId : pending.TargetMapId;
            // Phase 1: load & validate new ActiveSceneScope fail-closed before touching current scope
            bool routeC = worldCompositor is not null;
            var candidate = ActiveSceneScope.Load(worldManifest!, targetSceneId, targetMapId);
            candidate.MapScene.Visible = false;
            try
            {
                var previewObjects = world.AllObjects
                    .Where(o => world.Scenes.TryGetValue(targetSceneId, out var targetRow)
                        && o.Id > targetRow.EventObjectStartIndex && o.Id <= targetRow.EventObjectEndIndex)
                    .Select(o =>
                    {
                        var view = DynamicEventSession.ObjectView(o);
                        return view.SpriteNumber != 0 && candidate.SceneSprites.TryGetValue(view.SpriteNumber, out var sp)
                            ? view with { Sprite = sp }
                            : view with { Sprite = null };
                    });
                var previewRules = candidate.Rules.WithObjects(previewObjects);
                var previewPlan = BuildWorldRenderPlanFor(worldManifest!, previewRules, world, dynamic.Current.Leader);
                ValidateIndexedPlanTextures(candidate, previewPlan);

                // The session checks the live destination auto entries before committing. Keep
                // the old scope until that check succeeds, just as for the texture preview.
                if (!dynamic.CommitSceneChange(candidate.Rules, candidate.SceneSprites))
                    throw new InvalidOperationException($"Failed to commit scene change to scene {targetSceneId}.");
            }
            catch
            {
                candidate.Dispose();
                throw;
            }

            // Phase 2: atomic swap & deterministic unload of old ActiveSceneScope
            SwapActiveSceneScope(candidate);

            // A nested onEnter/touch script can park before the outer 0x0009 draws its first frame.
            worldSceneEntryWait = dynamic.Trigger?.PendingSceneWait is { } wait ? (wait, wait.FramesRemaining) : null;
            worldDrawn = false;
            worldCompositor?.SetRedFadeRemap(false);
            WorldSceneSwitches++;
            RenderWorldScene();
            switchWatch.Stop();
            LastSceneSwitchMs = switchWatch.Elapsed.TotalMilliseconds;
            MainLog.WorldSceneSwitched(logger, world.SceneId, candidate.MapId, WorldSceneSwitches, LastSceneSwitchMs);
            return true;
        }

        if (world.PendingMapReload is { } reload)
        {
            // The new scope must also contain sprites requested in the same script slice.
            SyncWorldPlayerSprites(world);
            var candidate = ActiveSceneScope.Load(worldManifest!, reload.SceneId, reload.NewMapId);
            candidate.MapScene.Visible = false;
            try
            {
                var previewRules = candidate.Rules.WithObjects(world.Objects.Select(DynamicEventSession.ObjectView));
                var previewPlan = BuildWorldRenderPlanFor(worldManifest!, previewRules, world, dynamic.Current.Leader);
                ValidateIndexedPlanTextures(candidate, previewPlan);
            }
            catch
            {
                candidate.Dispose();
                throw;
            }

            // Phase 2: atomic swap & deterministic unload (0x0099 does NOT trigger onEnter)
            SwapActiveSceneScope(candidate);

            if (!dynamic.CommitMapReload(candidate.Rules))
                throw new InvalidOperationException($"Failed to commit map reload to map {reload.NewMapId}.");

            WorldMapReloads++;
            RenderWorldScene();
            MainLog.WorldMapReloaded(logger, world.SceneId, candidate.MapId, WorldMapReloads);
            return true;
        }

        return false;
    }

    private void SyncWorldConfirmState()
    {
        if (ActiveWorldTriggerScript is { Phase: TriggerScriptPhase.WaitingForConfirm, PendingConfirm: { } confirm })
        {
            if (worldConfirmRequestId != confirm.Id)
            {
                worldConfirmRequestId = confirm.Id;
                WorldConfirmSelectionIsYes = false;
                ClearHeldExplorationDirections();
                logicalInput.ClearEdges();
            }
            SyncWorldConfirmView();
        }
        else
        {
            worldConfirmRequestId = Guid.Empty;
            worldConfirmDialogView?.HideDialog();
        }
    }

    private void SyncWorldConfirmView()
    {
        if (worldConfirmDialogView is null || !GodotObject.IsInstanceValid(worldConfirmDialogView)) return;
        if (!WorldConfirmDialogActive)
        {
            worldConfirmDialogView.HideDialog();
            return;
        }
        (string noLabel, string yesLabel) = ResolveWorldConfirmLabels();
        worldConfirmDialogView.Present(
            WorldConfirmSelectionIsYes,
            noLabel,
            yesLabel,
            dynamicFont,
            worldPalette,
            uiSpriteSheet: worldUiSpriteSheet,
            nowMs: unchecked((uint)Time.GetTicksMsec()));
    }

    private (string NoLabel, string YesLabel) ResolveWorldConfirmLabels()
    {
        bool isEnglish = string.Equals(SelectedLanguage, "en", StringComparison.OrdinalIgnoreCase);
        string defaultNo = isEnglish ? "NO" : "否";
        string defaultYes = isEnglish ? "YES" : "是";
        if (worldCampaign is not null)
        {
            string no = worldCampaign.Words.TryGetValue(ExplorationShopSession.ConfirmNoWord, out var n) && !string.IsNullOrEmpty(n) ? n : defaultNo;
            string yes = worldCampaign.Words.TryGetValue(ExplorationShopSession.ConfirmYesWord, out var y) && !string.IsNullOrEmpty(y) ? y : defaultYes;
            return (no, yes);
        }
        return (defaultNo, defaultYes);
    }

    private void ApplyWorldConfirmInput()
    {
        SyncWorldConfirmState();
        var active = ActiveWorldTriggerScript;
        if (active is not { Phase: TriggerScriptPhase.WaitingForConfirm, PendingConfirm: { } confirm })
            return;
        if (ConsumeConfirmDialogAction() is not bool confirmed)
            return;
        worldConfirmRequestId = Guid.Empty;
        worldConfirmDialogView?.HideDialog();
        _ = active.AcknowledgeConfirm(confirm.Id, confirmed);
        SyncWorldConfirmState();
    }

    private void StartWorldTrigger()
    {
        if (dynamicSession is not { } dynamic || dynamic.PendingTrigger is not { } request || dynamic.Trigger is not null)
            return;
        try
        {
            worldDrawn = false;
            _ = dynamic.StartTrigger(request.Id);
            if (dynamic.World.PendingMapReload is not null) TryCommitPendingWorldTransitions();
            if (Display is not null) BindDynamicDisplay();
            SyncWorldConfirmState();
        }
        catch (Exception e) { Fail($"World trigger failed: {e.Message}"); }
    }

    private void StartWorldAfterSceneDraw()
    {
        if (Failure is not null || exited || !worldDrawn) return;
        StartWorldTrigger();
    }

    private bool IsWaitingForWorldAnyKey() =>
        ActiveWorldTriggerScript?.PendingTransition?.Kind == "waitForAnyKey"
        || dynamicSession?.PendingAutoTransition?.Kind == "waitForAnyKey";

    private static void ValidateIndexedPlanTextures(ActiveSceneScope scope, StaticScenePlan plan)
    {
        for (int i = 0; i < plan.Commands.Count; i++)
            _ = scope.IndexedTextureFor(plan.Commands[i]);
    }

    private void SwapActiveSceneScope(ActiveSceneScope candidate)
    {
        var oldScope = worldActiveScene;
        worldActiveScene = candidate;
        mapScene = candidate.MapScene;
        mapScene.Visible = false;
        if (oldScope is not null)
        {
            oldScope.Dispose();
            ActiveSceneDisposedCount++;
        }
        AddGameCanvasChild(mapScene);
        if (worldCompositor is not null) MoveGameCanvasChildToFront(worldCompositor);
        if (menuView is not null && GodotObject.IsInstanceValid(menuView)) MoveGameCanvasChildToFront(menuView);
        if (Display is not null) MoveGameCanvasChildToFront(Display);
        if (worldConfirmDialogView is not null && GodotObject.IsInstanceValid(worldConfirmDialogView))
            MoveGameCanvasChildToFront(worldConfirmDialogView);
    }

    private static int ResolveRoleSpriteId(NativeWorldManifest manifest, DynamicEventWorld world, int roleId, int fallback = 0) =>
        world.GetDisplaySpriteNumber(roleId) is > 0 and var custom
            ? custom
            : manifest.RoleDefaultSpriteIds.TryGetValue(roleId, out int def) ? def : fallback;

    private void CompleteWorldTransition() =>
        CompleteWorldTransitionCore(
            dynamicSession?.Trigger?.PendingTransition,
            ref worldTransitionDeadline,
            ref worldTriggerTransition,
            id => dynamicSession!.Trigger!.AcknowledgeTransition(id),
            SyncWorldConfirmState);

    private void CompleteWorldAutoTransition() =>
        CompleteWorldTransitionCore(
            dynamicSession?.PendingAutoTransition,
            ref worldAutoTransitionDeadline,
            ref worldAutoTransition,
            id => dynamicSession!.AcknowledgeAutoTransition(id));

    // script.c 0x0034 uses word 42, the item name and its BALL bitmap. Bind only once
    // per pause; either a dialogue advance or the center window's 1.4 s limit releases it.
    private bool StepCollectedItem(int itemId, uint now, ref uint deadline)
    {
        if (Display is null || worldCampaign is null)
            throw new InvalidOperationException("Alchemy requires campaign and dialogue resources.");
        if (deadline == 0)
        {
            var words = worldCampaign.Words;
            string prefix = words.GetValueOrDefault(42, SelectedLanguage == "en" ? "Obtained " : "获得");
            string name = words.GetValueOrDefault(itemId, $"Item{itemId}");
            var sprite = worldCampaign.LoadItemBitmapsForObjects([itemId])?.GetValueOrDefault(itemId);
            var icon = sprite?.Frames.FirstOrDefault(frame => frame.Index == 0);
            Display.StartCollectedItem($"{prefix}@{name}@", icon, dynamicFont!, dynamicPrompts!, dynamicPalette!);
            Display.SetProcess(true);
            deadline = unchecked(now + 1400u);
            if (deadline == 0) deadline = 1;
            return false;
        }
        if (Display.Current?.Phase != DialogueDisplayPhase.Completed && unchecked((int)(now - deadline)) < 0)
            return false;
        Display.Clear();
        deadline = 0;
        return true;
    }

    private void CompleteWorldTransitionCore(
        TriggerTransitionRequest? transition,
        ref uint deadline,
        ref WorldTransitionDriver? driver,
        Func<Guid, bool> acknowledge,
        Action? onAcknowledged = null)
    {
        if (transition is null)
        {
            deadline = 0;
            driver = null;
            return;
        }
        if (transition.Kind == "moveViewport")
        {
            driver = null;
            deadline = 0;
            if (transition.SceneFrameCount > 0) return; // DynamicEventSession owns scrolling and its final hold.
            RenderWorldScene(); // 0/0 recenter redraws without a delay.
            _ = acknowledge(transition.Id);
            onAcknowledged?.Invoke();
            return;
        }
        if (transition.Kind == "waitForAnyKey")
        {
            driver = null;
            if (deadline == 0)
            {
                deadline = 1;
                logicalInput.ClearEdges();
                RenderWorldScene(clearRestoreOverlay: false);
                return;
            }
            bool pressed = logicalInput.HasEdge(LogicalKey.Confirm) || logicalInput.HasEdge(LogicalKey.Cancel);
            logicalInput.ClearEdges();
            if (!pressed) return;
            deadline = 0;
            _ = acknowledge(transition.Id);
            onAcknowledged?.Invoke();
            return;
        }

        uint now = unchecked((uint)Time.GetTicksMsec());

        if (transition.Kind == "showCollectedItem")
        {
            if (!StepCollectedItem(transition.Parameter, now, ref deadline)) return;
            _ = acknowledge(transition.Id);
            onAcknowledged?.Invoke();
            return;
        }

        // 0x0037 playRng: deterministic RNG differential frame playback routed through Route C LUT overlay
        if (transition.RngPlayback is { } rngSpec && StepWorldRngTransition(transition, rngSpec, acknowledge, onAcknowledged))
            return;

        // The resident palette sync already drives this exact red fade, including the handoff
        // from a private battle. Never start a second clock or acknowledge an earlier fade.
        if (transition.ScreenTransition is { Kind: ScreenTransitionKind.FadeToRed } red && worldCompositor is not null)
        {
            deadline = 0;
            driver = null;
            if (!ReferenceEquals(worldAppliedFadeToRedSpec, red) || worldFadeToRedSession is not { IsCompleted: true })
                return;
            _ = acknowledge(transition.Id);
            onAcknowledged?.Invoke();
            return;
        }

        // Scene-driven fades still run on the world clock without a compositor.
        if (transition.SceneFrameCount > 0 && worldCompositor is null) return;

        // Unified M9-1 / M9-4 ScreenTransitionSession -> Route C 256x1 LUT & 16-level 6-phase interlaced fade pipeline
        if (transition.ScreenTransition is { } spec && worldCompositor is not null)
        {
            deadline = 0;
            if (driver is null || driver.TransitionId != transition.Id)
            {
                if (spec.RequiresBackupBeforeStart)
                {
                    worldCompositor.BackupScreen();
                    RenderWorldScene(clearRestoreOverlay: true);
                }
                else if (transition.Kind == "redraw" || spec.Kind == ScreenTransitionKind.FadeIn)
                {
                    RenderWorldScene(clearRestoreOverlay: true);
                }

                worldCompositor.SetRedFadeRemap(false);
                var sourceRgb = worldCompositor.Palette.CopyActivePalette();
                var targetRgb = LoadWorldPaletteRgbOrDefault(spec.PaletteId, spec.TargetNightPalette);
                var session = ScreenTransitionSession.Start(spec, sourceRgb, targetRgb);
                driver = new WorldTransitionDriver(transition.Id, session, now);

                if (spec.Kind is ScreenTransitionKind.FadeScene or ScreenTransitionKind.FadeToScene)
                {
                    worldCompositor.SetFadeStep(0);
                }
                else
                {
                    worldCompositor.ClearRestoreOverlay();
                    worldCompositor.Palette.SetPalette(session.CurrentPalette);
                    SyncWorldPaletteColorsFromLut();
                }
                if (transition.SceneFramesCompleted == 0) return;
            }

            // Follow the actual PAL_GameUpdate frames, including late ticks and nested calls.
            // A second wall clock can finish the fade before the last auto instruction runs.
            int deltaMs = spec.RequiresSceneUpdatePerStep
                ? (transition.SceneFramesCompleted - driver.Session.CurrentStep) * spec.StepIntervalMs
                : Math.Max(0, unchecked((int)(now - driver.LastTickMs)));
            driver.LastTickMs = now;
            var step = driver.Session.Advance(deltaMs);

            if (step.PaletteChanged)
            {
                worldCompositor.Palette.SetPalette(driver.Session.CurrentPalette);
                SyncWorldPaletteColorsFromLut();
            }

            if (spec.Kind is ScreenTransitionKind.FadeScene or ScreenTransitionKind.FadeToScene)
            {
                worldCompositor.SetFadeStep(Math.Clamp(driver.Session.CurrentStep, 0, 71));
            }

            if (!step.Completed) return;
            if (spec.RequiresSceneUpdatePerStep)
            {
                // The normal changed-world draw presents the actors and LUT together. Core
                // holds the final frame until the next scene tick and resumes the script.
                worldAppliedPaletteId = spec.PaletteId;
                worldAppliedNightPalette = spec.TargetNightPalette;
                return;
            }

            if (spec.Kind is ScreenTransitionKind.FadeScene or ScreenTransitionKind.FadeToScene)
                worldCompositor.SetFadeStep(-1);

            worldAppliedPaletteId = spec.PaletteId;
            worldAppliedNightPalette = spec.TargetNightPalette;
            SyncWorldPaletteColorsFromLut();
            driver = null;
            _ = acknowledge(transition.Id);
            onAcknowledged?.Invoke();
            return;
        }

        // 0x0005 only delays after PAL_MakeScene. The RNG path just restores its pixels.
        driver = null;
        if (transition.RestoreRngBackup)
        {
            deadline = 0;
            if (dynamicSession is not null)
                worldCutscenePlayer?.PresentCanvas(dynamicSession.World.CutsceneCanvas);
            _ = acknowledge(transition.Id);
            onAcknowledged?.Invoke();
            return;
        }

        // Non-screen transitions (delay / redraw)
        if (deadline == 0)
        {
            int delay = transition.Kind switch
            {
                "fadeToRed" => transition.ScreenTransition!.TotalDurationMs,
                "delay" => Math.Max(1, transition.Parameter),
                "redraw" => Math.Max(60, transition.Parameter),
                _ => 60,
            };
            deadline = unchecked(now + (uint)delay);
            if (deadline == 0) deadline = 1;
            RenderWorldScene(clearRestoreOverlay: transition.Kind == "redraw");
            return;
        }
        if (unchecked((int)(now - deadline)) < 0) return;
        deadline = 0;
        _ = acknowledge(transition.Id);
        onAcknowledged?.Invoke();
    }

    private bool DrainWorldScreenBufferOperations(DynamicEventWorld world)
    {
        if (worldCompositor is null) return false;
        var ops = world.DrainScreenBufferOperations();
        if (ops.Count == 0) return false;

        bool restored = false;
        foreach (var op in ops)
        {
            if (op.Revision <= worldPresentedScreenBufferRevision) continue;
            worldPresentedScreenBufferRevision = op.Revision;
            switch (op.Kind)
            {
                case ScreenBufferOperationKind.Backup:
                    RenderWorldScene(clearRestoreOverlay: false);
                    worldCompositor.BackupScreen();
                    break;
                case ScreenBufferOperationKind.Restore:
                    worldCompositor.RestoreScreen();
                    restored = true;
                    break;
            }
        }
        return restored;
    }

    private void StepWorldWaveAndShake(DynamicEventWorld world, bool sceneChanged)
    {
        if (worldCompositor is null) return;

        // 0x0071 PAL_ApplyWave: background-only cyclic horizontal displacement
        if (world.ScreenWave == 0 && world.ScreenWaveProgression == 0)
        {
            if (worldWaveActive || worldCompositor.WaveLevel != 0)
            {
                worldCompositor.SetWave(0, 0);
                worldWaveActive = false;
            }
        }
        else
        {
            uint now = unchecked((uint)Time.GetTicksMsec());
            if (!worldWaveActive || sceneChanged || unchecked((int)(now - worldWaveLastTickMs)) >= 100)
            {
                var wave = world.StepScreenWave();
                worldCompositor.SetWave(wave.Level, wave.Phase);
                worldWaveActive = wave.Active;
                worldWaveLastTickMs = now;
            }
        }

        // 0x0035 VIDEO_ShakeScreen: full-screen vertical offset with black letterbox fill
        SyncShakeRequest(world);
        int due = shakeClock.TakeSteps(unchecked((uint)Time.GetTicksMsec()), world.ShakeTime);
        for (int i = 0; i < due; i++) world.StepScreenShake();
        int offset = ScreenAnimationRules.ShakeOffset(world.ShakeTime, world.ShakeLevel);
        if (worldCompositor.ShakeOffsetY != offset) worldCompositor.SetShakeOffsetY(offset);
    }

    private void SyncShakeRequest(DynamicEventWorld world)
    {
        if (appliedShakeRevision == world.ShakeRevision && world.ShakeTime != 0) return;
        appliedShakeRevision = world.ShakeRevision;
        shakeClock.Reset();
    }

    private PaletteRgb[] LoadWorldPaletteRgbOrDefault(int paletteId, bool night)
    {
        var manifest = worldManifest!;
        int effectiveId = (manifest.Manifest.PaletteUris != null && manifest.Manifest.PaletteUris.ContainsKey(paletteId))
            || (night && manifest.Manifest.NightPaletteUris != null && manifest.Manifest.NightPaletteUris.ContainsKey(paletteId))
            ? paletteId
            : manifest.Manifest.DefaultPaletteId;
        return manifest.LoadPaletteRgb(effectiveId, night);
    }

    private void SyncWorldPaletteColorsFromLut()
    {
        if (worldCompositor is null) return;
        worldPalette = worldCompositor.Palette.CopyActiveColors();
        dynamicPalette = worldPalette;
    }

    private bool SyncWorldPlayerSprites(DynamicEventWorld world)
    {
        if (world.PendingPlayerSpriteReload)
        {
            foreach (int roleId in world.PartyRoles)
            {
                int sid = ResolveRoleSpriteId(worldManifest!, world, roleId);
                if (sid > 0)
                {
                    _ = worldManifest!.EnsureResidentSprite(sid, out var palSprite);
                    worldActiveScene!.RegisterResidentSprite(palSprite);
                }
            }
            foreach (int followerSid in world.Followers)
            {
                if (followerSid > 0)
                {
                    _ = worldManifest!.EnsureResidentSprite(followerSid, out var palSprite);
                    worldActiveScene!.RegisterResidentSprite(palSprite);
                }
            }
            return world.AcknowledgePlayerSpriteReload();
        }
        return false;
    }

    private bool SyncWorldResidentSpritesAndPalette()
    {
        var world = dynamicSession!.World;
        bool visualChanged = SyncWorldPlayerSprites(world);

        // A parked menu owns its request until the script returns, even across 0075.
        // Keep the version outstanding so a new member can be bound after the receipt.
        if (world.PartyCompositionVersion != worldAppliedPartyCompositionVersion && worldMenuScript is null)
        {
            worldAppliedPartyCompositionVersion = world.PartyCompositionVersion;
            bool resumed = menu is { Mode: ExplorationMenuMode.ItemTargets or ExplorationMenuMode.MagicTargets
                or ExplorationMenuMode.MagicCasters or ExplorationMenuMode.MagicList }
                && world.PartyRoles.SequenceEqual(menu.Party.Select(member => member.RoleId));
            if (!resumed && roleLiveState is not null && worldEquipment is not null && worldPoisons is not null && worldInventory is not null)
            {
                FreeWorldMenuView();
                menu = BuildWorldMenu(world.PartyRoles, roleLiveState, worldEquipment, worldPoisons, worldInventory);
                lastAppliedMenuSettingsRevision = 0;
            }
            visualChanged = true;
        }

        // 0x0053/0x0054 select a future palette; only an explicit apply or fade changes the LUT.
        // 0x008B setPalette: immediate day-half palette apply when !NeedToFadeIn (non-persistent)
        if (world.PendingPaletteApply is { } paletteReq && worldCompositor is not null)
        {
            ApplyWorldPaletteNow(paletteReq.PaletteId, paletteReq.NightPalette);
            world.AcknowledgePaletteApply(paletteReq.Revision);
        }

        // scene.c PAL_MakeScene (503-508) also runs inside 0x0009. Its last frame may already
        // have resumed the script onto a blocking opcode, without returning to exploration.
        bool entryFrameDrawn = worldSceneEntryWait is { } entry && entry.Request.FramesRemaining < entry.FramesRemaining;
        if (entryFrameDrawn) worldSceneEntryWait = null;
        bool exploring = dynamicSession is { Phase: DynamicEventPhase.Exploring, Trigger: null, PendingTrigger: null };
        if (worldCompositor is not null
            && world.NeedToFadeIn
            && (exploring || entryFrameDrawn)
            && !world.EnteringScene
            && worldTriggerTransition is null
            && worldAutoTransition is null
            && dynamicSession.PendingAutoTransition is null
            && worldMenuScript is null && worldMenuTransition is null
            && worldFadeToRedSession is not { IsCompleted: false }
            && ReferenceEquals(world.LastFadeToRedSpec, worldAppliedFadeToRedSpec)
            && world.ConsumeNeedToFadeIn())
        {
            var rgb = LoadWorldPaletteRgbOrDefault(world.PaletteId, world.NightPalette);
            var spec = ScreenTransitionSpec.FadeIn(1, world.PaletteId, world.NightPalette);
            var session = ScreenTransitionSession.Start(spec, targetPalette: rgb);
            worldSceneFadeIn = new(Guid.Empty, session, unchecked((uint)Time.GetTicksMsec()));
            worldCompositor.SetRedFadeRemap(false);
            worldCompositor.Palette.SetPalette(session.CurrentPalette);
            SyncWorldPaletteColorsFromLut();
            worldAppliedPaletteId = world.PaletteId;
            worldAppliedNightPalette = world.NightPalette;
        }

        // 0x004F fadeToRed explicit-time progression on Route C LUT
        if (worldCompositor is not null && world.LastFadeToRedSpec is { } fadeToRedSpec)
        {
            uint now = unchecked((uint)Time.GetTicksMsec());
            if (!ReferenceEquals(fadeToRedSpec, worldAppliedFadeToRedSpec))
            {
                worldAppliedFadeToRedSpec = fadeToRedSpec;
                if (worldCutscenePlayer is { IsOverlayVisible: true } && !worldCompositor.IsShowingBackup)
                    worldCutscenePlayer.PresentCanvas(world.CutsceneCanvas);
                else worldCompositor.SetRedFadeRemap(true);
                var currentRgb = worldCompositor.Palette.CopyActivePalette();
                worldFadeToRedSession = ScreenTransitionSession.Start(fadeToRedSpec, currentRgb, currentRgb);
                worldFadeToRedLastTickMs = now;
            }
            else if (worldFadeToRedSession is { IsCompleted: false } redSession)
            {
                int deltaMs = Math.Max(0, unchecked((int)(now - worldFadeToRedLastTickMs)));
                worldFadeToRedLastTickMs = now;
                var step = redSession.Advance(deltaMs);
                if (step.PaletteChanged)
                {
                    worldCompositor.Palette.SetPalette(redSession.CurrentPalette);
                    SyncWorldPaletteColorsFromLut();
                }
            }
        }

        return visualChanged;
    }

    private void RenderWorldScene(bool clearRestoreOverlay = true)
    {
        if (worldManifest is null || worldActiveScene is null || dynamicSession is null || mapScene is null) return;
        // Redraw and fade can submit a plan before the normal end-of-update sync.
        SyncWorldPlayerSprites(dynamicSession.World);
        var plan = BuildWorldRenderPlan(worldManifest, worldActiveScene, dynamicSession,
            dynamicSession.MovementMode == ExplorationMovementMode.Smooth ? WorldRenderPlan : null);
        WorldRenderPlan = plan;
        if (worldCompositor is not null)
        {
            if (clearRestoreOverlay)
                worldCompositor.ClearRestoreOverlay();
            worldCompositor.SubmitScenePlan(plan, worldActiveScene.IndexedTextureFor);
        }
        else
        {
            mapScene.UpdateScene(plan);
        }
    }

    private static StaticScenePlan BuildWorldRenderPlan(
        NativeWorldManifest manifest, ActiveSceneScope scope, DynamicEventSession session,
        StaticScenePlan? previousPlan = null)
    {
        // During a free step the world already publishes an immutable object snapshot after each tick.
        // Recheck visibility and cover against the sampled camera, not the committed grid position.
        var rules = session.IsStepping && session.World.ActiveRules is { } active ? active
            : scope.Rules.WithObjects(session.World.Objects.Select(DynamicEventSession.ObjectView));
        uint now = unchecked((uint)Time.GetTicksMsec());
        return BuildWorldRenderPlanFor(manifest, rules, session.World, session.SampleLeader(now),
            session.IsStepping, previousPlan, session.SamplePartyMembers(now));
    }

    private static StaticScenePlan BuildWorldRenderPlanFor(
        NativeWorldManifest manifest, StaticSceneRules rules, DynamicEventWorld world, StaticLeader leader,
        bool stepping = false, StaticScenePlan? previousPlan = null, IReadOnlyList<PartyMemberPose>? members = null)
    {
        // Resolve leader sprite override (0x0065) if set
        int leaderRoleId = world.PartyRoles.Count > 0 ? world.PartyRoles[0] : 0;
        int leaderSpriteId = ResolveRoleSpriteId(manifest, world, leaderRoleId, leader.Sprite.SpriteId);
        var leaderSprite = manifest.ResidentSceneSprites.TryGetValue(leaderSpriteId, out var resolvedLeaderSprite)
            ? resolvedLeaderSprite : leader.Sprite;
        var effectiveLeader = leader with { Sprite = leaderSprite };
        int leaderWalkFrames = manifest.RoleWalkFrames.TryGetValue(leaderRoleId, out int lwf) && lwf > 0
            ? lwf
            : (leader.WalkFramesWord == 0 ? 3 : leader.WalkFramesWord);
        int leaderFrame = world.ResolvePartyMemberFrame(0, effectiveLeader.GestureFrame(leaderWalkFrames, stepping || world.IsPartyWalking));
        if (!leaderSprite.Frames.ContainsKey(leaderFrame))
            leaderFrame = leaderSprite.Frames.Keys.Min();

        var extraActors = new List<PartyRenderActor>();
        members ??= world.PartyMemberPoses;
        if (members.Count > 0)
        {
            foreach (var pose in members)
            {
                if (!pose.IsFollower)
                {
                    int sid = ResolveRoleSpriteId(manifest, world, pose.RoleOrSpriteId);
                    if (sid <= 0 || !manifest.ResidentSceneSprites.TryGetValue(sid, out var sprite)) continue;
                    int walkFrames = manifest.RoleWalkFrames.TryGetValue(pose.RoleOrSpriteId, out int wf) && wf > 0 ? wf : 3;
                    int step = walkFrames == 4 ? pose.StepFrame4 : pose.StepFrame3;
                    int frameIdx = world.ResolvePartyMemberFrame(pose.PartyIndex, pose.Direction * walkFrames + step);
                    if (!sprite.Frames.ContainsKey(frameIdx)) frameIdx = sprite.Frames.Keys.Min();
                    extraActors.Add(new PartyRenderActor(sid, sprite, (short)pose.X, (short)pose.Y, pose.Direction, leader.Layer, frameIdx));
                }
                else
                {
                    int followerSid = pose.RoleOrSpriteId;
                    if (followerSid <= 0 || !manifest.ResidentSceneSprites.TryGetValue(followerSid, out var sprite)) continue;
                    int frameIdx = world.ResolvePartyMemberFrame(pose.PartyIndex, pose.Direction * 3 + pose.StepFrame3);
                    if (!sprite.Frames.ContainsKey(frameIdx)) frameIdx = sprite.Frames.Keys.Min();
                    extraActors.Add(new PartyRenderActor(followerSid, sprite, (short)pose.X, (short)pose.Y, pose.Direction, leader.Layer, frameIdx));
                }
            }
        }
        else
        {
            // Fallback before first gesture update (e.g. initial frame before any walk or 0x0075/0x0046)
            for (int i = 1; i < world.PartyRoles.Count; i++)
            {
                int roleId = world.PartyRoles[i];
                int sid = ResolveRoleSpriteId(manifest, world, roleId);
                if (sid <= 0 || !manifest.ResidentSceneSprites.TryGetValue(sid, out var sprite)) continue;
                var trail = world.PartyTrail.Count > 1 ? world.PartyTrail[1] : new PartyTrailSlot(leader.X, leader.Y, leader.Direction);
                int walkFrames = manifest.RoleWalkFrames.TryGetValue(roleId, out int wf) && wf > 0 ? wf : 3;
                int frameIdx = world.ResolvePartyMemberFrame(i, trail.Direction * walkFrames);
                if (!sprite.Frames.ContainsKey(frameIdx)) frameIdx = sprite.Frames.Keys.Min();
                extraActors.Add(new PartyRenderActor(sid, sprite, (short)trail.X, (short)trail.Y, trail.Direction, leader.Layer, frameIdx));
            }
            for (int fi = 0; fi < world.Followers.Count; fi++)
            {
                int followerSid = world.Followers[fi];
                if (followerSid <= 0 || !manifest.ResidentSceneSprites.TryGetValue(followerSid, out var sprite)) continue;
                int slotIdx = Math.Min(3 + fi, world.PartyTrail.Count - 1);
                var trail = slotIdx >= 0 ? world.PartyTrail[slotIdx] : new PartyTrailSlot(leader.X, leader.Y, leader.Direction);
                int frameIdx = world.ResolvePartyMemberFrame(world.PartyRoles.Count + fi, trail.Direction * 3);
                if (!sprite.Frames.ContainsKey(frameIdx)) frameIdx = sprite.Frames.Keys.Min();
                extraActors.Add(new PartyRenderActor(followerSid, sprite, (short)trail.X, (short)trail.Y, trail.Direction, leader.Layer, frameIdx));
            }
        }

        return rules.BuildPlan(effectiveLeader, leaderFrame, extraActors, world.PartyOffsetX, world.PartyOffsetY, previousPlan);
    }

    private bool WorldMenuOpenableState() =>
        worldManifest is not null && menu is { Mode: ExplorationMenuMode.Closed }
        && !WorldLoadFailureTerminal && worldSceneFadeIn is null
        && !WorldBattleActive
        && shop is not { Mode: not ExplorationShopMode.Closed }
        && dynamicSession is { BlocksSceneUpdates: false, IsStepping: false, Trigger: null, PendingTrigger: null }
        && dynamicSession.World is { PendingSceneChange: null, PendingMapReload: null, EnteringScene: false };

    private void ApplyWorldMenuInput(bool menuOpenPressed)
    {
        if (worldManifest is null || menu is null) return;
        try
        {
            if (menu.Mode == ExplorationMenuMode.Closed)
            {
                if (menuOpenPressed && WorldMenuOpenableState())
                {
                    ClearHeldExplorationDirections();
                    menu.Open();
                    EnsureWorldMenuView();
                    PresentWorldMenu();
                    MainLog.WorldMenuOpened(logger);
                }
            }
            else
            {
                if (menu.Mode == ExplorationMenuMode.ItemScript)
                {
                    AdvanceWorldItemUse();
                }
                else if (menu.Mode is ExplorationMenuMode.MagicOnUse or ExplorationMenuMode.MagicOnSuccess)
                {
                    AdvanceWorldMagicCast();
                }
                else
                {
                    // A fresh edge resets the repeat delay even if release + re-press
                    // both arrived between updates. Never carry a hold into a new layer.
                    ulong now = Time.GetTicksMsec();
                    if (ApplyDirectTouchToMenu())
                    {
                        menu.UpdateNavigationRepeat(null, now);
                        logicalInput.ClearHeldNavigation();
                    }
                    else if (menu.PendingSave is null && menu.PendingLoad is null
                        && logicalInput.ConsumeMenuAction() is { } key)
                    {
                        menu.UpdateNavigationRepeat(null, now);
                        var before = menu.Mode;
                        menu.Press(key);
                        if (menu.Mode != before) logicalInput.ClearHeldNavigation();
                    }
                    menu.UpdateNavigationRepeat(LogicalInputState.ToMenuKey(logicalInput.HeldNavigation), now);

                    if (menu.SystemSettingsRevision != lastAppliedMenuSettingsRevision)
                    {
                        lastAppliedMenuSettingsRevision = menu.SystemSettingsRevision;
                        DesktopSettings updated = ApplyMenuAudioSettings(desktopSettings, menu.SystemAudioSettings);
                        if (menu.MovementMode != EffectiveMovementMode)
                            updated = updated with { MovementMode = menu.MovementMode };
                        DesktopSettingsWriteResult write = UpdateDesktopSettings(updated);
                        if (write.Published)
                            MainLog.DesktopSettingsSaved(logger, updated.MasterVolumePercent, updated.BgmVolumePercent, updated.SfxVolumePercent, updated.MusicMuted, updated.SoundMuted);
                        else
                            MainLog.DesktopSettingsSaveFailed(logger, write.Reason ?? "unknown");
                    }

                    if (menu.PendingReturnToTitle)
                    {
                        menu.AcknowledgeReturnToTitle();
                        ReturnWorldToTitleMenu();
                        return;
                    }

                    if (menu.PendingQuitGame)
                    {
                        menu.AcknowledgeQuitGame();
                        MainLog.QuitRequestedFromMenu(logger, "system-menu");
                        QuitRequested?.Invoke();
                    }

                    if (menu.Mode == ExplorationMenuMode.ItemScript)
                        AdvanceWorldItemUse();
                    else if (menu.Mode is ExplorationMenuMode.MagicOnUse or ExplorationMenuMode.MagicOnSuccess)
                        AdvanceWorldMagicCast();
                    else if (menu.PendingSave is { } saveReq)
                        CompleteWorldSave(saveReq);
                    else if (menu.PendingLoad is { } loadReq)
                        CompleteWorldLoad(loadReq);
                }

                if (menu is null || menu.Mode == ExplorationMenuMode.Closed)
                {
                    FreeWorldMenuView();
                    MainLog.WorldMenuClosed(logger);
                }
                else
                {
                    EnsureWorldMenuView();
                    PresentWorldMenu();
                }
            }
        }
        catch (InvalidDataException error) { Fail($"World menu failed: {error.Message}"); }
        finally
        {
            logicalInput.ClearEdges();
        }
    }

    private void EnsureWorldMenuView()
    {
        if (dynamicFont is null || worldPalette is null) return;
        if (menuView is not null && GodotObject.IsInstanceValid(menuView)) return;
        menuView = new PalMenuView(worldUiLutContext!) { ZIndex = 150 };
        menuView.BindResources(
            worldUiSpriteSheet,
            statusFbp0: worldCutsceneManifest?.LoadFbpImage(0),
            equipFbp1: worldCutsceneManifest?.LoadFbpImage(1),
            portraits: dynamicPortraits,
            objectTable: worldManifest?.ObjectTable);
        AddGameCanvasChild(menuView);
        if (Display is not null && GodotObject.IsInstanceValid(Display))
            MoveGameCanvasChildToFront(Display);
        if (worldConfirmDialogView is not null && GodotObject.IsInstanceValid(worldConfirmDialogView))
            MoveGameCanvasChildToFront(worldConfirmDialogView);
    }

    private string WorldPortraitUri(int id) => $"{configuration!.WorldDialogueDirectory}/Portrait-{id:D3}.res";

    private PalDialogueIndexedImage? ResolveDialoguePortrait(int id) => id == 0 ? null :
        ResolveWorldPortrait(id) ?? throw new InvalidDataException(NativeContentDependencies.WithRebuildHint(
            $"missing bound dialogue portrait {id}. Expected {WorldPortraitUri(id)}."));

    private PalDialogueIndexedImage? ResolveWorldPortrait(int id)
    {
        if (dynamicPortraits is null) return null;
        if (dynamicPortraits.TryGetValue(id, out var portrait)) return portrait;
        if (!worldPortraitIds.Contains(id))
        {
            // Only an explicitly configured synthetic root may have loose files omitted
            // from the mounted index. Do not let a case-insensitive lookup supply an alias.
            if (configuration is null || configuration.AssetRootUri == GameSceneConfiguration.DefaultAssetRootUri)
                return null;
            string name = $"Portrait-{id:D3}.res";
            var loose = DirAccess.Open(ProjectSettings.GlobalizePath(configuration.WorldDialogueDirectory));
            if (loose is null || !loose.GetFiles().Any(file => file == name || file == name + ".remap")) return null;
        }
        string uri = WorldPortraitUri(id);
        NativeContentDependencies.RequireResource(uri, "unavailable bound portrait");
        if (ResourceLoader.Load(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) is not PalDialogueIndexedImage image)
            throw new InvalidDataException(NativeContentDependencies.WithRebuildHint($"{uri}: expected a dialogue portrait."));
        try { image.Validate(); }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException(NativeContentDependencies.WithRebuildHint($"{uri}: {error.Message}"), error);
        }
        dynamicPortraits.Add(id, image);
        return image;
    }

    private int ReadSlotSavedTimes(int slot)
    {
        try
        {
            var bytes = storySaveStorage?.ReadSlot(slot);
            return bytes is null || worldManifest is null ? 0 : PlayerSaveJson.Decode(bytes, worldManifest.SaveContentIdentity).SavedTimes;
        }
        catch (InvalidDataException) { return 0; }
    }

    private int[] ReadWorldSlotSavedTimes() => Enumerable.Range(PlayerSaveContract.FirstSlot, PlayerSaveContract.SaveSlotCount)
        .Select(ReadSlotSavedTimes).ToArray();

    private string ResolveSlotLabel(int index)
    {
        const int firstSlotWord = 43; // ui.h LOADMENU_LABEL_SLOT_FIRST
        if (worldCampaign is not null && worldCampaign.Words.TryGetValue(firstSlotWord + index, out var label)
            && !string.IsNullOrWhiteSpace(label)) return label;
        return SelectedLanguage == "en" ? $"Slot {index + PlayerSaveContract.FirstSlot}" : PalTitleMenuOverlay.DefaultSlotLabels[index];
    }

    private void PresentWorldMenu()
    {
        if (menuView is null || !GodotObject.IsInstanceValid(menuView)
            || menu is null || dynamicFont is null || worldPalette is null)
            return;
        // Resolve one selected object for both the BALL preview and read-only description.
        // A disabled row is still inspectable; do not load the entire bag on every frame.
        int previewId = 0;
        if (menu.Mode is ExplorationMenuMode.Items or ExplorationMenuMode.ItemScript)
        {
            var rows = menu.ItemsView();
            if (rows.Count > 0) previewId = rows[Math.Min(menu.SelectedEquipItem, rows.Count - 1)].ObjectId;
        }
        else if (menu.Mode == ExplorationMenuMode.EquipItems)
        {
            var rows = menu.EquipItemsView();
            if (rows.Count > 0) previewId = rows[Math.Min(menu.SelectedEquipItem, rows.Count - 1)].ObjectId;
        }
        IReadOnlyDictionary<int, PalSprite>? bitmaps = null;
        if (worldCampaign is { ItemBitmapsDirectory: not null })
        {
            if (previewId > 0)
                bitmaps = worldCampaign.LoadItemBitmapsForObjects([previewId]);
            else if (menu.Mode == ExplorationMenuMode.ItemTargets && menu.ItemSelection > 0)
                bitmaps = worldCampaign.LoadItemBitmapsForObjects([menu.ItemSelection]);
            else if (menu.Mode == ExplorationMenuMode.Status)
                bitmaps = worldCampaign.LoadItemBitmapsForObjects(menu.StatusView().Equipment.Select(e => e.ObjectId));
            else if (menu.Mode == ExplorationMenuMode.EquipRoles)
                bitmaps = worldCampaign.LoadItemBitmapsForObjects([menu.EquipSelection]);
        }

        IReadOnlyList<string>? descLines = ResolveWorldMenuScriptDesc(previewId);
        int? statusPortraitId = menu.Mode == ExplorationMenuMode.Status && dynamicSession is not null
            ? ResolveStatusPortraitId(menu.StatusMemberIndex)
            : null;
        if (statusPortraitId is int id) ResolveWorldPortrait(id);
        uint nowMs = (uint)Math.Max(0, Time.GetTicksMsec());
        // Refresh on entry and save confirmation, not on every cursor blink.
        if (menu.Mode == ExplorationMenuMode.SystemMenu)
        {
            worldSlotSavedTimes ??= ReadWorldSlotSavedTimes();
            worldSlotLabels ??= Enumerable.Range(0, PlayerSaveContract.SaveSlotCount).Select(ResolveSlotLabel).ToArray();
        }
        else worldSlotSavedTimes = null;
        menuView.Present(menu, dynamicFont, worldPalette, bitmaps, descLines, nowMs, statusPortraitId,
            saveSlotTimes: worldSlotSavedTimes, cash: worldCash?.Cash ?? 0,
            cashLabel: worldCampaign?.Words[ExplorationShopSession.CashWord] ?? "CASH", saveSlotLabels: worldSlotLabels);
        menuView.Visible = true;
    }

    private IReadOnlyList<string>? ResolveWorldMenuScriptDesc(int previewId)
    {
        if (menu is null || worldManifest is null || worldDialogueLanguage is null || dynamicSession is null)
            return null;
        int scriptDescAddress = 0;
        var overrides = dynamicSession.World.ObjectScripts;
        if (previewId > 0)
            scriptDescAddress = worldManifest.ObjectTable.GetScriptSlot(previewId, 3, overrides);
        else if (menu.Mode is ExplorationMenuMode.MagicList or ExplorationMenuMode.MagicOnUse or ExplorationMenuMode.MagicOnSuccess)
        {
            if (menu.SelectedMagic > 0)
                scriptDescAddress = worldManifest.ObjectTable.GetScriptSlot(menu.SelectedMagic, 2, overrides);
        }

        if (scriptDescAddress <= 0)
            return null;

        var lines = worldManifest.Events.EvaluateReadOnlyScriptDesc(
            scriptDescAddress,
            id => worldDialogueLanguage.TryResolvePlainText(id, out string text) ? text : null);
        return lines.Count > 0 ? lines : null;
    }

    private int? ResolveStatusPortraitId(int statusMemberIndex)
    {
        if (dynamicSession is null || roleLiveState is null)
            return null;
        var party = dynamicSession.World.PartyRoles;
        if (statusMemberIndex < 0 || statusMemberIndex >= party.Count)
            return null;
        int roleId = party[statusMemberIndex];
        return roleLiveState.Roles.TryGetValue(roleId, out var role) ? role.Avatar : null;
    }

    private void FreeWorldMenuView()
    {
        logicalInput.ClearHeldNavigation();
        worldSlotSavedTimes = null;
        worldSlotLabels = null;
        if (menuView is not null && GodotObject.IsInstanceValid(menuView))
        {
            menuView.GetParent()?.RemoveChild(menuView);
            menuView.Free();
        }
        menuView = null;
    }

    private void FreeWorldConfirmDialogView()
    {
        if (worldConfirmDialogView is not null && GodotObject.IsInstanceValid(worldConfirmDialogView))
        {
            worldConfirmDialogView.GetParent()?.RemoveChild(worldConfirmDialogView);
            worldConfirmDialogView.Free();
        }
        worldConfirmDialogView = null;
        worldUiLutContext?.Dispose();
        worldUiLutContext = null;
        worldUiSpriteSheet = null;
    }

    private int ResolveWorldItemOnUseScript(int objectId)
    {
        var world = dynamicSession!.World;
        int fromTable = worldManifest!.ObjectTable.GetScriptSlot(objectId, 0, world.ObjectScripts);
        if (fromTable != 0) return fromTable;
        if (world.ObjectScripts.TryGetValue((objectId, 0), out int overridden)) return overridden;
        return worldCampaign?.GetItemScriptOnUse(objectId) ?? 0;
    }

    private int ResolveWorldMagicScript(int objectId, int slotIndex)
    {
        var world = dynamicSession!.World;
        int fromTable = worldManifest!.ObjectTable.GetScriptSlot(objectId, slotIndex, world.ObjectScripts);
        if (fromTable != 0) return fromTable;
        if (world.ObjectScripts.TryGetValue((objectId, slotIndex), out int overridden)) return overridden;
        return slotIndex == 1
            ? worldCampaign?.GetMagicScriptOnUse(objectId) ?? 0
            : worldCampaign?.GetMagicScriptOnSuccess(objectId) ?? 0;
    }

    private void AdvanceWorldItemUse()
    {
        if (menu?.PendingItemUse is not { } request || dynamicSession is null) return;
        if (worldMenuScript is null || worldMenuScriptRequestId != request.Id)
        {
            int scriptAddress = ResolveWorldItemOnUseScript(request.ObjectId);
            worldMenuScript = dynamicSession.CreateScriptSession();
            worldMenuScriptRequestId = request.Id;
            worldMenuScriptEntryAddress = scriptAddress;
            worldMenuScriptUpdates.Reset(unchecked((uint)Time.GetTicksMsec() + 100));
            worldMenuTransitionDeadline = 0;
            worldMenuTransition = null;
            if (Display is not null) Display.ZIndex = 200;
            worldMenuScript.StartAtAddress(scriptAddress, request.TargetRoleId, request.Id);
        }

        StepWorldMenuScript(worldMenuScript);

        if (worldMenuScript is { Phase: TriggerScriptPhase.Completed } completed)
        {
            bool success = completed.ScriptSuccess;
            int returnEntry = completed.ReturnEntry;
            if (returnEntry != worldMenuScriptEntryAddress)
                dynamicSession.World.SetObjectScript(request.ObjectId, returnEntry, 0);
            ClearWorldMenuScript();
            menu.CompleteItemUse(request.Id, success);
            RenderWorldScene();
            MainLog.WorldItemUsed(logger, request.ObjectId, request.TargetRoleId, success);
        }
    }

    private void AdvanceWorldMagicCast()
    {
        if (menu is null || dynamicSession is null) return;

        if (menu.PendingMagicUse is { } cast)
        {
            if (worldMenuScript is null || worldMenuScriptRequestId != cast.Id)
            {
                int scriptAddress = ResolveWorldMagicScript(cast.ObjectId, slotIndex: 1);
                worldMenuScript = dynamicSession.CreateScriptSession();
                worldMenuScriptRequestId = cast.Id;
                worldMenuScriptEntryAddress = scriptAddress;
                worldMenuScriptUpdates.Reset(unchecked((uint)Time.GetTicksMsec() + 100));
                worldMenuTransitionDeadline = 0;
                worldMenuTransition = null;
                if (Display is not null) Display.ZIndex = 200;
                worldMenuScript.StartAtAddress(scriptAddress, cast.ApplyToAll ? 0 : cast.TargetRoleId, cast.Id);
            }

            StepWorldMenuScript(worldMenuScript);

            if (worldMenuScript is { Phase: TriggerScriptPhase.Completed } completed)
            {
                bool success = completed.ScriptSuccess;
                int returnEntry = completed.ReturnEntry;
                if (returnEntry != worldMenuScriptEntryAddress)
                    dynamicSession.World.SetObjectScript(cast.ObjectId, returnEntry, 1);
                ClearWorldMenuScript();
                menu.CompleteMagicUse(cast.Id, success);
                MainLog.WorldMagicOnUse(logger, cast.ObjectId, cast.ApplyToAll ? 0 : cast.TargetRoleId, success);
            }
        }

        if (menu.PendingMagicSuccess is { } after)
        {
            if (worldMenuScript is null || worldMenuScriptRequestId != after.Id)
            {
                int scriptAddress = ResolveWorldMagicScript(after.ObjectId, slotIndex: 0);
                worldMenuScript = dynamicSession.CreateScriptSession();
                worldMenuScriptRequestId = after.Id;
                worldMenuScriptEntryAddress = scriptAddress;
                worldMenuScriptUpdates.Reset(unchecked((uint)Time.GetTicksMsec() + 100));
                worldMenuTransitionDeadline = 0;
                worldMenuTransition = null;
                if (Display is not null) Display.ZIndex = 200;
                worldMenuScript.StartAtAddress(scriptAddress, after.ApplyToAll ? 0 : after.TargetRoleId, after.Id);
            }

            StepWorldMenuScript(worldMenuScript);

            if (worldMenuScript is { Phase: TriggerScriptPhase.Completed } completed)
            {
                bool success = completed.ScriptSuccess;
                int returnEntry = completed.ReturnEntry;
                if (returnEntry != worldMenuScriptEntryAddress)
                    dynamicSession.World.SetObjectScript(after.ObjectId, returnEntry, 0);
                ClearWorldMenuScript();
                menu.CompleteMagicSuccess(after.Id, success);
                RenderWorldScene();
                MainLog.WorldMagicOnSuccess(logger, after.ObjectId, success);
            }
        }
    }

    private void StepWorldMenuScript(TriggerScriptSession script)
    {
        uint now = unchecked((uint)Time.GetTicksMsec());
        bool changed = worldMenuScriptUpdates.TakeDue(now) && dynamicSession!.AdvanceMenuScriptTick(script, now);
        if (Display is not null) BindDynamicDisplay();
        var active = dynamicSession!.Trigger ?? script;
        CompleteWorldTransitionCore(
            active.PendingTransition,
            ref worldMenuTransitionDeadline,
            ref worldMenuTransition,
            active.AcknowledgeTransition,
            SyncWorldConfirmState);
        CompleteWorldAutoTransition();
        SyncWorldConfirmState();
        if (changed) RenderWorldScene();
    }

    private void ClearWorldMenuScript()
    {
        worldMenuScript = null;
        worldMenuScriptRequestId = Guid.Empty;
        worldMenuScriptEntryAddress = 0;
        worldMenuTransitionDeadline = 0;
        worldMenuTransition = null;
        if (Display is not null && GodotObject.IsInstanceValid(Display))
            Display.ZIndex = 0;
        SyncWorldConfirmState();
    }

    private void CompleteWorldSave(ExplorationMenuSaveRequest pending)
    {
        var gate = worldSaveGate!;
        var activity = new ExplorationSaveActivity(null, dynamicSession?.Trigger, Display?.Session, menu, dynamicSession);
        // uigame.c reads all five slots at confirmation, not just the loaded save.
        worldSlotSavedTimes = ReadWorldSlotSavedTimes();
        int highest = worldSlotSavedTimes.Max();
        // Until WORD rollover is decided, a full slot must not block lower-count sessions.
        int previous = highest == ushort.MaxValue ? worldSaveCount : highest;
        if (previous == ushort.MaxValue)
        {
            menu!.CompleteSave(pending.Id, succeeded: false);
            MainLog.WorldSaveRejected(logger, pending.Slot, "saved-times-overflow");
            return;
        }
        var outcome = gate.TryCapture(gate.CreateRequest(), activity, pending.Slot,
            previous + 1, worldManifest!.SaveContentIdentity);
        if (!outcome.Captured)
        {
            menu!.CompleteSave(pending.Id, succeeded: false);
            MainLog.WorldSaveRejected(logger, pending.Slot, outcome.Rejection.ToString());
            return;
        }
        var write = storySaveStorage!.WriteSlot(pending.Slot, PlayerSaveJson.EncodeToUtf8(outcome.Save!));
        if (!write.Published)
        {
            menu!.CompleteSave(pending.Id, succeeded: false);
            MainLog.WorldSaveFailed(logger, pending.Slot, write.Reason ?? "unknown");
            return;
        }
        worldSaveCount = outcome.Save!.SavedTimes;
        worldSlotSavedTimes[pending.Slot - PlayerSaveContract.FirstSlot] = worldSaveCount;
        CurrentRecoverySlot = pending.Slot;
        menu!.CompleteSave(pending.Id, succeeded: true);
        MainLog.WorldSaveCompleted(logger, pending.Slot, dynamicSession!.World.SceneId, worldSaveCount);
    }

    private void CompleteWorldLoad(ExplorationMenuLoadRequest pending)
    {
        byte[]? bytes;
        try { bytes = storySaveStorage!.ReadSlot(pending.Slot); }
        catch (InvalidDataException error) { EnterWorldLoadFailureTerminal(pending, error.Message); return; }
        if (bytes is null) { EnterWorldLoadFailureTerminal(pending, "slot-missing"); return; }

        PlayerSaveV2 save;
        try { save = PlayerSaveJson.Decode(bytes, worldManifest!.SaveContentIdentity); }
        catch (InvalidDataException error) { EnterWorldLoadFailureTerminal(pending, error.Message); return; }

        var oldMenu = menu!;
        try { CommitWorldLoadedSession(pending.Slot, save); }
        catch (InvalidDataException error) { EnterWorldLoadFailureTerminal(pending, error.Message); return; }
        oldMenu.CompleteLoad(pending.Id, succeeded: true);
    }

    private void EnterWorldLoadFailureTerminal(ExplorationMenuLoadRequest pending, string reason)
    {
        ClearHeldExplorationDirections();
        menu!.CompleteLoad(pending.Id, succeeded: false);
        WorldLoadFailureTerminal = true;
        WorldLoadFailure = reason;
        int recoverySlotKept = CurrentRecoverySlot is { } kept ? kept : 0;
        ProtocolOutput.WriteLine($"PAL_WORLD_LOAD_FAILED:slot={pending.Slot};reason={reason};terminal=closable;recoverySlotKept={recoverySlotKept}");
        MainLog.WorldLoadFailed(logger, pending.Slot, reason, recoverySlotKept);
    }

    private void CommitWorldLoadedSession(int slot, PlayerSaveV2 save)
    {
        var manifest = worldManifest!;
        var restoreContent = manifest.BuildSaveRestoreContent(worldCampaign?.BattleContent);
        var roles = PlayerSaveRestorePlan.Build(save, restoreContent, ActiveLoggerFactory);

        int targetSceneId = save.World.SceneId;
        if (!manifest.ScenesById.TryGetValue(targetSceneId, out var sceneRecord) || !sceneRecord.Selected)
            throw new InvalidDataException($"$.world.sceneId: scene {targetSceneId} is not in the prepared campaign manifest.");
        int effectiveMapId = save.World.SceneScripts.FirstOrDefault(r => r.SceneId == targetSceneId)?.MapId ?? sceneRecord.MapId;
        if (!manifest.ValidMapIds.Contains(effectiveMapId))
            throw new InvalidDataException($"$.world.sceneScripts.mapId: map {effectiveMapId} is not in the prepared map closure.");

        // Ensure follower & overridden party role sprites (0x0065) are loaded before building candidate scope
        foreach (int followerSid in save.World.Followers)
        {
            if (followerSid == 0) continue; // Empty first slot of 0x0098(0, second).
            if (!manifest.ValidFollowerSprites.Contains(followerSid))
                throw new InvalidDataException($"$.world.followers: follower sprite {followerSid} is not in the prepared follower closure.");
            _ = manifest.EnsureResidentSprite(followerSid, out _);
        }
        foreach (var role in save.Roles)
        {
            if (role.SpriteNum is > 0 and int roleSpriteId)
                _ = manifest.EnsureResidentSprite(roleSpriteId, out _);
        }

        var loadSwitchWatch = Stopwatch.StartNew();
        var restoredPaletteRgb = manifest.LoadPaletteRgb(manifest.Manifest.DefaultPaletteId, save.World.NightPalette);
        bool routeC = worldCompositor is not null;
        var candidateScope = ActiveSceneScope.Load(manifest, targetSceneId, effectiveMapId);
        candidateScope.MapScene.Visible = false;
        // Equipment replay can draw before a later item or auto-script validation rejects the load.
        var candidateRandom = worldRandom!.Fork();
        DynamicEventSession newSession;
        ExplorationMenuSession newMenu;
        StaticScenePlan restoredPlan;
        try
        {
            var leaderIdentity = dynamicSession!.World.Leader;
            var worldCandidate = PlayerSaveWorldRestorePlan.BuildCampaignWorld(
                save,
                new PlayerSaveCampaignRestoreContent(
                    manifest.Campaign,
                    candidateScope.Rules,
                    leaderIdentity,
                    manifest.ValidMapIds,
                    manifest.ValidFollowerSprites),
                roles,
                ActiveLoggerFactory);

            worldCandidate.World.AttachActiveSceneSprites(candidateScope.SceneSprites);
            var language = worldDialogueLanguage ?? new DialogueLanguagePackage(SelectedLanguage ?? "zh-Hans", []);
            TriggerScriptSession.UpdateAllEquipments(
                manifest.Events, language, manifest.ObjectTable, roles.Roles, roles.Equipment,
                roles.Inventory, roles.Poisons, worldCandidate.World, candidateRandom);
            newSession = CreateWorldDynamicSession(
                worldCandidate.World, candidateScope.Rules, manifest, language, candidateRandom,
                roles.Cash, roles.Inventory, roles.Equipment, roles.Poisons);

            restoredPlan = BuildWorldRenderPlan(manifest, candidateScope, newSession);
            ValidateIndexedPlanTextures(candidateScope, restoredPlan);
            newMenu = BuildWorldMenu(roles.PartyRoleIds, roles.Roles, roles.Equipment, roles.Poisons, roles.Inventory);
            // Equipment replay may have selected a different track than the one in the save.
            audioHost?.ValidateCandidateBgm(newSession.World.Audio);
        }
        catch (Exception error)
        {
            candidateRandom.Dispose();
            candidateScope.Dispose();
            // Equipment replay can change an object's pose after the initial restore plan passed.
            if (error is MissingSceneObjectFrameException)
                throw new InvalidDataException(error.Message, error);
            throw;
        }

        // Phase 2: atomic swap & deterministic unload of old ActiveSceneScope
        bool sceneChanged = worldActiveScene?.SceneId != candidateScope.SceneId;
        SwapActiveSceneScope(candidateScope);
        dynamicBoundDisplay = Guid.Empty;

        roleLiveState = roles.Roles;
        worldEquipment = roles.Equipment;
        worldPoisons = roles.Poisons;
        worldInventory = roles.Inventory;
        worldCash = roles.Cash;
        if (worldCompositor is not null)
        {
            worldCompositor.SetRedFadeRemap(false);
            worldCompositor.Palette.SetPalette(restoredPaletteRgb);
            worldCompositor.SetWave(0, 0);
            worldCompositor.SetShakeOffsetY(0);
            worldCompositor.SetFadeStep(-1);
            worldCompositor.SubmitScenePlan(restoredPlan, candidateScope.IndexedTextureFor);
            SyncWorldPaletteColorsFromLut();
        }
        else
        {
            worldPalette = PalIndexedTextureFactory.ToColors(restoredPaletteRgb);
        }
        worldAppliedPaletteId = manifest.Manifest.DefaultPaletteId;
        worldAppliedNightPalette = save.World.NightPalette;
        worldAppliedPartyCompositionVersion = newSession.World.PartyCompositionVersion;
        worldSceneFadeIn = null;
        worldSceneEntryWait = null;
        worldTriggerTransition = null;
        worldAutoTransition = null;
        worldFadeToRedSession = null;
        worldAppliedFadeToRedSpec = null;
        worldWaveActive = false;
        worldSaveGate = new ExplorationSaveGate(roles.Roles, roles.Inventory, roles.Cash, newSession.World, ActiveLoggerFactory);
        worldSaveCount = save.SavedTimes;
        CurrentRecoverySlot = slot;
        worldRandom.Dispose();
        worldRandom = candidateRandom;
        BindWorldSession(newSession);
        audioHost?.Bind(newSession.World.Audio, audioHost.Manifest);
        menu = newMenu;
        lastAppliedMenuSettingsRevision = 0;
        FreeWorldMenuView();
        ClearWorldMenuScript();
        WorldRenderPlan = restoredPlan;
        WorldLoadFailureTerminal = false;
        WorldLoadFailure = null;
        worldDrawn = false;
        worldConfirmRequestId = Guid.Empty;
        worldConfirmDialogView?.HideDialog();
        logicalInput.ReleaseAll();
        ResetWorldCampaignSessionState();
        if (sceneChanged)
        {
            WorldSceneSwitches++;
            loadSwitchWatch.Stop();
            LastSceneSwitchMs = loadSwitchWatch.Elapsed.TotalMilliseconds;
        }
        MainLog.WorldLoadCompleted(logger, slot, newSession.World.SceneId, candidateScope.MapId, worldSaveCount);
    }

    private ExplorationMenuSession BuildWorldMenu(
        IReadOnlyList<int> partyRoleIds,
        RoleLiveState roles,
        BattleEquipmentState equipment,
        PartyPoisonState poisons,
        InventoryLiveState? inventory = null)
    {
        var effectiveInventory = inventory ?? worldInventory ?? new InventoryLiveState([]);
        if (worldCampaign is null)
        {
            var fallbackEntries = new[]
            {
                new ExplorationMenuEntry(ExplorationMenuPage.Status, 1),
                new ExplorationMenuEntry(ExplorationMenuPage.System, 2),
            };
            var fallbackWords = new Dictionary<int, string>
            {
                [1] = "Status",
                [2] = "System",
                [ExplorationMenuSession.SaveItemWord] = "Save",
                [ExplorationMenuSession.LoadItemWord] = "Load",
            };
            var fallbackGrowth = new Dictionary<int, ClassicBattleGrowthData>();
            var fallbackMembers = new List<ExplorationMenuMember>();
            var fallbackLevelTable = Enumerable.Range(0, 100).Select(i => i * 100).ToArray();
            foreach (int roleId in partyRoleIds)
            {
                var r = roles.Roles[roleId];
                int nameWord = 1000 + roleId;
                fallbackWords[nameWord] = $"Role{roleId}";
                fallbackGrowth[roleId] = new ClassicBattleGrowthData(fallbackLevelTable, []);
                fallbackMembers.Add(new ExplorationMenuMember(roleId, nameWord, true, r.Attack, r.MagicPower, r.Defense, r.Dexterity, r.FleeRate));
            }
            return new ExplorationMenuSession(fallbackEntries, fallbackMembers, roles, equipment, fallbackGrowth, fallbackWords, poisons,
                systemSettings: ToMenuAudioSettings(desktopSettings),
                systemLabels: ResolveWorldSystemMenuLabels(), movementMode: EffectiveMovementMode);
        }

        var content = worldCampaign.BattleContent;
        var worldMagicMenu = worldCampaign.BuildMagicMenuContext(roles);
        var entries = new List<ExplorationMenuEntry>
        {
            new(ExplorationMenuPage.Status, ExplorationMenuSession.StatusEntryWord),
        };
        if (worldEquipMenu is { Count: > 0 })
            entries.Add(new(ExplorationMenuPage.Equipment, ExplorationMenuSession.EquipmentEntryWord));
        if (content.UseMenu.Count > 0)
            entries.Add(new(ExplorationMenuPage.Items, ExplorationMenuSession.ItemsEntryWord));
        if (worldMagicMenu.Count > 0)
            entries.Add(new(ExplorationMenuPage.Magic, ExplorationMenuSession.MagicEntryWord));
        entries.Add(new(ExplorationMenuPage.System, ExplorationMenuSession.SystemEntryWord));

        var words = new Dictionary<int, string>(worldCampaign.Words);
        var growth = new Dictionary<int, ClassicBattleGrowthData>(content.GrowthByRole);
        var defaultLevelTable = worldCampaign.Data.LevelUpExp is { Length: > 0 }
            ? worldCampaign.Data.LevelUpExp
            : Enumerable.Range(0, 100).Select(i => i * 100).ToArray();
        var members = new List<ExplorationMenuMember>(partyRoleIds.Count);
        foreach (int roleId in partyRoleIds)
        {
            var r = roles.Roles[roleId];
            int nameWord = worldCampaign.ResolveRoleNameWord(roleId);
            if (!words.ContainsKey(nameWord))
                words[nameWord] = $"Role{roleId}";
            if (!growth.ContainsKey(roleId))
                growth[roleId] = new ClassicBattleGrowthData(defaultLevelTable, []);
            foreach (int eqId in r.Equipment)
                if (eqId != 0 && !words.ContainsKey(eqId))
                    words[eqId] = $"Item{eqId}";
            foreach (int magicId in r.Magics)
                if (magicId != 0 && !words.ContainsKey(magicId))
                    words[magicId] = $"Magic{magicId}";
            foreach (var poisonSlot in poisons.Slots(roleId))
                if (poisonSlot.PoisonId != 0 && !words.ContainsKey(poisonSlot.PoisonId))
                    words[poisonSlot.PoisonId] = $"Poison{poisonSlot.PoisonId}";
            members.Add(new ExplorationMenuMember(roleId, nameWord, true, r.Attack, r.MagicPower, r.Defense, r.Dexterity, r.FleeRate));
        }

        return new ExplorationMenuSession(
            entries,
            members,
            roles,
            equipment,
            growth,
            words,
            poisons,
            equipMenu: worldEquipMenu is { Count: > 0 } ? worldEquipMenu : null,
            equipmentObjects: worldEquipMenu is { Count: > 0 } ? worldEquipmentObjects : null,
            inventory: effectiveInventory,
            useMenu: content.UseMenu.Count > 0 ? content.UseMenu : null,
            magicMenu: worldMagicMenu.Count > 0 ? worldMagicMenu : null,
            systemSettings: ToMenuAudioSettings(desktopSettings),
            systemLabels: ResolveWorldSystemMenuLabels(), movementMode: EffectiveMovementMode);
    }

    private ExplorationSystemMenuLabels ResolveWorldSystemMenuLabels() =>
        string.Equals(SelectedLanguage, "en", StringComparison.OrdinalIgnoreCase)
            ? ExplorationSystemMenuLabels.English
            : ExplorationSystemMenuLabels.Chinese;

    private void ReleaseWorld()
    {
        UnbindWorldMapReload();
        if (worldRendererSubscribed)
        {
            RenderingServer.FramePostDraw -= StartWorldAfterSceneDraw;
            worldRendererSubscribed = false;
        }
        UnbindWorldDialogueDisplay();
        FreeMobileDirectTouchOverlay();
        FreeWorldMenuView();
        FreeWorldConfirmDialogView();
        FreeMobileExplorationHud();
        FreeMobileOuterHud();
        FreeMobileOuterJoystickHud();
        FreeMobileSettingsPanel();
        FreeMobileExitConfirmDialog();
        ClearWorldMenuScript();
        worldEquipMenu = null;
        worldEquipmentObjects = null;
        ReleaseWorldCampaign();
        ReleaseWorldCutsceneAndTitle();
        if (worldActiveScene is not null)
        {
            worldActiveScene.Dispose();
            ActiveSceneDisposedCount++;
            worldActiveScene = null;
        }
        if (worldCompositor is not null && GodotObject.IsInstanceValid(worldCompositor))
        {
            worldCompositor.GetParent()?.RemoveChild(worldCompositor);
            worldCompositor.Free();
        }
        worldCompositor = null;
        ReleaseMobileViewportLayer();
        worldRandom?.Dispose();
        worldRandom = null;
        worldManifest = null;
        worldEquipment = null;
        worldPoisons = null;
        worldInventory = null;
        worldCash = null;
        worldSaveGate = null;
        worldDialogueLanguage = null;
        worldPortraitIds.Clear();
        dynamicPortraits = null;
        worldPalette = null;
        worldAppliedPaletteId = 0;
        worldAppliedNightPalette = false;
        worldAppliedPartyCompositionVersion = 0;
        worldDrawn = false;
        worldTransitionDeadline = 0;
        worldAutoTransitionDeadline = 0;
        worldTriggerTransition = null;
        worldAutoTransition = null;
        worldSceneFadeIn = null;
        worldSceneEntryWait = null;
        worldFadeToRedSession = null;
        worldAppliedFadeToRedSpec = null;
        worldWaveActive = false;
        worldWaveLastTickMs = 0;
        worldConfirmRequestId = Guid.Empty;
        logicalInput.ReleaseAll();
        desktopSettingsStorage = null;
        desktopSettings = DesktopSettings.Default;
        lastAppliedMenuSettingsRevision = 0;
        WorldRenderPlan = null;
    }

    private bool IsPureExplorationMode() =>
        dynamicSession is { Phase: DynamicEventPhase.Exploring, World.EnteringScene: false }
        && !WorldLoadFailureTerminal
        && worldTitleMenu is not { Phase: not TitleMenuPhase.Playing }
        && !WorldEndingActive
        && !WorldEndingStopped
        && worldLostReloadRequest is null
        && !WorldBattleActive
        && !IsShopOpen
        && !IsMenuOpen
        && worldSceneFadeIn is null
        && Display is not { IsActive: true }
        && !WorldConfirmDialogActive
        && !IsWorldRngPlaying
        && !IsWaitingForWorldAnyKey();

    private void SyncMobileExplorationHud()
    {
        if (mobileExplorationHud is null && mobileOuterJoystickHud is null)
            return;

        if (!IsPureExplorationMode())
        {
            mobileExplorationHud?.SyncState(false, null, 0, 0);
            mobileOuterJoystickHud?.SyncState(false);
            return;
        }

        SearchTargetCandidate? target = dynamicSession!.PeekSearchTarget();
        int cameraX = WorldRenderPlan?.CameraX ?? dynamicSession.World.ViewportX;
        int cameraY = WorldRenderPlan?.CameraY ?? dynamicSession.World.ViewportY;
        mobileExplorationHud?.BindFont(dynamicFont);
        mobileExplorationHud?.SyncState(true, target, cameraX, cameraY);
        mobileOuterJoystickHud?.SyncState(true);
    }

    private static bool IsFadeTransition(WorldTransitionDriver? driver) =>
        driver is { Session.IsCompleted: false }
        && driver.Session.Spec.Kind is ScreenTransitionKind.FadeOut
            or ScreenTransitionKind.FadeIn
            or ScreenTransitionKind.FadeScene
            or ScreenTransitionKind.SceneFade
            or ScreenTransitionKind.FadeToScene;

    /// <summary>True while a scene-transition fade frame is active (shared guard for #668 settings gear and #669 system back).</summary>
    public bool IsSceneTransitionFadeActive =>
        worldSceneFadeIn is { Session.IsCompleted: false }
        || dynamicSession?.World.PendingSceneChange is not null
        || IsFadeTransition(worldTriggerTransition)
        || IsFadeTransition(worldAutoTransition)
        || IsFadeTransition(worldMenuTransition);

    private void ReleaseAllMobileTouchState(bool releaseAllInputs)
    {
        mobileOuterHud?.ReleaseAllOwnedTouchSlots();
        mobileExplorationHud?.ReleaseAllOwnedTouchSlots();
        mobileOuterJoystickHud?.ReleaseAllOwnedTouchSlots();
        ClearPendingDirectTouchActions();
        pendingMobileBattleHudActions.Clear();
        if (releaseAllInputs)
        {
            logicalInput.ReleaseAll();
            dynamicSession?.ClearHeldDirections();
        }
        else
        {
            ClearHeldExplorationDirections();
            logicalInput.ReleaseSource(LogicalInputSource.Touch);
            logicalInput.ClearEdges();
        }
    }

    private void OpenMobileSettingsPanel()
    {
        if (!IsMobilePlatform || mobileSettingsPanel is null || isMobileSettingsOpen || IsSceneTransitionFadeActive)
            return;

        isMobileSettingsOpen = true;
        mobileSettingsPanel.BindFont(dynamicFont);
        mobileSettingsPanel.ApplySettings(desktopSettings);
        mobileSettingsPanel.SetPanelOpen(true);

        ReleaseAllMobileTouchState(releaseAllInputs: false);
        SyncSimulationHardPauseState();
    }

    private void CloseMobileSettingsPanel()
    {
        if (!isMobileSettingsOpen)
            return;

        isMobileSettingsOpen = false;
        mobileSettingsPanel?.SetPanelOpen(false);
        logicalInput.ClearEdges();
        SyncSimulationHardPauseState();
        if (!IsSimulationHardPaused)
        {
            SyncMobileExplorationHud();
            SyncMobileOuterHudContext();
        }
    }

    private void OnMobileSettingsPanelChanged(DesktopSettings updated)
    {
        LastMobileSettingsWriteResult = UpdateDesktopSettings(updated);
    }

    private void SyncSimulationHardPauseState()
    {
        bool paused = IsSimulationHardPaused;
        Display?.SetSimulationPaused(paused);
        worldCutscenePlayer?.SetVideoPaused(paused);

        if (!wasSimulationHardPaused && paused)
            hardPauseStartedMs = unchecked((uint)Time.GetTicksMsec());
        else if (wasSimulationHardPaused && !paused)
            ResetSimulationClocksAfterResume();

        wasSimulationHardPaused = paused;
    }

    private void ResetSimulationClocksAfterResume()
    {
        uint now = unchecked((uint)Time.GetTicksMsec());
        uint pausedDuration = hardPauseStartedMs != 0
            ? unchecked((uint)Math.Max(0, unchecked((int)(now - hardPauseStartedMs))))
            : 0u;
        hardPauseStartedMs = 0;

        worldTitleLastTickMs = now;
        worldRngLastTickMs = now;
        worldEndingLastTickMs = now;
        worldWaveLastTickMs = now;
        worldFadeToRedLastTickMs = now;
        if (worldSceneFadeIn is not null) worldSceneFadeIn.LastTickMs = now;
        if (worldTriggerTransition is not null) worldTriggerTransition.LastTickMs = now;
        if (worldAutoTransition is not null) worldAutoTransition.LastTickMs = now;
        if (worldMenuTransition is not null) worldMenuTransition.LastTickMs = now;
        if (worldBattleCursor?.Driver is not null) worldBattleCursor.Driver.LastTickMs = now;
        shakeClock.Reset();

        if (pausedDuration > 0)
        {
            if (worldTransitionDeadline > 1)
                worldTransitionDeadline = unchecked(worldTransitionDeadline + pausedDuration);
            if (worldAutoTransitionDeadline > 1)
                worldAutoTransitionDeadline = unchecked(worldAutoTransitionDeadline + pausedDuration);
            if (worldMenuTransitionDeadline > 1)
                worldMenuTransitionDeadline = unchecked(worldMenuTransitionDeadline + pausedDuration);

            if (worldBattleRequest is not null)
            {
                worldBattleOuterClock = worldBattleOuterClock.ShiftBy(pausedDuration);
                worldBattlePoseClock = worldBattlePoseClock.ShiftBy(pausedDuration);
                worldBattleNow = unchecked(worldBattleNow + pausedDuration);
                if (worldBattleSettlementShownAt != 0)
                    worldBattleSettlementShownAt = unchecked(worldBattleSettlementShownAt + pausedDuration);
                if (worldBattleCursor is not null)
                {
                    if (worldBattleCursor.Deadline > 1)
                        worldBattleCursor.Deadline = unchecked(worldBattleCursor.Deadline + pausedDuration);
                    worldBattleCursor.RngLastTick = now;
                    worldBattleCursor.RedLastTick = now;
                }
            }
        }
        else if (worldBattleCursor is not null)
        {
            worldBattleCursor.RngLastTick = now;
            worldBattleCursor.RedLastTick = now;
        }
    }

    private void SyncMobileSettingsPanel()
    {
        mobileOuterHud?.SetGearButtonEnabled(!IsSceneTransitionFadeActive);
        if (mobileSettingsPanel is null)
            return;

        mobileSettingsPanel.BindFont(dynamicFont);
    }

    private void HandleAndroidGoBackRequest()
    {
        if (!IsMobilePlatform || worldManifest is null || mobileExitConfirmDialog is null)
            return;

        if (isLifecycleSuspended || IsSceneTransitionFadeActive)
            return;

        if (isExitConfirmOpen)
        {
            CloseMobileExitConfirmDialog();
            return;
        }

        OpenMobileExitConfirmDialog();
    }

    private void OpenMobileExitConfirmDialog()
    {
        if (!IsMobilePlatform || mobileExitConfirmDialog is null || isExitConfirmOpen || IsSceneTransitionFadeActive)
            return;

        isExitConfirmOpen = true;
        mobileExitConfirmDialog.BindFont(dynamicFont);
        mobileExitConfirmDialog.SetHapticsEnabled(desktopSettings.Mobile.HapticsEnabled);
        mobileExitConfirmDialog.SetOpen(true);

        ReleaseAllMobileTouchState(releaseAllInputs: false);
        SyncSimulationHardPauseState();
    }

    private void CloseMobileExitConfirmDialog()
    {
        if (!isExitConfirmOpen)
            return;

        isExitConfirmOpen = false;
        mobileExitConfirmDialog?.SetOpen(false);
        logicalInput.ClearEdges();
        SyncSimulationHardPauseState();
        if (!IsSimulationHardPaused)
        {
            SyncMobileExplorationHud();
            SyncMobileOuterHudContext();
        }
    }

    private void ConfirmMobileExit()
    {
        if (!isExitConfirmOpen)
            return;

        MainLog.QuitRequestedFromMenu(logger, "android-back-exit-confirm");
        QuitRequested?.Invoke();
    }

    private void SyncLifecycleSuspensionState()
    {
        if (!IsMobilePlatform)
            return;

        bool shouldSuspend = isAppPaused || !hasAppFocus;
        if (isLifecycleSuspended == shouldSuspend)
            return;

        isLifecycleSuspended = shouldSuspend;
        if (shouldSuspend)
        {
            ReleaseAllMobileTouchState(releaseAllInputs: true);
            audioHost?.SetLifecycleSuspended(true);
            SyncSimulationHardPauseState();
        }
        else
        {
            audioLastTickMs = unchecked((uint)Time.GetTicksMsec());
            audioHost?.SetLifecycleSuspended(false);
            SyncSimulationHardPauseState();
            if (!IsSimulationHardPaused)
                SyncMobileExplorationHud();
        }
    }

    private void SyncMobileExitConfirmDialog()
    {
        if (mobileExitConfirmDialog is null)
            return;

        mobileExitConfirmDialog.BindFont(dynamicFont);
        mobileExitConfirmDialog.SetHapticsEnabled(desktopSettings.Mobile.HapticsEnabled);
    }

    private void FreeMobileExitConfirmDialog()
    {
        isExitConfirmOpen = false;
        isLifecycleSuspended = false;
        isAppPaused = false;
        hasAppFocus = true;
        audioHost?.SetLifecycleSuspended(false);

        if (mobileExitConfirmDialog is null)
            return;
        var dialog = mobileExitConfirmDialog;
        mobileExitConfirmDialog = null;
        dialog.YesRequested -= ConfirmMobileExit;
        dialog.NoRequested -= CloseMobileExitConfirmDialog;
        if (GodotObject.IsInstanceValid(dialog))
        {
            dialog.GetParent()?.RemoveChild(dialog);
            dialog.Free();
        }
    }

    private void FreeMobileSettingsPanel()
    {
        isMobileSettingsOpen = false;
        wasSimulationHardPaused = false;
        hardPauseStartedMs = 0;
        LastMobileSettingsWriteResult = null;

        if (mobileSettingsPanel is null)
            return;
        var panel = mobileSettingsPanel;
        mobileSettingsPanel = null;
        panel.CloseRequested -= CloseMobileSettingsPanel;
        panel.SettingsChanged -= OnMobileSettingsPanelChanged;
        if (GodotObject.IsInstanceValid(panel))
        {
            panel.GetParent()?.RemoveChild(panel);
            panel.Free();
        }
    }

    private void FreeMobileOuterHud()
    {
        if (mobileOuterHud is null)
            return;
        var outer = mobileOuterHud;
        mobileOuterHud = null;
        outer.SettingsGearPressed -= OpenMobileSettingsPanel;
        outer.ContextActionTriggered -= OnMobileOuterContextActionTriggered;
        if (GodotObject.IsInstanceValid(outer))
        {
            outer.ReleaseAllOwnedTouchSlots();
            outer.GetParent()?.RemoveChild(outer);
            outer.Free();
        }
    }

    private void FreeMobileOuterJoystickHud()
    {
        if (mobileOuterJoystickHud is null)
            return;
        var outerJoystick = mobileOuterJoystickHud;
        mobileOuterJoystickHud = null;
        if (GodotObject.IsInstanceValid(outerJoystick))
        {
            outerJoystick.ReleaseAllOwnedTouchSlots();
            outerJoystick.GetParent()?.RemoveChild(outerJoystick);
            outerJoystick.Free();
        }
    }

    private void FreeMobileExplorationHud()
    {
        if (mobileExplorationHud is null)
            return;
        var hud = mobileExplorationHud;
        mobileExplorationHud = null;
        if (GodotObject.IsInstanceValid(hud))
        {
            hud.ReleaseAllOwnedTouchSlots();
            hud.GetParent()?.RemoveChild(hud);
            hud.Free();
        }
    }
}
