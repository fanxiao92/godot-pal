using System;
using Godot;
using Pal.Core.Events;
using Pal.Core.Input;
using Pal.Core.Settings;
using Pal.Game.Mobile;

namespace Pal.Game.UI;

/// <summary>
/// Outer 1:1 physical-pixel fullscreen HD HUD mounted under <see cref="Main.MobileOuterHudRoot"/> on Android (#707, #709).
/// Hosts the right safe-area pure-graphic procedural vector icon system (zero system fonts):
/// - Top slot (<see cref="MobileViewportLayoutResult.SettingsGearSlot"/>): ⚙ Settings gear (always reachable unless scene-fade active)
/// - Context slot (<see cref="MobileViewportLayoutResult.ContextActionSlot"/>): 📜 System Menu / ↩ Back / ⏭ Skip (hidden during plain dialogue)
/// - Bottom slot (<see cref="MobileViewportLayoutResult.InteractActionSlot"/>): 💬 Talk / 📦 Open / 🔍 Investigate (only near searchable exploration targets)
/// </summary>
public sealed partial class PalMobileOuterHud : Node2D
{
    private readonly LogicalInputState logicalInput;

    private MobileSettings mobileSettings = MobileSettings.Default;
    private Rect2 settingsGearRect;
    private Rect2 contextActionRect;
    private Rect2 interactActionRect;

    private bool isGearButtonEnabled = true;
    private MobileContextActionKind contextActionKind = MobileContextActionKind.None;
    private ExplorationInteractKind? interactKind;

    private int? settingsGearFinger;
    private int? contextActionFinger;
    private bool contextFingerHoldsLogicalKey;
    private int? interactActionFinger;

    /// <summary>Outer physical-pixel hit rectangle of the ⚙ settings gear button (<see cref="MobileViewportLayoutResult.SettingsGearSlot"/>).</summary>
    public Rect2 SettingsGearRect => settingsGearRect;

    /// <summary>Outer physical-pixel hit rectangle of the right context action icon (📜 / ↩ / ⏭).</summary>
    public Rect2 ContextActionRect => contextActionRect;

    /// <summary>Outer physical-pixel hit rectangle of the bottom-right dynamic interact icon (💬 / 📦 / 🔍).</summary>
    public Rect2 InteractActionRect => interactActionRect;

    /// <summary>True when the ⚙ settings gear button can be activated (disabled only during scene-transition fade frames).</summary>
    public bool IsGearButtonEnabled => isGearButtonEnabled;

    /// <summary>True when the ⚙ settings gear button is visible (stays reachable even when <see cref="TouchHudVisibility.Hidden"/>).</summary>
    public bool IsGearButtonVisible => Visible && settingsGearRect.Size.X > 0f && settingsGearRect.Size.Y > 0f;

    /// <summary>True while a finger is currently holding the ⚙ settings gear button.</summary>
    public bool IsGearButtonPressed => settingsGearFinger.HasValue;

    /// <summary>Active contextual pure-graphic icon kind shown in <see cref="ContextActionRect"/>.</summary>
    public MobileContextActionKind ActiveContextAction => contextActionKind;

    /// <summary>True when a contextual icon (📜 / ↩ / ⏭) is currently displayed in <see cref="ContextActionRect"/>.</summary>
    public bool IsContextActionVisible =>
        Visible
        && contextActionKind != MobileContextActionKind.None
        && contextActionRect.Size.X > 0f
        && contextActionRect.Size.Y > 0f;

    /// <summary>True while a finger is currently holding the contextual action icon.</summary>
    public bool IsContextActionPressed => contextActionFinger.HasValue;

    /// <summary>Active dynamic exploration interact icon kind shown in <see cref="InteractActionRect"/>, or null when away from targets.</summary>
    public ExplorationInteractKind? ActiveInteractKind => interactKind;

    /// <summary>True when the bottom-right dynamic interact icon (💬 / 📦 / 🔍) is currently displayed.</summary>
    public bool IsInteractActionVisible =>
        Visible
        && interactKind.HasValue
        && interactActionRect.Size.X > 0f
        && interactActionRect.Size.Y > 0f;

    /// <summary>True while a finger is currently holding the dynamic interact icon.</summary>
    public bool IsInteractActionPressed => interactActionFinger.HasValue;

    /// <summary>Current applied HUD alpha synced live from <see cref="MobileSettings.TouchHudOpacity"/>.</summary>
    public float AppliedOpacity => Modulate.A;

    /// <summary>Count of haptic taps triggered by outer HUD interactions.</summary>
    public int HapticTriggerCount { get; private set; }

    /// <summary>Raised when the player taps the enabled ⚙ settings gear button.</summary>
    public event Action? SettingsGearPressed;

    /// <summary>Raised when the player taps a discrete contextual outer icon (<see cref="MobileContextActionKind.Back"/> or <see cref="MobileContextActionKind.Skip"/>).</summary>
    public event Action<MobileContextActionKind>? ContextActionTriggered;

    public PalMobileOuterHud(LogicalInputState logicalInput)
    {
        ArgumentNullException.ThrowIfNull(logicalInput);
        this.logicalInput = logicalInput;
        Name = "PalMobileOuterHud";
        Visible = true;
    }

    public void ApplyLayout(MobileViewportLayoutResult layout)
    {
        Rect2 nextGearRect = ToRect2(layout.SettingsGearSlot);
        Rect2 nextContextRect = ToRect2(layout.ContextActionSlot);
        Rect2 nextInteractRect = ToRect2(layout.InteractActionSlot);

        if (settingsGearRect == nextGearRect
            && contextActionRect == nextContextRect
            && interactActionRect == nextInteractRect)
            return;

        settingsGearRect = nextGearRect;
        contextActionRect = nextContextRect;
        interactActionRect = nextInteractRect;
        QueueRedraw();
    }

    public void ApplySettings(MobileSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        mobileSettings = settings.Normalize();
        float alpha = mobileSettings.TouchHudOpacity / 100f;
        Modulate = new Color(1f, 1f, 1f, alpha);

        if (mobileSettings.TouchHudVisibility == TouchHudVisibility.Hidden)
        {
            ReleaseContextFinger();
            ReleaseInteractFinger();
            contextActionKind = MobileContextActionKind.None;
            interactKind = null;
        }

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
    /// Synchronizes the right safe-area contextual icon (📜 / ↩ / ⏭ / None) and dynamic interact icon (💬 / 📦 / 🔍 / null).
    /// Releases any held touch slot whose backing icon changed or disappeared so no key can ever stick.
    /// </summary>
    public void SyncContext(MobileOuterHudContextState state)
    {
        MobileContextActionKind nextContext = mobileSettings.TouchHudVisibility == TouchHudVisibility.Hidden
            ? MobileContextActionKind.None
            : state.ContextAction;
        ExplorationInteractKind? nextInteract = mobileSettings.TouchHudVisibility == TouchHudVisibility.Hidden
            ? null
            : state.InteractKind;

        bool changed = false;

        if (contextActionKind != nextContext)
        {
            ReleaseContextFinger();
            contextActionKind = nextContext;
            changed = true;
        }

        if (interactKind != nextInteract)
        {
            if (nextInteract is null)
                ReleaseInteractFinger();
            interactKind = nextInteract;
            changed = true;
        }

        if (changed)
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
        bool hadState = settingsGearFinger.HasValue || contextActionFinger.HasValue || interactActionFinger.HasValue;

        settingsGearFinger = null;
        ReleaseContextFinger();
        ReleaseInteractFinger();

        if (hadState)
            QueueRedraw();
    }

    private void ReleaseContextFinger()
    {
        if (contextActionFinger is int finger)
        {
            if (contextFingerHoldsLogicalKey)
                logicalInput.ReleaseTouchSlot(finger);
            contextActionFinger = null;
            contextFingerHoldsLogicalKey = false;
        }
    }

    private void ReleaseInteractFinger()
    {
        if (interactActionFinger is int finger)
        {
            logicalInput.ReleaseTouchSlot(finger);
            interactActionFinger = null;
        }
    }

    private bool HandleScreenTouch(InputEventScreenTouch touch)
    {
        int finger = touch.Index;

        if (touch.Canceled)
        {
            bool released = false;
            if (settingsGearFinger == finger)
            {
                settingsGearFinger = null;
                released = true;
            }
            if (contextActionFinger == finger)
            {
                ReleaseContextFinger();
                released = true;
            }
            if (interactActionFinger == finger)
            {
                ReleaseInteractFinger();
                released = true;
            }
            if (released)
                QueueRedraw();
            return released;
        }

        if (touch.Pressed)
        {
            Vector2 pos = touch.Position;

            if (IsGearButtonVisible && settingsGearRect.HasPoint(pos))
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

            if (IsContextActionVisible && !contextActionFinger.HasValue && contextActionRect.HasPoint(pos))
            {
                contextActionFinger = finger;
                TriggerHapticsIfEnabled();
                if (contextActionKind == MobileContextActionKind.SystemMenu)
                {
                    contextFingerHoldsLogicalKey = true;
                    logicalInput.Press(LogicalInputSlot.Touch(finger), LogicalKey.Cancel);
                }
                else
                {
                    contextFingerHoldsLogicalKey = false;
                    ContextActionTriggered?.Invoke(contextActionKind);
                }
                QueueRedraw();
                return true;
            }

            if (IsInteractActionVisible && !interactActionFinger.HasValue && interactActionRect.HasPoint(pos))
            {
                interactActionFinger = finger;
                TriggerHapticsIfEnabled();
                logicalInput.Press(LogicalInputSlot.Touch(finger), LogicalKey.Confirm);
                QueueRedraw();
                return true;
            }

            return false;
        }

        // Finger released
        bool handled = false;
        if (settingsGearFinger == finger)
        {
            settingsGearFinger = null;
            handled = true;
        }
        if (contextActionFinger == finger)
        {
            ReleaseContextFinger();
            handled = true;
        }
        if (interactActionFinger == finger)
        {
            ReleaseInteractFinger();
            handled = true;
        }

        if (handled)
            QueueRedraw();
        return handled;
    }

    private bool HandleScreenDrag(InputEventScreenDrag drag) =>
        settingsGearFinger == drag.Index
        || contextActionFinger == drag.Index
        || interactActionFinger == drag.Index;

    private void TriggerHapticsIfEnabled()
    {
        if (TouchInputGuard.TryVibrateTap(mobileSettings.HapticsEnabled))
            HapticTriggerCount++;
    }

    public override void _Draw()
    {
        if (!Visible)
            return;

        if (settingsGearRect.Size.X > 0f && settingsGearRect.Size.Y > 0f)
        {
            bool pressed = settingsGearFinger.HasValue;
            PalMobileOuterIconPainter.DrawCircularButtonBackdrop(this, settingsGearRect, pressed, isGearButtonEnabled);
            PalMobileOuterIconPainter.DrawGearIcon(this, settingsGearRect, pressed, isGearButtonEnabled);
        }

        if (IsContextActionVisible)
        {
            bool pressed = contextActionFinger.HasValue;
            PalMobileOuterIconPainter.DrawCircularButtonBackdrop(this, contextActionRect, pressed, enabled: true);
            switch (contextActionKind)
            {
                case MobileContextActionKind.SystemMenu:
                    PalMobileOuterIconPainter.DrawScrollBagIcon(this, contextActionRect, pressed, enabled: true);
                    break;
                case MobileContextActionKind.Back:
                    PalMobileOuterIconPainter.DrawBackArrowIcon(this, contextActionRect, pressed, enabled: true);
                    break;
                case MobileContextActionKind.Skip:
                    PalMobileOuterIconPainter.DrawSkipIcon(this, contextActionRect, pressed, enabled: true);
                    break;
            }
        }

        if (IsInteractActionVisible && interactKind is { } kind)
        {
            bool pressed = interactActionFinger.HasValue;
            PalMobileOuterIconPainter.DrawCircularButtonBackdrop(this, interactActionRect, pressed, enabled: true);
            PalMobileOuterIconPainter.DrawInteractIcon(this, interactActionRect, kind, pressed, enabled: true);
        }
    }

    private static Rect2 ToRect2(LayoutRect rect) =>
        new(rect.X, rect.Y, rect.Width, rect.Height);
}
