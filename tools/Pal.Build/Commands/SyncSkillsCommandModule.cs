using System.CommandLine;
using System.Diagnostics;
using Pal.Build.Cli;
using Pal.Build.Core;

namespace Pal.Build.Commands;

public sealed class SyncSkillsCommandModule : IPalCommandModule
{
    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var cmd = new Command(
            "sync-skills",
            "Idempotently bridge .claude/skills -> .agents/skills (NTFS Junction on Windows, SymbolicLink on Linux/macOS).");

        cmd.SetAction((parseResult, ct) =>
            executor.ExecuteAsync(
                parseResult,
                "sync-skills",
                (ctx, token) => RunSyncSkillsAsync(ctx.RepoRoot, ctx.Io.StdOut, token),
                ct));

        rootCommand.Subcommands.Add(cmd);
    }

    private static async Task RunSyncSkillsAsync(string repoRoot, TextWriter stdout, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(repoRoot);
        var target = Path.GetFullPath(Path.Combine(root, ".agents", "skills"));
        if (!Directory.Exists(target))
        {
            throw new DirectoryNotFoundException($"Canonical skills directory not found: {target}");
        }

        var claudeDir = Path.Combine(root, ".claude");
        var linkPath = Path.Combine(claudeDir, "skills");
        Directory.CreateDirectory(claudeDir);

        var dirInfo = new DirectoryInfo(linkPath);
        var fileInfo = new FileInfo(linkPath);
        var existsAsEntry = Path.Exists(linkPath) || dirInfo.Exists || fileInfo.Exists || dirInfo.LinkTarget is not null || fileInfo.LinkTarget is not null;

        if (existsAsEntry)
        {
            var attrs = File.GetAttributes(linkPath);
            var isReparsePoint = (attrs & FileAttributes.ReparsePoint) != 0;
            var rawLinkTarget = dirInfo.LinkTarget ?? fileInfo.LinkTarget;

            if (!isReparsePoint && rawLinkTarget is null)
            {
                throw new InvalidOperationException(
                    $"Refusing to overwrite non-link directory/file at {linkPath}. Remove it manually and re-run.");
            }

            if (!string.IsNullOrWhiteSpace(rawLinkTarget))
            {
                var normalizedLinkTarget = NormalizeLinkTarget(rawLinkTarget, claudeDir);
                if (string.Equals(
                        PalLockManager.NormalizePathForComparison(normalizedLinkTarget),
                        PalLockManager.NormalizePathForComparison(target),
                        StringComparison.Ordinal))
                {
                    var existingType = OperatingSystem.IsWindows() ? "Junction" : "SymbolicLink";
                    stdout.WriteLine($"OK agent-skills link already up-to-date: .claude/skills -> .agents/skills ({existingType})");
                    return;
                }
            }

            if ((attrs & FileAttributes.Directory) != 0)
            {
                Directory.Delete(linkPath, recursive: false);
            }
            else
            {
                File.Delete(linkPath);
            }
        }

        var linkType = OperatingSystem.IsWindows() ? "Junction" : "SymbolicLink";
        if (OperatingSystem.IsWindows())
        {
            await CreateWindowsJunctionAsync(linkPath, target, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            Directory.CreateSymbolicLink(linkPath, target);
        }

        stdout.WriteLine($"CREATED agent-skills link: .claude/skills -> .agents/skills ({linkType})");
    }

    private static string NormalizeLinkTarget(string rawTarget, string linkParentDir)
    {
        var cleaned = rawTarget;
        if (cleaned.StartsWith(@"\??\", StringComparison.Ordinal) ||
            cleaned.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            cleaned = cleaned[4..];
        }

        return Path.IsPathRooted(cleaned)
            ? Path.GetFullPath(cleaned)
            : Path.GetFullPath(Path.Combine(linkParentDir, cleaned));
    }

    private static async Task CreateWindowsJunctionAsync(
        string linkPath,
        string targetPath,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("/d");
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add("mklink");
        psi.ArgumentList.Add("/J");
        psi.ArgumentList.Add(linkPath);
        psi.ArgumentList.Add(targetPath);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start cmd.exe for mklink /J.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        if (process.ExitCode != 0)
        {
            var err = (await stderrTask.ConfigureAwait(false)).Trim();
            var outText = (await stdoutTask.ConfigureAwait(false)).Trim();
            throw new InvalidOperationException(
                $"mklink /J failed (exit {process.ExitCode}): {(string.IsNullOrEmpty(err) ? outText : err)}");
        }
    }
}
