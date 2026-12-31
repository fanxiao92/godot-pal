namespace Pal.Gameplay.Narrative;

/// <summary>
/// State kind of an immutable <see cref="NarrativeStep"/> snapshot returned by <see cref="NarrativeStepper.Step"/>.
/// </summary>
public enum NarrativeStepKind
{
    /// <summary>Stepper has been constructed but <see cref="NarrativeStepper.Step"/> has not yet been called.</summary>
    NotStarted = 0,

    /// <summary>Awaiting host presentation of a dialogue line and an explicit <see cref="NarrativeStepper.AdvanceLine"/> call.</summary>
    Line = 1,

    /// <summary>Awaiting host option selection via <see cref="NarrativeStepper.SelectOption"/> or <see cref="NarrativeStepper.SelectOptionById"/>.</summary>
    Options = 2,

    /// <summary>Awaiting host command execution and a matching <see cref="NarrativeStepper.CompleteCommand"/> receipt.</summary>
    Command = 3,

    /// <summary>Dialogue reached natural completion or <c>&lt;&lt;stop&gt;&gt;</c>.</summary>
    Completed = 4,

    /// <summary>Dialogue was explicitly aborted by the host or gracefully aborted by a runtime fallback policy.</summary>
    Aborted = 5,

    /// <summary>Dialogue terminated due to an unrecoverable runtime fault (see <see cref="NarrativeStep.FaultDiagnostic"/>).</summary>
    Faulted = 6,
}
