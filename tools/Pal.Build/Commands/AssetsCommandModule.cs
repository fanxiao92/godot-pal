using System.CommandLine;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Pal.Build.Assets;
using Pal.Build.Cli;
using Pal.Build.Core;

namespace Pal.Build.Commands;

public sealed class AssetsCommandModule : IPalCommandModule
{
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var assetsCommand = new Command("assets", "Stage, prepare, pack, audit, inspect, and check offline native PAL assets.");

        RegisterStage(assetsCommand, executor);
        RegisterPrepare(assetsCommand, executor);
        RegisterPack(assetsCommand, executor);
        RegisterStatus(assetsCommand, globalOptions, executor);
        RegisterAudit(assetsCommand, globalOptions, executor);
        RegisterInspect(assetsCommand, globalOptions, executor);

        rootCommand.Subcommands.Add(assetsCommand);
    }

    private static void RegisterStage(Command assetsCommand, PalCommandExecutor executor)
    {
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path (overrides GODOT_BIN / PAL_TEST_GODOT).",
        };

        var cmd = new Command("stage", "Stage and closure-audit 12-domain modern assets into the shared local cache.");
        cmd.Options.Add(godotPathOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var godotPath = parseResult.GetValue(godotPathOption);

            return executor.ExecuteAsync(
                parseResult,
                "assets stage",
                async (ctx, token) =>
                {
                    var stagingInfo = await AssetStagingPipeline.StageCanonicalAssetsAsync(
                        ctx.RepoRoot,
                        godotPath,
                        ctx.ArtifactsDir,
                        engineLockOwner: "assets-stage",
                        runResourceLint: true,
                        cancellationToken: token,
                        io: ctx.Io).ConfigureAwait(false);

                    var stageText = stagingInfo.PreparedNow
                        ? $"staged({stagingInfo.RebuiltSubdomains?.Length ?? 0} rebuilt)"
                        : "staging-hit";
                    ctx.Io.StdOut.WriteLine(
                        $"Canonical assets staged: signature={stagingInfo.PrepareSignature} staging={stageText} closureAudit=PASSED cutsceneVideos={stagingInfo.CutsceneVideosStatus} (private paths omitted)");
                },
                ct);
        });

        assetsCommand.Subcommands.Add(cmd);
    }

    private static void RegisterPrepare(Command assetsCommand, PalCommandExecutor executor)
    {
        var domainOption = new Option<string?>("--domain")
        {
            Description = "Run a single-domain safe prepare (dialogue|world|audio|cutscenes|cutscene-videos|fire-effects|item-bitmaps|campaign-data).",
        };
        var inputOption = new Option<string?>("--input")
        {
            Description = "Input package directory for single-domain prepare.",
        };
        var outputOption = new Option<string?>("--output")
        {
            Description = "Target output directory for single-domain prepare (must be new or empty).",
        };
        var eventsOption = new Option<string?>("--events")
        {
            Description = "Optional extracted events directory (only for --domain world).",
        };
        var modeOption = new Option<string?>("--mode")
        {
            Description = "Sprite mode for --domain fire-effects (fire|effect|ui|summon|abc|f).",
        };
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path (overrides GODOT_BIN / PAL_TEST_GODOT).",
        };
        var ffmpegPathOption = new Option<string?>("--ffmpeg-path")
        {
            Description = "Explicit ffmpeg executable path (only for --domain cutscene-videos).",
        };
        var timeoutOption = new Option<int?>("--timeout-seconds")
        {
            Description = "Subprocess timeout in seconds for single-domain prepare.",
        };

        var cmd = new Command("prepare", "Prepare 12-domain offline native assets (with raw-asset closure audit) or a single asset domain.");
        cmd.Options.Add(domainOption);
        cmd.Options.Add(inputOption);
        cmd.Options.Add(outputOption);
        cmd.Options.Add(eventsOption);
        cmd.Options.Add(modeOption);
        cmd.Options.Add(godotPathOption);
        cmd.Options.Add(ffmpegPathOption);
        cmd.Options.Add(timeoutOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var domain = parseResult.GetValue(domainOption);
            var input = parseResult.GetValue(inputOption);
            var output = parseResult.GetValue(outputOption);
            var events = parseResult.GetValue(eventsOption);
            var mode = parseResult.GetValue(modeOption);
            var godotPath = parseResult.GetValue(godotPathOption);
            var ffmpegPath = parseResult.GetValue(ffmpegPathOption);
            var timeout = parseResult.GetValue(timeoutOption);

            return executor.ExecuteAsync(
                parseResult,
                "assets prepare",
                async (ctx, token) =>
                {
                    if (!string.IsNullOrWhiteSpace(domain))
                    {
                        await SingleDomainPrepareExecutor.ExecuteAsync(
                            new SingleDomainPrepareRequest(
                                RepoRoot: ctx.RepoRoot,
                                Domain: domain,
                                InputPath: input,
                                OutputPath: output,
                                EventsPath: events,
                                Mode: mode,
                                GodotPath: godotPath,
                                FfmpegPath: ffmpegPath,
                                TimeoutSeconds: timeout),
                            token,
                            ctx.Io.StdOut).ConfigureAwait(false);
                        return;
                    }

                    var stagingInfo = await AssetStagingPipeline.StageCanonicalAssetsAsync(
                        ctx.RepoRoot,
                        godotPath,
                        ctx.ArtifactsDir,
                        engineLockOwner: "assets-prepare",
                        runResourceLint: true,
                        cancellationToken: token,
                        io: ctx.Io).ConfigureAwait(false);

                    var stageText = stagingInfo.PreparedNow
                        ? $"staged({stagingInfo.RebuiltSubdomains?.Length ?? 0} rebuilt)"
                        : "staging-hit";
                    ctx.Io.StdOut.WriteLine(
                        $"Offline native assets prepared: signature={stagingInfo.PrepareSignature} staging={stageText} cutsceneVideos={stagingInfo.CutsceneVideosStatus} (private paths omitted)");
                },
                ct);
        });

        assetsCommand.Subcommands.Add(cmd);
    }

    private static void RegisterPack(Command assetsCommand, PalCommandExecutor executor)
    {
        var onlyOption = new Option<string>("--only")
        {
            Description = "Pack subset to generate (assets|audio|all).",
            DefaultValueFactory = _ => "all",
        };
        onlyOption.AcceptOnlyFromAmong("assets", "audio", "all");

        var outDirOption = new Option<string?>("--out-dir")
        {
            Description = "Output directory for generated .pck files (default: .artifacts/asset-packs).",
        };

        var inputDirOption = new Option<string?>("--input-dir", "--source-dir")
        {
            Description = "Direct staging source directory to pack (bypasses full 12-domain pipeline).",
        };

        var prepareSignatureOption = new Option<string?>("--prepare-signature")
        {
            Description = "PrepareSignature embedded in native pack manifests (direct pack mode; default: manual).",
        };

        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path (overrides GODOT_BIN / PAL_TEST_GODOT).",
        };

        var timeoutOption = new Option<int>("--timeout-seconds")
        {
            Description = "Subprocess timeout in seconds for Godot packer (1..7200).",
            DefaultValueFactory = _ => 1800,
        };

        var cmd = new Command("pack", "Build canonical external .pck asset packs (or pack a direct staging directory).");
        cmd.Options.Add(onlyOption);
        cmd.Options.Add(outDirOption);
        cmd.Options.Add(inputDirOption);
        cmd.Options.Add(prepareSignatureOption);
        cmd.Options.Add(godotPathOption);
        cmd.Options.Add(timeoutOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var only = parseResult.GetValue(onlyOption) ?? "all";
            var outDir = parseResult.GetValue(outDirOption);
            var inputDir = parseResult.GetValue(inputDirOption);
            var signature = parseResult.GetValue(prepareSignatureOption);
            var godotPath = parseResult.GetValue(godotPathOption);
            var timeout = parseResult.GetValue(timeoutOption);

            return executor.ExecuteAsync(
                parseResult,
                "assets pack",
                async (ctx, token) =>
                {
                    if (!string.IsNullOrWhiteSpace(inputDir))
                    {
                        var resolvedOutDir = !string.IsNullOrWhiteSpace(outDir)
                            ? RepoRootResolver.ResolvePathUnderRoot(ctx.RepoRoot, outDir)
                            : Path.GetFullPath(Path.Combine(ctx.RepoRoot, ExternalAssetPackInspector.ExternalWorktreeLocalPackRelDir));

                        await ExternalAssetPacker.PackDirectAsync(
                            new DirectAssetPackRequest(
                                RepoRoot: ctx.RepoRoot,
                                SourceDir: inputDir,
                                OutDir: resolvedOutDir,
                                Only: only,
                                PrepareSignature: string.IsNullOrWhiteSpace(signature) ? "manual" : signature,
                                GodotPath: godotPath,
                                TimeoutSeconds: timeout),
                            token,
                            ctx.Io).ConfigureAwait(false);
                        return;
                    }

                    await ExternalAssetPacker.PackCanonicalPipelineAsync(
                        ctx.RepoRoot,
                        outDir,
                        only,
                        godotPath,
                        ctx.ArtifactsDir,
                        token,
                        ctx.Io).ConfigureAwait(false);
                },
                ct);
        });

        assetsCommand.Subcommands.Add(cmd);
    }

    private static void RegisterStatus(Command assetsCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var assetsPckDirOption = new Option<string?>("--assets-pck-dir")
        {
            Description = "Explicit external asset pack directory (fail-closed, no fallback).",
        };

        var cmd = new Command("status", "Validate external .pck packs and report readiness status.");
        cmd.Options.Add(assetsPckDirOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var assetsPckDir = parseResult.GetValue(assetsPckDirOption);
            var asJson = parseResult.GetValue(globalOptions.Json);

            return executor.ExecuteAsync(
                parseResult,
                "assets status",
                (ctx, _) =>
                {
                    if (asJson)
                    {
                        ctx.SuppressSummaryJsonLine = true;
                    }

                    var packConfig = ExternalAssetPackInspector.ResolveExternalAssetPackConfig(ctx.RepoRoot, assetsPckDir);
                    if (asJson)
                    {
                        var payload = new Dictionary<string, object?>
                        {
                            ["status"] = "READY",
                            ["source"] = packConfig.Source,
                            ["packDir"] = "<redacted:PAL_ASSETS_PACK_DIR>",
                            ["signature"] = packConfig.PrepareSignature,
                            ["cacheKey"] = packConfig.CacheKey,
                            ["packs"] = packConfig.Packs,
                            ["goldensHit"] = packConfig.GoldensHit,
                        };
                        ctx.Io.StdOut.WriteLine(JsonSerializer.Serialize(payload, IndentedJson));
                    }
                    else
                    {
                        var goldenState = packConfig.GoldensHit ? "HIT" : "MISS";
                        ctx.Io.StdOut.WriteLine(
                            $"Canonical asset packs: status=READY source={packConfig.Source} signature={packConfig.PrepareSignature} packs={string.Join(',', packConfig.Packs)} goldens={goldenState} (private paths omitted)");
                    }

                    return Task.CompletedTask;
                },
                ct);
        });

        assetsCommand.Subcommands.Add(cmd);
    }

    private static void RegisterAudit(Command assetsCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var assetsPckDirOption = new Option<string?>("--assets-pck-dir")
        {
            Description = "Explicit external asset pack directory to audit.",
        };
        var preparedDirOption = new Option<string?>("--prepared-dir")
        {
            Description = "Explicit prepared staging directory to audit instead of .pck directory.",
        };

        var cmd = new Command("audit", "Run pure-.NET raw-asset campaign closure audit against raw archives.");
        cmd.Options.Add(assetsPckDirOption);
        cmd.Options.Add(preparedDirOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var assetsPckDir = parseResult.GetValue(assetsPckDirOption);
            var preparedDir = parseResult.GetValue(preparedDirOption);
            var asJson = parseResult.GetValue(globalOptions.Json);

            return executor.ExecuteAsync(
                parseResult,
                "assets audit",
                async (ctx, token) =>
                {
                    if (asJson)
                    {
                        ctx.SuppressSummaryJsonLine = true;
                    }

                    await AssetStagingPipeline.RunAssetsAuditAsync(
                        ctx.RepoRoot,
                        assetsPckDir,
                        preparedDir,
                        ctx.ArtifactsDir,
                        asJson,
                        token,
                        ctx.Io).ConfigureAwait(false);
                },
                ct);
        });

        assetsCommand.Subcommands.Add(cmd);
    }

    private static void RegisterInspect(Command assetsCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var cmd = new Command("inspect", "Inspect PAL_RAW_DATA_DIR archive inventory with strict path redaction.");

        cmd.SetAction((parseResult, ct) =>
        {
            var asJson = parseResult.GetValue(globalOptions.Json);

            return executor.ExecuteAsync(
                parseResult,
                "assets inspect",
                async (ctx, token) =>
                {
                    if (asJson)
                    {
                        ctx.SuppressSummaryJsonLine = true;
                    }

                    await AssetStagingPipeline.RunAssetsInspectAsync(ctx.RepoRoot, asJson, token, ctx.Io).ConfigureAwait(false);
                },
                ct);
        });

        assetsCommand.Subcommands.Add(cmd);
    }
}
