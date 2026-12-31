using System.Collections.ObjectModel;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable state snapshot returned by <see cref="NarrativeStepper.Step"/> and exposed via <see cref="NarrativeStepper.CurrentStep"/>.
/// </summary>
public sealed record NarrativeStep
{
    private static readonly IReadOnlyList<NarrativeOption> EmptyOptions =
        new ReadOnlyCollection<NarrativeOption>([]);

    private NarrativeStep(
        NarrativeStepKind kind,
        string? currentNodeTitle,
        bool isSkipMode,
        NarrativeLinePayload? line = null,
        IReadOnlyList<NarrativeOption>? options = null,
        IReadOnlyList<NarrativeOption>? allOptions = null,
        NarrativeCommandPayload? command = null,
        string? abortReason = null,
        NarrativeDiagnostic? faultDiagnostic = null)
    {
        Kind = kind;
        CurrentNodeTitle = string.IsNullOrWhiteSpace(currentNodeTitle) ? null : currentNodeTitle.Trim();
        IsSkipMode = isSkipMode;
        Line = line;
        Options = options ?? EmptyOptions;
        AllOptions = allOptions ?? EmptyOptions;
        Command = command;
        AbortReason = abortReason;
        FaultDiagnostic = faultDiagnostic;
    }

    public NarrativeStepKind Kind { get; }

    public string? CurrentNodeTitle { get; }

    public bool IsTerminal =>
        Kind is NarrativeStepKind.Completed or NarrativeStepKind.Aborted or NarrativeStepKind.Faulted;

    public bool IsSkipMode { get; }

    public NarrativeLinePayload? Line { get; }

    /// <summary>Selectable options (<see cref="NarrativeOption.IsAvailable"/> == <see langword="true"/>) in authored order.</summary>
    public IReadOnlyList<NarrativeOption> Options { get; }

    /// <summary>All options in the option group, including unavailable options annotated with <see cref="NarrativeOption.IsAvailable"/> == <see langword="false"/>.</summary>
    public IReadOnlyList<NarrativeOption> AllOptions { get; }

    public NarrativeCommandPayload? Command { get; }

    public string? AbortReason { get; }

    public NarrativeDiagnostic? FaultDiagnostic { get; }

    internal static NarrativeStep NotStarted(string startNodeTitle) =>
        new(NarrativeStepKind.NotStarted, startNodeTitle, isSkipMode: false);

    internal static NarrativeStep ForLine(string? nodeTitle, NarrativeLinePayload line, bool isSkipMode) =>
        new(NarrativeStepKind.Line, nodeTitle, isSkipMode, line: line);

    internal static NarrativeStep ForOptions(
        string? nodeTitle,
        IReadOnlyList<NarrativeOption> availableOptions,
        IReadOnlyList<NarrativeOption> allOptions,
        bool isSkipMode) =>
        new(
            NarrativeStepKind.Options,
            nodeTitle,
            isSkipMode,
            options: new ReadOnlyCollection<NarrativeOption>(availableOptions.ToArray()),
            allOptions: new ReadOnlyCollection<NarrativeOption>(allOptions.ToArray()));

    internal static NarrativeStep ForCommand(string? nodeTitle, NarrativeCommandPayload command, bool isSkipMode) =>
        new(NarrativeStepKind.Command, nodeTitle, isSkipMode, command: command);

    internal static NarrativeStep Completed(string? nodeTitle) =>
        new(NarrativeStepKind.Completed, nodeTitle, isSkipMode: false);

    internal static NarrativeStep Aborted(string? nodeTitle, string? reason) =>
        new(NarrativeStepKind.Aborted, nodeTitle, isSkipMode: false, abortReason: reason);

    internal static NarrativeStep Faulted(string? nodeTitle, NarrativeDiagnostic diagnostic) =>
        new(NarrativeStepKind.Faulted, nodeTitle, isSkipMode: false, faultDiagnostic: diagnostic);
}
