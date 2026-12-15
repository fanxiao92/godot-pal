using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;

namespace Pal.Tests.Fixtures;

internal sealed record CapturedLogEvent(
    string Category,
    LogLevel Level,
    EventId EventId,
    string Message,
    Exception? Exception,
    IReadOnlyDictionary<string, object?> Properties);

/// <summary>
/// Minimal in-memory <see cref="ILoggerFactory"/> for asserting structured log events in unit tests (ADR-0018).
/// </summary>
internal sealed class FakeLoggerFactory : ILoggerFactory
{
    private readonly object _gate = new();
    private readonly List<CapturedLogEvent> _events = [];

    public LogLevel MinimumLevel { get; set; } = LogLevel.Trace;

    public bool IsDisposed { get; private set; }

    public IReadOnlyList<CapturedLogEvent> Events
    {
        get
        {
            lock (_gate)
            {
                return _events.ToArray();
            }
        }
    }

    public ILogger CreateLogger(string categoryName) => new FakeLogger(this, categoryName);

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Clear()
    {
        lock (_gate)
        {
            _events.Clear();
        }
    }

    public void Dispose()
    {
        IsDisposed = true;
    }

    private void Record(CapturedLogEvent entry)
    {
        lock (_gate)
        {
            _events.Add(entry);
        }
    }

    private sealed class FakeLogger(FakeLoggerFactory owner, string category) : ILogger
    {
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel != LogLevel.None && logLevel >= owner.MinimumLevel;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
            {
                foreach (var kv in pairs)
                {
                    properties[kv.Key] = kv.Value;
                }
            }

            var message = formatter(state, exception);
            owner.Record(new CapturedLogEvent(category, logLevel, eventId, message, exception, properties));
        }
    }

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }
}
