using Godot;

namespace Pal.Game.Logging;

/// <summary>
/// Channel 1 machine protocol and contract output for Pal.Game (ADR-0018).
/// Permanently decoupled from ILogger / Serilog so log levels, templates, and
/// user://appsettings.logger.json never alter machine-parsed markers or stderr diagnostics.
/// </summary>
public static class ProtocolOutput
{
    public static void WriteLine(string message)
    {
#pragma warning disable RS0030 // ADR-0018: ProtocolOutput is the sole approved machine-protocol stdout gateway.
        GD.Print(message);
#pragma warning restore RS0030
    }

    public static void WriteError(string message)
    {
#pragma warning disable RS0030 // ADR-0018: ProtocolOutput is the sole approved machine-protocol stderr gateway.
        GD.PrintErr(message);
#pragma warning restore RS0030
    }
}
