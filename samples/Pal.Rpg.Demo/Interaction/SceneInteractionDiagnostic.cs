using Pal.Gameplay.Interaction;

namespace Pal.Rpg.Demo.Interaction;

/// <summary>
/// Immutable structured diagnostic entry produced when validating a Godot scene managed by
/// <see cref="SceneInteractionHost"/>.
/// </summary>
public sealed record SceneInteractionDiagnostic
{
    public SceneInteractionDiagnostic(
        string nodePath,
        string interactableId,
        InteractionValidationSeverity severity,
        string code,
        string message)
    {
        if (string.IsNullOrWhiteSpace(nodePath))
        {
            throw new ArgumentException("Diagnostic node path cannot be null or whitespace.", nameof(nodePath));
        }

        if (!Enum.IsDefined(severity))
        {
            throw new ArgumentException("Diagnostic severity must be a defined InteractionValidationSeverity.", nameof(severity));
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Diagnostic code cannot be null or whitespace.", nameof(code));
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            throw new ArgumentException("Diagnostic message cannot be null or whitespace.", nameof(message));
        }

        NodePath = nodePath;
        InteractableId = string.IsNullOrWhiteSpace(interactableId) ? "<empty>" : interactableId;
        Severity = severity;
        Code = code;
        Message = message;
    }

    public string NodePath { get; }

    public string InteractableId { get; }

    public InteractionValidationSeverity Severity { get; }

    public string Code { get; }

    public string Message { get; }

    public string FormatNodeWarning() => $"[{Code}] {Message}";

    public string FormatHostWarning() => $"[{Code}] ({NodePath}) {Message}";
}
