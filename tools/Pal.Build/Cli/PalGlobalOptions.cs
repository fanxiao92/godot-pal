using System.CommandLine;
using System.Diagnostics;
using Pal.Build.Core;

namespace Pal.Build.Cli;

public sealed class PalGlobalOptions
{
    public Option<string?> RepoRoot { get; } = new("--repo-root")
    {
        Description = "Override repository root directory.",
        Recursive = true,
    };

    public Option<string?> Out { get; } = new("--out")
    {
        Description = "Artifact output directory for run-summary.json and logs.",
        Recursive = true,
    };

    public Option<bool> Json { get; } = new("--json")
    {
        Description = "Print PAL_SUMMARY_JSON=<path> to stdout.",
        Recursive = true,
    };

    public void RegisterOn(RootCommand rootCommand)
    {
        rootCommand.Options.Add(RepoRoot);
        rootCommand.Options.Add(Out);
        rootCommand.Options.Add(Json);
    }

    public static Command FindOrCreateSubcommand(RootCommand rootCommand, string name, string description)
    {
        foreach (var existing in rootCommand.Subcommands)
        {
            if (string.Equals(existing.Name, name, StringComparison.Ordinal))
            {
                return existing;
            }
        }

        var created = new Command(name, description);
        rootCommand.Subcommands.Add(created);
        return created;
    }
}

public sealed class PalCommandContext
{
    public required string CommandLabel { get; init; }

    public required string RepoRoot { get; init; }

    public required string ArtifactsDir { get; init; }

    public required bool EmitJsonSummaryPath { get; init; }

    public RunSummaryCounts Counts { get; } = new();

    public List<object> Steps { get; } = new();

    public List<string> TrxFiles { get; } = new();

    public List<string> CoverageFiles { get; } = new();

    public List<object> Coverage { get; } = new();

    public object? E2E { get; set; }

    public List<string> L1Anomalies { get; } = new();

    public bool ResourceLintPassed { get; set; }

    public string? FailureStatusOverride { get; set; }

    public bool SuppressSummaryJsonLine { get; set; }

    public PalCliIo Io { get; init; } = PalCliIo.Null;
}

public sealed class PalCliExitException : Exception
{
    public PalCliExitException(string message, int exitCode)
        : base(message)
    {
        ExitCode = exitCode;
    }

    public int ExitCode { get; }
}

public interface IPalCommandModule
{
    void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor);
}

public sealed class PalCommandExecutor
{
    private readonly PalGlobalOptions _globalOptions;
    private readonly PalCliIo _io;

    public PalCommandExecutor(PalGlobalOptions globalOptions, PalCliIo? io = null)
    {
        _globalOptions = globalOptions;
        _io = io ?? PalCliIo.Null;
    }

    public PalCliIo Io => _io;

    public async Task<int> ExecuteAsync(
        ParseResult parseResult,
        string commandLabel,
        Func<PalCommandContext, CancellationToken, Task> action,
        CancellationToken cancellationToken = default,
        Func<PalCommandContext, RunSummary, CancellationToken, Task>? onSummaryWritten = null,
        string? defaultOutRelativePath = null,
        string? freshOutputRoot = null)
    {
        var sw = Stopwatch.StartNew();
        var explicitRepoRoot = parseResult.GetValue(_globalOptions.RepoRoot);
        var explicitOut = parseResult.GetValue(_globalOptions.Out);
        var emitJson = parseResult.GetValue(_globalOptions.Json);

        var repoRoot = RepoRootResolver.Resolve(explicitRepoRoot);
        LocalEnvLoader.Load(repoRoot);

        var effectiveOut = string.IsNullOrWhiteSpace(explicitOut) ? defaultOutRelativePath : explicitOut;
        // Reject reuse before even the error summary can overwrite an earlier evidence bundle.
        bool unsafeOutput = false;
        if (freshOutputRoot != null)
        {
            string target = Path.GetFullPath(effectiveOut ?? freshOutputRoot, repoRoot);
            string rel = Path.GetRelativePath(Path.Combine(repoRoot, freshOutputRoot), target);
            unsafeOutput = Path.IsPathRooted(rel) || rel.Split(Path.DirectorySeparatorChar)[0] is "." or ".." ||
                File.Exists(target) || Directory.Exists(target);
            if (unsafeOutput) effectiveOut = null;
        }
        var artifactsDir = RunSummaryWriter.ResolveArtifactsDirectory(repoRoot, effectiveOut, commandLabel);
        var context = new PalCommandContext
        {
            CommandLabel = commandLabel,
            RepoRoot = repoRoot,
            ArtifactsDir = artifactsDir,
            EmitJsonSummaryPath = emitJson,
            Io = _io,
        };

        var status = "passed";
        string? errorMsg = null;
        var exitCode = 0;

        try
        {
            if (unsafeOutput) throw new InvalidOperationException($"Choose a new output directory under {freshOutputRoot}/.");
            await action(context, cancellationToken).ConfigureAwait(false);
        }
        catch (PalCliExitException ex)
        {
            status = "error";
            errorMsg = ex.Message;
            exitCode = ex.ExitCode;
            _io.StdErr.WriteLine(errorMsg);
        }
        catch (Exception ex)
        {
            status = string.IsNullOrWhiteSpace(context.FailureStatusOverride) ? "error" : context.FailureStatusOverride;
            errorMsg = ex.Message;
            exitCode = 1;
            _io.StdErr.WriteLine($"pal ({commandLabel}) failed: {errorMsg}");
        }
        finally
        {
            sw.Stop();
        }

        var summary = new RunSummary
        {
            Command = commandLabel,
            Status = status,
            ErrorMsg = errorMsg,
            DurationSec = sw.Elapsed.TotalSeconds,
            Counts = context.Counts,
            Steps = context.Steps,
            TrxFiles = context.TrxFiles,
            CoverageFiles = context.CoverageFiles,
            Coverage = context.Coverage,
            ArtifactsDir = RepoRootResolver.ConvertToRepoRelativePath(repoRoot, artifactsDir),
            E2E = context.E2E,
        };

        var summaryPath = RunSummaryWriter.Write(artifactsDir, summary);
        if (onSummaryWritten is not null)
        {
            await onSummaryWritten(context, summary, cancellationToken).ConfigureAwait(false);
        }

        if (emitJson && !context.SuppressSummaryJsonLine)
        {
            _io.StdOut.WriteLine($"PAL_SUMMARY_JSON={summaryPath}");
        }

        return string.Equals(status, "passed", StringComparison.Ordinal) ? 0 : exitCode;
    }
}
