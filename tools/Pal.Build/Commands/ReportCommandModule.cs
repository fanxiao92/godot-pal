using System.CommandLine;
using System.Text;
using System.Text.Json;
using Pal.Build.Cli;
using Pal.Build.Core;
using Pal.Build.Testing;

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

        reportCommand.SetAction(async (parseResult, ct) =>
        {
            var repoRoot = RepoRootResolver.Resolve(parseResult.GetValue(globalOptions.RepoRoot));
            var outFileArg = parseResult.GetValue(globalOptions.Out);
            var emitJson = parseResult.GetValue(globalOptions.Json);
            var fromDirs = parseResult.GetValue(fromOption) ?? Array.Empty<string>();
            var format = parseResult.GetValue(formatOption) ?? "pr-comment";

            try
            {
                if (fromDirs.Length == 0)
                {
                    throw new InvalidOperationException("report requires at least one --from <artifacts-dir>.");
                }

                var summaries = new List<JsonElement>();
                var trxFailures = new List<TrxFailure>();
                var timings = new TrxTimingReport();

                foreach (var dirArg in fromDirs)
                {
                    var fullDir = RepoRootResolver.ResolvePathUnderRoot(repoRoot, dirArg);
                    var sumFile = Path.Combine(fullDir, "run-summary.json");
                    if (!File.Exists(sumFile))
                    {
                        throw new InvalidOperationException($"run-summary.json not found in {fullDir}");
                    }

                    using var doc = JsonDocument.Parse(File.ReadAllText(sumFile, Encoding.UTF8));
                    var root = doc.RootElement.Clone();
                    summaries.Add(root);

                    // Verification summaries already contain sanitized cases; never republish raw adapter diagnostics.
                    if (root.TryGetProperty("verification", out var verification))
                    {
                        ReadBoundResults(fullDir, root, verification, timings);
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
                            var passed = root.GetProperty("status").GetString() == "passed";
                            if (root.TryGetProperty("testScope", out var scope) && (passed || scope.GetProperty("filtered").GetBoolean()))
                            {
                                // Check successful sessions, but never republish failure text from a private filter.
                                var result = TestReportEngine.ReadTrxSummary(trxFull, null, timings, requireCases: true);
                                if (passed && (result.Outcome is not ("Completed" or "Passed") || result.Failed != 0))
                                    throw new InvalidOperationException("Direct test result disagrees with TRX.");
                            }
                            else
                            {
                                trxFailures.AddRange(TestReportEngine.ReadTrxFailures(trxFull, timings));
                            }
                        }
                    }
                }

                var commitSha = await TryGetCurrentCommitShaAsync(repoRoot, ct).ConfigureAwait(false);
                var markdown = TestReportEngine.FormatMarkdownReport(summaries, commitSha, format, trxFailures) + timings.Markdown();

                if (!string.IsNullOrWhiteSpace(outFileArg))
                {
                    var outFile = RepoRootResolver.ResolvePathUnderRoot(repoRoot, outFileArg);
                    var parent = Path.GetDirectoryName(outFile);
                    if (!string.IsNullOrWhiteSpace(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }

                    File.WriteAllText(outFile, markdown, Utf8NoBom);
                    executor.Io.StdOut.WriteLine($"Report written to {outFile}");
                }
                else
                {
                    executor.Io.StdOut.Write(markdown);
                }

                return 0;
            }
            catch (Exception ex)
            {
                executor.Io.StdErr.WriteLine($"pal report error: {ex.Message}");
                var errArtifactsDir = RunSummaryWriter.ResolveArtifactsDirectory(repoRoot, null, "report-error");
                var errSummary = new RunSummary
                {
                    Command = "report",
                    Status = "error",
                    ErrorMsg = ex.Message,
                    DurationSec = 0.0,
                    ArtifactsDir = RepoRootResolver.ConvertToRepoRelativePath(repoRoot, errArtifactsDir),
                };
                var summaryPath = RunSummaryWriter.Write(errArtifactsDir, errSummary);
                if (emitJson)
                {
                    executor.Io.StdOut.WriteLine($"PAL_SUMMARY_JSON={summaryPath}");
                }

                return 1;
            }
        });

        rootCommand.Subcommands.Add(reportCommand);
    }

    private static void ReadBoundResults(string directory, JsonElement summary, JsonElement verification, TrxTimingReport timings)
    {
        var steps = verification.GetProperty("executed").EnumerateArray().ToArray();
        var status = summary.GetProperty("status").GetString();
        if (status is not ("passed" or "filtered" or "no-tests"))
        {
            // A failed run can retain malformed TRX. Only replay timings for results parsed during execution.
            foreach (var step in steps)
            {
                if (step.GetProperty("cases").GetArrayLength() > 0 && step.GetProperty("trx").GetString() is { } file &&
                    BoundTrxPath(directory, file, step) is { } path)
                    TestReportEngine.ReadTrxSummary(path, null, timings);
            }
            return;
        }

        var plan = verification.GetProperty("plan");
        var required = plan.GetProperty("required").EnumerateArray().Select(s => s.GetString()).ToArray();
        var scope = plan.GetProperty("scope").GetString();
        var command = summary.GetProperty("command").GetString();
        var level = plan.GetProperty("level").GetString();
        var noTests = level == "L0";
        if (noTests && (command != "test affected" || scope != "verification" ||
                plan.GetProperty("changes").GetProperty("mode").GetString() != "no-op" ||
                !required.SequenceEqual(VerificationPlan.ForScope("ci preflight", null).Required)) ||
            level == "partial" && (scope != command || !required.SequenceEqual(VerificationPlan.ForScope(scope!, null).Required)))
            throw new InvalidOperationException("Verification scope disagrees with planned checks.");
        var files = summary.GetProperty("trxFiles").EnumerateArray().Select(file => file.GetString()).ToArray();
        var filtered = steps.Where(s => s.GetProperty("status").GetString() == "filtered").Select(s => s.GetProperty("id").GetString()).ToArray();
        var expectedStatus = noTests ? "no-tests" : filtered.Length > 0 ? "filtered" : "passed";
        if (summary.GetProperty("exitCode").GetInt32() != 0 || status != expectedStatus ||
            (files.Length == 0 && !noTests && scope != "ci preflight") ||
            !verification.GetProperty("unverified").EnumerateArray().Select(id => id.GetString()).SequenceEqual(filtered) ||
            !required.SequenceEqual(steps.Select(s => s.GetProperty("id").GetString())) ||
            !files.SequenceEqual(steps.Select(s => s.GetProperty("trx").GetString()).OfType<string>()))
            throw new InvalidOperationException("Verification plan, exit code or TRX list disagrees with executed checks.");

        var total = 0;
        var passed = 0;
        foreach (var step in steps)
        {
            var id = step.GetProperty("id").GetString()!;
            var exit = step.GetProperty("exitCode");
            var trx = step.GetProperty("trx").GetString();
            var processes = step.GetProperty("processes").EnumerateArray().ToArray();
            if (processes.Any(p => !ValidProcessExit(id, p.GetProperty("phase").GetString(), p.GetProperty("exitCode").GetInt32())) ||
                (id == "check-ledger" && !processes.Select(p => p.GetProperty("phase").GetString())
                    .SequenceEqual(["export-capability-ledger", "export-asset-consumption-ledger"])) ||
                step.GetProperty("status").GetString() != (trx != null && plan.GetProperty("options").GetProperty("filtered").GetBoolean() ? "filtered" : "passed") ||
                VerificationPlan.RequiresTrx(id) != (trx != null) ||
                (exit.ValueKind == JsonValueKind.Null ? trx != null || id is "solution-build" or "resource-lint" : exit.GetInt32() != 0))
                throw new InvalidOperationException($"Verification check {id} has incomplete or contradictory exit/TRX evidence.");
            if (trx is not { } file) continue;
            var path = BoundTrxPath(directory, file, step)
                ?? throw new InvalidOperationException("Verification TRX missing or changed since execution.");

            var evidence = new VerificationStep(id);
            var counts = TestReportEngine.ReadTrxSummary(path, evidence, timings);
            if (counts.Outcome is not ("Completed" or "Passed") || counts.Failed != 0 ||
                !JsonElement.DeepEquals(step.GetProperty("cases"), JsonSerializer.SerializeToElement(evidence.Cases, JsonSerializerOptions.Web)))
                throw new InvalidOperationException($"Verification cases for {id} disagree with TRX.");
            total += counts.Total;
            passed += counts.Passed;
        }

        var reported = summary.GetProperty("counts");
        if (reported.GetProperty("total").GetInt32() != total || reported.GetProperty("passed").GetInt32() != passed ||
            reported.GetProperty("failed").GetInt32() != 0 || reported.GetProperty("skipped").GetInt32() != total - passed)
            throw new InvalidOperationException("Verification totals disagree with TRX.");
    }

    private static bool ValidProcessExit(string id, string? phase, int exitCode) => (id, phase) switch
    {
        ("repo-hygiene", "git-diff-index") => exitCode is 0 or 1,
        ("repo-hygiene", "git-grep-index" or "git-grep-checkout") => exitCode == 1,
        _ => exitCode == 0,
    };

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
