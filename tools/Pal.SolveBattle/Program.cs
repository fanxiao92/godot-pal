using Pal.BattleSolver;
using Pal.Core.Battle;
using System.Diagnostics;
using System.Globalization;

return SolverCommand.Run(args);

internal static class SolverCommand
{
    private const string Usage = "Use --input <battle-setup.json> [--data <data-hash.json>] [--goal win|lose|win-or-escape|continue-game] [--beam-width N] [--node-limit N] [--time-limit-ms N] [--round-limit N] [--candidate-limit N] [--out <report.json>].";
    private static readonly string[] Allowed = ["input", "data", "goal", "beam-width", "node-limit", "time-limit-ms", "round-limit", "candidate-limit", "out"];

    internal static int Run(string[] arguments)
    {
        Dictionary<string, string> options = new(StringComparer.Ordinal);
        SolveReport report;
        try
        {
            for (int i = 0; i < arguments.Length; i += 2)
            {
                string key = arguments[i].StartsWith("--", StringComparison.Ordinal) ? arguments[i][2..] : "";
                if (!Allowed.Contains(key) || i + 1 >= arguments.Length || string.IsNullOrWhiteSpace(arguments[i + 1]) ||
                    arguments[i + 1].StartsWith("--", StringComparison.Ordinal) || !options.TryAdd(key, arguments[i + 1]))
                    throw new ArgumentException();
            }
            if (!options.ContainsKey("input")) throw new ArgumentException();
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
            string input = Path.GetFullPath(options["input"]);
            var setup = BattleSetupJson.Deserialize(File.ReadAllText(input));
            string dataFile;
            if (options.TryGetValue("data", out string? explicitData)) dataFile = explicitData;
            else
            {
                string version = setup.DataVersion;
                if (!version.StartsWith("sha256:", StringComparison.Ordinal) || version.Length != 71 ||
                    !version[7..].All(Uri.IsHexDigit)) throw new InvalidDataException();
                dataFile = Path.Combine(Path.GetDirectoryName(input)!, "data-" + version[7..] + ".json");
            }
            var data = BattleDataRepository.ImportJson(File.ReadAllText(dataFile));
            report = new BattleSolver().Solve(new(setup, data, goal, budget), new HostClock());
            if (report.Conclusion == "invalid_input") Console.Error.WriteLine("Input or fixed data is invalid. " + Usage);
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException or
            NotSupportedException or System.Text.Json.JsonException or InvalidOperationException or OverflowException)
        {
            report = BattleSolver.InvalidInput();
            Console.Error.WriteLine("Check input, fixed data and option values. " + Usage);
        }
        string json = SolveReportJson.Serialize(report);
        if (options.TryGetValue("out", out string? output))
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
                Console.Error.WriteLine("Report could not be written. Choose a writable --out <report.json>.");
            }
        }
        Console.WriteLine(json);
        return report.Conclusion == "invalid_input" ? 1 : 0;
    }

    private sealed class HostClock : ISolverClock
    {
        private readonly Stopwatch stopwatch = Stopwatch.StartNew();
        public long ElapsedMilliseconds => stopwatch.ElapsedMilliseconds;
    }
}
