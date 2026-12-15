using Microsoft.Extensions.Logging;

namespace Pal.Game.Logging;

internal static partial class GameStartupLog
{
    [LoggerMessage(
        EventName = "GameStartupFailed",
        Level = LogLevel.Error,
        Message = "GameStartup failed: {Reason}")]
    public static partial void StartupFailed(ILogger logger, string reason);

    [LoggerMessage(
        EventName = "GameStartupQuitRequested",
        Level = LogLevel.Information,
        Message = "GameStartup received quit request; flushing logs and exiting cleanly.")]
    public static partial void QuitRequested(ILogger logger);
}
