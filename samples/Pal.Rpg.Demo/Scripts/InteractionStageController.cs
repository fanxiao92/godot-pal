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

    public static readonly InteractableId NpcId = InteractableId.Parse(NpcInteractableId);
    public static readonly InteractableId ChestId = InteractableId.Parse(ChestInteractableId);
    public static readonly InteractableId DoorId = InteractableId.Parse(DoorInteractableId);
    public static readonly InteractableId PlateId = InteractableId.Parse(PlateInteractableId);
    public static readonly InteractableId SignpostId = InteractableId.Parse(SignpostInteractableId);

    public static readonly InteractionOptionId ChestOpenOptionId = InteractionOptionId.Parse("open");
    public static readonly InteractionOptionId DoorEnterOptionId = InteractionOptionId.Parse("enter");
    public static readonly InteractionOptionId DoorInspectLockOptionId = InteractionOptionId.Parse("inspect_lock");
    public static readonly InteractionOptionId SignpostReadOptionId = InteractionOptionId.Parse(SignpostValidDefaultOption);

    public static readonly Vector2 SpawnPosition = new(285f, 290f);
    public static readonly Vector2 NpcFrontPosition = new(206f, 170f);
    public static readonly Vector2 ChestFrontPosition = new(354f, 160f);
    public static readonly Vector2 DoorFrontPosition = new(364f, 350f);
    public static readonly Vector2 FloorPlatePosition = new(160f, 360f);
    public static readonly Vector2 SignpostFrontPosition = new(285f, 374f);
    public static readonly Vector2 ObstacleFrontPosition = new(285f, 245f);

    private static readonly Rect2 ArenaBounds = new(20f, 20f, 540f, 480f);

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

    private ChestTemplate? _chestTemplate;
    private bool _isStageInitialized;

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

    public override void _EnterTree()
    {
        base._EnterTree();
        if (_isStageInitialized)
        {
            BindStageRuntime();
        }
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

        if (_chestNode is not null)
        {
            _chestTemplate = CaptureChestTemplate(_chestNode);
        }

        IsFloorPlateArmed = _pendingInitialFloorPlateArmed;

        if (_pendingInitialPlayerPosition.HasValue)
        {
            _playerAvatar.Position = _pendingInitialPlayerPosition.Value;
        }

        if (_pendingInitialFacing.HasValue)
        {
            _sensor.SetFacingDirection(_pendingInitialFacing.Value);
        }

        _isStageInitialized = true;
        BindStageRuntime();

        RefreshEntityLabels();
        QueueRedraw();
    }

    public override void _ExitTree()
    {
        UnbindStageRuntime();
        base._ExitTree();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            UnbindStageRuntime();
        }

        base.Dispose(disposing);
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

    public InteractionResult SetSignpostDefaultOption(string defaultOptionId)
    {
        SceneInteractableNode? signpost = BrokenSignpost;
        if (signpost is null)
        {
            return InteractionResult.Failure(InteractionFailureReason.TargetNotRegistered, "BrokenSignpost node is missing.");
        }

        signpost.DefaultOptionId = defaultOptionId;
        InteractionResult result = Host.RevalidateAndRegister(signpost);
        RefreshEntityLabels();
        QueueRedraw();
        return result;
    }

    public InteractionResult RepairBrokenSignpost() => SetSignpostDefaultOption(SignpostValidDefaultOption);

    public InteractionResult BreakSignpostForDemo() => SetSignpostDefaultOption(SignpostBrokenDefaultOption);

    public bool RemoveTreasureChest()
    {
        SceneInteractableNode? chest = TreasureChest;
        if (chest is null)
        {
            return false;
        }

        _chestTemplate ??= CaptureChestTemplate(chest);
        _chestNode = null;
        chest.QueueFree();
        QueueRedraw();
        return true;
    }

    public bool RestoreTreasureChest()
    {
        if (TreasureChest is not null || _chestTemplate is null)
        {
            return false;
        }

        ChestTemplate template = _chestTemplate;
        var options = new Godot.Collections.Array<SceneInteractionOptionConfig>();
        for (int i = 0; i < template.Options.Length; i++)
        {
            OptionBlueprint blueprint = template.Options[i];
            options.Add(new SceneInteractionOptionConfig
            {
                OptionId = blueprint.OptionId,
                AllowedSources = blueprint.AllowedSources,
                Priority = blueprint.Priority,
                CompletionMode = blueprint.CompletionMode,
            });
        }

        var chest = new SceneInteractableNode
        {
            Name = template.NodeName,
            Position = template.Position,
            InteractableId = template.InteractableId,
            DefaultOptionId = template.DefaultOptionId,
            CandidatePriority = template.CandidatePriority,
            Options = options,
            DynamicOptionProvider = EvaluateChestOptions,
        };

        var triggerArea = new Area2D { Name = "TriggerArea" };
        SceneInteractionPhysicsLayers.ConfigureInteractableTriggerArea(triggerArea);

        var triggerShape = new CollisionShape2D
        {
            Name = "TriggerShape",
            Shape = new CircleShape2D { Radius = template.TriggerRadius },
        };
        triggerArea.AddChild(triggerShape);
        chest.AddChild(triggerArea);

        var tagLabel = new Label
        {
            Name = "TagLabel",
            Position = template.TagLabelPosition,
            Size = template.TagLabelSize,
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
        SetNodeTagText(BrokenSignpost, IsSignpostRegistered() ? "路牌 [已修复]" : "路牌 [坏配置]");
    }

    private bool IsSignpostRegistered() => Host.TryGetRegisteredNode(SignpostId, out _);

    private void BindStageRuntime()
    {
        BindDynamicOptionProviders();

        if (_host is null || _sensor is null
            || !GodotObject.IsInstanceValid(_host)
            || !GodotObject.IsInstanceValid(_sensor))
        {
            return;
        }

        _sensor.EnsureZonesInitialized();
        if (_sensorAdapter is null || _sensorAdapter.IsDisposed)
        {
            _sensorAdapter = new DualArea2DInteractionSensorAdapter(_host, _sensor);
            _host.AttachSensor(_sensorAdapter);
        }
    }

    private void UnbindStageRuntime()
    {
        if (_sensorAdapter is null)
        {
            return;
        }

        if (_host is not null && GodotObject.IsInstanceValid(_host))
        {
            _host.DetachSensor(_sensorAdapter);
        }

        _sensorAdapter.Dispose();
        _sensorAdapter = null;
    }

    private void BindDynamicOptionProviders()
    {
        if (TreasureChest is { } chest)
        {
            chest.DynamicOptionProvider = EvaluateChestOptions;
        }

        if (LockedDoor is { } door)
        {
            door.DynamicOptionProvider = EvaluateDoorOptions;
        }

        if (FloorPlate is { } plate)
        {
            plate.DynamicOptionProvider = EvaluatePlateOptions;
        }
    }

    private IReadOnlyList<InteractionOption> EvaluateChestOptions(InteractionOptionQuery query) =>
        FilterAndProjectSpecOptions(query, option => !IsChestOpened || option.OptionId != ChestOpenOptionId);

    private IReadOnlyList<InteractionOption> EvaluateDoorOptions(InteractionOptionQuery query) =>
        FilterAndProjectSpecOptions(query, option => IsDoorUnlocked || option.OptionId != DoorEnterOptionId);

    private IReadOnlyList<InteractionOption> EvaluatePlateOptions(InteractionOptionQuery query) =>
        IsFloorPlateArmed ? FilterAndProjectSpecOptions(query) : [];

    private static IReadOnlyList<InteractionOption> FilterAndProjectSpecOptions(
        InteractionOptionQuery query,
        Func<InteractionOptionSpec, bool>? predicate = null)
    {
        InteractionTriggerSources sourceMask = query.Source == InteractionSource.Manual
            ? InteractionTriggerSources.Manual
            : InteractionTriggerSources.Contact;

        IReadOnlyList<InteractionOptionSpec> staticOptions = query.Spec.Options;
        List<InteractionOption>? projected = null;
        for (int i = 0; i < staticOptions.Count; i++)
        {
            InteractionOptionSpec optionSpec = staticOptions[i];
            if ((optionSpec.AllowedSources & sourceMask) == 0)
            {
                continue;
            }

            if (predicate is not null && !predicate(optionSpec))
            {
                continue;
            }

            projected ??= new List<InteractionOption>(staticOptions.Count);
            projected.Add(new InteractionOption(optionSpec.OptionId, optionSpec.Priority, optionSpec.CompletionMode));
        }

        return projected is null || projected.Count == 0 ? [] : projected;
    }

    private static ChestTemplate CaptureChestTemplate(SceneInteractableNode chest)
    {
        var blueprints = new List<OptionBlueprint>(chest.Options.Count);
        for (int i = 0; i < chest.Options.Count; i++)
        {
            SceneInteractionOptionConfig? option = chest.Options[i];
            if (option is null)
            {
                continue;
            }

            blueprints.Add(new OptionBlueprint(
                option.OptionId,
                option.AllowedSources,
                option.Priority,
                option.CompletionMode));
        }

        Label? tagLabel = chest.GetNodeOrNull<Label>("TagLabel");
        Vector2 tagPos = tagLabel?.Position ?? new Vector2(-70f, -48f);
        Vector2 tagSize = tagLabel?.Size ?? new Vector2(140f, 20f);
        float radius = ResolveTriggerRadius(chest, DefaultTriggerDrawRadius);

        return new ChestTemplate(
            NodeName: chest.Name.ToString(),
            Position: chest.Position,
            InteractableId: chest.InteractableId,
            DefaultOptionId: chest.DefaultOptionId,
            CandidatePriority: chest.CandidatePriority,
            TriggerRadius: radius,
            TagLabelPosition: tagPos,
            TagLabelSize: tagSize,
            Options: blueprints.ToArray());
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

    private readonly record struct OptionBlueprint(
        string OptionId,
        InteractionTriggerSources AllowedSources,
        int Priority,
        InteractionCompletionMode CompletionMode);

    private sealed record ChestTemplate(
        string NodeName,
        Vector2 Position,
        string InteractableId,
        string DefaultOptionId,
        int CandidatePriority,
        float TriggerRadius,
        Vector2 TagLabelPosition,
        Vector2 TagLabelSize,
        OptionBlueprint[] Options);
}
