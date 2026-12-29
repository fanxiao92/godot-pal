using System.CommandLine;
using Microsoft.Extensions.Logging;
using Pal.Build.Cli;
using Pal.Build.Core;

namespace Pal.Build.Commands;

public sealed class GodotCommandModule : IPalCommandModule
{
    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var godotCommand = new Command("godot", "Install, locate, and warm-import the pinned Godot .NET toolchain.");

        RegisterInstall(godotCommand, executor);
        RegisterInstallTemplates(godotCommand, executor);
        RegisterLocate(godotCommand, executor);
        RegisterImport(godotCommand, executor);

        rootCommand.Subcommands.Add(godotCommand);
    }

    private static void RegisterInstall(Command godotCommand, PalCommandExecutor executor)
    {
        var platformOption = new Option<string>("--platform")
        {
            Description = "Target platform archive to download (auto|win64|linux).",
            DefaultValueFactory = _ => "auto",
        };
        platformOption.AcceptOnlyFromAmong("auto", "win64", "linux");

        var destinationOption = new Option<string?>("--destination")
        {
            Description = "Target directory for installing pinned Godot (must not already exist).",
        };

        var archiveOption = new Option<string?>("--archive")
        {
            Description = "Optional local Godot archive path to verify and extract instead of downloading.",
        };

        var cmd = new Command("install", "Download and verify pinned official Godot 4.7.2-stable mono.");
        cmd.Options.Add(platformOption);
        cmd.Options.Add(destinationOption);
        cmd.Options.Add(archiveOption);
        cmd.SetAction((parseResult, ct) =>
        {
            var platform = parseResult.GetValue(platformOption) ?? "auto";
            var destination = parseResult.GetValue(destinationOption);
            var archive = parseResult.GetValue(archiveOption);
            return executor.ExecuteAsync(
                parseResult,
                "godot install",
                async (ctx, token) =>
                {
                    await GodotToolchain.InstallGodotAsync(
                        destination: destination,
                        platform: platform,
                        archivePath: archive,
                        cancellationToken: token,
                        io: ctx.Io).ConfigureAwait(false);
                },
                ct);
        });

        godotCommand.Subcommands.Add(cmd);
    }

    private static void RegisterInstallTemplates(Command godotCommand, PalCommandExecutor executor)
    {
        var destinationOption = new Option<string?>("--destination")
        {
            Description = "Target export templates directory (defaults to OS Godot templates dir).",
        };

        var archiveOption = new Option<string?>("--archive")
        {
            Description = "Optional local .tpz archive path to verify and install instead of downloading.",
        };

        var forceOption = new Option<bool>("--force")
        {
            Description = "Reinstall export templates even when target directory is already complete.",
        };

        var cmd = new Command("install-templates", "Download and install pinned Godot 4.7.2-stable mono export templates.");
        cmd.Options.Add(destinationOption);
        cmd.Options.Add(archiveOption);
        cmd.Options.Add(forceOption);
        cmd.SetAction((parseResult, ct) =>
        {
            var destination = parseResult.GetValue(destinationOption);
            var archive = parseResult.GetValue(archiveOption);
            var force = parseResult.GetValue(forceOption);
            return executor.ExecuteAsync(
                parseResult,
                "godot install-templates",
                async (ctx, token) =>
                {
                    await GodotToolchain.InstallExportTemplatesAsync(
                        destination: destination,
                        archivePath: archive,
                        force: force,
                        cancellationToken: token,
                        io: ctx.Io).ConfigureAwait(false);
                },
                ct);
        });

        godotCommand.Subcommands.Add(cmd);
    }

    private static void RegisterLocate(Command godotCommand, PalCommandExecutor executor)
    {
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path (overrides GODOT_BIN / PAL_TEST_GODOT).",
        };

        var cmd = new Command("locate", "Resolve and verify pinned Godot executable version.");
        cmd.Options.Add(godotPathOption);
        cmd.SetAction((parseResult, ct) =>
        {
            var godotPath = parseResult.GetValue(godotPathOption);
            return executor.ExecuteAsync(
                parseResult,
                "godot locate",
                async (ctx, token) =>
                {
                    var (exe, ver) = await GodotToolchain.ResolveReadyGodotBinaryAsync(
                        godotPath,
                        ctx.RepoRoot,
                        token).ConfigureAwait(false);
                    ctx.Io.StdOut.WriteLine($"{exe} ({ver})");
                },
                ct);
        });

        godotCommand.Subcommands.Add(cmd);
    }

    private static void RegisterImport(Command godotCommand, PalCommandExecutor executor)
    {
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path (overrides GODOT_BIN / PAL_TEST_GODOT).",
        };

        var cmd = new Command("import", "Warm Godot --headless --editor --import cache for Pal.Game & Pal.Game.Tests.");
        cmd.Options.Add(godotPathOption);
        cmd.SetAction((parseResult, ct) =>
        {
            var godotPath = parseResult.GetValue(godotPathOption);
            return executor.ExecuteAsync(
                parseResult,
                "godot import",
                (ctx, token) => RunGodotImportWarmupAsync(ctx, godotPath, token),
                ct);
        });

        godotCommand.Subcommands.Add(cmd);
    }

    internal static async Task RunGodotImportWarmupAsync(
        PalCommandContext context,
        string? godotPath,
        CancellationToken cancellationToken)
    {
        var repoRoot = context.RepoRoot;
        var logger = context.Io.CreateLogger<GodotCommandModule>();
        await Testing.TestOrchestrator.EnsureLintOnceAsync(context, "Debug", cancellationToken).ConfigureAwait(false);

        using var engineLock = PalLockManager.AcquireEngineLock(repoRoot, "godot-import");
        var (godotExe, _) = await GodotToolchain.ResolveReadyGodotBinaryAsync(godotPath, repoRoot, cancellationToken).ConfigureAwait(false);

        var isolatedEnv = PalUserIsolation.GetIsolatedUserEnv(repoRoot, godotExe: godotExe);
        var envOverrides = isolatedEnv.ToDictionary(kv => kv.Key, kv => (string?)kv.Value, StringComparer.Ordinal);

        foreach (var relProj in new[] { Path.Combine("src", "Pal.Game"), Path.Combine("tests", "Pal.Game.Tests") })
        {
            await WarmGodotProjectImportAsync(context, godotExe, envOverrides, relProj, logger, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static async Task WarmGodotProjectImportAsync(
        PalCommandContext context,
        string godotExe,
        IReadOnlyDictionary<string, string?> envOverrides,
        string relProj,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var repoRoot = context.RepoRoot;
        var projDir = Path.Combine(repoRoot, relProj.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(Path.Combine(projDir, "project.godot")))
        {
            return;
        }

        var displayRel = relProj.Replace('\\', '/');
        logger.LogInformation("Godot import warmup: Project={Project}", displayRel);
        var exitCode = await ProcessRunner.RunStreamingAsync(
            godotExe,
            ["--headless", "--path", projDir, "--editor", "--import"],
            repoRoot,
            cancellationToken,
            envOverrides).ConfigureAwait(false);

        var phase = $"godot-import:{displayRel}";
        context.Verification?.Executed.LastOrDefault()?.RecordProcess(phase, exitCode);
        if (exitCode != 0)
        {
            throw new CheckProcessException(phase, exitCode, $"Godot import warmup failed for {displayRel} (exit {exitCode}).");
        }
    }
}
