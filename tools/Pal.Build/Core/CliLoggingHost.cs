using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Pal.Core.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Serilog.Formatting;
using Serilog.Formatting.Display;
using Serilog.Settings.Configuration;

namespace Pal.Build.Core;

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
                BuildDefaultLogger(effectiveStderr, effectiveRedactor, useStderrWriterSink),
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

            var loggerConfig = CreateBaseConfiguration(effectiveStderr, effectiveRedactor, useStderrWriterSink)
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
            var detail = effectiveRedactor.RedactText(ex.Message);
            effectiveStderr.WriteLine(
                $"Warning: failed to load logger configuration '{redactedPath}' ({ex.GetType().Name}: {detail}); falling back to built-in stderr defaults.");

            return new CliLoggingHost(
                BuildDefaultLogger(effectiveStderr, effectiveRedactor, useStderrWriterSink),
                effectiveRedactor,
                configLoadFailed: true);
        }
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

    private static Logger BuildDefaultLogger(TextWriter stderr, LogPathRedactor pathRedactor, bool useStderrWriterSink) =>
        CreateBaseConfiguration(stderr, pathRedactor, useStderrWriterSink).CreateLogger();

    private static LoggerConfiguration CreateBaseConfiguration(
        TextWriter stderr,
        LogPathRedactor pathRedactor,
        bool useStderrWriterSink)
    {
        var formatter = new RedactingTextFormatter(DefaultOutputTemplate, pathRedactor);
        var configuration = new LoggerConfiguration()
            .MinimumLevel.Information();

        if (useStderrWriterSink)
        {
            return configuration.WriteTo.Sink(new TextWriterLogEventSink(stderr, formatter));
        }

        return configuration.WriteTo.Console(
            formatter: formatter,
            standardErrorFromLevel: LogEventLevel.Verbose);
    }

    private sealed class RedactingTextFormatter : ITextFormatter
    {
        private readonly MessageTemplateTextFormatter _inner;
        private readonly LogPathRedactor _pathRedactor;

        public RedactingTextFormatter(string outputTemplate, LogPathRedactor pathRedactor)
        {
            _inner = new MessageTemplateTextFormatter(outputTemplate, CultureInfo.InvariantCulture);
            _pathRedactor = pathRedactor;
        }

        public void Format(LogEvent logEvent, TextWriter output)
        {
            using var buffer = new StringWriter(CultureInfo.InvariantCulture);
            _inner.Format(logEvent, buffer);
            output.Write(_pathRedactor.RedactText(buffer.ToString()));
        }
    }

    private sealed class TextWriterLogEventSink : ILogEventSink
    {
        private readonly TextWriter _writer;
        private readonly ITextFormatter _formatter;
        private readonly object _sync = new();

        public TextWriterLogEventSink(TextWriter writer, ITextFormatter formatter)
        {
            _writer = writer;
            _formatter = formatter;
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
