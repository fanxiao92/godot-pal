using Godot;
using Pal.Gameplay.Interaction;
using Pal.Rpg.Demo.Interaction;

namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Shared scene-construction helper for headless interaction verification scenarios.
/// </summary>
internal static class InteractionVerificationSceneHelper
{
    public static SceneInteractableNode CreateInteractableNode(
        string nodeName,
        string interactableId,
        string defaultOptionId,
        int candidatePriority,
        SceneInteractionOptionConfig[] options,
        InteractionOptionProvider? dynamicOptionProvider = null)
    {
        var optionArray = new Godot.Collections.Array<SceneInteractionOptionConfig>();
        foreach (SceneInteractionOptionConfig option in options)
        {
            optionArray.Add(option);
        }

        return new SceneInteractableNode
        {
            Name = nodeName,
            InteractableId = interactableId,
            DefaultOptionId = defaultOptionId,
            CandidatePriority = candidatePriority,
            Options = optionArray,
            DynamicOptionProvider = dynamicOptionProvider,
        };
    }

    public static SceneInteractableNode CreateInteractableWithTrigger(
        string nodeName,
        string interactableId,
        string defaultOptionId,
        int candidatePriority,
        Vector2 position,
        float triggerRadius,
        SceneInteractionOptionConfig[] options,
        InteractionOptionProvider? dynamicOptionProvider = null,
        uint? customCollisionLayer = null)
    {
        SceneInteractableNode node = CreateInteractableNode(
            nodeName,
            interactableId,
            defaultOptionId,
            candidatePriority,
            options,
            dynamicOptionProvider);
        node.Position = position;

        var triggerArea = new Area2D
        {
            Name = "TriggerArea",
        };
        if (customCollisionLayer.HasValue)
        {
            triggerArea.CollisionLayer = customCollisionLayer.Value;
            triggerArea.CollisionMask = 0;
            triggerArea.Monitorable = true;
            triggerArea.Monitoring = false;
        }
        else
        {
            SceneInteractionPhysicsLayers.ConfigureInteractableTriggerArea(triggerArea);
        }

        var triggerShape = new CollisionShape2D
        {
            Name = "TriggerShape",
            Shape = new CircleShape2D { Radius = triggerRadius },
        };
        triggerArea.AddChild(triggerShape);
        node.AddChild(triggerArea);

        return node;
    }

    public static Area2D CreateNonInteractablePropArea(
        string nodeName,
        Vector2 position,
        float radius,
        uint collisionLayer = 1u)
    {
        var area = new Area2D
        {
            Name = nodeName,
            Position = position,
            CollisionLayer = collisionLayer,
            CollisionMask = 0,
            Monitorable = true,
            Monitoring = false,
        };

        var shape = new CollisionShape2D
        {
            Name = "PropShape",
            Shape = new CircleShape2D { Radius = radius },
        };
        area.AddChild(shape);
        return area;
    }

    public static SceneInteractionOptionConfig CreateOptionConfig(
        string optionId,
        InteractionTriggerSources allowedSources,
        int priority,
        InteractionCompletionMode completionMode) =>
        new()
        {
            OptionId = optionId,
            AllowedSources = allowedSources,
            Priority = priority,
            CompletionMode = completionMode,
        };

    public static string? AssertPureDotNetParity(
        SceneInteractableNode[] nodes,
        InteractorId interactorId,
        InteractionSource source,
        IReadOnlyList<InteractionCandidate> submittedCandidates,
        InteractionSelectionSnapshot hostSnapshot)
    {
        var pureSystem = new InteractionSystem();
        for (int i = 0; i < nodes.Length; i++)
        {
            InteractionResult reg = pureSystem.RegisterInteractable(nodes[i].ToSpec(), nodes[i].DynamicOptionProvider);
            if (!reg.IsSuccess)
            {
                return $"Standalone pure InteractionSystem failed to register '{nodes[i].InteractableId}': {reg.FailureReason}.";
            }
        }

        InteractionResult<InteractionSelectionSnapshot> pureResult = pureSystem.UpdateSelection(interactorId, source, submittedCandidates);
        if (!pureResult.IsSuccess || pureResult.Value is null)
        {
            return $"Standalone pure InteractionSystem UpdateSelection failed: {pureResult.FailureReason}.";
        }

        if (!hostSnapshot.Equals(pureResult.Value))
        {
            return $"Pure-.NET parity mismatch: hostFocus={hostSnapshot.FocusedInteractableId}, pureFocus={pureResult.Value.FocusedInteractableId}.";
        }

        return null;
    }
}
