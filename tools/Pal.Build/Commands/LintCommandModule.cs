using System.CommandLine;
using Microsoft.Extensions.Logging;
using Pal.Build.Cli;
using Pal.Build.Core;
using Pal.Build.Testing;

namespace Pal.Build.Commands;

public sealed class LintCommandModule : IPalCommandModule
{
    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var configOption = new Option<string>("--configuration")
        {
            Description = "Build configuration (Debug or Release).",
            DefaultValueFactory = _ => "Debug",
        };
        configOption.AcceptOnlyFromAmong("Debug", "Release");

        var lintCommand = new Command("lint", "Compile Pal.Game + Pal.Game.Tests with mandatory resource-loading analyzers (no engine).");
        lintCommand.Options.Add(configOption);
        lintCommand.SetAction((parseResult, ct) =>
        {
            var configuration = parseResult.GetValue(configOption) ?? "Debug";
            return executor.ExecuteAsync(
                parseResult,
                "lint",
                (ctx, token) => RunResourceLintAsync(ctx.RepoRoot, configuration, token, ctx.Io),
                ct);
        });
        rootCommand.Subcommands.Add(lintCommand);

        var testCommand = PalGlobalOptions.FindOrCreateSubcommand(rootCommand, "test", "Run verification and test suites.");
        var testLintGuardCommand = CreateLintGuardCommand("lint-guard", "test lint-guard", executor);
        testCommand.Subcommands.Add(testLintGuardCommand);

        var rootLintGuardAlias = CreateLintGuardCommand("lint-guard", "lint-guard", executor);
        rootCommand.Subcommands.Add(rootLintGuardAlias);
    }

    public static async Task<int> RunResourceLintAsync(
        string repoRoot,
        string configuration = "Debug",
        CancellationToken cancellationToken = default,
        PalCliIo? io = null)
    {
        var effectiveIo = io ?? PalCliIo.Null;
        var logger = effectiveIo.CreateLogger<LintCommandModule>();
        if (!string.Equals(configuration, "Debug", StringComparison.Ordinal) &&
            !string.Equals(configuration, "Release", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Unsupported configuration '{configuration}'. Expected Debug or Release.", nameof(configuration));
        }

        var projectPath = Path.Combine(repoRoot, "tests", "Pal.Game.Tests", "Pal.Game.Tests.csproj");
        var guardTargetsPath = ResolveLintTargetsPath(repoRoot);

        logger.LogInformation("Running resource-loading compile lint: Configuration={Configuration}", configuration);
        var args = new[]
        {
            "build",
            projectPath,
            "--configuration",
            configuration,
            "--nologo",
            "-v",
            "minimal",
            "-t:Rebuild",
            "-p:BuildProjectReferences=true",
            "-p:RunAnalyzers=true",
            "-p:RunAnalyzersDuringBuild=true",
            "-p:EnableNETAnalyzers=true",
            "-p:NoWarn=NU1605",
            "-p:WarningsAsErrors=PAL0007",
            $"-p:CustomAfterMicrosoftCommonTargets={guardTargetsPath}",
        };

        var exitCode = await ProcessRunner.RunStreamingAsync("dotnet", args, repoRoot, cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new CheckProcessException("build", exitCode, $"lint failed: resource-loading compile guard (exit {exitCode}).");
        }
        return exitCode;
    }

    public static string ResolveLintTargetsPath(string repoRoot)
    {
        var repoTargets = Path.Combine(repoRoot, "tools", "Pal.Build", "Lint.targets");
        if (File.Exists(repoTargets))
        {
            return repoTargets;
        }

        var localTargets = Path.Combine(AppContext.BaseDirectory, "Lint.targets");
        if (File.Exists(localTargets))
        {
            return localTargets;
        }

        return repoTargets;
    }

    private static Command CreateLintGuardCommand(string name, string commandLabel, PalCommandExecutor executor)
    {
        var cmd = new Command(name, "Run resource-lint guard and CLI lint self-tests.");
        cmd.SetAction((parseResult, ct) => executor.ExecuteAsync(
            parseResult,
            commandLabel,
            async (ctx, token) =>
            {
                await RunResourceLintAsync(ctx.RepoRoot, "Debug", token).ConfigureAwait(false);
                var runSettingsRel = File.Exists(Path.Combine(ctx.RepoRoot, "tests", "unit.runsettings"))
                    ? "tests/unit.runsettings"
                    : null;
                await TestOrchestrator.RunDotnetTestStepAsync(
                    ctx,
                    new DotnetTestStepOptions(
                        Name: "Pal.Build.Tests.ResourceLint",
                        ProjectRelPath: "tests/Pal.Build.Tests/Pal.Build.Tests.csproj",
                        RunSettingsRelPath: runSettingsRel,
                        Filter: "FullyQualifiedName~ResourceLint"),
                    token).ConfigureAwait(false);
            },
            ct));
        return cmd;
    }
}
