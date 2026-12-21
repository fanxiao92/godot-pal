using Microsoft.Extensions.Logging;

namespace Pal.Game.Logging;

internal static partial class MainLog
{
    [LoggerMessage(
        EventName = "FullscreenToggled",
        Level = LogLevel.Information,
        Message = "Fullscreen toggled: Fullscreen={Fullscreen}, Persisted={Persisted}")]
    public static partial void FullscreenToggled(ILogger logger, bool fullscreen, bool persisted);

    [LoggerMessage(
        EventName = "WorldSceneSwitched",
        Level = LogLevel.Information,
        Message = "World scene switched: SceneId={SceneId}, MapId={MapId}, Switches={Switches}, ElapsedMs={ElapsedMs:F2}")]
    public static partial void WorldSceneSwitched(ILogger logger, int sceneId, int mapId, int switches, double elapsedMs);

    [LoggerMessage(
        EventName = "WorldMapReloaded",
        Level = LogLevel.Information,
        Message = "World map reloaded: SceneId={SceneId}, MapId={MapId}, Reloads={Reloads}")]
    public static partial void WorldMapReloaded(ILogger logger, int sceneId, int mapId, int reloads);

    [LoggerMessage(
        EventName = "WorldMenuOpened",
        Level = LogLevel.Debug,
        Message = "Exploration main menu opened; world frozen until close.")]
    public static partial void WorldMenuOpened(ILogger logger);

    [LoggerMessage(
        EventName = "WorldMenuClosed",
        Level = LogLevel.Debug,
        Message = "Exploration main menu closed; exploration resumes on next update.")]
    public static partial void WorldMenuClosed(ILogger logger);

    [LoggerMessage(
        EventName = "DesktopSettingsSaved",
        Level = LogLevel.Information,
        Message = "Desktop settings saved: Master={MasterVolumePercent}, Bgm={BgmVolumePercent}, Sfx={SfxVolumePercent}, MusicMuted={MusicMuted}, SoundMuted={SoundMuted}")]
    public static partial void DesktopSettingsSaved(
        ILogger logger,
        int masterVolumePercent,
        int bgmVolumePercent,
        int sfxVolumePercent,
        bool musicMuted,
        bool soundMuted);

    [LoggerMessage(
        EventName = "DesktopSettingsSaveFailed",
        Level = LogLevel.Warning,
        Message = "Desktop settings save failed: Reason={Reason}")]
    public static partial void DesktopSettingsSaveFailed(ILogger logger, string reason);

    [LoggerMessage(
        EventName = "QuitRequestedFromMenu",
        Level = LogLevel.Information,
        Message = "Quit requested from {Source}.")]
    public static partial void QuitRequestedFromMenu(ILogger logger, string source);

    [LoggerMessage(
        EventName = "WorldItemUsed",
        Level = LogLevel.Debug,
        Message = "World item used: ObjectId={ObjectId}, TargetRoleId={TargetRoleId}, Success={Success}")]
    public static partial void WorldItemUsed(ILogger logger, int objectId, int targetRoleId, bool success);

    [LoggerMessage(
        EventName = "WorldMagicOnUse",
        Level = LogLevel.Debug,
        Message = "World magic on-use: ObjectId={ObjectId}, Caller={Caller}, Success={Success}")]
    public static partial void WorldMagicOnUse(ILogger logger, int objectId, int caller, bool success);

    [LoggerMessage(
        EventName = "WorldMagicOnSuccess",
        Level = LogLevel.Debug,
        Message = "World magic on-success: ObjectId={ObjectId}, Success={Success}")]
    public static partial void WorldMagicOnSuccess(ILogger logger, int objectId, bool success);

    [LoggerMessage(
        EventName = "WorldSaveRejected",
        Level = LogLevel.Warning,
        Message = "World save rejected: Slot={Slot}, Reason={Reason}")]
    public static partial void WorldSaveRejected(ILogger logger, int slot, string reason);

    [LoggerMessage(
        EventName = "WorldSaveFailed",
        Level = LogLevel.Warning,
        Message = "World save failed: Slot={Slot}, Reason={Reason}")]
    public static partial void WorldSaveFailed(ILogger logger, int slot, string reason);

    [LoggerMessage(
        EventName = "WorldSaveCompleted",
        Level = LogLevel.Information,
        Message = "World save completed: Slot={Slot}, SceneId={SceneId}, SavedTimes={SavedTimes}")]
    public static partial void WorldSaveCompleted(ILogger logger, int slot, int sceneId, int savedTimes);

    [LoggerMessage(
        EventName = "WorldLoadFailed",
        Level = LogLevel.Error,
        Message = "World load failed (terminal=closable): Slot={Slot}, Reason={Reason}, RecoverySlotKept={RecoverySlotKept}")]
    public static partial void WorldLoadFailed(ILogger logger, int slot, string reason, int recoverySlotKept);

    [LoggerMessage(
        EventName = "WorldLoadCompleted",
        Level = LogLevel.Information,
        Message = "World load completed: Slot={Slot}, SceneId={SceneId}, MapId={MapId}, SavedTimes={SavedTimes}")]
    public static partial void WorldLoadCompleted(ILogger logger, int slot, int sceneId, int mapId, int savedTimes);

    [LoggerMessage(
        EventName = "WorldLostReloadRequested",
        Level = LogLevel.Information,
        Message = "World lost-reload requested: Position={Position}, EnemyTeam={EnemyTeam}, IsBoss={IsBoss}, RecoverySlot={RecoverySlot}")]
    public static partial void WorldLostReloadRequested(ILogger logger, string position, string enemyTeam, bool isBoss, int recoverySlot);

    [LoggerMessage(
        EventName = "WorldLostReloadCompleted",
        Level = LogLevel.Information,
        Message = "World lost-reload completed: Slot={Slot}, SceneId={SceneId}, SavedTimes={SavedTimes}")]
    public static partial void WorldLostReloadCompleted(ILogger logger, int slot, int sceneId, int savedTimes);

    [LoggerMessage(
        EventName = "WorldLostReloadFailed",
        Level = LogLevel.Warning,
        Message = "World lost-reload failed: Reason={Reason}, RecoverySlot={RecoverySlot}, Mode={Mode}")]
    public static partial void WorldLostReloadFailed(ILogger logger, string reason, int recoverySlot, string mode);

    [LoggerMessage(
        EventName = "WorldShopOpened",
        Level = LogLevel.Debug,
        Message = "World shop opened: Mode={Mode}, Store={Store}, Auto={Auto}")]
    public static partial void WorldShopOpened(ILogger logger, string mode, string store, bool auto);

    [LoggerMessage(
        EventName = "WorldShopClosed",
        Level = LogLevel.Debug,
        Message = "World shop closed; script resumes on next update.")]
    public static partial void WorldShopClosed(ILogger logger);

    [LoggerMessage(
        EventName = "WorldBattleStarted",
        Level = LogLevel.Information,
        Message = "World battle started: EnemyTeamId={EnemyTeamId}, IsBoss={IsBoss}, PartyRoles={PartyRoles}")]
    public static partial void WorldBattleStarted(ILogger logger, int enemyTeamId, bool isBoss, string partyRoles);

    [LoggerMessage(
        EventName = "WorldBattleSettlementPageAdvanced",
        Level = LogLevel.Debug,
        Message = "Battle settlement page advanced: PageIndex={PageIndex}, Confirmed={Confirmed}, ShownAt={ShownAt}, PreviousTick={PreviousTick}, CurrentTick={CurrentTick}")]
    public static partial void WorldBattleSettlementPageAdvanced(
        ILogger logger, int pageIndex, bool confirmed, uint shownAt, uint previousTick, uint currentTick);

    [LoggerMessage(
        EventName = "WorldBattleCompleted",
        Level = LogLevel.Information,
        Message = "World battle completed: EnemyTeamId={EnemyTeamId}, Outcome={Outcome}, ExperienceGranted={ExperienceGranted}, CashGranted={CashGranted}")]
    public static partial void WorldBattleCompleted(ILogger logger, int enemyTeamId, string outcome, int experienceGranted, int cashGranted);

    [LoggerMessage(
        EventName = "TitleMenuStarted",
        Level = LogLevel.Information,
        Message = "Title menu started: Phase={Phase}, CutsceneManifest={CutsceneManifest}")]
    public static partial void TitleMenuStarted(ILogger logger, string phase, string cutsceneManifest);

    [LoggerMessage(
        EventName = "TitleSplashPaletteMissing",
        Level = LogLevel.Warning,
        Message = "Skipping title splash: day palette {PaletteId} is absent from the world manifest.")]
    public static partial void TitleSplashPaletteMissing(ILogger logger, int paletteId);

    [LoggerMessage(
        EventName = "TitleNewGameStarted",
        Level = LogLevel.Information,
        Message = "Title new game started: SceneId={SceneId}, MapId={MapId}")]
    public static partial void TitleNewGameStarted(ILogger logger, int sceneId, int mapId);

    [LoggerMessage(
        EventName = "TitleLoadFailed",
        Level = LogLevel.Warning,
        Message = "Title load failed: Slot={Slot}, Reason={Reason}")]
    public static partial void TitleLoadFailed(ILogger logger, int slot, string reason);

    [LoggerMessage(
        EventName = "TitleLoadStarted",
        Level = LogLevel.Information,
        Message = "Title load started: Slot={Slot}, SceneId={SceneId}, MapId={MapId}")]
    public static partial void TitleLoadStarted(ILogger logger, int slot, int sceneId, int mapId);

    [LoggerMessage(
        EventName = "WorldEndingStarted",
        Level = LogLevel.Information,
        Message = "World ending started: Position={Position}, RngId={RngId}")]
    public static partial void WorldEndingStarted(ILogger logger, string position, int rngId);

    [LoggerMessage(
        EventName = "WorldEndingCompleted",
        Level = LogLevel.Information,
        Message = "World ending completed: Mode={Mode}, Steps={Steps}")]
    public static partial void WorldEndingCompleted(ILogger logger, string mode, int steps);

    [LoggerMessage(
        EventName = "WorldReturnToTitle",
        Level = LogLevel.Information,
        Message = "World return to title: Mode={Mode}")]
    public static partial void WorldReturnToTitle(ILogger logger, string mode);

    [LoggerMessage(
        EventName = "BattlePresentationStarted",
        Level = LogLevel.Information,
        Message = "Battle presentation started (presentation-only, not real gameplay): SetupSource={SetupSource}, DataVersion={DataVersion}")]
    public static partial void BattlePresentationStarted(ILogger logger, string setupSource, string dataVersion);

    [LoggerMessage(
        EventName = "BattlePresentationCompleted",
        Level = LogLevel.Information,
        Message = "Battle presentation completed (presentation-only, not real gameplay): EndCondition={EndCondition}, InputSource={InputSource}")]
    public static partial void BattlePresentationCompleted(ILogger logger, string endCondition, string inputSource);
}
