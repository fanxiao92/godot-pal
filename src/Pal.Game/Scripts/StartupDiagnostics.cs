namespace Pal.Game;

internal static class StartupDiagnostics
{
    internal static string Format(string mode, string? assetsRoot, string detail) =>
        $"Startup failed (mode={mode}, assets-root={assetsRoot ?? "unconfigured"}): {detail}";
}
