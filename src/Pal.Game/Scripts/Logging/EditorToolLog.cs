using Microsoft.Extensions.Logging;

namespace Pal.Game.Logging;

internal static partial class EditorToolLog
{
    [LoggerMessage(
        EventName = "EditorToolFailed",
        Level = LogLevel.Error,
        Message = "Editor tool '{ToolName}' failed: {Reason}")]
    public static partial void ToolFailed(ILogger logger, string toolName, string reason);
}
