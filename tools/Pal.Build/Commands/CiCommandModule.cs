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
            parseResult, "ci preflight", (ctx, token) => VerificationExecutor.RunScopeAsync(ctx, null, token),
            ct, onSummaryWritten: WriteCiMarkdownSummaryAsync));
        ciCommand.Subcommands.Add(preflight);
        RegisterCiDotnet(ciCommand, executor);
        RegisterCiPrepare(ciCommand, executor);
        RegisterCiGame(ciCommand, executor);

        rootCommand.Subcommands.Add(ciCommand);
    }

    private static void RegisterCiDotnet(Command ciCommand, PalCommandExecutor executor)
    {
        var cmd = new Command("dotnet", "[CI Job 1] LFS pointer guard, unit boundary, repo hygiene, map self-check, ledger, unit (--coverage), and pure-.NET integration.");
        cmd.SetAction((parseResult, ct) => executor.ExecuteAsync(
            parseResult,
            "ci dotnet",
            (ctx, token) => VerificationExecutor.RunScopeAsync(ctx, null, token),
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
                (ctx, token) => VerificationExecutor.RunScopeAsync(ctx, godotPath, token),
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
                (ctx, token) => VerificationExecutor.RunScopeAsync(ctx, godotPath, token),
                ct,
                onSummaryWritten: WriteCiMarkdownSummaryAsync);
        });

        ciCommand.Subcommands.Add(cmd);
    }

    private static Task WriteCiMarkdownSummaryAsync(
        PalCommandContext context,
        RunSummary summary,
        CancellationToken cancellationToken)
    {
        var commitSha = context.Verification?.TestedCommit ?? string.Empty;
        string Markdown() => TestReportEngine.FormatMarkdownReport([JsonSerializer.SerializeToElement(summary)], commitSha, "summary")
            + context.Verification?.Timings.Markdown();

        var local = Path.Combine(context.ArtifactsDir, "summary.md");
        var md = Markdown();
        var localWritten = false;
        try
        {
            File.WriteAllText(local, md, Utf8NoBom);
            localWritten = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.RecordPublicationFailure(summary, "local summary", ex);
            md = Markdown();
        }

        var ghStepSummary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
        if (!string.IsNullOrWhiteSpace(ghStepSummary))
        {
            try
            {
                var parent = Path.GetDirectoryName(ghStepSummary);
                if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                File.AppendAllText(ghStepSummary, md, Utf8NoBom);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                context.RecordPublicationFailure(summary, "Actions summary", ex);
                if (localWritten) File.WriteAllText(local, Markdown(), Utf8NoBom);
            }
        }

        return Task.CompletedTask;
    }
}
