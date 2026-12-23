using System;

namespace Pal.Core.Input;

/// <summary>
/// Pure-.NET semi-floating 4-way orthogonal virtual joystick state machine (#708).
/// Supports dynamic safe-area geometry via <see cref="MobileJoystickRegion"/>, orthogonal 4-way mapping
/// (North/East/South/West matching PC W/D/S/A), ±10° tangential hysteresis around 45° sector boundaries,
/// 35% orthogonal magnetic axis bias for visual knob positioning, deadzone suppression, semi-floating landing
/// with spring-back on release, and per-finger <see cref="LogicalInputSlot.Touch(int)"/> isolation.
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

    /// <summary>Tangential hysteresis margin added past the 45° diagonal before switching away from the active direction.</summary>
    public const float HysteresisMarginDegrees = 10f;

    /// <summary>Total angular retention half-width (45° + 10° = 55°) around the active orthogonal axis.</summary>
    public const float HysteresisThresholdDegrees = 45f + HysteresisMarginDegrees;

    /// <summary>Visual knob blend weight toward the locked orthogonal axis (65% raw clamped + 35% axis projection).</summary>
    public const float MagneticAxisBlend = 0.35f;

    private const float HysteresisThresholdRadians = HysteresisThresholdDegrees * MathF.PI / 180f;

    public static readonly MobileJoystickRegion DefaultRegion = new(
        Zone: new LayoutRect(ZoneLeft, ZoneTop, ZoneRight - ZoneLeft, ZoneBottom - ZoneTop),
        DefaultCenter: new LayoutPoint(DefaultCenterX, DefaultCenterY),
        OuterRadius: OuterRadius,
        KnobRadius: KnobRadius,
        DeadzoneRadius: DeadzoneRadius);

    public MobileJoystickRegion Region { get; private set; }
    public bool IsActive => ActiveFingerIndex.HasValue;
    public int? ActiveFingerIndex { get; private set; }
    public float CenterX { get; private set; }
    public float CenterY { get; private set; }
    public float KnobX { get; private set; }
    public float KnobY { get; private set; }
    public float VisualKnobX { get; private set; }
    public float VisualKnobY { get; private set; }
    public LogicalDirection? CurrentDirection { get; private set; }

    public TouchJoystickController()
        : this(DefaultRegion)
    {
    }

    public TouchJoystickController(MobileJoystickRegion region)
    {
        Region = region;
        SpringBack();
    }

    public static bool IsInZone(float x, float y) =>
        x >= ZoneLeft && x <= ZoneRight && y >= ZoneTop && y <= ZoneBottom;

    public bool ContainsPoint(float x, float y) =>
        !Region.Zone.IsEmpty
        && x >= Region.Zone.X
        && x <= Region.Zone.Right
        && y >= Region.Zone.Y
        && y <= Region.Zone.Bottom;

    public void ConfigureRegion(MobileJoystickRegion region)
    {
        Region = region;
        if (!IsActive)
        {
            SpringBack();
            return;
        }

        (CenterX, CenterY) = ClampCenterToZone(CenterX, CenterY);
        UpdateKnobFromVector(KnobX - CenterX, KnobY - CenterY, CurrentDirection);
    }

    public bool HandleTouchDown(int fingerIndex, float x, float y, LogicalInputState input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (ActiveFingerIndex.HasValue || !ContainsPoint(x, y))
            return false;

        ActiveFingerIndex = fingerIndex;
        (CenterX, CenterY) = ClampCenterToZone(x, y);
        KnobX = CenterX;
        KnobY = CenterY;
        VisualKnobX = CenterX;
        VisualKnobY = CenterY;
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

        LogicalDirection? direction = dist < Region.DeadzoneRadius
            ? null
            : ResolveDirectionWithHysteresis(dx, dy, CurrentDirection);

        CurrentDirection = direction;
        UpdateKnobFromVector(dx, dy, direction);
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

    private (float X, float Y) ClampCenterToZone(float x, float y)
    {
        float radius = MathF.Max(0f, Region.OuterRadius);
        float minX = Region.Zone.X + radius;
        float maxX = Region.Zone.Right - radius;
        float clampedX = minX <= maxX ? Math.Clamp(x, minX, maxX) : Region.DefaultCenter.X;

        float minY = Region.Zone.Y + radius;
        float maxY = Region.Zone.Bottom - radius;
        float clampedY = minY <= maxY ? Math.Clamp(y, minY, maxY) : Region.DefaultCenter.Y;

        return (clampedX, clampedY);
    }

    private void UpdateKnobFromVector(float dx, float dy, LogicalDirection? direction)
    {
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        float maxRadius = MathF.Max(0f, Region.OuterRadius);
        float rawDx;
        float rawDy;
        if (dist > maxRadius && dist > 0f)
        {
            float scale = maxRadius / dist;
            rawDx = dx * scale;
            rawDy = dy * scale;
        }
        else
        {
            rawDx = dx;
            rawDy = dy;
        }

        KnobX = CenterX + rawDx;
        KnobY = CenterY + rawDy;

        if (direction is { } lockedDir)
        {
            (float ux, float uy) = GetDirectionAxisVector(lockedDir);
            float proj = MathF.Max(0f, rawDx * ux + rawDy * uy);
            float rawWeight = 1f - MagneticAxisBlend;
            VisualKnobX = CenterX + rawDx * rawWeight + proj * ux * MagneticAxisBlend;
            VisualKnobY = CenterY + rawDy * rawWeight + proj * uy * MagneticAxisBlend;
        }
        else
        {
            VisualKnobX = KnobX;
            VisualKnobY = KnobY;
        }
    }

    private void SpringBack()
    {
        ActiveFingerIndex = null;
        CenterX = Region.DefaultCenter.X;
        CenterY = Region.DefaultCenter.Y;
        KnobX = CenterX;
        KnobY = CenterY;
        VisualKnobX = CenterX;
        VisualKnobY = CenterY;
        CurrentDirection = null;
    }

    private static LogicalDirection ResolveDirectionWithHysteresis(float dx, float dy, LogicalDirection? previousDirection)
    {
        if (previousDirection is { } prevDir)
        {
            float angle = MathF.Atan2(dy, dx);
            if (AngularDifferenceRadians(angle, GetDirectionAngleRadians(prevDir)) < HysteresisThresholdRadians)
                return prevDir;
        }

        return ResolveSectorDirection(dx, dy);
    }

    private static LogicalDirection ResolveSectorDirection(float dx, float dy)
    {
        if (MathF.Abs(dx) > MathF.Abs(dy))
            return dx > 0f ? LogicalDirection.East : LogicalDirection.West;
        return dy > 0f ? LogicalDirection.South : LogicalDirection.North;
    }

    /// <summary>Returns the canonical screen-space angle in radians for a 4-way orthogonal <see cref="LogicalDirection"/>.</summary>
    public static float GetDirectionAngleRadians(LogicalDirection direction) => direction switch
    {
        LogicalDirection.East => 0f,
        LogicalDirection.South => MathF.PI * 0.5f,
        LogicalDirection.West => MathF.PI,
        LogicalDirection.North => -MathF.PI * 0.5f,
        _ => 0f,
    };

    private static float AngularDifferenceRadians(float a, float b)
    {
        float diff = MathF.Abs(a - b);
        while (diff > MathF.Tau)
            diff -= MathF.Tau;
        return diff > MathF.PI ? MathF.Tau - diff : diff;
    }

    /// <summary>Returns the canonical screen-space unit axis vector for a 4-way orthogonal <see cref="LogicalDirection"/>.</summary>
    public static (float X, float Y) GetDirectionAxisVector(LogicalDirection direction) => direction switch
    {
        LogicalDirection.East => (1f, 0f),
        LogicalDirection.South => (0f, 1f),
        LogicalDirection.West => (-1f, 0f),
        LogicalDirection.North => (0f, -1f),
        _ => (0f, 0f),
    };
}
