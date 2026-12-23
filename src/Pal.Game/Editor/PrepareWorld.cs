using Godot;
using Godot.Collections;
using Microsoft.Extensions.Logging;
using Pal.Core.Events;
using Pal.Game.Logging;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Pal.Game.Editor.WorldImportBundle;

namespace Pal.Game.Editor;

// Explicit offline world batch importer. Never referenced by Main or runtime resources.
public partial class PrepareWorld : Node
{
    private string output = "";

    public override void _Ready()
    {
        using var loggingHost = GameLoggingHost.CreateForGodot();
        var logger = loggingHost.LoggerFactory.CreateLogger<PrepareWorld>();
        try
        {
            var args = OS.GetCmdlineUserArgs();
            string? inputArg = null, outputArg = null, eventsArg = null, phase = null;
            for (int i = 0; i < args.Length; i += 2)
            {
                Require(i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal), "invalid world prepare arguments");
                switch (args[i])
                {
                    case "--world-input" when inputArg is null: inputArg = args[i + 1]; break;
                    case "--world-output" when outputArg is null: outputArg = args[i + 1]; break;
                    case "--world-events" when eventsArg is null: eventsArg = args[i + 1]; break;
                    case "--world-phase" when phase is null: phase = args[i + 1]; break;
                    default: throw new InvalidDataException("invalid world prepare arguments");
                }
            }
            Require(inputArg is not null && outputArg is not null && phase is "resources", "invalid world prepare arguments");

            string root = Path.GetFullPath(inputArg!);
            string outputFull = Path.GetFullPath(outputArg!);
            string assets = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ProjectSettings.GlobalizePath("res://Assets")));
            var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            Require(outputFull.Equals(assets, cmp) || outputFull.StartsWith(assets + Path.DirectorySeparatorChar, cmp),
                "native world output must be under project Assets");
            string relative = Path.GetRelativePath(assets, outputFull);
            output = "res://Assets" + (relative == "." ? "" : "/" + relative.Replace('\\', '/'));
            NativeContentDependencies.ValidateUri(output);

            PreparationPathSafety.CheckTreeNoReparse(root);
            PreparationPathSafety.CheckNoReparse(outputFull, allowMissing: true);

            (string IndexText, System.Collections.Generic.Dictionary<string, string> Files, int InstructionCount)? eventsData = null;
            if (eventsArg is not null)
            {
                string eventsFull = Path.GetFullPath(eventsArg);
                PreparationPathSafety.CheckTreeNoReparse(eventsFull);
                eventsData = LoadAndValidateEvents(eventsFull);
            }

            using (var bundle = new WorldImportBundle(root))
            {
                bundle.Validate();
                SaveNativeWorld(bundle, eventsData);
            }
            ProtocolOutput.WriteLine("PAL_PREPARE_WORLD_NATIVE");
            loggingHost.FlushAndDispose();
            // SaveNativeWorld has returned. Drain discarded Godot arrays (including replaced
            // default resource arrays) while their native destructors can still run safely.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GetTree().Quit(0);
        }
        catch (Exception e)
        {
            ProtocolOutput.WriteError("World native import failed: " + e.Message);
            EditorToolLog.ToolFailed(logger, nameof(PrepareWorld), e.Message);
            loggingHost.FlushAndDispose();
            GetTree().Quit(1);
        }
    }

    private static (string IndexText, System.Collections.Generic.Dictionary<string, string> Files, int InstructionCount) LoadAndValidateEvents(string eventsDirectory)
    {
        string indexPath = Path.Combine(eventsDirectory, "index.json");
        Require(File.Exists(indexPath), "missing events/index.json");
        string indexText = ReadUtf8Strict(indexPath);
        using var indexDoc = JsonDocument.Parse(indexText);
        var files = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in indexDoc.RootElement.GetProperty("files").EnumerateArray())
        {
            string? id = file.GetString();
            Require(id is not null && Regex.IsMatch(id, @"^[A-Za-z_][A-Za-z0-9_-]*\z", RegexOptions.CultureInvariant), "invalid event file identifier");
            string filePath = Path.Combine(eventsDirectory, id + ".json");
            Require(File.Exists(filePath), "missing event file: " + id);
            Require(files.TryAdd(id!, ReadUtf8Strict(filePath)), "duplicate event file identifier");
        }
        var parsed = TriggerEventCollection.Parse(indexText, files);
        return (indexText, files, parsed.InstructionCount);
    }

    private static string ReadUtf8Strict(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        return new UTF8Encoding(false, true).GetString(bytes);
    }

    private static string TexturePath(string png)
    {
        if (png.StartsWith("maps/", StringComparison.Ordinal))
        {
            string rest = png[5..];
            int slash = rest.IndexOf('/');
            string mapId = rest[..slash];
            string tail = rest[(slash + 1)..];
            if (tail == "preview.png") return $"Maps/Preview-{mapId}.png";
            if (tail.StartsWith("tiles/", StringComparison.Ordinal)) return $"Tiles/Textures/{mapId}/{tail[6..]}";
        }
        if (png.StartsWith("sprites/", StringComparison.Ordinal))
            return "Sprites/" + png[8..];
        throw new InvalidDataException("unsupported world PNG path: " + png);
    }

    private Texture2D Texture(string png) =>
        ResourceLoader.Load<Texture2D>(output + "/" + TexturePath(png), cacheMode: ResourceLoader.CacheMode.IgnoreDeep)
        ?? throw new InvalidDataException(png + ": Godot Texture2D import missing");

    private T Save<T>(T resource, string relative, bool compress = false) where T : Resource
    {
        string uri = output + "/" + relative;
        string full = ProjectSettings.GlobalizePath(uri);
        Require(!File.Exists(full), "native resource already exists: " + relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        ResourceSaver.SaverFlags flags = compress ? ResourceSaver.SaverFlags.Compress : ResourceSaver.SaverFlags.None;
        Require(ResourceSaver.Save(resource, uri, flags) == Error.Ok, "could not save native resource: " + relative);
        resource.SetPathCache(uri);
        return resource;
    }

    private Godot.Collections.Array<PalFrame> Frames(JsonElement data)
    {
        var frames = new Godot.Collections.Array<PalFrame>();
        foreach (var frame in data.GetProperty("frames").EnumerateArray())
        {
            frames.Add(new PalFrame
            {
                Index = Int(frame, "index"),
                SourceOffset = Int(frame, "sourceOffset"),
                Width = Int(frame, "width"),
                Height = Int(frame, "height"),
                Indices = frame.GetProperty("indices").GetBytesFromBase64(),
                Alpha = frame.GetProperty("alpha").GetBytesFromBase64(),
                Texture = null!,
            });
        }
        return frames;
    }

    private static byte[] PackRgb(JsonElement colors) =>
        colors.EnumerateArray().SelectMany(c => new[] { (byte)Int(c, "r"), (byte)Int(c, "g"), (byte)Int(c, "b") }).ToArray();

    private void SaveNativeWorld(
        WorldImportBundle bundle,
        (string IndexText, System.Collections.Generic.Dictionary<string, string> Files, int InstructionCount)? eventsData)
    {
        var parameters = bundle.Manifest.GetProperty("parameters");
        int defaultPaletteId = Int(parameters, "paletteId");
        string defaultLighting = Text(parameters, "lighting");
        string bundleSha256 = Text(bundle.Manifest, "bundleSha256");

        // 1. Palettes
        var palettes = new System.Collections.Generic.SortedDictionary<int, PalPalette>();
        var paletteUris = new Dictionary<int, string>();
        var nightPaletteUris = new Dictionary<int, string>();
        foreach (var (pid, pal) in bundle.Palettes)
        {
            string rel = $"Palettes/Palette-{pid}.tres";
            var res = Save(new PalPalette
            {
                PaletteId = pid,
                Lighting = Text(pal, "lighting"),
                SelectedLighting = Text(pal, "selectedLighting"),
                Source = PreparationJsonMetadata.FromJson(pal.GetProperty("source")),
                Rgb = PackRgb(pal.GetProperty("colors")),
            }, rel);
            palettes.Add(pid, res);
            paletteUris[pid] = output + "/" + rel;

            if (pal.GetProperty("hasNightColors").GetBoolean())
            {
                string nightRel = $"Palettes/Palette-{pid}-night.tres";
                Save(new PalPalette
                {
                    PaletteId = pid,
                    Lighting = "night",
                    SelectedLighting = "night",
                    Source = PreparationJsonMetadata.FromJson(pal.GetProperty("source")),
                    Rgb = PackRgb(pal.GetProperty("nightColors")),
                }, nightRel);
                nightPaletteUris[pid] = output + "/" + nightRel;
            }
        }
        PalPalette defaultPalette = palettes[defaultPaletteId];

        // 2. Maps + Tiles (deduplicated, compressed binary .res, zero legacy PNG/.ctex dependencies)
        var nativeMaps = new System.Collections.Generic.SortedDictionary<int, PalMap>();
        var mapRecords = new Godot.Collections.Array<PalWorldMapRecord>();
        foreach (var (mapId, (mapEl, tilesEl, previewPng)) in bundle.Maps)
        {
            string tilesRel = $"Tiles/Tiles-{mapId}.res";
            var tiles = Save(new PalTiles
            {
                MapId = mapId,
                Source = PreparationJsonMetadata.FromJson(tilesEl.GetProperty("source")),
                Frames = Frames(tilesEl),
            }, tilesRel, compress: true);

            var cells = mapEl.GetProperty("cells").EnumerateArray().ToArray();
            string mapRel = $"Maps/Map-{mapId}.res";
            var nativeMap = Save(new PalMap
            {
                MapId = mapId,
                Width = Int(mapEl, "width"),
                Height = Int(mapEl, "height"),
                HalfRows = Int(mapEl, "halfRows"),
                DecodedByteLength = Int(mapEl, "decodedByteLength"),
                CellOrder = Text(mapEl, "cellOrder"),
                Source = PreparationJsonMetadata.FromJson(mapEl.GetProperty("source")),
                Coordinates = mapEl.TryGetProperty("coordinates", out var coords) && coords.ValueKind == JsonValueKind.Object ? PreparationJsonMetadata.FromJson(coords) : new Dictionary(),
                PreviewMetadata = previewPng is not null ? PreparationJsonMetadata.FromJson(mapEl.GetProperty("preview")) : new Dictionary(),
                Preview = null!,
                Tiles = tiles,
                RawCells = cells.Select(c => (long)c.GetProperty("raw").GetUInt32()).ToArray(),
                BottomFrames = cells.Select(c => Int(c, "bottomFrame")).ToArray(),
                TopFrames = cells.Select(c => c.GetProperty("topFrame").ValueKind == JsonValueKind.Null ? -1 : Int(c, "topFrame")).ToArray(),
                BottomHeights = cells.Select(c => Int(c, "bottomHeight")).ToArray(),
                TopHeights = cells.Select(c => Int(c, "topHeight")).ToArray(),
                Blocked = cells.Select(c => (byte)(c.GetProperty("blocked").GetBoolean() ? 1 : 0)).ToArray(),
            }, mapRel, compress: true);
            nativeMaps.Add(mapId, nativeMap);
            mapRecords.Add(new PalWorldMapRecord
            {
                MapId = mapId,
                MapResourceUri = output + "/" + mapRel,
                TilesResourceUri = output + "/" + tilesRel,
                HasPreview = false,
            });
        }

        // 3. Sprites (deduplicated, compressed binary .res)
        var nativeSprites = new System.Collections.Generic.SortedDictionary<int, PalSprite>();
        var spriteUris = new Dictionary<int, string>();
        foreach (var (spriteId, spriteEl) in bundle.Sprites)
        {
            string rel = $"Sprites/Sprite-{spriteId}.res";
            var sprite = Save(new PalSprite
            {
                SpriteId = spriteId,
                DecodedByteLength = Int(spriteEl, "decodedByteLength"),
                FrameCount = Int(spriteEl, "frameCount"),
                Source = PreparationJsonMetadata.FromJson(spriteEl.GetProperty("source")),
                Frames = Frames(spriteEl),
            }, rel, compress: true);
            nativeSprites.Add(spriteId, sprite);
            spriteUris[spriteId] = output + "/" + rel;
        }

        // 4. GlobalEventObjects.res
        var rawEventObjects = bundle.EventObjects.GetProperty("records").EnumerateArray().ToArray();
        var globalObjects = new PalGlobalEventObject[rawEventObjects.Length];
        for (int i = 0; i < rawEventObjects.Length; i++)
        {
            var r = rawEventObjects[i];
            globalObjects[i] = new PalGlobalEventObject
            {
                OwnerId = i + 1,
                VanishTime = Int(r, "vanishTime"),
                X = Int(r, "x"),
                Y = Int(r, "y"),
                Layer = Int(r, "layer"),
                TriggerEntry = Int(r, "triggerScript"),
                AutoEntry = Int(r, "autoScript"),
                State = Int(r, "state"),
                TriggerMode = Int(r, "triggerMode"),
                SpriteId = Int(r, "spriteNum"),
                SpriteFrames = Int(r, "spriteFrames"),
                Direction = Int(r, "direction"),
                CurrentFrame = Int(r, "currentFrameNum"),
                ScriptIdleFrameCount = Int(r, "scriptIdleFrame"),
                SpritePtrOffset = Int(r, "spritePtrOffset"),
                AutoSpriteFrames = Int(r, "spriteFramesAuto"),
                AutoIdleFrameCount = Int(r, "scriptIdleFrameCountAuto"),
            };
        }
        Save(new PalGlobalEventObjects
        {
            FormatVersion = 1,
            SourceIdentity = bundleSha256,
            Objects = globalObjects,
        }, "GlobalEventObjects.res", compress: true);

        // 5. EventArchive.res
        var eventArchive = new PalEventArchive
        {
            FormatVersion = 1,
            SourceIdentity = bundleSha256,
            InstructionCount = eventsData?.InstructionCount ?? 0,
            IndexText = eventsData?.IndexText ?? "",
        };
        if (eventsData is not null)
        {
            foreach (string key in eventsData.Value.Files.Keys.Order(StringComparer.Ordinal))
                eventArchive.EventFiles[key] = eventsData.Value.Files[key];
        }
        foreach (var entry in bundle.ObjectScripts.GetProperty("entries").EnumerateArray())
        {
            eventArchive.ObjectScripts.Add(new PalObjectScriptEntry
            {
                Id = Text(entry, "id"),
                ObjectId = Int(entry.GetProperty("owner"), "id"),
                View = Text(entry, "view"),
                Slot = Text(entry, "slot"),
                Kind = Text(entry, "kind"),
                SourceAddress = Int(entry, "sourceAddress"),
                Target = entry.GetProperty("target").ValueKind == JsonValueKind.Null ? "" : Text(entry, "target"),
            });
        }
        int objectIndex = 0;
        foreach (var rec in bundle.Objects.GetProperty("records").EnumerateArray())
        {
            eventArchive.ObjectRecords.Add(new PalWorldObjectRecord
            {
                ObjectId = objectIndex++,
                View = Text(rec, "view"),
                Fields = PreparationJsonMetadata.FromJson(rec),
            });
        }
        Save(eventArchive, "EventArchive.res", compress: true);

        // 6. Selected Scene-{id}.tres (NO .tscn files!)
        var archiveSources = new Godot.Collections.Array<Dictionary>();
        foreach (var src in bundle.Manifest.GetProperty("sources").EnumerateArray())
            archiveSources.Add(PreparationJsonMetadata.FromJson(src));

        var partyRoleRows = bundle.WorldScenes.GetProperty("partyRoleSprites").EnumerateArray().ToArray();
        var partyRoleSpriteIds = partyRoleRows.Select(r => Int(r, "wSpriteNum")).ToArray();
        var partyRoleWalkFrames = partyRoleRows.Select(r => Int(r, "walkFrames")).ToArray();
        var partyRoleNameWords = partyRoleRows.Select(r => Int(r, "nameWord")).ToArray();
        var followerSpriteIds = bundle.WorldScenes.GetProperty("followerSprites").EnumerateArray().Select(r => Int(r, "wSpriteNum")).ToArray();

        var sceneRecords = new Godot.Collections.Array<PalWorldSceneRecord>();
        foreach (var row in bundle.WorldScenes.GetProperty("scenes").EnumerateArray())
        {
            int sceneId = Int(row, "sceneId");
            int mapId = Int(row, "mapId");
            int onEnter = Int(row, "wScriptOnEnter");
            int onTeleport = Int(row, "wScriptOnTeleport");
            int start = Int(row, "wEventObjectIndex");
            int end = Int(row, "nextEventObjectIndex");
            bool selected = row.GetProperty("selected").GetBoolean();
            int[] sceneSpriteIds = row.GetProperty("spriteIds").EnumerateArray().Select(x => x.GetInt32()).ToArray();
            string sceneUri = "";

            if (selected)
            {
                string sceneRel = $"Scenes/Scene-{sceneId}.res";
                sceneUri = output + "/" + sceneRel;
                var sceneData = new PalSceneData
                {
                    SceneId = sceneId,
                    MapId = mapId,
                    WScriptOnEnter = onEnter,
                    WScriptOnTeleport = onTeleport,
                    WEventObjectIndex = start,
                    NextEventObjectIndex = end,
                    BundleSha256 = bundleSha256,
                    SpriteIds = sceneSpriteIds,
                    Map = mapId > 0 ? nativeMaps[mapId] : null!,
                    Palette = defaultPalette,
                };
                foreach (var src in archiveSources) sceneData.ArchiveSources.Add(src);
                foreach (int sid in sceneSpriteIds) sceneData.Sprites.Add(nativeSprites[sid]);
                foreach (var role in partyRoleRows)
                {
                    int sid = Int(role, "wSpriteNum");
                    sceneData.DefaultParty.Add(new PalPartyMember
                    {
                        RoleId = Int(role, "roleId"),
                        WSpriteNum = sid,
                        Sprite = sid != 0 && nativeSprites.TryGetValue(sid, out var sp) ? sp : null!,
                    });
                }
                for (int idx = start; idx < end; idx++)
                {
                    var obj = globalObjects[idx];
                    int count = obj.SpriteFrames;
                    int current = obj.CurrentFrame;
                    int initialFrame = obj.SpriteId == 0 ? -1
                        : obj.Direction * count + (count == 3 ? current switch { 2 => 0, 3 => 2, _ => current } : current);
                    sceneData.Objects.Add(new PalSceneObject
                    {
                        Id = obj.OwnerId,
                        SVanishTime = obj.VanishTime,
                        X = obj.X,
                        Y = obj.Y,
                        SLayer = obj.Layer,
                        WTriggerScript = obj.TriggerEntry,
                        WAutoScript = obj.AutoEntry,
                        SState = obj.State,
                        WTriggerMode = obj.TriggerMode,
                        WSpriteNum = obj.SpriteId,
                        NSpriteFrames = obj.SpriteFrames,
                        WDirection = obj.Direction,
                        WCurrentFrameNum = obj.CurrentFrame,
                        NScriptIdleFrame = obj.ScriptIdleFrameCount,
                        WSpritePtrOffset = obj.SpritePtrOffset,
                        NSpriteFramesAuto = obj.AutoSpriteFrames,
                        WScriptIdleFrameCountAuto = obj.AutoIdleFrameCount,
                        InitialFrameIndex = initialFrame,
                        InitiallyVisible = obj.SpriteId != 0 && obj.State > 0 && obj.VanishTime <= 0,
                        Sprite = obj.SpriteId != 0 ? nativeSprites[obj.SpriteId] : null!,
                    });
                }
                Save(sceneData, sceneRel, compress: true);
            }

            sceneRecords.Add(new PalWorldSceneRecord
            {
                SceneId = sceneId,
                MapId = mapId,
                WScriptOnEnter = onEnter,
                WScriptOnTeleport = onTeleport,
                WEventObjectIndex = start,
                NextEventObjectIndex = end,
                Selected = selected,
                SpriteIds = sceneSpriteIds,
                SceneResourceUri = sceneUri,
            });
        }

        // 7. WorldManifest.tres (written LAST as completion marker)
        var initialState = bundle.NewGameBaseline.GetProperty("initialState");
        var baseline = new PalWorldNewGameBaseline
        {
            FormatVersion = 1,
            SceneId = Int(initialState, "sceneId"),
            EnteringScene = initialState.GetProperty("enteringScene").GetBoolean(),
            ViewportX = Int(initialState, "viewportX"),
            ViewportY = Int(initialState, "viewportY"),
            PartyOffsetX = Int(initialState, "partyOffsetX"),
            PartyOffsetY = Int(initialState, "partyOffsetY"),
            Layer = Int(initialState, "layer"),
            PartyDirection = Int(initialState, "partyDirection"),
            Cash = Int(initialState, "cash"),
            MusicId = Int(initialState, "musicId"),
            PaletteId = Int(initialState, "paletteId"),
            NightPalette = initialState.GetProperty("nightPalette").GetBoolean(),
            CollectValue = Int(initialState, "collectValue"),
            ChaseRange = Int(initialState, "chaseRange"),
            ChaseSpeedChangeCycles = Int(initialState, "chaseSpeedChangeCycles"),
            BattleMusicId = Int(initialState, "battleMusicId"),
            BattleFieldId = Int(initialState, "battleFieldId"),
            ScreenWave = Int(initialState, "screenWave"),
            MaxPartyMemberIndex = Int(initialState, "maxPartyMemberIndex"),
            PartyRoleIds = initialState.GetProperty("partyRoleIds").EnumerateArray().Select(x => x.GetInt32()).ToArray(),
            FollowerCount = Int(initialState, "followerCount"),
            Followers = initialState.GetProperty("followers").EnumerateArray().Select(x => x.GetInt32()).ToArray(),
        };
        foreach (var r in bundle.NewGameBaseline.GetProperty("roles").EnumerateArray())
        {
            baseline.Roles.Add(new PalWorldRoleBaseline
            {
                RoleId = Int(r, "roleId"),
                Avatar = Int(r, "avatar"),
                BattleSprite = Int(r, "battleSprite"),
                SpriteNum = Int(r, "spriteNum"),
                NameWord = Int(r, "nameWord"),
                AttackAll = Int(r, "attackAll"),
                Level = Int(r, "level"),
                MaxHp = Int(r, "maxHp"),
                MaxMp = Int(r, "maxMp"),
                Hp = Int(r, "hp"),
                Mp = Int(r, "mp"),
                Equipment = r.GetProperty("equipment").EnumerateArray().Select(x => x.GetInt32()).ToArray(),
                AttackStrength = Int(r, "attackStrength"),
                MagicStrength = Int(r, "magicStrength"),
                Defense = Int(r, "defense"),
                Dexterity = Int(r, "dexterity"),
                FleeRate = Int(r, "fleeRate"),
                PoisonResistance = Int(r, "poisonResistance"),
                ElementalResistance = r.GetProperty("elementalResistance").EnumerateArray().Select(x => x.GetInt32()).ToArray(),
                CoveredBy = Int(r, "coveredBy"),
                Magic = r.GetProperty("magic").EnumerateArray().Select(x => x.GetInt32()).ToArray(),
                WalkFrames = Int(r, "walkFrames"),
                CooperativeMagic = Int(r, "cooperativeMagic"),
            });
        }

        var manifest = new PalWorldManifest
        {
            FormatVersion = 1,
            BundleSha256 = bundleSha256,
            ScenesSelection = Text(parameters, "scenes"),
            TotalSceneCount = Int(bundle.WorldScenes, "totalSceneCount"),
            SelectedSceneIds = bundle.WorldScenes.GetProperty("selectedSceneIds").EnumerateArray().Select(x => x.GetInt32()).ToArray(),
            DefaultPaletteId = defaultPaletteId,
            DefaultLighting = defaultLighting,
            Scenes = sceneRecords,
            Maps = mapRecords,
            SpriteUris = spriteUris,
            PaletteUris = paletteUris,
            NightPaletteUris = nightPaletteUris,
            PartyRoleSpriteIds = partyRoleSpriteIds,
            PartyRoleWalkFrames = partyRoleWalkFrames,
            PartyRoleNameWords = partyRoleNameWords,
            FollowerSpriteIds = followerSpriteIds,
            GlobalEventObjectsUri = output + "/GlobalEventObjects.res",
            EventArchiveUri = output + "/EventArchive.res",
            NewGameBaseline = baseline,
            ArchiveSources = archiveSources,
        };
        Save(manifest, "WorldManifest.tres");
    }
}
