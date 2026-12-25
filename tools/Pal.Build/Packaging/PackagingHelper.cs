using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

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

    internal static void RestoreWorkspace(Exception? primary, Action restore, ILogger? logger)
    {
        try
        {
            restore();
        }
        catch (Exception failure) when (primary is not null)
        {
            // Raw filesystem exceptions can contain private paths. Keep one diagnostic per failed
            // operation without copying their messages or changing the exception being unwound.
            IEnumerable<Exception> failures = failure is AggregateException aggregate
                ? aggregate.Flatten().InnerExceptions
                : [failure];
            var details = string.Join(", ", failures.Select(error =>
            {
                var cause = error.GetBaseException();
                return $"{cause.GetType().Name} (0x{cause.HResult:X8})";
            }));
            if (!primary.Data.IsReadOnly)
            {
                var key = "PackagingRestore";
                for (var i = 2; primary.Data.Contains(key); i++)
                {
                    key = $"PackagingRestore{i}";
                }

                primary.Data[key] = details;
            }

            WarnRestoreFailure(logger, $"Check src/Pal.Game/export_presets.cfg and Assets before retrying. Failures: {details}");
        }
    }

    internal static void WarnRestoreFailure(ILogger? logger, string diagnostic)
    {
        try
        {
            logger?.LogWarning("Packaging workspace restore failed: {Diagnostic}", diagnostic);
        }
        catch (Exception)
        {
            // A failing diagnostic sink must not replace the original error or skip subsequent cleanup.
        }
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
}
