using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Pal.Build.Testing;

public sealed record E2EPhaseBudget(int Capacity, long PhaseEnvelopeMs, int SessionTimeoutMs);

public sealed record E2EScenarioBudgets(IReadOnlyList<E2EPhaseBudget> Phases);

public static partial class E2EScenarioBudgetParser
{
    private static readonly string[] CanonicalScenarios =
    [
        "world-new-game-cross-scene",
        "m9a-rendering-and-audio",
        "m9b-title-cutscene-and-ending",
        "c1-yuhang-s0-s2",
        "c1-yuhang-s3-s5",
    ];

    [GeneratedRegex(@"^(?<key>[A-Za-z_][A-Za-z0-9_]*)\s*:\s*(?<val>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex TopLevelKeyRegex();

    [GeneratedRegex(@"^(?<indent>\s+)-\s*(?<rest>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex SequenceItemRegex();

    [GeneratedRegex(@"^(?<indent>\s+)(?<key>[A-Za-z_][A-Za-z0-9_]*)\s*:\s*(?<val>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex IndentedKeyRegex();

    public static IReadOnlyList<string> ResolveScenarioFiles(string repoRoot, string? scenarioOpt)
    {
        var scenariosDir = Path.Combine(repoRoot, "tests", "Pal.Game.Tests", "E2E", "Scenarios");
        if (string.IsNullOrWhiteSpace(scenarioOpt) ||
            string.Equals(scenarioOpt.Trim(), "all", StringComparison.OrdinalIgnoreCase))
        {
            var list = new List<string>(CanonicalScenarios.Length);
            foreach (var name in CanonicalScenarios)
            {
                var p = Path.Combine(scenariosDir, $"{name}.yaml");
                if (!File.Exists(p))
                {
                    throw new InvalidOperationException($"Canonical E2E scenario file not found: {p}");
                }

                list.Add(Path.GetFullPath(p));
            }

            return list;
        }

        var tokens = scenarioOpt
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();

        if (tokens.Count == 0)
        {
            throw new InvalidOperationException($"E2E scenario not found: '{scenarioOpt}'.");
        }

        var resolved = new List<string>(tokens.Count);
        foreach (var token in tokens)
        {
            if (File.Exists(token))
            {
                resolved.Add(Path.GetFullPath(token));
                continue;
            }

            var underRoot = Path.IsPathRooted(token)
                ? Path.GetFullPath(token)
                : Path.GetFullPath(Path.Combine(repoRoot, token));
            if (File.Exists(underRoot))
            {
                resolved.Add(underRoot);
                continue;
            }

            var byName = Path.Combine(scenariosDir, $"{token}.yaml");
            if (File.Exists(byName))
            {
                resolved.Add(Path.GetFullPath(byName));
                continue;
            }

            throw new InvalidOperationException(
                $"E2E scenario not found: '{token}'. Expected one of ({string.Join(", ", CanonicalScenarios)}) or an existing .yaml file path.");
        }

        return resolved;
    }

    public static E2EScenarioBudgets ReadPhaseBudgets(string repoRoot, string yamlPath)
    {
        if (!File.Exists(yamlPath))
        {
            throw new InvalidOperationException($"E2E scenario YAML not found: {yamlPath}");
        }

        var settingsPath = Path.Combine(repoRoot, "tests", "Pal.Game.Tests", "e2e-gpu.runsettings");
        if (!File.Exists(settingsPath))
        {
            throw new InvalidOperationException($"E2E runsettings not found: {settingsPath}");
        }

        var settingsDoc = TestReportEngine.ReadSafeXmlDocument(settingsPath);
        var existingSession = ReadRequiredPositiveLong(settingsDoc, "/RunSettings/RunConfiguration/TestSessionTimeout");
        var compileTimeout = ReadRequiredPositiveLong(settingsDoc, "/RunSettings/GdUnit4/CompileProcessTimeout");
        var connectTimeout = ReadRequiredPositiveLong(settingsDoc, "/RunSettings/GdUnit4/GodotConnectTimeout");

        var lines = File.ReadAllLines(yamlPath, Encoding.UTF8);
        int? timeoutSeconds = null;
        int? defaultCapacity = null;
        var hasPhasesKey = false;
        var phaseCapacities = new List<int?>();

        var inPhases = false;
        var phaseItemIndent = -1;
        var currentPhaseIndex = -1;

        for (var i = 0; i < lines.Length; i++)
        {
            var rawLine = lines[i];
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            var trimmedStart = rawLine.TrimStart();
            if (trimmedStart.StartsWith('#'))
            {
                continue;
            }

            if (rawLine[0] != ' ' && rawLine[0] != '\t')
            {
                inPhases = false;
                var topMatch = TopLevelKeyRegex().Match(rawLine);
                if (!topMatch.Success)
                {
                    continue;
                }

                var key = topMatch.Groups["key"].Value;
                var val = StripComment(topMatch.Groups["val"].Value).Trim();

                if (string.Equals(key, "timeoutSeconds", StringComparison.Ordinal))
                {
                    timeoutSeconds = ParseDecimalBudgetValue(val, "timeoutSeconds", minimum: 1);
                }
                else if (string.Equals(key, "battleCapacity", StringComparison.Ordinal))
                {
                    defaultCapacity = ParseDecimalBudgetValue(val, "battleCapacity", minimum: 0);
                }
                else if (string.Equals(key, "phases", StringComparison.Ordinal))
                {
                    hasPhasesKey = true;
                    if (!string.IsNullOrWhiteSpace(val) && !string.Equals(val, "[]", StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("phases must be a YAML sequence.");
                    }

                    inPhases = string.IsNullOrWhiteSpace(val);
                    phaseItemIndent = -1;
                }

                continue;
            }

            if (!inPhases)
            {
                continue;
            }

            var seqMatch = SequenceItemRegex().Match(rawLine);
            if (seqMatch.Success)
            {
                var indent = seqMatch.Groups["indent"].Value.Length;
                if (phaseItemIndent < 0)
                {
                    phaseItemIndent = indent;
                }

                if (indent == phaseItemIndent)
                {
                    phaseCapacities.Add(null);
                    currentPhaseIndex = phaseCapacities.Count - 1;
                    var rest = seqMatch.Groups["rest"].Value;
                    var inlineKey = TopLevelKeyRegex().Match(rest.TrimStart());
                    if (inlineKey.Success && string.Equals(inlineKey.Groups["key"].Value, "battleCapacity", StringComparison.Ordinal))
                    {
                        var val = StripComment(inlineKey.Groups["val"].Value).Trim();
                        phaseCapacities[currentPhaseIndex] = ParseDecimalBudgetValue(val, "battleCapacity", minimum: 0);
                    }

                    continue;
                }
            }

            if (currentPhaseIndex >= 0 && phaseItemIndent >= 0)
            {
                var keyMatch = IndentedKeyRegex().Match(rawLine);
                if (keyMatch.Success)
                {
                    var indent = keyMatch.Groups["indent"].Value.Length;
                    // Phase-level properties are indented strictly more than the `- ` marker (typically phaseItemIndent + 2),
                    // whereas nested step properties are indented even deeper (and steps don't have battleCapacity).
                    if (indent > phaseItemIndent &&
                        string.Equals(keyMatch.Groups["key"].Value, "battleCapacity", StringComparison.Ordinal))
                    {
                        var val = StripComment(keyMatch.Groups["val"].Value).Trim();
                        phaseCapacities[currentPhaseIndex] = ParseDecimalBudgetValue(val, "battleCapacity", minimum: 0);
                    }
                }
            }
        }

        var effectiveTimeoutSec = timeoutSeconds ?? 90;
        var effectivePhases = (hasPhasesKey && phaseCapacities.Count > 0)
            ? phaseCapacities
            : [defaultCapacity];

        var budgets = new List<E2EPhaseBudget>(effectivePhases.Count);
        foreach (var phaseCap in effectivePhases)
        {
            var capacity = phaseCap ?? defaultCapacity;
            if (capacity is null)
            {
                throw new InvalidOperationException(
                    "Each E2E phase requires an explicit battleCapacity, directly or as the document per-phase default.");
            }

            var explorationMs = Math.Max(10L, effectiveTimeoutSec) * 1000L;
            var phaseEnvelope = explorationMs + capacity.Value * 3_600_000L + 30_000L;
            var requiredSession = Math.Max(
                existingSession,
                phaseEnvelope + 30_000L + compileTimeout + connectTimeout + 60_000L);

            if (requiredSession > int.MaxValue)
            {
                throw new InvalidOperationException(
                    "The declared phase budget exceeds the supported VSTest milliseconds range.");
            }

            budgets.Add(new E2EPhaseBudget(capacity.Value, phaseEnvelope, (int)requiredSession));
        }

        return new E2EScenarioBudgets(budgets);
    }

    private static int ParseDecimalBudgetValue(string raw, string key, int minimum)
    {
        var unquoted = raw.Trim().Trim('\'', '"');
        if (!int.TryParse(unquoted, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < minimum)
        {
            throw new InvalidOperationException(
                $"{key} must be a decimal integer in the supported nonnegative milliseconds scope.");
        }

        return value;
    }

    private static long ReadRequiredPositiveLong(System.Xml.XmlDocument doc, string xpath)
    {
        var node = doc.SelectSingleNode(xpath);
        if (node is null ||
            !long.TryParse(node.InnerText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ||
            value <= 0)
        {
            throw new InvalidOperationException("E2E timeout settings must be positive.");
        }

        return value;
    }

    private static string StripComment(string text)
    {
        var idx = text.IndexOf('#');
        return idx >= 0 ? text[..idx] : text;
    }
}
