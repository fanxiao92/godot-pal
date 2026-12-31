namespace Pal.Gameplay.Interaction;

internal static class InteractionValueGuards
{
    public static bool IsValidIdentifier(string? value)
        => !string.IsNullOrWhiteSpace(value) && value.Length == value.Trim().Length;
}