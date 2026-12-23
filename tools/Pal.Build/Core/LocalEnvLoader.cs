using System.Text;
using System.Text.RegularExpressions;

namespace Pal.Build.Core;

public static partial class LocalEnvLoader
{
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
    {
        "PAL_RAW_DATA_DIR",
        "PAL_REFERENCE_RUNNER_DIR",
        "PAL_CACHE_DIR",
        "PAL_ASSETS_PACK_DIR",
        "JAVA_HOME",
        "ANDROID_HOME",
        "ANDROID_SDK_ROOT",
        "GODOT_TEMPLATES_DIR",
        "PAL_ANDROID_KEYSTORE_PATH",
        "PAL_ANDROID_KEYSTORE_USER",
        "PAL_ANDROID_KEYSTORE_PASSWORD",
    };

    public static void Load(string repoRoot)
    {
        if (string.Equals(Environment.GetEnvironmentVariable("PAL_NO_ENV_LOCAL"), "1", StringComparison.Ordinal))
        {
            return;
        }

        var candidates = new List<string>
        {
            Path.Combine(repoRoot, ".env.local"),
        };

        var mainRepoRoot = TryResolveMainWorktreeRoot(repoRoot);
        if (!string.IsNullOrWhiteSpace(mainRepoRoot))
        {
            var mainEnvLocal = Path.Combine(mainRepoRoot, ".env.local");
            if (!candidates.Contains(mainEnvLocal, StringComparer.OrdinalIgnoreCase))
            {
                candidates.Add(mainEnvLocal);
            }
        }

        foreach (var file in candidates)
        {
            if (!File.Exists(file))
            {
                continue;
            }

            foreach (var rawLine in File.ReadAllLines(file, Encoding.UTF8))
            {
                var trimmed = rawLine.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                {
                    continue;
                }

                var eq = trimmed.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                var key = trimmed[..eq].Trim();
                if (!AllowedKeys.Contains(key))
                {
                    continue;
                }

                var existing = Environment.GetEnvironmentVariable(key);
                if (!string.IsNullOrWhiteSpace(existing))
                {
                    continue;
                }

                var value = trimmed[(eq + 1)..].Trim().Trim('"').Trim('\'');
                if (!string.IsNullOrWhiteSpace(value))
                {
                    Environment.SetEnvironmentVariable(key, value);
                }
            }
        }
    }

    private static string? TryResolveMainWorktreeRoot(string repoRoot)
    {
        var gitDot = Path.Combine(repoRoot, ".git");
        if (!File.Exists(gitDot))
        {
            return null;
        }

        string? firstLine;
        try
        {
            firstLine = File.ReadLines(gitDot, Encoding.UTF8).FirstOrDefault();
        }
        catch
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(firstLine))
        {
            return null;
        }

        var match = GitDirRegex().Match(firstLine);
        if (!match.Success)
        {
            return null;
        }

        var rawGitDir = match.Groups[1].Value.Trim();
        var fullGitDir = Path.IsPathRooted(rawGitDir)
            ? Path.GetFullPath(rawGitDir)
            : Path.GetFullPath(Path.Combine(repoRoot, rawGitDir));

        var worktreesDir = Path.GetDirectoryName(fullGitDir);
        var commonGitDir = string.IsNullOrEmpty(worktreesDir) ? null : Path.GetDirectoryName(worktreesDir);
        if (string.IsNullOrEmpty(commonGitDir))
        {
            return null;
        }

        // Standard git worktree layout: <main-repo>/.git/worktrees/<name>
        // Split-Path twice yields <main-repo>/.git; if directory is named .git, step one more level up to <main-repo>.
        var leaf = Path.GetFileName(commonGitDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.Equals(leaf, ".git", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetDirectoryName(commonGitDir);
        }

        return commonGitDir;
    }

    [GeneratedRegex(@"^gitdir:\s*(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex GitDirRegex();
}
