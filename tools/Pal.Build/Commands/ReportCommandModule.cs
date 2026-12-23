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
                            trxFailures.AddRange(TestReportEngine.ReadTrxFailures(trxFull, timings));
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
        if (summary.GetProperty("status").GetString() is not ("passed" or "filtered"))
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

        var required = verification.GetProperty("plan").GetProperty("required").EnumerateArray().Select(s => s.GetString());
        var files = summary.GetProperty("trxFiles").EnumerateArray().Select(file => file.GetString()).ToArray();
        var filtered = steps.Where(s => s.GetProperty("status").GetString() == "filtered").Select(s => s.GetProperty("id").GetString()).ToArray();
        if (summary.GetProperty("exitCode").GetInt32() != 0 || summary.GetProperty("status").GetString() != (filtered.Length > 0 ? "filtered" : "passed") ||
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
            if (step.GetProperty("status").GetString() is not ("passed" or "filtered") ||
                VerificationPlan.RequiresTrx(id) != (trx != null) ||
                (exit.ValueKind == JsonValueKind.Null ? trx != null : exit.GetInt32() != 0))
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
