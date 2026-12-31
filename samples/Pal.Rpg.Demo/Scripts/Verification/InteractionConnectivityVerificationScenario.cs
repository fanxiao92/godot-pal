using Godot;
using Pal.Gameplay.Interaction;

namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Baseline headless connectivity scenario verifying that a real Godot <see cref="SceneTree"/>
/// advances process/physics frames cleanly and drives the pure-.NET <see cref="InteractionSystem"/>
/// through registration, selection, request approval, session completion, and teardown cleanup.
/// </summary>
public sealed class InteractionConnectivityVerificationScenario : IDemoVerificationScenario
{
    public string Name => "interaction-connectivity";

    public async Task<DemoVerificationOutcome> ExecuteAsync(DemoVerificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var stageRoot = new Node2D { Name = "ConnectivityStage" };
        context.ScenarioRoot.AddChild(stageRoot);

        await context.WaitProcessFramesAsync(1);
        await context.WaitPhysicsFramesAsync(2);

        if (!stageRoot.IsInsideTree())
        {
            return DemoVerificationOutcome.Fail(Name, "Stage root node failed to stay inside SceneTree.");
        }

        var interactableId = new InteractableId("demo.connectivity.signpost");
        var inspectOptionId = new InteractionOptionId("inspect");
        var playerId = new InteractorId("demo.connectivity.player");

        var spec = new InteractableSpec(
            interactableId,
            [new InteractionOptionSpec(inspectOptionId, InteractionTriggerSources.Manual, Priority: 10, CompletionMode: InteractionCompletionMode.External)],
            defaultOptionId: inspectOptionId);

        InteractionValidationReport validation = InteractableSpecValidator.Validate(spec);
        if (!validation.IsValid)
        {
            return DemoVerificationOutcome.Fail(Name, $"Expected valid baseline spec, got {validation.ErrorCount} errors.");
        }

        var system = new InteractionSystem();
        var observedTransitions = new List<string>();

        using IDisposable selectionSub = system.SubscribeSelectionChanged(evt =>
            observedTransitions.Add($"selection:{evt.Current.FocusedInteractableId?.Value ?? "none"}"));
        using IDisposable requestSub = system.SubscribeRequestChanged(evt =>
            observedTransitions.Add($"request:{evt.CurrentStatus}"));
        using IDisposable sessionSub = system.SubscribeSessionChanged(evt =>
            observedTransitions.Add($"session:{evt.CurrentStatus}"));

        InteractionResult registerResult = system.RegisterInteractable(spec);
        if (!registerResult.IsSuccess || system.RegisteredInteractableCount != 1)
        {
            return DemoVerificationOutcome.Fail(Name, $"RegisterInteractable failed: {registerResult.FailureReason}");
        }

        InteractionResult<InteractionSelectionSnapshot> selectionResult = system.UpdateSelection(
            playerId,
            InteractionSource.Manual,
            [new InteractionCandidate(interactableId, Priority: 10)]);
        if (!selectionResult.IsSuccess
            || selectionResult.Value?.FocusedInteractableId != interactableId
            || selectionResult.Value.DefaultOption?.OptionId != inspectOptionId)
        {
            return DemoVerificationOutcome.Fail(Name, "UpdateSelection did not focus registered interactable with expected default option.");
        }

        InteractionRequestResult requestResult = system.RequestFocusedInteraction(playerId, InteractionSource.Manual);
        if (!requestResult.IsSuccess || !requestResult.RequestId.IsValid)
        {
            return DemoVerificationOutcome.Fail(Name, $"RequestFocusedInteraction failed: {requestResult.FailureReason}");
        }

        InteractionResult<InteractionSession> approveResult = system.ApproveRequest(requestResult.RequestId);
        if (!approveResult.IsSuccess || approveResult.Value is null || !approveResult.Value.SessionId.IsValid)
        {
            return DemoVerificationOutcome.Fail(Name, $"ApproveRequest failed: {approveResult.FailureReason}");
        }

        InteractionSessionId completedSessionId = approveResult.Value.SessionId;
        InteractionResult<InteractionSession> completeResult = system.CompleteSession(completedSessionId);
        if (!completeResult.IsSuccess || system.ActiveSessionCount != 0)
        {
            return DemoVerificationOutcome.Fail(Name, $"CompleteSession failed: {completeResult.FailureReason}");
        }

        stageRoot.QueueFree();
        await context.WaitProcessFramesAsync(1);
        system.Clear();

        if (system.RegisteredInteractableCount != 0 || system.PendingRequestCount != 0 || system.ActiveSessionCount != 0)
        {
            return DemoVerificationOutcome.Fail(Name, "InteractionSystem.Clear() left residual registrations, requests, or sessions.");
        }

        InteractionResult<InteractionSession> staleCompletion = system.CompleteSession(completedSessionId);
        if (staleCompletion.IsSuccess)
        {
            return DemoVerificationOutcome.Fail(Name, "Stale session completion unexpectedly succeeded after Clear().");
        }

        string[] expectedSequence =
        [
            "selection:demo.connectivity.signpost",
            "request:Pending",
            "request:Approved",
            "session:Active",
            "session:Completed",
            "selection:none",
        ];

        if (!observedTransitions.SequenceEqual(expectedSequence))
        {
            return DemoVerificationOutcome.Fail(
                Name,
                $"Unexpected transition sequence: [{string.Join(", ", observedTransitions)}]");
        }

        return DemoVerificationOutcome.Pass(
            Name,
            "SceneTree process/physics frames and InteractionSystem full lifecycle verified.");
    }
}
