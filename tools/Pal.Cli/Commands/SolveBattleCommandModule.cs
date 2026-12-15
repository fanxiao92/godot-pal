using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pal.Cli.Cli;
using Pal.Cli.Core;

namespace Pal.Cli.Commands;

public sealed class SolveBattleCommandModule : IPalCommandModule
{
    public const string Usage =
        "Use solve-battle --input <battle-setup.json> [--data <fixed-data.json>] " +
        "[--equipment-plan <plan.json>] [--goal win|lose|win-or-escape|continue-game] " +
        "[--beam-width N] [--node-limit N] [--time-limit-ms N] [--round-limit N] " +
        "[--candidate-limit N] [--out <report.json>], or " +
        "solve-battle --batch <manifest.json> --out <report-directory>.";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly string[] AllowedValueOptions =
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
        "repo-root",
    ];

    private static readonly HashSet<string> AllowedValueOptionSet = new(AllowedValueOptions, StringComparer.Ordinal);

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
        "repo-root",
    };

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

    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var cmd = new Command(
            "solve-battle",
            $"Solve one exported battle setup (or --batch manifest); emit path-free JSON report(s). {Usage}")
        {
            TreatUnmatchedTokensAsErrors = false,
        };

        cmd.SetAction((_, ct) => RunRawAsync(Array.Empty<string>(), ct));
        rootCommand.Subcommands.Add(cmd);
    }

    public static async Task<int> RunRawAsync(string[] rawArgs, CancellationToken cancellationToken = default)
    {
        if (rawArgs.Length == 1 && rawArgs[0] is "--help" or "-h" or "-?")
        {
            Console.WriteLine(Usage);
            return 0;
        }

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var emitSummary = false;
        var repoRoot = RepoRootResolver.Resolve(explicitRepoRoot: null);
        var clock = Stopwatch.StartNew();
        string? artifactsDir = null;

        string GetArtifactsDirectory()
        {
            if (artifactsDir is null)
            {
                var envArtifacts = Environment.GetEnvironmentVariable("PAL_ARTIFACTS_DIR");
                var explicitOut = !string.IsNullOrWhiteSpace(envArtifacts)
                    ? Path.Combine(envArtifacts, "solve-battle-host", Guid.NewGuid().ToString("N"))
                    : null;
                artifactsDir = RunSummaryWriter.ResolveArtifactsDirectory(repoRoot, explicitOut, "solve-battle");
            }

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
                Console.Error.WriteLine(errorMsg);
            }
        }

        // Pre-scan --repo-root so even an early validation error writes artifacts under the intended repo root
        // when PAL_ARTIFACTS_DIR is not set.
        for (var i = 0; i < rawArgs.Length - 1; i++)
        {
            if (string.Equals(rawArgs[i], "--repo-root", StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(rawArgs[i + 1]) &&
                !rawArgs[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                repoRoot = Path.GetFullPath(rawArgs[i + 1]);
                break;
            }
        }

        try
        {
            for (var i = 0; i < rawArgs.Length;)
            {
                var token = rawArgs[i];
                if (!token.StartsWith("--", StringComparison.Ordinal))
                {
                    throw new ArgumentException("option");
                }

                var key = token[2..];
                if (string.Equals(key, "summary", StringComparison.Ordinal))
                {
                    if (emitSummary)
                    {
                        throw new ArgumentException("option");
                    }

                    emitSummary = true;
                    i += 1;
                    continue;
                }

                if (!AllowedValueOptionSet.Contains(key) ||
                    i + 1 >= rawArgs.Length ||
                    string.IsNullOrWhiteSpace(rawArgs[i + 1]) ||
                    rawArgs[i + 1].StartsWith("--", StringComparison.Ordinal) ||
                    !options.TryAdd(key, rawArgs[i + 1]))
                {
                    throw new ArgumentException("option");
                }

                if (string.Equals(key, "repo-root", StringComparison.Ordinal))
                {
                    repoRoot = Path.GetFullPath(options[key]);
                }

                i += 2;
            }

            if (options.ContainsKey("input") == options.ContainsKey("batch"))
            {
                throw new ArgumentException("input");
            }

            if (options.ContainsKey("batch"))
            {
                if (emitSummary ||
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
        foreach (var key in AllowedValueOptions)
        {
            if (!string.Equals(key, "repo-root", StringComparison.Ordinal) &&
                options.TryGetValue(key, out var value))
            {
                solverArgs.Add($"--{key}");
                solverArgs.Add(value);
            }
        }

        if (emitSummary)
        {
            solverArgs.Add("--summary");
        }

        var projectPath = Path.Combine(repoRoot, "tools", "Pal.SolveBattle", "Pal.SolveBattle.csproj");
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
            cancellationToken).ConfigureAwait(false);
        WriteStage("build-returned", buildExit);

        if (buildExit != 0)
        {
            WriteSummary("failed", "Solver CLI build failed; inspect the compiler diagnostics.", buildExit);
            return 1;
        }

        var solverDll = Path.Combine(repoRoot, "tools", "Pal.SolveBattle", "bin", "Debug", "net10.0", "Pal.SolveBattle.dll");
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
