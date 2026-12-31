using Godot;

namespace Pal.Rpg.Demo.Interaction;

/// <summary>
/// Reusable 2D dual-zone sensor node attachable to any interactor.
/// Maintains a centered <see cref="ContactArea"/> and a facing-offset forward <see cref="ManualArea"/>
/// isolated on <see cref="SceneInteractionPhysicsLayers.InteractableLayerBit"/>.
/// Owns geometry only and never pushes selection updates or requests to <see cref="Pal.Gameplay.Interaction.InteractionSystem"/>.
/// </summary>
[GlobalClass]
public partial class DualZoneInteractionSensor2D : Node2D
{
    public const string ContactAreaNodeName = "ContactArea";
    public const string ManualAreaNodeName = "ManualArea";

    private const float MinRadius = 1f;

    private float _contactRadius = 18f;
    private float _manualRadius = 26f;
    private float _manualOffsetDistance = 36f;
    private Vector2 _facingDirection = Vector2.Down;

    private Area2D? _contactArea;
    private CollisionShape2D? _contactShapeNode;
    private Area2D? _manualArea;
    private CollisionShape2D? _manualShapeNode;

    [Export]
    public float ContactRadius
    {
        get => _contactRadius;
        set
        {
            _contactRadius = MathF.Max(MinRadius, value);
            SyncZoneGeometry();
        }
    }

    [Export]
    public float ManualRadius
    {
        get => _manualRadius;
        set
        {
            _manualRadius = MathF.Max(MinRadius, value);
            SyncZoneGeometry();
        }
    }

    [Export]
    public float ManualOffsetDistance
    {
        get => _manualOffsetDistance;
        set
        {
            _manualOffsetDistance = MathF.Max(0f, value);
            SyncZoneGeometry();
        }
    }

    [Export]
    public Vector2 FacingDirection
    {
        get => _facingDirection;
        set => SetFacingDirection(value);
    }

    public Area2D ContactArea
    {
        get
        {
            EnsureZonesInitialized();
            return _contactArea!;
        }
    }

    public Area2D ManualArea
    {
        get
        {
            EnsureZonesInitialized();
            return _manualArea!;
        }
    }

    public override void _Ready()
    {
        base._Ready();
        EnsureZonesInitialized();
    }

    /// <summary>
    /// Updates the facing unit vector and immediately repositions <see cref="ManualArea"/>
    /// forward along the facing direction while keeping <see cref="ContactArea"/> centered.
    /// Zero vectors are ignored to preserve the last valid facing direction.
    /// </summary>
    public void SetFacingDirection(Vector2 direction)
    {
        if (direction.LengthSquared() <= 1e-6f)
        {
            return;
        }

        _facingDirection = direction.Normalized();
        SyncZoneGeometry();
    }

    /// <summary>
    /// Ensures both child <see cref="Area2D"/> zones and their shapes exist, are configured on
    /// <see cref="SceneInteractionPhysicsLayers.InteractableLayerBit"/>, and match current radii/offset.
    /// </summary>
    public void EnsureZonesInitialized()
    {
        if (_contactArea is null || !GodotObject.IsInstanceValid(_contactArea))
        {
            _contactArea = GetNodeOrNull<Area2D>(ContactAreaNodeName);
            if (_contactArea is null)
            {
                _contactArea = new Area2D { Name = ContactAreaNodeName };
                AddChild(_contactArea);
            }
        }

        if (_manualArea is null || !GodotObject.IsInstanceValid(_manualArea))
        {
            _manualArea = GetNodeOrNull<Area2D>(ManualAreaNodeName);
            if (_manualArea is null)
            {
                _manualArea = new Area2D { Name = ManualAreaNodeName };
                AddChild(_manualArea);
            }
        }

        SceneInteractionPhysicsLayers.ConfigureSensorArea(_contactArea);
        SceneInteractionPhysicsLayers.ConfigureSensorArea(_manualArea);

        _contactShapeNode = EnsureCircleShape(_contactArea, "ContactShape", _contactRadius);
        _manualShapeNode = EnsureCircleShape(_manualArea, "ManualShape", _manualRadius);

        SyncZoneGeometry();
    }

    private static CollisionShape2D EnsureCircleShape(Area2D area, string shapeNodeName, float radius)
    {
        CollisionShape2D? shapeNode = area.GetNodeOrNull<CollisionShape2D>(shapeNodeName);
        if (shapeNode is null)
        {
            for (int i = 0; i < area.GetChildCount(); i++)
            {
                if (area.GetChild(i) is CollisionShape2D existing)
                {
                    shapeNode = existing;
                    break;
                }
            }
        }

        if (shapeNode is null)
        {
            shapeNode = new CollisionShape2D { Name = shapeNodeName };
            area.AddChild(shapeNode);
        }

        if (shapeNode.Shape is CircleShape2D existingCircle)
        {
            existingCircle.Radius = radius;
        }
        else if (shapeNode.Shape is null)
        {
            shapeNode.Shape = new CircleShape2D { Radius = radius };
        }

        return shapeNode;
    }

    private void SyncZoneGeometry()
    {
        if (_contactArea is not null && GodotObject.IsInstanceValid(_contactArea))
        {
            _contactArea.Position = Vector2.Zero;
            if (_contactShapeNode is not null
                && GodotObject.IsInstanceValid(_contactShapeNode)
                && _contactShapeNode.Shape is CircleShape2D contactCircle)
            {
                contactCircle.Radius = _contactRadius;
            }
        }

        if (_manualArea is not null && GodotObject.IsInstanceValid(_manualArea))
        {
            _manualArea.Position = _facingDirection * _manualOffsetDistance;
            if (_manualShapeNode is not null
                && GodotObject.IsInstanceValid(_manualShapeNode)
                && _manualShapeNode.Shape is CircleShape2D manualCircle)
            {
                manualCircle.Radius = _manualRadius;
            }
        }
    }
}
