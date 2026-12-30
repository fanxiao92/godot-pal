using System.Text.Json;
using System.Xml;
using Pal.Build.Commands;

namespace Pal.Build.Testing;

internal sealed record CiCollectionKey(CiBatchIdentity Identity, string Job, Guid RunId, string Check, string TrxSha256);

// Declarations precede test execution. A slot key only has meaning within the same bound commit.
internal sealed record CiExpectedRow(string RowKey, string? PlatformException = null, bool? GameParameters = null);
internal sealed record CiExpectedSet(string Id, IReadOnlyList<CiExpectedRow> Rows);
internal sealed record CiExpectedCollections(CiBatchIdentity Identity, string Check, IReadOnlyList<CiExpectedSet> Sets);

// One row per replayed TRX result, including its independently verified memberships. Never infer keys from indexes.
internal sealed record CiActualRow(int ResultIndex, string RowKey, IReadOnlyList<string> SetIds, string? PlatformException = null)
{
    internal required string Type { get; init; }
    internal required ShadowOutcome Outcome { get; init; }
    internal double? DurationSec { get; init; }
    internal string[]? Categories { get; init; }
    internal bool? GameParameters { get; init; }
}

internal sealed record CiCollectionProof(CiCollectionKey Key, IReadOnlyList<CiActualRow> Rows)
{
    // Bind the original definition evidence to the replayed public results, without deriving definitions from redacted names.
    internal static CiCollectionProof Read(CiCollectionKey key, JsonElement step, XmlDocument document)
    {
        static bool IsDigest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit) && value.Any(c => c != '0');

        var evidence = step.GetProperty("rowEvidence");
        var original = step.GetProperty("originalTrxSha256").GetString();
        var testRunId = evidence.GetProperty("testRunId").GetGuid();
        if (evidence.GetProperty("runId").GetGuid() != key.RunId || evidence.GetProperty("testedCommit").GetString() != key.Identity.TestedCommit ||
            evidence.GetProperty("stepId").GetString() != key.Check || testRunId == Guid.Empty ||
            !IsDigest(original) || evidence.GetProperty("originalTrxSha256").GetString() != original ||
            !IsDigest(key.TrxSha256) || evidence.GetProperty("trxSha256").GetString() != key.TrxSha256)
            throw new CiGateFailure("Row evidence belongs to a different execution or TRX.");

        var ns = TestReportEngine.TrxNamespaces(document);
        var run = document.SelectSingleNode("/t:TestRun", ns) as XmlElement;
        var failed = evidence.GetProperty("completedFailure").GetBoolean();
        var completion = CiDiagnosticBundle.GameBlameCompletion(document, key.Check, projected: true);
        if ((completion != null) != (evidence.TryGetProperty("blameCompleted", out var marker) && marker.GetBoolean()) ||
            run == null || !Guid.TryParse(run.GetAttribute("id"), out var publicRunId) || publicRunId != testRunId ||
            run.SelectNodes("t:ResultSummary", ns)!.Count != 1 || run.SelectNodes("t:ResultSummary/t:Counters", ns)!.Count != 1 ||
            failed != (step.GetProperty("status").GetString() == "failed") ||
            evidence.TryGetProperty("linkedFactFailures", out var linked) && linked.GetBoolean() && (CiDeclaredRows.IsGdUnitCheck(key.Check) || !failed))
            throw new CiGateFailure("Row evidence disagrees with the public test run.");
        var results = run.SelectNodes("t:Results", ns)!.OfType<XmlElement>().Single();
        var cases = step.GetProperty("cases");
        var rows = evidence.GetProperty("results").EnumerateArray().ToArray();
        var replayed = cases.EnumerateArray().ToArray();
        var published = results.SelectNodes("t:UnitTestResult", ns)!.OfType<XmlElement>().ToArray();
        if (rows.Length == 0 || rows.Length != replayed.Length || rows.Length != published.Length)
            throw new CiGateFailure("Inconsistent row evidence counts.", CiGateError.CollectionMismatch);

        // Failed runs already require a complete notification binding at replay. A warning on a skipped run
        // can be preserved for diagnosis, but never grants the platform exception checked by RequireComplete.
        if (!failed)
        {
            var skipped = replayed.Any(r => r.GetProperty("outcome").GetString() == "NotExecuted");
            var notices = run.SelectNodes("t:ResultSummary/t:RunInfos/t:RunInfo", ns)!.OfType<XmlElement>();
            if (notices.Any(info => info != completion && info.GetAttribute("outcome") is not "Informational" &&
                    !(skipped && info.GetAttribute("outcome") == "Warning")) ||
                !skipped && run.SelectSingleNode("t:ResultSummary/t:Counters[@warning > 0]", ns) != null)
                throw new CiGateFailure("Unverified test session notification.");
        }

        // A test definition may have several parameter executions. Only the execution ID must be unique within the run.
        var executions = new HashSet<Guid>();
        var gdunit = CiDeclaredRows.IsGdUnitCheck(key.Check);
        var game = key.Check == "game:*";
        var definitions = CiDiagnosticBundle.ReadOriginalRows(document, gdunit).Results;
        var linkedSkips = !failed && CiExtractSkips.Bind(key.Check, document, definitions);
        var actual = new List<CiActualRow>(rows.Length);
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var testId = row.GetProperty("testId").GetGuid();
            var executionId = row.GetProperty("executionId").GetGuid();
            if (testId == Guid.Empty || executionId == Guid.Empty || !executions.Add(executionId) ||
                replayed[i].GetProperty("testId").GetGuid() != testId || replayed[i].GetProperty("executionId").GetGuid() != executionId ||
                !Guid.TryParse(published[i].GetAttribute("testId"), out var publishedTest) || publishedTest != testId ||
                !Guid.TryParse(published[i].GetAttribute("executionId"), out var publishedExecution) || publishedExecution != executionId)
                throw new CiGateFailure("Missing or ambiguous result identity.", CiGateError.AmbiguousRow);

            var type = row.GetProperty("className").GetString();
            var method = row.GetProperty("methodName").GetString();
            var hash = row.GetProperty("methodNameSha256").GetString();
            var definition = definitions[i];
            if (definition.TestId != testId.ToString() || definition.ExecutionId != executionId.ToString() ||
                type != null && method != null && (definition.ClassName != type || definition.MethodName != method ||
                    definition.MethodNameSha256 != VerificationOptions.FilterDigest(method)))
                throw new CiGateFailure("Definition and execution do not agree.", CiGateError.AmbiguousRow);
            // A missing definition must not erase independent rows from this project. An empty key can never pass RequireComplete.
            var rowKey = "";
            bool? gameParameters = null;
            if (type != null && method != null && IsDigest(hash))
            {
                var colon = method.IndexOf(':');
                // A single xUnit method can have many pre-enumerated cases. The adapter GUID, not the
                // execution ID, must match the ID computed from the declaration before the tests ran.
                var hasArguments = hash != VerificationOptions.FilterDigest(method);
                if (!gdunit && colon < 0 && !hasArguments)
                    rowKey = CiDeclaration.Key(key.Check, type, method, testId);
                else if (gdunit && (colon < 0 || colon > 0 && hasArguments))
                {
                    // GdUnit 3.2.0 can omit both arguments and :0 for a single TestCase. Record only
                    // the observed form. The declaration below decides whether that form is sufficient.
                    gameParameters = hasArguments;
                    if (colon > 0 && type.EndsWith("." + method[..colon], StringComparison.Ordinal)) type = type[..^(colon + 1)];
                    rowKey = CiDeclaration.Key(key.Check, type, method, null);
                }
            }
            var result = replayed[i].GetProperty("outcome").GetString();
            var assertion = row.GetProperty("assertion").GetBoolean();
            if (assertion && result != "Failed") throw new CiGateFailure("Assertion signal without a failed result.");
            var outcome = result switch
            {
                "Passed" => ShadowOutcome.Passed,
                "Failed" when assertion => ShadowOutcome.Failed,
                "Failed" => ShadowOutcome.UnreliableFailure,
                "NotExecuted" => ShadowOutcome.Skipped,
                _ => ShadowOutcome.Unknown,
            };
            var platform = row.TryGetProperty("platformException", out var claim) ? claim.GetString() : null;
            if (platform != null && outcome != ShadowOutcome.Skipped)
                throw new CiGateFailure("Platform exception on an executed row.", CiGateError.UnsupportedSkip);
            actual.Add(new(i, rowKey, [key.Check], linkedSkips && platform == CiExtractSkips.Collision ? platform : null)
            {
                Type = type ?? "", Outcome = outcome, GameParameters = gameParameters,
                Categories = game ? row.GetProperty("categories").Deserialize<string[]>() : null,
                DurationSec = replayed[i].GetProperty("durationSec").Deserialize<double?>(),
            });
        }
        return new(key, actual);
    }

    internal static void RequireComplete(CiCollectionKey key, JsonElement cases, CiExpectedCollections? expected, CiCollectionProof? proof)
    {
        if (expected == null || expected.Identity != key.Identity || expected.Check != key.Check || expected.Sets.Count == 0)
            throw new CiGateFailure("Missing or stale independent collection inventory.", CiGateError.MissingCollectionProof);
        if (proof == null || proof.Key != key)
            throw new CiGateFailure("Missing or stale collection proof.", CiGateError.MissingCollectionProof);

        var sets = new Dictionary<string, int>(StringComparer.Ordinal);
        var required = new Dictionary<string, (HashSet<string> Memberships, string? PlatformException, bool? GameParameters)>(StringComparer.Ordinal);
        foreach (var set in expected.Sets)
        {
            if (string.IsNullOrWhiteSpace(set.Id) || !sets.TryAdd(set.Id, sets.Count + 1) || set.Rows.Count == 0)
                throw new CiGateFailure("Empty or duplicate required collection.", CiGateError.CollectionMismatch);
            foreach (var row in set.Rows)
            {
                if (string.IsNullOrWhiteSpace(row.RowKey) || row.PlatformException != null && string.IsNullOrWhiteSpace(row.PlatformException))
                    throw new CiGateFailure($"Collection #{sets.Count}: invalid expected parameter key or platform exception.");
                if (!required.TryGetValue(row.RowKey, out var entry))
                {
                    entry = (new HashSet<string>(StringComparer.Ordinal), row.PlatformException, row.GameParameters);
                    required.Add(row.RowKey, entry);
                }
                if (!entry.Memberships.Add(set.Id) || entry.PlatformException != row.PlatformException || entry.GameParameters != row.GameParameters)
                    throw new CiGateFailure($"Collection #{sets.Count}: duplicate or inconsistent expected parameter row.", CiGateError.AmbiguousRow);
            }
        }

        var covered = new HashSet<int>();
        var passed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in proof.Rows)
        {
            var index = row.ResultIndex;
            if (index < 0 || index >= cases.GetArrayLength() || !covered.Add(index))
                throw new CiGateFailure("Invalid or reused TRX result index.", CiGateError.AmbiguousRow);
            if (string.IsNullOrWhiteSpace(row.RowKey) || !required.Remove(row.RowKey, out var entry))
                throw new CiGateFailure($"Result #{index + 1}: unexpected or duplicate parameter key.", CiGateError.AmbiguousRow);
            if (entry.GameParameters == true && row.GameParameters == false)
                throw new CiGateFailure($"Result #{index + 1}: missing Game argument evidence.", CiGateError.MissingCollectionProof);
            if (row.GameParameters != entry.GameParameters)
                throw new CiGateFailure($"Result #{index + 1}: parameter shape differs from the declaration.", CiGateError.AmbiguousRow);
            if (row.SetIds.Count != entry.Memberships.Count || !entry.Memberships.SetEquals(row.SetIds))
                throw new CiGateFailure($"Result #{index + 1}: missing or unexpected collection membership.", CiGateError.CollectionMismatch);
            var outcome = cases[index].GetProperty("outcome").GetString();
            if (outcome == "Passed" && row.PlatformException == null && entry.PlatformException == null) passed.UnionWith(entry.Memberships);
            else if (outcome != "NotExecuted" || row.PlatformException == null || entry.PlatformException != row.PlatformException)
                throw new CiGateFailure($"Result #{index + 1}: unexpected outcome or unsupported platform skip.", CiGateError.UnsupportedSkip);
        }
        if (required.Count != 0)
            throw new CiGateFailure($"Collection #{sets[required.Values.First().Memberships.First()]}: missing expected case or parameter row.", CiGateError.MissingRow);
        if (covered.Count != cases.GetArrayLength())
            throw new CiGateFailure("TRX contains unverified cases or skips.", CiGateError.MissingRow);
        foreach (var (id, number) in sets)
            if (!passed.Contains(id)) throw new CiGateFailure($"Collection #{number}: zero passing cases.", CiGateError.ZeroCases);
    }
}
