using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pal.Build.Testing;

internal enum ShadowPlanningStage { Unknown, ComparisonBase, ChangeRange, Mapping, Plan, SetExpansion, Fingerprint }

internal sealed record ShadowReport(string Json, string Markdown)
{
    private const int Limit = 24;

    public static ShadowReport PlanFailed(ShadowIdentity? planned, ShadowPlanningStage stage, ShadowRun? full = null,
        IReadOnlyList<string>? diagnostics = null, IReadOnlyDictionary<string, CiReplayedJob>? replayedJobs = null) => Render(new
    {
        status = "plan-generation-failed", stage = stage.ToString(), planned = Identity(planned), diagnostics,
        jobs = full == null ? JobDetails(replayedJobs) : null,
        actual = full == null ? null : Actual(full), review = "retain-full", comparison = "unverified",
    });

    internal static ShadowReport Create(ShadowIdentity planned, ShadowCandidate candidate, ShadowRun full,
        ShadowComparison comparison, IReadOnlyList<ShadowEvidence> evidence, ShadowSourceLookup? sources)
    {
        var plan = candidate.Plan;
        var actual = full.Rows.SelectMany(row => row.Sets.Distinct().Select(set => (set, row))).ToLookup(pair => pair.set, pair => pair.row);
        var selected = candidate.Selections.Select(s => s.Set).ToHashSet(StringComparer.Ordinal);
        var failures = comparison.Miss.Select(row => (row, kind: "possible-miss"))
            .Concat(comparison.Hit.Select(row => (row, kind: "hit")))
            .Concat(comparison.Unknown.Select(row => (row, kind: "unverified")));
        var timing = full.Timing;
        var modules = candidate.Modules.Select(m => ShadowAdmission.Evaluate(m, candidate, full, comparison, evidence, sources)).ToArray();
        return Render(new
        {
            status = comparison.Complete ? "compared" : "unverified", policy = "observe-only-retain-full",
            planned = Identity(planned), bound = comparison.Bound, gaps = comparison.Gaps.Order(StringComparer.Ordinal),
            candidate = new
            {
                baseCommit = Source(plan.BaseCommit, 40), planVersion = plan.Version, planSha256 = comparison.Fingerprint,
                level = Id(plan.Level), reasons = Reasons(candidate.Reasons), mapVersion = plan.Changes?.MapVersion,
                changed = plan.Changes?.ChangedFiles.Count, unmatched = plan.Changes?.UnmatchedFiles.Count,
                hits = Ids(plan.Changes?.FileDecisions.SelectMany(d => d.Rules).Distinct() ?? []),
                modules = Ids(candidate.Modules.Select(m => m.Id)), required = Ids(plan.Required),
                proposedSkips = Ids(plan.AllowedSkips.Keys), escalationCount = plan.EscalationReasons.Length,
                escalations = plan.EscalationReasons.Select(Id), selectionReason = plan.Changes == null ? null : Id(plan.Changes.Reason),
                skipReasons = plan.AllowedSkips.Select(pair => new { check = Id(pair.Key), reason = Id(pair.Value) }),
                independent = Ids(plan.Independent), selections = candidate.Selections.Select(s => new
                {
                    check = Id(s.Check), fullCheck = Id(s.FullCheck), set = Id(s.Set),
                }), selectionCount = candidate.Selections.Length,
            },
            actual = Actual(full, comparison.ExpectedChecks), unverifiedRoots = Ids(comparison.UnverifiedRoots),
            cases = new
            {
                rows = full.Rows.Length, matchedKeys = comparison.Cases.Count, candidateKeys = comparison.Selected.Count,
                unresolvedRows = full.Rows.Count(row => string.IsNullOrWhiteSpace(row.Key)),
                observedCaseSec = ObservedSeconds(full.Rows),
                index = full.Rows.Select(Row), unverified = KeyIndex(full.Rows.Where(r => !comparison.Cases.ContainsKey(r.Key) ||
                    r.Outcome is not (ShadowOutcome.Passed or ShadowOutcome.Failed)).Select(r => r.Key)
                    .Union(comparison.Unknown.Select(r => r.Key))),
                proposedOmissions = comparison.Complete ? comparison.Cases.Count - comparison.Selected.Count : (int?)null,
                outcomes = full.Rows.GroupBy(r => Enum.IsDefined(r.Outcome) ? r.Outcome : ShadowOutcome.Unknown)
                    .ToDictionary(g => g.Key.ToString(), g => g.Count()),
                failedInside = comparison.Hit.Count, possibleMisses = comparison.Miss.Count, uncertainFailures = comparison.Unknown.Count,
                failures = failures.Select(f => new { keySha256 = KeyHash(f.row.Key), sets = Ids(f.row.Sets), classification = f.kind }),
            },
            setCount = full.Inventory.Length,
            sets = full.Inventory.OrderByDescending(s => selected.Contains(s.Id)).Select(set => new
            {
                set = Id(set.Id), coverage = set.Coverage.ToString(), candidate = selected.Contains(set.Id),
                expected = set.Coverage == ShadowCoverage.Complete ? set.Expected.Length : (int?)null,
                declaredKeys = set.Expected.Length, set.UnresolvedDeclarations, observed = actual[set.Id].Count(),
                unresolvedRows = actual[set.Id].Count(row => string.IsNullOrWhiteSpace(row.Key)),
                observedCaseSec = ObservedSeconds(actual[set.Id]),
                declaredCheck = set.Check == null ? null : Id(set.Check),
                index = set.Expected.Select(k => new { keySha256 = Hash(k.Id), k.Parameterized }),
                missing = KeyIndex(set.Expected.Select(k => k.Id).Except(actual[set.Id].Select(r => r.Key))),
                unexpected = KeyIndex(actual[set.Id].Select(r => r.Key).Except(set.Expected.Select(k => k.Id))),
            }),
            cost = new
            {
                group = candidate.Group.ToString(), baseline = Baseline(candidate.Group), source = Source(timing.Source),
                measuredWallSec = ShadowCost.Measured(timing.WallSec), measuredRunnerMinutes = ShadowCost.Measured(timing.RunnerMinutes),
                unionProjection = ShadowCost.Project(comparison, comparison.Selected, timing.ExtraWorkSec),
            },
            moduleCount = modules.Length, modules,
        });
    }

    private static object Actual(ShadowRun run, HashSet<string>? expected = null) => new
    {
        identity = Identity(run.Identity), level = run.Range.ToString(), state = run.State.ToString(), reasons = Reasons(run.Reasons),
        baseTip = Source(run.BaseTip, 40), fullPlanSha256 = Source(run.FullPlanSha256),
        escalations = run.Escalations.Select(Id), unadmittedModules = Ids(run.UnadmittedModules), run.Diagnostics,
        jobs = JobDetails(run.ReplayedJobs),
        canonicalRequired = expected == null ? null : Ids(expected), required = Ids(run.Required), executed = Ids(run.Executed),
        omittedRequired = expected == null ? null : Ids(expected.Except(run.Required)),
        missing = Ids((expected?.AsEnumerable() ?? run.Required).Except(run.Executed)),
        exemptionCount = run.Exemptions.Count, exemptions = run.Exemptions.Select(e => new { check = Id(e.Key), reason = e.Value.ToString() }),
        unverified = Ids(run.Unverified),
    };

    // A command duration is not a runner duration. A missing replay says nothing about whether the job started.
    private static object? JobDetails(IReadOnlyDictionary<string, CiReplayedJob>? jobs) => jobs == null ? null :
        CiJobBinding.Jobs.Select(job =>
        {
            var required = VerificationPlan.ForScope($"ci {job}", null).Required;
            var replay = jobs.GetValueOrDefault(job);
            return new
            {
                job, replayed = replay != null, runId = replay?.RunId,
                commandStatus = replay == null ? null : replay.TestFailure ? "failed" : "passed",
                commandSec = ShadowCost.Measured(replay?.CommandSec), required = Ids(required),
                executed = replay == null ? null : Ids(replay.Executed), unverified = Ids(replay?.Unverified ?? required),
            };
        });

    private static object? Identity(ShadowIdentity? identity) => identity == null ? null : new
    {
        baseCommit = Source(identity.BaseCommit, 40), prHead = Source(identity.PrHead, 40), testedCommit = Source(identity.TestedCommit, 40),
        identity.RunId, identity.Attempt, identity.PlanVersion, planSha256 = Source(identity.PlanSha256),
    };

    // UTC 2026-12-08..23, successful first attempts only; see docs/research/ci-timing-baseline.md.
    private static object? Baseline(ShadowGroup group) => group switch
    {
        ShadowGroup.Ordinary => new { n = 2, p50WallSec = 956, p90WallSec = 1036 },
        ShadowGroup.Documentation => new { n = 1, p50WallSec = 831, p90WallSec = 831 },
        ShadowGroup.HighRisk => new { n = 3, p50WallSec = 1045, p90WallSec = 1051 },
        _ => null,
    };

    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    internal static string? Source(string? value, int length = 64) => ShadowIdentity.Digest(value, length) ? value : null;
    internal static string Id(string value)
    {
        if (value.Length is > 0 and <= 64)
        {
            var token = value.StartsWith("game:", StringComparison.Ordinal) ? value[5..] : value;
            if (token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '*' or '|')) return value;
        }
        return "sha256:" + Hash(value);
    }
    internal static object Ids(IEnumerable<string> ids) => new { count = ids.Count(), items = ids.Select(Id) };
    private static IEnumerable<string> Reasons(ShadowReason[] reasons) => reasons.Select(r => r.ToString());
    private static string? KeyHash(string key) => string.IsNullOrWhiteSpace(key) ? null : Hash(key);
    internal static object KeyIndex(IEnumerable<string> keys) => new { count = keys.Count(), keySha256 = keys.Select(KeyHash) };
    internal static double? ObservedSeconds(IEnumerable<ShadowRow> rows)
    {
        double? total = null;
        foreach (var row in rows)
        {
            if (ShadowCost.Measured(row.DurationSec) is not { } seconds) return null;
            total = (total ?? 0) + seconds;
        }
        return ShadowCost.Measured(total);
    }
    internal static object Row(ShadowRow row) => new
    {
        keySha256 = KeyHash(row.Key), sets = Ids(row.Sets), outcome = row.Outcome.ToString(), durationSec = ShadowCost.Measured(row.DurationSec),
    };

    private static ShadowReport Render(object model)
    {
        var root = JsonSerializer.SerializeToElement(model, JsonSerializerOptions.Web);
        var json = root.GetRawText() + "\n";
        var lines = new StringBuilder("### 影子对照 · 仅记录证据，仍执行原完整 CI\n\n");
        lines.AppendLine($"摘要最多展示 {Limit} 个集合和模块；完整脱敏索引见 `ci-shadow.json`（SHA-256 `{Hash(json)}`）。\n");
        lines.AppendLine("本报告不是门禁。jobs 仅记录分项命令回放，commandSec 不含排队和环境准备；未取得回放不代表未启动。\n");
        lines.AppendLine("unresolvedDeclarations 是未解析的方法数，unresolvedRows 是未匹配的实跑行数。\n");
        lines.AppendLine("observedCaseSec 仅累计已回放行，matchedCaseSec 仅累计模块内已匹配行；都可能不完整，模块间不可相加。墙钟、Runner 与估算分列，null 表示未知。\n");
        foreach (var section in root.EnumerateObject())
        {
            var title = section.Name switch
            {
                "candidate" => "候选计划", "actual" => "全量实跑", "cases" => "逐例对照与反例", "sets" => "集合覆盖",
                "cost" => "分组基线与成本", "modules" => "各模块准入依据与缺口", _ => null,
            };
            if (title != null) lines.AppendLine($"\n#### {title}（{section.Name}）\n");
            if (section.Value.ValueKind == JsonValueKind.Array && title != null)
            {
                foreach (var item in section.Value.EnumerateArray().Take(Limit)) Fields(item);
                if (section.Value.GetArrayLength() == 0) lines.AppendLine("- `[]`");
            }
            else if (title != null && section.Value.ValueKind == JsonValueKind.Object) Fields(section.Value);
            else Field(section);
        }
        return new(json, lines.ToString());

        void Field(JsonProperty field)
        {
            var preview = JsonSerializer.Serialize(Preview(field.Value));
            lines.AppendLine($"- {field.Name}: `{preview}`");
        }

        void Fields(JsonElement item)
        {
            foreach (var field in item.EnumerateObject()) Field(field);
            lines.AppendLine();
        }
    }

    private static object Preview(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array when value.GetArrayLength() > 5 => new
        {
            count = value.GetArrayLength(), sample = value.EnumerateArray().Take(5).Select(Preview),
        },
        JsonValueKind.Array => value.EnumerateArray().Select(Preview),
        JsonValueKind.Object => value.EnumerateObject().ToDictionary(p => p.Name, p => Preview(p.Value)),
        _ => value,
    };
}
