using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pal.Core;
using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Input;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Core.Settings;
using Pal.Core.State;
using Pal.Game.Audio;
using Pal.Game.Battle;
using Pal.Game.Dialogue;
using Pal.Game.Logging;
using Pal.Game.Mobile;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using Pal.Game.UI;

namespace Pal.Game;

public partial class Main : Node2D
{
    // Configuration retains its ulong spelling; the original generator uses its low 32 bits.
    // Missing configuration seeds once at startup, outside the deterministic Core generator.
    private static OriginalBattleRandom CreateBattleRandom(ulong? seed)
    {
        uint initialSeed = seed is { } value ? unchecked((uint)value)
            : (uint)System.Random.Shared.NextInt64(1L << 32);
        return new OriginalBattleRandom(initialSeed);
    }

    private PalMapScene? mapScene;
    private DynamicEventSession? dynamicSession;
    internal PalDialogueFont? dynamicFont;
    internal PalDialogueIndexedImage[]? dynamicPrompts;
    private Dictionary<int, PalDialogueIndexedImage>? dynamicPortraits;
    private Color[]? dynamicPalette;
    private bool dynamicDrawn;
    private uint dynamicTransitionDeadline;
    private Guid dynamicBoundDisplay;

    private RoleLiveState? roleLiveState;
    private readonly LogicalInputState logicalInput = new();
    private ExplorationMenuSession? menu;
    private PalMenuView? menuView;
    private PalMobileExplorationHud? mobileExplorationHud;
    private PalMobileOuterHud? mobileOuterHud;
    private PalMobileOuterJoystickHud? mobileOuterJoystickHud;
    private PalMobileSettingsPanel? mobileSettingsPanel;
    private PalMobileExitConfirmDialog? mobileExitConfirmDialog;
    private bool isMobileSettingsOpen;
    private bool isExitConfirmOpen;
    private bool isLifecycleSuspended;
    private bool isAppPaused;
    private bool hasAppFocus = true;
    private bool wasSimulationHardPaused;
    private uint hardPauseStartedMs;
    internal ExplorationShopSession? shop;
    internal PalShopView? shopView;
    internal Guid shopRequestId;
    private GameSceneConfiguration? configuration;
    private bool initializationAttempted;
    private bool exited;
    private PalAudioHost? audioHost;
    private uint audioLastTickMs;
    private DesktopSettingsStorage? desktopSettingsStorage;
    private DesktopSettings desktopSettings = DesktopSettings.Default;
    private int lastAppliedMenuSettingsRevision;
    private ExplorationMovementMode EffectiveMovementMode =>
        desktopSettings.MovementMode ?? configuration?.MovementMode ?? GameSceneConfiguration.DefaultMovementMode;
    private const int DefaultWindowedWidth = 1280;
    private const int DefaultWindowedHeight = 800;
    private bool appliedFullscreen;
    private Vector2I? savedWindowedPosition;
    private Vector2I? savedWindowedSize;
    private PlayerSaveStorage? storySaveStorage;
    private GameLoggingHost? ownedLoggingHost;
    private ILoggerFactory? loggerFactory;
    private ILogger<Main> logger = NullLogger<Main>.Instance;

    protected ILoggerFactory ActiveLoggerFactory => loggerFactory ?? NullLoggerFactory.Instance;

    public DynamicEventSession? Dynamic => dynamicSession;
    /// <summary>Unified pure-.NET logical input state shared across keyboard and touch sources.</summary>
    public LogicalInputState LogicalInput => logicalInput;
    public PalAudioHost? AudioHost => audioHost;
    public PalAudioHostSnapshot? AudioSnapshot => audioHost?.GetSnapshot();
    /// <summary>Resolved runtime platform (Desktop vs Android).</summary>
    public RuntimePlatform ActivePlatform { get; private set; } = RuntimePlatform.Desktop;
    /// <summary>True when running in Android mobile platform mode.</summary>
    public bool IsMobilePlatform => ActivePlatform == RuntimePlatform.Android;
    /// <summary>Atomic settings storage (<c>user://settings.json</c> by default).</summary>
    public DesktopSettingsStorage? DesktopSettingsStorage => desktopSettingsStorage;
    /// <summary>Current in-memory settings (common audio + pc fullscreen + mobile preferences).</summary>
    public DesktopSettings DesktopSettings => desktopSettings;
    /// <summary>Three-section application settings view.</summary>
    public AppSettings AppSettings => desktopSettings.ToAppSettings();
    /// <summary>Current mobile-section settings.</summary>
    public MobileSettings MobileSettings => desktopSettings.Mobile;
    /// <summary>Current persisted fullscreen preference hook for M10-A12.</summary>
    public bool Fullscreen => desktopSettings.Fullscreen;
    public string? Failure { get; private set; }
    public event Action<string>? Failed;
    /// <summary>Raised when the player confirms Quit Game in the System Menu; <see cref="GameStartup"/> handles process exit.</summary>
    public event Action? QuitRequested;
    /// <summary>Raised when the player confirms Return to Title in the System Menu.</summary>
    public event Action? ReturnToTitleRequested;

    /// <summary>The session's current recovery slot (#148 Decision 27): null in an independent
    /// context; only a completed save or a completed read switches it.</summary>
    public int? CurrentRecoverySlot { get; private set; }
    /// <summary>The gameplay content identity this session's saves bind to.</summary>
    public string? SaveContentIdentity { get; private set; }
    /// <summary>The formal chain's controlled storage adapter.</summary>
    public PlayerSaveStorage? SaveStorage => storySaveStorage;
    public Func<PalStoryBattleView> StoryBattleViewFactory { get; set; } = () => new PalStoryBattleView();

    /// <summary>Inject an <see cref="ILoggerFactory"/> before <see cref="_Ready"/> (used by GameStartup and GdUnit4 tests).</summary>
    public void SetLoggerFactory(ILoggerFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (initializationAttempted || exited)
            throw new InvalidOperationException("SetLoggerFactory must be called before _Ready.");
        loggerFactory = factory;
        logger = factory.CreateLogger<Main>();
    }

    /// <summary>Configure once before entering the tree. The host owns this node, including on failure.
    /// Initialization occurs in _Ready; failed or removed scenes must be freed, not reused.</summary>
    public void Configure(GameSceneConfiguration selection, ILoggerFactory? injectedLoggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (IsInsideTree() || configuration is not null || initializationAttempted || exited || Failure is not null)
            throw new InvalidOperationException("Configure the scene exactly once before entering the tree.");
        configuration = selection;
        if (injectedLoggerFactory is not null)
        {
            SetLoggerFactory(injectedLoggerFactory);
        }
    }

    public ExplorationState? Exploration => dynamicSession?.Current;
    public string? SelectedLanguage { get; private set; }
    public PalTriggerDialogue? Dialogue { get; private set; }
    public PalDialogueDisplay? Display { get; private set; }
    public ExplorationMenuSession? Menu => menu;
    public PalMenuView? MenuView => menuView;
    /// <summary>Android exploration touch HUD (null on Desktop platforms).</summary>
    public PalMobileExplorationHud? MobileExplorationHud => mobileExplorationHud;
    /// <summary>Android outer 1:1 physical-pixel fullscreen HD HUD (null on Desktop platforms).</summary>
    public PalMobileOuterHud? MobileOuterHud => mobileOuterHud;
    /// <summary>Android outer 1:1 physical-pixel minimal-arc orthogonal joystick HUD (null on Desktop platforms).</summary>
    public PalMobileOuterJoystickHud? MobileOuterJoystickHud => mobileOuterJoystickHud;
    /// <summary>Android centered 6-row settings panel (null on Desktop platforms).</summary>
    public PalMobileSettingsPanel? MobileSettingsPanel => mobileSettingsPanel;
    /// <summary>Android system back-gesture exit confirmation modal (null on Desktop platforms).</summary>
    public PalMobileExitConfirmDialog? MobileExitConfirmDialog => mobileExitConfirmDialog;
    /// <summary>True while the Android Mobile Settings Panel is open.</summary>
    public bool IsMobileSettingsOpen => isMobileSettingsOpen;
    /// <summary>True while the Android system back exit confirmation modal is open.</summary>
    public bool IsExitConfirmOpen => isExitConfirmOpen;
    /// <summary>True while Android foreground/background/focus lifecycle suspension is active.</summary>
    public bool IsLifecycleSuspended => isLifecycleSuspended;
    /// <summary>True while Android application pause notification is active.</summary>
    public bool IsAppPaused => isAppPaused;
    /// <summary>True while Android application window/activity holds focus.</summary>
    public bool HasAppFocus => hasAppFocus;
    /// <summary>Shared simulation hard-pause gate (reused by #668 settings panel and #669 exit confirm / lifecycle suspend).</summary>
    public bool IsSimulationHardPaused => isLifecycleSuspended || isMobileSettingsOpen || isExitConfirmOpen;
    /// <summary>Last atomic write result emitted by the mobile settings panel, if any.</summary>
    public DesktopSettingsWriteResult? LastMobileSettingsWriteResult { get; private set; }
    public ExplorationShopSession? Shop => shop;
    public PalShopView? ShopView => shopView;
    public RoleLiveState? RoleLiveState => roleLiveState;
    // Actual Main callback completion; display completion has its own production boundary.
    public event Action? UpdateCompleted;

    public override void _Ready()
    {
        if (initializationAttempted || exited || Failure is not null) return;
        EnsureLoggingInitialized();
        initializationAttempted = true;
        if (GetTree() is { } tree)
            tree.QuitOnGoBack = false;
        string mode = "unconfigured";
        string? assetsRoot = null;
        try
        {
            var selected = configuration ?? throw new InvalidOperationException("Configure the scene before entering the tree.");
            assetsRoot = selected.AssetRootUri;
#if DEBUG
            if (selected.BattlePresentation is not null)
            {
                mode = "battle-presentation";
                InitializeBattlePresentation(selected);
                return;
            }
#endif
            mode = selected.TitleMenu ? "campaign-title" : "campaign";
            ValidateRequiredCanonicalAssets(selected);
            InitializeWorld(selected);
            return;
        }
        catch (Exception e)
        {
            Fail(StartupDiagnostics.Format(mode, assetsRoot, e.Message));
        }
    }

    private static Color[] Palette(PalSceneData scene) => Enumerable.Range(0, 256).Select(i =>
        new Color(scene.Palette.Rgb[i * 3] / 255f, scene.Palette.Rgb[i * 3 + 1] / 255f, scene.Palette.Rgb[i * 3 + 2] / 255f)).ToArray();

    public override void _Notification(int what)
    {
        if (!IsMobilePlatform)
        {
            if (what is (int)NotificationApplicationFocusOut or (int)NotificationWMWindowFocusOut)
                logicalInput.ClearHeldNavigation();
            return;
        }

        if (Failure is not null || exited)
            return;

        switch (what)
        {
            case (int)NotificationWMGoBackRequest:
                HandleAndroidGoBackRequest();
                break;
            case (int)NotificationApplicationPaused:
                isAppPaused = true;
                SyncLifecycleSuspensionState();
                break;
            case (int)NotificationApplicationResumed:
                isAppPaused = false;
                SyncLifecycleSuspensionState();
                break;
            case (int)NotificationApplicationFocusOut:
                hasAppFocus = false;
                SyncLifecycleSuspensionState();
                break;
            case (int)NotificationApplicationFocusIn:
                hasAppFocus = true;
                SyncLifecycleSuspensionState();
                break;
            case (int)NotificationWMWindowFocusOut:
                logicalInput.ClearHeldNavigation();
                break;
        }
    }

    public override void _Input(InputEvent @event)
    {
        if (Failure is not null || exited) return;
        if (IsMobilePlatform)
        {
            if (TouchInputGuard.IsEmulatedMouse(@event))
                return;
            if (@event is InputEventScreenTouch or InputEventScreenDrag)
            {
                if (isLifecycleSuspended)
                {
                    GetViewport().SetInputAsHandled();
                    return;
                }

                Vector2 rawTouchPos = @event is InputEventScreenTouch rawTouch
                    ? rawTouch.Position
                    : ((InputEventScreenDrag)@event).Position;
                bool insideGameRect = TryMapScreenToGameCanvas(rawTouchPos, out Vector2 insideCanvasPos);
                Vector2 unclampedCanvasPos = insideGameRect ? insideCanvasPos : MapScreenToGameCanvasUnclamped(rawTouchPos);
                InputEvent mappedCanvasEvent = CloneTouchEventForGameCanvas(@event, unclampedCanvasPos);

                if (mobileExitConfirmDialog is not null && mobileExitConfirmDialog.HandleInput(mappedCanvasEvent))
                {
                    GetViewport().SetInputAsHandled();
                    return;
                }
                if (mobileSettingsPanel is not null && mobileSettingsPanel.HandleInput(mappedCanvasEvent))
                {
                    GetViewport().SetInputAsHandled();
                    return;
                }
                if (IsSimulationHardPaused)
                {
                    GetViewport().SetInputAsHandled();
                    return;
                }
                if (mobileOuterHud is not null && mobileOuterHud.HandleInput(@event))
                {
                    GetViewport().SetInputAsHandled();
                    return;
                }
                if (HandleMobileDirectTouchEvent(mappedCanvasEvent, insideGameRect))
                    return;

                bool isFreshPressOutsideGameRect = @event is InputEventScreenTouch { Pressed: true, Canceled: false } && !insideGameRect;
                if (!isFreshPressOutsideGameRect && mobileBattleHud is not null && mobileBattleHud.HandleInput(mappedCanvasEvent))
                {
                    GetViewport().SetInputAsHandled();
                    return;
                }
                if (!isFreshPressOutsideGameRect && mobileExplorationHud is not null && mobileExplorationHud.HandleInput(mappedCanvasEvent))
                {
                    GetViewport().SetInputAsHandled();
                    return;
                }
                if (mobileOuterJoystickHud is not null && mobileOuterJoystickHud.HandleInput(@event))
                    GetViewport().SetInputAsHandled();
                return;
            }
        }
        if (@event is not InputEventKey key) return;
        // Global F11 borderless fullscreen toggle (M10-A12): works across all modes and never
        // repurposes Key.Alt (preserved as original kKeyMenu). Stays in engine shell outside LogicalInputState.
        if (key.Keycode == Key.F11)
        {
            if (key.Pressed)
            {
                if (!key.Echo) ToggleFullscreen();
                GetViewport().SetInputAsHandled();
            }
            return;
        }
        if (IsSimulationHardPaused)
        {
            if (key.Pressed)
                GetViewport().SetInputAsHandled();
            else
                KeyboardLogicalInputAdapter.Apply(logicalInput, key, battleMode: WorldBattleActive);
            return;
        }
#if DEBUG
        if (presentationRequest is not null)
        {
            KeyboardLogicalInputAdapter.Apply(logicalInput, key, battleMode: WorldBattleActive);
            if (key.Pressed) GetViewport().SetInputAsHandled();
            return;
        }
#endif
        if (Exploration is null) return;
        try
        {
            KeyboardLogicalInputAdapter.Apply(logicalInput, key, battleMode: WorldBattleActive);
            if (key.Pressed) GetViewport().SetInputAsHandled();
        }
        catch (Exception error) { Fail($"Exploration input failed: {error.Message}"); }
    }

    private bool IsShopOpen => shop is { Mode: not ExplorationShopMode.Closed };

    private bool IsMenuScriptRunning => menu is
    {
        Mode: ExplorationMenuMode.ItemScript or ExplorationMenuMode.MagicOnUse or ExplorationMenuMode.MagicOnSuccess
    };

    private bool IsMenuOpen => menu is { Mode: not ExplorationMenuMode.Closed };

    private bool IsMenuInteractive => IsMenuOpen && !IsMenuScriptRunning;

    public override void _Process(double delta)
    {
#if DEBUG
        if (presentationRequest is not null)
        {
            if (Failure is not null || exited) return;
            try
            {
                if (BattlePresentationPendingCheckpoint is not null)
                {
                    if (logicalInput.HasEdge(LogicalKey.Confirm))
                    {
                        BattlePresentationPendingCheckpoint = null;
                        presentationCheckpointIndex++;
                    }
                    logicalInput.ClearEdges();
                }
                if (!BattlePresentationCompleted && BattlePresentationPendingCheckpoint is null)
                {
                    ProcessBattlePresentation();
                    PresentPrivateBattleScreenEffects(BattleUpdateTick());
                    StepAudioHost();
                }
                HoldBattlePresentationCheckpoint();
                logicalInput.ClearEdges();
                UpdateCompleted?.Invoke();
            }
            catch (Exception error) { Fail("Battle presentation update failed: " + error.Message); }
            return;
        }
#endif
        if (Failure is not null || exited || Exploration is null || mapScene is null) return;
        try
        {
            if (worldManifest is not null)
            {
                SyncMobileViewportLayoutIfDisplayChanged();
                SyncSimulationHardPauseState();
                if (IsSimulationHardPaused)
                {
                    SyncMobileSettingsPanel();
                    SyncMobileExitConfirmDialog();
                    // Keep audio live while modal settings panel / exit confirm is open (real-time volume/mute preview),
                    // but freeze audio ticks while system lifecycle suspend is active (#669).
                    if (!isLifecycleSuspended)
                        StepAudioHost();
                    UpdateCompleted?.Invoke();
                    return;
                }
                ProcessWorldScene();
                SyncMobileExplorationHud();
                SyncMobileDirectTouchOverlay();
                SyncMobileSettingsPanel();
                SyncMobileExitConfirmDialog();
                PresentPrivateBattleScreenEffects(unchecked((uint)Time.GetTicksMsec()));
                StepAudioHost();
                UpdateCompleted?.Invoke();
            }
        }
        catch (Exception e) { Fail($"Exploration update failed: {e.Message}"); }
    }

    private void DisplayFailed(Exception error) => Fail($"Dialogue update failed: {error.Message}");

    protected void Fail(string message)
    {
        if (Failure is not null || exited) return;
        Failure = message;
        ProcessMode = ProcessModeEnum.Disabled;
        SetProcess(false);
        SetProcessInput(false);
        DisconnectRuntime();
        ReleaseAudioHost();
        ReleaseWorld();
        Failed?.Invoke(message);
    }

    private static bool IsHeadlessDisplay() =>
        DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase);

    private void ClearHeldExplorationDirections()
    {
        logicalInput.ClearHeldDirections();
        dynamicSession?.ClearHeldDirections();
    }

    /// <summary>Toggles borderless fullscreen mode and atomically persists <see cref="DesktopSettings.Fullscreen"/>.</summary>
    public DesktopSettingsWriteResult ToggleFullscreen()
    {
        DesktopSettings updated = desktopSettings with { Fullscreen = !desktopSettings.Fullscreen };
        DesktopSettingsWriteResult write = UpdateDesktopSettings(updated);
        MainLog.FullscreenToggled(logger, desktopSettings.Fullscreen, write.Published);
        return write;
    }

    private void ApplyFullscreenMode(bool fullscreen, bool forceOnStartup = false)
    {
        if (!forceOnStartup && appliedFullscreen == fullscreen)
            return;

        appliedFullscreen = fullscreen;
        if (IsHeadlessDisplay())
            return;

        if (fullscreen)
        {
            if (DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Windowed)
            {
                Vector2I currentSize = DisplayServer.WindowGetSize();
                if (currentSize.X > 320 && currentSize.Y > 200)
                    savedWindowedSize = currentSize;
                savedWindowedPosition = DisplayServer.WindowGetPosition();
            }
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen);
        }
        else if (!forceOnStartup)
        {
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
            Vector2I targetSize = savedWindowedSize is { X: > 320, Y: > 200 } s
                ? s
                : new Vector2I(DefaultWindowedWidth, DefaultWindowedHeight);
            DisplayServer.WindowSetSize(targetSize);
            if (savedWindowedPosition is { } pos)
                DisplayServer.WindowSetPosition(pos);
        }
    }

    public static RuntimePlatform ResolveRuntimePlatform(RuntimePlatform? platformOverride) =>
        platformOverride ?? (OS.HasFeature("android") ? RuntimePlatform.Android : RuntimePlatform.Desktop);

    private void ApplyViewportScaleMode()
    {
        if (GetWindow() is not { } window || !GodotObject.IsInstanceValid(window))
            return;

        if (ActivePlatform == RuntimePlatform.Android)
        {
            if (window.ContentScaleMode != Window.ContentScaleModeEnum.Disabled)
            {
                previousWindowScaleState ??= new WindowScaleSnapshot(
                    window.ContentScaleMode,
                    window.ContentScaleAspect,
                    window.ContentScaleStretch);
                window.ContentScaleMode = Window.ContentScaleModeEnum.Disabled;
            }

            RefreshMobileViewportLayout();
            return;
        }

        const Window.ContentScaleStretchEnum desktopTargetStretch = Window.ContentScaleStretchEnum.Integer;
        if (window.ContentScaleStretch == desktopTargetStretch)
            return;

        previousWindowScaleState ??= new WindowScaleSnapshot(
            window.ContentScaleMode,
            window.ContentScaleAspect,
            window.ContentScaleStretch);
        window.ContentScaleStretch = desktopTargetStretch;
    }

    private void RestoreViewportScaleMode()
    {
        if (previousWindowScaleState is not { } previous)
            return;

        previousWindowScaleState = null;
        if (GetWindow() is { } window && GodotObject.IsInstanceValid(window))
        {
            window.ContentScaleMode = previous.Mode;
            window.ContentScaleAspect = previous.Aspect;
            window.ContentScaleStretch = previous.Stretch;
        }
    }

    /// <summary>Applies and atomically persists updated <see cref="DesktopSettings"/> (common audio + pc + mobile).</summary>
    public DesktopSettingsWriteResult UpdateDesktopSettings(DesktopSettings updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        desktopSettings = updated.Normalize();
        audioHost?.ApplySettings(desktopSettings);
        menu?.SyncSystemSettings(ToMenuAudioSettings(desktopSettings), EffectiveMovementMode);
        if (dynamicSession is not null && dynamicSession.MovementMode != EffectiveMovementMode)
        {
            logicalInput.SuppressHeldDirectionsUntilRelease();
            dynamicSession.MovementMode = EffectiveMovementMode;
        }
        mobileExplorationHud?.ApplySettings(desktopSettings.Mobile);
        mobileOuterHud?.ApplySettings(desktopSettings.Mobile);
        mobileOuterJoystickHud?.ApplySettings(desktopSettings.Mobile);
        mobileDirectTouchOverlay?.SetOpacityPercent(desktopSettings.Mobile.TouchHudOpacity);
        mobileSettingsPanel?.ApplySettings(desktopSettings);
        mobileExitConfirmDialog?.SetHapticsEnabled(desktopSettings.Mobile.HapticsEnabled);
        if (IsMobilePlatform)
            SyncMobileDirectTouchOverlay();
        if (WorldBattleActive && WorldBattleMode is { } battleMode && worldBattleView is not null)
            PresentWorldBattleFrame(battleMode);
        ApplyViewportScaleMode();
        if (!IsMobilePlatform)
            ApplyFullscreenMode(desktopSettings.Fullscreen);
        return desktopSettingsStorage?.Save(desktopSettings)
            ?? new DesktopSettingsWriteResult(false, "storage-not-initialized");
    }

    /// <summary>Applies and atomically persists updated <see cref="MobileSettings"/>.</summary>
    public DesktopSettingsWriteResult UpdateMobileSettings(MobileSettings mobile)
    {
        ArgumentNullException.ThrowIfNull(mobile);
        return UpdateDesktopSettings(desktopSettings with { Mobile = mobile.Normalize() });
    }

    private static ExplorationSystemAudioSettings ToMenuAudioSettings(DesktopSettings settings) => new(
        MusicMuted: settings.MusicMuted,
        SoundMuted: settings.SoundMuted,
        MasterVolumePercent: settings.MasterVolumePercent,
        BgmVolumePercent: settings.BgmVolumePercent,
        SfxVolumePercent: settings.SfxVolumePercent);

    private static DesktopSettings ApplyMenuAudioSettings(DesktopSettings current, ExplorationSystemAudioSettings menuAudio) =>
        current with
        {
            // Menu percentages are rounded for display. Only convert a slider that actually moved.
            MasterVolume = menuAudio.MasterVolumePercent == current.MasterVolumePercent
                ? current.MasterVolume : DesktopSettings.PercentToVolume(menuAudio.MasterVolumePercent),
            BgmVolume = menuAudio.BgmVolumePercent == current.BgmVolumePercent
                ? current.BgmVolume : DesktopSettings.PercentToVolume(menuAudio.BgmVolumePercent),
            SfxVolume = menuAudio.SfxVolumePercent == current.SfxVolumePercent
                ? current.SfxVolume : DesktopSettings.PercentToVolume(menuAudio.SfxVolumePercent),
            MusicMuted = menuAudio.MusicMuted,
            SoundMuted = menuAudio.SoundMuted,
        };

    private void InitializeAudioHost(AudioStateMachine stateMachine, string? audioManifestUri)
    {
        NativeAudioManifest? manifest = audioManifestUri is not null
            ? NativeAudioManifest.Load(audioManifestUri)
            : null;
        var host = new PalAudioHost();
        AddChild(host);
        host.ApplySettings(desktopSettings);
        host.Bind(stateMachine, manifest);
        audioHost = host;
        audioLastTickMs = unchecked((uint)Time.GetTicksMsec());
    }

    private void StepAudioHost()
    {
        if (audioHost is null) return;
        uint now = unchecked((uint)Time.GetTicksMsec());
        double deltaSeconds = Math.Max(0, unchecked((int)(now - audioLastTickMs))) / 1000.0;
        audioLastTickMs = now;
        audioHost.Sync(deltaSeconds);
    }

    private void ReleaseAudioHost()
    {
        if (audioHost is not null && GodotObject.IsInstanceValid(audioHost))
        {
            audioHost.GetParent()?.RemoveChild(audioHost);
            audioHost.Free();
        }
        audioHost = null;
        audioLastTickMs = 0;
    }

    private void DisconnectRuntime()
    {
#if DEBUG
        StopObservingDialogueBattleSetupExport();
#endif
        if (Display is not null)
        {
            Display.Failed -= DisplayFailed;
        }
    }

    private void EnsureLoggingInitialized()
    {
        if (loggerFactory is not null)
        {
            return;
        }

        ownedLoggingHost = GameLoggingHost.CreateForGodot();
        loggerFactory = ownedLoggingHost.LoggerFactory;
        logger = loggerFactory.CreateLogger<Main>();
    }

    private void FlushAndDisposeOwnedLogging()
    {
        ownedLoggingHost?.FlushAndDispose();
        ownedLoggingHost = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            FlushAndDisposeOwnedLogging();
        }
        base.Dispose(disposing);
    }

    public override void _ExitTree()
    {
        exited = true;
        RestoreViewportScaleMode();
        DisconnectRuntime();
        ReleaseAudioHost();
        ReleaseWorld();
        mapScene = null;
        Display = null;
        Dialogue = null;
        SelectedLanguage = null;
        roleLiveState = null;
    }
}
