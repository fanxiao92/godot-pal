using System;
using Godot;
using Pal.Core.Input;
using Pal.Core.Settings;
using Pal.Game.Mobile;

namespace Pal.Game.UI;

/// <summary>Computed procedural vector stroke and cardinal tick geometry metrics for the outer joystick.</summary>
public readonly record struct MobileOuterJoystickVectorMetrics(
    float OuterRadius,
    float RingStrokeWidth,
    float TickTipRadius,
    float TickHeight,
    float TickHalfBase,
    float RimGlowOuterStrokeWidth,
    float RimGlowCoreStrokeWidth,
    float KnobStrokeWidth);

/// <summary>
/// Fullscreen outer HD minimal-arc orthogonal virtual joystick mounted on <see cref="Main.MobileOuterHudRoot"/> (#708, #721).
/// Pure zero-copyright procedural vector rendering (no system fonts):
/// - Clean translucent outer ring + 4 subtle micro-triangle ticks + knob (no internal dashed grid, no solid pie fills)
/// - Soft golden directional rim glow along the locked direction edge + 35% orthogonal magnetic knob bias
/// - Safe-area driven semi-floating landing, spring-back on release, per-finger tracking, and emulated-mouse filtering.
/// </summary>
public sealed partial class PalMobileOuterJoystickHud : Node2D
{
    public const int HudZIndex = 10;

    private const float RimGlowHalfSpanRadians = 38f * MathF.PI / 180f;

    private static readonly Color RingFillColor = new(0.05f, 0.07f, 0.12f, 0.24f);
    private static readonly Color RingIdleStrokeColor = new(0.86f, 0.90f, 0.96f, 0.42f);
    private static readonly Color RingActiveStrokeColor = new(0.92f, 0.95f, 1.0f, 0.62f);
    private static readonly Color TickIdleColor = new(0.88f, 0.92f, 0.98f, 0.36f);
    private static readonly Color TickActiveColor = new(1.0f, 0.86f, 0.34f, 0.95f);
    private static readonly Color RimGlowOuterColor = new(1.0f, 0.80f, 0.22f, 0.26f);
    private static readonly Color RimGlowCoreColor = new(1.0f, 0.86f, 0.32f, 0.92f);
    private static readonly Color KnobIdleFillColor = new(0.84f, 0.88f, 0.96f, 0.56f);
    private static readonly Color KnobActiveFillColor = new(0.98f, 0.88f, 0.48f, 0.84f);
    private static readonly Color KnobIdleStrokeColor = new(0.94f, 0.96f, 1.0f, 0.72f);
    private static readonly Color KnobActiveStrokeColor = new(1.0f, 0.88f, 0.36f, 0.96f);

    private static readonly LogicalDirection[] CardinalDirections =
    [
        LogicalDirection.North,
        LogicalDirection.East,
        LogicalDirection.South,
        LogicalDirection.West,
    ];

    private readonly LogicalInputState logicalInput;
    private readonly TouchJoystickController joystick = new();

    private MobileSettings mobileSettings = MobileSettings.Default;
    private bool isExplorationActive;

    public TouchJoystickController Joystick => joystick;
    public MobileJoystickRegion Region => joystick.Region;
    public bool IsHudActive => Visible && isExplorationActive && mobileSettings.TouchHudVisibility != TouchHudVisibility.Hidden;
    public float AppliedOpacity => Modulate.A;
    public bool HasDirectionalRimGlow => Visible && joystick.IsActive && joystick.CurrentDirection.HasValue;
    public LogicalDirection? RimGlowDirection => HasDirectionalRimGlow ? joystick.CurrentDirection : null;

    public PalMobileOuterJoystickHud(LogicalInputState logicalInput)
    {
        ArgumentNullException.ThrowIfNull(logicalInput);

        Name = "PalMobileOuterJoystickHud";
        ZIndex = HudZIndex;
        Visible = false;

        this.logicalInput = logicalInput;
    }

    public void ApplyLayout(MobileViewportLayoutResult layout)
    {
        joystick.ConfigureRegion(layout.LeftJoystick);
        if (Visible)
            QueueRedraw();
    }

    public void ApplySettings(MobileSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        mobileSettings = settings.Normalize();
        Modulate = new Color(1f, 1f, 1f, mobileSettings.TouchHudOpacity / 100f);

        bool shouldBeVisible = isExplorationActive && mobileSettings.TouchHudVisibility != TouchHudVisibility.Hidden;
        if (!shouldBeVisible)
            ReleaseAllOwnedTouchSlots();

        Visible = shouldBeVisible;
        if (Visible)
            QueueRedraw();
    }

    public void SyncState(bool explorationActive)
    {
        bool wasActive = isExplorationActive;
        isExplorationActive = explorationActive;

        bool shouldBeVisible = explorationActive && mobileSettings.TouchHudVisibility != TouchHudVisibility.Hidden;
        if (!shouldBeVisible)
        {
            if (wasActive || Visible || joystick.IsActive)
                ReleaseAllOwnedTouchSlots();

            Visible = false;
            return;
        }

        if (!Visible)
            Visible = true;

        QueueRedraw();
    }

    /// <summary>Processes raw outer physical-screen touch events for the minimal-arc joystick.</summary>
    public bool HandleInput(InputEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        if (TouchInputGuard.IsEmulatedMouse(@event))
            return false;

        if (!IsHudActive)
            return false;

        if (@event is InputEventScreenTouch touch)
        {
            bool handled;
            if (touch.Canceled)
                handled = joystick.HandleTouchCanceled(touch.Index, logicalInput);
            else if (touch.Pressed)
                handled = joystick.HandleTouchDown(touch.Index, touch.Position.X, touch.Position.Y, logicalInput);
            else
                handled = joystick.HandleTouchUp(touch.Index, logicalInput);

            if (handled)
                QueueRedraw();
            return handled;
        }

        if (@event is InputEventScreenDrag drag)
        {
            if (joystick.HandleTouchDrag(drag.Index, drag.Position.X, drag.Position.Y, logicalInput))
            {
                QueueRedraw();
                return true;
            }
            return false;
        }

        return false;
    }

    public void ReleaseAllOwnedTouchSlots()
    {
        bool hadActive = joystick.IsActive;
        joystick.Reset(logicalInput);
        if (hadActive)
            QueueRedraw();
    }

    /// <summary>Computes adaptive procedural vector stroke and cardinal tick dimensions for <paramref name="outerRadius"/>.</summary>
    public static MobileOuterJoystickVectorMetrics ComputeVectorMetrics(float outerRadius)
    {
        float outerR = MathF.Max(12f, outerRadius);
        float ringStroke = MathF.Max(1.5f, outerR * 0.036f);
        float tickTipRadius = outerR - ringStroke * 2.0f;
        float tickHeight = MathF.Max(4.0f, outerR * 0.10f);
        float tickHalfBase = tickHeight * 0.72f;
        float rimGlowOuter = ringStroke * 4.2f;
        float rimGlowCore = ringStroke * 1.85f;
        float knobStroke = MathF.Max(1.25f, ringStroke * 0.9f);
        return new MobileOuterJoystickVectorMetrics(
            outerR,
            ringStroke,
            tickTipRadius,
            tickHeight,
            tickHalfBase,
            rimGlowOuter,
            rimGlowCore,
            knobStroke);
    }

    public override void _Draw()
    {
        if (!Visible)
            return;

        MobileOuterJoystickVectorMetrics metrics = ComputeVectorMetrics(joystick.Region.OuterRadius);
        float outerR = metrics.OuterRadius;
        float knobR = MathF.Max(6f, joystick.Region.KnobRadius);
        var center = new Vector2(joystick.CenterX, joystick.CenterY);
        var knob = new Vector2(joystick.VisualKnobX, joystick.VisualKnobY);
        bool active = joystick.IsActive;
        LogicalDirection? locked = active ? joystick.CurrentDirection : null;

        // 1. Clean translucent outer ring (no internal dashed grid, no solid pie wedges)
        DrawCircle(center, outerR, RingFillColor);
        DrawArc(center, outerR, 0f, Mathf.Tau, 64,
            active ? RingActiveStrokeColor : RingIdleStrokeColor,
            metrics.RingStrokeWidth, antialiased: true);

        // 2. 4 subtle micro-triangle ticks at cardinal axes
        foreach (LogicalDirection dir in CardinalDirections)
        {
            Color tickColor = locked == dir ? TickActiveColor : TickIdleColor;
            (float ax, float ay) = TouchJoystickController.GetDirectionAxisVector(dir);
            DrawCardinalTick(center, new Vector2(ax, ay), metrics.TickTipRadius, metrics.TickHeight, metrics.TickHalfBase, tickColor);
        }

        // 3. Soft golden directional rim glow along the locked direction edge
        if (locked is { } lockedDir)
        {
            float centerAngle = TouchJoystickController.GetDirectionAngleRadians(lockedDir);
            DrawArc(center, outerR, centerAngle - RimGlowHalfSpanRadians, centerAngle + RimGlowHalfSpanRadians,
                32, RimGlowOuterColor, metrics.RimGlowOuterStrokeWidth, antialiased: true);
            DrawArc(center, outerR, centerAngle - RimGlowHalfSpanRadians * 0.85f, centerAngle + RimGlowHalfSpanRadians * 0.85f,
                32, RimGlowCoreColor, metrics.RimGlowCoreStrokeWidth, antialiased: true);
        }

        // 4. Magnetic knob (65% raw clamped + 35% locked orthogonal axis projection)
        bool hasDirection = locked.HasValue;
        DrawCircle(knob, knobR, hasDirection ? KnobActiveFillColor : KnobIdleFillColor);
        DrawArc(knob, knobR, 0f, Mathf.Tau, 48,
            hasDirection ? KnobActiveStrokeColor : KnobIdleStrokeColor,
            metrics.KnobStrokeWidth, antialiased: true);
    }

    private void DrawCardinalTick(
        Vector2 center,
        Vector2 axis,
        float tipRadius,
        float height,
        float halfBase,
        Color color)
    {
        var perp = new Vector2(-axis.Y, axis.X);
        Vector2 tip = center + axis * tipRadius;
        Vector2 baseCenter = center + axis * (tipRadius - height);
        Vector2 left = baseCenter + perp * halfBase;
        Vector2 right = baseCenter - perp * halfBase;
        DrawPolygon([tip, left, right], [color, color, color]);
    }
}
