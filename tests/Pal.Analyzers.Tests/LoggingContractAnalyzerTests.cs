using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Pal.Analyzers.Tests;

public sealed class LoggingContractAnalyzerTests
{
    private static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string assemblyName, params string[] sources) =>
        AnalyzerTestHarness.AnalyzeAsync<LoggingContractAnalyzer>(assemblyName, sources);

    [Fact]
    public async Task Pal0015_Forbids_RawBinaryPayloads_And_Destructuring_In_Logger_Calls_And_LoggerMessage()
    {
        const string loggingStub = """
            using System;
            namespace Microsoft.Extensions.Logging
            {
                public enum LogLevel { Trace, Debug, Information, Warning, Error, Critical, None }
                public interface ILogger { }
                public interface ILogger<out TCategoryName> : ILogger { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class LoggerMessageAttribute : Attribute
                {
                    public LoggerMessageAttribute() { }
                    public LoggerMessageAttribute(LogLevel level, string message) { Level = level; Message = message; }
                    public LogLevel Level { get; set; }
                    public string? Message { get; set; }
                    public string? EventName { get; set; }
                }
                public static class LoggerExtensions
                {
                    public static void LogTrace(this ILogger logger, string? message, params object?[] args) { }
                    public static void LogDebug(this ILogger logger, string? message, params object?[] args) { }
                    public static void LogInformation(this ILogger logger, string? message, params object?[] args) { }
                    public static void LogWarning(this ILogger logger, string? message, params object?[] args) { }
                    public static void LogError(this ILogger logger, Exception? ex, string? message, params object?[] args) { }
                    public static void LogCritical(this ILogger logger, string? message, params object?[] args) { }
                    public static void Log(this ILogger logger, LogLevel level, string? message, params object?[] args) { }
                }
            }
            """;

        // 1. Raw binary payloads in ILogger extension calls
        var badLoggerCalls = await AnalyzeAsync("Pal.Core",
            loggingStub,
            """
            using System;
            using System.Collections.Generic;
            using Microsoft.Extensions.Logging;
            namespace Pal.Core.LoggingTests;
            public sealed class BadLoggerCalls
            {
                public void Run(
                    ILogger logger,
                    byte[] rawBytes,
                    ReadOnlyMemory<byte> rom,
                    Memory<byte> mem,
                    Dictionary<string, byte[]> dict,
                    IReadOnlyDictionary<int, byte[]> roDict)
                {
                    logger.LogInformation("Raw {Data}", rawBytes);
                    logger.LogDebug("Rom {Data}", rom);
                    logger.LogWarning("Mem {Data}", mem);
                    logger.LogError(null, "Dict {Data}", dict);
                    logger.Log(LogLevel.Information, "RoDict {Data}", roDict);
                }
            }
            """);
        var badCallDiags = badLoggerCalls.Where(d => d.Id == LoggingContractAnalyzer.LoggingPayloadAndDestructuringForbiddenId).ToArray();
        Assert.Equal(5, badCallDiags.Length);
        Assert.All(badCallDiags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

        // 2. Raw binary payloads in [LoggerMessage] method parameters (including Span/ReadOnlySpan)
        var badLoggerMessage = await AnalyzeAsync("Pal.Core",
            loggingStub,
            """
            using System;
            using System.Collections.Generic;
            using Microsoft.Extensions.Logging;
            namespace Pal.Core.LoggingTests;
            internal static partial class BadLog
            {
                [LoggerMessage(Level = LogLevel.Information, Message = "Bytes {Data}")]
                public static partial void LogBytes(ILogger logger, byte[] data);

                [LoggerMessage(Level = LogLevel.Information, Message = "Rom {Data}")]
                public static partial void LogRom(ILogger logger, ReadOnlyMemory<byte> data);

                [LoggerMessage(Level = LogLevel.Information, Message = "Mem {Data}")]
                public static partial void LogMem(ILogger logger, Memory<byte> data);

                [LoggerMessage(Level = LogLevel.Information, Message = "RoSpan {Data}")]
                public static partial void LogRoSpan(ILogger logger, ReadOnlySpan<byte> data);

                [LoggerMessage(Level = LogLevel.Information, Message = "Span {Data}")]
                public static partial void LogSpan(ILogger logger, Span<byte> data);

                [LoggerMessage(Level = LogLevel.Information, Message = "Dict {Data}")]
                public static partial void LogDict(ILogger logger, IDictionary<string, byte[]> data);
            }
            """);
        var badMsgDiags = badLoggerMessage.Where(d => d.Id == LoggingContractAnalyzer.LoggingPayloadAndDestructuringForbiddenId).ToArray();
        Assert.Equal(6, badMsgDiags.Length);
        Assert.All(badMsgDiags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

        // 3. {@...} destructuring in ILogger templates and [LoggerMessage] templates
        var badDestructuring = await AnalyzeAsync("Pal.Game",
            loggingStub,
            """
            using Microsoft.Extensions.Logging;
            namespace Pal.Game.LoggingTests;
            internal static partial class DestructureLog
            {
                [LoggerMessage(Level = LogLevel.Information, Message = "Named {@State}")]
                public static partial void LogNamed(ILogger logger, string state);

                [LoggerMessage(LogLevel.Warning, "Positional {@Payload}")]
                public static partial void LogPositional(ILogger logger, string payload);

                public static void Call(ILogger logger, object state)
                {
                    logger.LogInformation("Inline {@State}", state);
                    logger.LogDebug("Nested {{{@State}}}", state);
                }
            }
            """);
        var destructDiags = badDestructuring.Where(d => d.Id == LoggingContractAnalyzer.LoggingPayloadAndDestructuringForbiddenId).ToArray();
        Assert.Equal(4, destructDiags.Length);
        Assert.All(destructDiags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

        // 4. Valid scalar/summary logging and escaped {{@Literal}} do not trigger PAL0015
        var clean = await AnalyzeAsync("Pal.Core",
            loggingStub,
            """
            using System;
            using Microsoft.Extensions.Logging;
            namespace Pal.Core.LoggingTests;
            internal static partial class CleanLog
            {
                [LoggerMessage(Level = LogLevel.Information, Message = "Loaded {Count} bytes ({Sha256}) with escaped {{@Literal}}")]
                public static partial void LogLoaded(ILogger logger, int count, string sha256);

                public static void Run(ILogger logger, byte[] rawBytes, ReadOnlySpan<byte> span)
                {
                    logger.LogInformation("Loaded {Length} bytes with escaped {{@Literal}}", rawBytes.Length);
                    LogLoaded(logger, span.Length, "abc123");
                }
            }
            """);
        Assert.DoesNotContain(clean, d => d.Id == LoggingContractAnalyzer.LoggingPayloadAndDestructuringForbiddenId);
    }

    [Fact]
    public async Task Pal0016_Forbids_BeginScope_PalSummaryCategory_And_LoggerMessage_In_GodotNode()
    {
        const string stubs = """
            using System;
            namespace Godot
            {
                public class GodotObject { }
                public class Node : GodotObject { }
            }
            namespace Microsoft.Extensions.Logging
            {
                public enum LogLevel { Trace, Debug, Information, Warning, Error, Critical, None }
                public interface ILogger
                {
                    IDisposable BeginScope<TState>(TState state) where TState : notnull;
                }
                public interface ILoggerFactory
                {
                    ILogger CreateLogger(string categoryName);
                }
                public static class LoggerExtensions
                {
                    public static IDisposable BeginScope(this ILogger logger, string messageFormat, params object[] args) => null!;
                }
                public static class LoggerFactoryExtensions
                {
                    public static ILogger CreateLogger(this ILoggerFactory factory, Type type) => factory.CreateLogger(type.FullName!);
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class LoggerMessageAttribute : Attribute
                {
                    public LogLevel Level { get; set; }
                    public string Message { get; set; } = "";
                }
            }
            """;

        // 1. ILogger.BeginScope and LoggerExtensions.BeginScope are forbidden
        var badScope = await AnalyzeAsync("Pal.Core",
            stubs,
            """
            using Microsoft.Extensions.Logging;
            namespace Pal.Core.LoggingTests;
            public static class ScopeSample
            {
                public static void Run(ILogger logger)
                {
                    using var s1 = logger.BeginScope("ctx");
                    using var s2 = logger.BeginScope("ctx {Id}", 1);
                }
            }
            """);
        var scopeDiags = badScope.Where(d => d.Id == LoggingContractAnalyzer.LoggingContractViolationId).ToArray();
        Assert.Equal(2, scopeDiags.Length);
        Assert.All(scopeDiags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

        // 2. Pal.Summary and Pal.Summary.* logger categories are forbidden
        var badCategory = await AnalyzeAsync("Pal.Core",
            stubs,
            """
            using Microsoft.Extensions.Logging;
            namespace Pal.Core.LoggingTests;
            public static class CategorySample
            {
                public static void Run(ILoggerFactory factory)
                {
                    _ = factory.CreateLogger("Pal.Summary");
                    _ = factory.CreateLogger("Pal.Summary.Battle");
                    _ = factory.CreateLogger("Pal.Core.ValidCategory");
                }
            }
            """);
        var categoryDiags = badCategory.Where(d => d.Id == LoggingContractAnalyzer.LoggingContractViolationId).ToArray();
        Assert.Equal(2, categoryDiags.Length);
        Assert.All(categoryDiags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

        // 3. [LoggerMessage] directly inside or nested inside Godot.Node is forbidden
        var badNodeLog = await AnalyzeAsync("Pal.Game",
            stubs,
            """
            using Godot;
            using Microsoft.Extensions.Logging;
            namespace Pal.Game.Scripts;
            public partial class SampleNode : Node
            {
                [LoggerMessage(Level = LogLevel.Information, Message = "Direct {Id}")]
                private static partial void LogDirect(ILogger logger, int id);

                internal static partial class NestedLog
                {
                    [LoggerMessage(Level = LogLevel.Information, Message = "Nested {Id}")]
                    public static partial void LogNested(ILogger logger, int id);
                }
            }
            """);
        var nodeLogDiags = badNodeLog.Where(d => d.Id == LoggingContractAnalyzer.LoggingContractViolationId).ToArray();
        Assert.Equal(2, nodeLogDiags.Length);
        Assert.All(nodeLogDiags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

        // 4. Dedicated non-GodotObject *Log class and standard ILoggerFactory usage pass cleanly
        var clean = await AnalyzeAsync("Pal.Game",
            stubs,
            """
            using System;
            using Microsoft.Extensions.Logging;
            namespace Pal.Game.Scripts;
            internal static partial class CleanSampleLog
            {
                [LoggerMessage(Level = LogLevel.Information, Message = "Ready {Id}")]
                public static partial void LogReady(ILogger logger, int id);
            }
            public sealed class FakeLogger : ILogger
            {
                public IDisposable BeginScope<TState>(TState state) where TState : notnull => null!;
            }
            public static class CleanUsage
            {
                public static void Run(ILoggerFactory factory)
                {
                    var logger = factory.CreateLogger(typeof(CleanUsage));
                    CleanSampleLog.LogReady(logger, 42);
                }
            }
            """);
        Assert.DoesNotContain(clean, d => d.Id == LoggingContractAnalyzer.LoggingContractViolationId);
    }
}
