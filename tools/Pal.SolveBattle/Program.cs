using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Pal.BattleSolver;
using Pal.Core.Battle;
using Pal.Core.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Serilog.Formatting;
using Serilog.Formatting.Display;
using Serilog.Settings.Configuration;

#pragma warning disable RS0030 // Entry point protocol boundary for stdout/stderr TextWriter binding (ADR-0018).
TextWriter stdout = Console.Out;
TextWriter stderr = Console.Error;
#pragma warning restore RS0030

using var loggingHost = SolveBattleLoggingHost.Create(stderr);
return SolverCommand.Run(args, stdout, stderr, loggingHost.LoggerFactory);

internal static class SolverCommand
{
    private const string Usage = "Use --input <battle-setup.json> [--data <data-hash.json>] [--equipment-plan <plan.json>] [--goal win|lose|win-or-escape|continue-game] [--beam-width N] [--node-limit N] [--time-limit-ms N] [--round-limit N] [--candidate-limit N] [--summary] [--quiet] [--out <report.json>], or --batch <manifest.json> --out <report-directory>.";
    private static readonly string[] Allowed = ["input", "data", "equipment-plan", "batch", "goal", "beam-width", "node-limit", "time-limit-ms", "round-limit", "candidate-limit", "out"];
    private static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static int Run(string[] arguments, TextWriter stdout, TextWriter stderr, ILoggerFactory loggerFactory)
    {
        Dictionary<string, string> options = new(StringComparer.Ordinal);
        bool emitSummary = false;
        bool quietStdout = false;
        SolveReport report;
        try
        {
            for (int i = 0; i < arguments.Length;)
            {
                string key = arguments[i].StartsWith("--", StringComparison.Ordinal) ? arguments[i][2..] : "";
                if (key == "summary")
                {
                    if (emitSummary) throw new ArgumentException();
                    emitSummary = true;
                    i += 1;
                    continue;
                }
                if (key == "quiet")
                {
                    if (quietStdout) throw new ArgumentException();
                    quietStdout = true;
                    i += 1;
                    continue;
                }
                if (!Allowed.Contains(key) || i + 1 >= arguments.Length || string.IsNullOrWhiteSpace(arguments[i + 1]) ||
                    arguments[i + 1].StartsWith("--", StringComparison.Ordinal) || !options.TryAdd(key, arguments[i + 1]))
                    throw new ArgumentException();
                i += 2;
            }
            if (options.ContainsKey("input") == options.ContainsKey("batch")) throw new ArgumentException();
            if (options.ContainsKey("batch"))
            {
                if (emitSummary || quietStdout) throw new ArgumentException();
                return RunBatch(options, stdout, stderr, loggerFactory);
            }
            BattleGoal? goal = options.TryGetValue("goal", out string? value) ? value switch
            {
                "win" => BattleGoal.Win, "lose" => BattleGoal.Lose,
                "win-or-escape" => BattleGoal.WinOrEscape, "continue-game" => BattleGoal.ContinueGame,
                _ => throw new ArgumentException()
            } : null;
            long Number(string key, long fallback, long minimum, long maximum) => !options.TryGetValue(key, out string? text) ? fallback :
                long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long number) && number >= minimum && number <= maximum
                    ? number : throw new ArgumentException();
            var budget = new SearchBudget((int)Number("beam-width", 16, 1, int.MaxValue),
                (int)Number("node-limit", 1000, 1, int.MaxValue), Number("time-limit-ms", 5000, 0, long.MaxValue),
                (int)Number("round-limit", 30, 0, int.MaxValue), options.ContainsKey("candidate-limit") ?
                    (int)Number("candidate-limit", 1, 1, int.MaxValue) : null);
            var plan = options.TryGetValue("equipment-plan", out var planFile) ?
                JsonSerializer.Deserialize<BattleEquipmentReplacement[]>(File.ReadAllText(Path.GetFullPath(planFile)), InputOptions)
                    ?? throw new InvalidDataException() : null;
            report = new BattleSolver(loggerFactory).Solve(
                ReadRequest(Path.GetFullPath(options["input"]), options.GetValueOrDefault("data"), goal, budget, plan, loggerFactory),
                new HostClock());
            if (report.Conclusion == "invalid_input") stderr.WriteLine("Input or fixed data is invalid. " + Usage);
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException or
            NotSupportedException or System.Text.Json.JsonException or InvalidOperationException or OverflowException)
        {
            report = BattleSolver.InvalidInput();
            stderr.WriteLine("Check input, fixed data and option values. " + Usage);
        }
        string json = SolveReportJson.Serialize(report);
        if (!options.ContainsKey("batch") && options.TryGetValue("out", out string? output))
        {
            try
            {
                string full = Path.GetFullPath(output);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, json + Environment.NewLine);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                report = BattleSolver.InvalidInput();
                json = SolveReportJson.Serialize(report);
                stderr.WriteLine("Report could not be written. Choose a writable --out <report.json>.");
            }
        }
        if (emitSummary)
        {
            string outcome = report.Replay?.Outcome.ToString() ?? "none";
            string verified = (report.Replay?.Passed ?? false) ? "true" : "false";
            string nearMiss = report.NearMisses.Count > 0 ? $" bestNearMiss={report.NearMisses[0].Score}" : "";
            stderr.WriteLine(
                $"[solve-summary] conclusion={report.Conclusion} outcome={outcome} rounds={report.Rounds.Count} " +
                $"nodes={report.Scope.NodesEvaluated} elapsedMs={report.Scope.ElapsedMilliseconds} " +
                $"stop={report.Scope.StopCondition} verified={verified}{nearMiss}");
        }
        if (!quietStdout)
            stdout.WriteLine(json);
        return report.Conclusion == "invalid_input" ? 1 : 0;
    }

    private static SolveRequest ReadRequest(string input, string? dataFile, BattleGoal? goal,
        SearchBudget? budget, IReadOnlyList<BattleEquipmentReplacement>? plan, ILoggerFactory loggerFactory)
    {
        var setup = BattleSetupJson.Deserialize(File.ReadAllText(input));
        if (dataFile is null)
        {
            string version = setup.DataVersion;
            if (!version.StartsWith("sha256:", StringComparison.Ordinal) || version.Length != 71 || !version[7..].All(Uri.IsHexDigit))
                throw new InvalidDataException();
            dataFile = Path.Combine(Path.GetDirectoryName(input)!, "data-" + version[7..] + ".json");
        }
        var data = BattleDataRepository.ImportJson(File.ReadAllText(Path.GetFullPath(dataFile)), loggerFactory);
        return new(setup, data, goal, budget, plan);
    }

    private static int RunBatch(Dictionary<string, string> options, TextWriter stdout, TextWriter stderr, ILoggerFactory loggerFactory)
    {
        if (!options.TryGetValue("out", out var output) || options.Keys.Any(key => key is not ("batch" or "out")))
            throw new ArgumentException();
        string manifestPath = Path.GetFullPath(options["batch"]);
        var manifest = JsonSerializer.Deserialize<BatchManifest>(File.ReadAllText(manifestPath), InputOptions);
        if (manifest is not { FormatVersion: 1, Items.Count: > 0 }) throw new InvalidDataException();
        string root = Path.GetDirectoryName(manifestPath)!;
        string directory = Path.GetFullPath(output);
        string SummaryPath() => Path.Combine(directory, "summary.json");
        string ItemPath(int index) => Path.Combine(directory, $"battle-{index:D4}.json");
        // Fixed numeric filenames avoid exposing input names and never overwrite an earlier batch.
        if (File.Exists(SummaryPath()) || Enumerable.Range(1, manifest.Items.Count).Any(index => File.Exists(ItemPath(index))))
            throw new InvalidDataException();
        var requests = new List<SolveRequest?>();
        foreach (var element in manifest.Items)
        {
            try
            {
                var item = element.Deserialize<BatchManifestItem>(InputOptions);
                if (item is null || string.IsNullOrWhiteSpace(item.Input)) throw new InvalidDataException();
                requests.Add(ReadRequest(Path.GetFullPath(item.Input, root), item.Data is null ? null : Path.GetFullPath(item.Data, root),
                    item.Goal, item.Budget, item.EquipmentPlan, loggerFactory));
            }
            catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException or
                NotSupportedException or JsonException or InvalidOperationException or OverflowException)
            {
                requests.Add(null);
                stderr.WriteLine($"Batch item {requests.Count} input or fixed data is invalid.");
            }
        }
        var report = new BattleSolver(loggerFactory).SolveBatch(requests, () => new HostClock());
        Directory.CreateDirectory(directory);
        foreach (var item in report.Items)
            File.WriteAllText(ItemPath(item.Index), SolveReportJson.Serialize(item.Report) + Environment.NewLine);
        string json = SolveReportJson.Serialize(report);
        File.WriteAllText(SummaryPath(), json + Environment.NewLine);
        stdout.WriteLine(json);
        return report.Summary.InvalidInput == 0 ? 0 : 1;
    }

    private sealed record BatchManifest(int FormatVersion, IReadOnlyList<JsonElement>? Items);
    private sealed record BatchManifestItem(string Input, string? Data = null, BattleGoal? Goal = null,
        SearchBudget? Budget = null, IReadOnlyList<BattleEquipmentReplacement>? EquipmentPlan = null);

    private sealed class HostClock : ISolverClock
    {
        private readonly Stopwatch stopwatch = Stopwatch.StartNew();
        public long ElapsedMilliseconds => stopwatch.ElapsedMilliseconds;
    }
}

internal sealed class SolveBattleLoggingHost : IDisposable
{
    private const string DefaultOutputTemplate = "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";
    private readonly Logger _serilogLogger;

    private SolveBattleLoggingHost(Logger serilogLogger)
    {
        _serilogLogger = serilogLogger;
        LoggerFactory = new SerilogLoggerFactory(serilogLogger, dispose: false);
    }

    public ILoggerFactory LoggerFactory { get; }

    public static SolveBattleLoggingHost Create(TextWriter stderr)
    {
        var redactor = LogPathRedactor.CreateFromEnvironment();
        var configPath = Path.Combine(AppContext.BaseDirectory, "appsettings.logger.json");
        if (!File.Exists(configPath))
        {
            return new SolveBattleLoggingHost(CreateBaseConfiguration(redactor).CreateLogger());
        }

        try
        {
            var configuration = new ConfigurationBuilder()
                .AddJsonFile(configPath, optional: false, reloadOnChange: false)
                .Build();
            var readerOptions = new ConfigurationReaderOptions(
                typeof(ConsoleLoggerConfigurationExtensions).Assembly,
                typeof(FileLoggerConfigurationExtensions).Assembly);
            var logger = CreateBaseConfiguration(redactor)
                .ReadFrom.Configuration(configuration, readerOptions)
                .CreateLogger();
            return new SolveBattleLoggingHost(logger);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            var redactedPath = redactor.Redact(configPath);
            var detail = redactor.RedactText(ex.Message);
            stderr.WriteLine(
                $"Warning: failed to load logger configuration '{redactedPath}' ({ex.GetType().Name}: {detail}); falling back to built-in stderr defaults.");
            return new SolveBattleLoggingHost(CreateBaseConfiguration(redactor).CreateLogger());
        }
    }

    public void Dispose()
    {
        LoggerFactory.Dispose();
        _serilogLogger.Dispose();
    }

    private static LoggerConfiguration CreateBaseConfiguration(LogPathRedactor pathRedactor) =>
        new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Console(
                formatter: new RedactingTextFormatter(DefaultOutputTemplate, pathRedactor),
                standardErrorFromLevel: LogEventLevel.Verbose);

    private sealed class RedactingTextFormatter : ITextFormatter
    {
        private readonly MessageTemplateTextFormatter _inner;
        private readonly LogPathRedactor _pathRedactor;

        public RedactingTextFormatter(string outputTemplate, LogPathRedactor pathRedactor)
        {
            _inner = new MessageTemplateTextFormatter(outputTemplate, CultureInfo.InvariantCulture);
            _pathRedactor = pathRedactor;
        }

        public void Format(LogEvent logEvent, TextWriter output)
        {
            using var buffer = new StringWriter(CultureInfo.InvariantCulture);
            _inner.Format(logEvent, buffer);
            output.Write(_pathRedactor.RedactText(buffer.ToString()));
        }
    }
}
