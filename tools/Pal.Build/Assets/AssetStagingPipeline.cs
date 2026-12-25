using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Pal.Build.Commands;
using Pal.Build.Core;

namespace Pal.Build.Assets;

public static class AssetStagingPipeline
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    public static async Task<T3StagingInfo> InitializeStagingAsync(
        string repoRoot,
        string? godotPath,
        bool runResourceLint,
        CancellationToken cancellationToken = default,
        PalCliIo? io = null)
    {
        var effectiveIo = io ?? PalCliIo.Null;
        var logger = effectiveIo.LoggerFactory.CreateLogger(typeof(AssetStagingPipeline).FullName!);
        var rawDir = ExternalAssetPackInspector.GetRawDataDirectory();
        var rawFileHashes = ExternalAssetPackInspector.GetRawArchiveMap(rawDir);
        var aviFingerprint = ExternalAssetPackInspector.GetCutsceneAviFingerprint(rawDir);
        var subdomainPlan = ExternalAssetPackInspector.GetSubdomainPlan(rawFileHashes, aviFingerprint);

        (bool IsHit, T3StagingInfo Info, List<T3SubdomainSpec> Dirty) ResolveStagingHitState()
        {
            var currentInfo = ExternalAssetPackInspector.GetStagingInfo(requireRawData: true);
            ExternalAssetPackInspector.ValidateStagingPathsForWrite(currentInfo.StagingDir!, subdomainPlan);
            var dirty = new List<T3SubdomainSpec>();
            foreach (var sub in subdomainPlan)
            {
                if (!TestSubdomainCacheHit(currentInfo.StagingDir!, sub))
                {
                    dirty.Add(sub);
                }
            }

            if (currentInfo.StagingHit && dirty.Count == 0)
            {
                RejectPreparedRemaps(currentInfo.StagingDir!);
                var cvStatus = ReadCutsceneVideoStatus(currentInfo.StagingDir!) ?? "cached";
                return (true, currentInfo with
                {
                    PreparedNow = false,
                    RebuiltSubdomains = [],
                    CutsceneVideosStatus = cvStatus,
                }, dirty);
            }

            return (false, currentInfo, dirty);
        }

        if (runResourceLint)
        {
            await LintCommandModule.RunResourceLintAsync(repoRoot, "Debug", cancellationToken).ConfigureAwait(false);
        }

        var initialState = ResolveStagingHitState();
        if (initialState.IsHit)
        {
            return initialState.Info;
        }

        using var cacheWriteLock = PalLockManager.AcquireCacheWriteLock("t3-staging-prepare");
        var lockedState = ResolveStagingHitState();
        if (lockedState.IsHit)
        {
            return lockedState.Info;
        }

        var info = lockedState.Info;
        var stagingDir = info.StagingDir!;
        var dirtyNames = new HashSet<string>(lockedState.Dirty.Select(d => d.Name), StringComparer.Ordinal);
        var subByName = subdomainPlan.ToDictionary(s => s.Name, StringComparer.Ordinal);

        Directory.CreateDirectory(stagingDir);
        InvalidateClosureAuditStamp(stagingDir);

        var (godotExe, _) = await GodotToolchain.ResolveReadyGodotBinaryAsync(godotPath, repoRoot, cancellationToken).ConfigureAwait(false);
        var extractProj = Path.Combine(repoRoot, "tools", "Pal.Extract", "Pal.Extract.csproj");
        var gameProj = Path.Combine(repoRoot, "src", "Pal.Game", "Pal.Game.csproj");

        logger.LogInformation("Building Pal.Extract once for canonical asset staging: DirtyCount={DirtyCount}, TotalCount={TotalCount}", dirtyNames.Count, subdomainPlan.Count);
        var buildExtractExit = await ProcessRunner.RunStreamingAsync(
            "dotnet",
            ["build", extractProj, "--configuration", "Release", "--nologo", "--verbosity", "quiet"],
            repoRoot,
            cancellationToken).ConfigureAwait(false);
        if (buildExtractExit != 0)
        {
            throw new InvalidOperationException($"Failed to build Pal.Extract (exit {buildExtractExit}).");
        }

        var extractDll = ResolvePalExtractDll(repoRoot);

        logger.LogInformation("Building Pal.Game once for canonical native resource staging");
        var buildGameExit = await ProcessRunner.RunStreamingAsync(
            "dotnet",
            ["build", gameProj, "--disable-build-servers", "--nologo", "--verbosity", "quiet"],
            repoRoot,
            cancellationToken).ConfigureAwait(false);
        if (buildGameExit != 0)
        {
            throw new InvalidOperationException($"Failed to build Pal.Game (exit {buildGameExit}).");
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), $"pal-staging-work-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        // Transient Godot build path so single-domain prepare embeds canonical res://Assets/... URIs;
        // always removed in finally so zero loose files or junctions remain in the worktree.
        var transientAssetsDir = Path.GetFullPath(Path.Combine(repoRoot, "src", "Pal.Game", "Assets"));
        var prevSkipBuild = Environment.GetEnvironmentVariable("PAL_PREPARE_SKIP_BUILD");
        var rebuilt = new List<string>();
        var videoStatus = "cached";

        try
        {
            Environment.SetEnvironmentVariable("PAL_PREPARE_SKIP_BUILD", "1");

            var gdignorePath = Path.Combine(stagingDir, ".gdignore");
            if (!File.Exists(gdignorePath))
            {
                File.WriteAllText(gdignorePath, string.Empty, Utf8NoBom);
            }

            if (Directory.Exists(transientAssetsDir))
            {
                Directory.Delete(transientAssetsDir, recursive: true);
            }

            Directory.CreateDirectory(transientAssetsDir);

            var refSdlpal = Path.Combine(repoRoot, "reference", "sdlpal");

            // 1. Dialogue
            if (dirtyNames.Contains("dialogue"))
            {
                var extDialogue = Path.Combine(tempRoot, "extract-dialogue");
                logger.LogInformation("Extracting real bilingual dialogue and full RGM.MKF portraits: Subdomain={Subdomain}", "dialogue");
                await InvokePalExtractBuiltAsync(extractDll, extractProj, repoRoot,
                    ["extract-dialogue", "--input", rawDir, "--reference", refSdlpal, "--output", extDialogue],
                    cancellationToken).ConfigureAwait(false);
                var dlgOut = Path.Combine(transientAssetsDir, "Dialogue");
                logger.LogInformation("Preparing native Godot bilingual dialogue assets: Subdomain={Subdomain}", "dialogue");
                await SingleDomainPrepareExecutor.ExecuteAsync(
                    new SingleDomainPrepareRequest(repoRoot, "dialogue", extDialogue, dlgOut, GodotPath: godotExe),
                    cancellationToken,
                    effectiveIo.StdOut).ConfigureAwait(false);
                PublishSubdomainDirectory(dlgOut, Path.Combine(stagingDir, "Dialogue"));
                WriteSubdomainStamp(stagingDir, subByName["dialogue"]);
                rebuilt.Add("dialogue");
            }

            // 2. World (all scenes)
            if (dirtyNames.Contains("world"))
            {
                var extEvents = Path.Combine(tempRoot, "extract-events");
                logger.LogInformation("Exporting real SSS.MKF events from PAL_RAW_DATA_DIR: Subdomain={Subdomain}", "world");
                await InvokePalExtractBuiltAsync(extractDll, extractProj, repoRoot,
                    ["export-events", "--input", rawDir, "--output", extEvents],
                    cancellationToken).ConfigureAwait(false);
                var extWorld = Path.Combine(tempRoot, "extract-world");
                logger.LogInformation("Extracting real multi-scene world bundle (scenes=all): Subdomain={Subdomain}", "world");
                await InvokePalExtractBuiltAsync(extractDll, extractProj, repoRoot,
                    ["extract-world", "--input", rawDir, "--output", extWorld, "--scenes", "all", "--palette", "0", "--lighting", "day", "--no-preview"],
                    cancellationToken).ConfigureAwait(false);
                var worldOut = Path.Combine(transientAssetsDir, "World");
                logger.LogInformation("Preparing native Godot multi-scene world assets: Subdomain={Subdomain}, TimeoutSeconds={TimeoutSeconds}", "world", 3600);
                await SingleDomainPrepareExecutor.ExecuteAsync(
                    new SingleDomainPrepareRequest(repoRoot, "world", extWorld, worldOut, EventsPath: extEvents, GodotPath: godotExe, TimeoutSeconds: 3600),
                    cancellationToken,
                    effectiveIo.StdOut).ConfigureAwait(false);
                PublishSubdomainDirectory(worldOut, Path.Combine(stagingDir, "World"));
                WriteSubdomainStamp(stagingDir, subByName["world"]);
                rebuilt.Add("world");
            }

            // 3. Audio (all BGM + all SFX)
            if (dirtyNames.Contains("audio"))
            {
                var extAudio = Path.Combine(tempRoot, "extract-audio");
                logger.LogInformation("Exporting real audio bundle (bgm=all, sfx=all): Subdomain={Subdomain}", "audio");
                await InvokePalExtractBuiltAsync(extractDll, extractProj, repoRoot,
                    ["export-audio", "--input", rawDir, "--output", extAudio, "--bgm-ids", "all", "--sfx-ids", "all"],
                    cancellationToken).ConfigureAwait(false);
                var audioOut = Path.Combine(transientAssetsDir, "Audio");
                logger.LogInformation("Preparing native Godot audio assets: Subdomain={Subdomain}", "audio");
                await SingleDomainPrepareExecutor.ExecuteAsync(
                    new SingleDomainPrepareRequest(repoRoot, "audio", extAudio, audioOut, GodotPath: godotExe, TimeoutSeconds: 600),
                    cancellationToken,
                    effectiveIo.StdOut).ConfigureAwait(false);
                PublishSubdomainDirectory(audioOut, Path.Combine(stagingDir, "Audio"));
                WriteSubdomainStamp(stagingDir, subByName["audio"]);
                rebuilt.Add("audio");
            }

            // 4. Cutscenes (rng=all, fbp=all, mgo=default)
            if (dirtyNames.Contains("cutscenes"))
            {
                var extCutscenes = Path.Combine(tempRoot, "extract-cutscenes");
                logger.LogInformation("Exporting real cutscene bundle (rng=all, fbp=all, mgo=default): Subdomain={Subdomain}", "cutscenes");
                await InvokePalExtractBuiltAsync(extractDll, extractProj, repoRoot,
                    ["export-cutscenes", "--input", rawDir, "--output", extCutscenes, "--rng-ids", "all", "--fbp-ids", "all", "--mgo-ids", "default"],
                    cancellationToken).ConfigureAwait(false);
                var cutscenesOut = Path.Combine(transientAssetsDir, "Cutscenes");
                logger.LogInformation("Preparing native Godot cutscene assets: Subdomain={Subdomain}", "cutscenes");
                await SingleDomainPrepareExecutor.ExecuteAsync(
                    new SingleDomainPrepareRequest(repoRoot, "cutscenes", extCutscenes, cutscenesOut, GodotPath: godotExe, TimeoutSeconds: 600),
                    cancellationToken,
                    effectiveIo.StdOut).ConfigureAwait(false);
                PublishSubdomainDirectory(cutscenesOut, Path.Combine(stagingDir, "Cutscenes"));
                WriteSubdomainStamp(stagingDir, subByName["cutscenes"]);
                rebuilt.Add("cutscenes");
            }

            // 5. Conditional CutsceneVideos
            if (dirtyNames.Contains("cutscene-videos"))
            {
                var videoOut = Path.Combine(tempRoot, "CutsceneVideos");
                logger.LogInformation("Conditional AVI->OGV transcode: Subdomain={Subdomain}", "cutscene-videos");
                await SingleDomainPrepareExecutor.ExecuteAsync(
                    new SingleDomainPrepareRequest(repoRoot, "cutscene-videos", rawDir, videoOut, TimeoutSeconds: 180),
                    cancellationToken,
                    effectiveIo.StdOut).ConfigureAwait(false);

                var targetVideoDir = Path.Combine(stagingDir, "CutsceneVideos");
                if (Directory.Exists(videoOut))
                {
                    var ogvCount = Directory.EnumerateFiles(videoOut, "*.ogv").Count();
                    videoStatus = $"transcoded={ogvCount};skipped=false;status=transcoded";
                    PublishSubdomainDirectory(videoOut, targetVideoDir);
                }
                else
                {
                    videoStatus = "transcoded=0;skipped=true;reason=no-avi-files";
                    if (Directory.Exists(targetVideoDir))
                    {
                        Directory.Delete(targetVideoDir, recursive: true);
                    }

                    Directory.CreateDirectory(targetVideoDir);
                }

                WriteSubdomainStamp(stagingDir, subByName["cutscene-videos"], new Dictionary<string, object?>
                {
                    ["videoStatus"] = videoStatus,
                });
                rebuilt.Add("cutscene-videos");
            }

            // 6-10. Battle sprite domains (fire-effects, effect-sprite, ui-sprite, fighter-sprites, enemy-sprites)
            var spriteDomains = new (string Name, string Archive, string Mode, string Subdir, int Timeout, string Label)[]
            {
                ("fire-effects", "fire", "fire", "FireEffects", 300, "FIRE.MKF spell VFX"),
                ("effect-sprite", "effect", "effect", "EffectSprite", 120, "DATA.MKF chunk 10 lpEffectSprite"),
                ("ui-sprite", "ui", "ui", "UiSprite", 120, "DATA.MKF chunk 9 gpSpriteUI"),
                ("fighter-sprites", "f", "f", "FighterSprites", 300, "F.MKF fighter & summon sprites"),
                ("enemy-sprites", "abc", "abc", "EnemySprites", 600, "ABC.MKF enemy battle sprites"),
            };

            foreach (var sd in spriteDomains)
            {
                if (!dirtyNames.Contains(sd.Name))
                {
                    continue;
                }

                var extDir = Path.Combine(tempRoot, $"extract-{sd.Archive}");
                logger.LogInformation("Exporting and preparing sprite domain: Subdomain={Subdomain}, Label={Label}", sd.Name, sd.Label);
                await InvokePalExtractBuiltAsync(extractDll, extractProj, repoRoot,
                    ["export-battle-images", "--input", rawDir, "--archive", sd.Archive, "--output", extDir],
                    cancellationToken).ConfigureAwait(false);
                var outDir = Path.Combine(transientAssetsDir, sd.Subdir);
                await SingleDomainPrepareExecutor.ExecuteAsync(
                    new SingleDomainPrepareRequest(repoRoot, "fire-effects", extDir, outDir, Mode: sd.Mode, GodotPath: godotExe, TimeoutSeconds: sd.Timeout),
                    cancellationToken,
                    effectiveIo.StdOut).ConfigureAwait(false);
                PublishSubdomainDirectory(outDir, Path.Combine(stagingDir, sd.Subdir));
                WriteSubdomainStamp(stagingDir, subByName[sd.Name]);
                rebuilt.Add(sd.Name);
            }

            // 11. ItemBitmaps (BALL.MKF)
            if (dirtyNames.Contains("item-bitmaps"))
            {
                var extBall = Path.Combine(tempRoot, "extract-ball");
                logger.LogInformation("Exporting and preparing BALL.MKF item bitmaps: Subdomain={Subdomain}", "item-bitmaps");
                await InvokePalExtractBuiltAsync(extractDll, extractProj, repoRoot,
                    ["export-battle-images", "--input", rawDir, "--archive", "ball", "--output", extBall],
                    cancellationToken).ConfigureAwait(false);
                var ballOut = Path.Combine(transientAssetsDir, "ItemBitmaps");
                await SingleDomainPrepareExecutor.ExecuteAsync(
                    new SingleDomainPrepareRequest(repoRoot, "item-bitmaps", extBall, ballOut, GodotPath: godotExe, TimeoutSeconds: 600),
                    cancellationToken,
                    effectiveIo.StdOut).ConfigureAwait(false);
                PublishSubdomainDirectory(ballOut, Path.Combine(stagingDir, "ItemBitmaps"));
                WriteSubdomainStamp(stagingDir, subByName["item-bitmaps"]);
                rebuilt.Add("item-bitmaps");
            }

            // 12. CampaignData
            if (dirtyNames.Contains("campaign-data"))
            {
                var extCampaign = Path.Combine(tempRoot, "extract-campaign-data");
                logger.LogInformation("Exporting and preparing PalCampaignData.res: Subdomain={Subdomain}", "campaign-data");
                await InvokePalExtractBuiltAsync(extractDll, extractProj, repoRoot,
                    ["export-campaign-data", "--input", rawDir, "--output", extCampaign],
                    cancellationToken).ConfigureAwait(false);
                var campaignOut = Path.Combine(transientAssetsDir, "CampaignData");
                await SingleDomainPrepareExecutor.ExecuteAsync(
                    new SingleDomainPrepareRequest(repoRoot, "campaign-data", extCampaign, campaignOut, GodotPath: godotExe, TimeoutSeconds: 180),
                    cancellationToken,
                    effectiveIo.StdOut).ConfigureAwait(false);
                PublishSubdomainDirectory(campaignOut, Path.Combine(stagingDir, "CampaignData"));
                WriteSubdomainStamp(stagingDir, subByName["campaign-data"]);
                rebuilt.Add("campaign-data");
            }

            // Rebuilt domains may have repaired stale files; check the entire tree before publication.
            RejectPreparedRemaps(stagingDir);

            var subdomainHashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var sub in subdomainPlan)
            {
                subdomainHashes[sub.Name] = sub.Hash;
            }

            var cacheManifest = new Dictionary<string, object?>
            {
                ["rawHash"] = info.RawHash,
                ["prepareSignature"] = info.PrepareSignature,
                ["assetRootUri"] = ExternalAssetPackInspector.CanonicalAssetRootUri,
                ["subdomains"] = subdomainHashes,
                ["createdAtUtc"] = DateTime.UtcNow.ToString("O"),
            };

            var manifestPath = Path.Combine(stagingDir, "cache-manifest.json");
            var manifestTmp = $"{manifestPath}.tmp.{Guid.NewGuid():N}";
            File.WriteAllText(manifestTmp, JsonSerializer.Serialize(cacheManifest, IndentedJson) + "\n", Utf8NoBom);
            File.Move(manifestTmp, manifestPath, overwrite: true);

            return info with
            {
                StagingHit = true,
                PreparedNow = rebuilt.Count > 0,
                RebuiltSubdomains = rebuilt.ToArray(),
                CutsceneVideosStatus = videoStatus,
            };
        }
        finally
        {
            Environment.SetEnvironmentVariable("PAL_PREPARE_SKIP_BUILD", prevSkipBuild);
            try { if (Directory.Exists(transientAssetsDir)) Directory.Delete(transientAssetsDir, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public static async Task<T3StagingInfo> StageCanonicalAssetsAsync(
        string repoRoot,
        string? godotPath,
        string? artifactsDir,
        string engineLockOwner,
        bool runResourceLint = true,
        CancellationToken cancellationToken = default,
        PalCliIo? io = null)
    {
        var effectiveIo = io ?? PalCliIo.Null;
        var logger = effectiveIo.LoggerFactory.CreateLogger(typeof(AssetStagingPipeline).FullName!);

        T3StagingInfo stagingInfo;
        using (PalLockManager.AcquireEngineLock(repoRoot, engineLockOwner))
        {
            stagingInfo = await InitializeStagingAsync(
                repoRoot,
                godotPath,
                runResourceLint,
                cancellationToken,
                effectiveIo).ConfigureAwait(false);
        }

        var rawDir = ExternalAssetPackInspector.GetRawDataDirectory();
        var rawFileHashes = ExternalAssetPackInspector.GetRawArchiveMap(rawDir);
        var aviFingerprint = ExternalAssetPackInspector.GetCutsceneAviFingerprint(rawDir);
        var subdomainPlan = ExternalAssetPackInspector.GetSubdomainPlan(rawFileHashes, aviFingerprint);
        var planHash = ExternalAssetPackInspector.ComputeSubdomainPlanHash(subdomainPlan);

        logger.LogInformation("Running mandatory raw-asset full closure audit on staging: CutsceneVideosStatus={CutsceneVideosStatus}", stagingInfo.CutsceneVideosStatus);
        int? auditExit = null;
        DirectoryInfo? auditOutput = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            auditOutput = CreateAuditOutput(repoRoot, rawDir, stagingInfo.CacheRoot);
            // dotnet run also exits 1 on a build failure. Only the audit DLL's own
            // exit code can authorize invalidating a domain stamp.
            var auditDll = await BuildStagingAuditAsync(repoRoot, auditOutput.FullName, cancellationToken).ConfigureAwait(false);
            // ProcessRunner cancels the wait, not the child. Keep its files until exit.
            cancellationToken.ThrowIfCancellationRequested();
            auditExit = await RunAssetsAuditProcessAsync(
                repoRoot,
                [auditDll],
                assetsPckDir: null,
                preparedDir: stagingInfo.StagingDir,
                artifactsDir: artifactsDir,
                asJson: false,
                cancellationToken: CancellationToken.None,
                io: effectiveIo).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            EnsureAuditSucceeded(auditExit.Value);
        }
        catch
        {
            // Pal.Extract reports a failed closure audit with exit 1. A launch failure,
            // cancellation or abnormal process exit is not a cache diagnosis.
            bool failedAudit = auditExit == 1 && !cancellationToken.IsCancellationRequested;
            if (!string.IsNullOrWhiteSpace(stagingInfo.StagingDir))
            {
                try
                {
                    using var invalidateLock = PalLockManager.AcquireCacheWriteLock("t3-staging-audit");
                    InvalidateClosureAuditStamp(stagingInfo.StagingDir);
                    if (failedAudit) InvalidateDamagedMarkers(stagingInfo.StagingDir, subdomainPlan, cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    logger.LogWarning("Could not invalidate staging stamps after audit failure (private paths omitted).");
                }
            }
            if (failedAudit && !cancellationToken.IsCancellationRequested)
                logger.LogWarning("If staging damage persists, wait for other preparation tasks to stop, set PAL_CACHE_DIR to a new empty directory and explicitly run make assets-pack.");
            throw;
        }
        finally
        {
            if (auditOutput is not null) RemoveAuditOutput(auditOutput, logger);
        }

        if (!string.IsNullOrWhiteSpace(stagingInfo.StagingDir))
        {
            using var auditLock = PalLockManager.AcquireCacheWriteLock("t3-staging-audit");
            ExternalAssetPackInspector.ValidateStagingPathsForWrite(stagingInfo.StagingDir, subdomainPlan);
            WriteClosureAuditStamp(stagingInfo, planHash);
        }

        return stagingInfo;
    }

    private static DirectoryInfo CreateAuditOutput(string repoRoot, string rawDir, string cacheRoot)
    {
        string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        if (!ExternalAssetPackInspector.IsPlainCachePath(temp, directory: true) ||
            SingleDomainPrepareExecutor.IsInside(temp, rawDir) || SingleDomainPrepareExecutor.IsInside(temp, cacheRoot) ||
            (SingleDomainPrepareExecutor.IsInside(temp, repoRoot) &&
             !SingleDomainPrepareExecutor.IsInside(temp, Path.Combine(repoRoot, ".artifacts"))))
            throw new InvalidOperationException("Unsafe temporary directory for closure audit.");

        try { return Directory.CreateTempSubdirectory("pal-staging-audit-"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Could not create temporary closure audit output.");
        }
    }

    private static void RemoveAuditOutput(DirectoryInfo output, ILogger logger)
    {
        try
        {
            if (ExternalAssetPackInspector.IsPlainCachePath(output.Parent!.FullName, directory: true))
            {
                bool link = (File.GetAttributes(output.FullName) & FileAttributes.ReparsePoint) != 0;
                output.Delete(recursive: !link);
                return;
            }
        }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        logger.LogWarning("Could not remove temporary closure audit output (private paths omitted).");
    }

    private static async Task<string> BuildStagingAuditAsync(string repoRoot, string output, CancellationToken cancellationToken)
    {
        string projectDir = Path.Combine(repoRoot, "tools", "Pal.Extract");
        if (!ExternalAssetPackInspector.IsPlainCachePath(output, directory: true))
            throw new InvalidOperationException("Unsafe temporary directory for closure audit.");
        cancellationToken.ThrowIfCancellationRequested();
        // --output sets OutputPath, but an inherited OutDir can independently redirect the final copy.
        // Build diagnostics may contain private paths and are not audit protocol output.
        int exit = await ProcessRunner.RunRedirectingOutputToStdErrAsync(
            "dotnet",
            ["build", Path.Combine(projectDir, "Pal.Extract.csproj"), "--configuration", "Debug",
                "--nologo", "--verbosity", "quiet", "--disable-build-servers",
                "--output", output, $"-p:OutDir={output}/"],
            repoRoot, CancellationToken.None, stderr: TextWriter.Null).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (exit != 0)
            throw new InvalidOperationException($"Failed to build Pal.Extract for closure audit (exit {exit}).");

        if (!HasAuditProduct(output))
            throw new InvalidOperationException("Pal.Extract closure audit assembly is missing or unsafe.");
        return Path.Combine(output, "Pal.Extract.dll");
    }

    private static bool HasAuditProduct(string output)
    {
        if (!ExternalAssetPackInspector.IsPlainCachePath(output, directory: true)) return false;
        try { SingleDomainPrepareExecutor.AssertTreeNoLink(output); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }

        string[] required = ["Pal.Extract.dll", "Pal.Extract.runtimeconfig.json", "Pal.Extract.deps.json", "Pal.Core.dll"];
        return required.All(file => File.Exists(Path.Combine(output, file)));
    }

    public static async Task RunAssetsAuditAsync(
        string repoRoot,
        string? assetsPckDir,
        string? preparedDir,
        string? artifactsDir,
        bool asJson,
        CancellationToken cancellationToken = default,
        PalCliIo? io = null)
    {
        var extractProj = Path.Combine(repoRoot, "tools", "Pal.Extract", "Pal.Extract.csproj");
        int exitCode = await RunAssetsAuditProcessAsync(repoRoot,
            ["run", "--project", extractProj, "--configuration", "Debug", "--"],
            assetsPckDir, preparedDir, artifactsDir, asJson, cancellationToken, io).ConfigureAwait(false);
        EnsureAuditSucceeded(exitCode);
    }

    private static void EnsureAuditSucceeded(int exitCode)
    {
        if (exitCode != 0) throw new InvalidOperationException($"Raw-asset closure audit failed (exit {exitCode}).");
    }

    private static async Task<int> RunAssetsAuditProcessAsync(
        string repoRoot, string[] extractCommand, string? assetsPckDir, string? preparedDir, string? artifactsDir,
        bool asJson, CancellationToken cancellationToken, PalCliIo? io)
    {
        var effectiveIo = io ?? PalCliIo.Null;
        var rawDir = ExternalAssetPackInspector.GetRawDataDirectory();

        var cleanupTemp = string.IsNullOrWhiteSpace(artifactsDir);
        var reportPath = !cleanupTemp
            ? Path.Combine(artifactsDir!, "closure-audit.json")
            : Path.Combine(Path.GetTempPath(), $"pal-closure-audit-{Guid.NewGuid():N}.json");

        var cliArgs = new List<string>(extractCommand)
        {
            "audit-campaign-closure",
            "--raw", rawDir,
        };

        if (!string.IsNullOrWhiteSpace(preparedDir))
        {
            cliArgs.Add("--prepared");
            cliArgs.Add(Path.GetFullPath(preparedDir));
        }
        else
        {
            var packConfig = ExternalAssetPackInspector.ResolveExternalAssetPackConfig(repoRoot, assetsPckDir);
            cliArgs.Add("--pck-dir");
            cliArgs.Add(packConfig.PackDir);
        }

        cliArgs.Add("--output");
        cliArgs.Add(reportPath);

        try
        {
            var result = await ProcessRunner.RunCaptureAsync("dotnet", cliArgs, repoRoot, cancellationToken).ConfigureAwait(false);
            if (asJson && File.Exists(reportPath))
            {
                effectiveIo.StdOut.WriteLine(File.ReadAllText(reportPath, Encoding.UTF8).TrimEnd());
            }
            else if (!string.IsNullOrWhiteSpace(result.StdOut))
            {
                effectiveIo.StdOut.WriteLine(result.StdOut.TrimEnd());
            }

            if (result.ExitCode != 0 && !string.IsNullOrWhiteSpace(result.StdErr))
                effectiveIo.StdErr.WriteLine(result.StdErr.TrimEnd());
            return result.ExitCode;
        }
        finally
        {
            if (cleanupTemp && File.Exists(reportPath))
            {
                try { File.Delete(reportPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public static async Task RunAssetsInspectAsync(
        string repoRoot,
        bool asJson,
        CancellationToken cancellationToken = default,
        PalCliIo? io = null)
    {
        var effectiveIo = io ?? PalCliIo.Null;
        var rawDir = ExternalAssetPackInspector.GetRawDataDirectory();
        var extractProj = Path.Combine(repoRoot, "tools", "Pal.Extract", "Pal.Extract.csproj");

        var result = await ProcessRunner.RunCaptureAsync(
            "dotnet",
            ["run", "--project", extractProj, "--configuration", "Debug", "--", "inspect", "--input", rawDir],
            repoRoot,
            cancellationToken).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Pal.Extract inspect failed (exit {result.ExitCode}): {result.StdErr.Trim()}");
        }

        using var doc = JsonDocument.Parse(result.StdOut.Trim());
        var root = doc.RootElement;
        var versionHint = root.TryGetProperty("versionHint", out var vh) && vh.ValueKind == JsonValueKind.String
            ? vh.GetString() ?? "unknown"
            : "unknown";

        var sanitizedArchives = new List<Dictionary<string, object?>>();
        if (root.TryGetProperty("archives", out var archivesProp) && archivesProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in archivesProp.EnumerateArray())
            {
                var rawName = a.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                var sizeBytes = a.TryGetProperty("byteLength", out var bl) ? bl.GetInt64() : 0L;
                var chunkCount = a.TryGetProperty("chunkCount", out var cc) ? cc.GetInt32() : 0;
                var emptyCount = a.TryGetProperty("emptyChunkCount", out var ec) ? ec.GetInt32() : 0;
                var fileName = Path.GetFileName(rawName.Replace('\\', '/'));

                sanitizedArchives.Add(new Dictionary<string, object?>
                {
                    ["fileName"] = fileName,
                    ["sizeBytes"] = sizeBytes,
                    ["chunkCount"] = chunkCount,
                    ["nonEmptyChunks"] = chunkCount - emptyCount,
                });
            }
        }

        var t3Configured = false;
        string? t3CacheKey = null;
        var t3AssetsHit = false;
        var t3GoldensHit = false;
        try
        {
            var stagingInfo = ExternalAssetPackInspector.GetStagingInfo(requireRawData: false);
            t3Configured = stagingInfo.Configured;
            t3CacheKey = stagingInfo.Configured ? stagingInfo.PrepareSignature : null;
            t3AssetsHit = stagingInfo.Configured && stagingInfo.StagingHit;
            t3GoldensHit = stagingInfo.Configured && stagingInfo.GoldensHit;
        }
        catch
        {
            t3Configured = false;
        }

        var outputObj = new Dictionary<string, object?>
        {
            ["source"] = "<redacted:PAL_RAW_DATA_DIR>",
            ["versionHint"] = versionHint,
            ["archiveCount"] = sanitizedArchives.Count,
            ["archives"] = sanitizedArchives,
            ["t3Cache"] = new Dictionary<string, object?>
            {
                ["configured"] = t3Configured,
                ["cacheKey"] = t3CacheKey,
                ["assetsHit"] = t3AssetsHit,
                ["goldensHit"] = t3GoldensHit,
            },
        };

        if (asJson)
        {
            effectiveIo.StdOut.WriteLine(JsonSerializer.Serialize(outputObj, IndentedJson));
        }
        else
        {
            effectiveIo.StdOut.WriteLine($"Assets inspect (source=<redacted:PAL_RAW_DATA_DIR>, archives={sanitizedArchives.Count}):");
            foreach (var item in sanitizedArchives)
            {
                effectiveIo.StdOut.WriteLine($"  - {item["fileName"]}: {item["sizeBytes"]} bytes, chunks={item["chunkCount"]}, nonEmpty={item["nonEmptyChunks"]}");
            }

            var assetState = t3AssetsHit ? "HIT" : "MISS";
            var goldenState = t3GoldensHit ? "HIT" : "MISS";
            effectiveIo.StdOut.WriteLine($"Local staging cache: key={t3CacheKey} assets={assetState} goldens={goldenState} (private paths omitted)");
        }
    }

    private static void RejectPreparedRemaps(string stagingDir)
    {
        if (Pal.Extract.CampaignClosureAuditor.FindPreparedRemap(stagingDir) is { } remap)
            throw new InvalidOperationException(Pal.Core.ExternalAssetPackPolicy.RemapViolation(remap));
    }

    private static bool TestSubdomainCacheHit(string stagingDir, T3SubdomainSpec subdomain) =>
        ExternalAssetPackInspector.IsSubdomainStaged(stagingDir, subdomain);

    private static string? ReadCutsceneVideoStatus(string stagingDir)
    {
        var stampPath = Path.Combine(stagingDir, ".stamps", "cutscene-videos.json");
        if (!File.Exists(stampPath))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(stampPath, Encoding.UTF8));
            if (doc.RootElement.TryGetProperty("videoStatus", out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                return prop.GetString();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Ignore corrupt stamp.
        }

        return null;
    }

    private static void WriteSubdomainStamp(
        string stagingDir,
        T3SubdomainSpec subdomain,
        Dictionary<string, object?>? extra = null)
    {
        var stampsDir = Path.Combine(stagingDir, ".stamps");
        Directory.CreateDirectory(stampsDir);

        var payload = new Dictionary<string, object?>
        {
            ["name"] = subdomain.Name,
            ["subdir"] = subdomain.Subdir,
            ["hash"] = subdomain.Hash,
            ["updatedAtUtc"] = DateTime.UtcNow.ToString("O"),
        };

        if (extra is not null)
        {
            foreach (var (k, v) in extra)
            {
                payload[k] = v;
            }
        }

        var stampPath = Path.Combine(stampsDir, $"{subdomain.Name}.json");
        var tmpPath = $"{stampPath}.tmp.{Guid.NewGuid():N}";
        File.WriteAllText(tmpPath, JsonSerializer.Serialize(payload, IndentedJson) + "\n", Utf8NoBom);
        File.Move(tmpPath, stampPath, overwrite: true);
    }

    private static void WriteClosureAuditStamp(T3StagingInfo stagingInfo, string planHash)
    {
        var stampPath = Path.Combine(stagingInfo.StagingDir!, ExternalAssetPackInspector.ClosureAuditStampRelPath);
        Directory.CreateDirectory(Path.GetDirectoryName(stampPath)!);

        var payload = new Dictionary<string, object?>
        {
            ["rawHash"] = stagingInfo.RawHash,
            ["prepareSignature"] = stagingInfo.PrepareSignature,
            ["assetRootUri"] = ExternalAssetPackInspector.CanonicalAssetRootUri,
            ["planHash"] = planHash,
            ["passed"] = true,
            ["auditedAtUtc"] = DateTime.UtcNow.ToString("O"),
        };

        var tmpPath = $"{stampPath}.tmp.{Guid.NewGuid():N}";
        File.WriteAllText(tmpPath, JsonSerializer.Serialize(payload, IndentedJson) + "\n", Utf8NoBom);
        File.Move(tmpPath, stampPath, overwrite: true);
    }

    private static void InvalidateDamagedMarkers(string stagingDir, IReadOnlyList<T3SubdomainSpec> plan, CancellationToken cancellationToken)
    {
        foreach (var sub in plan)
        {
            if (cancellationToken.IsCancellationRequested) return;
            // Recheck the plan stamp and plain marker under the writer lock. Missing or
            // unreadable markers already miss normally; only a bad frame needs eviction.
            if (!sub.MarkerRelPath.EndsWith(".res", StringComparison.Ordinal) ||
                !ExternalAssetPackInspector.IsSubdomainStaged(stagingDir, sub)) continue;
            try
            {
                using var marker = File.OpenRead(Path.Combine(stagingDir, sub.MarkerRelPath));
                Pal.Extract.GodotBinaryResourceReader.ValidateRsccBlocks(marker, (ulong)marker.Length);
            }
            catch (InvalidDataException)
            {
                if (cancellationToken.IsCancellationRequested) return;
                InvalidateStamp(Path.Combine(stagingDir, ".stamps", $"{sub.Name}.json"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A read failure is not proof of corrupt data.
            }
        }
    }

    private static void InvalidateClosureAuditStamp(string stagingDir) =>
        InvalidateStamp(Path.Combine(stagingDir, ExternalAssetPackInspector.ClosureAuditStampRelPath));

    private static void InvalidateStamp(string stampPath)
    {
        // Failure cleanup must not follow a replacement link or mask the audit error.
        if (ExternalAssetPackInspector.IsPlainCachePath(stampPath))
        {
            try { File.Delete(stampPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void PublishSubdomainDirectory(string sourceDir, string targetDir)
    {
        var parent = Path.GetDirectoryName(targetDir)!;
        Directory.CreateDirectory(parent);
        var leaf = Path.GetFileName(targetDir);
        var stage = Path.Combine(parent, $".stage-{leaf}-{Guid.NewGuid():N}");

        var movedDirectly = false;
        try
        {
            Directory.Move(sourceDir, stage);
            movedDirectly = true;
        }
        catch
        {
            CopyDirectoryRecursive(sourceDir, stage);
        }

        if (Directory.Exists(targetDir))
        {
            Directory.Delete(targetDir, recursive: true);
        }

        Directory.Move(stage, targetDir);
        if (!movedDirectly && Directory.Exists(sourceDir))
        {
            Directory.Delete(sourceDir, recursive: true);
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var dst = Path.Combine(destDir, rel);
            var dstParent = Path.GetDirectoryName(dst);
            if (!string.IsNullOrEmpty(dstParent))
            {
                Directory.CreateDirectory(dstParent);
            }

            File.Copy(file, dst, overwrite: true);
        }
    }

    private static string? ResolvePalExtractDll(string repoRoot)
    {
        var binRelease = Path.Combine(repoRoot, "tools", "Pal.Extract", "bin", "Release");
        if (!Directory.Exists(binRelease))
        {
            return null;
        }

        return Directory.EnumerateFiles(binRelease, "Pal.Extract.dll", SearchOption.AllDirectories)
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => f.FullName)
            .FirstOrDefault();
    }

    private static async Task InvokePalExtractBuiltAsync(
        string? extractDll,
        string extractProj,
        string repoRoot,
        string[] extractArgs,
        CancellationToken cancellationToken)
    {
        string[] dotnetArgs = !string.IsNullOrWhiteSpace(extractDll)
            ? [extractDll, .. extractArgs]
            : ["run", "--no-build", "--project", extractProj, "--configuration", "Release", "--", .. extractArgs];

        var exitCode = await ProcessRunner.RunStreamingAsync("dotnet", dotnetArgs, repoRoot, cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"pal-extract {extractArgs[0]} failed (exit {exitCode}).");
        }
    }
}
