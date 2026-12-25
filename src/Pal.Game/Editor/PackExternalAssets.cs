using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using Godot;
using Microsoft.Extensions.Logging;
using Pal.Core;
using Pal.Game.Logging;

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
    int AudioFileCount);

/// <summary>Headless Godot PckPacker entry point for <c>make assets-pack</c> (ADR-0017).
/// Packs prepared staging assets into canonical domain packs (<c>pal-assets.pck</c>, <c>pal-audio.pck</c>)
/// under <c>res://Assets/...</c>, enforces the strict 12-domain whitelist with zero <c>.import</c>/<c>.ctex</c>
/// residue, embeds versionless <see cref="Pal.Game.Resources.PalAssetPackManifest"/> (<c>.tres</c>),
/// and excludes preparation-only metadata (<c>.gdignore</c>, <c>.stamps/*</c>, <c>cache-manifest.json</c>).</summary>
public partial class PackExternalAssets : Node
{
    public const string Marker = "PAL_PACK_EXTERNAL_ASSETS:";
    private const string AssetsVirtualRoot = ExternalAssetPackPolicy.CanonicalAssetRootUri;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly IReadOnlySet<string> AllowedAssetsDomains = ExternalAssetPackPolicy.AssetsDomains;
    private const string AudioDomainName = ExternalAssetPackPolicy.AudioDomainName;

    public override void _Ready()
    {
        using var loggingHost = GameLoggingHost.CreateForGodot();
        var logger = loggingHost.LoggerFactory.CreateLogger<PackExternalAssets>();
        try
        {
            PackOptions options = ParseArgs(OS.GetCmdlineUserArgs());
            PackExternalAssetsResult result = Pack(options);
            ProtocolOutput.WriteLine(
                $"{Marker}only={FormatDomainFilter(result.Only)};packs={result.PackCount};" +
                $"assetsFiles={result.AssetsFileCount};audioFiles={result.AudioFileCount}");
            loggingHost.FlushAndDispose();
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            ProtocolOutput.WriteError("External asset pack failed: " + error.Message);
            EditorToolLog.ToolFailed(logger, nameof(PackExternalAssets), error.Message);
            loggingHost.FlushAndDispose();
            GetTree().Quit(1);
        }
    }

    public sealed record PackOptions(
        string SourceDir,
        string OutDir,
        PackDomainFilter Only,
        string PrepareSignature);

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
                key is "--source-dir" or "--out-dir" or "--only" or "--prepare-signature",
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

        return new PackOptions(sourceDir!, outDir!, only, signature);
    }

    public static PackExternalAssetsResult Pack(PackOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        string sourceRoot = Normalize(options.SourceDir);
        string outRoot = Normalize(options.OutDir);

        RequirePlainSourceDirectory(sourceRoot);
        Require(!File.Exists(outRoot), $"output path is an existing file: {outRoot}");
        // --only controls output, not whether a contaminated preparation is acceptable.
        string? remap = ExternalAssetPackPolicy.FindPreparedRemap(sourceRoot, directory =>
            new DirectoryInfo(directory).EnumerateFileSystemInfos().Select(entry => (entry.FullName, entry.Name, entry.Attributes)));
        if (remap is not null)
            throw new InvalidDataException(ExternalAssetPackPolicy.RemapViolation(RelativeForward(sourceRoot, remap)));

        bool packAssets = options.Only is PackDomainFilter.Assets or PackDomainFilter.All;
        bool packAudio = options.Only is PackDomainFilter.Audio or PackDomainFilter.All;

        var assetsEntries = new List<PackFileEntry>();
        var audioEntries = new List<PackFileEntry>();
        CollectSourceEntries(sourceRoot, packAssets, packAudio, assetsEntries, audioEntries);
        Directory.CreateDirectory(outRoot);

        int packCount = 0;

        string stagingDir = Path.Combine(Path.GetTempPath(), "pal-pack-manifests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        try
        {
            if (packAssets)
            {
                PackDomain(new DomainPackRequest(
                    outRoot,
                    stagingDir,
                    ExternalAssetPackPolicy.AssetsPackFileName,
                    ExternalAssetPackPolicy.AssetsPackKind,
                    options.PrepareSignature,
                    assetsEntries));
                packCount++;
            }

            if (packAudio)
            {
                PackDomain(new DomainPackRequest(
                    outRoot,
                    stagingDir,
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
            audioEntries.Count);
    }

    private static void RequirePlainSourceDirectory(string sourceRoot)
    {
        string current = Path.GetPathRoot(sourceRoot)!;
        foreach (string segment in sourceRoot[current.Length..].Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new InvalidDataException("Source directory is missing or inaccessible.");
            }
            Require((attributes & FileAttributes.ReparsePoint) == 0, "Source directory links are not supported.");
            Require((attributes & FileAttributes.Directory) != 0, "Expected a source directory.");
        }
    }

    private sealed record PackFileEntry(string VirtualUri, string DiskPath);

    private sealed record DomainPackRequest(
        string OutRoot,
        string StagingDir,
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

    private static void PackDomain(DomainPackRequest request)
    {
        Require(request.DomainEntries.Count > 0, $"no {request.PackKind} files found to pack into {request.PackFileName}");
        WriteDomainPack(request);
    }

    private static void CollectSourceEntries(
        string sourceRoot,
        bool includeAssets,
        bool includeAudio,
        List<PackFileEntry> assetsEntries,
        List<PackFileEntry> audioEntries)
    {
        try
        {
            CollectDomainFiles(sourceRoot, includeAssets, includeAudio, assetsEntries, audioEntries);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException("Cannot collect prepared assets for packing.");
        }
    }

    private static void CollectDomainFiles(
        string sourceRoot,
        bool includeAssets,
        bool includeAudio,
        List<PackFileEntry> assetsEntries,
        List<PackFileEntry> audioEntries)
    {
        // Validate top-level files first: only staging metadata files are allowed at root.
        foreach (string rootFile in Directory.EnumerateFiles(sourceRoot).Order(StringComparer.Ordinal))
        {
            string fileName = ExternalAssetPackPolicy.RequirePreparedEntryName(Path.GetFileName(rootFile));
            if (fileName.EndsWith(".import", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Forbidden Godot .import residue found in staging source: '{fileName}'.");
            if (IsAllowedRootMetadataFile(fileName))
                continue;
            throw new InvalidDataException($"Forbidden non-domain file found at staging root: '{fileName}'.");
        }

        var pending = new Stack<string>();
        foreach (string topDir in Directory.EnumerateDirectories(sourceRoot).Order(StringComparer.Ordinal))
        {
            string dirName = ExternalAssetPackPolicy.RequirePreparedEntryName(Path.GetFileName(topDir));
            if (string.Equals(dirName, ".godot", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Forbidden '.godot' import cache directory found in staging source.");
            if (IsSkippedRootMetadataDirectory(dirName))
                continue;

            bool isAudio = string.Equals(dirName, AudioDomainName, StringComparison.OrdinalIgnoreCase);
            bool isAllowedAssets = AllowedAssetsDomains.Contains(dirName);
            if (!isAudio && !isAllowedAssets)
            {
                throw new InvalidDataException(
                    $"Forbidden non-allowlisted domain directory '{dirName}' in staging source. " +
                    $"Allowed domains: {string.Join(", ", AllowedAssetsDomains.Order(StringComparer.Ordinal).Append(AudioDomainName))}.");
            }

            if (isAudio && !includeAudio)
                continue;
            if (!isAudio && !includeAssets)
                continue;

            pending.Push(topDir);
        }

        while (pending.Count > 0)
        {
            string currentDir = pending.Pop();
            if ((File.GetAttributes(currentDir) & FileAttributes.ReparsePoint) != 0) continue;
            foreach (string subDir in Directory.EnumerateDirectories(currentDir).Order(StringComparer.Ordinal))
            {
                string dirName = ExternalAssetPackPolicy.RequirePreparedEntryName(Path.GetFileName(subDir));
                if (string.Equals(dirName, ".godot", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Forbidden '.godot' directory found in staging source: '{RelativeForward(sourceRoot, subDir)}'.");
                pending.Push(subDir);
            }

            foreach (string file in Directory.EnumerateFiles(currentDir).Order(StringComparer.Ordinal))
            {
                string fileName = ExternalAssetPackPolicy.RequirePreparedEntryName(Path.GetFileName(file));
                string relPath = RelativeForward(sourceRoot, file);
                if (ExternalAssetPackPolicy.IsResourceRemap(relPath))
                    throw new InvalidDataException(ExternalAssetPackPolicy.RemapViolation(relPath));
                if (fileName.EndsWith(".import", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Forbidden Godot .import residue found in staging source: '{ExternalAssetPackPolicy.DiagnosticResourcePath(relPath)}'.");
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                if (string.Equals(fileName, ".gdignore", StringComparison.OrdinalIgnoreCase))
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

    private static bool IsSkippedRootMetadataDirectory(string dirName) =>
        string.Equals(dirName, ".stamps", StringComparison.OrdinalIgnoreCase)
        || string.Equals(dirName, "Packs", StringComparison.OrdinalIgnoreCase);

    private static bool IsAllowedRootMetadataFile(string fileName) =>
        string.Equals(fileName, ".gdignore", StringComparison.OrdinalIgnoreCase)
        || string.Equals(fileName, "cache-manifest.json", StringComparison.OrdinalIgnoreCase);

    private static bool IsUnderAudioDomain(string relPath) =>
        string.Equals(relPath, AudioDomainName, StringComparison.OrdinalIgnoreCase)
        || relPath.StartsWith(AudioDomainName + "/", StringComparison.OrdinalIgnoreCase);

    private static void WriteDomainPack(DomainPackRequest request)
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

            foreach (PackFileEntry entry in request.DomainEntries)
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
        Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');

    private static void Require([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition)
            throw new InvalidDataException(message);
    }
}
