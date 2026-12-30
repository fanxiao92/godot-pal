using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml;

namespace Pal.Build.Testing;

public sealed record TrxSummary(int Total, int Passed, int Failed, int Skipped, string Outcome);

internal sealed record VerificationCase(string Name, string Outcome, double? DurationSec, string? TestId, string? ExecutionId)
{
    public static VerificationCase Read(XmlElement result)
    {
        // Parameterized display names can contain paths and arbitrary fixture values. Keep TRX IDs for disambiguation.
        var raw = result.GetAttribute("testName");
        var name = new string(raw.TakeWhile(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '+' or '`').ToArray());
        string? Id(string key) => Guid.TryParse(result.GetAttribute(key), out var id) ? id.ToString() : null;
        return new(name, result.GetAttribute("outcome"),
            TimeSpan.TryParse(result.GetAttribute("duration"), CultureInfo.InvariantCulture, out var duration) ? duration.TotalSeconds : null,
            Id("testId"), Id("executionId"));
    }
}

public sealed record TrxFailure(string TestName, string Outcome, string Message);

public sealed class CoverageEntry
{
    [JsonPropertyName("package")]
    public required string Package { get; init; }

    [JsonPropertyName("lineRate")]
    public double LineRate { get; init; }

    [JsonPropertyName("branchRate")]
    public double BranchRate { get; init; }
}

public sealed class E2EVerificationScopePhase
{
    [JsonPropertyName("phaseIndex")]
    public int PhaseIndex { get; init; }

    [JsonPropertyName("mode")]
    public required string Mode { get; init; }

    [JsonPropertyName("gameplayEligible")]
    public bool GameplayEligible { get; init; }

    [JsonPropertyName("sessions")]
    public List<JsonElement> Sessions { get; init; } = new();
}

public sealed class E2EVerificationScopeSummary
{
    [JsonPropertyName("verificationMode")]
    public required string VerificationMode { get; init; }

    [JsonPropertyName("gameplayEligible")]
    public bool GameplayEligible { get; init; }

    [JsonPropertyName("containsPresentation")]
    public bool ContainsPresentation { get; init; }

    [JsonPropertyName("scopeComplete")]
    public bool ScopeComplete { get; init; }

    [JsonPropertyName("scopeMeaning")]
    public required string ScopeMeaning { get; init; }

    [JsonPropertyName("expectedPhases")]
    public int ExpectedPhases { get; init; }

    [JsonPropertyName("executedPhases")]
    public int ExecutedPhases { get; init; }

    [JsonPropertyName("verificationScopes")]
    public List<E2EVerificationScopePhase> VerificationScopes { get; init; } = new();
}

public static class TestReportEngine
{
    private const string TrxNamespace = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static XmlDocument ReadSafeXmlDocument(string path)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = XmlReader.Create(fs, settings);
        var doc = new XmlDocument { XmlResolver = null };
        doc.Load(reader);
        return doc;
    }

    public static bool IsTrxFailureOutcome(string? outcome)
    {
        return outcome is "Failed" or "Error" or "Timeout" or "Aborted";
    }

    internal static bool ValidDuration(JsonElement row) =>
        row.TryGetProperty("durationSec", out var duration) && duration.ValueKind == JsonValueKind.Number &&
        duration.TryGetDouble(out var seconds) && double.IsFinite(seconds) && seconds >= 0;

    // Both reference admission and offline replay check the same project step against the TRX.
    internal static bool MatchesProjectStep(JsonElement row, string project, TrxSummary counts) =>
        row.EnumerateObject().Count() == 6 && row.GetProperty("name").GetString() == project && ValidDuration(row) &&
        MatchesCounts(row, counts.Total, counts.Passed, counts.Failed, counts.Skipped);

    internal static bool MatchesCounts(JsonElement row, long total, long passed, long failed, long skipped) =>
        row.GetProperty("total").GetInt32() == total && row.GetProperty("passed").GetInt32() == passed &&
        row.GetProperty("failed").GetInt32() == failed && row.GetProperty("skipped").GetInt32() == skipped;

    public static TrxSummary ReadTrxSummary(string trxPath) => ReadTrxSummary(trxPath, null);

    internal static TrxSummary ReadTrxSummary(string trxPath, VerificationStep? evidence, TrxTimingReport? timings = null, bool requireCases = false) =>
        ReadTrxSummary(ReadSafeXmlDocument(trxPath), evidence, timings, requireCases);

    internal static TrxSummary ReadTrxSummary(XmlDocument doc, VerificationStep? evidence, TrxTimingReport? timings = null,
        bool requireCases = false) => ReadTrxSummary(doc, evidence, out _, timings, requireCases);

    internal static TrxSummary ReadTrxSummary(XmlDocument doc, VerificationStep? evidence, out bool completedFailure,
        TrxTimingReport? timings = null, bool requireCases = false,
        Dictionary<XmlElement, VerificationCase>? factNotices = null, bool projectedNotices = false)
    {
        completedFailure = false;
        var ns = TrxNamespaces(doc);
        timings?.Add(doc, ns);
        var counters = doc.SelectSingleNode("//t:ResultSummary/t:Counters", ns) as XmlElement;
        if (counters is null)
        {
            return new TrxSummary(0, 0, 0, 0, "Unknown");
        }

        var summary = doc.SelectSingleNode("//t:ResultSummary", ns) as XmlElement;
        var invalid = false;
        int Count(string name, bool optional = false)
        {
            if (optional && !counters.HasAttribute(name)) return 0;
            if (int.TryParse(counters.GetAttribute(name), NumberStyles.None, CultureInfo.InvariantCulture, out var value)) return value;
            invalid = true;
            return 0;
        }

        var total = Count("total");
        var passed = Count("passed");
        var failed = (long)Count("failed") + Count("error", true) + Count("timeout", true) + Count("aborted", true);
        var executed = Count("executed");
        var skipped = Math.Max(0, total - executed);
        var outcome = summary?.GetAttribute("outcome") ?? "Unknown";

        // VSTest can leave notExecuted at zero even when platform skips are present.
        var notExecuted = Count("notExecuted", true);
        var warning = Count("warning", true);
        if (new[] { "passedButRunAborted", "inconclusive", "notRunnable", "disconnected", "inProgress", "pending", "completed" }
                .Any(name => Count(name, true) != 0) || invalid || warning > total || failed > total || executed > total ||
            (notExecuted != 0 && notExecuted != skipped))
            outcome = "IncompleteOrContradictory";

        if (evidence != null || requireCases)
        {
            var cases = doc.SelectNodes("//t:Results/t:UnitTestResult", ns)!.OfType<XmlElement>().Select(VerificationCase.Read).ToArray();
            if (evidence != null) evidence.Cases = cases;
            // Neither a successful first summary nor a redacted copy may hide a second session or stray results.
            var infos = doc.SelectNodes("/t:TestRun/t:ResultSummary/t:RunInfos/t:RunInfo", ns)!;
            var inconsistent = total != cases.Length || cases.Count(c => c.Outcome == "Passed") != passed ||
                doc.SelectNodes("//t:ResultSummary", ns)!.Count != 1 || doc.SelectNodes("//t:Counters", ns)!.Count != 1 ||
                doc.SelectNodes("/t:TestRun/t:ResultSummary/t:Counters", ns)!.Count != 1 ||
                doc.SelectNodes("//t:Results", ns)!.Count != 1 || doc.SelectNodes("//t:UnitTestResult", ns)!.Count != total ||
                doc.SelectNodes("/t:TestRun/t:Results/t:UnitTestResult", ns)!.Count != total ||
                doc.SelectNodes("//t:RunInfo", ns)!.Count != infos.Count || doc.SelectNodes("//t:RunInfos", ns)!.Count > 1;
            var notifications = infos.OfType<XmlElement>().Where(info => info.GetAttribute("outcome") != "Informational").ToArray();
            // A completed test failure is diagnostic evidence only, never a passing-run verdict.
            completedFailure = !inconsistent && outcome == "Failed" && executed == total && failed > 0 && failed == Count("failed") &&
                passed + failed == total && cases.Count(c => c.Outcome == "Failed") == failed && warning == 0 &&
                (notifications.Length == 0 || evidence != null && BindFactFailures(doc, ns, evidence.Id, notifications, cases, factNotices, projectedNotices));
            if (inconsistent || notifications.Any(info => IsTrxFailureOutcome(info.GetAttribute("outcome"))) ||
                passed <= 0 || executed != passed || cases.Any(c => c.Outcome is not ("Passed" or "NotExecuted")))
                outcome = "IncompleteOrContradictory";
        }

        return new TrxSummary(total, passed, (int)Math.Min(int.MaxValue, failed), skipped, outcome);
    }

    // xUnit emits an Error RunInfo even for an ordinary failed Fact. Only accept an exact notification
    // for a unique failed definition with a reproducible Fact GUID. Never inspect testName or guess a Theory row.
    private static bool BindFactFailures(XmlDocument doc, XmlNamespaceManager ns, string check, XmlElement[] infos,
        VerificationCase[] cases, Dictionary<XmlElement, VerificationCase>? projection, bool projected)
    {
        if (check.StartsWith("game:", StringComparison.Ordinal) || VerificationPlan.TestProjectName(check) is not { } assembly ||
            !Guid.TryParse(doc.DocumentElement?.GetAttribute("id"), out var run) || run == Guid.Empty ||
            infos.Length != cases.Count(c => c.Outcome == "Failed") || infos.Any(i => i.GetAttribute("outcome") != "Error")) return false;
        var failed = new Dictionary<(Guid, Guid), VerificationCase>();
        var tests = new Dictionary<Guid, Guid>();
        var executions = new HashSet<Guid>();
        foreach (var row in cases)
        {
            if (!Guid.TryParse(row.TestId, out var id) || id == Guid.Empty ||
                !Guid.TryParse(row.ExecutionId, out var execution) || execution == Guid.Empty ||
                !executions.Add(execution) || !tests.TryAdd(id, execution)) return false;
            if (row.Outcome == "Failed") failed.Add((id, execution), row);
        }
        var resolved = new Dictionary<string, VerificationCase>(StringComparer.Ordinal);
        foreach (var unit in doc.SelectNodes("/t:TestRun/t:TestDefinitions/t:UnitTest", ns)!.OfType<XmlElement>())
        {
            if (!Guid.TryParse(unit.GetAttribute("id"), out var test) || !tests.Remove(test, out var actual) ||
                unit.SelectNodes("t:Execution", ns) is not { Count: 1 } links ||
                !Guid.TryParse(links[0]!.Attributes?["id"]?.Value, out var execution) || actual != execution ||
                unit.SelectNodes("t:TestMethod", ns) is not { Count: 1 } methods) return false;
            if (!failed.TryGetValue((test, execution), out var row)) continue;
            var method = (XmlElement)methods[0]!;
            var type = method.GetAttribute("className");
            var name = method.GetAttribute("name");
            if (!Regex.IsMatch(type, @"\APal\.[\w.]{1,200}\z") || !Regex.IsMatch(name, @"\A[\p{L}_]\w{0,239}\z") ||
                CiXunitRowId.ForCase(assembly, type, name) != test || !resolved.TryAdd($"{type}.{name}", row)) return false;
        }
        if (tests.Count != 0 || resolved.Count != failed.Count) return false;
        foreach (var info in infos)
        {
            if (projected)
            {
                if (info.HasChildNodes || !Guid.TryParse(info.GetAttribute("testId"), out var test) ||
                    !Guid.TryParse(info.GetAttribute("executionId"), out var execution) || !failed.Remove((test, execution))) return false;
                continue;
            }
            if (info.ChildNodes is not { Count: 1 } || info.FirstChild is not XmlElement text || text.LocalName != "Text" ||
                text.NamespaceURI != info.NamespaceURI || text.ChildNodes.Count != 1 || text.FirstChild is not XmlText) return false;
            var match = Regex.Match(text.InnerText, @"\A\[xUnit\.net [0-9]{2}:[0-5][0-9]:[0-5][0-9]\.[0-9]{2}\]     (Pal\.[\w.]{1,441}) \[FAIL\]\z");
            if (!match.Success || !resolved.Remove(match.Groups[1].Value, out var row)) return false;
            projection?.Add(info, row);
        }
        return projected ? failed.Count == 0 : resolved.Count == 0;
    }

    public static IReadOnlyList<TrxFailure> ReadTrxFailures(string trxPath) => ReadTrxFailures(trxPath, null);

    internal static IReadOnlyList<TrxFailure> ReadTrxFailures(string trxPath, TrxTimingReport? timings)
    {
        if (!File.Exists(trxPath))
        {
            return Array.Empty<TrxFailure>();
        }

        var doc = ReadSafeXmlDocument(trxPath);
        var ns = TrxNamespaces(doc);
        timings?.Add(doc, ns);
        var nodes = doc.SelectNodes("//t:Results/t:UnitTestResult", ns);
        if (nodes is null)
        {
            return Array.Empty<TrxFailure>();
        }

        var failures = new List<TrxFailure>();
        foreach (XmlNode node in nodes)
        {
            if (node is not XmlElement el)
            {
                continue;
            }

            var outcome = el.GetAttribute("outcome");
            if (!IsTrxFailureOutcome(outcome))
            {
                continue;
            }

            var msgNode = el.SelectSingleNode("t:Output/t:ErrorInfo/t:Message", ns);
            var msg = msgNode is not null
                ? CollapseNewlines(msgNode.InnerText).Trim()
                : outcome;

            failures.Add(new TrxFailure(el.GetAttribute("testName"), outcome, msg));
        }

        return failures;
    }

    public static void ConvertTrxToJunit(string trxPath, string junitPath) =>
        ConvertTrxToJunit(ReadSafeXmlDocument(trxPath), trxPath, junitPath);

    internal static void ConvertTrxToJunit(XmlDocument trxDoc, string trxPath, string junitPath)
    {
        var ns = TrxNamespaces(trxDoc);
        var results = trxDoc.SelectNodes("//t:Results/t:UnitTestResult", ns);

        var outDoc = new XmlDocument { XmlResolver = null };
        outDoc.AppendChild(outDoc.CreateXmlDeclaration("1.0", "utf-8", null));
        var suites = outDoc.CreateElement("testsuites");
        var suite = outDoc.CreateElement("testsuite");
        var suiteName = Path.GetFileNameWithoutExtension(trxPath);
        suite.SetAttribute("name", suiteName);

        var total = 0;
        var failures = 0;
        var skipped = 0;
        var totalSec = 0.0;

        if (results is not null)
        {
            foreach (XmlNode node in results)
            {
                if (node is not XmlElement r)
                {
                    continue;
                }

                total++;
                var tc = outDoc.CreateElement("testcase");
                tc.SetAttribute("name", r.GetAttribute("testName"));
                tc.SetAttribute("classname", suiteName);

                var durStr = r.GetAttribute("duration");
                var sec = 0.0;
                if (!string.IsNullOrWhiteSpace(durStr) && TimeSpan.TryParse(durStr, CultureInfo.InvariantCulture, out var ts))
                {
                    sec = ts.TotalSeconds;
                    totalSec += sec;
                }

                tc.SetAttribute("time", sec.ToString("0.###", CultureInfo.InvariantCulture));
                var outcome = r.GetAttribute("outcome");
                if (IsTrxFailureOutcome(outcome))
                {
                    failures++;
                    var failEl = outDoc.CreateElement("failure");
                    var msgNode = r.SelectSingleNode("t:Output/t:ErrorInfo/t:Message", ns);
                    var stackNode = r.SelectSingleNode("t:Output/t:ErrorInfo/t:StackTrace", ns);
                    failEl.SetAttribute("message", msgNode is not null ? msgNode.InnerText : outcome);
                    if (stackNode is not null)
                    {
                        failEl.InnerText = stackNode.InnerText;
                    }

                    tc.AppendChild(failEl);
                }
                else if (outcome is "NotExecuted" or "Inconclusive")
                {
                    skipped++;
                    tc.AppendChild(outDoc.CreateElement("skipped"));
                }

                suite.AppendChild(tc);
            }
        }

        suite.SetAttribute("tests", total.ToString(CultureInfo.InvariantCulture));
        suite.SetAttribute("failures", failures.ToString(CultureInfo.InvariantCulture));
        suite.SetAttribute("skipped", skipped.ToString(CultureInfo.InvariantCulture));
        suite.SetAttribute("time", totalSec.ToString("0.###", CultureInfo.InvariantCulture));
        suites.AppendChild(suite);
        outDoc.AppendChild(suites);

        var parent = Path.GetDirectoryName(junitPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        using var sw = new StreamWriter(junitPath, append: false, Utf8NoBom);
        outDoc.Save(sw);
    }

    public static IReadOnlyList<CoverageEntry> ReadCoberturaCoverage(string coveragePath)
    {
        if (!File.Exists(coveragePath))
        {
            return Array.Empty<CoverageEntry>();
        }

        var doc = ReadSafeXmlDocument(coveragePath);
        var pkgNodes = doc.SelectNodes("//packages/package");
        if (pkgNodes is null)
        {
            return Array.Empty<CoverageEntry>();
        }

        var entries = new List<CoverageEntry>();
        foreach (XmlNode node in pkgNodes)
        {
            if (node is not XmlElement pkg)
            {
                continue;
            }

            var name = pkg.GetAttribute("name");
            var lineRate = 0.0;
            var branchRate = 0.0;
            _ = double.TryParse(pkg.GetAttribute("line-rate"), NumberStyles.Float, CultureInfo.InvariantCulture, out lineRate);
            _ = double.TryParse(pkg.GetAttribute("branch-rate"), NumberStyles.Float, CultureInfo.InvariantCulture, out branchRate);

            entries.Add(new CoverageEntry
            {
                Package = name,
                LineRate = Math.Round(lineRate * 100.0, 1),
                BranchRate = Math.Round(branchRate * 100.0, 1),
            });
        }

        return entries;
    }

    public static E2EVerificationScopeSummary MergeE2EVerificationScope(
        IReadOnlyList<JsonElement> phases,
        int expectedPhaseCount)
    {
        if (expectedPhaseCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedPhaseCount), expectedPhaseCount, "Expected phase count must be >= 1.");
        }

        var rows = new List<E2EVerificationScopePhase>();
        foreach (var phase in phases)
        {
            var mode = TryGetString(phase, "VerificationMode") ?? "unknown";
            if (mode is not ("gameplay" or "presentation" or "mixed"))
            {
                mode = "unknown";
            }

            var eligible = string.Equals(mode, "gameplay", StringComparison.Ordinal)
                && TryGetBool(phase, "GameplayEligible") == true;
            var index = TryGetInt(phase, "PhaseIndex") ?? -1;
            var sessions = new List<JsonElement>();
            if (TryGetProperty(phase, "VerificationSessions", out var sessArr) && sessArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in sessArr.EnumerateArray())
                {
                    sessions.Add(item.Clone());
                }
            }

            rows.Add(new E2EVerificationScopePhase
            {
                PhaseIndex = index,
                Mode = mode,
                GameplayEligible = eligible,
                Sessions = sessions,
            });
        }

        var distinctModes = rows.Select(r => r.Mode).Distinct(StringComparer.Ordinal).ToList();
        var mergedMode = distinctModes.Count == 1
            ? distinctModes[0]
            : distinctModes.Count == 0
                ? "unknown"
                : "mixed";

        var distinctIndices = rows.Select(r => r.PhaseIndex).Distinct().ToList();
        var complete = rows.Count == expectedPhaseCount
            && distinctIndices.Count == expectedPhaseCount
            && distinctIndices.All(i => i >= 0 && i < expectedPhaseCount);

        var mergedEligible = complete
            && string.Equals(mergedMode, "gameplay", StringComparison.Ordinal)
            && rows.All(r => r.GameplayEligible);

        var hasPresentation = rows.Any(r =>
            string.Equals(r.Mode, "presentation", StringComparison.Ordinal)
            || r.Sessions.Any(s => string.Equals(TryGetString(s, "Mode"), "presentation", StringComparison.Ordinal)));

        var meaning = mergedMode switch
        {
            "presentation" => "表现验证，未走真实流程",
            "gameplay" => "玩法流程验证",
            _ when hasPresentation => "混合验证；包含表现验证，未走真实流程；不计玩法流程通过",
            _ => "混合或未声明范围，不计玩法流程通过",
        };

        if (!complete)
        {
            meaning += "（仅已取得的阶段证据，整体未完成）";
        }

        return new E2EVerificationScopeSummary
        {
            VerificationMode = mergedMode,
            GameplayEligible = mergedEligible,
            ContainsPresentation = hasPresentation,
            ScopeComplete = complete,
            ScopeMeaning = meaning,
            ExpectedPhases = expectedPhaseCount,
            ExecutedPhases = rows.Count,
            VerificationScopes = rows,
        };
    }

    private static string? StringValue(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool IsReportIdentifier(string? name) => name is { Length: > 0 and <= 128 } &&
        char.IsAsciiLetterOrDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private static string CheckLabel(string? id)
    {
        if (id is "unit-boundary" or "repo-hygiene" or "check-map" or "check-ledger" or "check-tabledata" or "solution-build" or "resource-lint"
            or "gpu-e2e" or "device-input" or "visual-review" or "game:*") return id;
        if (id is not { Length: > 0 and <= 256 }) return "未知";
        if (id.StartsWith("game:", StringComparison.Ordinal))
            return id[5..].Split('|').All(IsReportIdentifier) ? id : "未知";
        return VerificationPlan.RequiresTrx(id) ? id : "未知";
    }

    private static string StepLabel(JsonElement step)
    {
        var name = TryGetString(step, "name");
        if (name is "Build: resource lint" or "Pal.Analyzers.Tests" or "Pal.Build.Tests" or "Pal.Build.Tests.ResourceLint" or "Pal.Core.UnitTests"
            or "Pal.Gameplay.GAS.UnitTests" or "Pal.Gameplay.GAS.GodotTests" or "Pal.Gameplay.Inventory.UnitTests" or "Pal.Gameplay.Narrative.UnitTests" or "Pal.Gameplay.TableData.UnitTests" or "Pal.Extract.UnitTests" or "Pal.BattleSolver.UnitTests" or "Pal.Extract.IntegrationTests"
            or "Pal.BattleSolver.IntegrationTests" or "Pal.Prepare.Tests" or "Pal.Game.Tests"
            or "Game regression inventory" or CiJobBinding.PrStep or CiJobBinding.MainStep) return name;
        if (name != null && name.StartsWith("e2e-", StringComparison.Ordinal) && IsReportIdentifier(name)) return name;
        var phase = TryGetString(step, "phase");
        return phase is "export-capability-ledger" or "export-asset-consumption-ledger" or "compare" or "update" or "fixture-cleanup"
            ? phase : "未知";
    }

    private static string FailureDiagnostic(JsonElement summary, JsonElement run)
    {
        var step = GetArrayElements(run, "executed").LastOrDefault(s => TryGetString(s, "status") == "failed");
        var diagnostic = string.Empty;
        if (step.ValueKind == JsonValueKind.Object)
        {
            var phase = TryGetString(step, "failedPhase");
            var error = TryGetString(step, "error");
            diagnostic = new VerificationStep(CheckLabel(TryGetString(step, "id")))
            {
                FailedPhase = phase is "build" or "msbuild" or "export-capability-ledger" or "export-asset-consumption-ledger"
                    or "luban-check-run1" or "luban-check-run2"
                    or "git-lfs-fsck" or "git-diff-index" or "git-grep-index" or "git-grep-checkout" or "git-ls-files"
                    or "git-status-reference" or "godot-import:src/Pal.Game" or "godot-import:tests/Pal.Game.Tests" or "godot-import:tests/Pal.Gameplay.GAS.GodotTests"
                    or "[hygiene:private-path]" or "[hygiene:lfs-storage]" or "[hygiene:lfs-checkout]"
                    or "[guardrail:analyzer-suppression]" or "[guardrail:analyzer-wiring]" or "[guardrail:assembly-attribute]"
                    or "[guardrail:build-side-effect]" or "[guardrail:compile-boundary]" or "[guardrail:editorconfig]"
                    or "[guardrail:globalconfig]" or "[guardrail:implicit-import]" or "[guardrail:package-policy]"
                    or "[guardrail:project-missing]" or "[guardrail:project-read]" or "[guardrail:project-reference]"
                    or "[guardrail:project-sdk]" or "[guardrail:test-project]"
                    or "[boundary:selection]" or "[boundary:project-missing]" or "[boundary:project-reference]"
                    or "[boundary:test-project]" or "[boundary:pure-symbols]" or "[boundary:root-files]"
                    or "[boundary:project-read]" or "[boundary:build-target]" or "[boundary:project-shape]"
                    or "[boundary:source-selection]" or "[boundary:source-forbidden]" ? phase : null,
                Error = error is "CheckProcessException" or "ProjectGuardrailException" or "UnitBoundaryException" or "HygieneViolationException"
                    or "InvalidOperationException" or "IOException" or "XmlException" or "OperationCanceledException" ? error : "未知",
                ExitCode = TryGetInt(step, "exitCode"),
            }.DescribeFailure();
        }

        // Publication failures have no executed step. Only reconstruct the writer's fixed diagnostic vocabulary.
        if (TryGetString(summary, "errorMsg") is { Length: <= 512 } message)
        {
            var publication = Regex.Match(message, @"(?:\A| )CI (local summary|Actions summary|summary) publication failed " +
                @"\((IOException|UnauthorizedAccessException|ArgumentException|NotSupportedException|DirectoryNotFoundException|PathTooLongException)\)\.\z");
            if (publication.Success)
            {
                if (diagnostic.Length > 0) diagnostic += " ";
                diagnostic += $"CI {publication.Groups[1].Value} publication failed ({publication.Groups[2].Value}).";
            }
        }
        if (diagnostic.Length > 0) return diagnostic;
        return TryGetInt(summary, "exitCode") is int exit ? $"exit {exit}；详见本地诊断。" : "详见本地诊断。";
    }

    public static string FormatMarkdownReport(
        IReadOnlyList<JsonElement> summaries,
        string commitSha = "",
        string format = "pr-comment",
        IReadOnlyList<TrxFailure>? trxFailures = null)
    {
        var lines = new List<string>();
        static string ReportCommand(JsonElement summary)
        {
            var command = TryGetString(summary, "command") ?? string.Empty;
            if (VerificationRun.IsVerification(command)) return command;
            if (TryGetProperty(summary, "verification", out _)) return "未知命令";
            return command is "test unit" or "test integration" or "test game" or "test e2e" or "test ui-qa" or "test ui-qa-report"
                or "test check-boundary" or "test check-hygiene" or "test check-map" or "test check-ledger" or "test lint-guard"
                or "tabledata gen" or "tabledata check" or "tabledata setup-git-diff"
                or "lint" or "lint-guard" or "assets stage" or "assets prepare" or "assets pack" or "assets status" or "assets audit"
                or "assets inspect" or "package win64" or "package android" or "android doctor" or "godot install" or "godot import"
                or "godot install-templates" or "godot locate" or "oracle status" or "oracle sync-save" or "oracle compose-review"
                or "oracle validate-review" or "oracle render-review" or "solve-battle" or "sync-skills" or "report" ? command : "未知命令";
        }

        static string ReportStatus(JsonElement summary, string command, string? commit)
        {
            var status = TryGetString(summary, "status");
            if (status != "passed") return status is "failed" or "error" or "no-tests" or "preview" or "filtered" ? status : "unknown";
            if (command == "未知命令" || (VerificationRun.IsVerification(command) && commit is null)) return "unverified";
            if (TryGetProperty(summary, "e2e", out var e2e) && TryGetString(e2e, "mode") == "filtered") return "filtered";
            if (!TryGetProperty(summary, "testScope", out var scope)) return "passed";
            var filtered = TryGetBool(scope, "filtered");
            if (filtered == true || TryGetString(scope, "filterSha256") != null) return "filtered";
            if (TryGetProperty(scope, "categories", out var categories))
            {
                if (categories.ValueKind != JsonValueKind.Array) return "unverified";
                if (categories.GetArrayLength() > 0) return "filtered";
            }
            return filtered == false ? "passed" : "unverified";
        }

        static string? FullCommitId(string? value) => value is { Length: 40 or 64 } &&
            value.All(char.IsAsciiHexDigit) && value.Any(c => c != '0') ? value : null;

        static double? Duration(JsonElement row) => TryGetDouble(row, "durationSec") is double seconds && seconds >= 0 && double.IsFinite(seconds)
            ? seconds : null;

        static string FormatDuration(double? seconds)
        {
            if (seconds is not double value || !double.IsFinite(value)) return "未记录";
            return value is > 0 and < 0.001 ? "<0.001s" : value.ToString("0.###", CultureInfo.InvariantCulture) + "s";
        }

        static string FormatFailedCaseName(string? name)
        {
            // Only a generic arity can contain a backtick, so a double-backtick code span cannot close early.
            const string part = @"[\p{L}\p{Nd}_]+(?:`[1-9][0-9]*)?";
            if (name is not { Length: > 0 and <= 256 } ||
                !Regex.IsMatch(name, $@"\A{part}(?:[.+]{part})*\z"))
                return "`未知`";
            return name.Contains('`') ? $"``{name}``" : $"`{name}`";
        }

        // Offline callers can pass the current checkout as commitSha. Only the individual run binds a tested revision.
        var runs = new List<(int Number, string Command, string Status, string? Commit, JsonElement Run)>();
        var containsPresentation = false;
        double? totalDuration = summaries.Count > 0 ? 0.0 : null;

        foreach (var s in summaries)
        {
            TryGetProperty(s, "verification", out var run);
            var command = ReportCommand(s);
            var commit = FullCommitId(TryGetString(run, "testedCommit"));
            runs.Add((runs.Count + 1, command, ReportStatus(s, command, commit), commit, run));

            totalDuration += Duration(s);

            if (TryGetProperty(s, "e2e", out var e2eEl) && e2eEl.ValueKind == JsonValueKind.Object &&
                TryGetProperty(e2eEl, "scenarios", out var scArr) && scArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var sc in scArr.EnumerateArray())
                {
                    if (string.Equals(TryGetString(sc, "verificationMode"), "presentation", StringComparison.Ordinal) ||
                        TryGetBool(sc, "containsPresentation") == true)
                    {
                        containsPresentation = true;
                    }
                }
            }
        }

        var commits = runs.Select(item => item.Commit).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var commonCommit = commits.Length == 1 ? commits[0] : null;
        var states = runs.Select(item => item.Status).Distinct().ToArray();
        var badge = states.Any(s => s is "failed" or "error" or "unknown") ? "FAIL"
            : states.Length != 1 ? "UNVERIFIED"
            : states[0] != "passed" ? states[0].ToUpperInvariant()
            : commonCommit is null ? "UNVERIFIED" : "PASS";
        // A command can pass, but an offline set of bound jobs is not an Actions verdict or a main closure.
        var boundJobs = summaries.Any(s => GetArrayElements(s, "steps").Any(step => TryGetProperty(step, "ciBinding", out _)));
        if (boundJobs && badge == "PASS") badge = summaries.Count == 1 ? "PASS（仅分项）" : "UNVERIFIED";
        var header = string.Equals(format, "summary", StringComparison.OrdinalIgnoreCase)
            ? "### 验证摘要（Pal.Build）"
            : "### 验证证据（Pal.Build report）";
        lines.Add(header);
        lines.Add(string.Empty);
        lines.Add($"- **受测提交**：`{commonCommit ?? (commits.Length > 1 ? "见各运行，不能合并归属" : "未知")}`");

        lines.Add($"- **结论**：{badge}（命令耗时累计 `{FormatDuration(totalDuration)}`，非 CI 墙钟）");
        if (runs.Any(item => item.Commit is null))
            lines.Add("- 受测提交未知的命令只记录自身结果，不能证明本批验证通过。");
        if (runs.Any(item => item.Run.ValueKind == JsonValueKind.Object))
            lines.Add("- 阶段耗时已包含在命令内；分步明细、TRX 会话和用例耗时与之重叠，不另加总。");
        foreach (var (number, command, _, commit, run) in runs)
        {
            if (!TryGetProperty(run, "plan", out var plan)) continue;
            static string List(IEnumerable<string?> ids) => string.Join(", ", ids.Select(id => $"`{CheckLabel(id)}`").DefaultIfEmpty("无"));
            static string Checks(JsonElement obj, string key) => List(GetArrayElements(obj, key).Select(StringValue));
            var scope = TryGetString(plan, "scope");
            if (scope != "verification" && scope != command) scope = "未知";
            var level = TryGetString(plan, "level");
            if (level is not ("partial" or "L0" or "L1" or "L2" or "L3")) level = "未知";
            var runId = Guid.TryParseExact(TryGetString(run, "runId"), "D", out var guid) ? guid.ToString() : "未知";
            lines.Add($"- **运行 {number}**：`{command}` / 受测提交 `{commit ?? "未知"}`");
            lines.Add($"- **计划**：{level} / `{scope}` / `{runId}`");
            lines.Add("- **必跑**：" + Checks(plan, "required"));
            var executed = GetArrayElements(run, "executed");
            lines.Add($"- **实跑**：`{command}`（{(executed.Count == 0 ? "无执行记录" : "阶段耗时")}）");
            foreach (var step in executed)
            {
                var id = CheckLabel(TryGetString(step, "id"));
                var status = TryGetString(step, "status");
                if (status is not ("passed" or "failed" or "filtered")) status = "未知";
                lines.Add($"  - `{id}:{status}`：`{FormatDuration(Duration(step))}`");
            }
            var failures = executed.SelectMany(step => TryGetProperty(step, "cases", out var cases) && cases.ValueKind == JsonValueKind.Array
                    ? cases.EnumerateArray() : Enumerable.Empty<JsonElement>())
                .Where(row => IsTrxFailureOutcome(TryGetString(row, "outcome"))).Take(20).ToArray();
            if (failures.Length > 0) lines.Add("- **失败用例**：" + string.Join(", ", failures.Select(row => FormatFailedCaseName(TryGetString(row, "name")))));
            if (TryGetProperty(plan, "allowedSkips", out var skips) && skips.ValueKind == JsonValueKind.Object)
                lines.Add("- **计划豁免**：" + List(skips.EnumerateObject().Select(p => p.Name)));
            lines.Add("- **未验证**：" + Checks(run, "unverified"));
            lines.Add("- **独立验收**：" + Checks(plan, "independent"));
        }
        if (containsPresentation)
        {
            lines.Add("- **范围**：包含“表现验证，未走真实流程”；表现检查 PASS 不代表玩法流程通过。");
        }

        lines.Add(string.Empty);
        lines.Add("| 运行 | 命令 | 受测提交 | 命令状态 | 通过 | 失败 | 跳过 | 耗时 |");
        lines.Add("| ---: | :--- | :--- | :---: | ---: | ---: | ---: | ---: |");

        var coverageMap = new Dictionary<string, CoverageEntry>(StringComparer.Ordinal);
        var coverageOrder = new List<string>();
        var errors = new List<string>();
        var stepRows = new List<(int Number, JsonElement Step)>();

        foreach (var (number, label, status, commit, run) in runs)
        {
            var s = summaries[number - 1];
            var command = label;
            if (TryGetProperty(s, "testScope", out var scope))
            {
                var project = TryGetString(scope, "project");
                command += project is "all" or "core" or "analyzers" or "build" or "extract" or "solver" or "prepare" or "game"
                    ? $" / {project}" : " / 未知";
                var categories = GetArrayElements(scope, "categories");
                if (categories.Count > 0) command += " / " + string.Join(", ", categories.Select(StringValue).Select(c => IsReportIdentifier(c) ? c : "未知"));
                if (TryGetBool(scope, "includeRealAssets") == true) command += " / +RealAssets";
                if (TryGetString(scope, "filterSha256") is { Length: 64 } digest && digest.All(char.IsAsciiHexDigit))
                    command += $" / filter:{digest[..12]}";
            }
            var st = status == "passed" ? "PASS" : status.ToUpperInvariant();

            var passed = 0;
            var failed = 0;
            var skipped = 0;
            if (TryGetProperty(s, "counts", out var countsEl) && countsEl.ValueKind == JsonValueKind.Object)
            {
                passed = TryGetInt(countsEl, "passed") ?? 0;
                failed = TryGetInt(countsEl, "failed") ?? 0;
                skipped = TryGetInt(countsEl, "skipped") ?? 0;
            }

            var dur = FormatDuration(Duration(s));
            lines.Add($"| {number} | `{command}` | `{commit ?? "未知"}` | {st} | {passed} | {failed} | {skipped} | `{dur}` |");

            if (status is "failed" or "error" || !string.IsNullOrWhiteSpace(TryGetString(s, "errorMsg")))
                errors.Add($"- 运行 {number} `{label}`：`{FailureDiagnostic(s, run)}`");

            if (TryGetProperty(s, "steps", out var stepsArr) && stepsArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var step in stepsArr.EnumerateArray())
                {
                    stepRows.Add((number, step));
                }
            }

            if (TryGetProperty(s, "coverage", out var covArr) && covArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in covArr.EnumerateArray())
                {
                    var pkg = TryGetString(c, "package") ?? string.Empty;
                    if (pkg is "Pal.Core" or "Pal.Extract")
                    {
                        var lr = TryGetDouble(c, "lineRate") ?? 0.0;
                        var br = TryGetDouble(c, "branchRate") ?? 0.0;
                        if (!coverageMap.TryGetValue(pkg, out var existing) || lr > existing.LineRate)
                        {
                            if (!coverageMap.ContainsKey(pkg))
                            {
                                coverageOrder.Add(pkg);
                            }

                            coverageMap[pkg] = new CoverageEntry { Package = pkg, LineRate = lr, BranchRate = br };
                        }
                    }
                }
            }
        }

        if (stepRows.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add("#### 分步明细");
            lines.Add("| 运行 | 步骤 | 通过 | 失败 | 跳过 | 耗时 |");
            lines.Add("| ---: | :--- | ---: | ---: | ---: | ---: |");
            foreach (var (number, stRow) in stepRows)
            {
                var name = StepLabel(stRow);
                if (name is "Game regression inventory" or CiJobBinding.PrStep or CiJobBinding.MainStep)
                {
                    lines.Add($"| {number} | `{name}`（收据，非测试） | — | — | — | — |");
                    continue;
                }
                var p = TryGetInt(stRow, "passed") ?? 0;
                var f = TryGetInt(stRow, "failed") ?? 0;
                var sk = TryGetInt(stRow, "skipped") ?? 0;
                var sDur = FormatDuration(Duration(stRow));
                lines.Add($"| {number} | `{name}` | {p} | {f} | {sk} | `{sDur}` |");
            }
        }

        if (coverageOrder.Count > 0)
        {
            var parts = coverageOrder.Select(k =>
            {
                var c = coverageMap[k];
                return $"`{k}` 行覆盖 `{c.LineRate.ToString("0.#", CultureInfo.InvariantCulture)}%` / 分支 `{c.BranchRate.ToString("0.#", CultureInfo.InvariantCulture)}%`";
            });
            lines.Add(string.Empty);
            lines.Add($"- **覆盖率（仅展示，无门槛）**：{string.Join("；", parts)}");
        }

        if (errors.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add("#### 失败诊断");
            lines.AddRange(errors);
        }

        if (trxFailures is { Count: > 0 })
        {
            lines.Add(string.Empty);
            lines.Add($"#### 失败用例（来自 TRX，共 {trxFailures.Count} 例，最多列 20 例）");
            if (runs.Count > 1) lines.Add("以下为合并的 TRX 记录，无法逐条绑定运行或提交。");
            foreach (var f in trxFailures.Take(20))
            {
                var outcome = IsTrxFailureOutcome(f.Outcome) ? f.Outcome : "未知";
                lines.Add($"- {FormatFailedCaseName(f.TestName)} ({outcome})");
            }
        }

        var e2eBlocks = new List<(int Number, JsonElement E2E)>();
        for (var i = 0; i < summaries.Count; i++)
        {
            if (TryGetProperty(summaries[i], "e2e", out var e2eEl) && e2eEl.ValueKind == JsonValueKind.Object)
                e2eBlocks.Add((i + 1, e2eEl));
        }

        if (e2eBlocks.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add("#### GPU 端到端回归（本地 GPU + 金图比对）");
            static string Identifier(string? name) => IsReportIdentifier(name) ? name! : "未知";
            static string FrameHash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit) ? $"`{hash[..16]}`" : "-";
            foreach (var (number, e2e) in e2eBlocks)
            {
                lines.Add($"- **运行 {number}**：受测提交 `{runs[number - 1].Commit ?? "未知"}`");
                var cacheKey = TryGetString(e2e, "cacheKey");
                if (cacheKey is { Length: <= 80 } && Regex.IsMatch(cacheKey, @"\Apck:raw:sha256-[0-9a-fA-F]{16}\z"))
                {
                    lines.Add($"- **真实资源缓存键**：`{cacheKey}`（不提交、不上传真实资产与版权截图）");
                }

                if (TryGetBool(e2e, "updateGolden") == true)
                {
                    lines.Add("- **模式**：显式金图基线刷新（`--update-golden`）");
                }

                if (TryGetString(e2e, "contactSheet") == "contact-sheet.png")
                    lines.Add("- **本地拼图**：`contact-sheet.png`（相对于本次运行产物目录）");

                lines.Add(string.Empty);

                var scenarios = GetArrayElements(e2e, "scenarios");
                var gameplayPassed = 0;
                var presentationPassed = 0;
                foreach (var sc in scenarios)
                {
                    if (!string.Equals(TryGetString(sc, "status"), "passed", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var vm = TryGetString(sc, "verificationMode");
                    if (string.Equals(vm, "presentation", StringComparison.Ordinal))
                    {
                        presentationPassed++;
                    }
                    else if (string.Equals(vm, "gameplay", StringComparison.Ordinal) && TryGetBool(sc, "gameplayEligible") == true &&
                             TryGetBool(sc, "containsPresentation") != true && TryGetBool(sc, "scopeComplete") != false)
                    {
                        gameplayPassed++;
                    }
                }

                lines.Add($"- 玩法流程通过：{gameplayPassed}；表现检查通过：{presentationPassed}（原始测试计数保持不变）");

                foreach (var sc in scenarios)
                {
                    foreach (var phaseScope in GetArrayElements(sc, "verificationScopes"))
                    {
                        foreach (var sessionScope in GetArrayElements(phaseScope, "sessions"))
                        {
                            if (!string.Equals(TryGetString(sessionScope, "Mode"), "presentation", StringComparison.Ordinal))
                            {
                                continue;
                            }

                            var maxUpdates = TryGetInt(sessionScope, "MaxUpdates");
                            if (maxUpdates is null)
                            {
                                continue;
                            }

                            var setupSource = TryGetString(sessionScope, "SetupSource");
                            if (setupSource is not ("native-template-authored-empty-context" or "setup-json" or "template" or "legacy-visual-demo")) setupSource = "未知";
                            var commandSource = TryGetString(sessionScope, "CommandSource");
                            if (commandSource is not ("handwritten" or "solver" or "direct-visual-spec")) commandSource = "未知";
                            var endCond = TryGetString(sessionScope, "EndCondition");
                            if (endCond is not ("sequence" or "battle" or "visual-demo")) endCond = "未知";
                            var actualEnd = TryGetString(sessionScope, "ActualEnd");
                            if (actualEnd is not ("in-progress" or "sequence-complete" or "battle-complete")) actualEnd = "未知";
                            var stepMs = TryGetDouble(sessionScope, "StepMilliseconds")?.ToString("0.###", CultureInfo.InvariantCulture) ?? "0";
                            var maxReplay = TryGetInt(sessionScope, "MaxReplayTransitions")?.ToString(CultureInfo.InvariantCulture) ?? "0";
                            lines.Add($"- **表现序列范围**：Setup `{setupSource}`；指令来源声明 `{commandSource}`；请求终点 `{endCond}`，实际 `{actualEnd}`；表现时钟步长 `{stepMs}ms`，最多 `{maxUpdates}` 次更新，离线校验最多 `{maxReplay}` 次推进。以上是该表现序列的局部上限，不是玩法整战时限。");
                        }
                    }
                }

                lines.Add("| 场景 | 验证范围 | 探针断言 | 金图比对 | 耗时 | 关键帧数 |");
                lines.Add("| :--- | :--- | :---: | :---: | ---: | ---: |");
                foreach (var sc in scenarios)
                {
                    var scName = Identifier(TryGetString(sc, "scenario"));
                    var probeMark = TryGetBool(sc, "probePassed") == true ? "PASS" : "FAIL";
                    var frames = GetArrayElements(sc, "frames");
                    var maxDiff = 0.0;
                    var tol = 1.0;
                    var anyFrameFail = false;
                    foreach (var fr in frames)
                    {
                        var d = TryGetDouble(fr, "diffPercent") ?? 0.0;
                        if (d > maxDiff)
                        {
                            maxDiff = d;
                        }

                        var t = TryGetDouble(fr, "tolerancePercent");
                        if (t is not null)
                        {
                            tol = t.Value;
                        }

                        if (TryGetString(fr, "status") is not ("passed" or "updated")) anyFrameFail = true;
                    }

                    var maxDiffStr = maxDiff.ToString("0.###", CultureInfo.InvariantCulture);
                    var tolStr = tol.ToString("0.###", CultureInfo.InvariantCulture);
                    var goldMark = frames.Count == 0 ? "未记录" : anyFrameFail
                        ? $"FAIL (max `{maxDiffStr}%` / `≤ {tolStr}%`)"
                        : $"PASS (max `{maxDiffStr}%` / `≤ {tolStr}%`)";

                    var scope = TryGetString(sc, "verificationMode") switch
                    {
                        "presentation" => "表现验证，未走真实流程",
                        _ when TryGetBool(sc, "containsPresentation") == true => "混合验证；包含表现验证，未走真实流程；不计玩法流程通过",
                        "gameplay" => "玩法流程验证",
                        _ => "混合或未声明范围，不计玩法流程通过",
                    };
                    if (TryGetBool(sc, "scopeComplete") == false) scope += "（仅已取得的阶段证据，整体未完成）";
                    lines.Add($"| `{scName}` | {scope} | {probeMark} | {goldMark} | `{FormatDuration(Duration(sc))}` | {frames.Count} |");
                }

                lines.Add(string.Empty);
                lines.Add("| 场景 / 帧 | 状态 | Diff % / 容差 | 实际图 SHA-256 | 金图 SHA-256 | 差异图 |");
                lines.Add("| :--- | :---: | :---: | :--- | :--- | :--- |");
                foreach (var sc in scenarios)
                {
                    var scName = Identifier(TryGetString(sc, "scenario"));
                    foreach (var fr in GetArrayElements(sc, "frames"))
                    {
                        var frameName = Identifier(TryGetString(fr, "frameName"));
                        var status = TryGetString(fr, "status");
                        var fStatus = status is "passed" or "failed" or "updated" ? status.ToUpperInvariant() : "UNKNOWN";
                        var diffPct = (TryGetDouble(fr, "diffPercent") ?? 0.0).ToString("0.###", CultureInfo.InvariantCulture);
                        var tolPct = (TryGetDouble(fr, "tolerancePercent") ?? 0.0).ToString("0.###", CultureInfo.InvariantCulture);
                        var aSha = FrameHash(TryGetString(fr, "actualSha256"));
                        var gSha = FrameHash(TryGetString(fr, "goldenSha256"));
                        var diff = $"diffs/{scName}/{frameName}-diff.png";
                        var diffCol = scName != "未知" && frameName != "未知" && TryGetString(fr, "diffPath") == diff ? $"`{diff}`" : "-";
                        lines.Add($"| `{scName}/{frameName}` | {fStatus} | `{diffPct}% / ≤ {tolPct}%` | {aSha} | {gSha} | {diffCol} |");
                    }
                }
            }

            if (string.Equals(format, "pr-comment", StringComparison.OrdinalIgnoreCase))
            {
                lines.Add(string.Empty);
                lines.Add("- **人工 5 分钟审阅清单**：[ ] 打开本地 `contact-sheet.png` 核对画面无花屏/错位/字体缺字；[ ] 抽查变更相关场景原图与探针 JSON。");
            }
        }
        else if (string.Equals(format, "pr-comment", StringComparison.OrdinalIgnoreCase))
        {
            lines.Add(string.Empty);
            lines.Add("#### GPU 端到端 / 截图对比");
            lines.Add("- 本次报告未包含本地 GPU 端到端产物（如需实机证据，请运行 `make e2e`）。");
        }

        return string.Join("\n", lines) + "\n";
    }

    internal static XmlNamespaceManager TrxNamespaces(XmlDocument doc)
    {
        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("t", TrxNamespace);
        return ns;
    }

    private static string CollapseNewlines(string text)
    {
        var sb = new StringBuilder(text.Length);
        var prevSpace = false;
        foreach (var ch in text)
        {
            if (ch is '\r' or '\n')
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }

        return sb.ToString();
    }

    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    private static string? TryGetString(JsonElement obj, string name)
    {
        if (!TryGetProperty(obj, name, out var prop))
        {
            return null;
        }

        return prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
    }

    private static int? TryGetInt(JsonElement obj, string name)
    {
        if (!TryGetProperty(obj, name, out var prop))
        {
            return null;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val))
        {
            return val;
        }

        return null;
    }

    private static double? TryGetDouble(JsonElement obj, string name)
    {
        if (!TryGetProperty(obj, name, out var prop))
        {
            return null;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var val))
        {
            return val;
        }

        return null;
    }

    private static bool? TryGetBool(JsonElement obj, string name)
    {
        if (!TryGetProperty(obj, name, out var prop))
        {
            return null;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    private static List<JsonElement> GetArrayElements(JsonElement obj, string name)
    {
        var result = new List<JsonElement>();
        if (TryGetProperty(obj, name, out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                result.Add(item);
            }
        }

        return result;
    }
}
