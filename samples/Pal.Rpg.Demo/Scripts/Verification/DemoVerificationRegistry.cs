namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Central registry of headless verification scenarios executed under <c>--verify-interaction</c>.
/// </summary>
public static class DemoVerificationRegistry
{
    public static IReadOnlyList<IDemoVerificationScenario> CreateDefaultScenarios() =>
    [
        new InteractionConnectivityVerificationScenario(),
        new InteractionSensorPullVerificationScenario(),
        new InteractionExternalCandidateVerificationScenario(),
        new InteractionDynamicConditionsVerificationScenario(),
        new InteractionNodeLifecycleVerificationScenario(),
        new InteractionUnloadRebuildVerificationScenario(),
        new InteractionValidationClosureVerificationScenario(),
        new DemoMainAndStageSceneVerificationScenario(),
    ];
}
