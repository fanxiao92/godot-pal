using Godot;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Demo.Interaction;

namespace Pal.Rpg.Demo.UI;

public partial class InteractionStageController
{
    private const float DefaultTriggerDrawRadius = 26f;

    private static readonly Vector2 DefaultObstacleSize = new(64f, 40f);

    private static readonly Color ArenaBgColor = new(0.10f, 0.12f, 0.16f, 1.0f);
    private static readonly Color ArenaBorderColor = new(0.32f, 0.38f, 0.48f, 1.0f);
    private static readonly Color GridLineColor = new(0.16f, 0.19f, 0.25f, 1.0f);
    private static readonly Color ObstacleFillColor = new(0.36f, 0.36f, 0.40f, 0.85f);
    private static readonly Color ObstacleBorderColor = new(0.68f, 0.68f, 0.74f, 1.0f);

    private static readonly Color NpcColor = new(0.28f, 0.78f, 0.86f, 1.0f);
    private static readonly Color ChestClosedColor = new(0.95f, 0.74f, 0.24f, 1.0f);
    private static readonly Color ChestOpenedColor = new(0.55f, 0.46f, 0.30f, 1.0f);
    private static readonly Color DoorLockedColor = new(0.92f, 0.38f, 0.36f, 1.0f);
    private static readonly Color DoorUnlockedColor = new(0.36f, 0.86f, 0.50f, 1.0f);
    private static readonly Color PlateOffColor = new(0.46f, 0.48f, 0.56f, 1.0f);
    private static readonly Color PlateArmedColor = new(0.76f, 0.44f, 0.96f, 1.0f);
    private static readonly Color SignpostBrokenColor = new(1.0f, 0.46f, 0.20f, 1.0f);
    private static readonly Color SignpostHealthyColor = new(0.42f, 0.88f, 0.58f, 1.0f);

    private static readonly Color PlayerBodyColor = new(0.92f, 0.96f, 1.0f, 1.0f);
    private static readonly Color ContactZoneFill = new(0.28f, 0.78f, 0.96f, 0.18f);
    private static readonly Color ContactZoneBorder = new(0.38f, 0.86f, 1.0f, 0.85f);
    private static readonly Color ManualZoneFill = new(1.0f, 0.82f, 0.28f, 0.18f);
    private static readonly Color ManualZoneBorder = new(1.0f, 0.86f, 0.36f, 0.92f);
    private static readonly Color ManualFocusRingColor = new(1.0f, 0.95f, 0.42f, 1.0f);
    private static readonly Color ContactFocusRingColor = new(0.86f, 0.52f, 1.0f, 1.0f);

    public override void _Draw()
    {
        base._Draw();

        // Arena background & border
        DrawRect(ArenaBounds, ArenaBgColor, filled: true);
        for (float x = ArenaBounds.Position.X + 40f; x < ArenaBounds.End.X; x += 40f)
        {
            DrawLine(new Vector2(x, ArenaBounds.Position.Y), new Vector2(x, ArenaBounds.End.Y), GridLineColor, 1f);
        }

        for (float y = ArenaBounds.Position.Y + 40f; y < ArenaBounds.End.Y; y += 40f)
        {
            DrawLine(new Vector2(ArenaBounds.Position.X, y), new Vector2(ArenaBounds.End.X, y), GridLineColor, 1f);
        }

        DrawRect(ArenaBounds, ArenaBorderColor, filled: false, width: 2f);

        // Non-interactable obstacle (Layer 1)
        if (_obstacle is not null && GodotObject.IsInstanceValid(_obstacle))
        {
            Vector2 obstacleSize = ResolveObstacleSize(_obstacle);
            Vector2 halfSize = obstacleSize * 0.5f;
            var rect = new Rect2(_obstacle.Position - halfSize, obstacleSize);
            DrawRect(rect, ObstacleFillColor, filled: true);
            DrawRect(rect, ObstacleBorderColor, filled: false, width: 2f);
            DrawLine(rect.Position, rect.End, ObstacleBorderColor, 1.2f);
            DrawLine(new Vector2(rect.End.X, rect.Position.Y), new Vector2(rect.Position.X, rect.End.Y), ObstacleBorderColor, 1.2f);
        }

        // Interactable entities & trigger circles (radii read from .tscn shapes)
        DrawInteractable(VillageNpc, NpcColor);
        DrawInteractable(TreasureChest, IsChestOpened ? ChestOpenedColor : ChestClosedColor);
        DrawInteractable(LockedDoor, IsDoorUnlocked ? DoorUnlockedColor : DoorLockedColor);
        DrawInteractable(FloorPlate, IsFloorPlateArmed ? PlateArmedColor : PlateOffColor);
        DrawInteractable(BrokenSignpost, IsSignpostRegistered() ? SignpostHealthyColor : SignpostBrokenColor);

        // Player & dual sensor zones
        if (_playerAvatar is not null && GodotObject.IsInstanceValid(_playerAvatar)
            && _sensor is not null && GodotObject.IsInstanceValid(_sensor))
        {
            Vector2 playerPos = _playerAvatar.Position;
            Vector2 facing = _sensor.FacingDirection;
            Vector2 manualPos = playerPos + (facing * _sensor.ManualOffsetDistance);

            // Contact zone
            DrawCircle(playerPos, _sensor.ContactRadius, ContactZoneFill);
            DrawArc(playerPos, _sensor.ContactRadius, 0f, Mathf.Tau, 36, ContactZoneBorder, 1.8f);

            // Manual forward zone
            DrawCircle(manualPos, _sensor.ManualRadius, ManualZoneFill);
            DrawArc(manualPos, _sensor.ManualRadius, 0f, Mathf.Tau, 36, ManualZoneBorder, 2.0f);

            // Player body & facing indicator
            DrawCircle(playerPos, 11f, PlayerBodyColor);
            DrawArc(playerPos, 11f, 0f, Mathf.Tau, 24, ContactZoneBorder, 2f);

            Vector2 arrowTip = playerPos + (facing * 20f);
            Vector2 perp = new(-facing.Y, facing.X);
            DrawLine(playerPos, arrowTip, ManualZoneBorder, 3f);
            DrawLine(arrowTip, arrowTip - (facing * 6f) + (perp * 4.5f), ManualZoneBorder, 2.5f);
            DrawLine(arrowTip, arrowTip - (facing * 6f) - (perp * 4.5f), ManualZoneBorder, 2.5f);
        }
    }

    private void DrawInteractable(SceneInteractableNode? node, Color accentColor)
    {
        if (node is null || !GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion())
        {
            return;
        }

        float triggerRadius = ResolveTriggerRadius(node, DefaultTriggerDrawRadius);
        Vector2 pos = node.Position;
        var fill = new Color(accentColor.R, accentColor.G, accentColor.B, 0.20f);
        DrawCircle(pos, triggerRadius, fill);
        DrawArc(pos, triggerRadius, 0f, Mathf.Tau, 32, accentColor, 2f);
        DrawRect(new Rect2(pos - new Vector2(8f, 8f), new Vector2(16f, 16f)), accentColor, filled: true);

        if (InteractableId.TryParse(node.InteractableId, out InteractableId id))
        {
            if (_manualFocusedId.HasValue && _manualFocusedId.Value == id)
            {
                DrawArc(pos, triggerRadius + 5f, 0f, Mathf.Tau, 36, ManualFocusRingColor, 3f);
            }

            if (_contactFocusedId.HasValue && _contactFocusedId.Value == id)
            {
                DrawArc(pos, triggerRadius + 9f, 0f, Mathf.Tau, 36, ContactFocusRingColor, 3f);
            }
        }
    }

    private static float ResolveTriggerRadius(SceneInteractableNode node, float fallbackRadius)
    {
        CollisionShape2D? shapeNode = node.GetNodeOrNull<CollisionShape2D>("TriggerArea/TriggerShape");
        return shapeNode?.Shape is CircleShape2D circle && circle.Radius > 0f
            ? circle.Radius
            : fallbackRadius;
    }

    private static Vector2 ResolveObstacleSize(Area2D obstacle)
    {
        CollisionShape2D? shapeNode = obstacle.GetNodeOrNull<CollisionShape2D>("ObstacleShape");
        return shapeNode?.Shape is RectangleShape2D rect && rect.Size.X > 0f && rect.Size.Y > 0f
            ? rect.Size
            : DefaultObstacleSize;
    }
}
