using System.Diagnostics;
using Godot;

namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Executes registered <see cref="IDemoVerificationScenario"/> instances inside a real Godot <see cref="SceneTree"/>
/// and emits the machine-parsed protocol summary consumed by <c>make demo-verify</c>.
/// </summary>
public sealed class DemoVerificationRunner
{
    public const string SummaryPrefix = "PAL_DEMO_VERIFY_SUMMARY=";
    public const string OkPrefix = "PAL_DEMO_VERIFY_OK:";
    public const string FailPrefix = "PAL_DEMO_VERIFY_FAIL:";

    private readonly IReadOnlyList<IDemoVerificationScenario> _scenarios;

    public DemoVerificationRunner(IReadOnlyList<IDemoVerificationScenario> scenarios)
    {
        _scenarios = scenarios ?? throw new ArgumentNullException(nameof(scenarios));
    }

    public async Task<int> RunAsync(SceneTree tree, Node hostRoot)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(hostRoot);

        if (_scenarios.Count == 0)
        {
            var emptyReport = new DemoVerificationReport(
                Status: "failed",
                Total: 0,
                Passed: 0,
                Failed: 0,
                Scenarios: [],
                Error: "No verification scenarios registered.");
            EmitReport(emptyReport);
            return 1;
        }

        var outcomes = new List<DemoVerificationOutcome>(_scenarios.Count);

        foreach (IDemoVerificationScenario scenario in _scenarios)
        {
            var scenarioContainer = new Node { Name = $"Scenario_{scenario.Name}" };
            hostRoot.AddChild(scenarioContainer);
            var context = new DemoVerificationContext(tree, scenarioContainer);

            var sw = Stopwatch.StartNew();
            DemoVerificationOutcome outcome;
            try
            {
                DemoVerificationOutcome raw = await scenario.ExecuteAsync(context);
                sw.Stop();
                outcome = raw with { DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2) };
            }
            catch (Exception ex)
            {
                sw.Stop();
                DemoProtocolOutput.WriteError($"Demo verification scenario '{scenario.Name}' threw {ex.GetType().Name}: {ex.Message}");
                outcome = DemoVerificationOutcome.Fail(
                    scenario.Name,
                    $"Unhandled {ex.GetType().Name}: {ex.Message}",
                    Math.Round(sw.Elapsed.TotalMilliseconds, 2));
            }
            finally
            {
                if (GodotObject.IsInstanceValid(scenarioContainer))
                {
                    if (scenarioContainer.GetParent() == hostRoot)
                    {
                        hostRoot.RemoveChild(scenarioContainer);
                    }

                    scenarioContainer.QueueFree();
                }

                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }

            outcomes.Add(outcome);
        }

        int passedCount = outcomes.Count(o => o.Passed);
        int failedCount = outcomes.Count - passedCount;
        bool allPassed = failedCount == 0 && outcomes.Count > 0;

        var report = new DemoVerificationReport(
            Status: allPassed ? "passed" : "failed",
            Total: outcomes.Count,
            Passed: passedCount,
            Failed: failedCount,
            Scenarios: outcomes,
            Error: allPassed ? null : $"{failedCount} verification scenario(s) failed.");

        EmitReport(report);
        return allPassed ? 0 : 1;
    }

    public static void EmitFatalFailure(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        var message = $"Fatal verification runner error ({ex.GetType().Name}): {ex.Message}";
        DemoProtocolOutput.WriteError(message);
        var report = new DemoVerificationReport(
            Status: "failed",
            Total: 0,
            Passed: 0,
            Failed: 1,
            Scenarios: [],
            Error: message);
        EmitReport(report);
    }

    private static void EmitReport(DemoVerificationReport report)
    {
        DemoProtocolOutput.WriteLine($"{SummaryPrefix}{report.ToJsonLine()}");
        if (string.Equals(report.Status, "passed", StringComparison.Ordinal))
        {
            DemoProtocolOutput.WriteLine($"{OkPrefix} total={report.Total} passed={report.Passed} failed={report.Failed}");
        }
        else
        {
            DemoProtocolOutput.WriteLine($"{FailPrefix} total={report.Total} passed={report.Passed} failed={report.Failed} error={report.Error ?? "verification failed"}");
        }
    }
}
