using Godot;

namespace Pal.Rpg.Demo.Interaction;

/// <summary>
/// Dedicated Godot 2D physics layer constants and configuration helpers that isolate scene
/// interaction trigger volumes from unrelated walls, props, and physics bodies.
/// </summary>
public static class SceneInteractionPhysicsLayers
{
    /// <summary>
    /// 1-indexed Godot 2D physics layer reserved exclusively for interactable trigger areas.
    /// </summary>
    public const int InteractableLayerNumber = 8;

    /// <summary>
    /// Bitmask corresponding to <see cref="InteractableLayerNumber"/>.
    /// </summary>
    public const uint InteractableLayerBit = 1u << (InteractableLayerNumber - 1);

    /// <summary>
    /// Configures an interactable's trigger <see cref="Area2D"/> so it is detectable only on the
    /// dedicated interaction layer and does not actively monitor other areas.
    /// </summary>
    public static void ConfigureInteractableTriggerArea(Area2D area)
    {
        ArgumentNullException.ThrowIfNull(area);

        area.CollisionLayer = InteractableLayerBit;
        area.CollisionMask = 0;
        area.Monitorable = true;
        area.Monitoring = false;
    }

    /// <summary>
    /// Configures an interactor sensor <see cref="Area2D"/> so it scans only the dedicated
    /// interaction layer and never triggers other sensors.
    /// </summary>
    public static void ConfigureSensorArea(Area2D area)
    {
        ArgumentNullException.ThrowIfNull(area);

        area.CollisionLayer = 0;
        area.CollisionMask = InteractableLayerBit;
        area.Monitoring = true;
        area.Monitorable = false;
    }
}
