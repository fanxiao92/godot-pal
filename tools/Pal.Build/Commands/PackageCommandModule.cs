using System.CommandLine;
using Pal.Build.Cli;
using Pal.Build.Packaging;

namespace Pal.Build.Commands;

public sealed class PackageCommandModule : IPalCommandModule
{
    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var versionOption = new Option<string?>("--version")
        {
            Description = "Package version tag (default: v0.0.0-dev.<git short sha>).",
        };
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path (overrides GODOT_BIN / PAL_TEST_GODOT).",
        };
        var templatesDirOption = new Option<string?>("--templates-dir")
        {
            Description = "Explicit Godot export templates directory (4.7.2.stable.mono).",
        };
        var prepareAssetsOption = new Option<bool>("--prepare-assets")
        {
            Description = "Optionally auto-prepare offline native assets before packaging (shell mode only).",
        };
        var embedAssetsOption = new Option<bool>("--embed-assets")
        {
            Description = "Build a private local-only Win64 package with 12-domain modern assets embedded (requires `make assets-stage`; DO NOT DISTRIBUTE).",
        };
        var timeoutSecondsOption = new Option<int>("--timeout-seconds")
        {
            Description = "Timeout in seconds for Godot/dotnet subprocesses (30..7200, default: 600).",
            DefaultValueFactory = _ => 600,
        };

        var win64Command = new Command("win64", "Build, audit, and smoke-test Windows x64 pure-engine shell or local embedded package.");
        win64Command.Options.Add(versionOption);
        win64Command.Options.Add(godotPathOption);
        win64Command.Options.Add(templatesDirOption);
        win64Command.Options.Add(prepareAssetsOption);
        win64Command.Options.Add(embedAssetsOption);
        win64Command.Options.Add(timeoutSecondsOption);

        win64Command.SetAction((parseResult, ct) =>
        {
            var version = parseResult.GetValue(versionOption);
            var godotPath = parseResult.GetValue(godotPathOption);
            var templatesDir = parseResult.GetValue(templatesDirOption);
            var prepareAssets = parseResult.GetValue(prepareAssetsOption);
            var embedAssets = parseResult.GetValue(embedAssetsOption);
            var timeoutSeconds = parseResult.GetValue(timeoutSecondsOption);

            return executor.ExecuteAsync(
                parseResult,
                "package win64",
                (ctx, token) => Win64Packager.PackageAsync(
                    new Win64PackageOptions(
                        RepoRoot: ctx.RepoRoot,
                        OutDir: ctx.ArtifactsDir,
                        Version: version,
                        GodotPath: godotPath,
                        TemplatesDir: templatesDir,
                        PrepareAssets: prepareAssets,
                        TimeoutSeconds: timeoutSeconds,
                        EmbedAssets: embedAssets),
                    token,
                    ctx.Io),
                ct,
                defaultOutRelativePath: Win64Packager.DefaultOutRelativePath);
        });

        var packageCommand = new Command("package", "Build and verify offline release packages.");
        packageCommand.Subcommands.Add(win64Command);
        rootCommand.Subcommands.Add(packageCommand);
    }
}
