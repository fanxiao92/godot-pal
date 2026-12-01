using Pal.Core.Exploration;
using Pal.Core.State;

namespace Pal.Core.Events;

/// <summary>Immutable campaign scene table row (global.h SCENE: 1-based SceneId, mutable MapId,
/// script entries, and 0-based start / 1-based inclusive end event-object window).</summary>
public sealed record CampaignSceneDefinition(
    int SceneId,
    int MapId,
    int OnEnter,
    int OnTeleport,
    int EventObjectStartIndex,
    int EventObjectEndIndex);

/// <summary>Input bundle for DynamicEventWorld.CreateNewGame (global.c PAL_LoadDefaultGame + PAL_InitGameData).</summary>
public sealed record CampaignWorldDefinition(
    IReadOnlyList<CampaignSceneDefinition> Scenes,
    IReadOnlyList<SceneObject> AllObjects,
    IReadOnlyList<BattleRoleSnapshot> InitialRoles,
    SceneSprite LeaderSprite,
    StaticSceneRules? MinimalRules = null,
    IReadOnlyDictionary<int, int>? PlayerSpriteNumbers = null);

/// <summary>Freshly initialized New Game live owners produced by DynamicEventWorld.CreateNewGame.</summary>
public sealed record NewGameWorldBundle(
    DynamicEventWorld World,
    RoleLiveState RoleLiveState,
    CashLiveState CashLiveState,
    InventoryLiveState InventoryLiveState);

/// <summary>Mutable runtime SCENE row owned by DynamicEventWorld (global.h SCENE).</summary>
public sealed class DynamicSceneEntry(int sceneId, int mapId, int onEnter, int onTeleport,
    int eventObjectStartIndex, int eventObjectEndIndex)
{
    public int SceneId { get; } = sceneId;
    public int MapId { get; internal set; } = mapId;
    public int OnEnter { get; internal set; } = onEnter;
    public int OnTeleport { get; internal set; } = onTeleport;
    public int EventObjectStartIndex { get; } = eventObjectStartIndex;
    public int EventObjectEndIndex { get; } = eventObjectEndIndex;

    internal DynamicSceneEntry Clone() => new(SceneId, MapId, OnEnter, OnTeleport, EventObjectStartIndex, EventObjectEndIndex);
}

/// <summary>One slot of gpGlobals->rgTrail[5] (global.h TRAIL).</summary>
public readonly record struct PartyTrailSlot(int X, int Y, int Direction);

/// <summary>Resolved trailing party member or follower position and gesture (scene.c PAL_UpdatePartyGestures).</summary>
public readonly record struct PartyMemberPose(
    int PartyIndex,
    bool IsFollower,
    int RoleOrSpriteId,
    int X,
    int Y,
    int Direction,
    int StepFrame3,
    int StepFrame4);

/// <summary>Two-phase scene switch request armed by 0x0059 changeScene; committed by the host via CommitSceneChange.</summary>
public sealed record PendingSceneChangeRequest(int TargetSceneId, int TargetMapId, int OnEnter, int OnTeleport);

/// <summary>Two-phase current-scene hot map reload request armed by 0x0099 changeSceneMap(0xFFFF, mapNum).</summary>
public sealed record PendingMapReloadRequest(int SceneId, int NewMapId);

/// <summary>Observable stub event emitted by 0x0047 playSound (M8-ObservableStub, audio playback deferred to M9).</summary>
public sealed record TriggerSoundRequest(TriggerPosition Position, int SoundId);

/// <summary>Observable stub event emitted by 0x0077 stopMusic (M8-ObservableStub).</summary>
public sealed record TriggerStopMusicRequest(TriggerPosition Position, int FadeSeconds);

/// <summary>Observable stub event emitted by 0x00A3 playCdMusic (M8-ObservableStub).</summary>
public sealed record TriggerCdMusicRequest(TriggerPosition Position, int Track, int FallbackMusicId);

/// <summary>Observable stub event emitted by 0x0092 showMagicCastAnimation (M8-ObservableStub).</summary>
public sealed record TriggerMagicCastAnimationRequest(TriggerPosition Position, int PlayerOperand);
