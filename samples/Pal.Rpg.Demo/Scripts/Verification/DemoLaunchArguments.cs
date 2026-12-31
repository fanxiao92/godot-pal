namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Parses user CLI arguments passed after <c>--</c> to <c>Pal.Rpg.Demo</c>.
/// </summary>
public static class DemoLaunchArguments
{
    public const string VerifyInteractionFlag = "--verify-interaction";

    public static bool ShouldRunInteractionVerification(string[] userArgs)
    {
        ArgumentNullException.ThrowIfNull(userArgs);

        foreach (string arg in userArgs)
        {
            if (string.Equals(arg, VerifyInteractionFlag, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
