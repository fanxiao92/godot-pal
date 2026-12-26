namespace Pal.Gameplay.GAS;

internal static class GasValueGuards
{
    internal static bool IsValidIdentifier(string? value)
        => !string.IsNullOrWhiteSpace(value) && value.Length == value.Trim().Length;

    internal static double NormalizeZero(double value)
        => value == 0.0 ? 0.0 : value;
}
