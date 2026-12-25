using System.ComponentModel;
using System.Diagnostics;

namespace Pal.Build.Tests.Fixtures;

/// <summary>
/// Best-effort cleanup utilities for temporary directories, files, and child processes
/// in build/CLI test fixtures (PAL0010-clean).
/// </summary>
public static class TestCleanupHelper
{
    public static void DeleteDirectoryForce(string path, bool clearReadOnly = true)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            return;
        }

        if (clearReadOnly)
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                var attrs = File.GetAttributes(file);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                }
            }
        }

        Directory.Delete(path, recursive: true);
    }

    public static void TryDeleteDirectory(string path, bool clearReadOnly = false)
    {
        try
        {
            DeleteDirectoryForce(path, clearReadOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort temp cleanup.
        }
    }

    public static void TryDeleteFile(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort temp cleanup.
        }
    }

    public static void TryKillProcessTree(Process? process)
    {
        if (process is null)
        {
            return;
        }

        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
            // Best effort process cleanup.
        }
    }
}
