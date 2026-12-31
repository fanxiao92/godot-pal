using System.CommandLine;
using System.Text;
using System.Text.Json;
using System.Xml;
using Pal.Build.Cli;
using Pal.Build.Core;
using Pal.Build.Testing;
using static Pal.Build.Testing.TestReportEngine;

namespace Pal.Build.Commands;

public sealed class ReportCommandModule : IPalCommandModule
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var fromOption = new Option<string[]>("--from")
        {
            Description = "Artifact directory containing run-summary.json (repeatable).",
            AllowMultipleArgumentsPerToken = true,
        };

        var formatOption = new Option<string>("--format")
        {
            Description = "Report format: pr-comment or summary (default: pr-comment).",
            DefaultValueFactory = _ => "pr-comment",
        };
        formatOption.AcceptOnlyFromAmong("pr-comment", "summary");

        var reportCommand = new Command("report", "Render Markdown summary / PR evidence comment from run-summary.json & TRX.");
        reportCommand.Options.Add(fromOption);
        reportCommand.Options.Add(formatOption);

        reportCommand.SetAction(parseResult =>
        {
            string? repoRoot = null;
            var emitJson = parseResult.GetValue(globalOptions.Json);
            var diagnostic = "Cannot resolve the report repository root.";
            try
            {
                repoRoot = RepoRootResolver.Resolve(parseResult.GetValue(globalOptions.RepoRoot));
                diagnostic = "Invalid report options; supply at least one --from <artifacts-dir>.";
                var outFileArg = parseResult.GetValue(globalOptions.Out);
                var fromDirs = parseResult.GetValue(fromOption) ?? Array.Empty<string>();
                var format = parseResult.GetValue(formatOption) ?? "pr-comment";
                if (fromDirs.Length == 0) throw new InvalidOperationException(diagnostic);

                var summaries = new List<JsonElement>();
                var legacyDiagnostics = new StringBuilder();
                var runIds = new HashSet<Guid>();
                var boundJobs = new HashSet<string>(StringComparer.Ordinal);
                CiBatchIdentity? batch = null;
                CiBatchReplay? replay = null;
                var trxFailures = new List<TrxFailure>();
                var timings = new TrxTimingReport();

                for (var i = 0; i < fromDirs.Length; i++)
                {
                    diagnostic = $"Cannot read run-summary.json for input {i + 1}.";
                    var fullDir = RepoRootResolver.ResolvePathUnderRoot(repoRoot, fromDirs[i]);
                    var sumFile = Path.Combine(fullDir, "run-summary.json");
                    using var doc = JsonDocument.Parse(File.ReadAllText(sumFile, Encoding.UTF8),
                        new JsonDocumentOptions { AllowDuplicateProperties = false });
                    var root = doc.RootElement.Clone();
                    var hasVerification = root.TryGetProperty("verification", out var verification);
                    var command = root.TryGetProperty("command", out var label) ? label.GetString() ?? string.Empty : string.Empty;
                    var status = root.GetProperty("status").GetString();
                    diagnostic = $"Invalid command or missing verification evidence for input {i + 1}.";
                    if (!hasVerification && VerificationRun.IsVerification(command))
                    {
                        // exitCode and verification were introduced together. Pre-v1 runs are diagnostics only.
                        if (status is not ("failed" or "error" or "preview") &&
                            (status != "passed" || root.TryGetProperty("exitCode", out _) || root.TryGetProperty("testScope", out _)))
                            throw new InvalidOperationException(diagnostic);
                        // One row per input, without the original error text, paths or adapter messages.
                        double? durationSec = ValidDuration(root) ? root.GetProperty("durationSec").GetDouble() : null;
                        summaries.Add(JsonSerializer.SerializeToElement(new { command, status, durationSec }));
                        if (status != "preview") legacyDiagnostics.Append(LegacyDiagnostics(fullDir, command, root, i + 1));
                        continue;
                    }
                    if (!hasVerification && status is not ("failed" or "error" or "preview") && !IsRegisteredCommand(rootCommand, command))
                        throw new InvalidOperationException(diagnostic);
                    if (!hasVerification && !root.TryGetProperty("testScope", out _) &&
                        command is ("test unit" or "test integration" or "test game") &&
                        (status == "filtered" || string.Equals(status, "passed", StringComparison.OrdinalIgnoreCase)))
                    {
                        diagnostic = $"Contradictory legacy direct test scope, exit code or error for input {i + 1}.";
                        if (status == "filtered" ||
                            root.TryGetProperty("steps", out var legacySteps) && legacySteps.EnumerateArray().Any(step =>
                                step.TryGetProperty("name", out var name) && name.GetString() == "Game regression inventory"))
                            throw new InvalidOperationException(diagnostic);
                        if ((root.TryGetProperty("exitCode", out var exit) &&
                                (exit.ValueKind != JsonValueKind.Number || !exit.TryGetInt32(out var code) || code != 0)) ||
                            (root.TryGetProperty("errorMsg", out var errorMsg) && !string.IsNullOrWhiteSpace(errorMsg.GetString())))
                            throw new InvalidOperationException(diagnostic);
                    }
                    summaries.Add(root);
                    diagnostic = $"Invalid verification plan, duration or TRX evidence for input {i + 1}.";

                    // Verification summaries already contain sanitized cases; never republish raw adapter diagnostics.
                    if (hasVerification)
                    {
                        diagnostic = $"Invalid, duplicate or mixed CI batch for input {i + 1}.";
                        var recorded = CiJobBinding.ReadRecorded(root, out var job);
                        if (recorded != null)
                        {
                            batch ??= recorded;
                            if (batch != recorded || !boundJobs.Add(job)) throw new InvalidOperationException(diagnostic);
                            replay ??= new CiBatchReplay(batch);
                        }
                        diagnostic = $"Invalid verification plan, duration or TRX evidence for input {i + 1}.";
                        if ((recorded != null || IsSuccessful(status)) && !runIds.Add(verification.GetProperty("runId").GetGuid()))
                            throw new InvalidOperationException("Duplicate verification run ID in report.");
                        if (recorded != null && IsSuccessful(status))
                        {
                            CiJobBinding.RequirePassed(root);
                            replay!.Replay(fullDir, job, verification.GetProperty("runId").GetGuid(), root, false, CancellationToken.None, timings);
                        }
                        else ReadBoundResults(fullDir, root, verification, timings);
                    }
                    else if (status is not ("failed" or "error") && root.TryGetProperty("testScope", out var directScope))
                    {
                        ReadDirectResults(fullDir, root, command, directScope, timings);
                    }
                    else if (root.TryGetProperty("trxFiles", out var trxArr) && trxArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var relTrxEl in trxArr.EnumerateArray())
                        {
                            var relTrx = relTrxEl.GetString();
                            if (string.IsNullOrWhiteSpace(relTrx))
                            {
                                continue;
                            }

                            var trxFull = RepoRootResolver.ResolvePathUnderRoot(fullDir, relTrx);
                            if (root.TryGetProperty("testScope", out var scope) && scope.GetProperty("filtered").GetBoolean())
                            {
                                // Never republish failure text from a private filter.
                                TestReportEngine.ReadTrxSummary(trxFull, null, timings, requireCases: true);
                            }
                            else
                            {
                                trxFailures.AddRange(TestReportEngine.ReadTrxFailures(trxFull, timings));
                            }
                        }
                    }
                }

                if (batch != null && boundJobs.Count != summaries.Count)
                {
                    diagnostic = "Bound Actions artifacts cannot be combined with unbound reports.";
                    throw new InvalidOperationException(diagnostic);
                }
                diagnostic = "Cannot render report from the supplied summaries.";
                var markdown = TestReportEngine.FormatMarkdownReport(summaries, string.Empty, format, trxFailures);
                markdown += replay?.OfflineSummary() + timings.Markdown() + legacyDiagnostics.ToString();

                if (!string.IsNullOrWhiteSpace(outFileArg))
                {
                    diagnostic = "Cannot write report; check the output location.";
                    var outFile = RepoRootResolver.ResolvePathUnderRoot(repoRoot, outFileArg);
                    var parent = Path.GetDirectoryName(outFile);
                    if (!string.IsNullOrWhiteSpace(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }

                    File.WriteAllText(outFile, markdown, Utf8NoBom);
                    executor.Io.StdOut.WriteLine("Report written.");
                }
                else
                {
                    executor.Io.StdOut.Write(markdown);
                }

                return 0;
            }
            catch (Exception ex)
            {
                // Paths, JSON tokens and adapter diagnostics can all be present in exception messages.
                var error = $"{diagnostic} ({ex.GetType().Name})";
                executor.Io.StdErr.WriteLine($"pal report error: {error}");
                PalCliApp.PersistEvidenceError(executor.Io, "report", error, emitJson, repoRoot);
                return 1;
            }
        });

        rootCommand.Subcommands.Add(reportCommand);
    }

    private static bool IsSuccessful(string? status) => status is "passed" or "filtered" or "no-tests";

    private static bool IsRegisteredCommand(RootCommand root, string label)
    {
        Command current = root;
        foreach (var name in label.Split(' '))
        {
            var child = current.Subcommands.FirstOrDefault(c => !c.Hidden && c.Name == name);
            if (child == null) return false;
            current = child;
        }
        return !current.Subcommands.Any();
    }

    private static string LegacyDiagnostics(string directory, string command, JsonElement summary, int input)
    {
        var timings = new TrxTimingReport();
        long failures = 0;
        var unavailable = 0;
        if (summary.TryGetProperty("trxFiles", out var files) && files.ValueKind == JsonValueKind.Array)
        {
            foreach (var file in files.EnumerateArray())
            {
                var relative = file.ValueKind == JsonValueKind.String ? file.GetString() : null;
                if (string.IsNullOrWhiteSpace(relative))
                {
                    unavailable++;
                    continue;
                }
                try
                {
                    var path = RepoRootResolver.ResolvePathUnderRoot(directory, relative);
                    failures += TestReportEngine.ReadTrxSummary(path, null, timings).Failed;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Xml.XmlException)
                {
                    // Missing or incomplete historical TRX must not hide the original failure.
                    unavailable++;
                }
            }
        }
        var result = summary.GetProperty("status").GetString() == "passed" ? "UNVERIFIED" : "FAIL";
        return $"\n### 未绑定诊断：输入 {input} `{command}` — {result}\n\n无受测提交绑定。TRX 失败计数：{failures}，不可读文件：{unavailable}。\n" + timings.Markdown();
    }

    private static void ReadDirectResults(string directory, JsonElement summary, string command, JsonElement recorded, TrxTimingReport timings)
    {
        var scope = recorded.Deserialize<DirectTestScope>(JsonSerializerOptions.Web);
        var status = summary.GetProperty("status").GetString();
        if (status is not ("passed" or "filtered") || summary.GetProperty("exitCode").GetInt32() != 0 ||
            summary.GetProperty("errorMsg").ValueKind != JsonValueKind.Null || !ValidDuration(summary) ||
            scope == null || scope.Categories == null ||
            (scope.FilterSha256 is { } digest && (digest.Length != 64 || !digest.All(char.IsAsciiHexDigitUpper))) ||
            !JsonElement.DeepEquals(recorded, JsonSerializer.SerializeToElement(scope, JsonSerializerOptions.Web)))
            throw new InvalidOperationException("Invalid direct test scope or result.");

        var checks = DirectTestChecks(command, scope);
        var files = summary.GetProperty("trxFiles");
        var steps = summary.GetProperty("steps");
        var inventory = scope.GameManifestSha256 != null;
        if (files.GetArrayLength() != checks.Length || steps.GetArrayLength() != checks.Length + (inventory ? 1 : 0) ||
            inventory && command != "test game" || !inventory && status != "passed")
            throw new InvalidOperationException("Direct test scope disagrees with project steps or TRX list.");

        long total = 0, passed = 0;
        for (var i = 0; i < checks.Length; i++)
        {
            var project = VerificationPlan.TestProjectName(checks[i]);
            var file = files[i].GetString();
            if (project == null || file == null || file != $"trx/{project}.trx")
                throw new InvalidOperationException("Direct test TRX does not match the project.");
            var counts = TestReportEngine.ReadTrxSummary(Path.Combine(directory, file), null, timings, requireCases: true);
            if (counts.Outcome is not ("Completed" or "Passed") || counts.Failed != 0 || !MatchesProjectStep(steps[i], project, counts))
                throw new InvalidOperationException("Direct test project disagrees with TRX.");
            total += counts.Total;
            passed += counts.Passed;
        }
        if (!MatchesCounts(summary.GetProperty("counts"), total, passed, 0, total - passed))
            throw new InvalidOperationException("Direct test totals disagree with TRX.");
        if (inventory) GameRegressionRun.Replay(directory, scope, steps[checks.Length], status);
    }

    private static string[] DirectTestChecks(string command, DirectTestScope scope)
    {
        if (command == "test game" && scope.Project == "game")
        {
            if (scope.Categories.Any(c => string.IsNullOrEmpty(c) ||
                    (c != "<redacted>" && !c.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-'))) ||
                (!scope.IncludeRealAssets && scope.Categories.Contains("RealAssets", StringComparer.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Invalid direct Game categories.");
            return ["game:*"];
        }
        if (scope.Categories.Length != 0 || scope.IncludeRealAssets)
            throw new InvalidOperationException("Unexpected Game options for direct tests.");

        // TestOrchestrator runs Solver before Extract for integration all; Build uses the unit project.
        return (command, scope.Project) switch
        {
            ("test unit", "all") => ["core-unit", "gas-unit", "inventory-unit", "interaction-unit", "narrative-unit", "tabledata-unit", "rpg-unit", "analyzers-unit", "extract-unit", "solver-unit", "build-unit"],
            ("test unit", "core") when !scope.Filtered => ["core-unit", "analyzers-unit"],
            ("test unit", "core" or "gas" or "inventory" or "interaction" or "narrative" or "tabledata" or "rpg" or "analyzers" or "extract" or "solver" or "build") => [$"{scope.Project}-unit"],
            ("test integration", "all") => ["solver-integration", "extract-integration", "prepare"],
            ("test integration", "extract" or "solver") => [$"{scope.Project}-integration"],
            ("test integration", "prepare") => ["prepare"],
            ("test integration", "build") => ["build-unit"],
            _ => throw new InvalidOperationException("Unknown direct test command or project."),
        };
    }

    // Visit a project only after its path, digest, counters and cases match. The batch is not verified until return.
    internal static void ReadBoundResults(string directory, JsonElement summary, JsonElement verification,
        TrxTimingReport? timings, Action<string, JsonElement, XmlDocument>? onCheckedTrx = null, bool expectTestFailure = false,
        bool allowSupersetScope = false, VerificationPlan? expectedScope = null)
    {
        var steps = verification.GetProperty("executed").EnumerateArray().ToArray();
        var status = summary.GetProperty("status").GetString();
        if (!expectTestFailure && !IsSuccessful(status))
        {
            if (status is not ("error" or "failed" or "preview")) throw new InvalidOperationException("Unknown verification status.");
            // A failed run can retain malformed TRX. Only replay timings for results parsed during execution.
            foreach (var step in steps)
            {
                if (step.GetProperty("cases").GetArrayLength() > 0 && step.GetProperty("trx").GetString() is { } file &&
                    BoundTrxPath(directory, file, step) is { } path)
                    TestReportEngine.ReadTrxSummary(path, null, timings);
            }
            return;
        }

        if (summary.TryGetProperty("testScope", out _))
            throw new InvalidOperationException("Verification and direct test scopes cannot be combined.");
        if (!ValidDuration(summary) || steps.Any(step => !ValidDuration(step)))
            throw new InvalidOperationException("Missing or invalid verification durationSec.");
        var command = summary.GetProperty("command").GetString() ?? throw new InvalidOperationException("Missing verification command.");
        var plan = expectedScope != null
            ? VerificationPlan.ReadForExpectedScope(command, verification.GetProperty("plan"), expectedScope, allowSupersetScope)
            : allowSupersetScope
                ? VerificationPlan.ReadForSupersetReplay(command, verification.GetProperty("plan"))
                : VerificationPlan.ReadForReplay(command, verification.GetProperty("plan"));
        var baselineChecks = allowSupersetScope && command.StartsWith("ci ", StringComparison.Ordinal)
            ? (expectedScope ?? VerificationPlan.ForScope(command, null)).Required.ToHashSet(StringComparer.Ordinal)
            : null;
        // Fixed scopes can run outside Git. A null commit keeps their report UNVERIFIED.
        var commit = verification.GetProperty("testedCommit").GetString();
        if (!verification.GetProperty("runId").TryGetGuid(out var runId) || runId == Guid.Empty ||
            (commit == null ? plan.Level != "partial" : !VerificationPlan.IsGitObjectId(commit)) ||
            plan.Changes?.Git is { } comparison && comparison.TestedCommit != commit)
            throw new InvalidOperationException("Invalid verification run ID or tested commit.");

        static string? ExtraTrxProject(string? trx)
        {
            if (string.IsNullOrEmpty(trx) || !trx.StartsWith("trx/", StringComparison.Ordinal) || !trx.EndsWith(".trx", StringComparison.Ordinal))
                return null;
            var name = trx[4..^4];
            if (name.Length == 0 || name.Contains('/') || name.Contains('\\') || name.Contains("..", StringComparison.Ordinal))
                return null;
            return name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') ? name : null;
        }

        // Only a verified, uninterrupted prefix ending at the failing test project is usable for attribution.
        // This mode never participates in successful replay or grants credit for the rest of the job.
        var required = plan.Required;
        if (expectTestFailure)
        {
            if (status != "failed" || !command.StartsWith("ci ", StringComparison.Ordinal) || plan.Options.Filtered ||
                steps.Length == 0 || steps.Length > required.Length || !VerificationPlan.RequiresTrx(required[steps.Length - 1]) ||
                string.IsNullOrWhiteSpace(summary.GetProperty("errorMsg").GetString()))
                throw new InvalidOperationException("No completed failing CI project.");
            required = required[..steps.Length];
        }
        var expectedStatus = plan.Level == "L0" ? "no-tests" : plan.Options.Filtered && required.Any(VerificationPlan.RequiresTrx) ? "filtered" : "passed";
        var files = summary.GetProperty("trxFiles").EnumerateArray().Select(file => file.GetString()).ToArray();
        var projects = ReadProjectSteps(summary, command.StartsWith("ci ", StringComparison.Ordinal) && plan.Required.Contains("resource-lint"));
        if (!required.SequenceEqual(steps.Select(s => s.GetProperty("id").GetString())))
            throw new InvalidOperationException("Verification plan, exit code or TRX list disagrees with executed checks.");
        var stepProjects = new string?[steps.Length];
        var testCount = 0;
        for (var i = 0; i < steps.Length; i++)
        {
            var id = required[i];
            var proj = VerificationPlan.TestProjectName(id);
            if (proj == null && baselineChecks != null && !baselineChecks.Contains(id) &&
                steps[i].GetProperty("trx").GetString() is { } extraTrx)
            {
                proj = ExtraTrxProject(extraTrx)
                    ?? throw new InvalidOperationException("Invalid superset TRX project name.");
            }
            stepProjects[i] = proj;
            if (proj != null) testCount++;
        }
        var filtered = plan.Options.Filtered ? required.Where((_, idx) => stepProjects[idx] != null).ToArray() : Array.Empty<string>();
        var unverified = expectTestFailure ? plan.Required[(steps.Length - 1)..] : filtered;
        var boundImport = command is ("ci prepare" or "ci game") &&
            summary.GetProperty("steps").EnumerateArray().Any(row => row.TryGetProperty("ciBinding", out _));
        if (summary.GetProperty("exitCode").GetInt32() != (expectTestFailure ? 1 : 0) ||
            !expectTestFailure && (status != expectedStatus || summary.GetProperty("errorMsg").ValueKind != JsonValueKind.Null) ||
            projects.Count != testCount || files.Length != testCount || files.Distinct(StringComparer.Ordinal).Count() != files.Length ||
            !verification.GetProperty("unverified").EnumerateArray().Select(id => id.GetString()).SequenceEqual(unverified) ||
            !files.SequenceEqual(steps.Select(s => s.GetProperty("trx").GetString()).OfType<string>()))
            throw new InvalidOperationException("Verification plan, exit code or TRX list disagrees with executed checks.");

        long total = 0, passed = 0, failed = 0;
        var projectIndex = 0;
        for (var i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            var id = required[i];
            var exit = step.GetProperty("exitCode");
            var trx = step.GetProperty("trx").GetString();
            var project = stepProjects[i];
            var isSupersetExtra = baselineChecks != null && !baselineChecks.Contains(id);
            var hasExit = project != null || id is "solution-build" or "resource-lint";
            var failing = expectTestFailure && id == required[^1];
            var expectedStep = failing ? "failed" : project != null && plan.Options.Filtered ? "filtered" : "passed";
            var validExit = isSupersetExtra && project == null
                ? exit.ValueKind == JsonValueKind.Null || (exit.ValueKind == JsonValueKind.Number && exit.GetInt32() == 0)
                : hasExit ? exit.ValueKind == JsonValueKind.Number && exit.GetInt32() == (failing ? 1 : 0) : exit.ValueKind == JsonValueKind.Null;
            if ((failing ? step.GetProperty("error").GetString() != nameof(InvalidOperationException) :
                    step.GetProperty("error").ValueKind != JsonValueKind.Null) || step.GetProperty("failedPhase").ValueKind != JsonValueKind.Null ||
                !ValidProcesses(id, step.GetProperty("processes"), commit != null, boundImport, isSupersetExtra) || step.TryGetProperty("trxOmitted", out _) ||
                step.GetProperty("status").GetString() != expectedStep || !validExit)
                throw new InvalidOperationException("Verification check has incomplete or contradictory exit/TRX evidence.");
            if (project == null)
            {
                if (trx != null || step.GetProperty("trxSha256").ValueKind != JsonValueKind.Null || step.GetProperty("cases").GetArrayLength() != 0 ||
                    step.TryGetProperty("originalTrxSha256", out _) || step.TryGetProperty("rowEvidence", out _))
                    throw new InvalidOperationException("Unexpected TRX evidence for a non-test check.");
                continue;
            }
            if (trx == null || trx != $"trx/{project}.trx")
                throw new InvalidOperationException("Verification TRX does not match the test project.");
            var path = BoundTrxPath(directory, trx, step)
                ?? throw new InvalidOperationException("Verification TRX missing or changed since execution.");

            var document = TestReportEngine.ReadSafeXmlDocument(path);
            var evidence = new VerificationStep(id);
            var counts = TestReportEngine.ReadTrxSummary(document, evidence, out var completedFailure, timings, projectedNotices: failing);
            if (failing)
            {
                var original = step.GetProperty("rowEvidence");
                var linked = document.SelectSingleNode("/t:TestRun/t:ResultSummary/t:RunInfos/t:RunInfo[@outcome='Error']",
                    TestReportEngine.TrxNamespaces(document)) != null;
                if (!completedFailure || !original.GetProperty("completedFailure").GetBoolean() ||
                    linked != (original.TryGetProperty("linkedFactFailures", out var notices) && notices.GetBoolean()))
                    throw new InvalidOperationException("Original and public TRX must both prove a completed test failure.");
            }
            if (!failing && (counts.Outcome is not ("Completed" or "Passed") || counts.Failed != 0) ||
                !MatchesProjectStep(projects[projectIndex++], project, counts) ||
                !JsonElement.DeepEquals(step.GetProperty("cases"), JsonSerializer.SerializeToElement(evidence.Cases, JsonSerializerOptions.Web)))
                throw new InvalidOperationException("Verification project or cases disagree with TRX.");
            if (onCheckedTrx != null && VerificationStep.Digest(path) != step.GetProperty("trxSha256").GetString())
                throw new InvalidOperationException("CI TRX changed during replay.");
            onCheckedTrx?.Invoke(id, step, document);
            total += counts.Total;
            passed += counts.Passed;
            failed += counts.Failed;
        }

        if (!MatchesCounts(summary.GetProperty("counts"), total, passed, failed, total - passed - failed))
            throw new InvalidOperationException("Verification totals disagree with TRX.");
    }

    private static List<JsonElement> ReadProjectSteps(JsonElement summary, bool expectLint)
    {
        var projects = new List<JsonElement>();
        var hasIdentity = false;
        foreach (var row in summary.GetProperty("steps").EnumerateArray())
        {
            var name = row.GetProperty("name").GetString();
            if (name is CiJobBinding.PrStep or CiJobBinding.MainStep)
            {
                // Only the envelope belongs to replay. The PR gate verifies the binding itself.
                var timed = row.TryGetProperty("durationSec", out _);
                if (hasIdentity || !row.TryGetProperty("ciBinding", out var binding) || binding.ValueKind != JsonValueKind.Object ||
                    (timed && !ValidDuration(row)) || row.EnumerateObject().Count() != (timed ? 3 : 2))
                    throw new InvalidOperationException("Invalid verification identity step.");
                hasIdentity = true;
                continue;
            }
            if (expectLint)
            {
                if (name != "Build: resource lint" || !ValidDuration(row) || row.EnumerateObject().Count() != 2)
                    throw new InvalidOperationException("Missing or contradictory CI resource lint step.");
                expectLint = false;
                continue;
            }
            projects.Add(row);
        }
        if (expectLint) throw new InvalidOperationException("Missing CI resource lint step.");
        return projects;
    }

    private static bool ValidProcesses(string id, JsonElement processes, bool hasCommit, bool boundImport, bool isSupersetExtra = false)
    {
        var exits = processes.EnumerateArray().Select(p => (p.GetProperty("phase").GetString(), p.GetProperty("exitCode").GetInt32())).ToArray();
        if (isSupersetExtra)
            return exits.All(p => !string.IsNullOrWhiteSpace(p.Item1) && p.Item2 == 0);
        return id switch
        {
            "repo-hygiene" when hasCommit => exits.Length is 4 or 5 &&
                (exits is [("git-diff-index", 0), ("git-lfs-fsck", 0), ..] or [("git-diff-index", 1), ("git-grep-index", 1), ..]) &&
                exits[2] == ("git-grep-checkout", 1) && exits[3] == ("git-ls-files", 0) &&
                (exits.Length == 4 || exits[4] == ("git-status-reference", 0)),
            "check-map" => exits.Length > 0 && exits.All(p => p == ("msbuild", 0)),
            "check-ledger" => exits is [("export-capability-ledger", 0), ("export-asset-consumption-ledger", 0)],
            "check-tabledata" => exits is [("luban-check-run1", 0), ("luban-check-run2", 0)],
            "prepare" when boundImport => exits is
                [("godot-import:src/Pal.Game", 0), ("godot-import:tests/Pal.Game.Tests", 0)],
            _ when boundImport && id.StartsWith("game:", StringComparison.Ordinal) => exits is
                [("godot-import:src/Pal.Game", 0), ("godot-import:tests/Pal.Game.Tests", 0)],
            _ when id.StartsWith("game:", StringComparison.Ordinal) => exits is [] or
                [("godot-import:src/Pal.Game", 0)] or [("godot-import:tests/Pal.Game.Tests", 0)] or
                [("godot-import:src/Pal.Game", 0), ("godot-import:tests/Pal.Game.Tests", 0)],
            _ => exits.Length == 0,
        };
    }

    private static string? BoundTrxPath(string directory, string file, JsonElement step)
    {
        var path = Path.Combine(directory, file);
        return file == "trx/" + Path.GetFileName(file) && file.EndsWith(".trx", StringComparison.Ordinal) &&
            File.Exists(path) && VerificationStep.Digest(path) == step.GetProperty("trxSha256").GetString() ? path : null;
    }

    internal static async Task<string> TryGetCurrentCommitShaAsync(string repoRoot, CancellationToken cancellationToken)
    {
        try
        {
            var res = await ProcessRunner.RunCaptureAsync(
                "git",
                ["rev-parse", "--short", "HEAD"],
                repoRoot,
                cancellationToken).ConfigureAwait(false);
            if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.StdOut))
            {
                return res.StdOut.Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Best effort only; non-git temp fixtures return empty commit SHA.
        }

        return string.Empty;
    }
}
