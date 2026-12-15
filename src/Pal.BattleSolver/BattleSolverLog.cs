using Microsoft.Extensions.Logging;
using Pal.Core.Battle;

namespace Pal.BattleSolver;

internal static partial class BattleSolverLog
{
    [LoggerMessage(
        EventName = "SolveStarted",
        Level = LogLevel.Information,
        Message = "BattleSolver started: EnemyTeamId={EnemyTeamId}, Goal={Goal}, BeamWidth={BeamWidth}, NodeLimit={NodeLimit}, RoundLimit={RoundLimit}")]
    public static partial void SolveStarted(
        ILogger logger,
        int enemyTeamId,
        BattleGoal goal,
        int beamWidth,
        int nodeLimit,
        int roundLimit);

    [LoggerMessage(
        EventName = "SolveCompleted",
        Level = LogLevel.Information,
        Message = "BattleSolver completed: EnemyTeamId={EnemyTeamId}, Goal={Goal}, Conclusion={Conclusion}, StopCondition={StopCondition}, NodesEvaluated={NodesEvaluated}, ElapsedMs={ElapsedMs}")]
    public static partial void SolveCompleted(
        ILogger logger,
        int enemyTeamId,
        BattleGoal goal,
        string conclusion,
        string stopCondition,
        int nodesEvaluated,
        long elapsedMs);

    [LoggerMessage(
        EventName = "SolveInputRejected",
        Level = LogLevel.Warning,
        Message = "BattleSolver input rejected: FailureStage={FailureStage}, FailureReason={FailureReason}")]
    public static partial void SolveInputRejected(
        ILogger logger,
        string failureStage,
        string failureReason);

    [LoggerMessage(
        EventName = "BatchSolveCompleted",
        Level = LogLevel.Information,
        Message = "BattleSolver batch completed: TotalCount={TotalCount}, FoundCount={FoundCount}, NotFoundCount={NotFoundCount}, InvalidInputCount={InvalidInputCount}")]
    public static partial void BatchSolveCompleted(
        ILogger logger,
        int totalCount,
        int foundCount,
        int notFoundCount,
        int invalidInputCount);
}
