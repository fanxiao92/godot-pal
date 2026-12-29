using Pal.Build.Core;
using Pal.Core.Logging;

namespace Pal.Build.TableData;

public static class TableDataGitDiffSetup
{
    public const string PalBuildProjectRel = "tools/Pal.Build/Pal.Build.csproj";
    public const string HostArtifactsRel = ".artifacts/pal-build-host";
    public const string HostDebugAssemblyRel = ".artifacts/pal-build-host/bin/Pal.Build/debug/Pal.Build.dll";

    public static async Task SetupAsync(
        string repoRoot,
        TextWriter? output = null,
        LogPathRedactor? pathRedactor = null,
        CancellationToken cancellationToken = default)
    {
        var writer = output ?? TextWriter.Null;
        var root = Path.GetFullPath(repoRoot);
        var redactor = pathRedactor ?? LogPathRedactor.CreateFromEnvironment(root);

        await EnsureInsideGitWorkTreeAsync(root, redactor, cancellationToken).ConfigureAwait(false);
        var hostAssemblyPath = await ResolvePrebuiltHostAssemblyAsync(root, redactor, cancellationToken).ConfigureAwait(false);
        var textConvCommand = FormatTextConvCommand(hostAssemblyPath);

        await RunRequiredGitAsync(
            root,
            ["config", "--local", "diff.xlsx.textconv", textConvCommand],
            "set diff.xlsx.textconv",
            redactor,
            cancellationToken).ConfigureAwait(false);

        await RunRequiredGitAsync(
            root,
            ["config", "--local", "diff.xlsx.cachetextconv", "true"],
            "set diff.xlsx.cachetextconv",
            redactor,
            cancellationToken).ConfigureAwait(false);

        var displayAssembly = FormatSafeAssemblyLabel(root, hostAssemblyPath);
        writer.WriteLine(
            $"PASS tabledata-setup-git-diff: configured local Git diff.xlsx.textconv ({displayAssembly}) and diff.xlsx.cachetextconv=true.");
    }

    internal static string FormatTextConvCommand(string assemblyFullPath)
    {
        var posixPath = Path.GetFullPath(assemblyFullPath).Replace('\\', '/');
        var singleQuoted = "'" + posixPath.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        return $"dotnet {singleQuoted} tabledata textconv";
    }

    private static async Task EnsureInsideGitWorkTreeAsync(
        string root,
        LogPathRedactor redactor,
        CancellationToken cancellationToken)
    {
        var gitMarker = Path.Combine(root, ".git");
        if (!Directory.Exists(gitMarker) && !File.Exists(gitMarker))
        {
            throw new InvalidOperationException("Target directory is not a Git repository (missing .git directory or worktree pointer).");
        }

        var probe = await ProcessRunner.RunCaptureAsync(
            "git",
            ["rev-parse", "--is-inside-work-tree"],
            root,
            cancellationToken).ConfigureAwait(false);

        if (probe.ExitCode != 0 || !string.Equals(probe.StdOut.Trim(), "true", StringComparison.OrdinalIgnoreCase))
        {
            var detail = string.IsNullOrWhiteSpace(probe.StdErr) ? probe.StdOut.Trim() : probe.StdErr.Trim();
            throw new InvalidOperationException($"Target directory is not a valid Git work tree: {redactor.RedactText(detail)}");
        }
    }

    private static async Task<string> ResolvePrebuiltHostAssemblyAsync(
        string root,
        LogPathRedactor redactor,
        CancellationToken cancellationToken)
    {
        var currentAssembly = typeof(TableDataGitDiffSetup).Assembly.Location;
        var artifactsRoot = Path.GetFullPath(Path.Combine(root, HostArtifactsRel.Replace('/', Path.DirectorySeparatorChar)));

        // If already executing from this repository's isolated .artifacts/pal-build-host output, reuse it directly
        // to avoid locking our own running DLL during a nested rebuild on Windows.
        if (!string.IsNullOrWhiteSpace(currentAssembly)
            && IsPathUnderDirectory(currentAssembly, artifactsRoot)
            && IsRunnablePalBuildAssembly(currentAssembly))
        {
            return Path.GetFullPath(currentAssembly);
        }

        var projectPath = Path.GetFullPath(Path.Combine(root, PalBuildProjectRel.Replace('/', Path.DirectorySeparatorChar)));
        if (File.Exists(projectPath))
        {
            var buildResult = await ProcessRunner.RunCaptureAsync(
                "dotnet",
                [
                    "build",
                    projectPath,
                    "--configuration",
                    "Debug",
                    "--artifacts-path",
                    artifactsRoot,
                    "--nologo",
                    "-v",
                    "quiet",
                ],
                root,
                cancellationToken).ConfigureAwait(false);

            if (buildResult.ExitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(buildResult.StdErr)
                    ? buildResult.StdOut.Trim()
                    : buildResult.StdErr.Trim();
                throw new InvalidOperationException(
                    $"Failed to build prebuilt Pal.Build host binary (exit {buildResult.ExitCode}): {redactor.RedactText(detail)}");
            }

            var builtAssembly = Path.GetFullPath(Path.Combine(root, HostDebugAssemblyRel.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsRunnablePalBuildAssembly(builtAssembly))
            {
                throw new InvalidOperationException(
                    $"Prebuilt Pal.Build host binary not found after build: {HostDebugAssemblyRel}");
            }

            return builtAssembly;
        }

        // Fallback for isolated repositories without tools/Pal.Build sources: use the currently running prebuilt CLI binary.
        if (!string.IsNullOrWhiteSpace(currentAssembly))
        {
            if (IsRunnablePalBuildAssembly(currentAssembly))
            {
                return Path.GetFullPath(currentAssembly);
            }

            var currentDir = Path.GetDirectoryName(currentAssembly);
            if (!string.IsNullOrWhiteSpace(currentDir))
            {
                var siblingCli = Path.Combine(currentDir, "cli", "Pal.Build.dll");
                if (IsRunnablePalBuildAssembly(siblingCli))
                {
                    return Path.GetFullPath(siblingCli);
                }
            }
        }

        throw new InvalidOperationException(
            "Unable to resolve a runnable prebuilt Pal.Build.dll host binary (missing runtimeconfig.json).");
    }

    private static bool IsRunnablePalBuildAssembly(string dllPath)
    {
        if (!File.Exists(dllPath))
        {
            return false;
        }

        var runtimeConfig = Path.ChangeExtension(dllPath, ".runtimeconfig.json");
        return File.Exists(runtimeConfig);
    }

    private static bool IsPathUnderDirectory(string filePath, string directoryPath)
    {
        var fullFile = Path.GetFullPath(filePath);
        var fullDir = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                      + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return fullFile.StartsWith(fullDir, comparison);
    }

    private static string FormatSafeAssemblyLabel(string repoRoot, string assemblyFullPath)
    {
        if (IsPathUnderDirectory(assemblyFullPath, repoRoot))
        {
            return RepoRootResolver.ConvertToRepoRelativePath(repoRoot, assemblyFullPath);
        }

        return Path.GetFileName(assemblyFullPath);
    }

    private static async Task RunRequiredGitAsync(
        string root,
        IReadOnlyList<string> args,
        string actionDescription,
        LogPathRedactor redactor,
        CancellationToken cancellationToken)
    {
        var result = await ProcessRunner.RunCaptureAsync("git", args, root, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(result.StdErr) ? result.StdOut.Trim() : result.StdErr.Trim();
            throw new InvalidOperationException(
                $"Git failed to {actionDescription} (exit {result.ExitCode}): {redactor.RedactText(detail)}");
        }
    }
}
