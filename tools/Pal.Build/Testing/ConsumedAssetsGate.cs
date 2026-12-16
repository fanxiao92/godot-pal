using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pal.Build.Testing;

public sealed record ConsumedAssetsContractEntry(string Category, int Id, int MinHits);

public sealed record ConsumedAssetsGateResult(
    bool Passed,
    string ProfileLabel,
    int CheckedContracts,
    int LitCount,
    int TotalTrackedFrames,
    IReadOnlyList<int> UnlitFrames,
    IReadOnlyList<string> Failures,
    string CoverageLine);

public static partial class ConsumedAssetsGate
{
    private static readonly string[] ValidDomains = ["title", "battle", "menu"];

    [GeneratedRegex(@"[A-Za-z]:\\", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsAbsolutePathRegex();

    [GeneratedRegex(@"^consumedAssetsProfiles\s*:\s*(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex ConsumedProfilesKeyRegex();

    [GeneratedRegex(@"^\s+-\s*(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex YamlSequenceItemRegex();

    [GeneratedRegex(@"^\s*($|#)", RegexOptions.CultureInvariant)]
    private static partial Regex YamlBlankOrCommentRegex();

    public static IReadOnlyList<string> ResolveE2ELayerCProfiles(string? scenarioOpt, IReadOnlyList<string> scenarioFiles)
    {
        if (string.IsNullOrWhiteSpace(scenarioOpt) ||
            string.Equals(scenarioOpt.Trim(), "all", StringComparison.OrdinalIgnoreCase))
        {
            return ["title", "battle", "menu"];
        }

        var union = new List<string>();
        foreach (var file in scenarioFiles)
        {
            if (!File.Exists(file))
            {
                throw new InvalidOperationException($"Layer C contract resolution failed: scenario YAML not found: {file}");
            }

            var lines = File.ReadAllLines(file, Encoding.UTF8);
            var declared = new List<string>();
            var foundKey = false;

            for (var i = 0; i < lines.Length; i++)
            {
                var match = ConsumedProfilesKeyRegex().Match(lines[i]);
                if (!match.Success)
                {
                    continue;
                }

                foundKey = true;
                var rawRest = StripInlineComment(match.Groups[1].Value).Trim();
                if (rawRest.StartsWith('[') && rawRest.EndsWith(']'))
                {
                    var inner = rawRest[1..^1];
                    foreach (var item in inner.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var tok = item.Trim().Trim('\'', '"').ToLowerInvariant();
                        if (!string.IsNullOrWhiteSpace(tok))
                        {
                            declared.Add(tok);
                        }
                    }
                }
                else if (string.IsNullOrWhiteSpace(rawRest))
                {
                    for (var j = i + 1; j < lines.Length; j++)
                    {
                        var itemMatch = YamlSequenceItemRegex().Match(lines[j]);
                        if (itemMatch.Success)
                        {
                            var tok = StripInlineComment(itemMatch.Groups[1].Value).Trim().Trim('\'', '"').ToLowerInvariant();
                            if (!string.IsNullOrWhiteSpace(tok))
                            {
                                declared.Add(tok);
                            }
                        }
                        else if (YamlBlankOrCommentRegex().IsMatch(lines[j]))
                        {
                            continue;
                        }
                        else
                        {
                            break;
                        }
                    }
                }
                else
                {
                    var tok = rawRest.Trim('\'', '"').ToLowerInvariant();
                    if (!string.IsNullOrWhiteSpace(tok))
                    {
                        declared.Add(tok);
                    }
                }

                break;
            }

            if (!foundKey || declared.Count == 0)
            {
                throw new InvalidOperationException(
                    $"Layer C contract violation: E2E scenario '{file}' must explicitly declare non-empty consumedAssetsProfiles (combination of title/menu/battle).");
            }

            foreach (var d in declared)
            {
                if (!ValidDomains.Contains(d, StringComparer.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Layer C contract violation: E2E scenario '{file}' declares unsupported consumedAssetsProfiles entry '{d}' (expected title/menu/battle).");
                }

                if (!union.Contains(d, StringComparer.Ordinal))
                {
                    union.Add(d);
                }
            }
        }

        if (union.Count == 0)
        {
            throw new InvalidOperationException("Layer C contract violation: no consumedAssetsProfiles resolved for scenarios.");
        }

        return union;
    }

    public static ConsumedAssetsGateResult Validate(
        string consumedJsonPath,
        IReadOnlyList<string>? profiles = null,
        string profile = "all",
        string? contractJsonPath = null,
        TextWriter? output = null)
    {
        if (!File.Exists(consumedJsonPath))
        {
            throw new InvalidOperationException($"Consumed assets report missing: {consumedJsonPath}");
        }

        var rawText = File.ReadAllText(consumedJsonPath, Encoding.UTF8);
        if (WindowsAbsolutePathRegex().IsMatch(rawText) ||
            rawText.Contains("/Users/", StringComparison.Ordinal) ||
            rawText.Contains("/home/", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Sanitization violation: consumed-assets.json must not contain machine-local absolute paths.");
        }

        using var doc = JsonDocument.Parse(rawText);
        var root = doc.RootElement;
        if (!root.TryGetProperty("formatVersion", out var fvProp) ||
            fvProp.ValueKind != JsonValueKind.Number ||
            !fvProp.TryGetInt32(out var formatVersion) ||
            formatVersion != 1)
        {
            var rawFv = root.TryGetProperty("formatVersion", out var p) ? p.ToString() : "<missing>";
            throw new InvalidOperationException($"Unsupported consumed-assets.json formatVersion: {rawFv}");
        }

        var required = new List<ConsumedAssetsContractEntry>();
        var effectiveProfileLabel = profile;

        if (!string.IsNullOrWhiteSpace(contractJsonPath))
        {
            if (!File.Exists(contractJsonPath))
            {
                throw new InvalidOperationException($"Custom contract JSON not found: {contractJsonPath}");
            }

            using var contractDoc = JsonDocument.Parse(File.ReadAllText(contractJsonPath, Encoding.UTF8));
            if (contractDoc.RootElement.TryGetProperty("required", out var reqArr) && reqArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var req in reqArr.EnumerateArray())
                {
                    var cat = req.GetProperty("category").GetString() ?? string.Empty;
                    var id = req.GetProperty("id").GetInt32();
                    var minHits = req.TryGetProperty("minHits", out var mh) && mh.TryGetInt32(out var mv) ? mv : 1;
                    required.Add(new ConsumedAssetsContractEntry(cat, id, minHits));
                }
            }
        }
        else if ((profiles is { Count: > 0 }) || !string.Equals(profile, "summary", StringComparison.OrdinalIgnoreCase))
        {
            IReadOnlyList<string> rawList = profiles is { Count: > 0 }
                ? profiles
                : string.Equals(profile, "all", StringComparison.OrdinalIgnoreCase)
                    ? ["title", "battle", "menu"]
                    : [profile];

            var expanded = new List<string>();
            foreach (var item in rawList)
            {
                foreach (var rawToken in item.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var token = rawToken.Trim().ToLowerInvariant();
                    if (string.IsNullOrWhiteSpace(token))
                    {
                        continue;
                    }

                    if (string.Equals(token, "all", StringComparison.Ordinal))
                    {
                        foreach (var d in ValidDomains)
                        {
                            if (!expanded.Contains(d, StringComparer.Ordinal))
                            {
                                expanded.Add(d);
                            }
                        }
                    }
                    else if (ValidDomains.Contains(token, StringComparer.Ordinal))
                    {
                        if (!expanded.Contains(token, StringComparer.Ordinal))
                        {
                            expanded.Add(token);
                        }
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            $"Unsupported Layer C consumed-assets profile: '{token}'. Expected one of: title, battle, menu, all.");
                    }
                }
            }

            if (expanded.Count == 0)
            {
                throw new InvalidOperationException(
                    "Layer C consumed-assets gate requires at least one domain profile (title, battle, menu).");
            }

            effectiveProfileLabel = expanded.Count == 3 ? "all" : string.Join('+', expanded);
            foreach (var p in expanded)
            {
                switch (p)
                {
                    case "title":
                        required.Add(new ConsumedAssetsContractEntry("fbp", 2, 1));
                        required.Add(new ConsumedAssetsContractEntry("uiSlice", 44, 1));
                        break;
                    case "battle":
                        required.Add(new ConsumedAssetsContractEntry("uiSlice", 18, 1));
                        required.Add(new ConsumedAssetsContractEntry("uiSlice", 40, 1));
                        required.Add(new ConsumedAssetsContractEntry("uiSlice", 66, 1));
                        break;
                    case "menu":
                        required.Add(new ConsumedAssetsContractEntry("uiSlice", 0, 1));
                        required.Add(new ConsumedAssetsContractEntry("uiSlice", 69, 1));
                        break;
                }
            }
        }

        root.TryGetProperty("categories", out var categoriesEl);
        var failures = new List<string>();
        foreach (var req in required)
        {
            var hits = GetHitCount(categoriesEl, req.Category, req.Id);
            if (hits < req.MinHits)
            {
                failures.Add($"{req.Category}#{req.Id} (hits={hits}, required>={req.MinHits})");
            }
        }

        var litCount = 0;
        var totalTracked = 71;
        var unlitFrames = new List<int>();
        if (root.TryGetProperty("uiSpriteSummary", out var uiEl) && uiEl.ValueKind == JsonValueKind.Object)
        {
            if (uiEl.TryGetProperty("litCount", out var lc) && lc.TryGetInt32(out var lcVal))
            {
                litCount = lcVal;
            }

            if (uiEl.TryGetProperty("totalTrackedFrames", out var tt) && tt.TryGetInt32(out var ttVal))
            {
                totalTracked = ttVal;
            }

            if (uiEl.TryGetProperty("unlitFrames", out var uf) && uf.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in uf.EnumerateArray())
                {
                    if (item.TryGetInt32(out var frameId))
                    {
                        unlitFrames.Add(frameId);
                    }
                }
            }
        }

        var coverageLine = $"Layer C Consumed Assets Coverage: gpSpriteUI {litCount}/{totalTracked} lit; unlit=[{string.Join(',', unlitFrames)}]";
        var writer = output ?? TextWriter.Null;
        writer.WriteLine(coverageLine);

        if (failures.Count > 0)
        {
            throw new InvalidOperationException(
                $"Layer C consumed-assets gate FAILED (profile={effectiveProfileLabel}): missing required hits: {string.Join(", ", failures)}");
        }

        writer.WriteLine($"PASS Layer C consumed-assets gate (profile={effectiveProfileLabel}, checked={required.Count} required asset contracts).");
        return new ConsumedAssetsGateResult(
            Passed: true,
            ProfileLabel: effectiveProfileLabel,
            CheckedContracts: required.Count,
            LitCount: litCount,
            TotalTrackedFrames: totalTracked,
            UnlitFrames: unlitFrames,
            Failures: failures,
            CoverageLine: coverageLine);
    }

    private static int GetHitCount(JsonElement categories, string category, int assetId)
    {
        if (categories.ValueKind != JsonValueKind.Object)
        {
            return 0;
        }

        if (!categories.TryGetProperty(category, out var catEl) || catEl.ValueKind != JsonValueKind.Object)
        {
            return 0;
        }

        var idKey = assetId.ToString(CultureInfo.InvariantCulture);
        if (!catEl.TryGetProperty(idKey, out var valEl) || !valEl.TryGetInt32(out var count))
        {
            return 0;
        }

        return count;
    }

    private static string StripInlineComment(string text)
    {
        var idx = text.IndexOf('#');
        return idx >= 0 ? text[..idx] : text;
    }
}
