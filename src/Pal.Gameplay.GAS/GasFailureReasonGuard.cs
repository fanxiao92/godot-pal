namespace Pal.Gameplay.GAS;

internal static class GasFailureReasonGuard
{
    public static void ThrowIfInvalidFailure(GasFailureReason reason, string paramName = "reason")
    {
        if (reason == GasFailureReason.None || !Enum.IsDefined(reason))
        {
            throw new ArgumentException("Failure reason must be a defined non-None GasFailureReason.", paramName);
        }
    }
}
