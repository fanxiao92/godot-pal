namespace Pal.Build.Core;

public static class RepoRootResolver
{
    public const string SentinelFileName = "GodotPal.sln";

    public static string Resolve(string? explicitRepoRoot, string? startDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitRepoRoot))
        {
            return Path.GetFullPath(explicitRepoRoot);
        }

        if (TrySearchUpward(startDirectory ?? Environment.CurrentDirectory, out var found))
        {
            return found;
        }

        if (TrySearchUpward(AppContext.BaseDirectory, out found))
        {
            return found;
        }

        return Path.GetFullPath(startDirectory ?? Environment.CurrentDirectory);
    }

    public static string ConvertToRepoRelativePath(string repoRoot, string targetPath)
    {
        var fullRoot = Path.GetFullPath(repoRoot);
        var fullTarget = Path.GetFullPath(targetPath);
        return Path.GetRelativePath(fullRoot, fullTarget).Replace('\\', '/');
    }

    public static string ResolvePathUnderRoot(string root, string path)
    {
        return Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(root, path));
    }

    private static bool TrySearchUpward(string startDirectory, out string repoRoot)
    {
        var current = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, SentinelFileName)))
            {
                repoRoot = current.FullName;
                return true;
            }

            current = current.Parent;
        }

        repoRoot = string.Empty;
        return false;
    }
}
