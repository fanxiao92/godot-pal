using System.Diagnostics;

namespace Pal.Cli.Core;

public static class ProcessRunner
{
    public static async Task<int> RunStreamingAsync(
        string executable,
        IEnumerable<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken = default)
    {
        var resolved = ResolveExecutableOnPath(executable);
        var psi = CreateStartInfo(resolved, arguments, workingDirectory);

        using var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{executable}'.");
        }

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return process.ExitCode;
    }

    private static ProcessStartInfo CreateStartInfo(
        string resolvedExecutable,
        IEnumerable<string> arguments,
        string workingDirectory)
    {
        var psi = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
        };

        if (OperatingSystem.IsWindows() && IsWindowsBatchScript(resolvedExecutable))
        {
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/s");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(resolvedExecutable);
            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }
        }
        else
        {
            psi.FileName = resolvedExecutable;
            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }
        }

        return psi;
    }

    private static bool IsWindowsBatchScript(string path)
    {
        var ext = Path.GetExtension(path);
        return string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase);
    }

    internal static string ResolveExecutableOnPath(string executable)
    {
        if (Path.IsPathRooted(executable) || executable.Contains(Path.DirectorySeparatorChar) || executable.Contains(Path.AltDirectorySeparatorChar))
        {
            return executable;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return executable;
        }

        var extensions = OperatingSystem.IsWindows()
            ? GetWindowsPathExtensions(executable)
            : [string.Empty];

        foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = rawDir.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(dir))
            {
                continue;
            }

            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(dir, executable + ext);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return executable;
    }

    private static string[] GetWindowsPathExtensions(string executable)
    {
        if (Path.HasExtension(executable))
        {
            return [string.Empty];
        }

        var pathExt = Environment.GetEnvironmentVariable("PATHEXT");
        if (string.IsNullOrWhiteSpace(pathExt))
        {
            return [".exe", ".cmd", ".bat"];
        }

        return pathExt
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Trim())
            .Where(e => e.Length > 0)
            .ToArray();
    }
}
