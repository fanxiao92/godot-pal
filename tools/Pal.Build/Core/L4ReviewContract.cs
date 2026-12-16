using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pal.Build.Core;

public sealed record L4ReviewCounts(int P0, int P1, int P2, int Exempt, bool P0P1Zeroed);

public sealed record L4ReviewValidationResult(
    bool Valid,
    IReadOnlyList<string> Errors,
    L4ReviewCounts Counts);

public static partial class L4ReviewContract
{
    private static readonly HashSet<string> AllowedSeverities = new(StringComparer.Ordinal)
    {
        "P0",
        "P1",
        "P2",
        "Exempt",
    };

    private static readonly string[] RequiredProperties =
    [
        "bundleManifest",
        "commitSha",
        "reviewedAtUtc",
        "anchorsChecked",
        "findings",
        "summary",
    ];

    public static L4ReviewValidationResult Validate(JsonElement report)
    {
        var errors = new List<string>();
        if (report.ValueKind != JsonValueKind.Object)
        {
            errors.Add("L4 review report root must be a JSON object.");
            return new L4ReviewValidationResult(false, errors, new L4ReviewCounts(0, 0, 0, 0, true));
        }

        if (!report.TryGetProperty("schemaVersion", out var schemaVerProp) ||
            schemaVerProp.ValueKind != JsonValueKind.Number ||
            !schemaVerProp.TryGetInt32(out var schemaVersion) ||
            schemaVersion != 1)
        {
            errors.Add("schemaVersion must be 1.");
        }

        foreach (var req in RequiredProperties)
        {
            if (!report.TryGetProperty(req, out _))
            {
                errors.Add($"Missing required property '{req}'.");
            }
        }

        var serialized = JsonSerializer.Serialize(report);
        if (WindowsPrivateUserPathRegex().IsMatch(serialized) ||
            serialized.Contains("/Users/", StringComparison.Ordinal) ||
            serialized.Contains("/home/", StringComparison.Ordinal))
        {
            errors.Add("L4 review report must not contain private absolute user paths.");
        }

        var p0 = 0;
        var p1 = 0;
        var p2 = 0;
        var exempt = 0;

        if (report.TryGetProperty("findings", out var findingsProp) && findingsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var finding in findingsProp.EnumerateArray())
            {
                var sev = finding.ValueKind == JsonValueKind.Object &&
                          finding.TryGetProperty("severity", out var sevProp) &&
                          sevProp.ValueKind == JsonValueKind.String
                    ? sevProp.GetString() ?? string.Empty
                    : string.Empty;

                if (!AllowedSeverities.Contains(sev))
                {
                    errors.Add($"Invalid finding severity '{sev}'. Allowed: P0, P1, P2, Exempt.");
                }

                switch (sev)
                {
                    case "P0":
                        p0++;
                        break;
                    case "P1":
                        p1++;
                        break;
                    case "P2":
                        p2++;
                        break;
                    case "Exempt":
                        exempt++;
                        break;
                }
            }
        }

        if (report.TryGetProperty("summary", out var summaryProp) && summaryProp.ValueKind == JsonValueKind.Object)
        {
            ValidateCount(summaryProp, "p0Count", p0, "P0", errors);
            ValidateCount(summaryProp, "p1Count", p1, "P1", errors);
            ValidateCount(summaryProp, "p2Count", p2, "P2", errors);
            ValidateCount(summaryProp, "exemptCount", exempt, "Exempt", errors);

            var expectedZeroed = p0 == 0 && p1 == 0;
            var actualZeroed = summaryProp.TryGetProperty("p0P1Zeroed", out var zeroedProp) &&
                               zeroedProp.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                               zeroedProp.GetBoolean();
            if (actualZeroed != expectedZeroed)
            {
                errors.Add($"summary.p0P1Zeroed ({actualZeroed}) does not match expected ({expectedZeroed}).");
            }
        }

        var counts = new L4ReviewCounts(p0, p1, p2, exempt, p0 == 0 && p1 == 0);
        return new L4ReviewValidationResult(errors.Count == 0, errors, counts);
    }

    public static string FormatMarkdown(JsonElement report)
    {
        var check = Validate(report);
        if (!check.Valid)
        {
            throw new InvalidOperationException($"Invalid L4 review report: {string.Join("; ", check.Errors)}");
        }

        var commitSha = GetStringOrEmpty(report, "commitSha");
        var reviewedAtUtc = GetStringOrEmpty(report, "reviewedAtUtc");

        var sb = new StringBuilder();
        sb.AppendLine("## L4 Visual Review & Reference Oracle Summary (Sanitized)");
        sb.AppendLine();
        sb.AppendLine($"- **Commit**: `{commitSha}`");
        sb.AppendLine($"- **Reviewed At (UTC)**: {reviewedAtUtc}");
        sb.AppendLine($"- **Severity Counts**: P0={check.Counts.P0}, P1={check.Counts.P1}, P2={check.Counts.P2}, Exempt={check.Counts.Exempt}");
        sb.AppendLine($"- **P0/P1 Zeroed**: {(check.Counts.P0P1Zeroed ? "YES" : "NO")}");
        sb.AppendLine();

        if (report.TryGetProperty("anchorsChecked", out var anchorsProp) &&
            anchorsProp.ValueKind == JsonValueKind.Array &&
            anchorsProp.GetArrayLength() > 0)
        {
            sb.AppendLine("### Reference Oracle Anchors");
            sb.AppendLine("| Anchor | Segment | Visual | State | Audio | Verdict |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach (var anchor in anchorsProp.EnumerateArray())
            {
                sb.AppendLine(
                    $"| {GetStringOrEmpty(anchor, "anchorId")} | {GetStringOrEmpty(anchor, "segment")} | " +
                    $"{GetStringOrEmpty(anchor, "visual")} | {GetStringOrEmpty(anchor, "state")} | " +
                    $"{GetStringOrEmpty(anchor, "audio")} | {GetStringOrEmpty(anchor, "verdict")} |");
            }

            sb.AppendLine();
        }

        if (report.TryGetProperty("findings", out var findingsProp) &&
            findingsProp.ValueKind == JsonValueKind.Array &&
            findingsProp.GetArrayLength() > 0)
        {
            sb.AppendLine("### Findings");
            sb.AppendLine("| ID | Checkpoint | Severity | Oracle Arbitrated | Summary |");
            sb.AppendLine("| --- | --- | --- | --- | --- |");
            foreach (var finding in findingsProp.EnumerateArray())
            {
                sb.AppendLine(
                    $"| {GetStringOrEmpty(finding, "id")} | {GetStringOrEmpty(finding, "checkpointId")} | " +
                    $"{GetStringOrEmpty(finding, "severity")} | {GetScalarString(finding, "oracleArbitrated")} | " +
                    $"{GetStringOrEmpty(finding, "summary")} |");
            }
        }
        else
        {
            sb.AppendLine("_No P0/P1/P2 findings recorded._");
        }

        return sb.ToString();
    }

    private static void ValidateCount(
        JsonElement summaryObj,
        string propName,
        int expected,
        string severityLabel,
        List<string> errors)
    {
        var actual = summaryObj.TryGetProperty(propName, out var prop) &&
                     prop.ValueKind == JsonValueKind.Number &&
                     prop.TryGetInt32(out var val)
            ? val
            : -1;
        if (actual != expected)
        {
            errors.Add($"summary.{propName} ({actual}) does not match findings {severityLabel} count ({expected}).");
        }
    }

    private static string GetStringOrEmpty(JsonElement obj, string propName)
    {
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propName, out var prop) &&
            prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    private static string GetScalarString(JsonElement obj, string propName)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(propName, out var prop))
        {
            return string.Empty;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString() ?? string.Empty,
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => prop.GetRawText(),
            _ => string.Empty,
        };
    }

    [GeneratedRegex(@"[A-Za-z]:\\\\Users\\\\", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsPrivateUserPathRegex();
}
