namespace Pal.BattleSolver;

public sealed record BatchSolveItem(int Index, SolveReport Report);
public sealed record BatchBottleneck(int Index, string StopCondition, long? EnemyRemainingHp, int? FirstDeathRound);
public sealed record BatchSolveSummary(int Found, int NotFound, int InvalidInput, IReadOnlyList<BatchBottleneck> Bottlenecks);
public sealed record BatchSolveReport(IReadOnlyList<BatchSolveItem> Items, BatchSolveSummary Summary);

public sealed partial class BattleSolver
{
    /// <summary>Each item gets an independent search budget and a fresh host clock. Invalid
    /// entries are retained as invalid_input and never counted as ordinary search bottlenecks.</summary>
    public BatchSolveReport SolveBatch(IReadOnlyList<SolveRequest?> requests, Func<ISolverClock> clockFactory)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(clockFactory);
        var items = requests.Select((request, index) => new BatchSolveItem(index + 1, Solve(request!, clockFactory()))).ToArray();
        var summary = new BatchSolveSummary(
            items.Count(i => i.Report.Conclusion == "found"),
            items.Count(i => i.Report.Conclusion == "not_found_within_scope"),
            items.Count(i => i.Report.Conclusion == "invalid_input"),
            items.Where(i => i.Report.Conclusion == "not_found_within_scope").Select(i => new BatchBottleneck(i.Index,
                i.Report.Scope.StopCondition, i.Report.NearMisses.FirstOrDefault()?.Diagnosis.EnemyRemainingHp,
                i.Report.NearMisses.FirstOrDefault()?.Diagnosis.FirstDeathRound)).ToArray());
        BattleSolverLog.BatchSolveCompleted(_logger, items.Length, summary.Found, summary.NotFound, summary.InvalidInput);
        return new(items, summary);
    }
}
