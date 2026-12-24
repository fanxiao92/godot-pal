using System.CommandLine;
using System.Diagnostics;
using System.Text.Json;
using Pal.Build.Core;
using Pal.Build.Testing;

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

    internal string? ResourceLintConfiguration { get; set; }

    internal VerificationRun? Verification { get; set; }
    internal DirectTestScope? TestScope { get; set; }
    internal string SuccessStatus { get; set; } = "passed";

    public string? FailureStatusOverride { get; set; }

    public bool SuppressSummaryJsonLine { get; set; }

    public PalCliIo Io { get; init; } = PalCliIo.Null;

    internal void RecordPublicationFailure(RunSummary summary, string phase, Exception error)
    {
        var message = $"CI {phase} publication failed ({error.GetType().Name}).";
        Io.StdErr.WriteLine(message);
        summary.ErrorMsg = summary.ErrorMsg == null ? message : $"{summary.ErrorMsg} {message}";
        if (summary.ExitCode == 0) summary.Status = "error";
        summary.ExitCode = 1;
        RunSummaryWriter.Write(ArtifactsDir, summary);
    }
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
        var verification = VerificationRun.IsVerification(commandLabel);
        bool unsafeOutput = verification && VerificationRun.HasEvidence(repoRoot, effectiveOut);
        if (unsafeOutput) effectiveOut = null;
        if (freshOutputRoot != null)
        {
            string target = Path.GetFullPath(effectiveOut ?? freshOutputRoot, repoRoot);
            string rel = Path.GetRelativePath(Path.Combine(repoRoot, freshOutputRoot), target);
            unsafeOutput = Path.IsPathRooted(rel) || rel.Split(Path.DirectorySeparatorChar)[0] is "." or ".." ||
                File.Exists(target) || Directory.Exists(target);
            if (unsafeOutput) effectiveOut = null;
        }
        var label = verification ? $"{commandLabel}-{Guid.NewGuid():N}" : commandLabel;
        var artifactsDir = RunSummaryWriter.ResolveArtifactsDirectory(repoRoot, effectiveOut, label);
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
            if (unsafeOutput) throw new InvalidOperationException(verification
                ? "Choose a new output directory; existing verification evidence was preserved."
                : $"Choose a new output directory under {freshOutputRoot}/.");
            await action(context, cancellationToken).ConfigureAwait(false);
            status = context.SuccessStatus;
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
            // Keep detailed Git diagnostics local to check-hygiene; verification also runs in public jobs.
            errorMsg = context.Verification?.Executed.LastOrDefault() is { Id: "repo-hygiene", FailedPhase: not null } hygiene
                ? hygiene.DescribeFailure() : ex.Message;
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
            ErrorMsg = context.Verification?.Executed.LastOrDefault() is { Error: not null } failed
                ? failed.DescribeFailure() : errorMsg,
            DurationSec = sw.Elapsed.TotalSeconds,
            Counts = context.Counts,
            Steps = context.Steps,
            TrxFiles = context.TrxFiles,
            CoverageFiles = context.CoverageFiles,
            Coverage = context.Coverage,
            TestScope = context.TestScope == null ? null : JsonSerializer.SerializeToElement(context.TestScope, JsonSerializerOptions.Web),
            ArtifactsDir = verification || context.TestScope != null ? VerificationRun.OutputLabel(repoRoot, artifactsDir) : RepoRootResolver.ConvertToRepoRelativePath(repoRoot, artifactsDir),
            E2E = context.E2E,
            ExitCode = exitCode,
            Verification = context.Verification is null ? null : JsonSerializer.SerializeToElement(context.Verification, JsonSerializerOptions.Web),
        };

        var summaryPath = RunSummaryWriter.Write(artifactsDir, summary);
        if (onSummaryWritten is not null)
        {
            try
            {
                await onSummaryWritten(context, summary, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (verification)
            {
                context.RecordPublicationFailure(summary, "summary", ex);
            }
            exitCode = summary.ExitCode ?? exitCode;
        }

        if (emitJson && !context.SuppressSummaryJsonLine)
        {
            _io.StdOut.WriteLine($"PAL_SUMMARY_JSON={summaryPath}");
        }

        return exitCode;
    }
}
