using System;

namespace Pal.Core.Input;

/// <summary>
/// Pure-.NET semi-floating 4-way virtual joystick state machine for the Android exploration HUD
/// (320x200 logical space). Relocates its center on touch-down within the bottom-left 110x95 zone,
/// enforces a 6px deadzone, switches smoothly across 4 directional sectors without stickiness,
/// springs back on release, and isolates per-finger <see cref="LogicalInputSlot.Touch(int)"/> slots.
/// </summary>
public sealed class TouchJoystickController
{
    public const float DefaultCenterX = 42f;
    public const float DefaultCenterY = 158f;
    public const float OuterRadius = 22f;
    public const float KnobRadius = 8f;
    public const float DeadzoneRadius = 6f;

    public const float ZoneLeft = 0f;
    public const float ZoneTop = 105f;
    public const float ZoneRight = 110f;
    public const float ZoneBottom = 200f;

    public bool IsActive => ActiveFingerIndex.HasValue;
    public int? ActiveFingerIndex { get; private set; }
    public float CenterX { get; private set; } = DefaultCenterX;
    public float CenterY { get; private set; } = DefaultCenterY;
    public float KnobX { get; private set; } = DefaultCenterX;
    public float KnobY { get; private set; } = DefaultCenterY;
    public LogicalDirection? CurrentDirection { get; private set; }

    public static bool IsInZone(float x, float y) =>
        x >= ZoneLeft && x <= ZoneRight && y >= ZoneTop && y <= ZoneBottom;

    public bool HandleTouchDown(int fingerIndex, float x, float y, LogicalInputState input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (ActiveFingerIndex.HasValue || !IsInZone(x, y))
            return false;

        ActiveFingerIndex = fingerIndex;
        CenterX = Math.Clamp(x, OuterRadius, ZoneRight);
        CenterY = Math.Clamp(y, ZoneTop, ZoneBottom - OuterRadius);
        KnobX = CenterX;
        KnobY = CenterY;
        CurrentDirection = null;
        input.SetSlotDirection(LogicalInputSlot.Touch(fingerIndex), null);
        return true;
    }

    public bool HandleTouchDrag(int fingerIndex, float x, float y, LogicalInputState input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (ActiveFingerIndex != fingerIndex)
            return false;

        float dx = x - CenterX;
        float dy = y - CenterY;
        float dist = MathF.Sqrt(dx * dx + dy * dy);

        if (dist > OuterRadius && dist > 0f)
        {
            float scale = OuterRadius / dist;
            KnobX = CenterX + dx * scale;
            KnobY = CenterY + dy * scale;
        }
        else
        {
            KnobX = x;
            KnobY = y;
        }

        LogicalDirection? direction = dist < DeadzoneRadius
            ? null
            : ResolveSectorDirection(dx, dy);

        CurrentDirection = direction;
        input.SetSlotDirection(LogicalInputSlot.Touch(fingerIndex), direction);
        return true;
    }

    public bool HandleTouchUp(int fingerIndex, LogicalInputState input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (ActiveFingerIndex != fingerIndex)
            return false;

        input.ReleaseTouchSlot(fingerIndex);
        SpringBack();
        return true;
    }

    public bool HandleTouchCanceled(int fingerIndex, LogicalInputState input) =>
        HandleTouchUp(fingerIndex, input);

    public void Reset(LogicalInputState? input = null)
    {
        if (ActiveFingerIndex is int fingerIndex && input is not null)
            input.ReleaseTouchSlot(fingerIndex);
        SpringBack();
    }

    private void SpringBack()
    {
        ActiveFingerIndex = null;
        CenterX = DefaultCenterX;
        CenterY = DefaultCenterY;
        KnobX = DefaultCenterX;
        KnobY = DefaultCenterY;
        CurrentDirection = null;
    }

    private static LogicalDirection ResolveSectorDirection(float dx, float dy)
    {
        if (MathF.Abs(dx) > MathF.Abs(dy))
            return dx > 0f ? LogicalDirection.East : LogicalDirection.West;
        return dy > 0f ? LogicalDirection.South : LogicalDirection.North;
    }
}
