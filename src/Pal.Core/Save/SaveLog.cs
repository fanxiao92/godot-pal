using Microsoft.Extensions.Logging;

namespace Pal.Core.Save;

internal static partial class SaveLog
{
    [LoggerMessage(
        EventName = "SaveCaptured",
        Level = LogLevel.Information,
        Message = "Exploration save captured: SaveSlot={SaveSlot}, SceneId={SceneId}, Boundary={Boundary}, DeltaObjectCount={DeltaObjectCount}")]
    public static partial void SaveCaptured(
        ILogger logger,
        int saveSlot,
        int sceneId,
        long boundary,
        int deltaObjectCount);

    [LoggerMessage(
        EventName = "SaveRejected",
        Level = LogLevel.Warning,
        Message = "Exploration save rejected: SaveSlot={SaveSlot}, Rejection={Rejection}, RequestBoundary={RequestBoundary}, CurrentBoundary={CurrentBoundary}")]
    public static partial void SaveRejected(
        ILogger logger,
        int saveSlot,
        ExplorationSaveRejection rejection,
        long requestBoundary,
        long currentBoundary);

    [LoggerMessage(
        EventName = "SaveRoleRestoreBuilt",
        Level = LogLevel.Information,
        Message = "Role restore plan built: SaveSlot={SaveSlot}, RoleCount={RoleCount}, PartyCount={PartyCount}, InventoryCount={InventoryCount}")]
    public static partial void SaveRoleRestoreBuilt(
        ILogger logger,
        int saveSlot,
        int roleCount,
        int partyCount,
        int inventoryCount);

    [LoggerMessage(
        EventName = "SaveRoleRestoreRejected",
        Level = LogLevel.Warning,
        Message = "Role restore plan rejected: SaveSlot={SaveSlot}, Reason={Reason}")]
    public static partial void SaveRoleRestoreRejected(
        ILogger logger,
        int saveSlot,
        string reason);

    [LoggerMessage(
        EventName = "SaveWorldRestoreBuilt",
        Level = LogLevel.Information,
        Message = "World restore plan built: Mode={Mode}, SceneId={SceneId}, DeltaObjectCount={DeltaObjectCount}, SceneScriptCount={SceneScriptCount}")]
    public static partial void SaveWorldRestoreBuilt(
        ILogger logger,
        string mode,
        int sceneId,
        int deltaObjectCount,
        int sceneScriptCount);

    [LoggerMessage(
        EventName = "SaveWorldRestoreRejected",
        Level = LogLevel.Warning,
        Message = "World restore plan rejected: Mode={Mode}, SceneId={SceneId}, Reason={Reason}")]
    public static partial void SaveWorldRestoreRejected(
        ILogger logger,
        string mode,
        int sceneId,
        string reason);
}
