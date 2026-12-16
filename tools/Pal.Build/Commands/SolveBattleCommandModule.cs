using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pal.Build.Cli;
using Pal.Build.Core;

namespace Pal.Build.Commands;

public sealed class SolveBattleCommandModule : IPalCommandModule
{
    public const string Usage =
        "Use solve-battle --input <battle-setup.json> [--data <fixed-data.json>] " +
        "[--equipment-plan <plan.json>] [--goal win|lose|win-or-escape|continue-game] " +
        "[--beam-width N] [--node-limit N] [--time-limit-ms N] [--round-limit N] " +
        "[--candidate-limit N] [--summary] [--quiet] [--out <report.json>], or " +
        "solve-battle --batch <manifest.json> --out <report-directory>.";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly HashSet<string> AllowedGoals = new(StringComparer.Ordinal)
    {
        "win",
        "lose",
        "win-or-escape",
        "continue-game",
    };

    private static readonly HashSet<string> BatchAllowedKeys = new(StringComparer.Ordinal)
    {
        "batch",
        "out",
    };

    private static readonly string[] OrderedSolverOptionKeys =
    [
        "input",
        "data",
        "equipment-plan",
        "batch",
        "goal",
        "beam-width",
        "node-limit",
        "time-limit-ms",
        "round-limit",
        "candidate-limit",
        "out",
    ];

    private static readonly string[] BudgetKeys =
    [
        "beam-width",
        "node-limit",
        "time-limit-ms",
        "round-limit",
        "candidate-limit",
    ];

    private static readonly JsonSerializerOptions StageJsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class SolveBattleStageRecord
    {
        [JsonPropertyName("phase")]
        public required string Phase { get; init; }

        [JsonPropertyName("elapsedMs")]
        public double ElapsedMs { get; init; }

        [JsonPropertyName("reportExists")]
        public bool ReportExists { get; init; }

        [JsonPropertyName("nativeExitCode")]
        public int? NativeExitCode { get; init; }
    }

    public static string ResolveHostArtifactsDirectory(string repoRoot)
    {
        var envArtifacts = Environment.GetEnvironmentVariable("PAL_ARTIFACTS_DIR");
        var explicitOut = !string.IsNullOrWhiteSpace(envArtifacts)
            ? Path.Combine(envArtifacts, "solve-battle-host", Guid.NewGuid().ToString("N"))
            : null;
        return RunSummaryWriter.ResolveArtifactsDirectory(repoRoot, explicitOut, "solve-battle");
    }

    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var inputOption = new Option<string?>("--input") { Description = "Path to a single exported battle-setup.json file." };
        var dataOption = new Option<string?>("--data") { Description = "Path to fixed battle data JSON." };
        var equipmentPlanOption = new Option<string?>("--equipment-plan") { Description = "Path to equipment plan JSON." };
        var batchOption = new Option<string?>("--batch") { Description = "Path to a batch manifest JSON file." };
        var goalOption = new Option<string?>("--goal") { Description = "Solver goal: win|lose|win-or-escape|continue-game." };
        var beamWidthOption = new Option<string?>("--beam-width") { Description = "Beam search width (>= 1)." };
        var nodeLimitOption = new Option<string?>("--node-limit") { Description = "Node expansion limit (>= 1)." };
        var timeLimitMsOption = new Option<string?>("--time-limit-ms") { Description = "Time limit in milliseconds (>= 0)." };
        var roundLimitOption = new Option<string?>("--round-limit") { Description = "Round limit (>= 0)." };
        var candidateLimitOption = new Option<string?>("--candidate-limit") { Description = "Candidate limit (>= 1)." };
        // Dedicated local --out option so it does not collide with the global artifacts --out option.
        var reportOutOption = new Option<string?>("--out") { Description = "Output report JSON file (single battle) or report directory (--batch)." };
        var summaryOption = new Option<bool>("--summary") { Description = "Emit concise summary output (single-battle mode only)." };
        var quietOption = new Option<bool>("--quiet") { Description = "Suppress full JSON report on stdout (single-battle mode only)." };

        var valueOptions = new Dictionary<string, Option<string?>>(StringComparer.Ordinal)
        {
            ["input"] = inputOption,
            ["data"] = dataOption,
            ["equipment-plan"] = equipmentPlanOption,
            ["batch"] = batchOption,
            ["goal"] = goalOption,
            ["beam-width"] = beamWidthOption,
            ["node-limit"] = nodeLimitOption,
            ["time-limit-ms"] = timeLimitMsOption,
            ["round-limit"] = roundLimitOption,
            ["candidate-limit"] = candidateLimitOption,
            ["out"] = reportOutOption,
        };

        var cmd = new Command(
            "solve-battle",
            $"Solve one exported battle setup (or --batch manifest); emit path-free JSON report(s). {Usage}");

        foreach (var opt in valueOptions.Values)
        {
            cmd.Options.Add(opt);
        }

        cmd.Options.Add(summaryOption);
        cmd.Options.Add(quietOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var explicitRepoRoot = parseResult.GetValue(globalOptions.RepoRoot);
            var parsedValues = new Dictionary<string, string>(StringComparer.Ordinal);
            var hasInvalidValue = false;

            foreach (var (key, opt) in valueOptions)
            {
                var optResult = parseResult.GetResult(opt);
                if (optResult is null || optResult.Implicit)
                {
                    continue;
                }

                var value = parseResult.GetValue(opt);
                if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal))
                {
                    hasInvalidValue = true;
                    break;
                }

                parsedValues[key] = value;
            }

            var emitSummary = parseResult.GetValue(summaryOption);
            var quietStdout = parseResult.GetValue(quietOption);
            return ExecuteAsync(explicitRepoRoot, parsedValues, emitSummary, quietStdout, hasInvalidValue, executor.Io, ct);
        });

        rootCommand.Subcommands.Add(cmd);
    }

    private static async Task<int> ExecuteAsync(
        string? explicitRepoRoot,
        Dictionary<string, string> options,
        bool emitSummary,
        bool quietStdout,
        bool hasInvalidValue,
        PalCliIo io,
        CancellationToken cancellationToken)
    {
        var repoRoot = RepoRootResolver.Resolve(explicitRepoRoot);
        var clock = Stopwatch.StartNew();
        string? artifactsDir = null;

        string GetArtifactsDirectory()
        {
            artifactsDir ??= ResolveHostArtifactsDirectory(repoRoot);
            return artifactsDir;
        }

        void WriteStage(string phase, int? nativeExitCode = null)
        {
            var reportExists = false;
            if (options.TryGetValue("out", out var outVal))
            {
                var reportPath = options.ContainsKey("batch")
                    ? Path.Combine(outVal, "summary.json")
                    : outVal;
                reportExists = File.Exists(reportPath);
            }

            var stage = new SolveBattleStageRecord
            {
                Phase = phase,
                ElapsedMs = clock.Elapsed.TotalMilliseconds,
                ReportExists = reportExists,
                NativeExitCode = nativeExitCode,
            };

            var dir = GetArtifactsDirectory();
            var line = JsonSerializer.Serialize(stage, StageJsonOptions) + "\n";
            File.AppendAllText(Path.Combine(dir, "stages.jsonl"), line, Utf8NoBom);
        }

        void WriteSummary(string status, string? errorMsg = null, int? nativeExitCode = null)
        {
            var dir = GetArtifactsDirectory();
            var summary = new RunSummary
            {
                Command = "solve-battle",
                Status = status,
                ErrorMsg = errorMsg,
                DurationSec = clock.Elapsed.TotalSeconds,
                ArtifactsDir = RepoRootResolver.ConvertToRepoRelativePath(repoRoot, dir),
                NativeExitCode = nativeExitCode,
            };

            RunSummaryWriter.Write(dir, summary);
            if (!string.IsNullOrEmpty(errorMsg))
            {
                io.StdErr.WriteLine(errorMsg);
            }
        }

        try
        {
            if (hasInvalidValue)
            {
                throw new ArgumentException("option");
            }

            if (options.ContainsKey("input") == options.ContainsKey("batch"))
            {
                throw new ArgumentException("input");
            }

            if (options.ContainsKey("batch"))
            {
                if (emitSummary ||
                    quietStdout ||
                    !options.ContainsKey("out") ||
                    options.Keys.Any(k => !BatchAllowedKeys.Contains(k)))
                {
                    throw new ArgumentException("batch");
                }
            }

            if (options.TryGetValue("goal", out var goalValue) && !AllowedGoals.Contains(goalValue))
            {
                throw new ArgumentException("goal");
            }

            foreach (var key in BudgetKeys)
            {
                if (!options.TryGetValue(key, out var rawNumber))
                {
                    continue;
                }

                var minimum = key is "time-limit-ms" or "round-limit" ? 0L : 1L;
                var maximum = key is "time-limit-ms" ? long.MaxValue : int.MaxValue;
                if (!long.TryParse(rawNumber, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ||
                    parsed < minimum ||
                    parsed > maximum)
                {
                    throw new ArgumentException("budget");
                }
            }
        }
        catch (ArgumentException)
        {
            WriteSummary("error", $"Check required input and option values. {Usage}");
            return 1;
        }

        LocalEnvLoader.Load(repoRoot);

        var solverArgs = new List<string>();
        foreach (var key in OrderedSolverOptionKeys)
        {
            if (options.TryGetValue(key, out var value))
            {
                solverArgs.Add($"--{key}");
                solverArgs.Add(value);
            }
        }

        if (emitSummary)
        {
            solverArgs.Add("--summary");
        }

        if (quietStdout)
        {
            solverArgs.Add("--quiet");
        }

        var projectPath = Path.Combine(repoRoot, "tools", "Pal.BattleSolver.Cli", "Pal.BattleSolver.Cli.csproj");
        var projectAssetsPath = Path.Combine(Path.GetDirectoryName(projectPath)!, "obj", "project.assets.json");
        var buildArgs = new List<string>
        {
            "build",
            projectPath,
            "--configuration",
            "Debug",
            "--nologo",
            "--verbosity",
            "quiet",
            "--disable-build-servers",
        };
        if (File.Exists(projectAssetsPath))
        {
            buildArgs.Add("--no-restore");
        }

        WriteStage("build-enter");
        var buildExit = await ProcessRunner.RunRedirectingOutputToStdErrAsync(
            "dotnet",
            buildArgs,
            repoRoot,
            cancellationToken,
            stderr: io.StdErr).ConfigureAwait(false);
        WriteStage("build-returned", buildExit);

        if (buildExit != 0)
        {
            WriteSummary("failed", "Solver CLI build failed; inspect the compiler diagnostics.", buildExit);
            return 1;
        }

        var solverDll = Path.Combine(repoRoot, "tools", "Pal.BattleSolver.Cli", "bin", "Debug", "net10.0", "Pal.BattleSolver.Cli.dll");
        var runArgs = new List<string>(solverArgs.Count + 1) { solverDll };
        runArgs.AddRange(solverArgs);

        WriteStage("solver-enter");
        var solverExit = await ProcessRunner.RunStreamingAsync(
            "dotnet",
            runArgs,
            repoRoot,
            cancellationToken).ConfigureAwait(false);
        WriteStage("solver-returned", solverExit);

        if (solverExit != 0)
        {
            WriteSummary(
                "error",
                $"Solver CLI returned exit code {solverExit}. Check input and fixed data. {Usage}",
                solverExit);
            return solverExit;
        }

        WriteSummary("passed", errorMsg: null, nativeExitCode: 0);
        return 0;
    }
}
