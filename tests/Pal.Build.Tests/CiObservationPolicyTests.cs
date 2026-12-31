using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Pal.Build.Arch;
using Xunit;

namespace Pal.Build.Tests;

// Positive evidence is deliberately unreachable from CLI flags, environment and PR artifacts.
// Exercise the existing in-memory entry points without making the test assembly a trusted caller.
public sealed class CiObservationPolicyTests
{
    private static readonly JsonSerializerOptions Fixture = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static Type Contract(string name) => typeof(AffectedSelectionResult).Assembly.GetType("Pal.Build." + name, throwOnError: true)!;
    private static object Data(Type type, object value) => JsonSerializer.SerializeToElement(value, Fixture).Deserialize(type, Fixture)!;
    private static string Sha(char c) => new(c, 40);
    private static string Digest(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    private sealed class Registry<T>(object identity, T source)
    {
        public T? Lookup(object requested, string module) => module == "Menu" && identity.Equals(requested) ? source : default;
    }

    [Theory]
    [InlineData("matching", "NoHold", false)]
    [InlineData("different-head", "RecoveryOnly", true)]
    [InlineData("uncovered", "AuthorizedRecovery", true)]
    [InlineData("old-main", "AuthorizedRecovery", true)]
    [InlineData("ordinary-green", "AuthorizedRecovery", true)]
    [InlineData("reused-proof", "Blocked", true)]
    [InlineData("old-candidate", "Blocked", false)]
    [InlineData("incident-retry", "Blocked", false)]
    public void Recovery_OnlyIndependentCurrentAndCoveredProofCanLiftHold(string variant, string expected, bool open)
    {
        var evaluate = Contract("Commands.CiRecoveryPolicy").GetMethod("Evaluate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var args = evaluate.GetParameters().Select(p => p.ParameterType).ToArray();
        var change = new { pullRequest = 42, head = Sha('a'), testedCommit = Sha('b') };
        var original = new { issue = 744, failedRun = new { commit = Sha('c'), runId = 10, attempt = 1 } };
        var incident = new { id = original, failure = "Failed", cause = "Environment", modules = Array.Empty<string>(), origin = "Main" };
        var authorization = new { incident = original, reviewId = 100, change = variant == "different-head" ? change with { head = Sha('e') } : change };
        var resolution = new { authorization, reviewId = 101, mainFix = Sha('d') };
        var shared = new { id = new { issue = 745, failedRun = new { commit = Sha('e'), runId = 11, attempt = 1 } },
            cause = "SharedMechanism", modules = Array.Empty<string>(), origin = "Shadow" };
        var main = new { run = new { commit = variant == "old-main" ? Sha('f') : Sha('d'), runId = 12, attempt = 1 },
            source = variant == "ordinary-green" ? "Gate" : "Independent", covered = new[] { resolution }.Take(variant is "uncovered" or "different-head" ? 0 : 1) };
        var full = new { change, run = new { commit = variant == "old-candidate" ? Sha('f') : change.testedCommit,
            runId = variant switch { "incident-retry" => 11, "reused-proof" => 12, _ => 13 }, attempt = 2 } };
        var state = new { mainHead = Sha('d'), history = new object[] { new { incident, authorization, resolution }, new { incident = shared } },
            latestMain = main, admissions = Array.Empty<object>(), candidateFull = full };
        var result = evaluate.Invoke(null, [new[] { "Menu" }, Data(args[1], Array.Empty<object>()), Data(args[2], state), Data(args[3], change)]);
        var decision = JsonSerializer.SerializeToNode(result, Fixture)!;
        Assert.Equal(expected, decision["merge"]!.GetValue<string>());
        Assert.Equal(open, decision["openIncidents"]!.AsArray().Count != 0);
        Assert.True(decision["globalL3"]!.GetValue<bool>());
        Assert.True(decision["requireL3"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("fixed", false)]
    [InlineData("old-review", true)]
    [InlineData("old-run", true)]
    [InlineData("wrong-incident", true)]
    [InlineData("missing-regression", true)]
    [InlineData("duplicate-review", true)]
    public void Recovery_ReopeningOneModuleRequiresNewReviewCoveringAllRepairs(string variant, bool fused)
    {
        var evaluate = Contract("Commands.CiRecoveryPolicy").GetMethod("Evaluate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var args = evaluate.GetParameters().Select(p => p.ParameterType).ToArray();
        var missed = new { issue = 742, failedRun = new { commit = Sha('a'), runId = 10, attempt = 1 } };
        var incident = new { id = missed, cause = "SelectionMiss", modules = new[] { "Menu" }, origin = "Shadow" };
        var repair = new { shadowMiss = variant == "wrong-incident" ? missed with { issue = 743 } : missed,
            businessFix = Sha('b'), ruleFix = Sha('c'), regression = variant == "missing-regression" ? "" : Sha('d') };
        var admission = new { module = "Menu", reviewId = 7, run = new { commit = Sha('e'), runId = variant == "old-run" ? 10 : 12, attempt = 2 },
            covered = new[] { repair }.Take(variant == "old-review" ? 0 : 1) };
        var admissions = new List<object> { admission, admission with { module = "Audio", reviewId = 8, run = admission.run with { runId = 9 } } };
        if (variant == "duplicate-review") admissions.Add(admission);
        var state = new { mainHead = Sha('f'), history = new[] { new { incident, repair } }, admissions };
        foreach (var scope in new[] { new[] { "Menu", "Audio" }, new[] { "Audio" } })
        {
            var result = evaluate.Invoke(null, [scope, Data(args[1], Array.Empty<object>()), Data(args[2], state), null]);
            var decision = JsonSerializer.SerializeToNode(result, Fixture)!;
            Assert.Equal("NoHold", decision["merge"]!.GetValue<string>());
            Assert.Equal(fused && scope.Contains("Menu"), decision["requireL3"]!.GetValue<bool>());
            Assert.Equal(fused ? ["Menu"] : Array.Empty<string>(), decision["fusedModules"]!.AsArray().Select(m => m!.GetValue<string>()));
        }
    }

    [Theory]
    [InlineData("independent")]
    [InlineData("self-reported")]
    [InlineData("forged-source")]
    [InlineData("changed-filter")]
    [InlineData("changed-review")]
    [InlineData("changed-timing")]
    [InlineData("changed-history")]
    [InlineData("changed-rules")]
    [InlineData("old-attempt")]
    [InlineData("wrong-module")]
    [InlineData("wrong-impact")]
    [InlineData("duplicate-set")]
    [InlineData("wrong-owner")]
    [InlineData("wrong-root")]
    [InlineData("large-report")]
    public void Comparison_UsesIndependentContentAndPhysicalOwners(string variant)
    {
        const string union = "game:Menu|Mobile";
        string[] roots = ["core-unit", "gas-unit", "inventory-unit", "interaction-unit", "narrative-unit", "tabledata-unit", "rpg-unit", "analyzers-unit", "build-unit", "extract-unit", "solver-unit", "extract-integration", "solver-integration", "prepare", "game:*"];
        string[] preflight = ["unit-boundary", "repo-hygiene", "check-map"];
        string[] required = [.. preflight, "solution-build", "check-ledger", "check-tabledata", "resource-lint", .. roots];
        string[] selected = ["Menu", "Mobile"];
        // Invented module names are only for testing report pagination, not a business catalog.
        string[] modules = variant == "large-report" ? [.. selected, .. Enumerable.Range(3, 23).Select(i => $"Module{i}")] : selected;
        var git = new GitComparison("pull_request", Sha('a'), Sha('a'), Sha('b'), Sha('c'), []);
        var changes = new AffectedSelectionResult(2, "targeted", "RuleHit", [], [], [], ["game:Menu", "game:Mobile"])
            { Git = git, CandidateLevel = "L2", Modules = variant == "wrong-impact" ? ["Audio", "Mobile"] : modules };
        var candidate = Data(Contract("Testing.ShadowCandidate"), new
        {
            plan = new { options = new { }, baseCommit = git.MergeBase, changes, level = "L2", modules = variant == "wrong-module" ? ["Menu", "Audio"] : modules,
                required = preflight.Append("resource-lint").Append(union), allowedSkips = new { }, escalationReasons = Array.Empty<string>() },
            group = "Ordinary", reasons = new[] { "SharedImpact" },
            selections = selected.Select(set => new { check = union, fullCheck = variant == "wrong-root" && set == "Menu" ? "core-unit" : "game:*", set }),
            modules = modules.Select(id => new { id, boundary = "LowRisk", sets = new[] { id == "Menu" ? "Menu" : "Mobile" } }),
        });
        var identity = new { baseCommit = git.MergeBase, prHead = git.PullRequestHead, git.TestedCommit, runId = 123, attempt = 2,
            planVersion = 2, planSha256 = (string)candidate.GetType().GetMethod("Fingerprint")!.Invoke(candidate, null)! };
        var timing = new { source = Digest("times"), wallSec = 25, runnerMinutes = 1, extraWorkSec = 1, moduleExtraWorkSec = new Dictionary<string, double> { ["Menu"] = 1, ["Mobile"] = 1 } };
        object Set(string id, string check, params string[] keys) => new { id, check, coverage = "Complete",
            expected = keys.Select(key => new { id = key, parameterized = key is "menu-row" or "mobile-row" }) };
        object Row(string key, params string[] sets) => new { key, sets, outcome = "Passed", durationSec = 1 };
        var inventory = roots[..^1].Select(root => Set(root, root, root)).ToList();
        var rows = roots[..^1].Select(root => Row(root, root)).ToList();
        inventory.Add(Set("game:*", "game:*", "menu-row", "mobile-row", "other"));
        inventory.Add(Set("Menu", variant == "wrong-owner" ? "core-unit" : union, "menu-row"));
        inventory.Add(Set("Mobile", union, "mobile-row"));
        if (variant == "duplicate-set") inventory.Add(Set("Menu", union, "menu-row"));
        string[] extra = variant == "large-report" ? Enumerable.Range(1, 25).Select(i => $"Extra{i}").ToArray() : [];
        inventory.AddRange(extra.Select(id => Set(id, "game:" + id, "other")));
        rows.AddRange([Row("menu-row", "game:*", "Menu"), Row("mobile-row", "game:*", "Mobile"), Row("other", ["game:*", .. extra])]);
        var actual = new { identity, range = "FullCi", state = "Passed", reasons = new[] { "ShadowFullCi" }, required, executed = required,
            exemptions = new { }, unverified = Array.Empty<string>(), inventory, rows, timing };
        var evidence = new { identity, module = "Menu", rulesSource = Digest("rules"), ruleTestKeys = new[] { "build-unit" },
            historySource = Digest("history"), regressionKeys = new[] { "menu-row" }, filterSource = Digest("filter"),
            filtered = new[] { Row("menu-row", "Menu") }, reviewSource = Digest("review"), openMissIssues = Array.Empty<int>() };
        var compare = Contract("Testing.ShadowComparison").GetMethod("Compare")!;
        var args = compare.GetParameters().Select(p => p.ParameterType).ToArray();
        var binding = Data(args[0], identity);
        var lookup = args[4].GetMethod("Invoke")!;
        var source = Data(lookup.ReturnType, new { evidence, timing });
        var registry = Activator.CreateInstance(typeof(Registry<>).MakeGenericType(lookup.ReturnType), binding, source)!;
        var trusted = registry.GetType().GetMethod("Lookup")!.CreateDelegate(args[4], registry);
        var claim = JsonSerializer.SerializeToNode(evidence)!;
        var run = JsonSerializer.SerializeToNode(actual)!;
        switch (variant)
        {
            case "forged-source": claim["filterSource"] = Digest("different"); break;
            case "changed-filter": claim["filtered"]![0]!["durationSec"] = 2; break;
            case "changed-history": claim["regressionKeys"]![0] = "mobile-row"; break;
            case "changed-rules": claim["ruleTestKeys"]![0] = "core-unit"; break;
            case "changed-review": claim["openMissIssues"] = new JsonArray(742); break;
            case "changed-timing": run["timing"]!["wallSec"] = 26; break;
            case "old-attempt": claim["identity"]!["attempt"] = 1; break;
        }
        var result = compare.Invoke(null, [binding, candidate, Data(args[2], run), Data(args[3], new[] { claim }),
            variant == "self-reported" ? null : trusted])!;
        var json = (string)result.GetType().GetProperty("Json")!.GetValue(result)!;
        var report = JsonNode.Parse(json)!;
        var invalid = variant is "duplicate-set" or "wrong-owner" or "wrong-root" or "wrong-module" or "wrong-impact";
        Assert.Equal(invalid ? "unverified" : "compared", report["status"]!.GetValue<string>());
        var menu = report["modules"]![0]!;
        var ready = variant is "independent" or "large-report";
        Assert.True(menu["review"]!.GetValue<string>() == (ready ? "evidence-ready-for-review" : "retain-full"), menu["gaps"]!.ToString());
        Assert.Equal("retain-full", report["modules"]![1]!["review"]!.GetValue<string>());
        Assert.Contains("evidence-missing", report["modules"]![1]!["gaps"]!.ToString());
        if (variant is "changed-filter" or "forged-source") Assert.False(menu["filter"]!["filterBound"]!.GetValue<bool>());
        if (variant == "changed-history") Assert.False(menu["history"]!["historyBound"]!.GetValue<bool>());
        if (variant == "changed-review") Assert.False(menu["misses"]!["reviewBound"]!.GetValue<bool>());
        if (variant == "changed-rules") Assert.False(menu["rules"]!["rulesBound"]!.GetValue<bool>());
        if (variant == "changed-timing") Assert.False(menu["benefit"]!["timingBound"]!.GetValue<bool>());
        if (variant != "large-report") return;
        var markdown = (string)result.GetType().GetProperty("Markdown")!.GetValue(result)!;
        Assert.Contains(Digest(json), markdown);
        Assert.DoesNotContain("- set: `\"Extra25\"`", markdown);
        Assert.DoesNotContain("- module: `\"Module25\"`", markdown);
        Assert.Equal("Module25", report["modules"]![24]!["module"]!.GetValue<string>());
        Assert.Contains("evidence-missing", report["modules"]![24]!["gaps"]!.ToString());
        var last = report["sets"]!.AsArray().Last()!;
        Assert.Equal("Extra25", last["set"]!.GetValue<string>());
        Assert.Equal(Digest("other"), last["index"]![0]!["keySha256"]!.GetValue<string>());
    }
}
