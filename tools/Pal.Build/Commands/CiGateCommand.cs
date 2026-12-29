using System.CommandLine;
using Pal.Build.Cli;
using Pal.Build.Core;
using Pal.Build.Testing;

namespace Pal.Build.Commands;

internal static class CiGateCommand
{
    internal static void Register(
        Command ciCommand,
        PalCommandExecutor executor,
        Func<PalCommandContext, RunSummary, CancellationToken, Func<string>, Task> writeGateSummaryAsync)
    {
        static Option<string> Input() => new("--from")
        {
            Required = true,
            Description = "Absolute directory directly under RUNNER_TEMP containing this attempt's separate CI job artifacts.",
        };
        var from = Input();
        var gate = new Command("gate", "Observe PR verification: bind Actions jobs, plans, summaries, TRX and required collections.");
        gate.Options.Add(from);
        gate.SetAction((result, ct) =>
        {
            // A registered command can be invoked repeatedly. Never share evidence or a renderer between invocations.
            var invocation = new CiGate();
            async Task PublishAsync(PalCommandContext context, RunSummary summary, CancellationToken token)
            {
                var active = true;
                string RenderCheckedGate() => active ? invocation.RenderCheckedGate(context, summary, token)
                    : throw new CiGateFailure("Gate publication has ended.");
                try
                {
                    await writeGateSummaryAsync(context, summary, token, RenderCheckedGate).ConfigureAwait(false);
                }
                finally
                {
                    active = false;
                }
            }

            return executor.ExecuteAsync(result, "ci gate",
                (context, token) => invocation.RunAsync(context, result.GetValue(from), token), ct,
                onSummaryWritten: PublishAsync);
        });
        ciCommand.Subcommands.Add(gate);

        // No gate options can select this path. A different Actions job publishes a preview, never a passing receipt.
        var source = Input();
        var shadow = new Command("shadow", "Publish a PR shadow comparison only; never verifies or exempts a check.");
        shadow.Options.Add(source);
        shadow.SetAction((result, ct) =>
        {
            var invocation = new CiGate();
            return executor.ExecuteAsync(result, "ci shadow",
                (context, token) => invocation.RunAsync(context, result.GetValue(source), token), ct,
                onSummaryWritten: (context, summary, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    if (invocation.Observation is not { } report || summary.Status is not ("preview" or "failed" or "error"))
                        throw new InvalidDataException("Missing shadow report.");
                    var file = Path.Combine(context.ArtifactsDir, "ci-shadow.json");
                    using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        stream.Write(System.Text.Encoding.UTF8.GetBytes(report.Json));
                    var digest = VerificationStep.Digest(file);
                    if (digest != VerificationOptions.FilterDigest(report.Json))
                        throw new InvalidDataException("Shadow report changed during publication.");
                    File.AppendAllText(CiGatePlan.EnvironmentValue("GITHUB_STEP_SUMMARY"), report.Markdown);
                    token.ThrowIfCancellationRequested();
                    File.AppendAllText(CiGatePlan.EnvironmentValue("GITHUB_OUTPUT"), $"shadow_sha256={digest}\n");
                    return Task.CompletedTask;
                });
        });
        ciCommand.Subcommands.Add(shadow);

        // Default-branch workflow_run verifier: reads GitHub API + protected main governance only.
        var verify = new Command("verify", "Default-branch trusted verifier: cross-check latest run, monotone ci:full, recovery policy and shadow sources.");
        verify.SetAction((result, ct) =>
        {
            var invocation = new CiTrustedVerifier();
            async Task PublishVerifyAsync(PalCommandContext context, RunSummary summary, CancellationToken token)
            {
                var active = true;
                string RenderCheckedVerify() => active ? invocation.RenderCheckedVerify(context, summary, token)
                    : throw new CiGateFailure("Trusted verify publication has ended.");
                try
                {
                    await writeGateSummaryAsync(context, summary, token, RenderCheckedVerify).ConfigureAwait(false);
                    if (invocation.Observation is { } report)
                    {
                        var file = Path.Combine(context.ArtifactsDir, "ci-shadow.json");
                        using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            stream.Write(System.Text.Encoding.UTF8.GetBytes(report.Json));
                        var digest = VerificationStep.Digest(file);
                        if (digest != VerificationOptions.FilterDigest(report.Json))
                            throw new InvalidDataException("Trusted shadow report changed during publication.");
                        var outputPath = Environment.GetEnvironmentVariable("GITHUB_OUTPUT");
                        if (!string.IsNullOrWhiteSpace(outputPath))
                            File.AppendAllText(outputPath, $"shadow_sha256={digest}\n");
                    }
                }
                finally
                {
                    active = false;
                }
            }

            return executor.ExecuteAsync(result, "ci verify",
                (context, token) => invocation.RunAsync(context, token), ct,
                onSummaryWritten: PublishVerifyAsync);
        });
        ciCommand.Subcommands.Add(verify);
    }
}
