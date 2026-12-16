using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Pal.Build.Cli;
using Pal.Build.Core;

namespace Pal.Build.Assets;

public sealed record SingleDomainPrepareRequest(
    string RepoRoot,
    string Domain,
    string? InputPath,
    string? OutputPath,
    string? EventsPath = null,
    string? Mode = null,
    string? GodotPath = null,
    string? FfmpegPath = null,
    int? TimeoutSeconds = null);

public static partial class SingleDomainPrepareExecutor
{
    public static readonly string[] ValidDomains =
    [
        "dialogue",
        "world",
        "audio",
        "cutscenes",
        "cutscene-videos",
        "fire-effects",
        "item-bitmaps",
        "campaign-data",
    ];

    public static readonly string[] ValidFireModes =
    [
        "fire",
        "effect",
        "ui",
        "summon",
        "abc",
        "f",
    ];

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.Compiled)]
    private static partial Regex AnsiEscapeRegex();

    [GeneratedRegex(@"(?im)^\s*(ERROR:|SCRIPT ERROR:|Unhandled exception|.*\berror (MSB|NU|CS)\d+)", RegexOptions.Compiled)]
    private static partial Regex FatalOutputRegex();

    public static async Task ExecuteAsync(
        SingleDomainPrepareRequest request,
        CancellationToken cancellationToken = default,
        TextWriter? stdout = null)
    {
        var outWriter = stdout ?? TextWriter.Null;
        var domain = (request.Domain ?? string.Empty).Trim().ToLowerInvariant();
        if (!ValidDomains.Contains(domain, StringComparer.Ordinal))
        {
            throw new PalCliExitException(
                $"Prepare argument error: unknown domain '{request.Domain}'. Expected: {string.Join(", ", ValidDomains)}.",
                exitCode: 2);
        }

        if (string.Equals(domain, "cutscene-videos", StringComparison.Ordinal))
        {
            await ExecuteCutsceneVideosAsync(request, outWriter, cancellationToken).ConfigureAwait(false);
            return;
        }

        await ExecuteGodotDomainAsync(request, domain, outWriter, cancellationToken).ConfigureAwait(false);
    }

    private static async Task ExecuteCutsceneVideosAsync(
        SingleDomainPrepareRequest request,
        TextWriter stdout,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.InputPath) || string.IsNullOrWhiteSpace(request.OutputPath))
        {
            throw new PalCliExitException(
                "Prepare-CutsceneVideos argument error: --input and --output are required.",
                exitCode: 2);
        }

        var timeoutSeconds = request.TimeoutSeconds ?? 120;
        if (timeoutSeconds < 1 || timeoutSeconds > 600)
        {
            throw new PalCliExitException(
                "Prepare-CutsceneVideos argument error: --timeout-seconds must be 1..600.",
                exitCode: 2);
        }

        var projectDir = Path.GetFullPath(Path.Combine(request.RepoRoot, "src", "Pal.Game"));
        var assetsDir = Path.GetFullPath(Path.Combine(projectDir, "Assets"));
        var cacheRoot = ResolveCacheRoot();
        var tempRoot = Path.GetFullPath(Path.GetTempPath());

        var outputRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.OutputPath));
        if (!IsInside(outputRoot, assetsDir) && !IsInside(outputRoot, cacheRoot) && !IsInside(outputRoot, tempRoot))
        {
            throw new InvalidOperationException(
                "Prepare-CutsceneVideos failed: OutputPath must be under staging cache, temp directory, or src/Pal.Game/Assets.");
        }

        AssertNoLink(outputRoot);

        var inputDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.InputPath));
        if (!Directory.Exists(inputDir))
        {
            stdout.WriteLine("PAL_PREPARE_CUTSCENE_VIDEOS:transcoded=0;skipped=true;reason=avi-input-missing");
            return;
        }

        AssertNoLink(inputDir);

        // Scan 1..6.avi FIRST before checking ffmpeg.
        var searchDirs = new List<string> { inputDir };
        var aviSubdir = Directory.EnumerateDirectories(inputDir)
            .FirstOrDefault(d => string.Equals(Path.GetFileName(d), "avi", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(aviSubdir))
        {
            searchDirs.Add(aviSubdir);
        }

        var found = new List<(string Name, string AviPath, string OgvName)>();
        for (var i = 1; i <= 6; i++)
        {
            var aviName = $"{i}.avi";
            string? match = null;
            foreach (var dir in searchDirs)
            {
                match = Directory.EnumerateFiles(dir)
                    .FirstOrDefault(f => string.Equals(Path.GetFileName(f), aviName, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    break;
                }
            }

            if (match is not null)
            {
                found.Add((aviName, match, $"{i}.ogv"));
            }
        }

        if (found.Count == 0)
        {
            stdout.WriteLine("PAL_PREPARE_CUTSCENE_VIDEOS:transcoded=0;skipped=true;reason=no-avi-files");
            return;
        }

        // Source AVIs are present: ffmpeg is mandatory (fail-closed).
        string? ffmpeg = null;
        if (!string.IsNullOrWhiteSpace(request.FfmpegPath))
        {
            var fullFfmpeg = Path.GetFullPath(request.FfmpegPath);
            if (File.Exists(fullFfmpeg))
            {
                ffmpeg = fullFfmpeg;
            }
        }
        else
        {
            var resolved = ProcessRunner.ResolveExecutableOnPath("ffmpeg");
            if (!string.Equals(resolved, "ffmpeg", StringComparison.Ordinal) && File.Exists(resolved))
            {
                ffmpeg = resolved;
            }
        }

        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            var names = string.Join(", ", found.Select(f => f.Name));
            throw new InvalidOperationException(
                $"Prepare-CutsceneVideos failed: found {found.Count} source AVI file(s) ({names}) but ffmpeg is unavailable. Install ffmpeg on PATH or pass --ffmpeg-path.");
        }

        Directory.CreateDirectory(outputRoot);
        var transcoded = 0;
        foreach (var item in found)
        {
            var target = Path.Combine(outputRoot, item.OgvName);
            string[] ffmpegArgs =
            [
                "-y", "-loglevel", "error",
                "-i", item.AviPath,
                "-pix_fmt", "yuv420p",
                "-c:v", "libtheora", "-q:v", "7",
                "-c:a", "libvorbis", "-q:a", "4",
                target,
            ];

            var result = await RunCheckedProcessRawAsync(
                ffmpeg,
                ffmpegArgs,
                workingDirectory: outputRoot,
                timeoutSeconds: timeoutSeconds,
                envMap: null,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (result.TimedOut)
            {
                throw new InvalidOperationException(
                    $"Prepare-CutsceneVideos failed: ffmpeg timed out after {timeoutSeconds}s transcoding {item.Name} (process tree killed).");
            }

            if (result.ExitCode != 0 || !File.Exists(target) || new FileInfo(target).Length <= 0)
            {
                throw new InvalidOperationException(
                    $"Prepare-CutsceneVideos failed: ffmpeg exit={result.ExitCode} transcoding {item.Name}: {result.StdErr.Trim()}");
            }

            transcoded++;
        }

        stdout.WriteLine($"PAL_PREPARE_CUTSCENE_VIDEOS:transcoded={transcoded};skipped=false;status=transcoded");
    }

    private static async Task ExecuteGodotDomainAsync(
        SingleDomainPrepareRequest request,
        string domain,
        TextWriter stdout,
        CancellationToken cancellationToken)
    {
        var spec = GetDomainSpec(domain);

        if (string.IsNullOrWhiteSpace(request.InputPath) || string.IsNullOrWhiteSpace(request.OutputPath))
        {
            throw new PalCliExitException(
                $"{spec.DisplayPrefix} argument error: --input and --output are required.",
                exitCode: 2);
        }

        var timeoutSeconds = request.TimeoutSeconds ?? spec.DefaultTimeoutSeconds;
        if (timeoutSeconds < 1 || timeoutSeconds > spec.MaxTimeoutSeconds)
        {
            throw new PalCliExitException(
                $"{spec.DisplayPrefix} argument error: --timeout-seconds must be 1..{spec.MaxTimeoutSeconds}.",
                exitCode: 2);
        }

        string? fireMode = null;
        if (string.Equals(domain, "fire-effects", StringComparison.Ordinal))
        {
            fireMode = string.IsNullOrWhiteSpace(request.Mode) ? "fire" : request.Mode.Trim().ToLowerInvariant();
            if (!ValidFireModes.Contains(fireMode, StringComparer.Ordinal))
            {
                throw new PalCliExitException(
                    $"{spec.DisplayPrefix} argument error: --mode must be fire, effect, ui, summon, abc, or f.",
                    exitCode: 2);
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.Mode))
        {
            throw new PalCliExitException(
                $"{spec.DisplayPrefix} argument error: --mode is only valid for --domain fire-effects.",
                exitCode: 2);
        }

        if (!string.IsNullOrWhiteSpace(request.EventsPath) && !string.Equals(domain, "world", StringComparison.Ordinal))
        {
            throw new PalCliExitException(
                $"{spec.DisplayPrefix} argument error: --events is only valid for --domain world.",
                exitCode: 2);
        }

        var repoRoot = Path.GetFullPath(request.RepoRoot);
        var projectDir = Path.GetFullPath(Path.Combine(repoRoot, "src", "Pal.Game"));
        var assetsDir = Path.GetFullPath(Path.Combine(projectDir, "Assets"));

        var inputRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.InputPath));
        var outputRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.OutputPath));

        try
        {
            if (!IsInside(outputRoot, assetsDir))
            {
                throw new InvalidOperationException("OutputPath must be under src/Pal.Game/Assets.");
            }

            if (IsInside(outputRoot, inputRoot) || IsInside(inputRoot, outputRoot))
            {
                throw new InvalidOperationException("InputPath and OutputPath must not overlap in either direction.");
            }

            if (IsInside(inputRoot, projectDir))
            {
                throw new InvalidOperationException("InputPath must be outside src/Pal.Game; Godot project import must not modify the source package.");
            }

            AssertNoLink(inputRoot);
            AssertNoLink(outputRoot);

            if (!Directory.Exists(inputRoot))
            {
                throw new InvalidOperationException(spec.MissingInputMessage);
            }

            AssertTreeNoLink(inputRoot);

            if (string.Equals(domain, "campaign-data", StringComparison.Ordinal))
            {
                var entries = Directory.EnumerateFileSystemEntries(inputRoot).ToList();
                if (entries.Count != 1
                    || !string.Equals(Path.GetFileName(entries[0]), "campaign-data.json", StringComparison.Ordinal)
                    || !File.Exists(entries[0]))
                {
                    throw new InvalidOperationException("InputPath must contain exactly campaign-data.json and no other entries.");
                }
            }

            if (File.Exists(outputRoot))
            {
                throw new InvalidOperationException("OutputPath is an existing file.");
            }

            if (Directory.Exists(outputRoot) && Directory.EnumerateFileSystemEntries(outputRoot).Any())
            {
                throw new InvalidOperationException("OutputPath must be new or empty; no overwrite is supported.");
            }

            string? eventsRoot = null;
            if (!string.IsNullOrWhiteSpace(request.EventsPath))
            {
                eventsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.EventsPath));
                if (IsInside(eventsRoot, projectDir))
                {
                    throw new InvalidOperationException("EventsPath must be outside src/Pal.Game.");
                }

                if (IsInside(eventsRoot, outputRoot) || IsInside(outputRoot, eventsRoot)
                    || IsInside(eventsRoot, inputRoot) || IsInside(inputRoot, eventsRoot))
                {
                    throw new InvalidOperationException("EventsPath must not overlap InputPath or OutputPath.");
                }

                AssertNoLink(eventsRoot);
                if (!Directory.Exists(eventsRoot))
                {
                    throw new InvalidOperationException("EventsPath must be an existing modern events directory.");
                }

                AssertTreeNoLink(eventsRoot);
            }

            using var engineLock = PalLockManager.AcquireEngineLock(repoRoot, $"prepare-{domain}");
            var (godotExe, _) = await GodotToolchain.ResolveReadyGodotBinaryAsync(
                request.GodotPath,
                repoRoot,
                cancellationToken).ConfigureAwait(false);

            var isolatedEnv = PalUserIsolation.GetIsolatedUserEnv(repoRoot, godotExe: godotExe);

            var skipBuild = string.Equals(Environment.GetEnvironmentVariable("PAL_PREPARE_SKIP_BUILD"), "1", StringComparison.Ordinal);
            if (!skipBuild)
            {
                var gameProj = Path.Combine(projectDir, "Pal.Game.csproj");
                await InvokeCheckedProcessAsync(
                    "dotnet",
                    ["build", gameProj, "--disable-build-servers", "--nologo", "--verbosity", "quiet"],
                    workingDirectory: projectDir,
                    timeoutSeconds: Math.Min(timeoutSeconds, 300),
                    requiredMarker: null,
                    envMap: null,
                    echoOutputOnMarker: false,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            // Re-verify link guards immediately before invoking Godot.
            AssertNoLink(inputRoot);
            AssertNoLink(outputRoot);
            AssertTreeNoLink(inputRoot);
            if (eventsRoot is not null)
            {
                AssertNoLink(eventsRoot);
                AssertTreeNoLink(eventsRoot);
            }

            var godotArgs = BuildGodotArguments(domain, spec, projectDir, inputRoot, outputRoot, eventsRoot, fireMode);
            await InvokeCheckedProcessAsync(
                godotExe,
                godotArgs,
                workingDirectory: projectDir,
                timeoutSeconds: timeoutSeconds,
                requiredMarker: spec.RequiredMarker,
                envMap: isolatedEnv,
                echoOutputOnMarker: true,
                cancellationToken: cancellationToken,
                stdout: stdout).ConfigureAwait(false);

            // Re-verify link guards after Godot completes.
            AssertNoLink(inputRoot);
            AssertNoLink(outputRoot);
            AssertTreeNoLink(inputRoot);
            if (Directory.Exists(outputRoot))
            {
                AssertTreeNoLink(outputRoot);
            }

            if (eventsRoot is not null)
            {
                AssertNoLink(eventsRoot);
                AssertTreeNoLink(eventsRoot);
            }

            stdout.WriteLine(spec.SuccessMessage);
        }
        catch (PalCliExitException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new PalCliExitException($"{spec.DisplayPrefix} failed: {ex.Message}", exitCode: 1);
        }
    }

    private static string[] BuildGodotArguments(
        string domain,
        DomainSpec spec,
        string projectDir,
        string inputRoot,
        string outputRoot,
        string? eventsRoot,
        string? fireMode)
    {
        var args = new List<string> { "--headless" };
        if (spec.UseDummyAudioDriver)
        {
            args.Add("--audio-driver");
            args.Add("Dummy");
        }

        args.Add("--path");
        args.Add(projectDir);
        args.Add(spec.SceneUri);
        args.Add("--");

        switch (domain)
        {
            case "dialogue":
                args.AddRange(["--prepare-input", inputRoot, "--prepare-output", outputRoot]);
                break;
            case "world":
                args.AddRange(["--world-input", inputRoot, "--world-output", outputRoot]);
                if (!string.IsNullOrWhiteSpace(eventsRoot))
                {
                    args.AddRange(["--world-events", eventsRoot]);
                }

                args.AddRange(["--world-phase", "resources"]);
                break;
            case "audio":
                args.AddRange(["--audio-input", inputRoot, "--audio-output", outputRoot]);
                break;
            case "cutscenes":
                args.AddRange(["--cutscene-input", inputRoot, "--cutscene-output", outputRoot]);
                break;
            case "fire-effects":
                var mode = fireMode ?? "fire";
                args.AddRange([$"--{mode}-input", inputRoot, $"--{mode}-output", outputRoot]);
                break;
            case "item-bitmaps":
                args.AddRange(["--ball-input", inputRoot, "--ball-output", outputRoot]);
                break;
            case "campaign-data":
                args.AddRange(["--campaign-input", inputRoot, "--campaign-output", outputRoot]);
                break;
            default:
                throw new InvalidOperationException($"Unsupported Godot prepare domain '{domain}'.");
        }

        return args.ToArray();
    }

    internal static async Task<string> InvokeCheckedProcessAsync(
        string executable,
        string[] arguments,
        string workingDirectory,
        int timeoutSeconds,
        string? requiredMarker,
        IReadOnlyDictionary<string, string>? envMap,
        bool echoOutputOnMarker,
        CancellationToken cancellationToken,
        TextWriter? stdout = null)
    {
        var outWriter = stdout ?? TextWriter.Null;
        var result = await RunCheckedProcessRawAsync(
            executable,
            arguments,
            workingDirectory,
            timeoutSeconds,
            envMap,
            cancellationToken).ConfigureAwait(false);

        if (result.TimedOut)
        {
            throw new InvalidOperationException(
                $"Preparation process timed out after {timeoutSeconds} seconds (process tree killed).");
        }

        var combined = result.StdOut + "\n" + result.StdErr;
        var plain = AnsiEscapeRegex().Replace(combined, string.Empty);

        if (result.ExitCode != 0 || FatalOutputRegex().IsMatch(plain))
        {
            throw new InvalidOperationException($"Preparation process failed (exit {result.ExitCode}):\n{plain}");
        }

        if (!string.IsNullOrEmpty(requiredMarker) && !plain.Contains(requiredMarker, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Preparation process did not confirm {requiredMarker}\n{plain}");
        }

        if (echoOutputOnMarker && !string.IsNullOrWhiteSpace(requiredMarker) && requiredMarker.StartsWith("PAL_", StringComparison.Ordinal))
        {
            outWriter.WriteLine(plain.TrimEnd());
        }

        return plain;
    }

    private sealed record RawProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);

    private static async Task<RawProcessResult> RunCheckedProcessRawAsync(
        string executable,
        string[] arguments,
        string workingDirectory,
        int timeoutSeconds,
        IReadOnlyDictionary<string, string>? envMap,
        CancellationToken cancellationToken)
    {
        var resolved = ProcessRunner.ResolveExecutableOnPath(executable);
        var psi = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
        };

        var ext = Path.GetExtension(resolved);
        if (OperatingSystem.IsWindows()
            && (string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase)))
        {
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/s");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(resolved);
            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }
        }
        else
        {
            psi.FileName = resolved;
            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }
        }

        if (envMap is not null)
        {
            PalUserIsolation.ApplyTo(psi, envMap);
        }

        using var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{executable}'.");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // Best effort process tree kill.
            }

            try
            {
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // Ignore wait failure after kill.
            }

            return new RawProcessResult(-1, string.Empty, string.Empty, TimedOut: true);
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new RawProcessResult(process.ExitCode, stdout, stderr, TimedOut: false);
    }

    internal static bool IsInside(string child, string parent)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var normChild = Path.TrimEndingDirectorySeparator(Path.GetFullPath(child));
        var normParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        return string.Equals(normChild, normParent, cmp)
            || normChild.StartsWith(normParent + Path.DirectorySeparatorChar, cmp);
    }

    internal static void AssertNoLink(string path)
    {
        var cursor = path;
        while (!string.IsNullOrEmpty(cursor))
        {
            try
            {
                var attrs = File.GetAttributes(cursor);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException($"Link/reparse point is not allowed: {cursor}");
                }
            }
            catch (FileNotFoundException)
            {
                // Non-existent path segments are allowed for new output directories.
            }
            catch (DirectoryNotFoundException)
            {
                // Non-existent path segments are allowed for new output directories.
            }

            var parent = Path.GetDirectoryName(cursor);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, cursor, StringComparison.Ordinal))
            {
                break;
            }

            cursor = parent;
        }
    }

    internal static void AssertTreeNoLink(string directory)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var attrs = File.GetAttributes(entry);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException($"Package contains a link/reparse point: {entry}");
            }

            if ((attrs & FileAttributes.Directory) != 0)
            {
                AssertTreeNoLink(entry);
            }
        }
    }

    internal static string ResolveCacheRoot()
    {
        var cacheEnv = Environment.GetEnvironmentVariable("PAL_CACHE_DIR");
        if (!string.IsNullOrWhiteSpace(cacheEnv))
        {
            return Path.GetFullPath(cacheEnv);
        }

        var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(localAppData))
        {
            return Path.GetFullPath(Path.Combine(localAppData, "godot-pal-cache"));
        }

        var homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(homeDir))
        {
            homeDir = Path.GetTempPath();
        }

        return Path.GetFullPath(Path.Combine(homeDir, ".cache", "godot-pal-cache"));
    }

    private sealed record DomainSpec(
        string DisplayPrefix,
        string SceneUri,
        string RequiredMarker,
        bool UseDummyAudioDriver,
        int DefaultTimeoutSeconds,
        int MaxTimeoutSeconds,
        string MissingInputMessage,
        string SuccessMessage);

    private static DomainSpec GetDomainSpec(string domain) => domain switch
    {
        "dialogue" => new DomainSpec(
            DisplayPrefix: "Prepare-DialoguePackage",
            SceneUri: "res://Editor/PrepareDialogue.tscn",
            RequiredMarker: "PAL_PREPARE_DIALOGUE_NATIVE",
            UseDummyAudioDriver: false,
            DefaultTimeoutSeconds: 120,
            MaxTimeoutSeconds: 3600,
            MissingInputMessage: "InputPath must be an existing extracted dialogue package.",
            SuccessMessage: "Prepared native Godot dialogue resources."),
        "world" => new DomainSpec(
            DisplayPrefix: "Prepare-World",
            SceneUri: "res://Editor/PrepareWorld.tscn",
            RequiredMarker: "PAL_PREPARE_WORLD_NATIVE",
            UseDummyAudioDriver: false,
            DefaultTimeoutSeconds: 120,
            MaxTimeoutSeconds: 3600,
            MissingInputMessage: "InputPath must be an existing complete world package directory.",
            SuccessMessage: "Prepared native Godot world: WorldManifest.tres"),
        "audio" => new DomainSpec(
            DisplayPrefix: "Prepare-Audio",
            SceneUri: "res://Editor/PrepareAudio.tscn",
            RequiredMarker: "PAL_PREPARE_AUDIO:",
            UseDummyAudioDriver: true,
            DefaultTimeoutSeconds: 60,
            MaxTimeoutSeconds: 600,
            MissingInputMessage: "InputPath must be an existing audio package directory.",
            SuccessMessage: "Prepared native Godot audio resources."),
        "cutscenes" => new DomainSpec(
            DisplayPrefix: "Prepare-Cutscenes",
            SceneUri: "res://Editor/PrepareCutscenes.tscn",
            RequiredMarker: "PAL_PREPARE_CUTSCENES:",
            UseDummyAudioDriver: true,
            DefaultTimeoutSeconds: 60,
            MaxTimeoutSeconds: 600,
            MissingInputMessage: "InputPath must be an existing cutscene package directory.",
            SuccessMessage: "Prepared native Godot cutscene resources."),
        "fire-effects" => new DomainSpec(
            DisplayPrefix: "Prepare-FireEffects",
            SceneUri: "res://Editor/PrepareFireEffects.tscn",
            RequiredMarker: "PAL_PREPARE_FIRE_EFFECTS:",
            UseDummyAudioDriver: false,
            DefaultTimeoutSeconds: 60,
            MaxTimeoutSeconds: 600,
            MissingInputMessage: "InputPath must be an existing fire package directory.",
            SuccessMessage: "Prepared native Godot fire effects sprites."),
        "item-bitmaps" => new DomainSpec(
            DisplayPrefix: "Prepare-ItemBitmaps",
            SceneUri: "res://Editor/PrepareItemBitmaps.tscn",
            RequiredMarker: "PAL_PREPARE_ITEM_BITMAPS:",
            UseDummyAudioDriver: false,
            DefaultTimeoutSeconds: 60,
            MaxTimeoutSeconds: 600,
            MissingInputMessage: "InputPath must be an existing ball package directory.",
            SuccessMessage: "Prepared native Godot item bitmap sprites."),
        "campaign-data" => new DomainSpec(
            DisplayPrefix: "Prepare-CampaignData",
            SceneUri: "res://Editor/PrepareCampaignData.tscn",
            RequiredMarker: "PAL_PREPARE_CAMPAIGN_DATA:PalCampaignData.tres",
            UseDummyAudioDriver: false,
            DefaultTimeoutSeconds: 60,
            MaxTimeoutSeconds: 600,
            MissingInputMessage: "InputPath must be an existing campaign-data directory.",
            SuccessMessage: "Prepared native Godot campaign data: PalCampaignData.tres"),
        _ => throw new PalCliExitException($"Prepare argument error: unknown domain '{domain}'.", exitCode: 2),
    };
}
