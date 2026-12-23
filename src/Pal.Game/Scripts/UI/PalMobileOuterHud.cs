using System;
using Godot;
using Pal.Core.Input;
using Pal.Core.Settings;
using Pal.Game.Mobile;

namespace Pal.Game.UI;

/// <summary>
/// Outer 1:1 physical-pixel fullscreen HD HUD mounted under <see cref="Main.MobileOuterHudRoot"/> on Android (#707).
/// Hosts the right safe-area procedural vector ⚙ settings gear entry (and provides the modular outer HUD host
/// for downstream #708 left joystick and #709 right context/interact icons).
/// </summary>
public sealed partial class PalMobileOuterHud : Node2D
{
    private MobileSettings mobileSettings = MobileSettings.Default;
    private Rect2 settingsGearRect;
    private bool isGearButtonEnabled = true;
    private int? settingsGearFinger;

    /// <summary>Outer physical-pixel hit rectangle of the ⚙ settings gear button (<see cref="MobileViewportLayoutResult.SettingsGearSlot"/>).</summary>
    public Rect2 SettingsGearRect => settingsGearRect;

    /// <summary>True when the ⚙ settings gear button can be activated (disabled only during scene-transition fade frames).</summary>
    public bool IsGearButtonEnabled => isGearButtonEnabled;

    /// <summary>True when the ⚙ settings gear button is visible (stays reachable even when <see cref="TouchHudVisibility.Hidden"/>).</summary>
    public bool IsGearButtonVisible => Visible && settingsGearRect.Size.X > 0f && settingsGearRect.Size.Y > 0f;

    /// <summary>True while a finger is currently holding the ⚙ settings gear button.</summary>
    public bool IsGearButtonPressed => settingsGearFinger.HasValue;

    /// <summary>Current applied HUD alpha synced live from <see cref="MobileSettings.TouchHudOpacity"/>.</summary>
    public float AppliedOpacity => Modulate.A;

    /// <summary>Count of haptic taps triggered by outer HUD interactions.</summary>
    public int HapticTriggerCount { get; private set; }

    /// <summary>Raised when the player taps the enabled ⚙ settings gear button.</summary>
    public event Action? SettingsGearPressed;

    public PalMobileOuterHud()
    {
        Name = "PalMobileOuterHud";
        Visible = true;
    }

    public void ApplyLayout(MobileViewportLayoutResult layout)
    {
        Rect2 nextGearRect = ToRect2(layout.SettingsGearSlot);
        if (settingsGearRect == nextGearRect)
            return;

        settingsGearRect = nextGearRect;
        QueueRedraw();
    }

    public void ApplySettings(MobileSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        mobileSettings = settings.Normalize();
        float alpha = mobileSettings.TouchHudOpacity / 100f;
        Modulate = new Color(1f, 1f, 1f, alpha);
        QueueRedraw();
    }

    public void SetGearButtonEnabled(bool enabled)
    {
        if (isGearButtonEnabled == enabled)
            return;

        isGearButtonEnabled = enabled;
        if (!enabled && settingsGearFinger.HasValue)
            settingsGearFinger = null;
        QueueRedraw();
    }

    /// <summary>
    /// Handles outer physical-pixel touch events for outer fullscreen HUD controls.
    /// Explicitly ignores emulated mouse events (<see cref="TouchInputGuard.IsEmulatedMouse"/>).
    /// </summary>
    public bool HandleInput(InputEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        if (TouchInputGuard.IsEmulatedMouse(@event))
            return false;

        if (!Visible)
            return false;

        if (@event is InputEventScreenTouch touch)
            return HandleScreenTouch(touch);

        if (@event is InputEventScreenDrag drag)
            return HandleScreenDrag(drag);

        return false;
    }

    /// <summary>Atomically releases all touch finger slots owned by the outer HUD.</summary>
    public void ReleaseAllOwnedTouchSlots()
    {
        if (!settingsGearFinger.HasValue)
            return;

        settingsGearFinger = null;
        QueueRedraw();
    }

    private bool HandleScreenTouch(InputEventScreenTouch touch)
    {
        int finger = touch.Index;

        if (touch.Canceled)
        {
            if (settingsGearFinger == finger)
            {
                settingsGearFinger = null;
                QueueRedraw();
                return true;
            }
            return false;
        }

        if (touch.Pressed)
        {
            if (IsGearButtonVisible && settingsGearRect.HasPoint(touch.Position))
            {
                if (isGearButtonEnabled)
                {
                    settingsGearFinger = finger;
                    QueueRedraw();
                    TriggerHapticsIfEnabled();
                    SettingsGearPressed?.Invoke();
                }
                return true;
            }
            return false;
        }

        // Release
        if (settingsGearFinger == finger)
        {
            settingsGearFinger = null;
            QueueRedraw();
            return true;
        }

        return false;
    }

    private bool HandleScreenDrag(InputEventScreenDrag drag) =>
        settingsGearFinger == drag.Index;

    private void TriggerHapticsIfEnabled()
    {
        if (TouchInputGuard.TryVibrateTap(mobileSettings.HapticsEnabled))
            HapticTriggerCount++;
    }

    public override void _Draw()
    {
        if (!Visible || settingsGearRect.Size.X <= 0f || settingsGearRect.Size.Y <= 0f)
            return;

        bool pressed = settingsGearFinger.HasValue;
        PalMobileOuterIconPainter.DrawCircularButtonBackdrop(this, settingsGearRect, pressed, isGearButtonEnabled);
        PalMobileOuterIconPainter.DrawGearIcon(this, settingsGearRect, pressed, isGearButtonEnabled);
    }

    private static Rect2 ToRect2(LayoutRect rect) =>
        new(rect.X, rect.Y, rect.Width, rect.Height);
}
