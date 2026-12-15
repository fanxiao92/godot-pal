using Microsoft.Extensions.Logging;
using Pal.Core.Battle;

namespace Pal.Core.Events;

internal static partial class EventsLog
{
    [LoggerMessage(
        EventName = "WorldInitialized",
        Level = LogLevel.Information,
        Message = "DynamicEventWorld initialized: SceneId={SceneId}, ObjectCount={ObjectCount}, IsCampaign={IsCampaign}")]
    public static partial void WorldInitialized(
        ILogger logger,
        int sceneId,
        int objectCount,
        bool isCampaign);

    [LoggerMessage(
        EventName = "SceneChanged",
        Level = LogLevel.Information,
        Message = "Scene changed: FromSceneId={FromSceneId}, ToSceneId={ToSceneId}, ActiveObjectCount={ActiveObjectCount}")]
    public static partial void SceneChanged(
        ILogger logger,
        int fromSceneId,
        int toSceneId,
        int activeObjectCount);

    [LoggerMessage(
        EventName = "MapReloaded",
        Level = LogLevel.Information,
        Message = "Map reloaded: SceneId={SceneId}, MapId={MapId}")]
    public static partial void MapReloaded(
        ILogger logger,
        int sceneId,
        int mapId);

    [LoggerMessage(
        EventName = "BattleResultApplied",
        Level = LogLevel.Information,
        Message = "Battle result applied to world: Outcome={Outcome}, SceneId={SceneId}, WorldEffectCount={WorldEffectCount}")]
    public static partial void BattleResultApplied(
        ILogger logger,
        ClassicBattlePhase outcome,
        int sceneId,
        int worldEffectCount);

    [LoggerMessage(
        EventName = "DynamicEventSessionStarted",
        Level = LogLevel.Information,
        Message = "DynamicEventSession started: SceneId={SceneId}, ActiveObjectCount={ActiveObjectCount}")]
    public static partial void DynamicEventSessionStarted(
        ILogger logger,
        int sceneId,
        int activeObjectCount);

    [LoggerMessage(
        EventName = "ScriptStarted",
        Level = LogLevel.Debug,
        Message = "Trigger script started: ScriptEntry={ScriptEntry}, CallerId={CallerId}")]
    public static partial void ScriptStarted(
        ILogger logger,
        int scriptEntry,
        int callerId);

    [LoggerMessage(
        EventName = "ScriptCompleted",
        Level = LogLevel.Debug,
        Message = "Trigger script completed: ScriptEntry={ScriptEntry}, Phase={Phase}, Success={Success}, NextEntry={NextEntry}")]
    public static partial void ScriptCompleted(
        ILogger logger,
        int scriptEntry,
        TriggerScriptPhase phase,
        bool success,
        int nextEntry);

    [LoggerMessage(
        EventName = "ScriptBattleRequested",
        Level = LogLevel.Information,
        Message = "Trigger script requested battle: EnemyTeamId={EnemyTeamId}, IsBoss={IsBoss}, CallerId={CallerId}")]
    public static partial void ScriptBattleRequested(
        ILogger logger,
        int enemyTeamId,
        bool isBoss,
        int callerId);
}
