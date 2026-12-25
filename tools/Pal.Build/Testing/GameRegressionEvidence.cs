using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml;

namespace Pal.Build.Testing;

internal sealed record GameCase(string ClassName, string Method, string? Row, string DefinitionSha256, string Outcome)
{
    public string Key => $"{ClassName}.{Method}{(Row == null ? "" : ":" + Row)}#{DefinitionSha256}";

    // Null means the adapter omitted category metadata; an empty array is malformed, not a negative match.
    [JsonIgnore] internal IReadOnlyCollection<string>? Categories { get; init; }
}

internal sealed record GameTrxRow(int ResultIndex, Guid TestId, Guid ExecutionId, GameCase Case);

internal sealed record GameInventory(Guid TrxRunId, string TrxSha256, GameCase[] Cases, string[] Issues)
{
    // Local bridge for evidence packaging: original zero-based Results order, never the sorted manifest order.
    [JsonIgnore] internal GameTrxRow[] LinkedRows { get; init; } = [];
}

internal sealed record GameSetDifference(
    string Id, string Status, int? Expected, int Actual, string[] Issues, string[] MissingClasses,
    string[] Missing, string[] Unexpected, string[] Failed, string[] Skipped, string[] Ambiguous)
{
    public string[]? ExpectedKeys { get; init; }
}

// Evaluate the original CLI constraints against the full inventory BEFORE starting the candidate.
// Only literal comparisons have reproducible semantics here. Unknown is not an empty selection.
internal sealed class GameReferenceFilter
{
    private readonly Dictionary<string, bool> _matches = new(StringComparer.Ordinal);

    public GameReferenceFilter(string root, GameRegressionSelection selection, GameInventory full,
        IReadOnlyList<string> categories, string? filter)
    {
        var expression = filter?.Trim() ?? "";
        if (expression.StartsWith('(') && expression.EndsWith(')')) expression = expression[1..^1].Trim();
        var literal = Regex.Match(expression, @"\A(FullyQualifiedName|TestCategory)\s*(!=|!~|=|~)\s*([A-Za-z_][A-Za-z0-9_.]*)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!string.IsNullOrWhiteSpace(filter) && !literal.Success) return;
        var categoryTest = literal.Groups[1].Value.Equals("TestCategory", StringComparison.OrdinalIgnoreCase);
        var op = literal.Groups[2].Value;
        var value = literal.Groups[3].Value;
        bool Match(string text) => op.EndsWith('~') ? text.Contains(value, StringComparison.OrdinalIgnoreCase)
            : text.Equals(value, StringComparison.OrdinalIgnoreCase);

        var types = selection.GameClasses.ToHashSet(StringComparer.Ordinal);
        foreach (var group in full.Cases.Where(row => types.Contains(row.ClassName)).GroupBy(row => row.ClassName))
        {
            var checkLabels = categories.Count > 0 || categoryTest;
            var declared = checkLabels ? GameRegressionSets.DeclaredCategories(root, group.Key)?.ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
            foreach (var row in group)
            {
                var labels = row.Categories ?? declared;
                if (checkLabels && (labels is not { Count: > 0 } || (declared != null && !declared.SetEquals(labels)) ||
                    labels.Contains("RealAssets", StringComparer.OrdinalIgnoreCase) || labels.Contains("E2E", StringComparer.OrdinalIgnoreCase)))
                    continue;
                var inCategory = categories.Count == 0 || categories.Intersect(labels!, StringComparer.OrdinalIgnoreCase).Any();
                var method = row.ClassName + "." + row.Method;
                // An exact base-method name is not an exact parameter-row identifier.
                if (inCategory && !categoryTest && row.Row != null && op.EndsWith('=') && Match(method)) continue;
                var hit = categoryTest ? labels!.Any(Match) : Match(method);
                _matches[row.Key] = inCategory && (!literal.Success || (op.StartsWith('!') ? !hit : hit));
            }
        }
    }

    public GameCase[]? Select(GameCase[] reference) => reference.All(row => _matches.ContainsKey(row.Key))
        ? reference.Where(row => _matches[row.Key]).ToArray() : null;
}

internal static class GameRegressionEvidence
{
    // testId links records WITHIN a TRX. Neither it, executionId nor the display name is a cross-run key.
    public static GameInventory ReadTrx(string path) => ReadTrx(path, out _);

    internal static GameInventory ReadTrx(string path, out TrxSummary summary)
    {
        var digest = VerificationStep.Digest(path);
        var doc = TestReportEngine.ReadSafeXmlDocument(path);
        summary = TestReportEngine.ReadTrxSummary(doc, null, requireCases: true);
        return ReadInventory(doc, summary, digest, sourceChanged: VerificationStep.Digest(path) != digest);
    }

    // Packaging already checks the original digest before and after projecting this same document.
    internal static GameInventory ReadInventory(XmlDocument doc, TrxSummary summary, string digest, bool sourceChanged = false)
    {
        var ns = TestReportEngine.TrxNamespaces(doc);
        IEnumerable<XmlElement> Nodes(string xpath) => doc.SelectNodes(xpath, ns)!.OfType<XmlElement>();
        var issues = new HashSet<string>(StringComparer.Ordinal);
        var root = doc.SelectSingleNode("/t:TestRun", ns) as XmlElement;
        if (!Guid.TryParse(root?.GetAttribute("id"), out var runId) || runId == Guid.Empty)
            issues.Add("missing-trx-run-id");
        if (summary.Outcome is not ("Completed" or "Passed") || summary.Failed != 0 || summary.Skipped != 0 ||
            summary.Total == 0 || summary.Passed != summary.Total || Nodes("//t:ResultSummary").Count() != 1 ||
            Nodes("/t:TestRun/t:ResultSummary/t:Counters").Count() != 1 || Nodes("/t:TestRun/t:Results").Count() != 1 ||
            Nodes("//t:UnitTestResult").Count() != summary.Total || sourceChanged)
            issues.Add("incomplete-session");

        if (Nodes("//t:TestCategoryItem").Select(item => item.GetAttribute("TestCategory"))
            .Any(name => name.Equals("RealAssets", StringComparison.OrdinalIgnoreCase) || name.Equals("E2E", StringComparison.OrdinalIgnoreCase)))
            issues.Add("local-only-category");

        static bool Id(XmlElement element, string attribute, out Guid id) =>
            Guid.TryParse(element.GetAttribute(attribute), out id) && id != Guid.Empty;

        var definitions = new Dictionary<Guid, (Guid Execution, XmlElement Unit)>();
        var executions = new HashSet<Guid>();
        foreach (var unit in Nodes("/t:TestRun/t:TestDefinitions/t:UnitTest"))
        {
            var links = unit.SelectNodes("t:Execution", ns)!;
            if (!Id(unit, "id", out var id) || unit.SelectNodes("t:TestMethod", ns)!.Count != 1 || links.Count != 1 ||
                !Id((XmlElement)links[0]!, "id", out var execution) || !executions.Add(execution) ||
                !definitions.TryAdd(id, (execution, unit)))
                issues.Add("ambiguous-definition");
        }
        if (Nodes("/t:TestRun/t:TestDefinitions").Count() != 1 || Nodes("//t:UnitTest").Count() != definitions.Count ||
            Nodes("//t:Execution").Count() != definitions.Count || Nodes("//t:TestMethod").Count() != definitions.Count)
            issues.Add("ambiguous-definition");

        // TestEntries is optional, but when present it must describe the very same bijection.
        if (Nodes("//t:TestEntries").Any() || Nodes("//t:TestEntry").Any())
        {
            var entries = new HashSet<Guid>();
            foreach (var entry in Nodes("/t:TestRun/t:TestEntries/t:TestEntry"))
            {
                if (!Id(entry, "testId", out var id) || !definitions.TryGetValue(id, out var definition) ||
                    !Id(entry, "executionId", out var execution) || execution != definition.Execution || !entries.Add(id))
                    issues.Add("test-entry-mismatch");
            }
            if (Nodes("//t:TestEntries").Count() != 1 || Nodes("//t:TestEntry").Count() != entries.Count ||
                entries.Count != definitions.Count) issues.Add("test-entry-mismatch");
        }

        var rows = new List<GameTrxRow>();
        var used = new HashSet<Guid>();
        var resultIndex = 0;
        foreach (var result in Nodes("/t:TestRun/t:Results/t:UnitTestResult"))
        {
            var index = resultIndex++;
            if (!Id(result, "testId", out var id) || !definitions.TryGetValue(id, out var definition) || !used.Add(id) ||
                !Id(result, "executionId", out var execution) || execution != definition.Execution)
            {
                issues.Add("execution-link-mismatch");
                continue;
            }
            var unit = definition.Unit;
            if (ReadCase((XmlElement)unit.SelectSingleNode("t:TestMethod", ns)!, result) is not { } row)
            {
                issues.Add("unresolved-identity");
                continue;
            }
            rows.Add(new(index, id, execution, row with { Categories = ReadCategories(unit, ns) }));
        }
        if (rows.Count != definitions.Count || rows.Count != summary.Total) issues.Add("incomplete-identities");
        var cases = rows.Select(row => row.Case).OrderBy(row => row.Key, StringComparer.Ordinal).ToArray();
        if (Ambiguous(cases).Length > 0) issues.Add("ambiguous-identity");
        return new(runId, digest, cases, issues.Order(StringComparer.Ordinal).ToArray()) { LinkedRows = rows.ToArray() };
    }

    private static string[]? ReadCategories(XmlElement unit, XmlNamespaceManager ns)
    {
        var groups = unit.SelectNodes("t:TestCategory", ns)!;
        var items = unit.SelectNodes(".//t:TestCategoryItem", ns)!;
        if (groups.Count == 0 && items.Count == 0) return null;
        if (groups.Count != 1 || groups[0]!.SelectNodes("t:TestCategoryItem", ns)!.Count != items.Count) return [];
        var values = items.OfType<XmlElement>().Select(item => item.GetAttribute("TestCategory")).ToArray();
        return values.All(value => Regex.IsMatch(value, @"\A[A-Za-z0-9_-]+\z")) ? values : [];
    }

    private static GameCase? ReadCase(XmlElement method, XmlElement result)
    {
        var type = method.GetAttribute("className");
        var raw = method.GetAttribute("name");
        // GdUnit can report className="...Suite.Method", name="Method:0 (arguments)".
        // Keep the index and a digest of the definition so a changed parameter cannot fill an old slot.
        var match = Regex.Match(raw, @"\A([\p{L}_]\w{0,239})(?::([0-9]{1,10}))?(?:\s*\(.*\))?\z", RegexOptions.Singleline);
        if (!match.Success) return null;
        var name = match.Groups[1].Value;
        var index = match.Groups[2].Success ? match.Groups[2].Value : null;
        if (index != null && type.EndsWith("." + name, StringComparison.Ordinal)) type = type[..^(name.Length + 1)];
        if (!Regex.IsMatch(type, @"\APal\.Game\.Tests\.[\w.]{1,200}Tests\z")) return null;
        var outcome = result.GetAttribute("outcome") switch
        {
            "Passed" => "passed",
            "NotExecuted" => "skipped",
            _ => "failed",
        };
        return new(type, name, index, VerificationOptions.FilterDigest(raw)!, outcome);
    }

    private static string[] Ambiguous(IEnumerable<GameCase> cases) => cases
        .GroupBy(row => (row.ClassName, row.Method, row.Row))
        .Where(group => group.Count() > 1).SelectMany(group => group.Select(row => row.Key)).Distinct().ToArray();

    public static GameSetDifference Compare(GameRegressionSet set, GameInventory? full, GameInventory candidate, bool diagnostic,
        GameReferenceFilter? referenceFilter = null)
    {
        diagnostic |= referenceFilter != null;
        var reference = full?.Cases.Where(row => set.GameClasses.Contains(row.ClassName)).ToArray();
        var expected = diagnostic && reference != null ? referenceFilter?.Select(reference) : reference;
        var actual = candidate.Cases.Where(row => set.GameClasses.Contains(row.ClassName)).ToArray();
        // A filtered-out class is not a missing reference. Every registered class must exist in the unfiltered source.
        var missingClasses = reference == null && diagnostic ? Array.Empty<string>() :
            set.GameClasses.Except((reference ?? actual).Select(row => row.ClassName)).ToArray();
        var keys = actual.Select(row => row.Key).ToArray();
        var expectedKeys = expected?.Select(row => row.Key).ToArray();
        var missing = expectedKeys?.Except(keys).ToArray() ?? [];
        var unexpected = expectedKeys == null ? Array.Empty<string>() : keys.Except(expectedKeys).ToArray();
        var failed = actual.Where(row => row.Outcome == "failed").Select(row => row.Key).ToArray();
        var skipped = actual.Where(row => row.Outcome == "skipped").Select(row => row.Key).ToArray();
        var ambiguous = Ambiguous(actual).Union(Ambiguous(expected ?? [])).ToArray();
        var issues = new List<string>();
        if (actual.Length == 0) issues.Add("zero-results");
        if (reference is { Length: 0 }) issues.Add("empty-reference");
        else if (diagnostic && expected is { Length: 0 }) issues.Add("empty-filter");
        if (missingClasses.Length != 0) issues.Add("missing-class");
        if (missing.Length != 0) issues.Add("missing-cases");
        if (unexpected.Length != 0) issues.Add("unexpected-cases");
        if (failed.Length != 0) issues.Add("failed");
        if (skipped.Length != 0) issues.Add("skipped");
        if (ambiguous.Length != 0) issues.Add("ambiguous-identity");
        if (full == null) issues.Add("no-reference");
        else if (diagnostic && expected == null) issues.Add("unverifiable-filter");
        if (candidate.Issues.Length != 0 || full is { Issues.Length: > 0 }) issues.Add("incomplete-evidence");
        if (full != null && (full.TrxRunId == candidate.TrxRunId || full.TrxSha256 == candidate.TrxSha256))
            issues.Add("reused-run");
        var status = issues.Count > 0 ? "unverified" : diagnostic ? "filtered-match" : "matched";
        return new(set.Id, status, expected?.Length, actual.Length,
            issues.ToArray(), missingClasses, missing, unexpected, failed, skipped, ambiguous) { ExpectedKeys = expectedKeys };
    }
}
