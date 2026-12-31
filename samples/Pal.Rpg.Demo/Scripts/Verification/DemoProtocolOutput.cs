using Godot;

namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Sole approved machine-protocol output gateway for <c>Pal.Rpg.Demo</c> headless verification (ADR-0018).
/// </summary>
public static class DemoProtocolOutput
{
    public static void WriteLine(string message)
    {
#pragma warning disable RS0030 // ADR-0018: DemoProtocolOutput is the sole approved machine-protocol stdout gateway in Pal.Rpg.Demo.
        GD.Print(message);
#pragma warning restore RS0030
    }

    public static void WriteError(string message)
    {
#pragma warning disable RS0030 // ADR-0018: DemoProtocolOutput is the sole approved machine-protocol stderr gateway in Pal.Rpg.Demo.
        GD.PrintErr(message);
#pragma warning restore RS0030
    }
}
