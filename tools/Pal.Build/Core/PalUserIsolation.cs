using System.Diagnostics;

namespace Pal.Build.Core;

public sealed class ScopedUserIsolation : IDisposable
{
    private readonly Dictionary<string, string?> _saved;
    private int _disposed;

    internal ScopedUserIsolation(IReadOnlyDictionary<string, string> envMap)
    {
        EnvironmentMap = envMap;
        _saved = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in envMap)
        {
            _saved[key] = Environment.GetEnvironmentVariable(key);
            Environment.SetEnvironmentVariable(key, value);
        }
    }

    public IReadOnlyDictionary<string, string> EnvironmentMap { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var (key, prevValue) in _saved)
        {
            Environment.SetEnvironmentVariable(key, prevValue);
        }
    }
}

public static class PalUserIsolation
{
    public const string PinnedGodotTemplateVersionDirName = "4.7.2.stable.mono";

    public static bool TestGodotSelfContainedMode(string? godotExe)
    {
        if (string.IsNullOrWhiteSpace(godotExe))
        {
            return false;
        }

        var godotDir = Path.GetDirectoryName(godotExe);
        if (string.IsNullOrWhiteSpace(godotDir))
        {
            return false;
        }

        return File.Exists(Path.Combine(godotDir, "_sc_"))
            || File.Exists(Path.Combine(godotDir, "._sc_"));
    }

    public static void AssertNotGodotSelfContainedMode(string godotExe)
    {
        if (TestGodotSelfContainedMode(godotExe))
        {
            throw new InvalidOperationException(
                "Godot self-contained portable mode detected ('_sc_' or '._sc_' next to Godot binary). " +
                "Self-contained mode bypasses APPDATA/XDG user:// environment variable isolation and cannot be used for cross-worktree concurrency; " +
                "remove '_sc_' / '._sc_' or use a standard Godot installation.");
        }
    }

    public static string ResolveGodotExportTemplateDirectory(string? godotExe = null)
    {
        if (TestGodotSelfContainedMode(godotExe))
        {
            var godotDir = Path.GetDirectoryName(godotExe)!;
            return Path.GetFullPath(Path.Combine(godotDir, "editor_data", "export_templates", PinnedGodotTemplateVersionDirName));
        }

        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetEnvironmentVariable("APPDATA");
            if (string.IsNullOrWhiteSpace(appData))
            {
                throw new InvalidOperationException(
                    "APPDATA environment variable is not set; pass --destination explicitly or run `make godot-install-templates`.");
            }

            return Path.GetFullPath(Path.Combine(appData, "Godot", "export_templates", PinnedGodotTemplateVersionDirName));
        }

        if (OperatingSystem.IsLinux())
        {
            var xdgData = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (string.IsNullOrWhiteSpace(xdgData))
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                xdgData = Path.Combine(home, ".local", "share");
            }

            return Path.GetFullPath(Path.Combine(xdgData, "godot", "export_templates", PinnedGodotTemplateVersionDirName));
        }

        if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.GetFullPath(Path.Combine(home, "Library", "Application Support", "Godot", "export_templates", PinnedGodotTemplateVersionDirName));
        }

        throw new InvalidOperationException("Unsupported OS for default Godot export templates directory; pass --destination explicitly.");
    }

    public static IReadOnlyDictionary<string, string> GetIsolatedUserEnv(
        string repositoryRoot,
        string? godotExe = null,
        bool linkExportTemplates = false,
        string? explicitExportTemplatesDir = null)
    {
        var resolvedRoot = Path.GetFullPath(repositoryRoot);

        // 1. Materialize pinned values BEFORE redirecting APPDATA / LOCALAPPDATA / XDG_*.
        var pinnedCacheDir = ResolvePinnedCacheDir();
        var rawDataEnv = Environment.GetEnvironmentVariable("PAL_RAW_DATA_DIR");
        var pinnedRawDir = !string.IsNullOrWhiteSpace(rawDataEnv) ? Path.GetFullPath(rawDataEnv) : null;

        var pinnedGodot = ResolvePinnedGodot(godotExe);

        string? hostTemplatesDir = null;
        if (linkExportTemplates)
        {
            if (!string.IsNullOrWhiteSpace(explicitExportTemplatesDir))
            {
                hostTemplatesDir = Path.GetFullPath(explicitExportTemplatesDir);
            }
            else
            {
                try
                {
                    hostTemplatesDir = ResolveGodotExportTemplateDirectory(pinnedGodot);
                }
                catch
                {
                    hostTemplatesDir = null;
                }
            }
        }

        // 2. Build worktree-local gitignored user:// & shader cache directories.
        var isoBase = Path.GetFullPath(Path.Combine(resolvedRoot, ".artifacts", "pal", "user-home"));
        var appDataDir = Path.Combine(isoBase, "appdata");
        var localAppDataDir = Path.Combine(isoBase, "localappdata");
        var xdgDataDir = Path.Combine(isoBase, "xdg-data");
        var xdgConfigDir = Path.Combine(isoBase, "xdg-config");
        var xdgCacheDir = Path.Combine(isoBase, "xdg-cache");

        foreach (var dir in new[] { appDataDir, localAppDataDir, xdgDataDir, xdgConfigDir, xdgCacheDir })
        {
            Directory.CreateDirectory(dir);
        }

        // 3. Preserve read-only access to host-installed Godot export templates when requested.
        if (linkExportTemplates && !string.IsNullOrWhiteSpace(hostTemplatesDir) && Directory.Exists(hostTemplatesDir))
        {
            var tplLinkPath = OperatingSystem.IsWindows()
                ? Path.Combine(appDataDir, "Godot", "export_templates", PinnedGodotTemplateVersionDirName)
                : Path.Combine(xdgDataDir, "godot", "export_templates", PinnedGodotTemplateVersionDirName);
            SetDirectoryLink(tplLinkPath, hostTemplatesDir);
        }

        var envMap = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PAL_CACHE_DIR"] = pinnedCacheDir,
            ["APPDATA"] = appDataDir,
            ["LOCALAPPDATA"] = localAppDataDir,
            ["XDG_DATA_HOME"] = xdgDataDir,
            ["XDG_CONFIG_HOME"] = xdgConfigDir,
            ["XDG_CACHE_HOME"] = xdgCacheDir,
        };

        if (!string.IsNullOrWhiteSpace(pinnedRawDir))
        {
            envMap["PAL_RAW_DATA_DIR"] = pinnedRawDir;
        }

        if (!string.IsNullOrWhiteSpace(pinnedGodot))
        {
            envMap["GODOT_BIN"] = pinnedGodot;
            envMap["PAL_TEST_GODOT"] = pinnedGodot;
        }

        return envMap;
    }

    public static ScopedUserIsolation EnterScope(
        string repositoryRoot,
        string? godotExe = null,
        bool linkExportTemplates = false,
        string? explicitExportTemplatesDir = null)
    {
        var envMap = GetIsolatedUserEnv(repositoryRoot, godotExe, linkExportTemplates, explicitExportTemplatesDir);
        return new ScopedUserIsolation(envMap);
    }

    public static void ApplyTo(ProcessStartInfo startInfo, IReadOnlyDictionary<string, string> envMap)
    {
        foreach (var (key, value) in envMap)
        {
            startInfo.Environment[key] = value;
        }
    }

    public static void SetDirectoryLink(string linkPath, string targetPath)
    {
        var parentDir = Path.GetDirectoryName(linkPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        var fullTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetPath));
        var fullLink = Path.TrimEndingDirectorySeparator(Path.GetFullPath(linkPath));
        if (string.Equals(
                PalLockManager.NormalizePathForComparison(fullLink),
                PalLockManager.NormalizePathForComparison(fullTarget),
                StringComparison.Ordinal))
        {
            return;
        }

        var dirInfo = new DirectoryInfo(fullLink);
        var fileInfo = new FileInfo(fullLink);
        var isLink = dirInfo.LinkTarget is not null || fileInfo.LinkTarget is not null;
        var existsOnDisk = Directory.Exists(fullLink) || File.Exists(fullLink);
        if (!isLink && existsOnDisk)
        {
            try
            {
                var attrs = File.GetAttributes(fullLink);
                isLink = (attrs & FileAttributes.ReparsePoint) != 0;
            }
            catch
            {
                isLink = false;
            }
        }

        if (isLink)
        {
            if (OperatingSystem.IsWindows())
            {
                var isDirLink = Directory.Exists(fullLink);
                if (!isDirLink)
                {
                    try
                    {
                        isDirLink = (File.GetAttributes(fullLink) & FileAttributes.Directory) != 0;
                    }
                    catch
                    {
                        isDirLink = false;
                    }
                }

                if (isDirLink)
                {
                    Directory.Delete(fullLink, recursive: false);
                }
                else
                {
                    File.Delete(fullLink);
                }
            }
            else
            {
                File.Delete(fullLink);
            }
        }
        else if (existsOnDisk)
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            CreateWindowsJunction(fullLink, fullTarget);
        }
        else
        {
            Directory.CreateSymbolicLink(fullLink, fullTarget);
        }
    }

    private static void CreateWindowsJunction(string linkPath, string targetPath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("/d");
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add("mklink");
        psi.ArgumentList.Add("/J");
        psi.ArgumentList.Add(linkPath);
        psi.ArgumentList.Add(targetPath);

        using var proc = new Process { StartInfo = psi };
        if (!proc.Start())
        {
            throw new InvalidOperationException($"Failed to start cmd.exe to create NTFS junction '{linkPath}' -> '{targetPath}'.");
        }

        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Failed to create NTFS junction '{linkPath}' -> '{targetPath}' (exit {proc.ExitCode}): {stderr} {stdout}".Trim());
        }
    }

    private static string ResolvePinnedCacheDir()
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

    private static string? ResolvePinnedGodot(string? godotExe)
    {
        if (!string.IsNullOrWhiteSpace(godotExe))
        {
            return Path.GetFullPath(godotExe);
        }

        var godotBin = Environment.GetEnvironmentVariable("GODOT_BIN");
        if (!string.IsNullOrWhiteSpace(godotBin))
        {
            return Path.GetFullPath(godotBin);
        }

        var palTestGodot = Environment.GetEnvironmentVariable("PAL_TEST_GODOT");
        if (!string.IsNullOrWhiteSpace(palTestGodot))
        {
            return Path.GetFullPath(palTestGodot);
        }

        return null;
    }
}
