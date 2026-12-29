using Godot;
using Pal.Core.Input;
using Pal.Core.Settings;
using Pal.Game.Rendering;

namespace Pal.Game;

/// <summary>
/// Android mobile dual-layer display architecture (#705):
/// - Root <see cref="Window"/> switches to 1:1 physical screen pixels (<see cref="Window.ContentScaleModeEnum.Disabled"/>)
/// - Centered 16:10 <c>320x200</c> <see cref="SubViewport"/> (<see cref="MobileGameSubViewport"/>) hosts all pixel-art
///   game/UI nodes while preserving Route C indexed palette rendering and 4-type bitmap fonts
/// - <see cref="TextureRect"/> (<see cref="MobileGameDisplayRect"/>) scales the sub-viewport with <c>Nearest</c> filter
///   to the exact <see cref="MobileViewportLayoutResult.GameRect"/> (Fractional or Integer)
/// - <see cref="MobileOuterHudRoot"/> sits in 1:1 outer physical screen coordinates for fullscreen HD HUD controls
/// - Desktop (<c>!IsMobilePlatform</c>) never creates any of these nodes and stays 100% single-layer 320x200.
/// </summary>
public partial class Main
{
    private readonly record struct WindowScaleSnapshot(
        Window.ContentScaleModeEnum Mode,
        Window.ContentScaleAspectEnum Aspect,
        Window.ContentScaleStretchEnum Stretch);

    private WindowScaleSnapshot? previousWindowScaleState;
    private Window? observedMobileWindow;
    private Vector2I lastObservedMobileWindowSize;
    private Rect2I? lastObservedMobileSafeArea;
    private int? lastObservedMobileScreenDpi;
    private ColorRect? mobileLetterboxBackground;
    private SubViewport? mobileGameSubViewport;
    private TextureRect? mobileGameDisplayRect;
    private Node2D? mobileOuterHudRoot;
    private MobileViewportLayoutResult? mobileLayout;
    private Vector2I? mobileWindowSizeOverride;
    private Rect2I? mobileSafeAreaOverride;
    private int? mobileDpiOverride;

    /// <summary>Centered 320x200 game sub-viewport on Android mobile (null on Desktop).</summary>
    public SubViewport? MobileGameSubViewport => mobileGameSubViewport;

    /// <summary>Fullscreen Nearest-filtered display quad for <see cref="MobileGameSubViewport"/> on Android mobile (null on Desktop).</summary>
    public TextureRect? MobileGameDisplayRect => mobileGameDisplayRect;

    /// <summary>Outer 1:1 physical-pixel fullscreen HUD root on Android mobile (null on Desktop).</summary>
    public Node2D? MobileOuterHudRoot => mobileOuterHudRoot;

    /// <summary>Latest computed fullscreen safe-area layout on Android mobile (null on Desktop).</summary>
    public MobileViewportLayoutResult? MobileLayout => mobileLayout;

    private Node GameCanvasHost =>
        mobileGameSubViewport is not null && GodotObject.IsInstanceValid(mobileGameSubViewport)
            ? mobileGameSubViewport
            : this;

    private void AddGameCanvasChild(Node child) =>
        GameCanvasHost.AddChild(child);

    private void MoveGameCanvasChildToFront(Node child)
    {
        Node host = GameCanvasHost;
        if (child.GetParent() == host)
            host.MoveChild(child, host.GetChildCount() - 1);
    }

    /// <summary>Test seam: overrides outer physical window size, optional display safe area, and optional screen DPI on Mobile and recomputes layout immediately.</summary>
    public void SetMobileViewportTestOverride(Vector2I? windowSize, Rect2I? safeArea = null, int? dpi = null)
    {
        mobileWindowSizeOverride = windowSize;
        mobileSafeAreaOverride = safeArea;
        mobileDpiOverride = dpi;
        if (IsMobilePlatform)
            RefreshMobileViewportLayout();
    }

    /// <summary>Test seam: clears window size, safe area, and DPI overrides and recomputes layout from the live Godot window.</summary>
    public void ClearMobileViewportTestOverride()
    {
        mobileWindowSizeOverride = null;
        mobileSafeAreaOverride = null;
        mobileDpiOverride = null;
        if (IsMobilePlatform)
            RefreshMobileViewportLayout();
    }

    /// <summary>
    /// Maps an outer physical screen position to 320x200 game canvas coordinates when inside <see cref="MobileViewportLayoutResult.GameRect"/>.
    /// Returns <see langword="false"/> for letterbox/pillarbox out-of-bounds touches on Mobile.
    /// </summary>
    public bool TryMapScreenToGameCanvas(Vector2 screenPosition, out Vector2 canvasPosition)
    {
        if (!IsMobilePlatform || mobileLayout is not { } layout)
        {
            canvasPosition = screenPosition;
            return true;
        }

        if (!layout.TryMapScreenToGameCanvas(screenPosition.X, screenPosition.Y, out LayoutPoint mapped))
        {
            canvasPosition = default;
            return false;
        }

        canvasPosition = new Vector2(mapped.X, mapped.Y);
        return true;
    }

    /// <summary>Affine mapping from outer physical screen coordinates to 320x200 canvas coordinates without bounds rejection.</summary>
    public Vector2 MapScreenToGameCanvasUnclamped(Vector2 screenPosition)
    {
        if (!IsMobilePlatform || mobileLayout is not { } layout)
            return screenPosition;

        LayoutPoint mapped = layout.MapScreenToGameCanvasUnclamped(screenPosition.X, screenPosition.Y);
        return new Vector2(mapped.X, mapped.Y);
    }

    /// <summary>Maps 320x200 logical game canvas coordinates to outer physical screen coordinates.</summary>
    public Vector2 MapGameCanvasToScreen(Vector2 canvasPosition)
    {
        if (!IsMobilePlatform || mobileLayout is not { } layout)
            return canvasPosition;

        LayoutPoint mapped = layout.MapGameCanvasToScreen(canvasPosition.X, canvasPosition.Y);
        return new Vector2(mapped.X, mapped.Y);
    }

    private void InitializeMobileViewportLayer()
    {
        if (!IsMobilePlatform)
            return;

        ReleaseMobileViewportLayer();

        var letterbox = new ColorRect
        {
            Name = "MobileLetterboxBackground",
            Color = Colors.Black,
            ZIndex = -100,
            Position = Vector2.Zero,
            Size = new Vector2(DefaultWindowedWidth, DefaultWindowedHeight),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        AddChild(letterbox);
        mobileLetterboxBackground = letterbox;

        var subViewport = new SubViewport
        {
            Name = "MobileGameSubViewport",
            Size = new Vector2I(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight),
            Disable3D = true,
            TransparentBg = false,
            RenderTargetClearMode = SubViewport.ClearMode.Always,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            CanvasItemDefaultTextureFilter = Viewport.DefaultCanvasItemTextureFilter.Nearest,
            HandleInputLocally = false,
        };
        AddChild(subViewport);
        mobileGameSubViewport = subViewport;

        var displayRect = new TextureRect
        {
            Name = "MobileGameDisplayRect",
            ZIndex = 0,
            Position = Vector2.Zero,
            Size = new Vector2(DefaultWindowedWidth, DefaultWindowedHeight),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            TextureFilter = TextureFilterEnum.Nearest,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Texture = subViewport.GetTexture(),
        };
        AddChild(displayRect);
        mobileGameDisplayRect = displayRect;

        var outerHud = new Node2D
        {
            Name = "MobileOuterHudRoot",
            ZIndex = 100,
        };
        AddChild(outerHud);
        mobileOuterHudRoot = outerHud;

        if (GetWindow() is { } window && GodotObject.IsInstanceValid(window))
        {
            observedMobileWindow = window;
            window.SizeChanged += OnMobileWindowSizeChanged;
        }

        RefreshMobileViewportLayout();
    }

    private void OnMobileWindowSizeChanged()
    {
        if (IsMobilePlatform && !exited)
            RefreshMobileViewportLayout();
    }

    private static int? TryReadRuntimeScreenDpi()
    {
        if (IsHeadlessDisplay())
            return null;

        int screenIndex = DisplayServer.WindowGetCurrentScreen();
        if (screenIndex < 0)
            return null;

        int rawDpi = DisplayServer.ScreenGetDpi(screenIndex);
        return rawDpi > 0 ? rawDpi : null;
    }

    private void SyncMobileViewportLayoutIfDisplayChanged()
    {
        if (!IsMobilePlatform || mobileWindowSizeOverride is not null)
            return;

        bool needsRefresh = false;
        if (GetWindow() is { } window && GodotObject.IsInstanceValid(window) && window.Size != lastObservedMobileWindowSize)
            needsRefresh = true;

        if (!needsRefresh && !IsHeadlessDisplay())
        {
            if (mobileSafeAreaOverride is null && DisplayServer.GetDisplaySafeArea() != lastObservedMobileSafeArea)
                needsRefresh = true;
            else if (mobileDpiOverride is null && TryReadRuntimeScreenDpi() != lastObservedMobileScreenDpi)
                needsRefresh = true;
        }

        if (needsRefresh)
            RefreshMobileViewportLayout();
    }

    private void RefreshMobileViewportLayout()
    {
        if (!IsMobilePlatform)
            return;

        int screenW = DefaultWindowedWidth;
        int screenH = DefaultWindowedHeight;

        if (mobileWindowSizeOverride is { X: > 0, Y: > 0 } forcedSize)
        {
            screenW = forcedSize.X;
            screenH = forcedSize.Y;
        }
        else if (GetWindow() is { } window && GodotObject.IsInstanceValid(window))
        {
            lastObservedMobileWindowSize = window.Size;
            if (window.Size.X >= PalOffscreenCompositor.LogicalWidth && window.Size.Y >= PalOffscreenCompositor.LogicalHeight)
            {
                screenW = window.Size.X;
                screenH = window.Size.Y;
            }
        }

        MobileSafeArea? safeArea = null;
        if (mobileSafeAreaOverride is { Size: { X: > 0, Y: > 0 } } forcedSafe)
        {
            safeArea = new MobileSafeArea(
                forcedSafe.Position.X,
                forcedSafe.Position.Y,
                forcedSafe.Size.X,
                forcedSafe.Size.Y);
        }
        else if (mobileWindowSizeOverride is null && !IsHeadlessDisplay())
        {
            Rect2I displaySafe = DisplayServer.GetDisplaySafeArea();
            lastObservedMobileSafeArea = displaySafe;
            if (displaySafe.Size.X > 0 && displaySafe.Size.Y > 0)
            {
                safeArea = new MobileSafeArea(
                    displaySafe.Position.X,
                    displaySafe.Position.Y,
                    displaySafe.Size.X,
                    displaySafe.Size.Y);
            }
        }

        float? screenDpi = null;
        if (mobileDpiOverride is { } forcedDpi)
        {
            screenDpi = forcedDpi;
        }
        else if (mobileWindowSizeOverride is null && !IsHeadlessDisplay())
        {
            int? runtimeDpi = TryReadRuntimeScreenDpi();
            lastObservedMobileScreenDpi = runtimeDpi;
            screenDpi = runtimeDpi;
        }

        MobileViewportLayoutResult layout = MobileViewportLayout.Compute(
            screenW,
            screenH,
            safeArea,
            desktopSettings.Mobile.ScaleMode,
            dpi: screenDpi,
            hudScalePercent: desktopSettings.Mobile.TouchHudScalePercent);
        mobileLayout = layout;

        if (mobileLetterboxBackground is not null && GodotObject.IsInstanceValid(mobileLetterboxBackground))
        {
            mobileLetterboxBackground.Position = Vector2.Zero;
            mobileLetterboxBackground.Size = new Vector2(layout.ScreenWidth, layout.ScreenHeight);
        }

        if (mobileGameDisplayRect is not null && GodotObject.IsInstanceValid(mobileGameDisplayRect))
        {
            mobileGameDisplayRect.Position = new Vector2(layout.GameRect.X, layout.GameRect.Y);
            mobileGameDisplayRect.Size = new Vector2(layout.GameRect.Width, layout.GameRect.Height);
        }

        if (mobileOuterHud is not null && GodotObject.IsInstanceValid(mobileOuterHud))
            mobileOuterHud.ApplyLayout(layout);

        if (mobileOuterJoystickHud is not null && GodotObject.IsInstanceValid(mobileOuterJoystickHud))
            mobileOuterJoystickHud.ApplyLayout(layout);

        if (mobileSettingsPanel is not null && GodotObject.IsInstanceValid(mobileSettingsPanel))
            mobileSettingsPanel.ApplyViewportLayout(layout);

        if (mobileExitConfirmDialog is not null && GodotObject.IsInstanceValid(mobileExitConfirmDialog))
            mobileExitConfirmDialog.ApplyViewportLayout(layout);
    }

    private void ReleaseMobileViewportLayer()
    {
        if (observedMobileWindow is not null && GodotObject.IsInstanceValid(observedMobileWindow))
            observedMobileWindow.SizeChanged -= OnMobileWindowSizeChanged;
        observedMobileWindow = null;
        lastObservedMobileWindowSize = default;
        lastObservedMobileSafeArea = null;
        lastObservedMobileScreenDpi = null;

        if (mobileGameDisplayRect is not null && GodotObject.IsInstanceValid(mobileGameDisplayRect))
        {
            mobileGameDisplayRect.Texture = null;
            mobileGameDisplayRect.GetParent()?.RemoveChild(mobileGameDisplayRect);
            mobileGameDisplayRect.Free();
        }
        mobileGameDisplayRect = null;

        if (mobileOuterHudRoot is not null && GodotObject.IsInstanceValid(mobileOuterHudRoot))
        {
            mobileOuterHudRoot.GetParent()?.RemoveChild(mobileOuterHudRoot);
            mobileOuterHudRoot.Free();
        }
        mobileOuterHudRoot = null;

        if (mobileLetterboxBackground is not null && GodotObject.IsInstanceValid(mobileLetterboxBackground))
        {
            mobileLetterboxBackground.GetParent()?.RemoveChild(mobileLetterboxBackground);
            mobileLetterboxBackground.Free();
        }
        mobileLetterboxBackground = null;

        if (mobileGameSubViewport is not null && GodotObject.IsInstanceValid(mobileGameSubViewport))
        {
            mobileGameSubViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            mobileGameSubViewport.GetParent()?.RemoveChild(mobileGameSubViewport);
            mobileGameSubViewport.Free();
        }
        mobileGameSubViewport = null;
        mobileLayout = null;
    }

    private InputEvent CloneTouchEventForGameCanvas(InputEvent @event, Vector2 mappedCanvasPosition)
    {
        if (@event is InputEventScreenTouch touch)
        {
            return new InputEventScreenTouch
            {
                Index = touch.Index,
                Position = mappedCanvasPosition,
                Pressed = touch.Pressed,
                Canceled = touch.Canceled,
                DoubleTap = touch.DoubleTap,
                Device = touch.Device,
            };
        }

        if (@event is InputEventScreenDrag drag)
        {
            Vector2 scaledRelative = drag.Relative;
            if (mobileLayout is { GameRect: { Width: > 0f, Height: > 0f } gameRect })
            {
                scaledRelative = new Vector2(
                    drag.Relative.X * MobileViewportLayout.LogicalWidth / gameRect.Width,
                    drag.Relative.Y * MobileViewportLayout.LogicalHeight / gameRect.Height);
            }

            return new InputEventScreenDrag
            {
                Index = drag.Index,
                Position = mappedCanvasPosition,
                Relative = scaledRelative,
                Velocity = drag.Velocity,
                Tilt = drag.Tilt,
                Pressure = drag.Pressure,
                PenInverted = drag.PenInverted,
                Device = drag.Device,
            };
        }

        return @event;
    }
}
