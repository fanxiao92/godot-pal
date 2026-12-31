using System.Text.Json;
using Pal.Build.Commands;

namespace Pal.Build.Testing;

internal sealed record CiReplayedJob(Guid RunId, bool TestFailure, double CommandSec, string[] Executed, string[] Unverified);

// Reuse the exact project and row checks for offline diagnosis, without issuing an Actions receipt.
internal class CiBatchReplay(CiBatchIdentity identity, IReadOnlyDictionary<string, string[]?>? checkoutSuites = null)
{
    private protected sealed record Project(CiCollectionKey Key, JsonElement Cases, CiCollectionProof? Proof, CiGateError? Error);
    private protected readonly Dictionary<string, Project> projects = new(StringComparer.Ordinal);
    private protected readonly Dictionary<string, CiDeclaredRows> declared = new(StringComparer.Ordinal);
    private readonly HashSet<string> digests = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> testRuns = [];
    private protected JsonElement preflight;
    private protected readonly Dictionary<string, CiReplayedJob> jobs = new(StringComparer.Ordinal);

    internal void Replay(string directory, string job, Guid runId, JsonElement summary, bool failed, CancellationToken token,
        TrxTimingReport? timings = null, bool shadowOnly = false, bool allowSupersetScope = false, VerificationPlan? expectedScope = null)
    {
        var verification = summary.GetProperty("verification");
        if (jobs.ContainsKey(job) || !CiJobBinding.Jobs.Contains(job) || summary.GetProperty("command").GetString() != $"ci {job}" ||
            verification.GetProperty("testedCommit").GetString() != identity.TestedCommit || verification.GetProperty("runId").GetGuid() != runId)
            throw new CiGateFailure("Duplicate or mismatched CI job.");
        var batch = new List<Project>();
        var pending = new HashSet<string>(digests, digests.Comparer);
        var pendingRuns = new HashSet<Guid>(testRuns);
        ReportCommandModule.ReadBoundResults(directory, summary, verification, timings, onCheckedTrx: (id, step, document) =>
        {
            token.ThrowIfCancellationRequested();
            var digest = step.GetProperty("trxSha256").GetString()!;
            // Redacting the same original twice does not create a second independent result.
            var original = step.TryGetProperty("originalTrxSha256", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
            if (!pending.Add(digest) || ShadowIdentity.Digest(original) && !pending.Comparer.Equals(original, digest) && !pending.Add(original!))
                throw new CiGateFailure("Reused TRX across checks.");
            // Each physical check launches its own VSTest session. Changed XML bytes cannot
            // make the same session independent, even across different Actions jobs.
            if (Guid.TryParse(document.DocumentElement?.GetAttribute("id"), out var session) &&
                session != Guid.Empty && !pendingRuns.Add(session))
                throw new CiGateFailure("Reused TRX session across checks.");
            var key = new CiCollectionKey(identity, job, runId, id, digest);
            var cases = step.GetProperty("cases");
            try
            {
                batch.Add(new(key, cases, CiCollectionProof.Read(key, step, document), null));
            }
            catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or JsonException)
            {
                // Keep the replayed outcomes, not a partial row mapping. Strict verification rejects this project below.
                batch.Add(new(key, cases, null, ex is CiGateFailure failure ? failure.Code : CiGateError.AmbiguousRow));
            }
        }, expectTestFailure: failed, allowSupersetScope: allowSupersetScope, expectedScope: expectedScope);

        // Nothing is committed until the final project, process sequence and job totals agree.
        if (job == "dotnet" && verification.TryGetProperty("declaredRows", out var declarations))
        {
            var items = declarations.Deserialize<CiDeclaredRows[]>(JsonSerializerOptions.Web);
            // Only the shadow report can retain an ordered subset. In trusted cross-version superset replay,
            // PRs that add a new test project may include extra checks beyond main's FullTestChecks,
            // while still proving every baseline check in main.
            var present = items?.Select(item => item?.Check).ToHashSet(StringComparer.Ordinal);
            var known = VerificationPlan.FullTestChecks.ToHashSet(StringComparer.Ordinal);
            bool validDeclarations;
            if (items == null || !JsonElement.DeepEquals(declarations, JsonSerializer.SerializeToElement(items, JsonSerializerOptions.Web)))
            {
                validDeclarations = false;
            }
            else if (allowSupersetScope && !shadowOnly)
            {
                var checks = items.Select(item => item?.Check ?? "").ToArray();
                validDeclarations = checks.Distinct(StringComparer.Ordinal).Count() == checks.Length &&
                    known.All(k => present!.Contains(k)) &&
                    items.All(item => known.Contains(item.Check) ? item.ValidRows() : item.ValidSupersetExtraRows());
            }
            else
            {
                var required = VerificationPlan.FullTestChecks.Where(check => !shadowOnly || present?.Contains(check) == true);
                validDeclarations = required.SequenceEqual(items.Select(item => item?.Check)) &&
                    items.All(item => item.ValidRows());
            }
            if (!validDeclarations)
                throw new CiGateFailure("Invalid solution declarations.", CiGateError.MissingCollectionProof);
            foreach (var item in items!) declared.Add(item.Check, item);
        }
        if (job == "preflight") preflight = verification;
        foreach (var project in batch) projects.Add(project.Key.Check, project);
        digests.UnionWith(pending);
        testRuns.UnionWith(pendingRuns);
        jobs.Add(job, new(runId, failed, summary.GetProperty("durationSec").GetDouble(),
            verification.GetProperty("executed").EnumerateArray().Select(s => s.GetProperty("id").GetString()!).ToArray(),
            verification.GetProperty("unverified").EnumerateArray().Select(s => s.GetString()!).ToArray()));
    }

    internal void RequireComplete(string job, string check)
    {
        if (!projects.TryGetValue(check, out var project) || project.Key.Job != job || project.Key.Identity != identity)
            throw new CiGateFailure("No bound project.", CiGateError.MissingCollectionProof);
        if (project.Error is { } error) throw new CiGateFailure("Invalid project rows.", error);
        var isGame = check.StartsWith("game:", StringComparison.Ordinal);
        var declarationKey = isGame ? "game:*" : check;
        if (!declared.TryGetValue(declarationKey, out var inventory) || !inventory.Complete)
            throw new CiGateFailure("Missing or unresolved declaration.", CiGateError.MissingCollectionProof);

        if (!isGame || check == "game:*")
        {
            var expected = new CiExpectedSet(check, inventory.Rows.Select(r => new CiExpectedRow(r.Key(check), r.PlatformException,
                GameParameters: check == "game:*" ? r.Parameterized : null)).ToArray());
            CiCollectionProof.RequireComplete(project.Key, project.Cases, new(identity, check, [expected]), project.Proof);
            if (check == "game:*")
            {
                var known = inventory.Rows.ToDictionary(r => r.Key(check), StringComparer.Ordinal);
                if (project.Proof!.Rows.Any(row => GameLabels(row, known[row.RowKey]) == null))
                    throw new CiGateFailure("Game suite categories disagree with the declaration or checkout.", CiGateError.CollectionMismatch);
            }
            return;
        }

        // Targeted L2 Game execution: prove every requested business set / Category_ set independently,
        // including deduplicated overlap membership, zero-case rejection, and Game suite label integrity.
        var tokens = check[5..].Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
            throw new CiGateFailure("Empty targeted Game regression set.", CiGateError.CollectionMismatch);

        var knownDeclarations = inventory.Rows.ToDictionary(r => r.Key(check), StringComparer.Ordinal);
        var declaredTypes = inventory.Rows.Select(r => r.Type).ToHashSet(StringComparer.Ordinal);
        var expectedSets = new List<CiExpectedSet>(tokens.Length);
        var setClassMap = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var categoryTokens = new List<string>();

        foreach (var token in tokens)
        {
            IEnumerable<CiDeclaration> matched;
            if (token.StartsWith("Category_", StringComparison.Ordinal) && token.Length > 9)
            {
                var category = token[9..];
                categoryTokens.Add(token);
                matched = inventory.Rows.Where(r => r.Categories.Contains(category, StringComparer.OrdinalIgnoreCase));
            }
            else if (GameRegressionSets.HasGameClasses(token))
            {
                var types = GameRegressionSets.Expand([token]).GameClasses.ToHashSet(StringComparer.Ordinal);
                if (types.Except(declaredTypes).Any())
                    throw new CiGateFailure("Missing declared Game suite for targeted regression set.", CiGateError.MissingCollectionProof);
                setClassMap[token] = types;
                matched = inventory.Rows.Where(r => types.Contains(r.Type));
            }
            else
            {
                categoryTokens.Add(token);
                matched = inventory.Rows.Where(r => r.Categories.Contains(token, StringComparer.OrdinalIgnoreCase));
            }
            expectedSets.Add(new CiExpectedSet(token, matched.Select(r =>
                new CiExpectedRow(r.Key(check), r.PlatformException, GameParameters: r.Parameterized)).ToArray()));
        }

        var assignedRows = new List<CiActualRow>(project.Proof!.Rows.Count);
        foreach (var row in project.Proof.Rows)
        {
            if (!knownDeclarations.TryGetValue(row.RowKey, out var declaration) || GameLabels(row, declaration) is not { } labels)
                throw new CiGateFailure("Game suite categories disagree with the declaration or checkout.", CiGateError.CollectionMismatch);
            var memberships = new List<string>();
            foreach (var (setId, types) in setClassMap)
                if (types.Contains(row.Type)) memberships.Add(setId);
            foreach (var catToken in categoryTokens)
            {
                var catName = catToken.StartsWith("Category_", StringComparison.Ordinal) ? catToken[9..] : catToken;
                if (labels.Contains(catName, StringComparer.OrdinalIgnoreCase)) memberships.Add(catToken);
            }
            assignedRows.Add(row with { SetIds = memberships });
        }

        var targetedProof = project.Proof with { Rows = assignedRows };
        CiCollectionProof.RequireComplete(project.Key, project.Cases, new(identity, check, expectedSets), targetedProof);
    }

    // Offline replay can disprove a label but cannot attest to the checkout. PR aggregation always
    // requires the independently indexed suite, including when the adapter omitted TestCategory.
    private protected string[]? GameLabels(CiActualRow row, CiDeclaration declaration)
    {
        var labels = declaration.Categories;
        if (labels.Length == 0 || labels.Contains("E2E") || labels.Contains("RealAssets") ||
            row.Categories is { } reported && !labels.SequenceEqual(reported.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            return null;
        if (checkoutSuites == null) return labels;
        return checkoutSuites.TryGetValue(row.Type, out var source) && source != null &&
            source.SequenceEqual(labels, StringComparer.Ordinal) ? source : null;
    }

    internal string OfflineSummary()
    {
        var kind = identity is CiMainIdentity ? "push main" : "pull_request";
        var lines = new List<string>
        {
            $"#### 离线批次核对 · {kind} · `{identity.ActionsRunId}/{identity.Attempt}`",
            $"- 计划指纹：`{identity.PlanSha256}`。仅核对输入内容，未认证来源、最新提交或 Actions 终态，不能放行或解除停合。",
        };
        foreach (var job in CiJobBinding.Jobs)
        {
            if (!jobs.ContainsKey(job))
            {
                lines.Add($"- `{job}`：未取得可核对的成功分项。");
                continue;
            }
            var problems = new List<string>();
            foreach (var check in VerificationPlan.ForScope($"ci {job}", null).Required.Where(VerificationPlan.RequiresTrx))
            {
                try { RequireComplete(job, check); }
                catch (CiGateFailure error) { problems.Add($"`{check}: {error.Code}`"); }
            }
            lines.Add($"- `{job}`：" + (problems.Count == 0 ? "分项内容一致。" : "未验证：" + string.Join("、", problems)));
        }
        return "\n" + string.Join("\n", lines) + "\n";
    }
}

// Only a verified PR plan can be projected; main pushes have no shadow candidate.
internal sealed class CiPrEvidence(CiGatePlan plan, bool verifyCheckoutSuites = true) : CiBatchReplay(plan.Identity,
    verifyCheckoutSuites ? plan.Plan.Changes?.PublicSuiteCategories ?? new Dictionary<string, string[]?>(StringComparer.Ordinal) : null)
{
    internal ShadowReport Compare(
        IReadOnlyList<string> diagnostics,
        IReadOnlyList<ShadowEvidence>? evidence = null,
        ShadowSourceLookup? sources = null,
        ShadowTiming? timing = null,
        IReadOnlyDictionary<string, ShadowBoundary>? trustedBoundaries = null)
    {
        var stage = ShadowPlanningStage.Plan;
        ShadowReport Failed(ShadowIdentity? identity = null) =>
            ShadowReport.PlanFailed(identity, stage, diagnostics: diagnostics, replayedJobs: jobs);
        try
        {
            if (preflight.ValueKind != JsonValueKind.Object || !preflight.TryGetProperty("shadowPlan", out var source))
                return Failed();
            var stamp = source.Deserialize<ShadowPlanStamp>(JsonSerializerOptions.Web);
            if (stamp == null || !JsonElement.DeepEquals(source, JsonSerializer.SerializeToElement(stamp, JsonSerializerOptions.Web)))
                return Failed();
            if (stamp.FailedStage != null)
            {
                stage = Enum.TryParse<ShadowPlanningStage>(stamp.FailedStage, out var failure) && Enum.IsDefined(failure)
                    ? failure : ShadowPlanningStage.Unknown;
                return Failed();
            }
            stage = ShadowPlanningStage.Fingerprint;
            var identity = plan.Identity;
            if (plan.Plan.BaseCommit == null || !ShadowIdentity.Digest(stamp.CandidateSha256) ||
                !ShadowIdentity.Digest(identity.HeadCommit, 40)) return Failed();
            var planned = new ShadowIdentity(plan.Plan.BaseCommit, identity.HeadCommit, identity.TestedCommit,
                identity.ActionsRunId, checked((int)identity.Attempt), plan.Plan.Version, stamp.CandidateSha256!);
            var candidate = ShadowCandidate.FromFullPlan(plan.Plan);
            if (stamp.Level != candidate.Plan.Level || stamp.CandidateSha256 != candidate.Fingerprint())
                return Failed(planned);
            if (trustedBoundaries is { Count: > 0 })
            {
                candidate = candidate with
                {
                    Modules = candidate.Modules.Select(m => trustedBoundaries.TryGetValue(m.Id, out var b) ? m with { Boundary = b } : m).ToArray(),
                };
                planned = planned with { PlanSha256 = candidate.Fingerprint() };
            }
            stage = ShadowPlanningStage.SetExpansion;
            var sets = new List<ShadowSet>();
            var rows = new List<ShadowRow>();
            foreach (var check in VerificationPlan.FullTestChecks)
                ProjectRows(check, candidate, sets, rows);
            // A sibling job cannot discharge an absent runner's preflight or resource lint obligations.
            var executed = jobs.Values.SelectMany(j => j.Executed).Distinct(StringComparer.Ordinal).ToArray();
            var absent = CiJobBinding.Jobs.Where(job => !jobs.ContainsKey(job)).ToArray();
            var missing = plan.Plan.Required.Except(executed).Union(jobs.Values.SelectMany(j => j.Unverified))
                .Union(absent.SelectMany(job => VerificationPlan.ForScope($"ci {job}", null).Required)).ToArray();
            var complete = absent.Length == 0 && !plan.Plan.Required.Except(executed).Any();
            var state = !complete ? ShadowRunState.Incomplete : jobs.Values.Any(j => j.TestFailure) ? ShadowRunState.TestFailures :
                diagnostics.Count != 0 ? ShadowRunState.Incomplete : ShadowRunState.Passed;
            // The verified preflight stamp is the only source of the candidate digest. Each replay already matched
            // this exact PR identity, including the independent full-plan hash and Actions attempt.
            var actual = new ShadowRun(planned, complete ? ShadowRange.FullCi : ShadowRange.Partial, state,
                identity.FullReason == "ci:full" ? [ShadowReason.ShadowFullCi, ShadowReason.ForcedFull] : [ShadowReason.ShadowFullCi],
                plan.Plan.Required, executed, new Dictionary<string, ShadowReason>(), missing, sets.ToArray(), rows.ToArray(),
                timing ?? new("", null, null, null, new Dictionary<string, double?>()))
            {
                Diagnostics = diagnostics, BaseTip = identity.BaseCommit, FullPlanSha256 = identity.PlanSha256,
                Escalations = plan.Plan.EscalationReasons, ReplayedJobs = jobs,
                UnadmittedModules = plan.Plan.Changes?.UnadmittedModules ?? [],
            };
            return ShadowComparison.Compare(planned, candidate, actual, evidence ?? [], sources);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return Failed();
        }
    }

    private void ProjectRows(string check, ShadowCandidate candidate, List<ShadowSet> sets, List<ShadowRow> rows)
    {
        declared.TryGetValue(check, out var inventory);
        projects.TryGetValue(check, out var project);
        var declarations = inventory?.Rows ?? [];
        var known = declarations.ToDictionary(r => r.Key(check), StringComparer.Ordinal);
        var coverage = inventory?.Complete == true ? ShadowCoverage.Complete : ShadowCoverage.Incomplete;
        ShadowKey Key(CiDeclaration row) => new(row.Key(check), row.Parameterized);
        sets.Add(new(check, coverage, declarations.Select(Key).ToArray(), check)
        {
            UnresolvedDeclarations = ShadowIdentity.Digest(inventory?.AssemblySha256) ? inventory?.Unresolved : null,
        });
        // A logical set belongs to the physical union encoded by the authoritative impact plan, not
        // whichever check an individual candidate selection claims. ShadowComparison verifies both directions.
        var gameCheck = check == "game:*" ? candidate.Plan.Required.SingleOrDefault(c => c.StartsWith("game:", StringComparison.Ordinal)) : null;
        var logical = gameCheck is null or "game:*" ? [] : gameCheck[5..].Split('|');
        var classes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var id in logical)
        {
            IEnumerable<CiDeclaration> expected;
            var status = coverage;
            if (id.StartsWith("Category_", StringComparison.Ordinal))
                expected = declarations.Where(r => r.Categories.Contains(id[9..], StringComparer.OrdinalIgnoreCase));
            else
            {
                var types = GameRegressionSets.Expand([id]).GameClasses.ToHashSet(StringComparer.Ordinal);
                classes.Add(id, types);
                if (types.Except(declarations.Select(r => r.Type)).Any()) status = ShadowCoverage.Incomplete;
                expected = declarations.Where(r => types.Contains(r.Type));
            }
            sets.Add(new(id, status, expected.Select(Key).ToArray(), gameCheck));
        }
        if (project == null) return;
        if (project.Proof == null)
        {
            foreach (var item in project.Cases.EnumerateArray())
                rows.Add(new("", [check], item.GetProperty("outcome").GetString() == "Failed" ?
                    ShadowOutcome.UnreliableFailure : ShadowOutcome.Unknown, item.GetProperty("durationSec").Deserialize<double?>()));
            return;
        }
        var categorySets = logical.Where(id => id.StartsWith("Category_", StringComparison.Ordinal)).ToArray();
        foreach (var row in project.Proof.Rows)
        {
            var memberships = new List<string> { check };
            var resolved = known.TryGetValue(row.RowKey, out var declaration) &&
                (check != "game:*" || declaration.Parameterized == row.GameParameters);
            foreach (var (id, types) in classes)
                if (types.Contains(row.Type)) memberships.Add(id);
            if (check == "game:*")
            {
                if (declaration == null || GameLabels(row, declaration) is not { } labels) resolved = false;
                else foreach (var id in categorySets)
                    if (labels.Contains(id[9..], StringComparer.OrdinalIgnoreCase)) memberships.Add(id);
            }
            rows.Add(new(resolved ? row.RowKey : "", memberships.ToArray(),
                !resolved && row.Outcome == ShadowOutcome.Failed ? ShadowOutcome.UnreliableFailure : row.Outcome, row.DurationSec));
        }
    }
}
