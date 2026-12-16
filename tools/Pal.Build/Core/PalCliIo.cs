using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pal.Core.Logging;

namespace Pal.Build.Core;

/// <summary>
/// Explicit protocol I/O (stdin/stdout/stderr TextReader/TextWriter) and structured logging
/// dependency bundle injected from Program.cs across Pal.Build (ADR-0018).
/// </summary>
public sealed class PalCliIo
{
    public static PalCliIo Null { get; } = new(
        TextReader.Null,
        TextWriter.Null,
        TextWriter.Null,
        NullLoggerFactory.Instance,
        new LogPathRedactor());

    public PalCliIo(
        TextReader stdIn,
        TextWriter stdOut,
        TextWriter stdErr,
        ILoggerFactory loggerFactory,
        LogPathRedactor pathRedactor)
    {
        StdIn = stdIn;
        StdOut = stdOut;
        StdErr = stdErr;
        LoggerFactory = loggerFactory;
        PathRedactor = pathRedactor;
    }

    public TextReader StdIn { get; }

    public TextWriter StdOut { get; }

    public TextWriter StdErr { get; }

    public ILoggerFactory LoggerFactory { get; }

    public LogPathRedactor PathRedactor { get; }

    public ILogger<T> CreateLogger<T>() => LoggerFactory.CreateLogger<T>();
}
