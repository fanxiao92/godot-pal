using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Pal.Build.Core;

namespace Pal.Build.Packaging;

/// <summary>Shared packaging infrastructure used by <see cref="Win64Packager"/>,
/// <see cref="AndroidPackager"/>, and <see cref="EmbeddedAssetsGuard"/>.</summary>
public static partial class PackagingHelper
{
    public static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public const string EphemeralSlnContent = """
        Microsoft Visual Studio Solution File, Format Version 12.00
        # Visual Studio Version 17
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Pal.Game", "Pal.Game.csproj", "{A9DDA4B9-98B1-438F-A942-1779F3663AA6}"
        EndProject
        Global
        	GlobalSection(SolutionConfigurationPlatforms) = preSolution
        		Debug|Any CPU = Debug|Any CPU
        		ExportDebug|Any CPU = ExportDebug|Any CPU
        		ExportRelease|Any CPU = ExportRelease|Any CPU
        		Release|Any CPU = Release|Any CPU
        	EndGlobalSection
        	GlobalSection(ProjectConfigurationPlatforms) = postSolution
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.Debug|Any CPU.Build.0 = Debug|Any CPU
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.ExportDebug|Any CPU.ActiveCfg = ExportDebug|Any CPU
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.ExportDebug|Any CPU.Build.0 = ExportDebug|Any CPU
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.ExportRelease|Any CPU.ActiveCfg = ExportRelease|Any CPU
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.ExportRelease|Any CPU.Build.0 = ExportRelease|Any CPU
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.Release|Any CPU.ActiveCfg = Release|Any CPU
        		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.Release|Any CPU.Build.0 = Release|Any CPU
        	EndGlobalSection
        EndGlobal
        """;

    private static readonly string[] BenignHeadlessEditorSettingMarkers =
    [
        "EditorSettings not instantiated yet when getting setting \"export/android/shutdown_adb_on_exit\".",
        "EditorSettings not instantiated yet when getting setting \"export/android/android_sdk_path\".",
    ];

    private const string BenignEditorGetStackPrefix =
        "at: _EDITOR_GET (editor/settings/editor_settings.cpp:";

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.CultureInvariant)]
    private static partial Regex AnsiEscapeRegex();

    [GeneratedRegex(@"^\s*(ERROR:|Unhandled exception)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExportErrorLineRegex();

    public static string StripAnsiEscapes(string text) =>
        string.IsNullOrEmpty(text) ? text : AnsiEscapeRegex().Replace(text, string.Empty);

    /// <summary>Scans Godot headless export output for fatal <c>ERROR:</c> or <c>Unhandled exception</c>
    /// lines while ignoring ONLY the known benign Godot 4.7.2 headless Android teardown noise for
    /// <c>export/android/shutdown_adb_on_exit</c> and <c>export/android/android_sdk_path</c>
    /// (and each immediately following <c>_EDITOR_GET</c> frame).</summary>
    public static bool HasFatalExportErrors(string rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return false;
        }

        var cleaned = StripAnsiEscapes(rawOutput);
        var lines = cleaned.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase) &&
                BenignHeadlessEditorSettingMarkers.Any(marker => trimmed.Contains(marker, StringComparison.Ordinal)))
            {
                if (i + 1 < lines.Length &&
                    lines[i + 1].Trim().StartsWith(BenignEditorGetStackPrefix, StringComparison.Ordinal))
                {
                    i++;
                }

                continue;
            }

            if (ExportErrorLineRegex().IsMatch(lines[i]))
            {
                return true;
            }
        }

        return false;
    }

    public static void WriteBytesAtomically(string targetPath, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(targetPath) ?? ".";
        var tmpPath = Path.Combine(dir, $".{Path.GetFileName(targetPath)}.tmp.{Guid.NewGuid():N}");
        try
        {
            File.WriteAllBytes(tmpPath, bytes);
            File.Move(tmpPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmpPath))
            {
                try { File.Delete(tmpPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public static async Task<string> ComputeSha256LowerHexAsync(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task<CapturedProcessResult> RunCaptureWithTimeoutAsync(
        string executable,
        IEnumerable<string> arguments,
        string workingDirectory,
        int timeoutSeconds,
        IReadOnlyDictionary<string, string?>? environmentOverrides,
        CancellationToken cancellationToken,
        Func<string, string>? sanitizeDiagnostics = null,
        Action<int, TimeSpan>? onSlowProcess = null)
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
        if (OperatingSystem.IsWindows() &&
            (string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase)))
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

        if (environmentOverrides is not null)
        {
            foreach (var (key, value) in environmentOverrides)
            {
                if (value is null)
                {
                    psi.Environment.Remove(key);
                }
                else
                {
                    psi.Environment[key] = value;
                }
            }
        }

        using var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{Path.GetFileName(executable)}'.");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        var started = Stopwatch.GetTimestamp();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        void ReportSlowProcess()
        {
            try { onSlowProcess?.Invoke(process.Id, Stopwatch.GetElapsedTime(started)); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Diagnostics are best effort and must not interrupt timeout cleanup.
            }
        }

        try
        {
            var exit = process.WaitForExitAsync(timeoutCts.Token);
            if (onSlowProcess is not null)
            {
                // The original deadline keeps running during the warning and snapshot.
                using var warningCts = new CancellationTokenSource();
                var warning = Task.Delay(TimeSpan.FromSeconds(Math.Floor(timeoutSeconds * 0.9)), warningCts.Token);
                await Task.WhenAny(exit, warning).ConfigureAwait(false);
                warningCts.Cancel();
                if (!exit.IsCompleted && !timeoutCts.IsCancellationRequested)
                {
                    ReportSlowProcess();
                }
            }

            await exit.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ReportSlowProcess();
            try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            try { process.WaitForExit(5000); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            var partialOut = stdoutTask.Wait(2000) ? stdoutTask.Result : "<stdout unavailable>";
            var partialErr = stderrTask.Wait(2000) ? stderrTask.Result : "<stderr unavailable>";
            if (sanitizeDiagnostics is not null)
            {
                partialOut = sanitizeDiagnostics(partialOut);
                partialErr = sanitizeDiagnostics(partialErr);
            }

            throw new TimeoutException(
                $"Process '{Path.GetFileName(executable)}' timed out after {timeoutSeconds} seconds (process tree killed).\nPartial stdout:\n{partialOut}\nPartial stderr:\n{partialErr}");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new CapturedProcessResult(process.ExitCode, stdout, stderr);
    }
}
