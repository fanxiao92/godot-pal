using System.CommandLine;
using System.Text;
using System.Text.Json;
using Pal.Build.Cli;
using Pal.Build.Core;
using Pal.Build.Testing;

namespace Pal.Build.Commands;

public sealed class CiCommandModule : IPalCommandModule
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var ciCommand = new Command("ci", "Run CI verification jobs with JUnit XML and Markdown summary emission.");

        var preflight = new Command("preflight", "Check unit boundaries, repository hygiene (including LFS), and affected map integrity.");
        preflight.SetAction((parseResult, ct) => executor.ExecuteAsync(
            parseResult, "ci preflight", (ctx, token) => CiJobBinding.RunScopeAsync(ctx, null, token),
            ct, onSummaryWritten: WriteCiMarkdownSummaryAsync));
        ciCommand.Subcommands.Add(preflight);
        RegisterCiDotnet(ciCommand, executor);
        RegisterCiPrepare(ciCommand, executor);
        RegisterCiGame(ciCommand, executor);
        CiRecoveryCommand.Register(ciCommand, executor);
        CiGateCommand.Register(ciCommand, executor, WriteGateSummaryAsync);

        rootCommand.Subcommands.Add(ciCommand);
    }

    private static void RegisterCiDotnet(Command ciCommand, PalCommandExecutor executor)
    {
        var cmd = new Command("dotnet", "[CI Job 1] Project guardrails, repo hygiene (including LFS), map self-check, ledger, solution build, unit (--coverage), and pure-.NET integration.");
        cmd.SetAction((parseResult, ct) => executor.ExecuteAsync(
            parseResult,
            "ci dotnet",
            (ctx, token) => CiJobBinding.RunScopeAsync(ctx, null, token),
            ct,
            onSummaryWritten: WriteCiMarkdownSummaryAsync));

        ciCommand.Subcommands.Add(cmd);
    }

    private static void RegisterCiPrepare(Command ciCommand, PalCommandExecutor executor)
    {
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path.",
        };

        var cmd = new Command("prepare", "[CI Job 2] Prepare integration tests (requires Godot).");
        cmd.Options.Add(godotPathOption);
        cmd.SetAction((parseResult, ct) =>
        {
            var godotPath = parseResult.GetValue(godotPathOption);
            return executor.ExecuteAsync(
                parseResult,
                "ci prepare",
                (ctx, token) => CiJobBinding.RunScopeAsync(ctx, godotPath, token),
                ct,
                onSummaryWritten: WriteCiMarkdownSummaryAsync);
        });

        ciCommand.Subcommands.Add(cmd);
    }

    private static void RegisterCiGame(Command ciCommand, PalCommandExecutor executor)
    {
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path.",
        };

        var cmd = new Command("game", "[CI Job 3] Pal.Game.Tests non-RealAssets/non-E2E suite with JUnit & blame-hang (requires Godot).");
        cmd.Options.Add(godotPathOption);
        cmd.SetAction((parseResult, ct) =>
        {
            var godotPath = parseResult.GetValue(godotPathOption);
            return executor.ExecuteAsync(
                parseResult,
                "ci game",
                (ctx, token) => CiJobBinding.RunScopeAsync(ctx, godotPath, token),
                ct,
                onSummaryWritten: WriteCiMarkdownSummaryAsync);
        });

        ciCommand.Subcommands.Add(cmd);
    }

    private static Task WriteCiMarkdownSummaryAsync(
        PalCommandContext context,
        RunSummary summary,
        CancellationToken cancellationToken) => WriteSummaryAsync(context, summary, cancellationToken, null);

    internal static Task WriteGateSummaryAsync(PalCommandContext context, RunSummary summary,
        CancellationToken cancellationToken, Func<string> renderCheckedGate) =>
        WriteSummaryAsync(context, summary, cancellationToken, renderCheckedGate ??
            (() => throw new InvalidDataException("Missing CI gate renderer.")));

    private static Task WriteSummaryAsync(PalCommandContext context, RunSummary summary,
        CancellationToken cancellationToken, Func<string>? renderCheckedGate)
    {
        var local = Path.Combine(context.ArtifactsDir, "summary.md");
        var actions = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
        var directory = Path.Combine(context.ArtifactsDir, "public");
        var publicPath = Path.Combine(directory, "run-summary.json");
        // Keep the same lock through confirmation or withdrawal: reacquiring it can leave a stale PASS.
        FileStream? actionsStream = null;
        long actionsOffset = 0;
        byte[]? written = null;
        void WriteActions(string markdown)
        {
            if (string.IsNullOrWhiteSpace(actions)) return;
            if (actionsStream == null)
            {
                var parent = Path.GetDirectoryName(actions);
                if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                // Do not leave a buffered PASS for Dispose to flush after a failed write.
                actionsStream = new FileStream(actions, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, bufferSize: 1);
            }
            var stream = actionsStream;
            // Only withdraw our own bytes, even if a writer ignored the advisory lock.
            if (written != null && stream.Length >= actionsOffset + written.Length)
            {
                stream.Position = actionsOffset;
                var current = new byte[written.Length];
                stream.ReadExactly(current);
                if (current.AsSpan().SequenceEqual(written))
                {
                    stream.Position = actionsOffset;
                    Array.Fill(current, (byte)'\n');
                    stream.Write(current);
                }
            }
            actionsOffset = stream.Seek(0, SeekOrigin.End);
            written = Utf8NoBom.GetBytes(markdown);
            stream.Write(written);
            stream.Flush();
        }

        var phase = "diagnostic bundle";
        var ownsDirectory = false;
        CiDiagnosticBundle? bundle = null;
        try
        {
            if (renderCheckedGate != null)
            {
                phase = "gate summary";
                bundle = CiDiagnosticBundle.PrepareGate(context, summary, renderCheckedGate);
            }
            else if (context.CommandLabel is "ci gate" or "ci verify" || summary.Command is "ci gate" or "ci verify")
                throw new InvalidDataException("A gate requires checked rendering.");

            if (summary.ExitCode == 0) cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(actions))
            {
                phase = "diagnostic bundle";
                if (Path.Exists(directory)) throw new IOException("CI publication directory already exists.");
                Directory.CreateDirectory(directory);
                ownsDirectory = true;
                bundle ??= CiDiagnosticBundle.Prepare(context, summary, directory);
                File.WriteAllBytes(publicPath + ".pending", bundle.Payload);
                File.Move(publicPath + ".pending", publicPath);
            }

            phase = "local summary";
            var markdown = bundle?.Markdown ?? LocalMarkdown(context, summary);
            File.WriteAllText(local, markdown, Utf8NoBom);
            if (summary.ExitCode == 0) cancellationToken.ThrowIfCancellationRequested();
            if (ownsDirectory && bundle != null)
            {
                phase = "Actions summary";
                WriteActions(bundle.Markdown);
                phase = "public summary";
                if (!File.ReadAllBytes(publicPath).AsSpan().SequenceEqual(bundle.Payload))
                    throw new InvalidDataException("Published CI summary differs from its bound evidence.");
                if (renderCheckedGate == null && summary.ExitCode == 0 && summary.Status == "passed")
                {
                    phase = "job receipt";
                    cancellationToken.ThrowIfCancellationRequested();
                    CiJobBinding.Publish(context, summary);
                }
                phase = "upload confirmation";
                bundle.ConfirmUpload(context, summary, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            // Only this invocation's directory can be withdrawn. No upload manifest is issued on failure.
            if (ownsDirectory)
                PreserveFailure("withdrawal", () => Directory.Move(directory, Path.Combine(context.ArtifactsDir, $"withdrawn-{Guid.NewGuid():N}")));
            var hadError = summary.ErrorMsg != null;
            var failedGate = renderCheckedGate != null && summary.ExitCode != 0;
            if (summary.Status != "failed") summary.Status = "error";
            summary.ExitCode = 1;
            PreserveFailure("run summary", () => context.RecordPublicationFailure(summary, phase, ex));
            var failure = $"### {context.CommandLabel}: FAIL\n\n" +
                (hadError ? "CI verification and publication failed." : summary.ErrorMsg) + "\n";
            if (failedGate && bundle != null) failure += bundle.Markdown;
            PreserveFailure("local summary", () => File.WriteAllText(local, failure, Utf8NoBom));
            PreserveFailure("Actions summary", () => WriteActions(failure));
        }
        finally
        {
            try { actionsStream?.Dispose(); }
            catch (IOException closeError)
            {
                PreserveFailure("run summary", () => context.RecordPublicationFailure(summary, "Actions summary close", closeError));
            }
        }

        // A broken diagnostic channel must not prevent the remaining channels from recording the failure.
        void PreserveFailure(string channel, Action write)
        {
            try { write(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                summary.Status = "error";
                summary.ExitCode = 1;
                context.Io.StdErr.WriteLine($"CI failure: {channel} unavailable ({error.GetType().Name}).");
            }
        }

        return Task.CompletedTask;
    }

    private static string LocalMarkdown(PalCommandContext context, RunSummary summary) =>
        context.Verification == null ? $"### {context.CommandLabel}: FAIL (CI setup)\n" :
        TestReportEngine.FormatMarkdownReport([JsonSerializer.SerializeToElement(summary)], context.Verification.TestedCommit ?? "", "summary")
            + context.Verification.Timings.Markdown();
}
