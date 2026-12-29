using System.Text.RegularExpressions;
using System.Xml;
using Pal.Build.Commands;

namespace Pal.Build.Testing;

// The two Facts have the same runtime precondition. The solution inventory and the runner
// must establish it independently; neither a platform name nor a skip reason is permission.
internal static class CiExtractSkips
{
    internal const string Attribute = "Pal.Extract.Tests.CaseSensitiveFileSystemFactAttribute";
    internal const string Collision = "extract-temp-case-collision-v1";
    private const string Check = "extract-integration";
    private const string Reason = "Case-colliding files cannot coexist on this filesystem.";
    private static readonly (string Type, string Method)[] Facts =
    [
        ("Pal.Extract.Tests.InspectCliTests", "Inspect_rejects_ambiguous_case_insensitive_names"),
        ("Pal.Extract.Tests.ExportMapCliTests", "Export_map_rejects_case_ambiguous_archives"),
    ];

    internal static bool Eligible(string check, string type, string method) =>
        check == Check && Facts.Contains((type, method));

    // Run once before execution, under the same inherited temp root as the Extract test host.
    internal static bool CannotCoexist()
    {
        try
        {
            var directory = Directory.CreateTempSubdirectory("pal-ci-case-");
            var lower = Path.Combine(directory.FullName, "a");
            var upper = Path.Combine(directory.FullName, "A");
            try
            {
                File.WriteAllText(lower, "first");
                File.WriteAllText(upper, "second");
                return directory.GetFiles().Length == 1 && File.ReadAllText(lower) == "second" && File.ReadAllText(upper) == "second";
            }
            finally
            {
                File.Delete(lower);
                File.Delete(upper);
                directory.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ReadOriginalRows has already joined each result to its definition by both IDs. Match
    // original xUnit warnings in any order, then carry only these links across redaction.
    internal static bool Bind(string check, XmlDocument doc, CiDiagnosticBundle.TrxRow[] rows,
        Dictionary<XmlElement, VerificationCase>? projection = null)
    {
        if (check != Check) return false;
        var ns = TestReportEngine.TrxNamespaces(doc);
        var summary = doc.SelectSingleNode("/t:TestRun/t:ResultSummary", ns) as XmlElement;
        if (summary?.GetAttribute("outcome") != "Completed" || summary.SelectSingleNode("t:Counters[@warning > 0]", ns) != null)
            return false;
        var results = doc.SelectNodes("/t:TestRun/t:Results/t:UnitTestResult", ns)!.OfType<XmlElement>().ToArray();
        var notices = summary.SelectNodes("t:RunInfos/t:RunInfo[not(@outcome='Informational')]", ns)!.OfType<XmlElement>().ToArray();
        if (results.Length != rows.Length || notices.Length != Facts.Length) return false;
        var skipped = new Dictionary<string, VerificationCase>(StringComparer.Ordinal);
        for (var i = 0; i < results.Length; i++)
        {
            var result = results[i];
            if (result.GetAttribute("outcome") == "Passed") continue;
            var row = rows[i];
            if (result.GetAttribute("outcome") != "NotExecuted" || row.ClassName is not { } type || row.MethodName is not { } method ||
                !Eligible(check, type, method) || row.MethodNameSha256 != VerificationOptions.FilterDigest(method) ||
                row.TestId != CiXunitRowId.ForCase(VerificationPlan.TestProjectName(Check)!, type, method).ToString() ||
                !skipped.TryAdd(type + "." + method, VerificationCase.Read(result))) return false;
            if (projection != null && (result.SelectNodes("t:Output/t:ErrorInfo/t:Message", ns) is not { Count: 1 } messages ||
                messages[0] is not XmlElement message || message.ChildNodes.Count != 1 || message.FirstChild is not XmlText ||
                message.InnerText != Reason || message.ParentNode!.ChildNodes.Count != 1 || result.SelectNodes(".//t:ErrorInfo", ns)!.Count != 1))
                return false;
        }
        if (skipped.Count != Facts.Length) return false;
        var links = new Dictionary<XmlElement, VerificationCase>();
        foreach (var info in notices)
        {
            if (info.GetAttribute("outcome") != "Warning") return false;
            if (projection == null)
            {
                if (info.HasChildNodes || info.Attributes.Count != 3) return false;
                var pair = skipped.SingleOrDefault(p => p.Value.TestId == info.GetAttribute("testId") &&
                    p.Value.ExecutionId == info.GetAttribute("executionId"));
                if (pair.Key == null || !skipped.Remove(pair.Key)) return false;
                continue;
            }
            if (info.Attributes.OfType<XmlAttribute>().Any(a => a.Name is not ("outcome" or "timestamp" or "computerName")) ||
                info.ChildNodes.Count != 1 || info.FirstChild is not XmlElement text || text.LocalName != "Text" ||
                text.NamespaceURI != info.NamespaceURI || text.HasAttributes || text.ChildNodes.Count != 1 || text.FirstChild is not XmlText)
                return false;
            var match = Regex.Match(text.InnerText, @"\A\[xUnit\.net [0-9]{2}:[0-5][0-9]:[0-5][0-9]\.[0-9]{2}\]     (Pal\.[\w.]{1,441}) \[SKIP\]\z");
            if (!match.Success || !skipped.Remove(match.Groups[1].Value, out var item)) return false;
            links.Add(info, item);
        }
        if (projection != null) foreach (var pair in links) projection.Add(pair.Key, pair.Value);
        return skipped.Count == 0;
    }
}
