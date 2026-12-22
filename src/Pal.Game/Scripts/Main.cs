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
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Core.Settings;
using Pal.Core.State;
using Pal.Game.Audio;
using Pal.Game.Battle;
using Pal.Game.Dialogue;
using Pal.Game.Logging;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using Pal.Game.UI;

namespace Pal.Game;

public partial class Main : Node2D
{
    private static readonly string[] DirectionActions =
        ["exploration_south", "exploration_west", "exploration_north", "exploration_east"];
    // Matches ExplorationKey order: primary/alternate pairs for each direction action.
    private static readonly Key[] DirectionKeys =
        [Key.Down, Key.S, Key.Left, Key.A, Key.Up, Key.W, Key.Right, Key.D];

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
    private ExplorationMenuSession? menu;
    private PalMenuView? menuView;
    private MenuFrameInputLatch pendingMenuInput;
    private (Key Physical, ExplorationMenuKey Verb)? heldMenuNavigation;
    internal ExplorationShopSession? shop;
    internal PalShopView? shopView;
    internal Guid shopRequestId;
    private MenuFrameInputLatch pendingShopInput;
    private GameSceneConfiguration? configuration;
    private bool initializationAttempted;
    private bool exited;
    private PalAudioHost? audioHost;
    private uint audioLastTickMs;
    private DesktopSettingsStorage? desktopSettingsStorage;
    private DesktopSettings desktopSettings = DesktopSettings.Default;
    private int lastAppliedMenuSettingsRevision;
    private const int DefaultWindowedWidth = 1280;
    private const int DefaultWindowedHeight = 800;
    private bool appliedFullscreen;
    private Vector2I? savedWindowedPosition;
    private Vector2I? savedWindowedSize;
    private Window.ContentScaleStretchEnum? previousContentScaleStretch;
    private PlayerSaveStorage? storySaveStorage;
    private GameLoggingHost? ownedLoggingHost;
    private ILoggerFactory? loggerFactory;
    private ILogger<Main> logger = NullLogger<Main>.Instance;

    protected ILoggerFactory ActiveLoggerFactory => loggerFactory ?? NullLoggerFactory.Instance;

    public DynamicEventSession? Dynamic => dynamicSession;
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

    private static ExplorationMenuKey DirectionMenuKey(int direction) => direction switch
    {
        0 => ExplorationMenuKey.Down,
        1 => ExplorationMenuKey.Left,
        2 => ExplorationMenuKey.Up,
        _ => ExplorationMenuKey.Right,
    };

    private static ExplorationMenuKey? ExtraMenuKey(Key key) => key switch
    {
        Key.Kp8 => ExplorationMenuKey.Up,
        Key.Kp2 => ExplorationMenuKey.Down,
        Key.Kp4 => ExplorationMenuKey.Left,
        Key.Kp6 => ExplorationMenuKey.Right,
        Key.Pageup or Key.Kp9 => ExplorationMenuKey.PageUp,
        Key.Pagedown or Key.Kp3 => ExplorationMenuKey.PageDown,
        Key.Home or Key.Kp7 => ExplorationMenuKey.Home,
        Key.End or Key.Kp1 => ExplorationMenuKey.End,
        _ => null,
    };

    private static Color[] Palette(PalSceneData scene) => Enumerable.Range(0, 256).Select(i =>
        new Color(scene.Palette.Rgb[i * 3] / 255f, scene.Palette.Rgb[i * 3 + 1] / 255f, scene.Palette.Rgb[i * 3 + 2] / 255f)).ToArray();

    private void QueueMenuNavigation(InputEventKey key, ExplorationMenuKey verb)
    {
        if (key.Pressed && !key.Echo)
        {
            pendingMenuInput.Record(verb);
            heldMenuNavigation = (key.Keycode, verb);
        }
        GetViewport().SetInputAsHandled();
    }

    public override void _Notification(int what)
    {
        if (what is (int)NotificationApplicationFocusOut or (int)NotificationWMWindowFocusOut)
            heldMenuNavigation = null;
    }

    public override void _Input(InputEvent @event)
    {
        if (Failure is not null || exited || @event is not InputEventKey key) return;
        if (!key.Pressed && heldMenuNavigation?.Physical == key.Keycode) heldMenuNavigation = null;
        // Global F11 borderless fullscreen toggle (M10-A12): works across all modes and never
        // repurposes Key.Alt (preserved as original kKeyMenu).
        if (key.Keycode == Key.F11)
        {
            if (key.Pressed)
            {
                if (!key.Echo) ToggleFullscreen();
                GetViewport().SetInputAsHandled();
            }
            return;
        }
#if DEBUG
        if (presentationRequest is not null)
        {
            try { HandleBattlePresentationKey(key); }
            catch (Exception error) { Fail("Battle presentation input failed: " + error.Message); }
            return;
        }
#endif
        if (Exploration is null) return;
        try
        {
            if (HandlePrivateBattleAnyKey(key)) return;
            if (HandleWorldInput(key)) return;
            if (shop is { Mode: ExplorationShopMode.SellList } && ExtraMenuKey(key.Keycode) is { } sellKey
                && sellKey is ExplorationMenuKey.PageUp or ExplorationMenuKey.PageDown or ExplorationMenuKey.Home or ExplorationMenuKey.End)
            {
                if (key.Pressed && !key.Echo) pendingShopInput.Record(sellKey);
                GetViewport().SetInputAsHandled();
                return;
            }
            if (IsMenuInteractive && ExtraMenuKey(key.Keycode) is { } navigation)
            {
                QueueMenuNavigation(key, navigation);
                return;
            }
            for (int i = 0; i < DirectionKeys.Length; i++)
            {
                if (key.Keycode != DirectionKeys[i] || !key.IsAction(DirectionActions[i / 2])) continue;
                if (IsShopOpen)
                {
                    if (key.Pressed)
                    {
                        if (!key.Echo) pendingShopInput.Record(DirectionMenuKey(i / 2));
                        GetViewport().SetInputAsHandled();
                    }
                    else dynamicSession?.Release((ExplorationKey)i);
                    return;
                }
                if (IsMenuScriptRunning)
                {
                    if (key.Pressed) GetViewport().SetInputAsHandled();
                    else dynamicSession?.Release((ExplorationKey)i);
                    return;
                }
                if (IsMenuOpen)
                {
                    QueueMenuNavigation(key, DirectionMenuKey(i / 2));
                    if (!key.Pressed) dynamicSession?.Release((ExplorationKey)i);
                    return;
                }
                if (dynamicSession is { } dynamic)
                {
                    if (key.Pressed) dynamic.Press((ExplorationKey)i, key.Echo);
                    else dynamic.Release((ExplorationKey)i);
                }
                return;
            }
            if (key.Pressed && !key.Echo && IsConfirmKey(key))
            {
                if (IsShopOpen)
                {
                    pendingShopInput.Record(ExplorationMenuKey.Confirm);
                    GetViewport().SetInputAsHandled();
                    return;
                }
                if (IsMenuScriptRunning)
                    return;
                if (IsMenuOpen)
                {
                    pendingMenuInput.Record(ExplorationMenuKey.Confirm);
                    GetViewport().SetInputAsHandled();
                }
                else if (dynamicSession is { Phase: DynamicEventPhase.Exploring })
                {
                    pendingMenuInput.Record(ExplorationMenuKey.Confirm);
                    GetViewport().SetInputAsHandled();
                }
                return;
            }
            if (key.Pressed && !key.Echo && IsCancelKey(key))
            {
                if (IsShopOpen)
                {
                    pendingShopInput.Record(ExplorationMenuKey.Cancel);
                    GetViewport().SetInputAsHandled();
                    return;
                }
                if (menu is not null && !IsMenuScriptRunning)
                {
                    pendingMenuInput.Record(ExplorationMenuKey.Cancel);
                    GetViewport().SetInputAsHandled();
                }
            }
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
                if (!BattlePresentationCompleted && BattlePresentationPendingCheckpoint is null)
                {
                    ProcessBattlePresentation();
                    PresentPrivateBattleScreenEffects(BattleUpdateTick());
                    StepAudioHost();
                }
                HoldBattlePresentationCheckpoint();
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
                ProcessWorldScene();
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

    private static bool IsConfirmKey(InputEventKey key) =>
        key.Keycode is Key.Enter or Key.Space or Key.KpEnter
        || (key.Keycode == Key.Ctrl && key.Location != KeyLocation.Right);

    private static bool IsCancelKey(InputEventKey key) =>
        key.Keycode is Key.Escape or Key.Insert or Key.Alt or Key.Kp0;

    private void ClearHeldExplorationDirections()
    {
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

        Window.ContentScaleStretchEnum targetStretch =
            ActivePlatform == RuntimePlatform.Android && desktopSettings.Mobile.ScaleMode == MobileScaleMode.Fractional
                ? Window.ContentScaleStretchEnum.Fractional
                : Window.ContentScaleStretchEnum.Integer;

        if (window.ContentScaleStretch == targetStretch)
            return;

        previousContentScaleStretch ??= window.ContentScaleStretch;
        window.ContentScaleStretch = targetStretch;
    }

    private void RestoreViewportScaleMode()
    {
        if (previousContentScaleStretch is not { } previous)
            return;

        previousContentScaleStretch = null;
        if (GetWindow() is { } window && GodotObject.IsInstanceValid(window))
            window.ContentScaleStretch = previous;
    }

    /// <summary>Applies and atomically persists updated <see cref="DesktopSettings"/> (common audio + pc + mobile).</summary>
    public DesktopSettingsWriteResult UpdateDesktopSettings(DesktopSettings updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        desktopSettings = updated.Normalize();
        audioHost?.ApplySettings(desktopSettings);
        menu?.SyncSystemAudioSettings(ToMenuAudioSettings(desktopSettings));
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
