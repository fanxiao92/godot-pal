using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using Godot;
using Pal.Core.Collections;
using Pal.Game.Resources;

namespace Pal.Game.Profiles;

/// <summary>Checked runtime loader for native PalCutsceneManifest.res and binary (.res)
/// PalRngMovie / PalFbpImage / PalCutsceneSprite resources.
/// Strictly obeys the 3-stage unidirectional pipeline (zero MKF, zero offline JSON, CacheMode.IgnoreDeep)
/// and bounds transient RNG/FBP/MGO residency with LRU eviction.</summary>
public sealed class NativeCutsceneManifest
{
    public const int DefaultMaxCachedRngMovies = 2;
    public const int DefaultMaxCachedFbpImages = 8;
    public const int DefaultMaxCachedMgoSprites = 8;

    private readonly BoundedLruCache<int, PalRngMovie> loadedRngMovies;
    private readonly BoundedLruCache<int, PalFbpImage> loadedFbpImages;
    private readonly BoundedLruCache<int, PalCutsceneSprite> loadedMgoSprites;

    public string ManifestUri { get; }
    public PalCutsceneManifest Manifest { get; }
    public IReadOnlyDictionary<int, string> RngMovieUris { get; }
    public IReadOnlyDictionary<int, int> RngFrameCounts { get; }
    public IReadOnlyDictionary<int, string> FbpImageUris { get; }
    public IReadOnlyDictionary<int, string> MgoSpriteUris { get; }
    public IReadOnlyDictionary<int, int> MgoFrameCounts { get; }

    public int MaxCachedRngMovies
    {
        get => loadedRngMovies.MaxEntries;
        set => loadedRngMovies.MaxEntries = value;
    }

    public int MaxCachedFbpImages
    {
        get => loadedFbpImages.MaxEntries;
        set => loadedFbpImages.MaxEntries = value;
    }

    public int MaxCachedMgoSprites
    {
        get => loadedMgoSprites.MaxEntries;
        set => loadedMgoSprites.MaxEntries = value;
    }

    public int CachedRngCount => loadedRngMovies.Count;
    public int CachedFbpCount => loadedFbpImages.Count;
    public int CachedMgoCount => loadedMgoSprites.Count;
    public int RngEvictionCount => loadedRngMovies.EvictionCount;
    public int FbpEvictionCount => loadedFbpImages.EvictionCount;
    public int MgoEvictionCount => loadedMgoSprites.EvictionCount;

    private NativeCutsceneManifest(
        string manifestUri,
        PalCutsceneManifest manifest,
        Dictionary<int, string> rngMovieUris,
        Dictionary<int, int> rngFrameCounts,
        Dictionary<int, string> fbpImageUris,
        Dictionary<int, string> mgoSpriteUris,
        Dictionary<int, int> mgoFrameCounts,
        int maxCachedRngMovies,
        int maxCachedFbpImages,
        int maxCachedMgoSprites)
    {
        ManifestUri = manifestUri;
        Manifest = manifest;
        RngMovieUris = rngMovieUris;
        RngFrameCounts = rngFrameCounts;
        FbpImageUris = fbpImageUris;
        MgoSpriteUris = mgoSpriteUris;
        MgoFrameCounts = mgoFrameCounts;
        loadedRngMovies = new BoundedLruCache<int, PalRngMovie>(maxCachedRngMovies);
        loadedFbpImages = new BoundedLruCache<int, PalFbpImage>(maxCachedFbpImages);
        loadedMgoSprites = new BoundedLruCache<int, PalCutsceneSprite>(maxCachedMgoSprites);
    }

    public static NativeCutsceneManifest Load(string manifestUri) =>
        Load(manifestUri, DefaultMaxCachedRngMovies, DefaultMaxCachedFbpImages, DefaultMaxCachedMgoSprites);

    public static NativeCutsceneManifest Load(
        string manifestUri,
        int maxCachedRngMovies,
        int maxCachedFbpImages = DefaultMaxCachedFbpImages,
        int maxCachedMgoSprites = DefaultMaxCachedMgoSprites)
    {
        NativeContentDependencies.ValidateDomainUri(manifestUri);
        NativeContentDependencies.RequireResource(manifestUri, "native cutscene manifest missing; prepare cutscene resources explicitly");
        var manifest = ResourceLoader.Load(manifestUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PalCutsceneManifest;
        Require(manifest is not null, manifestUri + ": expected PalCutsceneManifest");
        Require(manifest.FormatVersion == 1, manifestUri + ": FormatVersion must be 1");
        Require(IsSha256(manifest.BundleSha256), manifestUri + ": BundleSha256 must be 64 lowercase hex characters");
        Require(manifest.RngMovieUris is not null && manifest.RngFrameCounts is not null, manifestUri + ": RngMovieUris and RngFrameCounts are required");
        Require(manifest.FbpImageUris is not null, manifestUri + ": FbpImageUris is required");
        Require(manifest.MgoSpriteUris is not null && manifest.MgoFrameCounts is not null, manifestUri + ": MgoSpriteUris and MgoFrameCounts are required");
        Require(manifest.RngMovieUris.Count > 0 || manifest.FbpImageUris.Count > 0 || manifest.MgoSpriteUris.Count > 0,
            manifestUri + ": manifest must contain at least one RNG movie, FBP image, or MGO sprite");

        var rngUris = ValidateUriMap(manifest.RngMovieUris, manifestUri, "RNG");
        var rngCounts = ValidateCountMap(manifest.RngFrameCounts, rngUris, manifestUri, "RNG", minCount: 0);
        var fbpUris = ValidateUriMap(manifest.FbpImageUris, manifestUri, "FBP");
        var mgoUris = ValidateUriMap(manifest.MgoSpriteUris, manifestUri, "MGO");
        var mgoCounts = ValidateCountMap(manifest.MgoFrameCounts, mgoUris, manifestUri, "MGO", minCount: 1);

        return new NativeCutsceneManifest(
            manifestUri,
            manifest,
            rngUris,
            rngCounts,
            fbpUris,
            mgoUris,
            mgoCounts,
            maxCachedRngMovies,
            maxCachedFbpImages,
            maxCachedMgoSprites);
    }

    public bool HasRngMovie(int movieId) => RngMovieUris.ContainsKey(movieId);
    public bool HasFbpImage(int fbpId) => FbpImageUris.ContainsKey(fbpId);
    public bool HasMgoSprite(int spriteId) => MgoSpriteUris.ContainsKey(spriteId);

    public void ClearTransientCache()
    {
        loadedRngMovies.Clear();
        loadedFbpImages.Clear();
        loadedMgoSprites.Clear();
    }

    public PalRngMovie? LoadRngMovie(int movieId)
    {
        if (!RngMovieUris.TryGetValue(movieId, out string? uri))
            return null;
        if (loadedRngMovies.TryGet(movieId, out var cached))
            return cached;

        NativeContentDependencies.RequireResource(uri, "missing native RNG movie resource");
        var movie = ResourceLoader.Load(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PalRngMovie;
        Require(movie is not null, $"{uri}: expected PalRngMovie");
        Require(movie.MovieId == movieId, $"{uri}: MovieId mismatch ({movie.MovieId} != {movieId})");
        Require(movie.Width == PalFbpImage.ExpectedWidth && movie.Height == PalFbpImage.ExpectedHeight,
            $"{uri}: RNG dimensions must be 320x200");
        int expectedFrames = RngFrameCounts[movieId];
        Require(movie.FrameCount == expectedFrames, $"{uri}: FrameCount mismatch ({movie.FrameCount} != {expectedFrames})");
        Require(movie.FrameOffsets is not null && movie.FrameOffsets.Length == movie.FrameCount + 1,
            $"{uri}: FrameOffsets length must be FrameCount + 1");
        Require(movie.FrameBytecodeBlob is not null, $"{uri}: FrameBytecodeBlob is required");
        Require(movie.FrameOffsets[0] == 0 && movie.FrameOffsets[^1] == movie.FrameBytecodeBlob.Length,
            $"{uri}: FrameOffsets bounds do not match FrameBytecodeBlob length");
        for (int i = 0; i < movie.FrameCount; i++)
        {
            Require(movie.FrameOffsets[i + 1] >= movie.FrameOffsets[i],
                $"{uri}: FrameOffsets not monotonic at frame {i}");
        }

        loadedRngMovies.Set(movieId, movie);
        return movie;
    }

    public PalFbpImage? LoadFbpImage(int fbpId)
    {
        if (!FbpImageUris.TryGetValue(fbpId, out string? uri))
            return null;
        if (loadedFbpImages.TryGet(fbpId, out var cached))
            return cached;

        NativeContentDependencies.RequireResource(uri, "missing native FBP image resource");
        var fbp = ResourceLoader.Load(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PalFbpImage;
        Require(fbp is not null, $"{uri}: expected PalFbpImage");
        Require(fbp.FbpId == fbpId, $"{uri}: FbpId mismatch ({fbp.FbpId} != {fbpId})");
        Require(fbp.Width == PalFbpImage.ExpectedWidth && fbp.Height == PalFbpImage.ExpectedHeight,
            $"{uri}: FBP dimensions must be 320x200");
        Require(fbp.Indices is not null && fbp.Indices.Length == PalFbpImage.ExpectedByteLength,
            $"{uri}: FBP Indices must be exactly {PalFbpImage.ExpectedByteLength} bytes");

        loadedFbpImages.Set(fbpId, fbp);
        return fbp;
    }

    public PalCutsceneSprite? LoadMgoSprite(int spriteId)
    {
        if (!MgoSpriteUris.TryGetValue(spriteId, out string? uri))
            return null;
        if (loadedMgoSprites.TryGet(spriteId, out var cached))
            return cached;

        NativeContentDependencies.RequireResource(uri, "missing native MGO cutscene sprite resource");
        var sprite = ResourceLoader.Load(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PalCutsceneSprite;
        Require(sprite is not null, $"{uri}: expected PalCutsceneSprite");
        Require(sprite.SpriteId == spriteId, $"{uri}: SpriteId mismatch ({sprite.SpriteId} != {spriteId})");
        int expectedFrames = MgoFrameCounts[spriteId];
        Require(sprite.FrameCount == expectedFrames && sprite.FrameCount > 0,
            $"{uri}: FrameCount mismatch ({sprite.FrameCount} != {expectedFrames})");
        Require(sprite.FrameWidths is not null && sprite.FrameWidths.Length == sprite.FrameCount
            && sprite.FrameHeights is not null && sprite.FrameHeights.Length == sprite.FrameCount
            && sprite.FramePixelOffsets is not null && sprite.FramePixelOffsets.Length == sprite.FrameCount + 1,
            $"{uri}: MGO sprite frame metadata arrays have invalid length");
        Require(sprite.IndicesBlob is not null && sprite.AlphaBlob is not null
            && sprite.IndicesBlob.Length == sprite.AlphaBlob.Length,
            $"{uri}: MGO sprite IndicesBlob/AlphaBlob length mismatch");
        Require(sprite.FramePixelOffsets[0] == 0 && sprite.FramePixelOffsets[^1] == sprite.IndicesBlob.Length,
            $"{uri}: MGO sprite FramePixelOffsets do not match blob length");
        for (int i = 0; i < sprite.FrameCount; i++)
        {
            Require(sprite.FrameWidths[i] > 0 && sprite.FrameHeights[i] > 0,
                $"{uri}: MGO sprite frame {i} dimensions must be positive");
            int expectedPixels = checked(sprite.FrameWidths[i] * sprite.FrameHeights[i]);
            Require(sprite.FramePixelOffsets[i + 1] - sprite.FramePixelOffsets[i] == expectedPixels,
                $"{uri}: MGO sprite frame {i} pixel offset span mismatch");
        }

        loadedMgoSprites.Set(spriteId, sprite);
        return sprite;
    }

    private static Dictionary<int, string> ValidateUriMap(
        Godot.Collections.Dictionary<int, string> source,
        string manifestUri,
        string kind)
    {
        var result = new Dictionary<int, string>(source.Count);
        foreach (var pair in source)
        {
            Require(pair.Key >= 0, $"{manifestUri}: {kind} id {pair.Key} must be non-negative");
            Require(!string.IsNullOrWhiteSpace(pair.Value) && pair.Value.EndsWith(".res", StringComparison.Ordinal),
                $"{manifestUri}: {kind} {pair.Key} URI must be a native .res resource");
            NativeContentDependencies.ValidateDomainUri(pair.Value);
            result[pair.Key] = pair.Value;
        }
        return result;
    }

    private static Dictionary<int, int> ValidateCountMap(
        Godot.Collections.Dictionary<int, int> counts,
        Dictionary<int, string> uris,
        string manifestUri,
        string kind,
        int minCount)
    {
        Require(counts.Count == uris.Count, $"{manifestUri}: {kind} frame count map size ({counts.Count}) does not match URI map ({uris.Count})");
        var result = new Dictionary<int, int>(counts.Count);
        foreach (var pair in uris)
        {
            Require(counts.TryGetValue(pair.Key, out int count) && count >= minCount,
                $"{manifestUri}: {kind} {pair.Key} has missing or invalid frame count");
            result[pair.Key] = count;
        }
        return result;
    }

    private static bool IsSha256(string? value)
    {
        if (value is null || value.Length != 64) return false;
        foreach (char c in value)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                return false;
        }
        return true;
    }

    private static void Require([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
