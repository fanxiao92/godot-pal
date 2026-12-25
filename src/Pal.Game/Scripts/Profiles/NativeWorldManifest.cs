using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Save;
using Pal.Core.State;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.Profiles;

/// <summary>Resident multi-scene world runtime manifest loaded directly from PalWorldManifest.res
/// and native event .res resources (zero MKF, zero offline JSON, CacheMode.IgnoreDeep).</summary>
public sealed class NativeWorldManifest
{
    public string ManifestUri { get; }
    public PalWorldManifest Manifest { get; }
    public TriggerEventCollection Events { get; }
    public RuntimeObjectUnionTable ObjectTable { get; private set; }
    public CampaignWorldDefinition Campaign { get; private set; }
    public IReadOnlyDictionary<int, PalWorldSceneRecord> ScenesById { get; }
    public IReadOnlyDictionary<int, PalWorldMapRecord> MapsById { get; }
    public IReadOnlySet<int> ValidMapIds { get; }
    public IReadOnlySet<int> ValidFollowerSprites { get; }
    public IReadOnlyDictionary<int, int> RoleDefaultSpriteIds { get; }
    public IReadOnlyDictionary<int, int> RoleWalkFrames { get; }
    public IReadOnlyDictionary<int, PalSprite> ResidentPalSprites => residentPalSprites;
    public IReadOnlyDictionary<int, SceneSprite> ResidentSceneSprites => residentSceneSprites;
    public string SaveContentIdentity => Manifest.BundleSha256;
    /// <summary>Total RG8 indexed textures built for resident sprites across the lifetime of this manifest.</summary>
    public int ResidentIndexedTextureBuildCount { get; private set; }
    /// <summary>Total cached resident sprite RG8 indexed texture hits reused across scenes.</summary>
    public int ResidentIndexedTextureCacheHits { get; private set; }

    private readonly int archiveObjectCount;
    private readonly Dictionary<int, PalSprite> residentPalSprites;
    private readonly Dictionary<int, SceneSprite> residentSceneSprites;
    private readonly Dictionary<(int PaletteId, bool Night), PaletteRgb[]> paletteRgbCache = new();
    private readonly Dictionary<int, Dictionary<int, ImageTexture>> residentIndexedTextures = new();

    public int PaletteLoadDiskCount { get; private set; }
    public int PaletteCacheHitCount { get; private set; }

    private NativeWorldManifest(
        string manifestUri,
        PalWorldManifest manifest,
        TriggerEventCollection events,
        RuntimeObjectUnionTable objectTable,
        CampaignWorldDefinition campaign,
        Dictionary<int, PalWorldSceneRecord> scenesById,
        Dictionary<int, PalWorldMapRecord> mapsById,
        HashSet<int> validMapIds,
        HashSet<int> validFollowerSprites,
        Dictionary<int, int> roleDefaultSpriteIds,
        Dictionary<int, int> roleWalkFrames,
        Dictionary<int, PalSprite> residentPalSprites,
        Dictionary<int, SceneSprite> residentSceneSprites)
    {
        ManifestUri = manifestUri;
        Manifest = manifest;
        Events = events;
        ObjectTable = objectTable;
        archiveObjectCount = objectTable.Count;
        Campaign = campaign;
        ScenesById = scenesById;
        MapsById = mapsById;
        ValidMapIds = validMapIds;
        ValidFollowerSprites = validFollowerSprites;
        RoleDefaultSpriteIds = roleDefaultSpriteIds;
        RoleWalkFrames = roleWalkFrames;
        this.residentPalSprites = residentPalSprites;
        this.residentSceneSprites = residentSceneSprites;
    }

    public static NativeWorldManifest Load(string manifestUri)
    {
        NativeContentDependencies.ValidateDomainUri(manifestUri);
        NativeContentDependencies.RequireResource(manifestUri, "native world manifest missing; prepare world resources explicitly");
        var manifest = ResourceLoader.Load(manifestUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PalWorldManifest;
        Require(manifest != null, manifestUri + ": expected PalWorldManifest");
        Require(manifest.FormatVersion == 1, manifestUri + ": FormatVersion must be 1");
        Require(IsSha256(manifest.BundleSha256), manifestUri + ": BundleSha256 must be 64 lowercase hex characters");
        Require(manifest.Scenes != null && manifest.Scenes.Count > 0, manifestUri + ": Scenes table is required");
        Require(manifest.Maps != null && manifest.Maps.Count > 0, manifestUri + ": Maps table is required");
        Require(manifest.NewGameBaseline != null, manifestUri + ": NewGameBaseline is required");
        Require(!string.IsNullOrWhiteSpace(manifest.GlobalEventObjectsUri), manifestUri + ": GlobalEventObjectsUri is required");
        Require(!string.IsNullOrWhiteSpace(manifest.EventArchiveUri), manifestUri + ": EventArchiveUri is required");

        NativeContentDependencies.ValidateDomainUri(manifest.GlobalEventObjectsUri);
        NativeContentDependencies.ValidateDomainUri(manifest.EventArchiveUri);

        // 1. Load GlobalEventObjects.res
        NativeContentDependencies.RequireResource(manifest.GlobalEventObjectsUri, "missing GlobalEventObjects.res");
        var globalObjects = ResourceLoader.Load(manifest.GlobalEventObjectsUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PalGlobalEventObjects;
        Require(globalObjects != null && globalObjects.FormatVersion == 1 && globalObjects.Objects != null,
            manifest.GlobalEventObjectsUri + ": invalid PalGlobalEventObjects");
        Require(globalObjects.SourceIdentity == manifest.BundleSha256,
            manifest.GlobalEventObjectsUri + ": SourceIdentity mismatch with manifest BundleSha256");

        // 2. Load EventArchive.res (zero MKF, zero offline JSON)
        NativeContentDependencies.RequireResource(manifest.EventArchiveUri, "missing EventArchive.res");
        var archive = ResourceLoader.Load(manifest.EventArchiveUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PalEventArchive;
        Require(archive != null && archive.FormatVersion == 1, manifest.EventArchiveUri + ": invalid PalEventArchive");
        Require(archive.SourceIdentity == manifest.BundleSha256,
            manifest.EventArchiveUri + ": SourceIdentity mismatch with manifest BundleSha256");
        Require(!string.IsNullOrWhiteSpace(archive.IndexText) && archive.EventFiles != null && archive.EventFiles.Count > 0,
            manifest.EventArchiveUri + ": native EventArchive must contain IndexText and EventFiles");

        var eventFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in archive.EventFiles)
            eventFiles[pair.Key] = pair.Value;
        var events = TriggerEventCollection.Parse(archive.IndexText, eventFiles);
        var objectTable = BuildObjectUnionTable(archive);

        // 3. Index scenes and maps
        var scenesById = new Dictionary<int, PalWorldSceneRecord>();
        var campaignScenes = new List<CampaignSceneDefinition>();
        foreach (var row in manifest.Scenes)
        {
            Require(row != null && row.SceneId is >= 1 and <= 300 && !scenesById.ContainsKey(row.SceneId),
                "Invalid or duplicate PalWorldSceneRecord SceneId");
            if (row.Selected)
                NativeContentDependencies.ValidateDomainUri(row.SceneResourceUri);
            scenesById[row.SceneId] = row;
            campaignScenes.Add(new CampaignSceneDefinition(
                row.SceneId, row.MapId, row.WScriptOnEnter, row.WScriptOnTeleport,
                row.WEventObjectIndex, row.NextEventObjectIndex));
        }
        Require(scenesById.TryGetValue(1, out var scene1) && scene1.Selected,
            manifestUri + ": Scene 1 must be present and selected in manifest");

        var mapsById = new Dictionary<int, PalWorldMapRecord>();
        var validMapIds = new HashSet<int>();
        foreach (var mapRow in manifest.Maps)
        {
            Require(mapRow != null && mapRow.MapId is >= 1 and <= ushort.MaxValue && !mapsById.ContainsKey(mapRow.MapId),
                "Invalid or duplicate PalWorldMapRecord MapId");
            NativeContentDependencies.ValidateDomainUri(mapRow.MapResourceUri);
            NativeContentDependencies.ValidateDomainUri(mapRow.TilesResourceUri);
            mapsById[mapRow.MapId] = mapRow;
            validMapIds.Add(mapRow.MapId);
        }

        // 4. Resident party & follower sprites (loaded once with CacheMode.IgnoreDeep)
        var roleDefaultSpriteIds = new Dictionary<int, int>();
        var roleWalkFrames = new Dictionary<int, int>();
        var residentPalSprites = new Dictionary<int, PalSprite>();
        var residentSceneSprites = new Dictionary<int, SceneSprite>();

        for (int roleId = 0; roleId < manifest.PartyRoleSpriteIds.Length; roleId++)
        {
            int sid = manifest.PartyRoleSpriteIds[roleId];
            roleDefaultSpriteIds[roleId] = sid;
            roleWalkFrames[roleId] = roleId < manifest.PartyRoleWalkFrames.Length ? manifest.PartyRoleWalkFrames[roleId] : 3;
            if (sid > 0 && !residentPalSprites.ContainsKey(sid))
                LoadSpriteInto(manifest, sid, residentPalSprites, residentSceneSprites);
        }

        var validFollowerSprites = new HashSet<int>();
        foreach (int sid in manifest.FollowerSpriteIds)
        {
            if (sid <= 0) continue;
            validFollowerSprites.Add(sid);
            if (!residentPalSprites.ContainsKey(sid))
                LoadSpriteInto(manifest, sid, residentPalSprites, residentSceneSprites);
        }

        SceneSprite? leaderSprite = null;
        Require(roleDefaultSpriteIds.TryGetValue(0, out int leaderSpriteId) && leaderSpriteId > 0
            && residentSceneSprites.TryGetValue(leaderSpriteId, out leaderSprite) && leaderSprite is not null,
            manifestUri + ": party role 0 requires a valid resident sprite");

        // 5. Build global event objects (on-demand sprites stay null until ActiveSceneScope loads them)
        var allObjects = new List<SceneObject>(globalObjects.Objects.Length);
        foreach (var obj in globalObjects.Objects)
        {
            Require(obj != null && obj.OwnerId is >= 1 and <= ushort.MaxValue, "Invalid global event object OwnerId");
            allObjects.Add(new SceneObject(
                (ushort)obj.OwnerId,
                unchecked((ushort)obj.X),
                unchecked((ushort)obj.Y),
                (short)obj.State,
                (short)obj.VanishTime,
                (short)obj.Layer,
                (ushort)obj.SpriteId,
                (ushort)obj.SpriteFrames,
                (ushort)obj.Direction,
                (ushort)obj.CurrentFrame,
                Sprite: null)
            {
                TriggerMode = (ushort)obj.TriggerMode,
                TriggerEntry = (ushort)obj.TriggerEntry,
                AutoEntry = (ushort)obj.AutoEntry,
                SpriteFramesAuto = (ushort)obj.AutoSpriteFrames,
            });
        }

        // 6. Build initial roles from NewGameBaseline
        Require(manifest.NewGameBaseline.Roles != null && manifest.NewGameBaseline.Roles.Count > 0,
            manifestUri + ": NewGameBaseline requires at least one role");
        var initialRoles = manifest.NewGameBaseline.Roles.Select(BuildRoleSnapshot).ToArray();

        var campaign = new CampaignWorldDefinition(
            campaignScenes,
            allObjects,
            initialRoles,
            leaderSprite,
            MinimalRules: null,
            PlayerSpriteNumbers: roleDefaultSpriteIds);

        return new NativeWorldManifest(
            manifestUri, manifest, events, objectTable, campaign,
            scenesById, mapsById, validMapIds, validFollowerSprites,
            roleDefaultSpriteIds, roleWalkFrames, residentPalSprites, residentSceneSprites);
    }

    public SceneSprite EnsureResidentSprite(int spriteId, out PalSprite palSprite)
    {
        if (residentPalSprites.TryGetValue(spriteId, out var existing))
        {
            palSprite = existing;
            return residentSceneSprites[spriteId];
        }
        LoadSpriteInto(Manifest, spriteId, residentPalSprites, residentSceneSprites);
        palSprite = residentPalSprites[spriteId];
        return residentSceneSprites[spriteId];
    }

    /// <summary>Returns cached RG8 indexed textures (frameIndex -> ImageTexture) for a resident sprite,
    /// building them once on first request and reusing them across all scene switches.</summary>
    public IReadOnlyDictionary<int, ImageTexture> GetResidentIndexedTextures(int spriteId)
    {
        if (residentIndexedTextures.TryGetValue(spriteId, out var cached))
        {
            ResidentIndexedTextureCacheHits += cached.Count;
            return cached;
        }

        if (!residentPalSprites.TryGetValue(spriteId, out var sprite))
            _ = EnsureResidentSprite(spriteId, out sprite);

        var built = new Dictionary<int, ImageTexture>(sprite.Frames.Count);
        foreach (var frame in sprite.Frames)
        {
            built[frame.Index] = PalIndexedTextureFactory.CreateRg8FromFrame(frame);
            ResidentIndexedTextureBuildCount++;
        }
        residentIndexedTextures[spriteId] = built;
        return built;
    }

    public Color[] LoadPaletteColors(int paletteId, bool night)
    {
        var rgb = LoadPaletteRgb(paletteId, night);
        var colors = new Color[rgb.Length];
        for (int i = 0; i < rgb.Length; i++)
            colors[i] = new Color(rgb[i].R / 255f, rgb[i].G / 255f, rgb[i].B / 255f, 1f);
        return colors;
    }

    public PaletteRgb[] LoadPaletteRgb(int paletteId, bool night)
    {
        var key = (paletteId, night);
        if (paletteRgbCache.TryGetValue(key, out var cached))
        {
            PaletteCacheHitCount++;
            return CopyPaletteRgb(cached);
        }

        string? uri = null;
        if (night && Manifest.NightPaletteUris != null && Manifest.NightPaletteUris.TryGetValue(paletteId, out var nightUri))
            uri = nightUri;
        else if (Manifest.PaletteUris != null && Manifest.PaletteUris.TryGetValue(paletteId, out var dayUri))
            uri = dayUri;
        Require(!string.IsNullOrWhiteSpace(uri), $"Palette {paletteId} (night={night}) is missing from manifest");
        NativeContentDependencies.ValidateDomainUri(uri!);
        NativeContentDependencies.RequireResource(uri!, "native palette missing");
        var palette = ResourceLoader.Load(uri!, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PalPalette;
        Require(palette != null && palette.Rgb != null && palette.Rgb.Length == 768, uri + ": expected 256-color PalPalette");
        var loaded = new PaletteRgb[256];
        for (int i = 0; i < 256; i++)
            loaded[i] = new PaletteRgb(palette.Rgb[i * 3], palette.Rgb[i * 3 + 1], palette.Rgb[i * 3 + 2]);
        paletteRgbCache[key] = loaded;
        PaletteLoadDiskCount++;
        return CopyPaletteRgb(loaded);
    }

    private static PaletteRgb[] CopyPaletteRgb(PaletteRgb[] source)
    {
        var copy = new PaletteRgb[source.Length];
        Array.Copy(source, copy, source.Length);
        return copy;
    }

    public PlayerSaveRestoreContent BuildSaveRestoreContent(TriggerBattleContent? battleContent = null)
    {
        var equipmentObjects = new Dictionary<int, BattleEquipmentObject>();
        var magicObjects = new HashSet<int>();
        var itemObjects = new HashSet<int>();
        var poisonLevels = new Dictionary<int, int>();

        var zeroStatuses = new int[BattleEquipmentState.StatusCount];
        var zeroEffects = Enumerable.Range(0, BattleEquipmentState.RoleCount)
            .Select(_ => new BattleEquipmentEffect(0, 0, 0, 0, zeroStatuses))
            .ToArray();

        foreach (var rec in ObjectTable.Records)
        {
            switch (rec.Kind)
            {
                case ObjectUnionKind.Item when rec.Item is { } item:
                    itemObjects.Add(rec.ObjectId);
                    if (item.IsEquipable)
                        equipmentObjects[rec.ObjectId] = new BattleEquipmentObject(rec.ObjectId, zeroEffects);
                    break;
                case ObjectUnionKind.Magic:
                    magicObjects.Add(rec.ObjectId);
                    break;
                case ObjectUnionKind.Poison when rec.Poison is { } poison:
                    poisonLevels[rec.ObjectId] = poison.PoisonLevel;
                    break;
            }
        }
        // A conflicting script hint must not promote the union view. Only accept actual
        // archive rows or WIN95 campaign rows, never gaps padded by BuildObjectTable.
        foreach (int id in Events.EnumerateInventorySources(Campaign))
            if (ObjectTable.TryGet(id, out var row) && row is { Kind: ObjectUnionKind.Undetermined }
                && (id < archiveObjectCount || row.RawWords is { Count: 7 }))
                itemObjects.Add(id);

        foreach (var role in Campaign.InitialRoles)
        {
            foreach (int m in role.Magics)
                if (m != 0) magicObjects.Add(m);
            if (role.CooperativeMagic > 0)
                magicObjects.Add(role.CooperativeMagic);
            foreach (int eq in role.Equipment)
                if (eq != 0 && !equipmentObjects.ContainsKey(eq))
                    equipmentObjects[eq] = new BattleEquipmentObject(eq, zeroEffects);
        }
        if (battleContent is not null)
        {
            foreach (var role in battleContent.InitialRoles.Values)
            {
                foreach (int m in role.Magics)
                    if (m != 0) magicObjects.Add(m);
                if (role.CooperativeMagic > 0)
                    magicObjects.Add(role.CooperativeMagic);
            }
            foreach (var growth in battleContent.GrowthByRole.Values)
                foreach (var lum in growth.LevelUpMagics)
                    if (lum.MagicId != 0) magicObjects.Add(lum.MagicId);
            foreach (var binding in battleContent.MagicMenu)
                if (binding.ObjectId != 0) magicObjects.Add(binding.ObjectId);
            foreach (var binding in battleContent.UseMenu)
                if (binding.ObjectId != 0) itemObjects.Add(binding.ObjectId);
            foreach (int objectId in battleContent.ShopObjects.Keys)
                if (objectId != 0) itemObjects.Add(objectId);
            foreach (var row in battleContent.InitialInventory)
                if (row.ItemId != 0) itemObjects.Add(row.ItemId);
        }
        var baselineRoles = Campaign.InitialRoles.ToDictionary(role => role.RoleId);
        return new PlayerSaveRestoreContent(equipmentObjects, magicObjects, itemObjects, poisonLevels, baselineRoles);
    }

    // The world resource omits PLAYERROLES 68..74. Bind the campaign's fixed sounds once
    // so new game, reset and legacy save restore all use the same six-role baseline.
    internal void BindRoleSounds(TriggerBattleContent? content)
    {
        if (content is null) return;
        var players = content.Players.ToDictionary(player => player.RoleId);
        var roles = Campaign.InitialRoles.Select(role => players.TryGetValue(role.RoleId, out var player)
            ? role with
            {
                DeathSound = player.DeathSound, AttackSound = player.AttackSound,
                WeaponSound = player.WeaponSound, CriticalSound = player.CriticalSound,
                MagicSound = player.MagicSound, CoverSound = player.CoverSound, DyingSound = player.DyingSound
            }
            : role).ToArray();
        Campaign = Campaign with { InitialRoles = Array.AsReadOnly(roles) };
    }

    /// <summary>Promotes Undetermined records in <see cref="ObjectTable"/> using non-conflicting
    /// campaign-level views derived from script/role/store evidence (never downgrades typed records).</summary>
    public void ApplyObjectTablePromotions(RuntimeObjectUnionTable? campaignObjectTable)
    {
        if (campaignObjectTable is null || campaignObjectTable.Count == 0) return;
        int targetCount = Math.Max(ObjectTable.Count, campaignObjectTable.Count);
        var updated = new ObjectUnionRecord[targetCount];
        bool changed = false;
        for (int i = 0; i < targetCount; i++)
        {
            ObjectTable.TryGet(i, out var current);
            campaignObjectTable.TryGet(i, out var candidate);
            if (current is null)
            {
                updated[i] = candidate ?? new ObjectUnionRecord(i, ObjectUnionKind.Undetermined);
                if (candidate is not null) changed = true;
                continue;
            }
            if (current.Kind == ObjectUnionKind.Undetermined
                && candidate is not null
                && candidate.Kind != ObjectUnionKind.Undetermined)
            {
                updated[i] = candidate;
                changed = true;
            }
            else
            {
                updated[i] = current;
            }
        }
        if (changed)
            ObjectTable = new RuntimeObjectUnionTable(updated);
    }

    internal static SceneSprite ValidateAndConvertSprite(PalSprite sprite)
    {
        Require(sprite != null && sprite.SpriteId is > 0 and <= ushort.MaxValue, "invalid PalSprite");
        Require(sprite.DecodedByteLength is > 0 and <= 8 * 1024 * 1024 && sprite.FrameCount is > 0 and <= 4096
            && sprite.Frames != null, $"sprite {sprite.SpriteId}: length/FrameCount invalid");
        var frames = new Dictionary<int, SceneFrame>();
        long pixels = 0;
        foreach (var frame in sprite.Frames)
        {
            Require(frame != null && frame.Index is >= 0 and <= ushort.MaxValue && !frames.ContainsKey(frame.Index),
                $"sprite {sprite.SpriteId}: frame Index invalid/duplicate");
            Require(frame.SourceOffset >= 0 && frame.Width is > 0 and <= ushort.MaxValue && frame.Height is > 0 and <= ushort.MaxValue,
                $"sprite {sprite.SpriteId}: frame size/offset invalid");
            long framePixels = (long)frame.Width * frame.Height;
            pixels += framePixels;
            Require(pixels <= 16 * 1024 * 1024, $"sprite {sprite.SpriteId}: pixel budget exceeded");
            if (frame.Texture != null)
            {
                Require(frame.Texture.GetWidth() == frame.Width && frame.Texture.GetHeight() == frame.Height,
                    $"sprite {sprite.SpriteId}: texture dimensions mismatch");
            }
            else
            {
                Require(frame.Indices != null && frame.Alpha != null
                    && frame.Indices.Length == framePixels && frame.Alpha.Length == framePixels,
                    $"sprite {sprite.SpriteId}: either Texture or authoritative Indices/Alpha planes are required");
            }
            frames.Add(frame.Index, new SceneFrame(frame.Index, frame.Width, frame.Height));
        }
        Require(Enumerable.Range(0, sprite.FrameCount).All(frames.ContainsKey), $"sprite {sprite.SpriteId}: nominal frame missing");
        return new SceneSprite(sprite.SpriteId, frames.Values, sprite.FrameCount);
    }

    private static void LoadSpriteInto(
        PalWorldManifest manifest,
        int spriteId,
        Dictionary<int, PalSprite> palSprites,
        Dictionary<int, SceneSprite> sceneSprites)
    {
        string? uri = null;
        Require(manifest.SpriteUris != null && manifest.SpriteUris.TryGetValue(spriteId, out uri) && !string.IsNullOrWhiteSpace(uri),
            $"Sprite {spriteId} URI missing from PalWorldManifest");
        NativeContentDependencies.ValidateDomainUri(uri!);
        NativeContentDependencies.RequireResource(uri!, "native sprite missing");
        var sprite = ResourceLoader.Load(uri!, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PalSprite;
        Require(sprite != null && sprite.SpriteId == spriteId, uri + ": expected PalSprite with matching SpriteId");
        var sceneSprite = ValidateAndConvertSprite(sprite);
        palSprites[spriteId] = sprite;
        sceneSprites[spriteId] = sceneSprite;
    }

    private static BattleRoleSnapshot BuildRoleSnapshot(PalWorldRoleBaseline r)
    {
        Require(r != null && r.RoleId is >= 0 and <= 5, "Invalid PalWorldRoleBaseline");
        static int Word(int value, string field) => value is >= 0 and <= 65535 ? value
            : throw new InvalidDataException($"World baseline Role.{field} must be a WORD.");
        Require(r.ElementalResistance is { Length: 0 or 5 },
            "World baseline Role.ElementalResistance requires zero or five WORDs.");
        Require(r.ElementalResistance.All(value => value is >= 0 and <= 65535),
            "World baseline Role.ElementalResistance must contain WORDs.");
        var exp = new BattleExperienceSnapshot(0, r.Level, 0);
        var hidden = new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal)
        {
            ["health"] = exp,
            ["magic"] = exp,
            ["attack"] = exp,
            ["magicPower"] = exp,
            ["defense"] = exp,
            ["dexterity"] = exp,
            ["flee"] = exp,
        };
        int[] equipment = r.Equipment is { Length: 6 } ? r.Equipment.ToArray() : new int[6];
        int[] magics = new int[PlayerSaveContract.MaxLearnedMagics];
        if (r.Magic is { Length: > 0 })
        {
            int copyCount = Math.Min(r.Magic.Length, magics.Length);
            Array.Copy(r.Magic, magics, copyCount);
        }
        return new BattleRoleSnapshot(
            r.RoleId, r.Level, r.Hp, r.MaxHp, r.Mp, r.MaxMp,
            exp, hidden, equipment, magics, new int[PlayerSaveContract.RoleStatusCount],
            r.CoveredBy, r.AttackStrength, r.MagicStrength, r.Defense, r.Dexterity, r.FleeRate)
        {
            Avatar = Word(r.Avatar, nameof(r.Avatar)),
            BattleSprite = Word(r.BattleSprite, nameof(r.BattleSprite)),
            SpriteNum = Word(r.SpriteNum, nameof(r.SpriteNum)),
            NameWord = Word(r.NameWord, nameof(r.NameWord)),
            AttackAll = Word(r.AttackAll, nameof(r.AttackAll)),
            PoisonResistance = Word(r.PoisonResistance, nameof(r.PoisonResistance)),
            ElementalResistance = Array.AsReadOnly(r.ElementalResistance.Length == 0
                ? new int[5] : r.ElementalResistance.ToArray()),
            WalkFrames = Word(r.WalkFrames, nameof(r.WalkFrames)),
            CooperativeMagic = Word(r.CooperativeMagic, nameof(r.CooperativeMagic)),
        };
    }

    private static RuntimeObjectUnionTable BuildObjectUnionTable(PalEventArchive archive)
    {
        var records = new List<ObjectUnionRecord>();
        if (archive.ObjectRecords is null) return new RuntimeObjectUnionTable(records);
        foreach (var rec in archive.ObjectRecords)
        {
            Require(rec != null, "Null PalWorldObjectRecord in EventArchive");
            var f = rec.Fields;
            ObjectUnionRecord converted = rec.View switch
            {
                "player" => new ObjectUnionRecord(rec.ObjectId, ObjectUnionKind.Player,
                    Player: new PlayerObjectInfo(FieldInt(f, "scriptOnFriendDeath"), FieldInt(f, "scriptOnDying"))),
                "item" => new ObjectUnionRecord(rec.ObjectId, ObjectUnionKind.Item,
                    Item: new ItemObjectInfo(FieldInt(f, "bitmap"), FieldInt(f, "price"),
                        FieldInt(f, "scriptOnUse"), FieldInt(f, "scriptOnEquip"),
                        FieldInt(f, "scriptOnThrow"), FieldInt(f, "scriptDesc"), FieldInt(f, "flags"))),
                "magic" => new ObjectUnionRecord(rec.ObjectId, ObjectUnionKind.Magic,
                    Magic: new MagicObjectInfo(FieldInt(f, "magicId"), FieldInt(f, "scriptOnSuccess"),
                        FieldInt(f, "scriptOnUse"), FieldInt(f, "scriptDesc"), FieldInt(f, "flags"))),
                "enemy" => new ObjectUnionRecord(rec.ObjectId, ObjectUnionKind.Enemy,
                    Enemy: new EnemyObjectInfo(FieldInt(f, "enemyId"), FieldInt(f, "resistanceToSorcery"),
                        FieldInt(f, "scriptOnTurnStart"), FieldInt(f, "scriptOnBattleEnd"), FieldInt(f, "scriptOnReady"))),
                "poison" => new ObjectUnionRecord(rec.ObjectId, ObjectUnionKind.Poison,
                    Poison: new PoisonObjectInfo(FieldInt(f, "poisonLevel"), FieldInt(f, "color"),
                        FieldInt(f, "playerScript"), FieldInt(f, "enemyScript"))),
                _ => new ObjectUnionRecord(rec.ObjectId, ObjectUnionKind.Undetermined),
            };
            records.Add(converted);
        }
        return new RuntimeObjectUnionTable(records);
    }

    private static int FieldInt(Godot.Collections.Dictionary? dict, string key) =>
        dict != null && dict.TryGetValue(key, out var val) && val.VariantType == Variant.Type.Int
            ? (int)val.AsInt64() : 0;

    private static bool IsSha256(string? value) =>
        value != null && value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static void Require([DoesNotReturnIf(false)] bool valid, string diagnostic)
    {
        if (!valid) throw new InvalidDataException(diagnostic);
    }
}
