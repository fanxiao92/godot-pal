using System.CommandLine;
using System.Text;
using Pal.Build.Arch;
using Pal.Build.Commands;
using Pal.Build.Core;
using Pal.Build.Testing;

namespace Pal.Build.Cli;

public static class PalCliApp
{
    public static Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default) =>
        RunAsync(args, PalCliIo.Null, ledgerExporter: null, cancellationToken);

    public static Task<int> RunAsync(string[] args, PalCliIo? io, CancellationToken cancellationToken = default) =>
        RunAsync(args, io, ledgerExporter: null, cancellationToken);

    public static Task<int> RunAsync(
        string[] args,
        PalCliIo? io,
        ICapabilityLedgerExporter? ledgerExporter,
        CancellationToken cancellationToken = default) =>
        RunAsync(args, io, ledgerExporter, environmentOverrides: null, cancellationToken);

    public static async Task<int> RunAsync(
        string[] args,
        PalCliIo? io,
        ICapabilityLedgerExporter? ledgerExporter,
        IEnumerable<KeyValuePair<string, string?>>? environmentOverrides,
        CancellationToken cancellationToken = default)
    {
        using var envScope = PalEnvironment.Push(environmentOverrides);
        using var lockScope = environmentOverrides is null ? null : PalLockManager.PushScopedLocks();
        var effectiveIo = io ?? PalCliIo.Null;
        using var ioScope = environmentOverrides is null ? null : PalEnvironment.PushIo(effectiveIo);
        var globalOptions = new PalGlobalOptions();
        var executor = new PalCommandExecutor(globalOptions, effectiveIo);
        var rootCommand = BuildRootCommand(globalOptions, executor, ledgerExporter);

        var parseResult = rootCommand.Parse(args);
        if (parseResult.Errors.Count > 0)
        {
            return HandleParseErrors(args, parseResult, globalOptions, effectiveIo, ErrorCommand(rootCommand, parseResult, args));
        }

        try
        {
            var config = new InvocationConfiguration
            {
                Output = effectiveIo.StdOut,
                Error = effectiveIo.StdErr,
            };
            return await parseResult.InvokeAsync(config, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return HandleUnhandledException(args, parseResult, globalOptions, effectiveIo, ex, ErrorCommand(rootCommand, parseResult, args));
        }
    }

    public static RootCommand BuildRootCommand(
        PalGlobalOptions globalOptions,
        PalCommandExecutor executor,
        ICapabilityLedgerExporter? ledgerExporter = null)
    {
        var rootCommand = new RootCommand("Cross-platform engineering CLI for godot-pal.");
        globalOptions.RegisterOn(rootCommand);

        IPalCommandModule[] modules =
        [
            new LintCommandModule(),
            new ArchAndAffectedCommandModule(ledgerExporter),
            new GodotCommandModule(),
            new TestOrchestrationCommandModule(),
            new CiCommandModule(),
            new ReportCommandModule(),
            new InspectCommandModule(),
            new SolveBattleCommandModule(),
            new OracleCommandModule(),
            new SyncSkillsCommandModule(),
            new AssetsCommandModule(),
            new PackageCommandModule(),
            new AndroidCommandModule(),
            new TableDataCommandModule(),
            new DemoCommandModule(),
        ];

        foreach (var module in modules)
        {
            module.Register(rootCommand, globalOptions, executor);
        }

        return rootCommand;
    }

    private static int HandleParseErrors(string[] rawArgs, ParseResult parseResult, PalGlobalOptions globalOptions, PalCliIo io, string command)
    {
        var protectedOutput = VerificationRun.ProtectsEvidence(command);
        var errorMsg = protectedOutput
            ? $"Invalid arguments for {command} ({parseResult.Errors.Count} errors); see '{command} --help'."
            : string.Join("; ", parseResult.Errors.Select(e => e.Message));
        var isSolveBattle = !protectedOutput && IsSolveBattleInvocation(rawArgs, parseResult);
        if (isSolveBattle)
        {
            var solveBattleError = $"Check required input and option values ({errorMsg}). {SolveBattleCommandModule.Usage}";
            io.StdErr.WriteLine(solveBattleError);
            PersistTopLevelErrorSummary(rawArgs, parseResult, globalOptions, io, solveBattleError, "solve-battle", isSolveBattle: true);
            return 1;
        }

        var isSingleDomainPrepare = !protectedOutput && IsSingleDomainPrepareInvocation(rawArgs);
        if (isSingleDomainPrepare)
        {
            io.StdErr.WriteLine($"Prepare argument error: {errorMsg}");
        }
        else
        {
            io.StdErr.WriteLine($"pal: {errorMsg}");
        }

        PersistTopLevelErrorSummary(rawArgs, parseResult, globalOptions, io, errorMsg, command);
        return isSingleDomainPrepare ? 2 : 1;
    }

    private static bool IsSolveBattleInvocation(string[] rawArgs, ParseResult parseResult)
    {
        if (string.Equals(parseResult.CommandResult.Command.Name, "solve-battle", StringComparison.Ordinal))
        {
            return true;
        }

        return string.Equals(InferCommandLabel(rawArgs), "solve-battle", StringComparison.Ordinal);
    }

    private static bool IsSingleDomainPrepareInvocation(string[] rawArgs)
    {
        var sawAssets = false;
        var sawPrepare = false;
        var sawDomain = false;
        foreach (var arg in rawArgs)
        {
            if (string.Equals(arg, "assets", StringComparison.OrdinalIgnoreCase))
            {
                sawAssets = true;
            }
            else if (sawAssets && string.Equals(arg, "prepare", StringComparison.OrdinalIgnoreCase))
            {
                sawPrepare = true;
            }
            else if (sawPrepare && (string.Equals(arg, "--domain", StringComparison.Ordinal) || arg.StartsWith("--domain=", StringComparison.Ordinal)))
            {
                sawDomain = true;
            }
        }

        return sawAssets && sawPrepare && sawDomain;
    }

    private static int HandleUnhandledException(
        string[] rawArgs,
        ParseResult parseResult,
        PalGlobalOptions globalOptions,
        PalCliIo io,
        Exception ex,
        string command)
    {
        var message = VerificationRun.ProtectsEvidence(command) ? $"{command} execution failed ({ex.GetType().Name})." : ex.Message;
        io.StdErr.WriteLine($"pal: {message}");
        PersistTopLevelErrorSummary(rawArgs, parseResult, globalOptions, io, message, command);
        return 1;
    }

    private static void PersistTopLevelErrorSummary(
        string[] rawArgs,
        ParseResult parseResult,
        PalGlobalOptions globalOptions,
        PalCliIo io,
        string errorMsg,
        string commandLabel,
        bool isSolveBattle = false)
    {
        var explicitRepoRoot = TryGetOptionValue(parseResult, globalOptions.RepoRoot, rawArgs, "--repo-root");
        var emitJson = TryGetBoolFlag(parseResult, globalOptions.Json, rawArgs, "--json");

        if (string.Equals(commandLabel, "inspect", StringComparison.Ordinal))
        {
            // inspect guarantees zero disk writes inside the repository even on parse errors.
            return;
        }

        if (VerificationRun.ProtectsEvidence(commandLabel))
        {
            // Only a plan command may use an explicitly requested, unused output on parse failure.
            var output = VerificationRun.IsVerification(commandLabel) && parseResult.Errors.Count > 0
                ? TryGetOptionValue(parseResult, globalOptions.Out, rawArgs, "--out") : null;
            PersistEvidenceError(io, commandLabel, errorMsg, emitJson, explicitRepoRoot, output);
            return;
        }

        var repoRoot = RepoRootResolver.Resolve(explicitRepoRoot);
        string artifactsDir;
        if (isSolveBattle)
        {
            artifactsDir = SolveBattleCommandModule.ResolveHostArtifactsDirectory(repoRoot);
        }
        else
        {
            var explicitOut = TryGetOptionValue(parseResult, globalOptions.Out, rawArgs, "--out");
            // Parse errors bypass the executor's fresh-output guard.
            if (commandLabel is "test ui-qa" or "test ui-qa-report" || VerificationRun.HasEvidence(repoRoot, explicitOut)) explicitOut = null;
            artifactsDir = RunSummaryWriter.ResolveArtifactsDirectory(repoRoot, explicitOut, commandLabel);
        }

        var summary = new RunSummary
        {
            Command = commandLabel,
            Status = "error",
            ErrorMsg = errorMsg,
            DurationSec = 0.0,
            ArtifactsDir = RepoRootResolver.ConvertToRepoRelativePath(repoRoot, artifactsDir),
        };

        var summaryPath = RunSummaryWriter.Write(artifactsDir, summary);
        if (emitJson)
        {
            io.StdOut.WriteLine($"PAL_SUMMARY_JSON={summaryPath}");
        }
    }

    private static string ErrorCommand(RootCommand root, ParseResult result, string[] args)
    {
        // A flag value can look like a command. Prefer the actual registered command over raw argument positions.
        var command = result.CommandResult.Command;
        var parent = root.Subcommands.FirstOrDefault(group => group.Subcommands.Contains(command));
        var label = parent == null ? command.Name : $"{parent.Name} {command.Name}";
        return VerificationRun.ProtectsEvidence(label) || label == "inspect" ? label : InferCommandLabel(args);
    }

    internal static void PersistEvidenceError(PalCliIo io, string command, string message, bool emitJson,
        string? requestedRoot, string? output = null)
    {
        try
        {
            string root;
            try
            {
                root = RepoRootResolver.Resolve(requestedRoot);
                if (!Directory.Exists(root)) { root = RepoRootResolver.Resolve(null); output = null; }
                if (VerificationRun.HasEvidence(root, output)) output = null;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
            {
                root = RepoRootResolver.Resolve(null);
                output = null;
            }
            var directory = RunSummaryWriter.ResolveArtifactsDirectory(root, output, $"{command}-error-{Guid.NewGuid():N}");
            var path = RunSummaryWriter.Write(directory, new RunSummary
            {
                Command = command, Status = "error", ExitCode = 1, ErrorMsg = message, DurationSec = 0,
                ArtifactsDir = VerificationRun.OutputLabel(root, directory),
            });
            if (emitJson) io.StdOut.WriteLine($"PAL_SUMMARY_JSON={path}");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
        {
            io.StdErr.WriteLine($"Cannot persist {command} error summary ({ex.GetType().Name}).");
        }
    }

    private static string? TryGetOptionValue(
        ParseResult parseResult,
        Option<string?> option,
        string[] rawArgs,
        string flagName)
    {
        try
        {
            var value = parseResult.GetValue(option);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }
        catch (InvalidOperationException)
        {
            // Fall through to raw scan when parseResult has errors.
        }

        for (var i = 0; i < rawArgs.Length; i++)
        {
            var arg = rawArgs[i];
            if (string.Equals(arg, flagName, StringComparison.Ordinal) && i + 1 < rawArgs.Length)
            {
                return rawArgs[i + 1];
            }

            if (arg.StartsWith(flagName + "=", StringComparison.Ordinal))
            {
                return arg[(flagName.Length + 1)..];
            }
        }

        return null;
    }

    private static bool TryGetBoolFlag(
        ParseResult parseResult,
        Option<bool> option,
        string[] rawArgs,
        string flagName)
    {
        try
        {
            if (parseResult.GetValue(option))
            {
                return true;
            }
        }
        catch (InvalidOperationException)
        {
            // Fall through to raw scan.
        }

        return rawArgs.Any(a => string.Equals(a, flagName, StringComparison.Ordinal));
    }

    private static string InferCommandLabel(string[] rawArgs)
    {
        var tokens = new List<string>(2);
        for (var i = 0; i < rawArgs.Length && tokens.Count < 2; i++)
        {
            var arg = rawArgs[i];
            if (arg.StartsWith('-'))
            {
                if (arg is "--repo-root" or "--out" or "--configuration" or "--godot-path" or "--platform" or "--destination" or "--archive"
                    or "--domain" or "--input" or "--output" or "--events" or "--mode" or "--timeout-seconds" or "--ffmpeg-path"
                    or "--only" or "--out-dir" or "--input-dir" or "--source-dir" or "--prepare-signature" or "--assets-pck-dir" or "--prepared-dir"
                    or "--version" or "--version-code" or "--signing" or "--templates-dir" or "--jdk-home" or "--android-sdk")
                {
                    i++;
                }

                continue;
            }

            tokens.Add(arg);
        }

        return tokens.Count == 0 ? "pal" : string.Join(' ', tokens);
    }
}
