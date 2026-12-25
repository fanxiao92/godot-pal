using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core;

namespace Pal.Game.Resources;

public static class NativeContentDependencies
{
    public const string DefaultExplorationProfileUri = "res://Assets/Profiles/Exploration.tres";
    private const uint MaxResourceBytes = 128 * 1024 * 1024;

    public static void ValidateUri(string profileUri)
    {
        Require(profileUri != null && profileUri.StartsWith("res://", StringComparison.Ordinal), "profile requires a normalized res:// resource URI");
        foreach (string segment in profileUri[6..].Split('/'))
            Require(segment.Length > 0 && segment is not ("." or "..") && !segment.EndsWith('.') && segment == segment.Trim()
                && !segment.Any(c => char.IsControl(c) || "\\:%?#*\"<>|".Contains(c)), "profile requires a normalized res:// resource URI");
    }

    public static void ValidateDomainUri(string uri)
    {
        ValidateUri(uri);
        Require(uri.EndsWith(".res", StringComparison.Ordinal),
            $"{uri}: expected a binary .res asset. Rebuild with `{ExternalAssetPackPolicy.PrepareCommandHint}`.");
    }

    internal static string WithRebuildHint(string detail) =>
        detail.Contains(ExternalAssetPackPolicy.PrepareCommandHint, StringComparison.Ordinal)
            ? detail : $"{detail} Re-run `{ExternalAssetPackPolicy.PrepareCommandHint}` to regenerate the packs.";

    // Check the mounted bytes only at a load boundary. An export remap wins even when
    // a lower-priority pack still contains the original file at the logical URI.
    internal static bool HasDomainResource(string uri)
    {
        // ResourceLoader.Exists follows remaps and cannot distinguish a broken target from an empty MKF chunk.
        string target = uri;
        string remapUri = uri + ".remap";
        if (Godot.FileAccess.FileExists(remapUri))
        {
            var remapFile = Godot.FileAccess.Open(remapUri, Godot.FileAccess.ModeFlags.Read);
            try
            {
                if (remapFile is null) throw new InvalidDataException("Cannot open export remap.");
                ulong length = remapFile.GetLength();
                if (length is 0 || length > MaxResourceBytes)
                    throw new InvalidDataException("Invalid export remap size.");
                // Parse the bounded snapshot, not a second, potentially different file opened by Load.
                byte[] bytes = remapFile.GetBuffer((long)length);
                if ((ulong)bytes.Length != length || remapFile.GetError() != Error.Ok)
                    throw new InvalidDataException("Cannot read export remap.");
                var remap = new ConfigFile();
                string text = System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
                target = remap.Parse(text) == Error.Ok ? remap.GetValue("remap", "path", "").AsString() : "";
                ValidateUri(target);
                Require(target != uri, "export remap points to itself");
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException(WithRebuildHint($"{uri}: invalid export remap target."), error);
            }
            finally { remapFile?.Close(); }
        }
        else if (!Godot.FileAccess.FileExists(uri)) return false;

        var file = Godot.FileAccess.Open(target, Godot.FileAccess.ModeFlags.Read);
        try
        {
            if (file is null || !HasRsccEnvelope(file))
                throw new InvalidDataException(WithRebuildHint($"{uri}: expected a compressed .res resource (RSCC)."));
            return true;
        }
        finally { file?.Close(); }
    }

    // Match GodotBinaryResourceReader's envelope bounds without loading the payload.
    // Frame integrity and decompression remain the offline closure auditor's responsibility.
    private static bool HasRsccEnvelope(Godot.FileAccess file)
    {
        const uint maxBlockSize = 64 * 1024 * 1024;
        const ulong headerAndTrailer = 16 + 4;
        ulong length = file.GetLength();
        if (length < headerAndTrailer + sizeof(uint) + 1 || length > MaxResourceBytes
            || !file.GetBuffer(4).AsSpan().SequenceEqual("RSCC"u8)) return false;
        uint mode = file.Get32();
        uint blockSize = file.Get32();
        uint uncompressed = file.Get32();
        if (mode is not (1 or 2) || blockSize is 0 or > maxBlockSize || uncompressed is 0 or > MaxResourceBytes)
            return false;

        // Godot always writes a final slot, even for an exact multiple of blockSize.
        uint count = uncompressed / blockSize + 1;
        ulong metadataSize = headerAndTrailer + (ulong)count * sizeof(uint);
        if (count > 1_048_576 || metadataSize >= length) return false;
        ulong remaining = length - metadataSize;
        for (uint i = 0; i < count; i++)
        {
            uint size = file.Get32();
            if (size > remaining || (size == 0 && (ulong)i * blockSize < uncompressed)) return false;
            remaining -= size;
        }
        if (remaining != 0 || file.GetError() != Error.Ok) return false;
        file.Seek(length - 4);
        return file.GetBuffer(4).AsSpan().SequenceEqual("RSCC"u8);
    }

    // IgnoreDeep follows serialized references, not URI tables. Walk only the graph
    // about to load. Only a missing root can represent an optional empty chunk.
    internal static bool HasDomainResourceForLoad(string root)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out string? uri))
        {
            if (!visited.Add(uri)) continue;
            ValidateDomainUri(uri);
            if (!HasDomainResource(uri))
            {
                if (uri == root) return false;
                throw new InvalidDataException(WithRebuildHint($"{uri}: native dependency missing for {root}."));
            }
            foreach (string dependency in Dependencies(uri))
                pending.Push(dependency);
        }
        return true;
    }

    internal static void RequireResource(string uri, string reason)
    {
        if (!HasDomainResourceForLoad(uri))
            throw new InvalidDataException(WithRebuildHint($"{uri}: {reason}."));
    }

    internal static T LoadDomainResource<T>(string uri, string reason) where T : Resource
    {
        RequireResource(uri, reason);
        return ResourceLoader.Load<T>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)
            ?? throw new InvalidDataException($"{uri}: {reason}.");
    }

    // Only the authored/prepared data graph. Scripts/engine and generated .godot import outputs are not authenticated.
    public static HashSet<string> ContentDependencies(IEnumerable<string> seeds, IReadOnlyDictionary<string, string>? hashes = null)
    {
        var complete = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<(string Path, bool Exit)>();
        foreach (string seed in seeds) pending.Push((seed, false));
        while (pending.TryPop(out var item))
        {
            string path = item.Path;
            if (item.Exit) { active.Remove(path); complete.Add(path); continue; }
            ValidateUri(path);
            if (complete.Contains(path)) continue;
            Require(active.Add(path), path + ": cyclic native content dependency");
            if (hashes is not null) CheckFile(path, hashes);
            else Require(Godot.FileAccess.FileExists(path), path + ": missing native resource; prepare it explicitly");
            string extension = Path.GetExtension(path);
            Require(extension is ".tres" or ".res" or ".tscn" or ".scn" or ".png" or ".svg" or ".jpg" or ".jpeg" or ".webp" or ".bmp",
                path + ": unsupported native content dependency type");
            Require(!path.StartsWith("res://.godot/", StringComparison.Ordinal), path + ": generated import cache is not authored content");
            // Import remap/settings affect which prepared texture is used; hash their bytes,
            // but never claim the generated .godot destination as authenticated content.
            if (extension is ".png" or ".svg" or ".jpg" or ".jpeg" or ".webp" or ".bmp")
            {
                string import = path + ".import";
                Require(Godot.FileAccess.FileExists(import), import + ": missing prepared texture import remap; import explicitly");
                if (hashes is not null) CheckFile(import, hashes);
                complete.Add(import);
            }
            pending.Push((path, true));
            foreach (string target in Dependencies(path)) pending.Push((target, false));
        }
        return complete;
    }

    public static void CheckFile(string path, IReadOnlyDictionary<string, string> hashes)
    {
        ValidateUri(path);
        Require(hashes.TryGetValue(path, out string? expected) && IsHash(expected)
            && Godot.FileAccess.FileExists(path) && Godot.FileAccess.GetSha256(path) == expected,
            path + ": resource SHA-256 mismatch, missing hash or missing resource");
    }
    public static bool IsHash(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    public static IEnumerable<string> Dependencies(string path)
    {
        ValidateUri(path);
        foreach (string dependency in ResourceLoader.GetDependencies(path))
        {
            string[] parts = dependency.Split("::", StringSplitOptions.None);
            string target;
            if (parts.Length == 1) target = parts[0];
            else
            {
                Require(parts.Length == 3 && parts[1] == "" && parts[0].StartsWith("uid://", StringComparison.Ordinal), path + ": unsupported dependency encoding");
                target = parts[2];
                long uid = ResourceUid.TextToId(parts[0]);
                Require(uid != -1, path + ": invalid dependency UID");
                Require(!ResourceUid.HasId(uid) || ResourceUid.GetIdPath(uid) == target, path + ": dependency UID/fallback identity mismatch");
            }
            ValidateUri(target);
            if (Path.GetExtension(target) is ".cs" or ".gd") continue;
            yield return target;
        }
    }

    private static void Require([DoesNotReturnIf(false)] bool valid, string message) { if (!valid) throw new InvalidDataException(message); }
}
