using System;
using System.Globalization;
using System.IO;
using Godot;
using Pal.Core.Logging;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace Pal.Game.Logging;

/// <summary>
/// Thin in-repo Serilog sink for Godot (ADR-0018).
/// Routes Verbose/Debug/Information to plain-text GD.Print (never GD.PrintRich),
/// Warning to GD.PushWarning, and Error/Fatal to GD.PushError.
/// </summary>
public sealed class GodotLogEventSink : ILogEventSink
{
    public const string DefaultOutputTemplate = "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    private readonly Action<string> _print;
    private readonly Action<string> _pushWarning;
    private readonly Action<string> _pushError;
    private readonly MessageTemplateTextFormatter _formatter;
    private readonly object _sync = new();

    public GodotLogEventSink(
        Action<string>? print = null,
        Action<string>? pushWarning = null,
        Action<string>? pushError = null,
        LogPathRedactor? pathRedactor = null,
        string? outputTemplate = null)
    {
        _print = print ?? DefaultPrint;
        _pushWarning = pushWarning ?? DefaultPushWarning;
        _pushError = pushError ?? DefaultPushError;
        PathRedactor = pathRedactor ?? LogPathRedactor.CreateFromEnvironment();
        _formatter = new MessageTemplateTextFormatter(
            string.IsNullOrWhiteSpace(outputTemplate) ? DefaultOutputTemplate : outputTemplate,
            CultureInfo.InvariantCulture);
    }

    public LogPathRedactor PathRedactor { get; }

    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        string rendered;
        lock (_sync)
        {
            using var writer = new StringWriter(CultureInfo.InvariantCulture);
            _formatter.Format(logEvent, writer);
            rendered = PathRedactor.RedactText(writer.ToString().TrimEnd('\r', '\n'));
        }

        switch (logEvent.Level)
        {
            case LogEventLevel.Warning:
                _pushWarning(rendered);
                break;
            case LogEventLevel.Error:
            case LogEventLevel.Fatal:
                _pushError(rendered);
                break;
            default:
                _print(rendered);
                break;
        }
    }

    private static void DefaultPrint(string message)
    {
#pragma warning disable RS0030 // ADR-0018: GodotLogEventSink is the sole approved structured log stdout gateway.
        GD.Print(message);
#pragma warning restore RS0030
    }

    private static void DefaultPushWarning(string message)
    {
#pragma warning disable RS0030 // ADR-0018: GodotLogEventSink is the sole approved structured log warning gateway.
        GD.PushWarning(message);
#pragma warning restore RS0030
    }

    private static void DefaultPushError(string message)
    {
#pragma warning disable RS0030 // ADR-0018: GodotLogEventSink is the sole approved structured log error gateway.
        GD.PushError(message);
#pragma warning restore RS0030
    }
}
