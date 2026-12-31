using System.CommandLine;
using Pal.Build.Cli;
using Pal.Build.Demo;

namespace Pal.Build.Commands;

internal sealed class DemoCommandModule : IPalCommandModule
{
    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var demoCommand = new Command("demo", "Pal.Rpg.Demo verification commands.");

        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit pinned Godot executable path.",
        };

        var timeoutSecondsOption = new Option<int>("--timeout-seconds")
        {
            Description = "Maximum seconds to wait for headless Pal.Rpg.Demo verification before failing closed (1-1800).",
            DefaultValueFactory = _ => DemoVerifyRunner.DefaultTimeoutSeconds,
        };

        var verifyCommand = new Command("verify", "Run worktree-locked headless Pal.Rpg.Demo interaction self-verification.");
        verifyCommand.Options.Add(godotPathOption);
        verifyCommand.Options.Add(timeoutSecondsOption);
        verifyCommand.SetAction((parseResult, ct) =>
        {
            var godotPath = parseResult.GetValue(godotPathOption);
            var timeoutSeconds = parseResult.GetValue(timeoutSecondsOption);
            return executor.ExecuteAsync(
                parseResult,
                "demo verify",
                (ctx, token) => DemoVerifyRunner.RunAsync(ctx, godotPath, timeoutSeconds, token),
                ct);
        });

        demoCommand.Subcommands.Add(verifyCommand);
        rootCommand.Subcommands.Add(demoCommand);
    }
}
