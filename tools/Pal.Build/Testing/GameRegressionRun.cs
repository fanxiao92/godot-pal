using System.Text.Json;
using Pal.Build.Cli;
using Pal.Build.Core;

namespace Pal.Build.Testing;

internal sealed record GameRunIdentity(Guid RunId, string TestedCommit, string Scope, string FilterSha256);

internal sealed record GameManifest(
    GameRunIdentity Run, GameRegressionSet[] Sets, GameInventory Inventory, GameRunIdentity? Reference,
    Guid? ReferenceTrxRunId, string? ReferenceTrxSha256, GameSetDifference[] Differences)
{
    public int Version => 1;
}

internal sealed class GameRegressionRun
{
    internal const string PublicFilter = "TestCategory!=RealAssets&TestCategory!=E2E";
    private const string Trx = "trx/Pal.Game.Tests.trx";
    private const string ManifestFile = "game-manifest.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly JsonDocumentOptions EvidenceJson = new() { AllowDuplicateProperties = false };
    private readonly GameRegressionSelection _selection;
    private readonly GameManifest? _full;
    private readonly string _commit;
    private readonly bool _diagnostic;
    private readonly GameReferenceFilter? _referenceFilter;
    private readonly Guid _runId = Guid.NewGuid();

    private GameRegressionRun(GameRegressionSelection selection, GameManifest? full, string commit, bool diagnostic,
        GameReferenceFilter? referenceFilter)
    {
        _selection = selection;
        _full = full;
        _commit = commit;
        _diagnostic = diagnostic;
        _referenceFilter = referenceFilter;
    }

    public static async Task<GameRegressionRun> StartAsync(PalCommandContext ctx, IReadOnlyList<string> ids,
        IReadOnlyList<string> categories, string? filter, bool exportManifest, string? compareFull,
        bool includeRealAssets, bool noBuild, CancellationToken token)
    {
        var selection = GameRegressionSets.Expand(ids);
        var diagnostic = categories.Count > 0 || !string.IsNullOrWhiteSpace(filter);
        if (exportManifest && (ids.Count != 0 || diagnostic || compareFull != null))
            throw new InvalidDataException("--export-manifest requires an unfiltered public Game run.");
        if (!exportManifest && (ids.Count == 0 || selection.Sets.Any(set => set.GameClasses.Length == 0)))
            throw new InvalidDataException("Specify Game --set IDs; Extract and BattleSolver have .NET checks only.");
        if (includeRealAssets || noBuild || categories.Any(c => c.Length == 0 ||
                !c.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-') ||
                c.Equals("RealAssets", StringComparison.OrdinalIgnoreCase) || c.Equals("E2E", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Game regression evidence requires public categories and a fresh build.");
        if (!IsContainedFilter(filter)) throw new InvalidDataException("Unbalanced additional Game filter.");

        var commit = await VerificationRun.ReadHeadAsync(ctx.RepoRoot, token).ConfigureAwait(false);
        if ((exportManifest || compareFull != null) && !await IsCleanAsync(ctx.RepoRoot, token).ConfigureAwait(false))
            throw new InvalidDataException("Full Game export and comparison require a clean checkout of the tested commit.");
        var full = compareFull == null ? null : ReadFull(Path.Combine(ctx.RepoRoot, compareFull), commit);
        var referenceFilter = diagnostic && full != null
            ? new GameReferenceFilter(ctx.RepoRoot, selection, full.Inventory, categories, filter) : null;
        return new(selection, full, commit, diagnostic, referenceFilter);
    }

    // The adapter still parses the expression. Do not allow an extra ')' or trailing escape to
    // turn an additional filter into an alternative to class selection or public-only exclusions.
    private static bool IsContainedFilter(string? filter)
    {
        var depth = 0;
        var escaped = false;
        foreach (var ch in filter ?? "")
        {
            if (escaped) escaped = false;
            else if (ch == '\\') escaped = true;
            else if (ch == '(') depth++;
            else if (ch == ')' && --depth < 0) return false;
        }
        return depth == 0 && !escaped;
    }

    private static string ClassFilter(GameRegressionSelection selection) =>
        string.Join('|', selection.GameClasses.Select(type => $"FullyQualifiedName~{type}."));

    public string? SelectFilter(string? filter)
    {
        if (_selection.Sets.Length == 0) return null;
        var classes = ClassFilter(_selection);
        return string.IsNullOrWhiteSpace(filter) ? classes : $"({classes})&({filter})";
    }

    public async Task CaptureAsync(PalCommandContext ctx, string effectiveFilter, bool completed, CancellationToken token)
    {
        var inventory = ReadCurrent(ctx);
        var issues = inventory.Issues.ToList();
        if (!completed) issues.Add("runner-failed");
        if (completed)
        {
            if (_commit != await VerificationRun.ReadHeadAsync(ctx.RepoRoot, token).ConfigureAwait(false)) issues.Add("head-changed");
            if ((_selection.Sets.Length == 0 || _full != null) && !await IsCleanAsync(ctx.RepoRoot, token).ConfigureAwait(false))
                issues.Add("checkout-changed");
        }
        var classes = _selection.GameClasses.ToHashSet(StringComparer.Ordinal);
        if (classes.Count > 0 && inventory.Cases.Any(row => !classes.Contains(row.ClassName))) issues.Add("outside-union");
        if (_full != null && (_full.Run.RunId == _runId || _full.Inventory.TrxRunId == inventory.TrxRunId ||
            _full.Inventory.TrxSha256 == inventory.TrxSha256)) issues.Add("reused-run");
        inventory = inventory with { Issues = issues.ToArray() };
        var differences = _selection.Sets.Select(set => GameRegressionEvidence.Compare(
            set, _full?.Inventory, inventory, _diagnostic, _referenceFilter)).ToArray();
        var scope = _selection.Sets.Length == 0 ? "full" : _diagnostic ? "diagnostic" : "candidate";
        var run = new GameRunIdentity(_runId, _commit, scope, VerificationOptions.FilterDigest(effectiveFilter)!);
        var manifest = new GameManifest(run, _selection.Sets, inventory,
            _full?.Run, _full?.Inventory.TrxRunId, _full?.Inventory.TrxSha256, differences);
        var path = Path.Combine(ctx.ArtifactsDir, ManifestFile);
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(manifest, Json) + "\n");
            var digest = VerificationStep.Digest(path);
            if (ctx.TestScope is { } direct)
                ctx.TestScope = direct with
                {
                    GameManifestSha256 = digest,
                    FilterSha256 = scope == "full" ? null : run.FilterSha256,
                };
            ctx.Steps.Add(Receipt(manifest, digest));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException("Cannot persist Game regression evidence.", ex);
        }
        if (!completed) return; // The caller retains the original runner failure and never retries.
        if (_diagnostic || (_selection.Sets.Length > 0 && _full == null)) ctx.SuccessStatus = "filtered";
        var requiredStatus = _diagnostic ? "filtered-match" : "matched";
        if (issues.Count != 0 || differences.Any(d => d.Actual == 0 || d.MissingClasses.Length != 0 ||
                (_full != null && d.Status != requiredStatus)))
        {
            ctx.FailureStatusOverride = "failed";
            throw new InvalidDataException("Game regression unverified; inspect game-manifest.json and retain full verification.");
        }
    }

    private static GameInventory ReadCurrent(PalCommandContext ctx)
    {
        if (ctx.TrxFiles.LastOrDefault() != Trx || ctx.TrxFiles.Count(file => file == Trx) != 1)
            return new(Guid.Empty, "", [], ["missing-trx"]);
        try
        {
            var inventory = GameRegressionEvidence.ReadTrx(Path.Combine(ctx.ArtifactsDir, Trx));
            var original = Path.Combine(ctx.ArtifactsDir, "raw", "Pal.Game.Tests", "Pal.Game.Tests.trx");
            var step = ctx.Verification?.Executed.LastOrDefault();
            if (inventory.TrxSha256 != VerificationStep.Digest(original) ||
                (step != null && (step.Trx != Trx || step.TrxSha256 != inventory.TrxSha256)) ||
                (step == null && (inventory.Cases.Length != ctx.Counts.Total ||
                    inventory.Cases.Count(row => row.Outcome == "passed") != ctx.Counts.Passed)))
                return inventory with { Issues = [.. inventory.Issues, "runner-result-mismatch"] };
            return inventory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return new(Guid.Empty, "", [], ["unreadable-trx"]);
        }
    }

    private static JsonElement Receipt(GameManifest manifest, string digest) => JsonSerializer.SerializeToElement(new
    {
        name = "Game regression inventory", run = manifest.Run, manifestSha256 = digest, issues = manifest.Inventory.Issues,
        trx = Trx, trxRunId = manifest.Inventory.TrxRunId, trxSha256 = manifest.Inventory.TrxSha256,
        sets = manifest.Differences.Select(diff => new { diff.Id, diff.Status, diff.Expected, diff.Actual, diff.Issues }),
    }, Json);

    // A direct report can check the archived comparison, not establish that the reference was trustworthy.
    internal static void Replay(string directory, DirectTestScope scope, JsonElement receipt, string status)
    {
        const string mismatch = "Game inventory, run identity or set results disagree with direct test evidence.";
        var path = Path.Combine(directory, ManifestFile);
        var bytes = File.ReadAllBytes(path);
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        using var document = JsonDocument.Parse(bytes, EvidenceJson);
        var saved = document.RootElement.Deserialize<GameManifest>(Json) ?? throw new InvalidDataException(mismatch);
        var run = saved.Run;
        if (scope.GameManifestSha256 != digest || scope.IncludeRealAssets || run.RunId == Guid.Empty ||
            !VerificationPlan.IsGitObjectId(run.TestedCommit) || !JsonElement.DeepEquals(receipt, Receipt(saved, digest)))
            throw new InvalidDataException(mismatch);
        if (run.Scope == "full")
        {
            if (status != "passed" || scope.Filtered || ReadFull(directory, run.TestedCommit).Run != run)
                throw new InvalidDataException(mismatch);
            return;
        }

        var selection = GameRegressionSets.Expand(saved.Sets.Select(set => set.Id));
        var inventory = GameRegressionEvidence.ReadTrx(Path.Combine(directory, Trx));
        var diagnostic = run.Scope == "diagnostic";
        var reference = saved.Reference;
        var candidateFilter = VerificationOptions.FilterDigest($"{PublicFilter}&({ClassFilter(selection)})");
        var classes = selection.GameClasses.ToHashSet(StringComparer.Ordinal);
        if (selection.Sets.Length == 0 || selection.Sets.Any(set => set.GameClasses.Length == 0) ||
            run.Scope is not ("candidate" or "diagnostic") || scope.FilterSha256 == null || scope.FilterSha256 != run.FilterSha256 ||
            diagnostic != (scope.Categories.Length != 0 || run.FilterSha256 != candidateFilter) ||
            scope.Categories.Any(c => c == "<redacted>" || c.Equals("E2E", StringComparison.OrdinalIgnoreCase)) ||
            status != (diagnostic || reference == null ? "filtered" : "passed") || inventory.Issues.Length != 0 ||
            inventory.Cases.Any(row => !classes.Contains(row.ClassName)) ||
            saved.Differences.Length != selection.Sets.Length)
            throw new InvalidDataException(mismatch);

        if (reference == null)
        {
            if (saved.ReferenceTrxRunId != null || saved.ReferenceTrxSha256 != null) throw new InvalidDataException(mismatch);
        }
        else if (reference.Scope != "full" || reference.RunId == Guid.Empty || reference.RunId == run.RunId ||
            reference.TestedCommit != run.TestedCommit || reference.FilterSha256 != VerificationOptions.FilterDigest(PublicFilter) ||
            saved.ReferenceTrxRunId is not { } trxId || trxId == Guid.Empty || trxId == inventory.TrxRunId ||
            saved.ReferenceTrxSha256 is not { Length: 64 } sha || !sha.All(char.IsAsciiHexDigitUpper) || sha == inventory.TrxSha256)
            throw new InvalidDataException(mismatch);

        var differences = new List<GameSetDifference>();
        foreach (var set in selection.Sets)
        {
            var actual = GameRegressionEvidence.Compare(set, null, inventory, diagnostic);
            if (actual.Actual == 0 || actual.MissingClasses.Length != 0) throw new InvalidDataException(mismatch);
            if (reference != null)
            {
                // The saved reference keys must be present independently; never substitute the observed keys for them.
                var expected = saved.Differences[differences.Count].ExpectedKeys;
                var observed = inventory.Cases.Where(row => set.GameClasses.Contains(row.ClassName)).Select(row => row.Key);
                if (expected == null || !expected.SequenceEqual(observed) || actual.Issues is not ["no-reference"])
                    throw new InvalidDataException(mismatch);
                actual = actual with { ExpectedKeys = expected, Expected = expected.Length, Issues = [],
                    Status = diagnostic ? "filtered-match" : "matched" };
            }
            differences.Add(actual);
        }
        var rebuilt = saved with { Sets = selection.Sets, Inventory = inventory, Differences = differences.ToArray() };
        if (!JsonElement.DeepEquals(document.RootElement, JsonSerializer.SerializeToElement(rebuilt, Json)))
            throw new InvalidDataException(mismatch);
    }

    // The serialized manifest is not a verdict. Rebuild it from the original, fixed-location TRX
    // and require the summary, run identity, exact public scope, counters and both digests to agree.
    internal static GameManifest ReadFull(string directory, string commit)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "run-summary.json")), EvidenceJson);
            var summary = doc.RootElement;
            var steps = summary.GetProperty("steps");
            var receipt = steps[1];
            var runId = receipt.GetProperty("run").GetProperty("runId").GetGuid();
            var inventory = GameRegressionEvidence.ReadTrx(Path.Combine(directory, Trx), out var counts);
            var identity = new GameRunIdentity(runId, commit, "full", VerificationOptions.FilterDigest(PublicFilter)!);
            var rebuilt = new GameManifest(identity, [], inventory, null, null, null, []);
            var bytes = File.ReadAllBytes(Path.Combine(directory, ManifestFile));
            using var saved = JsonDocument.Parse(bytes, EvidenceJson);
            var count = inventory.Cases.Length;
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            bool Matches(JsonElement element, object value) => JsonElement.DeepEquals(element, JsonSerializer.SerializeToElement(value, Json));
            if (runId == Guid.Empty || inventory.Issues.Length > 0 || summary.GetProperty("command").GetString() != "test game" ||
                summary.GetProperty("status").GetString() != "passed" || summary.GetProperty("exitCode").GetInt32() != 0 ||
                summary.GetProperty("errorMsg").ValueKind != JsonValueKind.Null || summary.TryGetProperty("verification", out _) ||
                !Matches(summary.GetProperty("testScope"), new DirectTestScope("game", null) { GameManifestSha256 = digest }) ||
                !Matches(summary.GetProperty("trxFiles"), new[] { Trx }) || steps.GetArrayLength() != 2 ||
                !Matches(summary.GetProperty("counts"), new RunSummaryCounts { Total = count, Passed = count }) ||
                !TestReportEngine.ValidDuration(summary) || !TestReportEngine.MatchesProjectStep(steps[0], "Pal.Game.Tests", counts) ||
                !Matches(saved.RootElement, rebuilt) ||
                !JsonElement.DeepEquals(receipt, Receipt(rebuilt, digest)))
                throw new InvalidDataException("Inconsistent Game reference.");
            return rebuilt;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidDataException("Unverified full Game reference: check commit, scope, run identity, summary, manifest and original TRX.", ex);
        }
    }

    private static async Task<bool> IsCleanAsync(string root, CancellationToken token)
    {
        var status = await ProcessRunner.RunCaptureAsync("git", ["status", "--porcelain", "--untracked-files=normal"], root, token).ConfigureAwait(false);
        return status.ExitCode == 0 && string.IsNullOrWhiteSpace(status.StdOut);
    }
}
