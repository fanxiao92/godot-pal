using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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

    public static TrxSummary ReadTrxSummary(string trxPath) => ReadTrxSummary(trxPath, null);

    internal static TrxSummary ReadTrxSummary(string trxPath, VerificationStep? evidence, TrxTimingReport? timings = null, bool requireCases = false)
    {
        var (doc, ns) = OpenTrxDocument(trxPath);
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
            var runError = doc.SelectNodes("//t:ResultSummary/t:RunInfos/t:RunInfo", ns)!.OfType<XmlElement>()
                .Any(info => IsTrxFailureOutcome(info.GetAttribute("outcome")));
            if (runError || passed <= 0 || executed != passed || total != cases.Length ||
                cases.Count(c => c.Outcome == "Passed") != passed || cases.Any(c => c.Outcome is not ("Passed" or "NotExecuted")))
            {
                outcome = "IncompleteOrContradictory";
            }
        }

        return new TrxSummary(total, passed, (int)Math.Min(int.MaxValue, failed), skipped, outcome);
    }

    public static IReadOnlyList<TrxFailure> ReadTrxFailures(string trxPath) => ReadTrxFailures(trxPath, null);

    internal static IReadOnlyList<TrxFailure> ReadTrxFailures(string trxPath, TrxTimingReport? timings)
    {
        if (!File.Exists(trxPath))
        {
            return Array.Empty<TrxFailure>();
        }

        var (doc, ns) = OpenTrxDocument(trxPath);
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

    public static void ConvertTrxToJunit(string trxPath, string junitPath)
    {
        var (trxDoc, ns) = OpenTrxDocument(trxPath);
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

    public static string FormatMarkdownReport(
        IReadOnlyList<JsonElement> summaries,
        string commitSha = "",
        string format = "pr-comment",
        IReadOnlyList<TrxFailure>? trxFailures = null)
    {
        var lines = new List<string>();
        static string ReportStatus(JsonElement summary)
        {
            var status = TryGetString(summary, "status") ?? "error";
            return status == "passed" && summary.TryGetProperty("testScope", out var scope) && scope.GetProperty("filtered").GetBoolean()
                ? "filtered" : status;
        }

        var states = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var runs = new List<JsonElement>();
        var containsPresentation = false;
        var totalDuration = 0.0;

        foreach (var s in summaries)
        {
            states.Add(ReportStatus(s));
            if (s.TryGetProperty("verification", out var run)) runs.Add(run);

            totalDuration += TryGetDouble(s, "durationSec") ?? 0.0;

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

        var badge = states.Any(s => s is not ("passed" or "no-tests" or "preview" or "filtered")) ? "FAIL"
            : states.Count != 1 ? "UNVERIFIED"
            : states.Contains("passed") ? "PASS" : states.Single().ToUpperInvariant();
        if (runs.Count > 0)
        {
            var commits = runs.Select(run => TryGetString(run, "testedCommit")).Distinct().ToArray();
            commitSha = string.Join(", ", commits);
            if (badge == "PASS" && (runs.Count != summaries.Count || commits.Length != 1 || string.IsNullOrEmpty(commits[0])))
                badge = "UNVERIFIED";
        }
        var header = string.Equals(format, "summary", StringComparison.OrdinalIgnoreCase)
            ? "### 验证摘要（Pal.Build）"
            : "### 验证证据（Pal.Build report）";
        lines.Add(header);
        lines.Add(string.Empty);
        if (!string.IsNullOrWhiteSpace(commitSha))
        {
            lines.Add($"- **提交**：`{commitSha}`");
        }

        lines.Add($"- **结论**：{badge}（总耗时 `{Math.Round(totalDuration, 1).ToString("0.#", CultureInfo.InvariantCulture)}s`）");
        foreach (var run in runs)
        {
            var plan = run.GetProperty("plan");
            static string List(IEnumerable<string?> ids) => string.Join(", ", ids.Select(id => $"`{id}`").DefaultIfEmpty("无"));
            lines.Add($"- **计划**：{plan.GetProperty("level")} / `{plan.GetProperty("scope")}` / `{run.GetProperty("runId")}`");
            lines.Add("- **必跑**：" + List(plan.GetProperty("required").EnumerateArray().Select(id => id.GetString())));
            lines.Add("- **实跑**：" + List(run.GetProperty("executed").EnumerateArray().Select(s => $"{s.GetProperty("id")}:{s.GetProperty("status")}")));
            var failures = run.GetProperty("executed").EnumerateArray().SelectMany(step => step.GetProperty("cases").EnumerateArray())
                .Where(row => IsTrxFailureOutcome(row.GetProperty("outcome").GetString())).ToArray();
            if (failures.Length > 0) lines.Add("- **失败用例**：" + List(failures.Take(20).Select(row => row.GetProperty("name").GetString())));
            lines.Add("- **计划豁免**：" + List(plan.GetProperty("allowedSkips").EnumerateObject().Select(p => p.Name)));
            lines.Add("- **未验证**：" + List(run.GetProperty("unverified").EnumerateArray().Select(id => id.GetString())));
            lines.Add("- **独立验收**：" + List(plan.GetProperty("independent").EnumerateArray().Select(id => id.GetString())));
        }
        if (containsPresentation)
        {
            lines.Add("- **范围**：包含“表现验证，未走真实流程”；表现检查 PASS 不代表玩法流程通过。");
        }

        lines.Add(string.Empty);
        lines.Add("| 命令 | 状态 | 通过 | 失败 | 跳过 | 耗时 | 产物目录 |");
        lines.Add("| :--- | :---: | ---: | ---: | ---: | ---: | :--- |");

        var coverageMap = new Dictionary<string, CoverageEntry>(StringComparer.Ordinal);
        var coverageOrder = new List<string>();
        var errors = new List<string>();
        var stepRows = new List<JsonElement>();

        foreach (var s in summaries)
        {
            var command = TryGetString(s, "command") ?? string.Empty;
            if (s.TryGetProperty("testScope", out var scope))
            {
                command += $" / {scope.GetProperty("project")}";
                var categories = scope.GetProperty("categories");
                if (categories.GetArrayLength() > 0) command += " / " + string.Join(", ", categories.EnumerateArray().Select(c => c.GetString()));
                if (scope.GetProperty("includeRealAssets").GetBoolean()) command += " / +RealAssets";
                if (scope.GetProperty("filterSha256").GetString() is { } digest) command += $" / filter:{digest[..12]}";
            }
            var status = ReportStatus(s);
            var st = string.Equals(status, "passed", StringComparison.OrdinalIgnoreCase)
                ? "PASS"
                : status.ToUpperInvariant();

            var passed = 0;
            var failed = 0;
            var skipped = 0;
            if (TryGetProperty(s, "counts", out var countsEl) && countsEl.ValueKind == JsonValueKind.Object)
            {
                passed = TryGetInt(countsEl, "passed") ?? 0;
                failed = TryGetInt(countsEl, "failed") ?? 0;
                skipped = TryGetInt(countsEl, "skipped") ?? 0;
            }

            var dur = $"{Math.Round(TryGetDouble(s, "durationSec") ?? 0.0, 1).ToString("0.#", CultureInfo.InvariantCulture)}s";
            var artRaw = TryGetString(s, "artifactsDir");
            var art = !string.IsNullOrWhiteSpace(artRaw) ? $"`{artRaw}`" : "-";
            lines.Add($"| `{command}` | {st} | {passed} | {failed} | {skipped} | `{dur}` | {art} |");

            var errMsg = TryGetString(s, "errorMsg");
            if (!string.IsNullOrWhiteSpace(errMsg))
            {
                errors.Add($"- `{command}`: {errMsg}");
            }

            if (TryGetProperty(s, "steps", out var stepsArr) && stepsArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var step in stepsArr.EnumerateArray())
                {
                    stepRows.Add(step);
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
            lines.Add("| 步骤 | 通过 | 失败 | 跳过 | 耗时 |");
            lines.Add("| :--- | ---: | ---: | ---: | ---: |");
            foreach (var stRow in stepRows)
            {
                var name = TryGetString(stRow, "name") ?? string.Empty;
                var p = TryGetInt(stRow, "passed") ?? 0;
                var f = TryGetInt(stRow, "failed") ?? 0;
                var sk = TryGetInt(stRow, "skipped") ?? 0;
                var sDur = $"{Math.Round(TryGetDouble(stRow, "durationSec") ?? 0.0, 1).ToString("0.#", CultureInfo.InvariantCulture)}s";
                lines.Add($"| `{name}` | {p} | {f} | {sk} | `{sDur}` |");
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
            lines.Add("#### 失败用例（来自 TRX）");
            foreach (var f in trxFailures)
            {
                lines.Add($"- `{f.TestName}` ({f.Outcome}): {f.Message}");
            }
        }

        var e2eBlocks = new List<(JsonElement Summary, JsonElement E2E)>();
        foreach (var s in summaries)
        {
            if (TryGetProperty(s, "e2e", out var e2eEl) && e2eEl.ValueKind == JsonValueKind.Object)
            {
                e2eBlocks.Add((s, e2eEl));
            }
        }

        if (e2eBlocks.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add("#### GPU 端到端回归（本地 GPU + 金图比对）");
            foreach (var (sum, e2e) in e2eBlocks)
            {
                var cacheKey = TryGetString(e2e, "cacheKey");
                if (!string.IsNullOrWhiteSpace(cacheKey))
                {
                    lines.Add($"- **真实资源缓存键**：`{cacheKey}`（不提交、不上传真实资产与版权截图）");
                }

                if (TryGetBool(e2e, "updateGolden") == true)
                {
                    lines.Add("- **模式**：显式金图基线刷新（`--update-golden`）");
                }

                var artDir = TryGetString(sum, "artifactsDir");
                if (!string.IsNullOrWhiteSpace(artDir))
                {
                    var cs = TryGetString(e2e, "contactSheet");
                    var csSuffix = !string.IsNullOrWhiteSpace(cs) ? $"，拼图 `{cs}`" : string.Empty;
                    lines.Add($"- **本地产物目录**：`{artDir}`{csSuffix}");
                }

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
                    else if (string.Equals(vm, "gameplay", StringComparison.Ordinal) &&
                             TryGetBool(sc, "gameplayEligible") == true)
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

                            var setupSource = TryGetString(sessionScope, "SetupSource") ?? string.Empty;
                            var commandSource = TryGetString(sessionScope, "CommandSource") ?? string.Empty;
                            var endCond = TryGetString(sessionScope, "EndCondition") ?? string.Empty;
                            var actualEnd = TryGetString(sessionScope, "ActualEnd") ?? string.Empty;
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
                    var scName = TryGetString(sc, "scenario") ?? string.Empty;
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

                        if (string.Equals(TryGetString(fr, "status"), "failed", StringComparison.OrdinalIgnoreCase))
                        {
                            anyFrameFail = true;
                        }
                    }

                    var maxDiffStr = maxDiff.ToString("0.###", CultureInfo.InvariantCulture);
                    var tolStr = tol.ToString("0.###", CultureInfo.InvariantCulture);
                    var goldMark = anyFrameFail
                        ? $"FAIL (max `{maxDiffStr}%` / `≤ {tolStr}%`)"
                        : $"PASS (max `{maxDiffStr}%` / `≤ {tolStr}%`)";

                    var scope = TryGetString(sc, "scopeMeaning");
                    if (string.IsNullOrWhiteSpace(scope))
                    {
                        var vm = TryGetString(sc, "verificationMode");
                        scope = vm switch
                        {
                            "presentation" => "表现验证，未走真实流程",
                            "gameplay" => "玩法流程验证",
                            _ => "范围未声明，不计玩法流程通过",
                        };
                    }

                    var scDur = (TryGetDouble(sc, "durationSec") ?? 0.0).ToString("0.##", CultureInfo.InvariantCulture);
                    lines.Add($"| `{scName}` | {scope} | {probeMark} | {goldMark} | `{scDur}s` | {frames.Count} |");
                }

                lines.Add(string.Empty);
                lines.Add("| 场景 / 帧 | 状态 | Diff % / 容差 | 实际图 SHA-256 | 金图 SHA-256 | 差异图 |");
                lines.Add("| :--- | :---: | :---: | :--- | :--- | :--- |");
                foreach (var sc in scenarios)
                {
                    var scName = TryGetString(sc, "scenario") ?? string.Empty;
                    foreach (var fr in GetArrayElements(sc, "frames"))
                    {
                        var frameName = TryGetString(fr, "frameName") ?? string.Empty;
                        var fStatus = (TryGetString(fr, "status") ?? "unknown").ToUpperInvariant();
                        var diffPct = (TryGetDouble(fr, "diffPercent") ?? 0.0).ToString("0.###", CultureInfo.InvariantCulture);
                        var tolPct = (TryGetDouble(fr, "tolerancePercent") ?? 0.0).ToString("0.###", CultureInfo.InvariantCulture);
                        var aShaRaw = TryGetString(fr, "actualSha256");
                        var aSha = !string.IsNullOrWhiteSpace(aShaRaw)
                            ? $"`{aShaRaw[..Math.Min(16, aShaRaw.Length)]}`"
                            : "-";
                        var gShaRaw = TryGetString(fr, "goldenSha256");
                        var gSha = !string.IsNullOrWhiteSpace(gShaRaw)
                            ? $"`{gShaRaw[..Math.Min(16, gShaRaw.Length)]}`"
                            : "<missing>";
                        var diffPathRaw = TryGetString(fr, "diffPath");
                        var diffCol = !string.IsNullOrWhiteSpace(diffPathRaw) ? $"`{diffPathRaw}`" : "-";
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

    private static (XmlDocument Doc, XmlNamespaceManager Ns) OpenTrxDocument(string trxPath)
    {
        var doc = ReadSafeXmlDocument(trxPath);
        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("t", TrxNamespace);
        return (doc, ns);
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
