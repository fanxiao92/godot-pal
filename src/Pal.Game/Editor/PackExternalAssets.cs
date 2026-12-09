using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Godot;
using Pal.Core;

namespace Pal.Game.Editor;

/// <summary>Domain selection for external native <c>.pck</c> asset packing.</summary>
public enum PackDomainFilter
{
    Assets,
    Audio,
    All,
}

/// <summary>Result summary returned by offline <see cref="PackExternalAssets.Pack"/>.</summary>
public sealed record PackExternalAssetsResult(
    PackDomainFilter Only,
    int PackCount,
    int AssetsFileCount,
    int AssetsImportedCount,
    int AudioFileCount,
    int AudioImportedCount);

/// <summary>Headless Godot PckPacker entry point for <c>./pal.ps1 assets pack</c> (M11-3 #359, ADR-0010).
/// Packs prepared <c>T3Real</c> assets into domain packs (<c>pal-assets.pck</c>, <c>pal-audio.pck</c>),
/// resolves all <c>*.import</c> <c>dest_files</c> under <c>res://.godot/imported/</c>, embeds native
/// <see cref="Pal.Game.Resources.PalAssetPackManifest"/> (<c>.tres</c>, <c>FormatVersion = 1</c>),
/// and excludes preparation-only metadata (<c>.gdignore</c>, <c>.stamps/*</c>, <c>cache-manifest.json</c>).</summary>
public partial class PackExternalAssets : Node
{
    public const string Marker = "PAL_PACK_EXTERNAL_ASSETS:";
    private const string AssetsVirtualRoot = "res://Assets/T3Real";
    private const string ImportedVirtualPrefix = "res://.godot/imported/";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly Regex DestFilesBlockPattern = new(
        @"(?m)^dest_files\s*=\s*\[(?<items>[^\]]*)\]",
        RegexOptions.Compiled);
    private static readonly Regex QuotedImportedUriPattern = new(
        @"""res://\.godot/imported/(?<rel>[^""\r\n]+)""",
        RegexOptions.Compiled);

    public override void _Ready()
    {
        try
        {
            PackOptions options = ParseArgs(OS.GetCmdlineUserArgs());
            PackExternalAssetsResult result = Pack(options);
            GD.Print(
                $"{Marker}only={FormatDomainFilter(result.Only)};packs={result.PackCount};" +
                $"assetsFiles={result.AssetsFileCount};assetsImported={result.AssetsImportedCount};" +
                $"audioFiles={result.AudioFileCount};audioImported={result.AudioImportedCount}");
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PrintErr("External asset pack failed: " + error.Message);
            GetTree().Quit(1);
        }
    }

    public sealed record PackOptions(
        string SourceDir,
        string OutDir,
        PackDomainFilter Only,
        string PrepareSignature,
        string? ImportedDir);

    public static PackOptions ParseArgs(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        Require(args.Length > 0 && args.Length % 2 == 0, "invalid pack arguments: expected --flag <value> pairs");

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i += 2)
        {
            string key = args[i];
            string value = args[i + 1];
            Require(
                key is "--source-dir" or "--out-dir" or "--only" or "--prepare-signature" or "--imported-dir",
                $"invalid pack argument: unknown option '{key}'");
            Require(!map.ContainsKey(key), $"invalid pack argument: duplicate option '{key}'");
            Require(!string.IsNullOrWhiteSpace(value), $"invalid pack argument: option '{key}' requires a non-empty value");
            map[key] = value;
        }

        Require(map.TryGetValue("--source-dir", out string? sourceDir), "missing required --source-dir");
        Require(map.TryGetValue("--out-dir", out string? outDir), "missing required --out-dir");

        PackDomainFilter only = map.TryGetValue("--only", out string? onlyRaw)
            ? ParseDomainFilter(onlyRaw)
            : PackDomainFilter.All;

        string signature = map.TryGetValue("--prepare-signature", out string? sigRaw)
            ? sigRaw.Trim()
            : string.Empty;
        Require(!string.IsNullOrWhiteSpace(signature), "missing required --prepare-signature");

        map.TryGetValue("--imported-dir", out string? importedDir);
        return new PackOptions(sourceDir!, outDir!, only, signature, importedDir);
    }

    public static PackExternalAssetsResult Pack(PackOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        string sourceRoot = Normalize(options.SourceDir);
        string outRoot = Normalize(options.OutDir);
        string projectRoot = Normalize(ProjectSettings.GlobalizePath("res://"));
        string importedRoot = string.IsNullOrWhiteSpace(options.ImportedDir)
            ? Normalize(Path.Combine(projectRoot, ".godot", "imported"))
            : Normalize(options.ImportedDir);

        Require(Directory.Exists(sourceRoot), $"source directory does not exist: {sourceRoot}");
        Require(!File.Exists(outRoot), $"output path is an existing file: {outRoot}");
        Directory.CreateDirectory(outRoot);

        bool packAssets = options.Only is PackDomainFilter.Assets or PackDomainFilter.All;
        bool packAudio = options.Only is PackDomainFilter.Audio or PackDomainFilter.All;

        var assetsEntries = new List<PackFileEntry>();
        var audioEntries = new List<PackFileEntry>();
        CollectSourceEntries(sourceRoot, packAssets, packAudio, assetsEntries, audioEntries);

        int packCount = 0;
        int assetsImportedCount = 0;
        int audioImportedCount = 0;

        string stagingDir = Path.Combine(Path.GetTempPath(), "pal-pack-manifests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        try
        {
            if (packAssets)
            {
                assetsImportedCount = PackDomain(new DomainPackRequest(
                    sourceRoot,
                    outRoot,
                    stagingDir,
                    importedRoot,
                    ExternalAssetPackPolicy.AssetsPackFileName,
                    ExternalAssetPackPolicy.AssetsPackKind,
                    options.PrepareSignature,
                    assetsEntries));
                packCount++;
            }

            if (packAudio)
            {
                audioImportedCount = PackDomain(new DomainPackRequest(
                    sourceRoot,
                    outRoot,
                    stagingDir,
                    importedRoot,
                    ExternalAssetPackPolicy.AudioPackFileName,
                    ExternalAssetPackPolicy.AudioPackKind,
                    options.PrepareSignature,
                    audioEntries));
                packCount++;
            }
        }
        finally
        {
            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, recursive: true);
        }

        return new PackExternalAssetsResult(
            options.Only,
            packCount,
            assetsEntries.Count,
            assetsImportedCount,
            audioEntries.Count,
            audioImportedCount);
    }

    private sealed record PackFileEntry(string VirtualUri, string DiskPath);

    private sealed record DomainPackRequest(
        string SourceRoot,
        string OutRoot,
        string StagingDir,
        string ImportedRoot,
        string PackFileName,
        string PackKind,
        string PrepareSignature,
        List<PackFileEntry> DomainEntries);

    private static PackDomainFilter ParseDomainFilter(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "assets" => PackDomainFilter.Assets,
        "audio" => PackDomainFilter.Audio,
        "all" => PackDomainFilter.All,
        string other => throw new InvalidDataException($"invalid --only value '{other}'; allowed: assets, audio, all"),
    };

    private static string FormatDomainFilter(PackDomainFilter filter) => filter switch
    {
        PackDomainFilter.Assets => "assets",
        PackDomainFilter.Audio => "audio",
        PackDomainFilter.All => "all",
        _ => filter.ToString().ToLowerInvariant(),
    };

    private static int PackDomain(DomainPackRequest request)
    {
        Require(request.DomainEntries.Count > 0, $"no {request.PackKind} files found to pack into {request.PackFileName}");
        List<PackFileEntry> importedEntries = ResolveImportedDependencies(request.SourceRoot, request.DomainEntries, request.ImportedRoot);
        WriteDomainPack(request, importedEntries);
        return importedEntries.Count;
    }

    private static void CollectSourceEntries(
        string sourceRoot,
        bool includeAssets,
        bool includeAudio,
        List<PackFileEntry> assetsEntries,
        List<PackFileEntry> audioEntries)
    {
        var pending = new Stack<string>();
        pending.Push(sourceRoot);

        while (pending.Count > 0)
        {
            string currentDir = pending.Pop();
            foreach (string subDir in Directory.EnumerateDirectories(currentDir).Order(StringComparer.Ordinal))
            {
                string dirName = Path.GetFileName(subDir);
                string relDir = RelativeForward(sourceRoot, subDir);
                if (ShouldSkipDirectory(dirName, relDir))
                    continue;

                bool isAudioBranch = IsUnderAudioDomain(relDir);
                if (isAudioBranch && !includeAudio)
                    continue;
                if (!isAudioBranch && !includeAssets)
                    continue;

                pending.Push(subDir);
            }

            foreach (string file in Directory.EnumerateFiles(currentDir).Order(StringComparer.Ordinal))
            {
                string fileName = Path.GetFileName(file);
                string relPath = RelativeForward(sourceRoot, file);
                if (ShouldSkipFile(fileName, relPath))
                    continue;

                bool isAudio = IsUnderAudioDomain(relPath);
                if (isAudio)
                {
                    if (includeAudio)
                        audioEntries.Add(new PackFileEntry($"{AssetsVirtualRoot}/{relPath}", file));
                }
                else
                {
                    if (includeAssets)
                        assetsEntries.Add(new PackFileEntry($"{AssetsVirtualRoot}/{relPath}", file));
                }
            }
        }

        assetsEntries.Sort((a, b) => string.CompareOrdinal(a.VirtualUri, b.VirtualUri));
        audioEntries.Sort((a, b) => string.CompareOrdinal(a.VirtualUri, b.VirtualUri));
    }

    private static bool ShouldSkipDirectory(string dirName, string relDir)
    {
        if (string.Equals(dirName, ".stamps", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(dirName, ".godot", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(relDir, "Packs", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static bool ShouldSkipFile(string fileName, string relPath)
    {
        if (string.Equals(fileName, ".gdignore", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(relPath, "cache-manifest.json", StringComparison.OrdinalIgnoreCase))
            return true;
        if (relPath.StartsWith(".stamps/", StringComparison.OrdinalIgnoreCase))
            return true;
        if (relPath.StartsWith("Packs/", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static bool IsUnderAudioDomain(string relPath) =>
        string.Equals(relPath, "Audio", StringComparison.OrdinalIgnoreCase)
        || relPath.StartsWith("Audio/", StringComparison.OrdinalIgnoreCase);

    private static List<PackFileEntry> ResolveImportedDependencies(
        string sourceRoot,
        List<PackFileEntry> domainEntries,
        string importedRoot)
    {
        var referencedRelPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (PackFileEntry entry in domainEntries)
        {
            if (!entry.DiskPath.EndsWith(".import", StringComparison.OrdinalIgnoreCase))
                continue;

            string text = File.ReadAllText(entry.DiskPath, Encoding.UTF8);
            foreach (Match block in DestFilesBlockPattern.Matches(text))
            {
                string items = block.Groups["items"].Value;
                foreach (Match uriMatch in QuotedImportedUriPattern.Matches(items))
                {
                    string relImported = uriMatch.Groups["rel"].Value.Replace('\\', '/');
                    Require(
                        !string.IsNullOrWhiteSpace(relImported)
                        && !relImported.StartsWith('/')
                        && !relImported.Contains("..", StringComparison.Ordinal),
                        $"unsafe imported dependency path in '{entry.VirtualUri}': {relImported}");
                    referencedRelPaths.TryAdd(relImported, entry.DiskPath);
                }
            }
        }

        if (referencedRelPaths.Count == 0)
            return [];

        var resolved = new List<PackFileEntry>(referencedRelPaths.Count);
        var missing = new List<string>();
        foreach (KeyValuePair<string, string> pair in referencedRelPaths.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            string relImported = pair.Key;
            string importDiskPath = pair.Value;
            string? diskPath = TryResolveImportedDiskPath(sourceRoot, importDiskPath, importedRoot, relImported);
            if (diskPath is null)
            {
                missing.Add(ImportedVirtualPrefix + relImported);
                continue;
            }
            resolved.Add(new PackFileEntry(ImportedVirtualPrefix + relImported, diskPath));
        }

        if (missing.Count > 0)
        {
            string sample = string.Join(", ", missing.Take(5));
            string more = missing.Count > 5 ? $" (+{missing.Count - 5} more)" : string.Empty;
            throw new InvalidDataException(
                $"Missing {missing.Count} Godot imported artifact(s) referenced by *.import dest_files: {sample}{more}. " +
                "Run `./pal.ps1 assets prepare --scope full` and ensure Godot import cache is up to date.");
        }

        return resolved;
    }

    private static string? TryResolveImportedDiskPath(
        string sourceRoot,
        string importDiskPath,
        string importedRoot,
        string relImported)
    {
        string relPlatform = relImported.Replace('/', Path.DirectorySeparatorChar);
        string? cursor = Path.GetDirectoryName(importDiskPath);
        while (!string.IsNullOrEmpty(cursor) && IsInside(cursor, sourceRoot))
        {
            string localImportedRoot = Path.Combine(cursor, ".godot", "imported");
            string localCandidate = Path.GetFullPath(Path.Combine(localImportedRoot, relPlatform));
            Require(IsInside(localCandidate, localImportedRoot), $"imported dependency escapes imported root: {relImported}");
            if (File.Exists(localCandidate))
                return localCandidate;

            if (string.Equals(cursor, sourceRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                break;
            cursor = Path.GetDirectoryName(cursor);
        }

        if (Directory.Exists(importedRoot))
        {
            string globalCandidate = Path.GetFullPath(Path.Combine(importedRoot, relPlatform));
            Require(IsInside(globalCandidate, importedRoot), $"imported dependency escapes imported root: {relImported}");
            if (File.Exists(globalCandidate))
                return globalCandidate;
        }

        return null;
    }

    private static void WriteDomainPack(DomainPackRequest request, List<PackFileEntry> importedEntries)
    {
        string manifestUri = ExternalAssetPackPolicy.GetManifestUri(request.PackFileName);
        string manifestFile = Path.Combine(request.StagingDir, request.PackFileName + ".manifest.tres");
        string escapedSig = EscapeGodotString(request.PrepareSignature);
        string escapedKind = EscapeGodotString(request.PackKind);
        string manifestText =
            "[gd_resource type=\"Resource\" script_class=\"PalAssetPackManifest\" load_steps=2 format=3]\n\n" +
            "[ext_resource type=\"Script\" path=\"res://Scripts/Resources/PalAssetPackManifest.cs\" id=\"1_script\"]\n\n" +
            "[resource]\n" +
            "script = ExtResource(\"1_script\")\n" +
            $"FormatVersion = {ExternalAssetPackPolicy.SupportedFormatVersion}\n" +
            $"PackKind = \"{escapedKind}\"\n" +
            $"PrepareSignature = \"{escapedSig}\"\n";
        File.WriteAllText(manifestFile, manifestText, Utf8NoBom);

        string finalPath = Path.Combine(request.OutRoot, request.PackFileName);
        string tmpPath = Path.Combine(request.OutRoot, $"{request.PackFileName}.tmp.{Guid.NewGuid():N}.pck");
        try
        {
            var packer = new PckPacker();
            Error startErr = packer.PckStart(tmpPath);
            Require(startErr == Error.Ok, $"PckStart failed for '{request.PackFileName}': {startErr}");

            Error manifestErr = packer.AddFile(manifestUri, manifestFile);
            Require(manifestErr == Error.Ok, $"AddFile failed for manifest '{manifestUri}': {manifestErr}");

            foreach (PackFileEntry entry in request.DomainEntries.Concat(importedEntries))
            {
                Error addErr = packer.AddFile(entry.VirtualUri, entry.DiskPath);
                Require(addErr == Error.Ok, $"AddFile failed for '{entry.VirtualUri}': {addErr}");
            }

            Error flushErr = packer.Flush();
            Require(flushErr == Error.Ok, $"Flush failed for '{request.PackFileName}': {flushErr}");

            File.Move(tmpPath, finalPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tmpPath))
            {
                try { File.Delete(tmpPath); }
                catch (IOException) { }
            }
            throw;
        }
    }

    private static string EscapeGodotString(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static string RelativeForward(string root, string path) =>
        Path.GetRelativePath(root, path).Replace('\\', '/');

    private static bool IsInside(string child, string parent)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return child.Equals(parent, cmp) || child.StartsWith(parent + Path.DirectorySeparatorChar, cmp);
    }

    private static void Require([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition)
            throw new InvalidDataException(message);
    }
}
