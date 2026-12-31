namespace Pal.Gameplay.Interaction;

internal static class InteractionEnumGuards
{
    public static void ThrowIfInvalidFailure(InteractionFailureReason reason)
    {
        if (reason == InteractionFailureReason.None || !Enum.IsDefined(reason))
        {
            throw new ArgumentException(
                "Failure reason must be a defined non-None InteractionFailureReason.",
                nameof(reason));
        }
    }

    public static void ThrowIfInvalidSource(InteractionSource source)
    {
        if (!Enum.IsDefined(source))
        {
            throw new ArgumentException(
                $"Undefined InteractionSource value: {(int)source}.",
                nameof(source));
        }
    }
}