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

    public static async Task<int> RunAsync(
        string[] args,
        PalCliIo? io,
        ICapabilityLedgerExporter? ledgerExporter,
        CancellationToken cancellationToken = default)
    {
        var effectiveIo = io ?? PalCliIo.Null;
        var globalOptions = new PalGlobalOptions();
        var executor = new PalCommandExecutor(globalOptions, effectiveIo);
        var rootCommand = BuildRootCommand(globalOptions, executor, ledgerExporter);

        var parseResult = rootCommand.Parse(args);
        if (parseResult.Errors.Count > 0)
        {
            return HandleParseErrors(args, parseResult, globalOptions, effectiveIo);
        }

        try
        {
            return await parseResult.InvokeAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return HandleUnhandledException(args, parseResult, globalOptions, effectiveIo, ex);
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
        ];

        foreach (var module in modules)
        {
            module.Register(rootCommand, globalOptions, executor);
        }

        return rootCommand;
    }

    private static int HandleParseErrors(string[] rawArgs, ParseResult parseResult, PalGlobalOptions globalOptions, PalCliIo io)
    {
        var command = InferCommandLabel(rawArgs);
        var errorMsg = VerificationRun.IsVerification(command)
            ? $"Invalid arguments for {command} ({parseResult.Errors.Count} errors); see '{command} --help'."
            : string.Join("; ", parseResult.Errors.Select(e => e.Message));
        var isSolveBattle = IsSolveBattleInvocation(rawArgs, parseResult);
        if (isSolveBattle)
        {
            var solveBattleError = $"Check required input and option values ({errorMsg}). {SolveBattleCommandModule.Usage}";
            io.StdErr.WriteLine(solveBattleError);
            PersistTopLevelErrorSummary(rawArgs, parseResult, globalOptions, io, solveBattleError, isSolveBattle: true);
            return 1;
        }

        var isSingleDomainPrepare = IsSingleDomainPrepareInvocation(rawArgs);
        if (isSingleDomainPrepare)
        {
            io.StdErr.WriteLine($"Prepare argument error: {errorMsg}");
        }
        else
        {
            io.StdErr.WriteLine($"pal: {errorMsg}");
        }

        PersistTopLevelErrorSummary(rawArgs, parseResult, globalOptions, io, errorMsg);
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
        Exception ex)
    {
        io.StdErr.WriteLine($"pal: {ex.Message}");
        PersistTopLevelErrorSummary(rawArgs, parseResult, globalOptions, io, ex.Message);
        return 1;
    }

    private static void PersistTopLevelErrorSummary(
        string[] rawArgs,
        ParseResult parseResult,
        PalGlobalOptions globalOptions,
        PalCliIo io,
        string errorMsg,
        bool isSolveBattle = false)
    {
        var explicitRepoRoot = TryGetOptionValue(parseResult, globalOptions.RepoRoot, rawArgs, "--repo-root");
        var emitJson = TryGetBoolFlag(parseResult, globalOptions.Json, rawArgs, "--json");

        var commandLabel = isSolveBattle ? "solve-battle" : InferCommandLabel(rawArgs);
        if (string.Equals(commandLabel, "inspect", StringComparison.Ordinal))
        {
            // inspect guarantees zero disk writes inside the repository even on parse errors.
            return;
        }

        var repoRoot = RepoRootResolver.Resolve(explicitRepoRoot);
        var verification = VerificationRun.IsVerification(commandLabel);
        string artifactsDir;
        if (isSolveBattle)
        {
            artifactsDir = SolveBattleCommandModule.ResolveHostArtifactsDirectory(repoRoot);
        }
        else
        {
            var explicitOut = TryGetOptionValue(parseResult, globalOptions.Out, rawArgs, "--out");
            // Parse errors bypass the executor's fresh-output guard.
            if (commandLabel is "test ui-qa" or "test ui-qa-report" ||
                (verification && VerificationRun.HasEvidence(repoRoot, explicitOut))) explicitOut = null;
            var label = verification ? $"{commandLabel}-{Guid.NewGuid():N}" : commandLabel;
            artifactsDir = RunSummaryWriter.ResolveArtifactsDirectory(repoRoot, explicitOut, label);
        }

        var summary = new RunSummary
        {
            Command = commandLabel,
            Status = "error",
            ErrorMsg = errorMsg,
            DurationSec = 0.0,
            ExitCode = verification ? 1 : null,
            ArtifactsDir = verification ? VerificationRun.OutputLabel(repoRoot, artifactsDir) : RepoRootResolver.ConvertToRepoRelativePath(repoRoot, artifactsDir),
        };

        var summaryPath = RunSummaryWriter.Write(artifactsDir, summary);
        if (emitJson)
        {
            io.StdOut.WriteLine($"PAL_SUMMARY_JSON={summaryPath}");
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
