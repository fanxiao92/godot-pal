using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Pal.Build.Cli;
using Pal.Build.Core;
using Pal.Build.Testing;

namespace Pal.Build.Commands;

// A checked aggregate and an executing job have different evidence contracts.
internal sealed class CiDiagnosticBundle
{
    private static readonly XNamespace Trx = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
    private const string UnknownCase = "UnverifiedCase";
    private readonly bool _gate;
    private readonly JsonObject _summary;
    internal byte[] Payload { get; }
    internal string Markdown { get; }

    private CiDiagnosticBundle(JsonObject copy, string markdown, bool gate)
    {
        _summary = copy;
        Payload = JsonSerializer.SerializeToUtf8Bytes(copy);
        Markdown = markdown;
        _gate = gate;
    }

    internal static CiDiagnosticBundle PrepareGate(PalCommandContext context, RunSummary summary, Func<string> renderCheckedGate)
    {
        if (context.CommandLabel is not ("ci gate" or "ci verify") || summary.Command != context.CommandLabel || renderCheckedGate == null ||
            context.Verification != null || summary.Verification != null || context.TestScope != null || summary.TestScope != null ||
            context.E2E != null || summary.E2E != null || summary.NativeExitCode != null ||
            context.TrxFiles.Count != 0 || summary.TrxFiles.Count != 0 || context.CoverageFiles.Count != 0 ||
            summary.CoverageFiles.Count != 0 || context.Coverage.Count != 0 || summary.Coverage.Count != 0 ||
            !(summary is { Status: "passed", ExitCode: 0, ErrorMsg: null, Counts.Failed: 0 } or
                { Status: "failed" or "error", ExitCode: 1 }))
            throw new InvalidDataException("Conflicting CI gate publication evidence.");

        var markdown = renderCheckedGate();
        if (string.IsNullOrWhiteSpace(markdown)) throw new InvalidDataException("Missing checked CI gate summary.");
        var copy = JsonSerializer.SerializeToNode(summary)!.AsObject();
        copy["artifactsDir"] = ".";
        if (summary.ErrorMsg != null) copy["errorMsg"] = $"{context.CommandLabel} failed; see checked diagnostics.";
        return new(copy, markdown, gate: true);
    }

    internal static CiDiagnosticBundle Prepare(PalCommandContext context, RunSummary summary, string destination)
    {
        var run = context.Verification;
        if (context.CommandLabel is not ("ci preflight" or "ci dotnet" or "ci prepare" or "ci game") ||
            summary.Command != context.CommandLabel || (run == null) != (summary.Verification == null) ||
            (run == null && summary.ExitCode == 0) || run != null && (run.Plan.Scope != context.CommandLabel || run.Plan.Changes != null))
            throw new InvalidOperationException("Cannot publish a non-fixed verification scope.");

        var timings = new TrxTimingReport();
        Directory.CreateDirectory(Path.Combine(destination, "trx"));
        var copy = JsonSerializer.SerializeToNode(summary)!.AsObject();
        copy["artifactsDir"] = ".";
        if (summary.ErrorMsg != null)
            copy["errorMsg"] = run?.Executed.LastOrDefault() is { Error: not null } failed
                ? failed.DescribeFailure() : "CI setup or publication failed.";

        if (run != null)
        {
            // Reject contradictory snapshots rather than silently replacing either source of evidence.
            if (summary.Verification is not { } snapshot ||
                !JsonElement.DeepEquals(snapshot, JsonSerializer.SerializeToElement(run, JsonSerializerOptions.Web)))
                throw new InvalidDataException("CI summary disagrees with execution.");
            var steps = copy["verification"]!["executed"]!.AsArray();
            for (var i = 0; i < run.Executed.Count; i++)
            {
                var step = run.Executed[i];
                var receipt = steps[i]!;
                // Even missing or unreadable TRX must never fall back to adapter display names.
                receipt["cases"] = JsonSerializer.SerializeToNode(step.Cases.Select(c => c with
                    { Name = UnknownCase, Outcome = Outcome(c.Outcome) }), JsonSerializerOptions.Web);
                if (step.Trx is not { } file) continue;
                receipt["originalTrxSha256"] = step.TrxSha256;
                if (file != "trx/" + Path.GetFileName(file) || !file.EndsWith(".trx", StringComparison.Ordinal))
                    throw new InvalidDataException("Invalid CI TRX path.");
                var source = Path.Combine(context.ArtifactsDir, file);
                var target = Path.Combine(destination, file);
                try
                {
                    var originalDigest = VerificationStep.Digest(source);
                    if (originalDigest != step.TrxSha256)
                        throw new InvalidDataException("Unbound CI TRX.");
                    var original = TestReportEngine.ReadSafeXmlDocument(source);
                    var recorded = new VerificationStep(step.Id);
                    var notices = new Dictionary<XmlElement, VerificationCase>();
                    var counts = TestReportEngine.ReadTrxSummary(original, recorded, out var completedFailure, factNotices: notices);
                    if (!completedFailure) notices.Clear();
                    var linkedFactFailures = notices.Count != 0;
                    var game = step.Id.StartsWith("game:", StringComparison.Ordinal);
                    var gdunit = game || step.Id == "gas-godot";
                    var rows = ReadOriginalRows(original, gdunit, completedFailure);
                    if (game) BindGameRows(GameRegressionEvidence.ReadInventory(original, counts, originalDigest), rows.Results);
                    if (VerificationStep.Digest(source) != originalDigest || rows.Results.Length != step.Cases.Count ||
                        !step.Cases.SequenceEqual(recorded.Cases))
                        throw new InvalidDataException("Original CI TRX disagrees with execution.");
                    var projected = step.Cases.Select((c, index) => c with
                        { Name = PublicName(rows.Results[index]), Outcome = Outcome(c.Outcome) }).ToArray();
                    var completion = step.Status == "passed" ? GameBlameCompletion(original, step.Id, projected: false) : null;
                    if (step.Status == "passed" && counts.Skipped > 0 && CiExtractSkips.Bind(step.Id, original, rows.Results, notices))
                        for (var index = 0; index < rows.Results.Length; index++)
                            if (projected[index].Outcome == "NotExecuted")
                                rows.Results[index] = rows.Results[index] with { PlatformException = CiExtractSkips.Collision };
                    RedactTrx(original, rows.Results, projected, notices, completion).Save(target);
                    var replay = new VerificationStep(step.Id);
                    var publicTrx = TestReportEngine.ReadSafeXmlDocument(target);
                    var result = TestReportEngine.ReadTrxSummary(publicTrx, replay, out var publicFailure, timings, projectedNotices: true);
                    if ((completion != null) != (GameBlameCompletion(publicTrx, step.Id, projected: true) != null) ||
                        counts != result || completedFailure && !publicFailure || !projected.SequenceEqual(replay.Cases) ||
                        step.Status == "passed" && (result.Outcome is not ("Passed" or "Completed") || result.Failed != 0))
                        throw new InvalidDataException("Redacted CI TRX disagrees with execution.");
                    var digest = VerificationStep.Digest(target);
                    receipt["cases"] = JsonSerializer.SerializeToNode(replay.Cases, JsonSerializerOptions.Web);
                    receipt["trxSha256"] = digest;
                    receipt["rowEvidence"] = JsonSerializer.SerializeToNode(new
                    {
                        run.RunId, run.TestedCommit, stepId = step.Id, rows.TestRunId,
                        originalTrxSha256 = step.TrxSha256, trxSha256 = digest, completedFailure,
                        linkedFactFailures, blameCompleted = completion != null, rows.Results,
                    }, JsonSerializerOptions.Web);
                }
                catch (Exception ex) when (summary.ExitCode != 0 && ex is XmlException or IOException or InvalidDataException)
                {
                    // Never substitute invented results or upload a malformed source as a fallback.
                    File.Delete(target);
                    receipt["trxSha256"] = null;
                    receipt["trxOmitted"] = ex.GetType().Name;
                }
            }
        }
        var markdown = run == null ? $"### {context.CommandLabel}: FAIL (CI setup)\n"
            : TestReportEngine.FormatMarkdownReport([JsonSerializer.SerializeToElement(copy)], run.TestedCommit ?? "", "summary")
                + timings.Markdown();
        if (run?.ShadowPlan is { } shadow)
            markdown += shadow.FailedStage is { } stage
                ? $"\n影子计划：无法判定（`{stage}`），保持全量。\n"
                : $"\n影子候选：`{shadow.Level}` · `{shadow.CandidateSha256}`（仅观察，保持全量）。\n";
        return new(copy, markdown, gate: false);
    }

    // This private allowlist is the commit point. Do not discover upload inputs by scanning public/.
    internal void ConfirmUpload(PalCommandContext context, RunSummary summary, CancellationToken cancellationToken)
    {
        if (_summary["command"]?.GetValue<string>() != summary.Command || summary.Command != context.CommandLabel ||
            _summary["exitCode"]?.GetValue<int>() != summary.ExitCode || _summary["status"]?.GetValue<string>() != summary.Status)
            throw new InvalidDataException("CI summary changed during publication.");
        var passed = summary.Status == "passed" && summary.ExitCode == 0;
        var files = new List<string>
        {
            $"{Convert.ToHexString(SHA256.HashData(Payload))}  run-summary.json",
        };
        if (_summary["verification"]?["executed"] is JsonArray steps)
        {
            foreach (var step in steps)
            {
                if (step?["trx"]?.GetValue<string>() is not { } file) continue;
                if (step["trxSha256"]?.GetValue<string>() is not { } hash)
                {
                    if (passed) throw new InvalidDataException("Missing public TRX digest.");
                    continue;
                }
                if (!Regex.IsMatch(file, @"\Atrx/[A-Za-z0-9][A-Za-z0-9_.-]*\.trx\z"))
                    throw new InvalidDataException("Invalid public TRX name.");
                files.Add($"{hash}  {file}");
            }
        }
        if (_gate && (files.Count != 1 || context.CommandLabel is not ("ci gate" or "ci verify") || summary.Command != context.CommandLabel))
            throw new InvalidDataException("Unexpected gate upload content.");
        if (passed && !_gate && (context.Verification is not { } run || run.Unverified.Any() ||
            !run.Plan.Required.SequenceEqual(run.Executed.Select(step => step.Id)) ||
            run.Executed.Any(step => VerificationPlan.RequiresTrx(step.Id) != (step.Trx != null)) ||
            !summary.TrxFiles.SequenceEqual(run.Executed.Select(step => step.Trx).OfType<string>()) ||
            files.Count != 1 + run.Plan.Required.Count(VerificationPlan.RequiresTrx) ||
            files.Count != 1 + summary.TrxFiles.Count))
            throw new InvalidDataException("Incomplete CI publication.");

        var manifest = Path.Combine(context.ArtifactsDir, "ci-upload.sha256");
        files.Insert(0, $"{(passed ? "passed" : "failed")} {files.Count}");
        File.WriteAllLines(manifest + ".pending", files);
        if (passed) cancellationToken.ThrowIfCancellationRequested();
        File.Move(manifest + ".pending", manifest);
    }

    private static string Outcome(string value) => value is "Completed" or "Passed" or "NotExecuted" or "Failed" or
        "Error" or "Timeout" or "Aborted" or "Warning" or "Inconclusive" or "Informational" ? value : "Unknown";

    internal sealed record TrxRow(string? TestId, string? ExecutionId, string? ClassName, string? MethodName, string? MethodNameSha256,
        bool Assertion = false, string[]? Categories = null)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? PlatformException { get; init; }
    }

    // A nonzero exit or Failed alone can be a crash, setup failure or a synthetic not-executed result.
    // Keep only a narrow assertion signal, never the original message, stack, parameter or path.
    private static bool Assertion(XmlElement result, XmlNamespaceManager ns, bool game, string? type, string? method)
    {
        if (type == null || method == null || result.GetAttribute("outcome") != "Failed" ||
            result.SelectNodes("t:Output/t:ErrorInfo", ns) is not { Count: 1 } errors ||
            errors[0]!.SelectNodes("t:Message", ns) is not { Count: 1 } messages ||
            errors[0]!.SelectNodes("t:StackTrace", ns) is not { Count: 1 } stacks) return false;
        var name = method.Split(':')[0];
        if (game && method.Contains(':') && type.EndsWith("." + name, StringComparison.Ordinal)) type = type[..^(name.Length + 1)];
        var frame = $"at {type}.{name}(";
        if (!stacks[0]!.InnerText.Split('\n').Any(line => line.TrimStart().StartsWith(frame, StringComparison.Ordinal))) return false;
        var message = messages[0]!.InnerText.TrimStart();
        return game ? message.StartsWith("Expecting be equal:", StringComparison.Ordinal) ||
            message.StartsWith("Expecting be NOT equal:", StringComparison.Ordinal) :
            Regex.IsMatch(message, @"\AAssert\.[A-Za-z]+\(\) Failure\b");
    }

    // Game requires a bijection. Bind by original result index and both IDs, never by sorted inventory position.
    private static void BindGameRows(GameInventory inventory, TrxRow[] rows)
    {
        var linked = inventory.LinkedRows.ToDictionary(item => item.ResultIndex);
        var invalid = inventory.Issues.Any(issue => issue is not "incomplete-session");
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (!linked.TryGetValue(i, out var link) || row.TestId != link.TestId.ToString() ||
                row.ExecutionId != link.ExecutionId.ToString() || row.MethodNameSha256 != link.Case.DefinitionSha256 ||
                row.MethodName != link.Case.Method + (link.Case.Row == null ? "" : ":" + link.Case.Row) ||
                invalid)
                rows[i] = new(row.TestId, row.ExecutionId, null, null, null);
            else if (link.Case.Categories is { } categories)
                rows[i] = row with { Categories = categories.All(c => c.Length <= 80) ? categories.ToArray() : [] };
        }
    }

    // These are adapter facts in result order, not Game keys. Only the original TestMethod carries the parameter identity.
    internal static (string? TestRunId, TrxRow[] Results) ReadOriginalRows(XmlDocument document, bool game, bool completedFailure = false)
    {
        var ns = TestReportEngine.TrxNamespaces(document);
        static string? Id(string? value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id.ToString() : null;
        var runId = Id(document.DocumentElement?.GetAttribute("id"));
        IEnumerable<XmlElement> Nodes(string xpath) => document.SelectNodes(xpath, ns)!.OfType<XmlElement>();
        static (string? Test, string? Execution) Link(XmlElement element) =>
            (Id(element.GetAttribute("testId")), Id(element.GetAttribute("executionId")));
        static HashSet<string?> Duplicates(IEnumerable<string?> ids) =>
            ids.GroupBy(id => id).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();

        var definitions = new Dictionary<(string, string), XmlElement?>();
        var methodCount = 0;
        foreach (var unit in Nodes("/t:TestRun/t:TestDefinitions/t:UnitTest"))
        {
            if (Id(unit.GetAttribute("id")) is not { } testId ||
                unit.SelectNodes("t:Execution", ns) is not { Count: 1 } executions ||
                Id(executions[0]?.Attributes?["id"]?.Value) is not { } executionId ||
                unit.SelectNodes("t:TestMethod", ns) is not { Count: <= 1 } methods) continue;
            // Redaction deliberately omits a method it could not identify. Preserve the pair, not a guessed key.
            methodCount += methods.Count;
            definitions.TryAdd((testId, executionId), methods[0] as XmlElement);
        }

        var resultElements = Nodes("/t:TestRun/t:Results/t:UnitTestResult").ToArray();
        var results = resultElements.Select(Link).ToArray();
        var entries = Nodes("/t:TestRun/t:TestEntries/t:TestEntry").Select(Link).ToArray();
        var links = Nodes("/t:TestRun/t:TestEntries").Any() ? entries.ToHashSet() : null;
        // Looking up each result proves only one direction. Reject orphan or hidden definitions and entries
        // on both sides of redaction; a missing pair, in contrast, stays unresolved on its own result below.
        var actual = results.ToHashSet();
        var invalidGraph = Nodes("//t:TestDefinitions").Count() != 1 || Nodes("/t:TestRun/t:TestDefinitions").Count() != 1 ||
            Nodes("//t:UnitTest").Count() != definitions.Count || Nodes("//t:TestMethod").Count() != methodCount ||
            Nodes("//t:Execution").Count() != definitions.Count || definitions.Keys.Any(pair => !actual.Contains(pair)) ||
            Nodes("//t:TestEntries").Count() != (links == null ? 0 : 1) || Nodes("//t:TestEntry").Count() != entries.Length ||
            links != null && (links.Count != entries.Length || !links.IsSubsetOf(actual));
        // Generic adapters may repeat a definition ID across distinct execution links. Never infer a missing pair.
        var duplicateTests = game ? Duplicates(Nodes("//t:UnitTest").Select(u => Id(u.GetAttribute("id")))) : null;
        var duplicateExecutions = Duplicates(Nodes("//t:Execution").Select(e => Id(e.GetAttribute("id"))));
        foreach (var group in new[] { results, entries })
        {
            duplicateTests?.UnionWith(Duplicates(group.Select(r => r.Test)));
            duplicateExecutions.UnionWith(Duplicates(group.Select(r => r.Execution)));
        }
        var rows = results.Select((r, index) =>
        {
            if (invalidGraph || runId == null || r.Test == null || r.Execution == null || duplicateTests?.Contains(r.Test) == true ||
                duplicateExecutions.Contains(r.Execution) || links != null && !links.Contains(r) ||
                !definitions.TryGetValue((r.Test, r.Execution), out var method) || method == null)
                return new TrxRow(r.Test, r.Execution, null, null, null);
            var raw = method.GetAttribute("name");
            var type = SafeClass(method.GetAttribute("className"));
            var name = SafeMethod(raw);
            return new TrxRow(r.Test, r.Execution, type, name, VerificationOptions.FilterDigest(raw),
                completedFailure && Assertion(resultElements[index], ns, game, type, name));
        }).ToArray();
        return (runId, rows);
    }

    private static string? SafeClass(string value) => Regex.IsMatch(value, @"\APal\.[\w.]{1,200}\z") ? value : null;

    private static string? SafeMethod(string value)
    {
        var match = Regex.Match(value, @"\A([\p{L}_]\w{0,239}(?::[0-9]{1,10})?)(?:\s*\(.*\))?\z", RegexOptions.Singleline);
        return match.Success ? match.Groups[1].Value : null;
    }

    // The case reader stops at a colon. Keep the literal row suffix in TestMethod and rowEvidence,
    // but use a reader-safe label here. This label is never an identity key.
    private static string PublicName(TrxRow row)
    {
        if (row.ClassName == null || row.MethodName == null || row.MethodNameSha256 == null) return UnknownCase;
        var name = row.ClassName + "." + row.MethodName.Replace(":", "_row_", StringComparison.Ordinal);
        return name.All(c => char.IsLetterOrDigit(c) || c is '.' or '_') ? name : UnknownCase;
    }

    private const string BlameMarker = "PAL_GAME_BLAME_COMPLETE";

    // VSTest --blame-hang reports normal Game completion as a Warning. Only recognize the single
    // fixed notification; arbitrary text, including our own public marker, is not a source signal.
    internal static XmlElement? GameBlameCompletion(XmlDocument document, string check, bool projected)
    {
        if (!CiDeclaredRows.IsGdUnitCheck(check)) return null;
        var ns = TestReportEngine.TrxNamespaces(document);
        var summary = document.SelectSingleNode("/t:TestRun/t:ResultSummary", ns) as XmlElement;
        if (summary?.GetAttribute("outcome") != "Completed" ||
            summary.SelectSingleNode("t:Counters[@warning > 0]", ns) != null ||
            summary.SelectNodes("t:RunInfos/t:RunInfo[not(@outcome='Informational')]", ns) is not { Count: 1 } infos ||
            infos[0] is not XmlElement info || info.GetAttribute("outcome") != "Warning" ||
            info.Attributes.OfType<XmlAttribute>().Any(a => a.Name != "outcome" && (projected || a.Name is not ("timestamp" or "computerName"))) ||
            info.ChildNodes.Count != 1 || info.FirstChild is not XmlElement text || text.LocalName != "Text" ||
            text.NamespaceURI != info.NamespaceURI || text.HasAttributes || text.ChildNodes.Count != 1 || text.FirstChild is not XmlText)
            return null;
        const string message = "Data collector 'Blame' message: All tests finished running, Sequence file will not be generated.";
        return text.InnerText == (projected ? BlameMarker : message) ? info : null;
    }

    private static XElement RedactTrx(XmlDocument document, TrxRow[] rows, VerificationCase[] projected,
        IReadOnlyDictionary<XmlElement, VerificationCase> notices, XmlElement? completion)
    {
        var root = document.DocumentElement;
        if (root?.LocalName != "TestRun" || root.NamespaceURI != Trx.NamespaceName)
            throw new InvalidDataException("Unexpected TRX root.");
        var definitions = rows.Where(r => PublicName(r) != UnknownCase).ToDictionary(r => (r.TestId, r.ExecutionId));
        var index = 0;
        return Copy(root);

        XElement Copy(XmlElement source)
        {
            var tag = source.LocalName;
            var element = new XElement(Trx + tag);
            foreach (XmlAttribute attribute in source.Attributes)
            {
                if (attribute.NamespaceURI.Length != 0) continue;
                var key = attribute.LocalName;
                var value = attribute.Value;
                string? safe = (tag, key) switch
                {
                    ("Counters", "total" or "executed" or "passed" or "failed" or "error" or "timeout" or "aborted" or
                        "inconclusive" or "passedButRunAborted" or "notRunnable" or "notExecuted" or "disconnected" or "warning" or
                        "completed" or "inProgress" or "pending") when value.Length is > 0 and <= 10 && value.All(char.IsAsciiDigit) => value,
                    ("Times", "start" or "finish") when DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, out var time) => time.ToString("O"),
                    ("UnitTestResult", "duration") when TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var duration) => duration.ToString("c"),
                    ("TestRun" or "UnitTest" or "Execution", "id") or
                        ("UnitTestResult" or "TestEntry", "testId" or "executionId") when Guid.TryParse(value, out var id) => id.ToString(),
                    ("ResultSummary" or "RunInfo" or "UnitTestResult", "outcome") => Outcome(value),
                    _ => null,
                };
                if (safe != null) element.SetAttributeValue(key, safe);
            }
            if (tag == "UnitTestResult") element.SetAttributeValue("testName", projected[index++].Name);
            if (source == completion) element.Add(new XElement(Trx + "Text", BlameMarker));
            if (tag == "RunInfo" && notices.TryGetValue(source, out var notice))
            {
                element.SetAttributeValue("testId", notice.TestId);
                element.SetAttributeValue("executionId", notice.ExecutionId);
            }
            foreach (var child in source.ChildNodes.OfType<XmlElement>())
            {
                if (child.NamespaceURI == Trx.NamespaceName && (tag, child.LocalName) is
                    ("TestRun", "Times" or "Results" or "TestDefinitions" or "TestEntries" or "ResultSummary") or
                    ("Results", "UnitTestResult") or ("TestDefinitions", "UnitTest") or ("UnitTest", "Execution") or
                    ("TestEntries", "TestEntry") or
                    ("ResultSummary", "Counters" or "RunInfos") or ("RunInfos", "RunInfo"))
                    element.Add(Copy(child));
            }
            if (tag == "UnitTest" && element.Elements(Trx + "Execution").Count() == 1 &&
                definitions.TryGetValue(((string?)element.Attribute("id"), (string?)element.Element(Trx + "Execution")?.Attribute("id")), out var row))
                element.Add(new XElement(Trx + "TestMethod", new XAttribute("className", row.ClassName!), new XAttribute("name", row.MethodName!)));
            return element;
        }
    }
}
