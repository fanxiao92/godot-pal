namespace Pal.Gameplay.Interaction;

/// <summary>
/// Single structured diagnostic entry produced by offline/static interaction validators.
/// </summary>
public sealed record InteractionValidationDiagnostic
{
    public InteractionValidationDiagnostic(
        InteractionValidationSeverity severity,
        string code,
        string targetId,
        string message)
    {
        if (!Enum.IsDefined(severity))
        {
            throw new ArgumentException("Diagnostic severity must be a defined InteractionValidationSeverity.", nameof(severity));
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Diagnostic code cannot be null or whitespace.", nameof(code));
        }

        if (string.IsNullOrWhiteSpace(targetId))
        {
            throw new ArgumentException("Diagnostic target id cannot be null or whitespace.", nameof(targetId));
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            throw new ArgumentException("Diagnostic message cannot be null or whitespace.", nameof(message));
        }

        Severity = severity;
        Code = code;
        TargetId = targetId;
        Message = message;
    }

    public InteractionValidationSeverity Severity { get; }

    public string Code { get; }

    public string TargetId { get; }

    public string Message { get; }
}