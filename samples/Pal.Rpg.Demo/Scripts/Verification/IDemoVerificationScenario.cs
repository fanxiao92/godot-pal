namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Extensible contract for headless verification scenarios executed by <see cref="DemoVerificationRunner"/>.
/// Subsequent tickets register additional interaction scenarios without modifying the runner or scene entry point.
/// </summary>
public interface IDemoVerificationScenario
{
    string Name { get; }

    Task<DemoVerificationOutcome> ExecuteAsync(DemoVerificationContext context);
}
