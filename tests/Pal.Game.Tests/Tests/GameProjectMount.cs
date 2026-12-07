using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Godot;
using Pal.Core;

namespace Pal.Game.Tests;

internal static class GameProjectMount
{
    private static readonly Regex TempFixturePattern = new(
        @"res://((?:Assets/RuntimeTests|Tests/RuntimeProfiles|Tests/RuntimeBattleProfiles|Tests/RuntimeStory)/[^/""'\s]+|Tests/Fixtures/TriggerDialogue)",
        RegexOptions.Compiled);
    private static readonly Regex ImportedAssetPattern = new(
        @"res://(\.godot/imported/[^""'\r\n]+)",
        RegexOptions.Compiled);

    private static bool mountedLooseRealAssets;
    private static string? mountedExternalPackDir;
    private static bool lastMountUsedLooseRealAssetZip;
    private static int stagedSamplesRefCount;
    private static bool stagedSamplesOwned;
    private static readonly List<Resource> pinnedSampleResources = [];
    private static bool samplesPinned;

    internal static string? MountedExternalPackDir => mountedExternalPackDir;
    internal static bool LastMountUsedLooseRealAssetZip => lastMountUsedLooseRealAssetZip;

    internal static string TestProjectRoot => ProjectSettings.GlobalizePath("res://").TrimEnd('/', '\\');

    internal static string GameProjectRoot =>
        Path.GetFullPath(Path.Combine(TestProjectRoot, "..", "..", "src", "Pal.Game"));

    internal static string RepositoryRoot =>
        Path.GetFullPath(Path.Combine(TestProjectRoot, "..", ".."));

    internal static string WorktreeLocalPackDir =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(
            RepositoryRoot,
            ExternalAssetPackPolicy.WorktreeLocalRelativeDir.Replace('/', Path.DirectorySeparatorChar))));

    internal static string GameSamplePath(string relative) =>
        Path.Combine(GameProjectRoot, relative.Replace('/', Path.DirectorySeparatorChar));

    internal static void DeleteDirectoryLink(string link)
    {
        if (OperatingSystem.IsWindows()) Directory.Delete(link);
        else File.Delete(link);
    }

    internal static void EnsureMounted(bool includeRealAssets = false, string? externalAssetsPackDir = null)
    {
        lastMountUsedLooseRealAssetZip = false;
        bool wantRealAssets = includeRealAssets || externalAssetsPackDir is not null;
        ExternalAssetPackLocation? externalLocation = wantRealAssets
            ? ResolveExternalPackLocation(externalAssetsPackDir)
            : null;

        bool baseProjectAlreadyMounted = ResourceLoader.Exists("res://Scenes/Main.tscn");
        if (externalLocation is not null)
        {
            if (!baseProjectAlreadyMounted)
                MountGameProjectZip(includeLooseRealAssets: false, baseProjectAlreadyMounted: false);

            string normalizedPackDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(externalLocation.LocationPath));
            StringComparison pathCmp = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (mountedExternalPackDir is null || !string.Equals(mountedExternalPackDir, normalizedPackDir, pathCmp))
            {
                ExternalAssetPackMounter.MountLocation(externalLocation);
                mountedExternalPackDir = normalizedPackDir;
            }
            return;
        }

        if (baseProjectAlreadyMounted && (!includeRealAssets || mountedLooseRealAssets))
        {
            return;
        }

        MountGameProjectZip(includeLooseRealAssets: includeRealAssets, baseProjectAlreadyMounted: baseProjectAlreadyMounted);
        if (includeRealAssets)
        {
            lastMountUsedLooseRealAssetZip = true;
            mountedLooseRealAssets = true;
        }
    }

    internal static ExternalAssetPackLocation? ResolveExternalPackLocation(
        string? explicitAssetsPackDir = null,
        string? envAssetsPackDir = null,
        string? worktreeLocalPackDir = null)
    {
        string? effectiveEnv = envAssetsPackDir ?? System.Environment.GetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable);
        string localDir = worktreeLocalPackDir ?? WorktreeLocalPackDir;
        bool hasCompleteLocalBasePacks = Directory.Exists(localDir)
            && File.Exists(Path.Combine(localDir, ExternalAssetPackPolicy.AssetsPackFileName))
            && File.Exists(Path.Combine(localDir, ExternalAssetPackPolicy.AudioPackFileName));

        return ExternalAssetPackPolicy.ResolveTestRunnerLocation(
            explicitAssetsPackDir,
            effectiveEnv,
            localDir,
            hasCompleteLocalBasePacks);
    }

    private static void MountGameProjectZip(bool includeLooseRealAssets, bool baseProjectAlreadyMounted)
    {
        string gameRoot = GameProjectRoot;
        if (!File.Exists(Path.Combine(gameRoot, "project.godot")))
            throw new DirectoryNotFoundException("Production Pal.Game project not found at: " + gameRoot);

        string zipPath = Path.Combine(Path.GetTempPath(), $"pal-game-mount-{OS.GetProcessId()}-{Guid.NewGuid():N}.zip");
        var referencedImports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var filesToPack = baseProjectAlreadyMounted
                    ? EnumerateRealAssetFiles(gameRoot)
                    : EnumeratePackFiles(gameRoot, includeLooseRealAssets);
                foreach ((string file, string relative) in filesToPack)
                {
                    archive.CreateEntryFromFile(file, relative, CompressionLevel.NoCompression);
                    if (relative.EndsWith(".import", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (Match match in ImportedAssetPattern.Matches(File.ReadAllText(file)))
                            referencedImports.Add(match.Groups[1].Value);
                    }
                }

                foreach (string importRel in referencedImports)
                {
                    string importFull = Path.Combine(gameRoot, importRel.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(importFull))
                        archive.CreateEntryFromFile(importFull, importRel, CompressionLevel.NoCompression);
                }
            }
        }
        catch
        {
            if (File.Exists(zipPath)) try { File.Delete(zipPath); } catch (IOException) { }
            throw;
        }

        if (!ProjectSettings.LoadResourcePack(zipPath, replaceFiles: false))
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
            throw new InvalidOperationException("ProjectSettings.LoadResourcePack failed for: " + zipPath);
        }

        if (!baseProjectAlreadyMounted)
        {
            Godot.Bridge.ScriptManagerBridge.LookupScriptsInAssembly(typeof(Main).Assembly);
        }
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (!string.IsNullOrEmpty(zipPath) && File.Exists(zipPath))
                try { File.Delete(zipPath); } catch (IOException) { }
        };
    }

    internal static IDisposable StageSamplesInTestProject()
    {
        string testRoot = TestProjectRoot;
        string srcSamples = GameSamplePath("Samples/AuthoredBattle");
        string dstSamples = Path.Combine(testRoot, "Samples", "AuthoredBattle");
        if (stagedSamplesRefCount == 0 && !Directory.Exists(dstSamples))
        {
            CopyDirectory(srcSamples, dstSamples);
            stagedSamplesOwned = true;
        }
        PinSharedSampleResources(dstSamples);
        stagedSamplesRefCount++;
        return new SamplesStageScope(testRoot, dstSamples);
    }

    // Workaround for Godot #83762 (mono_object_disposed_baseref: gchandle.is_released()):
    // hold strong C# references to shared cached res://Samples/AuthoredBattle/*.tres resources so
    // the .NET GC finalizer thread cannot race with subsequent ResourceLoader.Load calls.
    private static void PinSharedSampleResources(string dstSamples)
    {
        if (samplesPinned || !Directory.Exists(dstSamples)) return;
        samplesPinned = true;
        foreach (string file in Directory.EnumerateFiles(dstSamples, "*.tres", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(TestProjectRoot, file).Replace('\\', '/');
            var resource = ResourceLoader.Load<Resource>("res://" + relative);
            if (resource is not null) pinnedSampleResources.Add(resource);
        }
    }

    internal static IDisposable StageFixturesForGameChild(IEnumerable<string> arguments)
    {
        string testRoot = TestProjectRoot;
        string gameRoot = GameProjectRoot;
        var stagedDirs = new List<string>();
        var createdParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();

        void EnqueueMatches(string text)
        {
            foreach (Match match in TempFixturePattern.Matches(text))
            {
                string relRoot = match.Groups[1].Value;
                if (visited.Add(relRoot)) queue.Enqueue(relRoot);
            }
        }

        foreach (string arg in arguments) EnqueueMatches(arg);

        while (queue.Count > 0)
        {
            string relRoot = queue.Dequeue();
            string srcDir = Path.Combine(testRoot, relRoot.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(srcDir)) continue;

            string dstDir = Path.Combine(gameRoot, relRoot.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(dstDir)) continue;

            TrackCreatedParents(gameRoot, dstDir, createdParents);
            CopyDirectory(srcDir, dstDir);
            stagedDirs.Add(dstDir);

            foreach (string file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(file);
                if (ext.Equals(".tres", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".tscn", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
                {
                    EnqueueMatches(File.ReadAllText(file));
                }
            }
        }

        return new StagedCleanup(stagedDirs, createdParents);
    }

    private static IEnumerable<(string FullPath, string RelativePath)> EnumerateRealAssetFiles(string gameRoot)
    {
        string t3RealRoot = Path.Combine(gameRoot, "Assets", "T3Real");
        if (!Directory.Exists(t3RealRoot))
            yield break;
        foreach (string file in Directory.EnumerateFiles(t3RealRoot, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(gameRoot, file).Replace('\\', '/');
            yield return (file, relative);
        }
    }

    private static IEnumerable<(string FullPath, string RelativePath)> EnumeratePackFiles(
        string gameRoot,
        bool includeRealAssets)
    {
        var pending = new Stack<string>();
        pending.Push(gameRoot);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            foreach (string dir in Directory.EnumerateDirectories(current))
            {
                string relDir = Path.GetRelativePath(gameRoot, dir).Replace('\\', '/');
                if (ShouldSkipPackDirectory(relDir, includeRealAssets)) continue;
                pending.Push(dir);
            }
            foreach (string file in Directory.EnumerateFiles(current))
            {
                string relative = Path.GetRelativePath(gameRoot, file).Replace('\\', '/');
                if (relative.Equals("project.godot", StringComparison.OrdinalIgnoreCase)
                    || relative.Equals("Pal.Game.csproj", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                yield return (file, relative);
            }
        }
    }

    private static bool ShouldSkipPackDirectory(string relativeDir, bool includeRealAssets)
    {
        if (relativeDir.Equals("bin", StringComparison.OrdinalIgnoreCase)
            || relativeDir.Equals("obj", StringComparison.OrdinalIgnoreCase)
            || relativeDir.Equals(".godot", StringComparison.OrdinalIgnoreCase)
            || relativeDir.Equals("gdunit4_testadapter_v5", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!includeRealAssets && relativeDir.Equals("Assets/T3Real", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static void TrackCreatedParents(string stopRoot, string targetDir, HashSet<string> createdParents)
    {
        string? current = Path.GetDirectoryName(targetDir);
        var missing = new List<string>();
        while (!string.IsNullOrEmpty(current) && !current.Equals(stopRoot, StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(current)) break;
            missing.Add(current);
            current = Path.GetDirectoryName(current);
        }
        foreach (string dir in missing) createdParents.Add(dir);
    }

    private static void CopyDirectory(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(sourceDir, file);
            string target = Path.Combine(destinationDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static void DeleteEmptyDirectory(string path, List<Exception> errors)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).GetEnumerator().MoveNext())
                Directory.Delete(path, false);
        }
        catch (Exception error) { errors.Add(error); }
    }

    private sealed class SamplesStageScope(string testRoot, string dstSamples) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            stagedSamplesRefCount = Math.Max(0, stagedSamplesRefCount - 1);
            if (!stagedSamplesOwned || stagedSamplesRefCount > 0) return;
            stagedSamplesOwned = false;

            var errors = new List<Exception>();
            try { if (Directory.Exists(dstSamples)) Directory.Delete(dstSamples, true); }
            catch (Exception error) { errors.Add(error); }
            DeleteEmptyDirectory(Path.Combine(testRoot, "Samples"), errors);

            if (errors.Count > 0)
                throw new AggregateException("Failed to clean staged test Samples directory.", errors);
        }
    }

    private sealed class StagedCleanup(List<string> stagedDirs, HashSet<string> createdParents) : IDisposable
    {
        public void Dispose()
        {
            var errors = new List<Exception>();
            foreach (string dir in stagedDirs)
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
                catch (Exception error) { errors.Add(error); }
            }
            var parents = new List<string>(createdParents);
            parents.Sort((a, b) => b.Length.CompareTo(a.Length));
            foreach (string parent in parents) DeleteEmptyDirectory(parent, errors);
            if (errors.Count > 0)
                throw new AggregateException("Failed to clean staged child fixture directories.", errors);
        }
    }
}
