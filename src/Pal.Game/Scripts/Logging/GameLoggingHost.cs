using System;
using System.IO;
using Godot;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Pal.Core.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Extensions.Logging;
using Serilog.Settings.Configuration;

namespace Pal.Game.Logging;

/// <summary>
/// Fail-safe Serilog composition root for Pal.Game (ADR-0018).
/// Defaults to GodotLogEventSink only (Information minimum level), relying on Godot's native
/// user://logs/godot.log. Optionally loads user://appsettings.logger.json (single path, no env vars
/// or CLI flags) and resolves relative Serilog.Sinks.File paths against globalized user://.
/// </summary>
public sealed class GameLoggingHost : IDisposable
{
    public const string ConfigFileName = "appsettings.logger.json";
    public const string UserConfigVirtualPath = "user://appsettings.logger.json";

    private readonly Serilog.Core.Logger _serilogLogger;
    private bool _disposed;

    private GameLoggingHost(Serilog.Core.Logger serilogLogger, LogPathRedactor pathRedactor, bool configLoadFailed)
    {
        _serilogLogger = serilogLogger;
        LoggerFactory = new SerilogLoggerFactory(serilogLogger, dispose: false);
        PathRedactor = pathRedactor;
        ConfigLoadFailed = configLoadFailed;
    }

    public ILoggerFactory LoggerFactory { get; }

    public LogPathRedactor PathRedactor { get; }

    public bool ConfigLoadFailed { get; }

    public static GameLoggingHost CreateForGodot(LogPathRedactor? pathRedactor = null)
    {
        string userDataDirectory = ProjectSettings.GlobalizePath("user://");
        string configPath = ProjectSettings.GlobalizePath(UserConfigVirtualPath);
        return Create(userDataDirectory, configPath, pathRedactor);
    }

    public static GameLoggingHost Create(
        string userDataDirectory,
        string? configPath = null,
        LogPathRedactor? pathRedactor = null,
        GodotLogEventSink? sink = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userDataDirectory);

        var effectiveRedactor = pathRedactor ?? LogPathRedactor.CreateFromEnvironment();
        var effectiveSink = sink ?? new GodotLogEventSink(pathRedactor: effectiveRedactor);
        var resolvedConfigPath = string.IsNullOrWhiteSpace(configPath)
            ? Path.Combine(userDataDirectory, ConfigFileName)
            : configPath;

        if (!File.Exists(resolvedConfigPath))
        {
            return new GameLoggingHost(
                BuildDefaultLogger(effectiveSink),
                effectiveRedactor,
                configLoadFailed: false);
        }

        try
        {
            var configuration = new ConfigurationBuilder()
                .AddJsonFile(resolvedConfigPath, optional: false, reloadOnChange: false)
                .Build();

            ResolveRelativeFileSinkPaths(configuration.GetSection("Serilog:WriteTo"), userDataDirectory);

            var readerOptions = new ConfigurationReaderOptions(
                typeof(FileLoggerConfigurationExtensions).Assembly);

            var loggerConfig = CreateBaseConfiguration(effectiveSink)
                .ReadFrom.Configuration(configuration, readerOptions);

            return new GameLoggingHost(
                loggerConfig.CreateLogger(),
                effectiveRedactor,
                configLoadFailed: false);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            var host = new GameLoggingHost(
                BuildDefaultLogger(effectiveSink),
                effectiveRedactor,
                configLoadFailed: true);

            var redactedPath = effectiveRedactor.Redact(resolvedConfigPath);
            var detail = SanitizeMessage(ex.Message, resolvedConfigPath, redactedPath);
            var logger = host.LoggerFactory.CreateLogger<GameLoggingHost>();
            GameLoggingHostLog.ConfigLoadFailed(logger, redactedPath, ex.GetType().Name, detail);
            return host;
        }
    }

    public void FlushAndDispose() => Dispose();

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

    private static Serilog.Core.Logger BuildDefaultLogger(GodotLogEventSink sink) =>
        CreateBaseConfiguration(sink).CreateLogger();

    private static LoggerConfiguration CreateBaseConfiguration(GodotLogEventSink sink) =>
        new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Sink(sink);

    private static void ResolveRelativeFileSinkPaths(IConfigurationSection writeToSection, string userDataDirectory)
    {
        if (!writeToSection.Exists())
        {
            return;
        }

        foreach (var entry in writeToSection.GetChildren())
        {
            var name = entry["Name"];
            if (string.Equals(name, "File", StringComparison.OrdinalIgnoreCase))
            {
                var pathSection = entry.GetSection("Args:path");
                if (!string.IsNullOrWhiteSpace(pathSection.Value) && !Path.IsPathRooted(pathSection.Value))
                {
                    pathSection.Value = Path.GetFullPath(Path.Combine(userDataDirectory, pathSection.Value));
                }
            }

            var nestedConfigure = entry.GetSection("Args:configure");
            if (nestedConfigure.Exists())
            {
                ResolveRelativeFileSinkPaths(nestedConfigure, userDataDirectory);
            }

            var nestedLoggerWriteTo = entry.GetSection("Args:configureLogger:WriteTo");
            if (nestedLoggerWriteTo.Exists())
            {
                ResolveRelativeFileSinkPaths(nestedLoggerWriteTo, userDataDirectory);
            }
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
        return message
            .Replace(fullPath, redactedPath, comparison)
            .Replace(rawPath, redactedPath, comparison)
            .Replace(fullPath.Replace('\\', '/'), redactedPath, comparison)
            .Replace(rawPath.Replace('\\', '/'), redactedPath, comparison);
    }
}

internal static partial class GameLoggingHostLog
{
    [LoggerMessage(
        EventName = "LoggerConfigFallback",
        Level = LogLevel.Warning,
        Message = "Failed to load logger configuration '{ConfigPath}' ({ExceptionType}: {Detail}); falling back to built-in Godot defaults.")]
    public static partial void ConfigLoadFailed(
        Microsoft.Extensions.Logging.ILogger logger,
        string configPath,
        string exceptionType,
        string detail);
}
