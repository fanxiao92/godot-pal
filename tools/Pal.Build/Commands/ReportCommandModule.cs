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

                    if (root.TryGetProperty("trxFiles", out var trxArr) && trxArr.ValueKind == JsonValueKind.Array)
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
