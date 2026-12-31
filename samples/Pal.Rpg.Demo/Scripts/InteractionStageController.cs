using Godot;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Demo.Interaction;

namespace Pal.Rpg.Demo.UI;

/// <summary>
/// Runtime controller and copyright-free 2D debug renderer for <c>InteractionStage2D.tscn</c>.
/// Owns stage-level dynamic condition providers, player movement/facing, dual-zone sensor adapter,
/// node removal/restoration, bad-config repair helpers, and clean teardown without modifying
/// the reusable <see cref="Pal.Rpg.Demo.Interaction"/> bridge layer.
/// </summary>
public partial class InteractionStageController : Node2D
{
    public const string NpcInteractableId = "demo.npc.elder";
    public const string ChestInteractableId = "demo.chest.iron";
    public const string DoorInteractableId = "demo.door.north";
    public const string PlateInteractableId = "demo.plate.rune";
    public const string SignpostInteractableId = "demo.signpost.broken";

    public const string SignpostBrokenDefaultOption = "missing_option";
    public const string SignpostValidDefaultOption = "read";

    public static readonly Vector2 SpawnPosition = new(285f, 290f);
    public static readonly Vector2 NpcFrontPosition = new(206f, 170f);
    public static readonly Vector2 ChestFrontPosition = new(354f, 160f);
    public static readonly Vector2 DoorFrontPosition = new(364f, 350f);
    public static readonly Vector2 FloorPlatePosition = new(160f, 360f);
    public static readonly Vector2 SignpostFrontPosition = new(285f, 374f);
    public static readonly Vector2 ObstacleFrontPosition = new(285f, 245f);

    private static readonly Rect2 ArenaBounds = new(20f, 20f, 540f, 480f);
    private static readonly Vector2 ChestDefaultPosition = new(410f, 160f);
    private static readonly Vector2 ObstacleSize = new(64f, 40f);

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

    private SceneInteractionHost? _host;
    private Node2D? _playerAvatar;
    private DualZoneInteractionSensor2D? _sensor;
    private Area2D? _obstacle;
    private DualArea2DInteractionSensorAdapter? _sensorAdapter;

    private SceneInteractableNode? _npcNode;
    private SceneInteractableNode? _chestNode;
    private SceneInteractableNode? _doorNode;
    private SceneInteractableNode? _plateNode;
    private SceneInteractableNode? _signpostNode;

    private Vector2? _pendingInitialPlayerPosition;
    private Vector2? _pendingInitialFacing;
    private bool _pendingInitialFloorPlateArmed;

    private InteractableId? _manualFocusedId;
    private InteractableId? _contactFocusedId;

    public bool IsDoorUnlocked { get; private set; }

    public bool IsFloorPlateArmed { get; private set; }

    public bool IsChestOpened { get; private set; }

    public SceneInteractionHost Host => _host ??= GetNode<SceneInteractionHost>("InteractionHost");

    public Node2D PlayerAvatar => _playerAvatar ??= GetNode<Node2D>("PlayerAvatar");

    public DualZoneInteractionSensor2D Sensor => _sensor ??= GetNode<DualZoneInteractionSensor2D>("PlayerAvatar/DualSensor");

    public DualArea2DInteractionSensorAdapter? SensorAdapter => _sensorAdapter;

    public SceneInteractableNode? VillageNpc => IsLive(_npcNode) ? _npcNode : null;

    public SceneInteractableNode? TreasureChest => IsLive(_chestNode) ? _chestNode : null;

    public SceneInteractableNode? LockedDoor => IsLive(_doorNode) ? _doorNode : null;

    public SceneInteractableNode? FloorPlate => IsLive(_plateNode) ? _plateNode : null;

    public SceneInteractableNode? BrokenSignpost => IsLive(_signpostNode) ? _signpostNode : null;

    public bool IsTreasureChestPresent => TreasureChest is not null;

    public Vector2 PlayerPosition => PlayerAvatar.Position;

    public Vector2 PlayerFacing => Sensor.FacingDirection;

    /// <summary>
    /// Injects an externally owned <see cref="InteractionSystem"/> before the stage enters the tree
    /// so stage rebuilds preserve monotonic request/session handles across <see cref="InteractionSystem.Clear"/>.
    /// </summary>
    public void InjectInteractionSystem(InteractionSystem system)
    {
        ArgumentNullException.ThrowIfNull(system);
        Host.SetInteractionSystem(system);
    }

    /// <summary>
    /// Configures initial player pose and floor-plate armed state prior to entering the scene tree
    /// (used for spawn-overlap rebuild verification without triggering selection on rebuild).
    /// </summary>
    public void ConfigureInitialState(Vector2 playerPosition, Vector2 facingDirection, bool armFloorPlate)
    {
        _pendingInitialPlayerPosition = ClampToArena(playerPosition);
        _pendingInitialFacing = facingDirection;
        _pendingInitialFloorPlateArmed = armFloorPlate;
    }

    public override void _Ready()
    {
        base._Ready();

        _host = GetNode<SceneInteractionHost>("InteractionHost");
        _playerAvatar = GetNode<Node2D>("PlayerAvatar");
        _sensor = GetNode<DualZoneInteractionSensor2D>("PlayerAvatar/DualSensor");
        _obstacle = GetNodeOrNull<Area2D>("NonInteractableObstacle");

        _npcNode = _host.GetNodeOrNull<SceneInteractableNode>("VillageNpc");
        _chestNode = _host.GetNodeOrNull<SceneInteractableNode>("TreasureChest");
        _doorNode = _host.GetNodeOrNull<SceneInteractableNode>("LockedDoor");
        _plateNode = _host.GetNodeOrNull<SceneInteractableNode>("FloorPlate");
        _signpostNode = _host.GetNodeOrNull<SceneInteractableNode>("BrokenSignpost");

        IsFloorPlateArmed = _pendingInitialFloorPlateArmed;
        BindDynamicOptionProviders();

        if (_pendingInitialPlayerPosition.HasValue)
        {
            _playerAvatar.Position = _pendingInitialPlayerPosition.Value;
        }

        if (_pendingInitialFacing.HasValue)
        {
            _sensor.SetFacingDirection(_pendingInitialFacing.Value);
        }

        _sensor.EnsureZonesInitialized();
        _sensorAdapter = new DualArea2DInteractionSensorAdapter(_host, _sensor);
        _host.AttachSensor(_sensorAdapter);

        RefreshEntityLabels();
        QueueRedraw();
    }

    public override void _ExitTree()
    {
        if (_sensorAdapter is not null)
        {
            _host?.DetachSensor(_sensorAdapter);
            _sensorAdapter.Dispose();
            _sensorAdapter = null;
        }

        base._ExitTree();
    }

    public void MovePlayerBy(Vector2 delta)
    {
        if (delta.LengthSquared() <= 1e-6f)
        {
            return;
        }

        Sensor.SetFacingDirection(delta);
        PlayerAvatar.Position = ClampToArena(PlayerAvatar.Position + delta);
        QueueRedraw();
    }

    public void SetPlayerPose(Vector2 position, Vector2 facingDirection)
    {
        PlayerAvatar.Position = ClampToArena(position);
        Sensor.SetFacingDirection(facingDirection);
        QueueRedraw();
    }

    public void SetDoorUnlocked(bool unlocked)
    {
        IsDoorUnlocked = unlocked;
        RefreshEntityLabels();
        QueueRedraw();
    }

    public void SetFloorPlateArmed(bool armed)
    {
        IsFloorPlateArmed = armed;
        RefreshEntityLabels();
        QueueRedraw();
    }

    public void SetChestOpened(bool opened)
    {
        IsChestOpened = opened;
        RefreshEntityLabels();
        QueueRedraw();
    }

    public InteractionResult RepairBrokenSignpost()
    {
        SceneInteractableNode? signpost = BrokenSignpost;
        if (signpost is null)
        {
            return InteractionResult.Failure(InteractionFailureReason.TargetNotRegistered, "BrokenSignpost node is missing.");
        }

        signpost.DefaultOptionId = SignpostValidDefaultOption;
        InteractionResult result = Host.RevalidateAndRegister(signpost);
        RefreshEntityLabels();
        QueueRedraw();
        return result;
    }

    public InteractionResult BreakSignpostForDemo()
    {
        SceneInteractableNode? signpost = BrokenSignpost;
        if (signpost is null)
        {
            return InteractionResult.Failure(InteractionFailureReason.TargetNotRegistered, "BrokenSignpost node is missing.");
        }

        signpost.DefaultOptionId = SignpostBrokenDefaultOption;
        InteractionResult result = Host.RevalidateAndRegister(signpost);
        RefreshEntityLabels();
        QueueRedraw();
        return result;
    }

    public bool RemoveTreasureChest()
    {
        SceneInteractableNode? chest = TreasureChest;
        if (chest is null)
        {
            return false;
        }

        _chestNode = null;
        chest.QueueFree();
        QueueRedraw();
        return true;
    }

    public bool RestoreTreasureChest()
    {
        if (TreasureChest is not null)
        {
            return false;
        }

        var openOption = new SceneInteractionOptionConfig
        {
            OptionId = "open",
            AllowedSources = InteractionTriggerSources.Manual,
            Priority = 20,
            CompletionMode = InteractionCompletionMode.External,
        };
        var inspectOption = new SceneInteractionOptionConfig
        {
            OptionId = "inspect",
            AllowedSources = InteractionTriggerSources.Manual,
            Priority = 5,
            CompletionMode = InteractionCompletionMode.Immediate,
        };

        var options = new Godot.Collections.Array<SceneInteractionOptionConfig>
        {
            openOption,
            inspectOption,
        };

        var chest = new SceneInteractableNode
        {
            Name = "TreasureChest",
            Position = ChestDefaultPosition,
            InteractableId = ChestInteractableId,
            DefaultOptionId = "open",
            CandidatePriority = 15,
            Options = options,
            DynamicOptionProvider = EvaluateChestOptions,
        };

        var triggerArea = new Area2D { Name = "TriggerArea" };
        SceneInteractionPhysicsLayers.ConfigureInteractableTriggerArea(triggerArea);

        var triggerShape = new CollisionShape2D
        {
            Name = "TriggerShape",
            Shape = new CircleShape2D { Radius = 26f },
        };
        triggerArea.AddChild(triggerShape);
        chest.AddChild(triggerArea);

        var tagLabel = new Label
        {
            Name = "TagLabel",
            Position = new Vector2(-70f, -48f),
            Size = new Vector2(140f, 20f),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        tagLabel.AddThemeFontSizeOverride("font_size", 12);
        chest.AddChild(tagLabel);

        Host.AddChild(chest);
        _chestNode = chest;
        RefreshEntityLabels();
        QueueRedraw();
        return true;
    }

    public void UpdateFocusVisuals(InteractableId? manualFocus, InteractableId? contactFocus)
    {
        _manualFocusedId = manualFocus;
        _contactFocusedId = contactFocus;
        QueueRedraw();
    }

    public void RefreshEntityLabels()
    {
        SetNodeTagText(VillageNpc, "NPC (elder)");
        SetNodeTagText(TreasureChest, IsChestOpened ? "宝箱 [已开]" : "宝箱 [未开]");
        SetNodeTagText(LockedDoor, IsDoorUnlocked ? "锁着的门 [已解锁]" : "锁着的门 [上锁]");
        SetNodeTagText(FloorPlate, IsFloorPlateArmed ? "踏板机关 [已激活]" : "踏板机关 [未激活]");

        bool signpostRegistered = InteractableId.TryParse(SignpostInteractableId, out InteractableId signpostId)
            && Host.TryGetRegisteredNode(signpostId, out _);
        SetNodeTagText(BrokenSignpost, signpostRegistered ? "路牌 [已修复]" : "路牌 [坏配置]");
    }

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
            Vector2 halfSize = ObstacleSize * 0.5f;
            var rect = new Rect2(_obstacle.Position - halfSize, ObstacleSize);
            DrawRect(rect, ObstacleFillColor, filled: true);
            DrawRect(rect, ObstacleBorderColor, filled: false, width: 2f);
            DrawLine(rect.Position, rect.End, ObstacleBorderColor, 1.2f);
            DrawLine(new Vector2(rect.End.X, rect.Position.Y), new Vector2(rect.Position.X, rect.End.Y), ObstacleBorderColor, 1.2f);
        }

        // Interactable entities & trigger circles
        DrawInteractable(VillageNpc, 28f, NpcColor);
        DrawInteractable(TreasureChest, 26f, IsChestOpened ? ChestOpenedColor : ChestClosedColor);
        DrawInteractable(LockedDoor, 28f, IsDoorUnlocked ? DoorUnlockedColor : DoorLockedColor);
        DrawInteractable(FloorPlate, 30f, IsFloorPlateArmed ? PlateArmedColor : PlateOffColor);

        bool signpostRegistered = InteractableId.TryParse(SignpostInteractableId, out InteractableId signpostId)
            && Host.TryGetRegisteredNode(signpostId, out _);
        DrawInteractable(BrokenSignpost, 26f, signpostRegistered ? SignpostHealthyColor : SignpostBrokenColor);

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

    private void DrawInteractable(SceneInteractableNode? node, float triggerRadius, Color accentColor)
    {
        if (node is null || !GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion())
        {
            return;
        }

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

    private void BindDynamicOptionProviders()
    {
        if (_chestNode is not null)
        {
            _chestNode.DynamicOptionProvider = EvaluateChestOptions;
        }

        if (_doorNode is not null)
        {
            _doorNode.DynamicOptionProvider = EvaluateDoorOptions;
        }

        if (_plateNode is not null)
        {
            _plateNode.DynamicOptionProvider = EvaluatePlateOptions;
        }
    }

    private IReadOnlyList<InteractionOption> EvaluateChestOptions(InteractionOptionQuery query)
    {
        if (query.Source != InteractionSource.Manual)
        {
            return [];
        }

        if (IsChestOpened)
        {
            return
            [
                new InteractionOption(InteractionOptionId.Parse("inspect"), 5, InteractionCompletionMode.Immediate),
            ];
        }

        return
        [
            new InteractionOption(InteractionOptionId.Parse("open"), 20, InteractionCompletionMode.External),
            new InteractionOption(InteractionOptionId.Parse("inspect"), 5, InteractionCompletionMode.Immediate),
        ];
    }

    private IReadOnlyList<InteractionOption> EvaluateDoorOptions(InteractionOptionQuery query)
    {
        if (query.Source != InteractionSource.Manual)
        {
            return [];
        }

        if (!IsDoorUnlocked)
        {
            return
            [
                new InteractionOption(InteractionOptionId.Parse("inspect_lock"), 10, InteractionCompletionMode.Immediate),
            ];
        }

        return
        [
            new InteractionOption(InteractionOptionId.Parse("enter"), 20, InteractionCompletionMode.External),
            new InteractionOption(InteractionOptionId.Parse("inspect_lock"), 10, InteractionCompletionMode.Immediate),
        ];
    }

    private IReadOnlyList<InteractionOption> EvaluatePlateOptions(InteractionOptionQuery query)
    {
        if (query.Source != InteractionSource.Contact || !IsFloorPlateArmed)
        {
            return [];
        }

        return
        [
            new InteractionOption(InteractionOptionId.Parse("step_activate"), 20, InteractionCompletionMode.External),
        ];
    }

    private static Vector2 ClampToArena(Vector2 pos) =>
        new(
            Mathf.Clamp(pos.X, ArenaBounds.Position.X + 24f, ArenaBounds.End.X - 24f),
            Mathf.Clamp(pos.Y, ArenaBounds.Position.Y + 24f, ArenaBounds.End.Y - 24f));

    private static bool IsLive(SceneInteractableNode? node) =>
        node is not null && GodotObject.IsInstanceValid(node) && !node.IsQueuedForDeletion();

    private static void SetNodeTagText(SceneInteractableNode? node, string text)
    {
        if (node is null)
        {
            return;
        }

        Label? label = node.GetNodeOrNull<Label>("TagLabel");
        if (label is not null)
        {
            label.Text = text;
        }
    }
}
