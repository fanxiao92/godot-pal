using Microsoft.Extensions.Logging;
using Pal.Core.Battle;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.BattleSolver.Tests;

public sealed class BattleSolverLoggingTests
{
    [Fact]
    public void BattleSolver_logs_solve_summary_and_keeps_internal_search_tree_silent()
    {
        var loggerFactory = new FakeLoggerFactory { MinimumLevel = LogLevel.Trace };
        var (setup, data) = SolverBattleFixture.Create(10, playerAttack: 200);
        var solver = new BattleSolver(loggerFactory);

        var report = solver.Solve(new SolveRequest(setup, data, Budget: new SearchBudget(NodeLimit: 50)), new FixedClock());

        Assert.Equal("found", report.Conclusion);
        Assert.True(report.Scope.NodesEvaluated > 0);

        var solverCategory = typeof(BattleSolver).FullName!;
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == solverCategory
            && e.Level == LogLevel.Information
            && e.EventId.Name == "SolveStarted");
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == solverCategory
            && e.Level == LogLevel.Information
            && e.EventId.Name == "SolveCompleted"
            && Equals(e.Properties["Conclusion"], "found"));

        // Internal search-tree BattleSession.StartHeadless simulations MUST stay completely silent.
        Assert.DoesNotContain(loggerFactory.Events, e =>
            e.Category.StartsWith("Pal.Core.Battle.", StringComparison.Ordinal));
    }

    [Fact]
    public void BattleSolver_logs_rejection_and_batch_summary()
    {
        var loggerFactory = new FakeLoggerFactory { MinimumLevel = LogLevel.Trace };
        var (setup, data) = SolverBattleFixture.Create(10, playerAttack: 200);
        var solver = new BattleSolver(loggerFactory);

        var batch = solver.SolveBatch(
            [
                new SolveRequest(setup, data, Budget: new SearchBudget(NodeLimit: 50)),
                new SolveRequest(setup, data, Budget: new SearchBudget(BeamWidth: 0))
            ],
            () => new FixedClock());

        Assert.Equal(1, batch.Summary.Found);
        Assert.Equal(1, batch.Summary.InvalidInput);

        var solverCategory = typeof(BattleSolver).FullName!;
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == solverCategory
            && e.Level == LogLevel.Warning
            && e.EventId.Name == "SolveInputRejected");
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == solverCategory
            && e.Level == LogLevel.Information
            && e.EventId.Name == "BatchSolveCompleted"
            && Equals(e.Properties["TotalCount"], 2));
    }

    private sealed class FixedClock : ISolverClock
    {
        public long ElapsedMilliseconds => 0;
    }
}
