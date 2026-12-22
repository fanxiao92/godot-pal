using System;
using System.IO;
using Godot;
using Pal.Core.Settings;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.UI;

/// <summary>
/// Android shell-level top-right gear button (9x9 pixel icon) and centered 6-row single-page
/// Mobile Settings Panel on the native 320x200 pixel layer (#668):
/// - Gear button at reserved rightmost top corner (x=303..318, y=2..17), ZIndex=240 (above HUD 220, below exit confirm 250)
/// - Disabled ONLY during scene-transition fade frames
/// - Centered 6-row modal with top-right '×' close button and dim backdrop:
///   1. 虚拟触控: 自动 / 隐藏
///   2. 按键透明度: 40% / 60% / 80% / 100%
///   3. 触觉反馈: 开 / 关
///   4. 画面缩放: 等比铺满 / 整数像素
///   5. 声音开关: 音乐:开/关 + 音效:开/关
///   6. 主音量: [ - ] XX% [ + ] (10% step)
/// - Strict ADR-0015 bitmap font rendering (zero system fonts) and explicit emulated-mouse ignore.
/// </summary>
public sealed partial class PalMobileSettingsPanel : Node2D
{
    public const int PanelZIndex = 240;
    public const byte NormalTextPaletteIndex = 0x4F;
    public const byte HighlightTextPaletteIndex = 0x2D;
    public const byte MutedTextPaletteIndex = 0x1A;

    /// <summary>Reserved rightmost top corner hit area (x=303..319, y=2..18) containing the 9x9 pixel gear icon.</summary>
    public static readonly Rect2 DefaultGearButtonRect = new(303f, 2f, 16f, 16f);

    /// <summary>Centered 6-row modal frame on the 320x200 logical canvas.</summary>
    public static readonly Rect2 DefaultPanelRect = new(20f, 18f, 280f, 164f);

    /// <summary>Top-right pixel '×' close button inside the modal header.</summary>
    public static readonly Rect2 DefaultCloseButtonRect = new(278f, 21f, 16f, 14f);

    // Row 1: 虚拟触控
    public static readonly Rect2 DefaultTouchAutoRect = new(132f, 40f, 76f, 18f);
    public static readonly Rect2 DefaultTouchHiddenRect = new(214f, 40f, 76f, 18f);

    // Row 2: 按键透明度
    public static readonly Rect2[] DefaultOpacityRects =
    [
        new(132f, 62f, 37f, 18f),
        new(172f, 62f, 37f, 18f),
        new(212f, 62f, 37f, 18f),
        new(252f, 62f, 38f, 18f),
    ];

    // Row 3: 触觉反馈
    public static readonly Rect2 DefaultHapticsOnRect = new(132f, 84f, 76f, 18f);
    public static readonly Rect2 DefaultHapticsOffRect = new(214f, 84f, 76f, 18f);

    // Row 4: 画面缩放
    public static readonly Rect2 DefaultScaleFractionalRect = new(132f, 106f, 76f, 18f);
    public static readonly Rect2 DefaultScaleIntegerRect = new(214f, 106f, 76f, 18f);

    // Row 5: 声音开关 (merged single row: 音乐 + 音效)
    public static readonly Rect2 DefaultMusicToggleRect = new(132f, 128f, 76f, 18f);
    public static readonly Rect2 DefaultSoundToggleRect = new(214f, 128f, 76f, 18f);

    // Row 6: 主音量
    public static readonly Rect2 DefaultMasterVolumeDownRect = new(132f, 150f, 32f, 18f);
    public static readonly Rect2 DefaultMasterVolumeValueRect = new(168f, 150f, 86f, 18f);
    public static readonly Rect2 DefaultMasterVolumeUpRect = new(258f, 150f, 32f, 18f);

    private static readonly int[] OpacitySteps = [40, 60, 80, 100];

    // 9x9 pixel gear icon bitmap (1 = lit pixel, 0 = transparent)
    private static readonly string[] GearIcon9x9 =
    [
        "...###...",
        ".#.###.#.",
        ".#######.",
        "###...###",
        "###...###",
        "###...###",
        ".#######.",
        ".#.###.#.",
        "...###...",
    ];

    // 7x7 pixel close '×' icon bitmap
    private static readonly string[] CloseIcon7x7 =
    [
        "#.....#",
        ".#...#.",
        "..#.#..",
        "...#...",
        "..#.#..",
        ".#...#.",
        "#.....#",
    ];

    private static readonly Color BackdropColor = new(0.0f, 0.0f, 0.0f, 0.56f);
    private static readonly Color PanelFillColor = new(0.07f, 0.09f, 0.16f, 0.94f);
    private static readonly Color PanelBorderColor = new(0.88f, 0.92f, 0.98f, 0.95f);
    private static readonly Color HeaderSeparatorColor = new(0.45f, 0.52f, 0.64f, 0.75f);
    private static readonly Color GearFillEnabledColor = new(0.06f, 0.08f, 0.14f, 0.66f);
    private static readonly Color GearFillDisabledColor = new(0.06f, 0.08f, 0.14f, 0.28f);
    private static readonly Color GearIconEnabledColor = new(0.92f, 0.95f, 1.0f, 0.95f);
    private static readonly Color GearIconDisabledColor = new(0.55f, 0.58f, 0.64f, 0.45f);
    private static readonly Color ButtonNormalFillColor = new(0.11f, 0.14f, 0.24f, 0.90f);
    private static readonly Color ButtonSelectedFillColor = new(0.24f, 0.19f, 0.06f, 0.95f);
    private static readonly Color ButtonNormalBorderColor = new(0.62f, 0.68f, 0.80f, 0.85f);
    private static readonly Color ButtonSelectedBorderColor = new(1.0f, 0.84f, 0.24f, 1.0f);

    private readonly PalIndexedTextBuffer textBuffer;
    private readonly TextureRect textRect;

    private PalDialogueFont? font;
    private DesktopSettings settings = DesktopSettings.Default;
    private bool isPanelOpen;
    private bool isGearButtonEnabled = true;
    private bool textDirty = true;
    private bool disposed;

    public Rect2 GearButtonRect => DefaultGearButtonRect;
    public Rect2 PanelRect => DefaultPanelRect;
    public Rect2 CloseButtonRect => DefaultCloseButtonRect;
    public Rect2 TouchAutoRect => DefaultTouchAutoRect;
    public Rect2 TouchHiddenRect => DefaultTouchHiddenRect;
    public Rect2[] OpacityRects => DefaultOpacityRects;
    public Rect2 HapticsOnRect => DefaultHapticsOnRect;
    public Rect2 HapticsOffRect => DefaultHapticsOffRect;
    public Rect2 ScaleFractionalRect => DefaultScaleFractionalRect;
    public Rect2 ScaleIntegerRect => DefaultScaleIntegerRect;
    public Rect2 MusicToggleRect => DefaultMusicToggleRect;
    public Rect2 SoundToggleRect => DefaultSoundToggleRect;
    public Rect2 MasterVolumeDownRect => DefaultMasterVolumeDownRect;
    public Rect2 MasterVolumeUpRect => DefaultMasterVolumeUpRect;

    public bool IsPanelOpen => isPanelOpen;
    public bool IsGearButtonEnabled => isGearButtonEnabled;
    public DesktopSettings CurrentSettings => settings;
    public PalIndexedTextBuffer TextBuffer => textBuffer;
    public int HapticTriggerCount { get; private set; }

    public event Action? OpenRequested;
    public event Action? CloseRequested;
    public event Action<DesktopSettings>? SettingsChanged;

    public PalMobileSettingsPanel(PalUiLutContext sharedLutContext, PalDialogueFont? font)
    {
        ArgumentNullException.ThrowIfNull(sharedLutContext);

        Name = "PalMobileSettingsPanel";
        ZIndex = PanelZIndex;
        TextureFilter = TextureFilterEnum.Nearest;
        Visible = true;

        this.font = font;

        textBuffer = new PalIndexedTextBuffer(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight);
        textRect = new TextureRect
        {
            Name = "MobileSettingsPanelText",
            Position = Vector2.Zero,
            Size = new Vector2(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Texture = textBuffer.Texture,
            Material = sharedLutContext.SharedTextMaterial,
        };
        AddChild(textRect);
    }

    public void BindFont(PalDialogueFont? dialogueFont)
    {
        if (ReferenceEquals(font, dialogueFont))
            return;
        font = dialogueFont;
        textDirty = true;
        RebuildTextBufferIfDirty();
    }

    public void ApplySettings(DesktopSettings updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        DesktopSettings normalized = updated.Normalize();
        if (Equals(settings, normalized))
            return;
        settings = normalized;
        textDirty = true;
        RebuildTextBufferIfDirty();
        QueueRedraw();
    }

    public void SetGearButtonEnabled(bool enabled)
    {
        if (isGearButtonEnabled == enabled)
            return;
        isGearButtonEnabled = enabled;
        QueueRedraw();
    }

    public void SetPanelOpen(bool open)
    {
        if (isPanelOpen == open)
            return;
        isPanelOpen = open;
        textDirty = true;
        RebuildTextBufferIfDirty();
        QueueRedraw();
    }

    /// <summary>Handles native touch events for the gear button and centered settings modal.
    /// Explicitly ignores emulated mouse events (<see cref="TouchInputGuard.IsEmulatedMouse"/>).</summary>
    public bool HandleInput(InputEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        if (TouchInputGuard.IsEmulatedMouse(@event))
            return false;

        if (@event is not InputEventScreenTouch and not InputEventScreenDrag)
            return false;

        if (!isPanelOpen)
        {
            if (@event is InputEventScreenTouch { Pressed: true, Canceled: false } touch
                && DefaultGearButtonRect.HasPoint(touch.Position))
            {
                if (isGearButtonEnabled)
                {
                    TriggerHapticsIfEnabled();
                    OpenRequested?.Invoke();
                }
                return true;
            }
            return false;
        }

        // While panel is open, consume ALL touch/drag events so nothing leaks to underlying layers.
        if (@event is InputEventScreenTouch { Pressed: true, Canceled: false } modalTouch)
            HandleModalTap(modalTouch.Position);

        return true;
    }

    private void HandleModalTap(Vector2 pos)
    {
        // Close on '×' button or dim backdrop outside panel box
        if (!DefaultPanelRect.HasPoint(pos) || DefaultCloseButtonRect.HasPoint(pos))
        {
            TriggerHapticsIfEnabled();
            CloseRequested?.Invoke();
            return;
        }

        // Row 1: 虚拟触控
        if (DefaultTouchAutoRect.HasPoint(pos))
        {
            EmitUpdatedSettings(settings with { Mobile = settings.Mobile with { TouchHudVisibility = TouchHudVisibility.Auto } });
            return;
        }
        if (DefaultTouchHiddenRect.HasPoint(pos))
        {
            EmitUpdatedSettings(settings with { Mobile = settings.Mobile with { TouchHudVisibility = TouchHudVisibility.Hidden } });
            return;
        }

        // Row 2: 按键透明度
        for (int i = 0; i < DefaultOpacityRects.Length; i++)
        {
            if (DefaultOpacityRects[i].HasPoint(pos))
            {
                EmitUpdatedSettings(settings with { Mobile = settings.Mobile with { TouchHudOpacity = OpacitySteps[i] } });
                return;
            }
        }

        // Row 3: 触觉反馈
        if (DefaultHapticsOnRect.HasPoint(pos))
        {
            EmitUpdatedSettings(settings with { Mobile = settings.Mobile with { HapticsEnabled = true } });
            return;
        }
        if (DefaultHapticsOffRect.HasPoint(pos))
        {
            EmitUpdatedSettings(settings with { Mobile = settings.Mobile with { HapticsEnabled = false } });
            return;
        }

        // Row 4: 画面缩放
        if (DefaultScaleFractionalRect.HasPoint(pos))
        {
            EmitUpdatedSettings(settings with { Mobile = settings.Mobile with { ScaleMode = MobileScaleMode.Fractional } });
            return;
        }
        if (DefaultScaleIntegerRect.HasPoint(pos))
        {
            EmitUpdatedSettings(settings with { Mobile = settings.Mobile with { ScaleMode = MobileScaleMode.Integer } });
            return;
        }

        // Row 5: 声音开关 (merged single row)
        if (DefaultMusicToggleRect.HasPoint(pos))
        {
            EmitUpdatedSettings(settings with { MusicMuted = !settings.MusicMuted });
            return;
        }
        if (DefaultSoundToggleRect.HasPoint(pos))
        {
            EmitUpdatedSettings(settings with { SoundMuted = !settings.SoundMuted });
            return;
        }

        // Row 6: 主音量 (10% step, synced with ExplorationMenuSession)
        if (DefaultMasterVolumeDownRect.HasPoint(pos))
        {
            int nextPercent = Math.Clamp(settings.MasterVolumePercent - 10, 0, 100);
            EmitUpdatedSettings(settings with { MasterVolume = DesktopSettings.PercentToVolume(nextPercent) });
            return;
        }
        if (DefaultMasterVolumeUpRect.HasPoint(pos))
        {
            int nextPercent = Math.Clamp(settings.MasterVolumePercent + 10, 0, 100);
            EmitUpdatedSettings(settings with { MasterVolume = DesktopSettings.PercentToVolume(nextPercent) });
            return;
        }
    }

    private void EmitUpdatedSettings(DesktopSettings updated)
    {
        DesktopSettings normalized = updated.Normalize();
        settings = normalized;
        TriggerHapticsIfEnabled();
        textDirty = true;
        RebuildTextBufferIfDirty();
        QueueRedraw();
        SettingsChanged?.Invoke(normalized);
    }

    private void TriggerHapticsIfEnabled()
    {
        if (!settings.Mobile.HapticsEnabled)
            return;
        HapticTriggerCount++;
        if (OS.HasFeature("android") && !DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase))
            Input.VibrateHandheld(15);
    }

    private void RebuildTextBufferIfDirty()
    {
        if (!textDirty || disposed)
            return;

        textDirty = false;
        textBuffer.Clear();

        if (!isPanelOpen || font is null)
        {
            textBuffer.Commit();
            return;
        }

        // Header title
        textBuffer.DrawText(font, "设置", 28, 20, HighlightTextPaletteIndex, withShadow: true);

        // Row labels
        textBuffer.DrawText(font, "虚拟触控", 28, 41, NormalTextPaletteIndex, withShadow: true);
        textBuffer.DrawText(font, "按键透明度", 28, 63, NormalTextPaletteIndex, withShadow: true);
        textBuffer.DrawText(font, "触觉反馈", 28, 85, NormalTextPaletteIndex, withShadow: true);
        textBuffer.DrawText(font, "画面缩放", 28, 107, NormalTextPaletteIndex, withShadow: true);
        textBuffer.DrawText(font, "声音开关", 28, 129, NormalTextPaletteIndex, withShadow: true);
        textBuffer.DrawText(font, "主音量", 28, 151, NormalTextPaletteIndex, withShadow: true);

        // Row 1 options
        DrawCenteredText(DefaultTouchAutoRect, "自动",
            settings.Mobile.TouchHudVisibility == TouchHudVisibility.Auto ? HighlightTextPaletteIndex : NormalTextPaletteIndex);
        DrawCenteredText(DefaultTouchHiddenRect, "隐藏",
            settings.Mobile.TouchHudVisibility == TouchHudVisibility.Hidden ? HighlightTextPaletteIndex : NormalTextPaletteIndex);

        // Row 2 options
        for (int i = 0; i < DefaultOpacityRects.Length; i++)
        {
            int pct = OpacitySteps[i];
            DrawCenteredText(DefaultOpacityRects[i], $"{pct}%",
                settings.Mobile.TouchHudOpacity == pct ? HighlightTextPaletteIndex : NormalTextPaletteIndex);
        }

        // Row 3 options
        DrawCenteredText(DefaultHapticsOnRect, "开",
            settings.Mobile.HapticsEnabled ? HighlightTextPaletteIndex : NormalTextPaletteIndex);
        DrawCenteredText(DefaultHapticsOffRect, "关",
            !settings.Mobile.HapticsEnabled ? HighlightTextPaletteIndex : NormalTextPaletteIndex);

        // Row 4 options
        DrawCenteredText(DefaultScaleFractionalRect, "等比铺满",
            settings.Mobile.ScaleMode == MobileScaleMode.Fractional ? HighlightTextPaletteIndex : NormalTextPaletteIndex);
        DrawCenteredText(DefaultScaleIntegerRect, "整数像素",
            settings.Mobile.ScaleMode == MobileScaleMode.Integer ? HighlightTextPaletteIndex : NormalTextPaletteIndex);

        // Row 5 merged audio toggles
        string musicText = settings.MusicMuted ? "音乐:关" : "音乐:开";
        string soundText = settings.SoundMuted ? "音效:关" : "音效:开";
        DrawCenteredText(DefaultMusicToggleRect, musicText,
            settings.MusicMuted ? MutedTextPaletteIndex : HighlightTextPaletteIndex);
        DrawCenteredText(DefaultSoundToggleRect, soundText,
            settings.SoundMuted ? MutedTextPaletteIndex : HighlightTextPaletteIndex);

        // Row 6 master volume stepper
        DrawCenteredText(DefaultMasterVolumeDownRect, "-", NormalTextPaletteIndex);
        DrawCenteredText(DefaultMasterVolumeValueRect, $"{settings.MasterVolumePercent}%", HighlightTextPaletteIndex);
        DrawCenteredText(DefaultMasterVolumeUpRect, "+", NormalTextPaletteIndex);

        textBuffer.Commit();
    }

    private void DrawCenteredText(Rect2 rect, string text, byte colorIndex)
    {
        if (font is null || string.IsNullOrEmpty(text))
            return;

        int textWidth = MeasureTextWidth(font, text);
        int x = (int)MathF.Floor(rect.Position.X + (rect.Size.X - textWidth) * 0.5f);
        int y = (int)MathF.Floor(rect.Position.Y + (rect.Size.Y - font.LineHeight) * 0.5f);
        textBuffer.DrawText(font, text, x, y, colorIndex, withShadow: true);
    }

    private static int MeasureTextWidth(PalDialogueFont dialogueFont, string text)
    {
        int width = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            try { width += dialogueFont.GetGlyph(rune.Value).Width; }
            catch (InvalidDataException error) { throw new InvalidDataException($"{dialogueFont.ResourcePath}: {error.Message}", error); }
        }
        return width;
    }

    public override void _Draw()
    {
        if (!Visible)
            return;

        // Always draw top-right 9x9 pixel gear button
        DrawGearButton();

        if (!isPanelOpen)
            return;

        // 1. Full-screen semi-transparent dim backdrop
        DrawRect(new Rect2(0f, 0f, PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight),
            BackdropColor, filled: true);

        // 2. Centered modal panel box + header divider
        DrawRect(DefaultPanelRect, PanelFillColor, filled: true);
        DrawRect(DefaultPanelRect, PanelBorderColor, filled: false, width: 1f);
        DrawLine(new Vector2(DefaultPanelRect.Position.X + 4f, 37f),
            new Vector2(DefaultPanelRect.End.X - 4f, 37f), HeaderSeparatorColor, width: 1f);

        // 3. Top-right '×' close button
        DrawOptionBox(DefaultCloseButtonRect, selected: false);
        DrawPixelPattern(CloseIcon7x7, DefaultCloseButtonRect.Position.X + 4f, DefaultCloseButtonRect.Position.Y + 3f, PanelBorderColor);

        // 4. Row 1: 虚拟触控
        DrawOptionBox(DefaultTouchAutoRect, settings.Mobile.TouchHudVisibility == TouchHudVisibility.Auto);
        DrawOptionBox(DefaultTouchHiddenRect, settings.Mobile.TouchHudVisibility == TouchHudVisibility.Hidden);

        // 5. Row 2: 按键透明度
        for (int i = 0; i < DefaultOpacityRects.Length; i++)
            DrawOptionBox(DefaultOpacityRects[i], settings.Mobile.TouchHudOpacity == OpacitySteps[i]);

        // 6. Row 3: 触觉反馈
        DrawOptionBox(DefaultHapticsOnRect, settings.Mobile.HapticsEnabled);
        DrawOptionBox(DefaultHapticsOffRect, !settings.Mobile.HapticsEnabled);

        // 7. Row 4: 画面缩放
        DrawOptionBox(DefaultScaleFractionalRect, settings.Mobile.ScaleMode == MobileScaleMode.Fractional);
        DrawOptionBox(DefaultScaleIntegerRect, settings.Mobile.ScaleMode == MobileScaleMode.Integer);

        // 8. Row 5: 声音开关
        DrawOptionBox(DefaultMusicToggleRect, !settings.MusicMuted);
        DrawOptionBox(DefaultSoundToggleRect, !settings.SoundMuted);

        // 9. Row 6: 主音量 stepper
        DrawOptionBox(DefaultMasterVolumeDownRect, selected: false);
        DrawOptionBox(DefaultMasterVolumeUpRect, selected: false);
    }

    private void DrawGearButton()
    {
        Color fill = isGearButtonEnabled ? GearFillEnabledColor : GearFillDisabledColor;
        Color border = isGearButtonEnabled ? ButtonNormalBorderColor : GearIconDisabledColor;
        Color icon = isGearButtonEnabled ? GearIconEnabledColor : GearIconDisabledColor;

        DrawRect(DefaultGearButtonRect, fill, filled: true);
        DrawRect(DefaultGearButtonRect, border, filled: false, width: 1f);
        // Center 9x9 pixel gear inside 16x16 hit rect
        DrawPixelPattern(GearIcon9x9, DefaultGearButtonRect.Position.X + 3f, DefaultGearButtonRect.Position.Y + 3f, icon);
    }

    private void DrawOptionBox(Rect2 rect, bool selected)
    {
        DrawRect(rect, selected ? ButtonSelectedFillColor : ButtonNormalFillColor, filled: true);
        DrawRect(rect, selected ? ButtonSelectedBorderColor : ButtonNormalBorderColor, filled: false, width: 1f);
    }

    private void DrawPixelPattern(string[] rows, float originX, float originY, Color color)
    {
        for (int y = 0; y < rows.Length; y++)
        {
            string row = rows[y];
            for (int x = 0; x < row.Length; x++)
            {
                if (row[x] == '#')
                    DrawRect(new Rect2(originX + x, originY + y, 1f, 1f), color, filled: true);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            textBuffer.Dispose();
        }
        base.Dispose(disposing);
    }
}
