using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Godot;
using Pal.Game.Resources;

namespace Pal.Game.Cutscene;

/// <summary>Result of an optional offline AVI->OGV transcode attempt.</summary>
public sealed record AviTranscodeResult(
    bool Succeeded,
    int TranscodedCount,
    IReadOnlyList<string> OutputFiles,
    string Reason);

/// <summary>Optional WIN95 AVI (1..6.avi -> 1..6.ogv VideoStreamTheora) playback and offline transcode helper (M9-9 #314).
/// Gracefully returns false whenever ffmpeg is unavailable, original AVI/OGV files are missing,
/// or running under --headless, allowing seamless fallback to built-in RNG/FBP/Splash cutscenes.</summary>
public static class PalCutsceneVideoHelper
{
    public static readonly string[] KnownAviNames = ["1.avi", "2.avi", "3.avi", "4.avi", "5.avi", "6.avi"];

    /// <summary>Attempts to resolve and load a prepared .ogv VideoStreamTheora for the given AVI name (e.g. "1.avi").
    /// Always returns false in --headless mode, when videoDirectory is unset, or when the .ogv is absent.</summary>
    public static bool TryResolveVideoStream(
        string aviName,
        string? videoDirectory,
        out string? resolvedUri,
        out VideoStreamTheora? stream,
        bool? forceHeadless = null)
    {
        resolvedUri = null;
        stream = null;

        bool isHeadless = forceHeadless ?? DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase);
        if (isHeadless || string.IsNullOrWhiteSpace(aviName) || string.IsNullOrWhiteSpace(videoDirectory))
            return false;

        string? normalizedOgv = MapAviNameToOgvFileName(aviName);
        if (normalizedOgv is null)
            return false;

        string candidateUri = videoDirectory.TrimEnd('/') + "/" + normalizedOgv;
        try
        {
            NativeContentDependencies.ValidateUri(candidateUri);
        }
        catch (InvalidDataException)
        {
            return false;
        }

        if (!ResourceLoader.Exists(candidateUri))
            return false;

        if (ResourceLoader.Load(candidateUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) is not VideoStreamTheora loaded)
            return false;

        resolvedUri = candidateUri;
        stream = loaded;
        return true;
    }

    /// <summary>Maps an allowlisted WIN95 AVI filename ("1.avi".."6.avi", case-insensitive) to "1.ogv".."6.ogv".</summary>
    public static string? MapAviNameToOgvFileName(string aviName)
    {
        if (string.IsNullOrWhiteSpace(aviName))
            return null;
        string trimmed = Path.GetFileName(aviName.Trim());
        for (int i = 0; i < KnownAviNames.Length; i++)
        {
            if (string.Equals(trimmed, KnownAviNames[i], StringComparison.OrdinalIgnoreCase))
                return $"{i + 1}.ogv";
        }
        return null;
    }

    /// <summary>Optional offline helper: checks for local ffmpeg and 1..6.avi in <paramref name="aviInputDirectory"/>
    /// and transcodes available AVIs to .ogv under <paramref name="outputDirectory"/>.
    /// Returns Succeeded=false (never throws) when ffmpeg is missing, source AVIs are missing, or transcoding fails.</summary>
    public static AviTranscodeResult TryTranscodeAvailableAvis(
        string aviInputDirectory,
        string outputDirectory,
        string? ffmpegExecutable = null,
        int timeoutMsPerFile = 120000)
    {
        if (string.IsNullOrWhiteSpace(aviInputDirectory) || !Directory.Exists(aviInputDirectory))
            return new AviTranscodeResult(false, 0, Array.Empty<string>(), "avi-input-directory-missing");

        if (string.IsNullOrWhiteSpace(outputDirectory))
            return new AviTranscodeResult(false, 0, Array.Empty<string>(), "video-output-directory-missing");

        string? resolvedFfmpeg = ResolveFfmpeg(ffmpegExecutable);
        if (resolvedFfmpeg is null)
            return new AviTranscodeResult(false, 0, Array.Empty<string>(), "ffmpeg-unavailable");

        var available = new List<(string AviPath, string OgvName)>();
        foreach (string aviName in KnownAviNames)
        {
            string? match = FindCaseInsensitiveFile(aviInputDirectory, aviName);
            if (match is not null)
            {
                string ogvName = MapAviNameToOgvFileName(aviName)!;
                available.Add((match, ogvName));
            }
        }

        if (available.Count == 0)
            return new AviTranscodeResult(false, 0, Array.Empty<string>(), "no-avi-files-found");

        Directory.CreateDirectory(outputDirectory);
        var produced = new List<string>(available.Count);
        foreach (var (aviPath, ogvName) in available)
        {
            string targetPath = Path.Combine(outputDirectory, ogvName);
            if (RunFfmpegTranscode(resolvedFfmpeg, aviPath, targetPath, timeoutMsPerFile))
                produced.Add(targetPath);
        }

        return produced.Count > 0
            ? new AviTranscodeResult(true, produced.Count, produced, "ok")
            : new AviTranscodeResult(false, 0, Array.Empty<string>(), "ffmpeg-transcode-failed");
    }

    private static string? ResolveFfmpeg(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return File.Exists(explicitPath) ? explicitPath : null;

        string pathEnv = System.Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        string[] names = OperatingSystem.IsWindows() ? ["ffmpeg.exe", "ffmpeg"] : ["ffmpeg"];
        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string name in names)
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), name);
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch
                {
                    // Ignore malformed PATH segments.
                }
            }
        }
        return null;
    }

    private static string? FindCaseInsensitiveFile(string directory, string targetName)
    {
        foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            if (string.Equals(Path.GetFileName(file), targetName, StringComparison.OrdinalIgnoreCase))
                return file;
        }
        return null;
    }

    private static bool RunFfmpegTranscode(string ffmpeg, string inputAvi, string outputOgv, int timeoutMs)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = ffmpeg,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            info.ArgumentList.Add("-y");
            info.ArgumentList.Add("-loglevel");
            info.ArgumentList.Add("error");
            info.ArgumentList.Add("-i");
            info.ArgumentList.Add(inputAvi);
            info.ArgumentList.Add("-c:v");
            info.ArgumentList.Add("libtheora");
            info.ArgumentList.Add("-q:v");
            info.ArgumentList.Add("7");
            info.ArgumentList.Add("-c:a");
            info.ArgumentList.Add("libvorbis");
            info.ArgumentList.Add("-q:a");
            info.ArgumentList.Add("4");
            info.ArgumentList.Add(outputOgv);

            using var process = Process.Start(info);
            if (process is null) return false;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMs))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                return false;
            }
            _ = stdout.GetAwaiter().GetResult();
            _ = stderr.GetAwaiter().GetResult();
            return process.ExitCode == 0 && File.Exists(outputOgv) && new FileInfo(outputOgv).Length > 0;
        }
        catch
        {
            return false;
        }
    }
}
