using Microsoft.Extensions.Logging;
using Pal.Build.Core;

namespace Pal.Build.Assets;

public sealed record DirectAssetPackRequest(
    string RepoRoot,
    string SourceDir,
    string OutDir,
    string Only = "all",
    string PrepareSignature = "manual",
    string? GodotPath = null,
    int TimeoutSeconds = 1800);

public static class ExternalAssetPacker
{
    public static async Task PackDirectAsync(
        DirectAssetPackRequest request,
        CancellationToken cancellationToken = default,
        PalCliIo? io = null)
    {
        var effectiveIo = io ?? PalCliIo.Null;
        var onlyNorm = string.IsNullOrWhiteSpace(request.Only) ? "all" : request.Only.Trim().ToLowerInvariant();
        if (onlyNorm is not ("assets" or "audio" or "all"))
        {
            throw new InvalidOperationException($"Invalid --only value '{request.Only}'. Allowed: assets, audio, all.");
        }

        if (request.TimeoutSeconds < 1 || request.TimeoutSeconds > 7200)
        {
            throw new InvalidOperationException($"--timeout-seconds must be between 1 and 7200 (got {request.TimeoutSeconds}).");
        }

        if (string.IsNullOrWhiteSpace(request.PrepareSignature))
        {
            throw new InvalidOperationException("--prepare-signature must be non-empty.");
        }

        var repoRoot = Path.GetFullPath(request.RepoRoot);
        var projectDir = Path.GetFullPath(Path.Combine(repoRoot, "src", "Pal.Game"));
        var sourceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.SourceDir));
        var outRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.OutDir));

        if (!Directory.Exists(sourceRoot))
        {
            throw new InvalidOperationException($"Source directory does not exist: {sourceRoot}");
        }

        if (File.Exists(outRoot))
        {
            throw new InvalidOperationException($"Output path is an existing file: {outRoot}");
        }

        Directory.CreateDirectory(outRoot);

        var isSharedOutDir = !IsRealPathInside(outRoot, repoRoot);

        using var engineLock = PalLockManager.AcquireEngineLock(repoRoot, "pack-external-assets");
        var (godotExe, _) = await GodotToolchain.ResolveReadyGodotBinaryAsync(
            request.GodotPath,
            repoRoot,
            cancellationToken).ConfigureAwait(false);
        var isolatedEnv = PalUserIsolation.GetIsolatedUserEnv(repoRoot, godotExe: godotExe);

        if (!string.Equals(Environment.GetEnvironmentVariable("PAL_PACK_SKIP_BUILD"), "1", StringComparison.Ordinal))
        {
            var gameProj = Path.Combine(projectDir, "Pal.Game.csproj");
            await SingleDomainPrepareExecutor.InvokeCheckedProcessAsync(
                "dotnet",
                ["build", gameProj, "--disable-build-servers", "--nologo", "--verbosity", "quiet"],
                workingDirectory: projectDir,
                timeoutSeconds: Math.Min(request.TimeoutSeconds, 300),
                requiredMarker: null,
                envMap: null,
                echoOutputOnMarker: false,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        string[] godotArgs =
        [
            "--headless",
            "--audio-driver", "Dummy",
            "--path", projectDir,
            "res://Editor/PackExternalAssets.tscn",
            "--",
            "--source-dir", sourceRoot,
            "--out-dir", outRoot,
            "--only", onlyNorm,
            "--prepare-signature", request.PrepareSignature,
        ];

        async Task RunPackAsync()
        {
            await SingleDomainPrepareExecutor.InvokeCheckedProcessAsync(
                godotExe,
                godotArgs,
                workingDirectory: projectDir,
                timeoutSeconds: request.TimeoutSeconds,
                requiredMarker: "PAL_PACK_EXTERNAL_ASSETS:",
                envMap: isolatedEnv,
                echoOutputOnMarker: true,
                cancellationToken: cancellationToken,
                stdout: effectiveIo.StdOut).ConfigureAwait(false);
        }

        if (isSharedOutDir)
        {
            using var cacheLock = PalLockManager.AcquireCacheWriteLock("pack-external-assets");
            await RunPackAsync().ConfigureAwait(false);
        }
        else
        {
            await RunPackAsync().ConfigureAwait(false);
        }

        effectiveIo.StdOut.WriteLine($"Packed external native asset pack(s) ({onlyNorm}) to {outRoot}.");
    }

    public static async Task PackCanonicalPipelineAsync(
        string repoRoot,
        string? outDir,
        string only,
        string? godotPath,
        string artifactsDir,
        CancellationToken cancellationToken = default,
        PalCliIo? io = null)
    {
        var effectiveIo = io ?? PalCliIo.Null;
        var logger = effectiveIo.LoggerFactory.CreateLogger(typeof(ExternalAssetPacker).FullName!);
        var onlyNorm = string.IsNullOrWhiteSpace(only) ? "all" : only.Trim().ToLowerInvariant();
        if (onlyNorm is not ("assets" or "audio" or "all"))
        {
            throw new InvalidOperationException($"assets pack --only must be one of <assets|audio|all>, got '{only}'.");
        }

        var packOutDir = !string.IsNullOrWhiteSpace(outDir)
            ? RepoRootResolver.ResolvePathUnderRoot(repoRoot, outDir)
            : Path.GetFullPath(Path.Combine(repoRoot, ExternalAssetPackInspector.ExternalWorktreeLocalPackRelDir));

        T3StagingInfo stagingInfo;
        using (PalLockManager.AcquireEngineLock(repoRoot, "assets-pack-stage"))
        {
            stagingInfo = await AssetStagingPipeline.InitializeStagingAsync(
                repoRoot,
                godotPath,
                runResourceLint: true,
                cancellationToken,
                effectiveIo).ConfigureAwait(false);
        }

        logger.LogInformation("Running mandatory raw-asset full closure audit on internal staging before writing .pck: CutsceneVideosStatus={CutsceneVideosStatus}", stagingInfo.CutsceneVideosStatus);
        await AssetStagingPipeline.RunAssetsAuditAsync(
            repoRoot,
            assetsPckDir: null,
            preparedDir: stagingInfo.StagingDir,
            artifactsDir: artifactsDir,
            asJson: false,
            cancellationToken: cancellationToken,
            io: effectiveIo).ConfigureAwait(false);

        await PackDirectAsync(
            new DirectAssetPackRequest(
                RepoRoot: repoRoot,
                SourceDir: stagingInfo.StagingDir!,
                OutDir: packOutDir,
                Only: onlyNorm,
                PrepareSignature: stagingInfo.PrepareSignature!,
                GodotPath: godotPath),
            cancellationToken,
            effectiveIo).ConfigureAwait(false);

        var stageText = stagingInfo.PreparedNow
            ? $"staged({stagingInfo.RebuiltSubdomains?.Length ?? 0} rebuilt)"
            : "staging-hit";
        effectiveIo.StdOut.WriteLine(
            $"Canonical external asset packs ready: signature={stagingInfo.PrepareSignature} only={onlyNorm} staging={stageText} cutsceneVideos={stagingInfo.CutsceneVideosStatus} (private paths omitted)");
    }

    private static bool IsRealPathInside(string child, string parent)
    {
        var c = ResolveRealPath(child);
        var p = ResolveRealPath(parent);
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(c, p, cmp) || c.StartsWith(p + Path.DirectorySeparatorChar, cmp);
    }

    private static string ResolveRealPath(string path)
    {
        var cur = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var suffix = new Stack<string>();
        var hops = 0;

        while (!string.IsNullOrWhiteSpace(cur))
        {
            var parent = Path.GetDirectoryName(cur);
            if (string.IsNullOrWhiteSpace(parent) || string.Equals(parent, cur, StringComparison.Ordinal))
            {
                break;
            }

            FileSystemInfo? resolved = null;
            if (Directory.Exists(cur))
            {
                resolved = new DirectoryInfo(cur).ResolveLinkTarget(returnFinalTarget: true);
            }
            else if (File.Exists(cur))
            {
                resolved = new FileInfo(cur).ResolveLinkTarget(returnFinalTarget: true);
            }

            if (resolved is not null && hops < 32)
            {
                var targetFull = resolved.FullName;
                if (OperatingSystem.IsWindows() && targetFull.StartsWith(@"\\?\", StringComparison.Ordinal) && targetFull.Length > 6 && targetFull[5] == ':')
                {
                    targetFull = targetFull[4..];
                }

                cur = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetFull));
                hops++;
                continue;
            }

            var leaf = Path.GetFileName(cur);
            if (!string.IsNullOrWhiteSpace(leaf))
            {
                suffix.Push(leaf);
            }

            cur = Path.TrimEndingDirectorySeparator(parent);
        }

        var result = cur;
        while (suffix.Count > 0)
        {
            result = Path.Combine(result, suffix.Pop());
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(result));
    }
}
