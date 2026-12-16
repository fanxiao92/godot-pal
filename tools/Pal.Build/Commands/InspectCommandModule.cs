using System.CommandLine;
using Pal.Build.Cli;
using Pal.Build.Core;

namespace Pal.Build.Commands;

public sealed class InspectCommandModule : IPalCommandModule
{
    public const string Usage =
        "Use inspect [--raw-dir <dir>] [--scene <id>] [--scene-graph <from..to>] " +
        "[--script <entry> [--count N] [--include-dialog]] " +
        "[--walk-check <sceneId> --from x,y --to x,y [--interact]] " +
        "[--team <id>] [--magic <objId>] [--corpus-audit].";

    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var rawDirOption = new Option<string?>("--raw-dir")
        {
            Description = "Raw MKF data directory (overrides PAL_RAW_DATA_DIR / .env.local).",
        };

        var inspectCommand = new Command(
            "inspect",
            $"Pure-.NET read-only world/script/map/corpus query (no Godot lock, no disk writes). {Usage}")
        {
            TreatUnmatchedTokensAsErrors = false,
        };
        inspectCommand.Options.Add(rawDirOption);

        inspectCommand.SetAction((parseResult, ct) =>
            RunInspectAsync(parseResult, globalOptions, rawDirOption, executor.Io, ct));

        rootCommand.Subcommands.Add(inspectCommand);
    }

    private static async Task<int> RunInspectAsync(
        ParseResult parseResult,
        PalGlobalOptions globalOptions,
        Option<string?> rawDirOption,
        PalCliIo io,
        CancellationToken cancellationToken)
    {
        var explicitRepoRoot = parseResult.GetValue(globalOptions.RepoRoot);
        var repoRoot = RepoRootResolver.Resolve(explicitRepoRoot);
        LocalEnvLoader.Load(repoRoot);

        var rawDir = parseResult.GetValue(rawDirOption);
        if (string.IsNullOrWhiteSpace(rawDir))
        {
            rawDir = Environment.GetEnvironmentVariable("PAL_RAW_DATA_DIR");
        }

        if (string.IsNullOrWhiteSpace(rawDir) || !Directory.Exists(rawDir))
        {
            io.StdErr.WriteLine($"inspect: raw MKF directory is required via --raw-dir <dir> or PAL_RAW_DATA_DIR. {Usage}");
            return 1;
        }

        var extractProject = Path.Combine(repoRoot, "tools", "Pal.Extract", "Pal.Extract.csproj");
        var buildExit = await ProcessRunner.RunRedirectingOutputToStdErrAsync(
            "dotnet",
            [
                "build",
                extractProject,
                "--configuration",
                "Debug",
                "--nologo",
                "--verbosity",
                "quiet",
                "--disable-build-servers",
            ],
            repoRoot,
            cancellationToken,
            stderr: io.StdErr).ConfigureAwait(false);

        if (buildExit != 0)
        {
            return 1;
        }

        var extractDll = Path.Combine(repoRoot, "tools", "Pal.Extract", "bin", "Debug", "net10.0", "Pal.Extract.dll");
        var queryArgs = new List<string>
        {
            extractDll,
            "query-world",
            "--input",
            rawDir,
        };
        queryArgs.AddRange(parseResult.UnmatchedTokens);

        return await ProcessRunner.RunStreamingAsync(
            "dotnet",
            queryArgs,
            repoRoot,
            cancellationToken).ConfigureAwait(false);
    }
}
