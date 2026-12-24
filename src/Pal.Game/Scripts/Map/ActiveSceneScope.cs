using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core.Exploration;
using Pal.Game.Profiles;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.Map;

/// <summary>On-demand per-scene resource lifetime scope (M8-7 / #282): owns the active PalMapScene,
/// PalSceneData, PalMap, scene-local PalSprite instances, and palette-composited textures.
/// Loaded fail-closed with CacheMode.IgnoreDeep before any swap; Dispose deterministically frees
/// the PalMapScene and clears all strong references so Godot native resources can be reclaimed.</summary>
public sealed class ActiveSceneScope : IDisposable
{
    private readonly Dictionary<(bool Tile, int Id, int Frame), Texture2D> indexedTextures;
    private readonly Dictionary<(bool Tile, int Id, int Frame), PalFrame> indexedFrameSources;
    private readonly List<PalSprite> scenePalSprites;
    private readonly IReadOnlyDictionary<int, PalSprite> residentPalSprites;
    private NativeWorldManifest? worldManifest;
    private PalSceneData? sceneData;
    private PalMap? activeMap;
    private PalMapScene? mapScene;

    public int SceneId { get; }
    public int MapId { get; }
    public PalSceneData SceneData => sceneData ?? throw new ObjectDisposedException(nameof(ActiveSceneScope));
    public PalMapScene MapScene => mapScene ?? throw new ObjectDisposedException(nameof(ActiveSceneScope));
    public StaticSceneRules Rules { get; }
    public IReadOnlyDictionary<int, SceneSprite> SceneSprites { get; }
    public bool IsDisposed { get; private set; }
    public int IndexedTextureCount => indexedTextures.Count;

    private ActiveSceneScope(
        int sceneId,
        int mapId,
        PalSceneData sceneData,
        PalMap activeMap,
        PalMapScene mapScene,
        StaticSceneRules rules,
        Dictionary<int, SceneSprite> sceneSprites,
        List<PalSprite> scenePalSprites,
        IReadOnlyDictionary<int, PalSprite> residentPalSprites,
        NativeWorldManifest worldManifest,
        Dictionary<(bool Tile, int Id, int Frame), Texture2D> indexedTextures,
        Dictionary<(bool Tile, int Id, int Frame), PalFrame> indexedFrameSources)
    {
        SceneId = sceneId;
        MapId = mapId;
        this.sceneData = sceneData;
        this.activeMap = activeMap;
        this.mapScene = mapScene;
        Rules = rules;
        SceneSprites = sceneSprites;
        this.scenePalSprites = scenePalSprites;
        this.residentPalSprites = residentPalSprites;
        this.worldManifest = worldManifest;
        this.indexedTextures = indexedTextures;
        this.indexedFrameSources = indexedFrameSources;
    }

    /// <summary>Phase 1 of two-phase atomic scene switch (or 0x0099 hot map reload): loads and
    /// validates the target scene and map using CacheMode.IgnoreDeep, builds StaticSceneRules and
    /// PalMapScene without mutating any live host state. Fails closed with zero leaked nodes.</summary>
    public static ActiveSceneScope Load(
        NativeWorldManifest worldManifest,
        int sceneId,
        int? overrideMapId)
    {
        ArgumentNullException.ThrowIfNull(worldManifest);
        Require(worldManifest.ScenesById.TryGetValue(sceneId, out var sceneRecord) && sceneRecord.Selected,
            $"Scene {sceneId} is not selected in world manifest");
        NativeContentDependencies.ValidateUri(sceneRecord.SceneResourceUri);
        Require(ResourceLoader.Exists(sceneRecord.SceneResourceUri),
            sceneRecord.SceneResourceUri + ": native Scene-{id}.tres missing");

        var loadedScene = ResourceLoader.Load(sceneRecord.SceneResourceUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PalSceneData;
        Require(loadedScene != null && loadedScene.SceneId == sceneId,
            sceneRecord.SceneResourceUri + ": expected PalSceneData with matching SceneId");
        Require(loadedScene.BundleSha256 == worldManifest.Manifest.BundleSha256,
            sceneRecord.SceneResourceUri + ": BundleSha256 mismatch with PalWorldManifest");

        int effectiveMapId = overrideMapId ?? sceneRecord.MapId;
        PalMap effectiveMap;
        if (effectiveMapId == loadedScene.MapId && loadedScene.Map != null)
        {
            effectiveMap = loadedScene.Map;
        }
        else
        {
            Require(worldManifest.MapsById.TryGetValue(effectiveMapId, out var mapRecord),
                $"Map {effectiveMapId} for scene {sceneId} is not in world manifest");
            NativeContentDependencies.ValidateUri(mapRecord.MapResourceUri);
            Require(ResourceLoader.Exists(mapRecord.MapResourceUri), mapRecord.MapResourceUri + ": native Map-{id}.tres missing");
            effectiveMap = ResourceLoader.Load(mapRecord.MapResourceUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PalMap
                ?? throw new InvalidDataException(mapRecord.MapResourceUri + ": expected PalMap");
            loadedScene.MapId = effectiveMapId;
            loadedScene.Map = effectiveMap;
        }

        _ = NativeMapValidation.MapTextures(effectiveMap);

        // Validate scene-local sprites
        var sceneSprites = new Dictionary<int, SceneSprite>();
        var scenePalSprites = new List<PalSprite>();
        if (loadedScene.Sprites != null)
        {
            foreach (var sprite in loadedScene.Sprites)
            {
                Require(sprite != null && !sceneSprites.ContainsKey(sprite.SpriteId),
                    $"Scene {sceneId}: invalid or duplicate PalSprite");
                sceneSprites[sprite.SpriteId] = NativeWorldManifest.ValidateAndConvertSprite(sprite);
                scenePalSprites.Add(sprite);
            }
        }

        var indexedTextures = new Dictionary<(bool Tile, int Id, int Frame), Texture2D>();
        var indexedFrameSources = new Dictionary<(bool Tile, int Id, int Frame), PalFrame>();
        foreach (var frame in effectiveMap.Tiles.Frames)
            indexedFrameSources[(true, effectiveMapId, frame.Index)] = frame;
        foreach (var sprite in scenePalSprites)
            foreach (var frame in sprite.Frames)
                indexedFrameSources[(false, sprite.SpriteId, frame.Index)] = frame;
        foreach (var sprite in worldManifest.ResidentPalSprites.Values)
        {
            foreach (var (frameIndex, indexedTex) in worldManifest.GetResidentIndexedTextures(sprite.SpriteId))
                indexedTextures[(false, sprite.SpriteId, frameIndex)] = indexedTex;
        }

        var sceneMap = new SceneMap(
            effectiveMapId,
            effectiveMap.RawCells.Select(static c => unchecked((uint)c)),
            effectiveMap.Tiles.Frames.Select(f => new SceneFrame(f.Index, f.Width, f.Height)));
        var rules = new StaticSceneRules(sceneMap, []);

        var mapNode = new PalMapScene { Data = loadedScene };
        return new ActiveSceneScope(
            sceneId, effectiveMapId, loadedScene, effectiveMap, mapNode,
            rules, sceneSprites, scenePalSprites, worldManifest.ResidentPalSprites,
            worldManifest, indexedTextures, indexedFrameSources);
    }

    /// <summary>Registers a newly loaded resident party/follower sprite's RG8 textures into this scope.</summary>
    public void RegisterResidentSprite(PalSprite sprite)
    {
        if (IsDisposed) return;
        if (worldManifest is not null)
        {
            foreach (var (frameIndex, indexedTex) in worldManifest.GetResidentIndexedTextures(sprite.SpriteId))
                indexedTextures[(false, sprite.SpriteId, frameIndex)] = indexedTex;
        }
        else
        {
            foreach (var frame in sprite.Frames)
                indexedTextures[(false, sprite.SpriteId, frame.Index)] = PalIndexedTextureFactory.CreateRg8FromFrame(frame);
        }
    }

    /// <summary>Resolves the cached RG8 indexed texture (R = palette index, G = alpha) for Route C LUT rendering,
    /// materializing scene-local tile/sprite RG8 textures lazily on first draw.</summary>
    public Texture2D IndexedTextureFor(SceneDrawCommand command)
    {
        if (IsDisposed) throw new ObjectDisposedException(nameof(ActiveSceneScope));
        bool tile = command.Source switch
        {
            SceneDrawSource.Background or SceneDrawSource.Cover => true,
            SceneDrawSource.Leader or SceneDrawSource.Object => false,
            _ => throw new InvalidDataException("unknown texture command source"),
        };
        var key = (tile, command.ResourceId, command.FrameIndex);
        if (indexedTextures.TryGetValue(key, out var texture))
            return texture;
        if (indexedFrameSources.TryGetValue(key, out var frame))
        {
            var created = PalIndexedTextureFactory.CreateRg8FromFrame(frame);
            indexedTextures[key] = created;
            return created;
        }
        throw new InvalidDataException($"native indexed texture missing: {command.Source}/{command.ResourceId}/{command.FrameIndex}");
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        if (mapScene is not null && GodotObject.IsInstanceValid(mapScene))
        {
            mapScene.GetParent()?.RemoveChild(mapScene);
            mapScene.Free();
        }
        mapScene = null;
        sceneData = null;
        activeMap = null;
        worldManifest = null;
        indexedTextures.Clear();
        indexedFrameSources.Clear();
        scenePalSprites.Clear();
    }

    private static void Require([DoesNotReturnIf(false)] bool valid, string diagnostic)
    {
        if (!valid) throw new InvalidDataException(diagnostic);
    }
}
