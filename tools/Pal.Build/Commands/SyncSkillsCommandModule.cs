using System.CommandLine;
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
        cancellationToken.ThrowIfCancellationRequested();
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
            var result = await WindowsJunction.RunMkLinkAsync(linkPath, target, cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(result.StdErr) ? result.StdOut : result.StdErr;
                throw new InvalidOperationException($"mklink /J failed (exit {result.ExitCode}): {detail.Trim()}");
            }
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
}
