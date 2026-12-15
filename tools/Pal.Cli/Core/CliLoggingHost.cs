using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Pal.Core.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Serilog.Formatting.Display;
using Serilog.Settings.Configuration;
using Serilog.Sinks.SystemConsole.Themes;

namespace Pal.Cli.Core;

/// <summary>
/// Fail-safe Serilog CLI host composition root (ADR-0018).
/// Routes all structured logs strictly to stderr, uses plain text without ANSI by default,
/// writes no disk file by default, and optionally loads appsettings.logger.json.
/// </summary>
public sealed class CliLoggingHost : IDisposable
{
    public const string DefaultConfigFileName = "appsettings.logger.json";
    public const string DefaultOutputTemplate = "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    private readonly Logger _serilogLogger;
    private bool _disposed;

    private CliLoggingHost(Logger serilogLogger, LogPathRedactor pathRedactor, bool configLoadFailed)
    {
        _serilogLogger = serilogLogger;
        LoggerFactory = new SerilogLoggerFactory(serilogLogger, dispose: false);
        PathRedactor = pathRedactor;
        ConfigLoadFailed = configLoadFailed;
    }

    public ILoggerFactory LoggerFactory { get; }

    public LogPathRedactor PathRedactor { get; }

    public bool ConfigLoadFailed { get; }

    public static CliLoggingHost Create(
        TextWriter? stderr = null,
        string? configPath = null,
        LogPathRedactor? pathRedactor = null,
        bool useStderrWriterSink = false)
    {
        var effectiveStderr = stderr ?? TextWriter.Null;
        var effectiveRedactor = pathRedactor ?? LogPathRedactor.CreateFromEnvironment();
        var resolvedConfigPath = string.IsNullOrWhiteSpace(configPath)
            ? Path.Combine(AppContext.BaseDirectory, DefaultConfigFileName)
            : configPath;

        if (!File.Exists(resolvedConfigPath))
        {
            return new CliLoggingHost(
                BuildDefaultLogger(effectiveStderr, useStderrWriterSink),
                effectiveRedactor,
                configLoadFailed: false);
        }

        try
        {
            var configuration = new ConfigurationBuilder()
                .AddJsonFile(resolvedConfigPath, optional: false, reloadOnChange: false)
                .Build();

            var readerOptions = new ConfigurationReaderOptions(
                typeof(ConsoleLoggerConfigurationExtensions).Assembly,
                typeof(FileLoggerConfigurationExtensions).Assembly);

            var loggerConfig = CreateBaseConfiguration(effectiveStderr, useStderrWriterSink)
                .ReadFrom.Configuration(configuration, readerOptions);

            return new CliLoggingHost(
                loggerConfig.CreateLogger(),
                effectiveRedactor,
                configLoadFailed: false);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            var redactedPath = effectiveRedactor.Redact(resolvedConfigPath);
            var detail = SanitizeMessage(ex.Message, resolvedConfigPath, redactedPath);
            effectiveStderr.WriteLine(
                $"Warning: failed to load logger configuration '{redactedPath}' ({ex.GetType().Name}: {detail}); falling back to built-in stderr defaults.");

            return new CliLoggingHost(
                BuildDefaultLogger(effectiveStderr, useStderrWriterSink),
                effectiveRedactor,
                configLoadFailed: true);
        }
    }

    private static string SanitizeMessage(string message, string rawPath, string redactedPath)
    {
        if (string.IsNullOrEmpty(message))
        {
            return message;
        }

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var fullPath = Path.GetFullPath(rawPath);
        var result = message
            .Replace(fullPath, redactedPath, comparison)
            .Replace(rawPath, redactedPath, comparison)
            .Replace(fullPath.Replace('\\', '/'), redactedPath, comparison)
            .Replace(rawPath.Replace('\\', '/'), redactedPath, comparison);
        return result;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        LoggerFactory.Dispose();
        _serilogLogger.Dispose();
    }

    private static Logger BuildDefaultLogger(TextWriter stderr, bool useStderrWriterSink) =>
        CreateBaseConfiguration(stderr, useStderrWriterSink).CreateLogger();

    private static LoggerConfiguration CreateBaseConfiguration(TextWriter stderr, bool useStderrWriterSink)
    {
        var configuration = new LoggerConfiguration()
            .MinimumLevel.Information();

        if (useStderrWriterSink)
        {
            return configuration.WriteTo.Sink(new TextWriterLogEventSink(stderr, DefaultOutputTemplate));
        }

        return configuration.WriteTo.Console(
            standardErrorFromLevel: LogEventLevel.Verbose,
            outputTemplate: DefaultOutputTemplate,
            formatProvider: CultureInfo.InvariantCulture,
            theme: ConsoleTheme.None);
    }

    private sealed class TextWriterLogEventSink : ILogEventSink
    {
        private readonly TextWriter _writer;
        private readonly MessageTemplateTextFormatter _formatter;
        private readonly object _sync = new();

        public TextWriterLogEventSink(TextWriter writer, string outputTemplate)
        {
            _writer = writer;
            _formatter = new MessageTemplateTextFormatter(outputTemplate, CultureInfo.InvariantCulture);
        }

        public void Emit(LogEvent logEvent)
        {
            lock (_sync)
            {
                _formatter.Format(logEvent, _writer);
                _writer.Flush();
            }
        }
    }
}
