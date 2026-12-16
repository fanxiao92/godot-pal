using Microsoft.Extensions.Logging;

namespace Pal.Core.Battle;

internal static partial class BattleLog
{
    [LoggerMessage(
        EventName = "BattleDataRepositoryInitialized",
        Level = LogLevel.Debug,
        Message = "BattleDataRepository initialized: DataVersion={DataVersion}, EnemyTeams={EnemyTeamCount}, Players={PlayerCount}")]
    public static partial void BattleDataRepositoryInitialized(
        ILogger logger,
        string dataVersion,
        int enemyTeamCount,
        int playerCount);

    [LoggerMessage(
        EventName = "BattleDataImported",
        Level = LogLevel.Information,
        Message = "Battle data imported: DataVersion={DataVersion}, EnemyTeams={EnemyTeamCount}, Players={PlayerCount}")]
    public static partial void BattleDataImported(
        ILogger logger,
        string dataVersion,
        int enemyTeamCount,
        int playerCount);

    [LoggerMessage(
        EventName = "BattleDataImportFailed",
        Level = LogLevel.Warning,
        Message = "Battle data import rejected: Reason={Reason}")]
    public static partial void BattleDataImportFailed(
        ILogger logger,
        string reason);

    [LoggerMessage(
        EventName = "BattleDataVersionMismatch",
        Level = LogLevel.Warning,
        Message = "Battle data version mismatch: RequestedVersion={RequestedVersion}, ExpectedVersion={ExpectedVersion}")]
    public static partial void BattleDataVersionMismatch(
        ILogger logger,
        string requestedVersion,
        string expectedVersion);

    [LoggerMessage(
        EventName = "BattleSessionStarted",
        Level = LogLevel.Information,
        Message = "BattleSession started: EnemyTeamId={EnemyTeamId}, IsBoss={IsBoss}, Presented={EnablePresentationPauses}, Goal={Goal}")]
    public static partial void BattleSessionStarted(
        ILogger logger,
        int enemyTeamId,
        bool isBoss,
        bool enablePresentationPauses,
        BattleGoal goal);

    [LoggerMessage(
        EventName = "BattleSessionCompleted",
        Level = LogLevel.Information,
        Message = "BattleSession completed: EnemyTeamId={EnemyTeamId}, Outcome={Outcome}, Round={Round}, EventCount={EventCount}")]
    public static partial void BattleSessionCompleted(
        ILogger logger,
        int enemyTeamId,
        ClassicBattlePhase outcome,
        int round,
        int eventCount);

    [LoggerMessage(
        EventName = "BattleLifecycleStarted",
        Level = LogLevel.Information,
        Message = "Battle lifecycle started: PartyCount={PartyCount}, EnemyCount={EnemyCount}, IsBoss={IsBoss}, CombatScripts={CombatScripts}")]
    public static partial void BattleLifecycleStarted(
        ILogger logger,
        int partyCount,
        int enemyCount,
        bool isBoss,
        bool combatScripts);

    [LoggerMessage(
        EventName = "BattleLifecycleCompleted",
        Level = LogLevel.Information,
        Message = "Battle lifecycle completed: Outcome={Outcome}, ExperienceGranted={ExperienceGranted}, CashGranted={CashGranted}")]
    public static partial void BattleLifecycleCompleted(
        ILogger logger,
        ClassicBattlePhase outcome,
        int experienceGranted,
        int cashGranted);

    [LoggerMessage(
        EventName = "ClassicBattleStarted",
        Level = LogLevel.Debug,
        Message = "ClassicBattleSession started: PartyCount={PartyCount}, EnemyCount={EnemyCount}, IsBoss={IsBoss}")]
    public static partial void ClassicBattleStarted(
        ILogger logger,
        int partyCount,
        int enemyCount,
        bool isBoss);

    [LoggerMessage(
        EventName = "ClassicBattleCompleted",
        Level = LogLevel.Debug,
        Message = "ClassicBattleSession completed: Outcome={Outcome}, Round={Round}, ExperienceGained={ExperienceGained}, CashGained={CashGained}")]
    public static partial void ClassicBattleCompleted(
        ILogger logger,
        ClassicBattlePhase outcome,
        int round,
        int experienceGained,
        int cashGained);
}
