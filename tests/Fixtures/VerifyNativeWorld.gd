extends SceneTree

# Independent expectations for SyntheticWorldBundle.cs through ResourceLoader only.
func _initialize() -> void:
    var args := OS.get_cmdline_user_args()
    if args.size() != 2 or args[0] != "--native-root":
        fail("expected --native-root")
        return
    var root := args[1]
    var manifest = load(root + "/WorldManifest.tres")
    if manifest == null:
        fail("WorldManifest.tres missing")
        return
    if manifest.get("FormatVersion") != 1 or manifest.get("TotalSceneCount") != 3:
        fail("manifest version or scene count mismatch")
        return
    if manifest.get("BundleSha256").length() != 64:
        fail("manifest BundleSha256 missing")
        return
    var selected_ids = manifest.get("SelectedSceneIds")
    if selected_ids != PackedInt32Array([1, 2, 3]):
        fail("manifest SelectedSceneIds mismatch")
        return
    var scenes = manifest.get("Scenes")
    if scenes.size() != 3:
        fail("manifest Scenes count mismatch")
        return
    var maps = manifest.get("Maps")
    if maps.size() != 2:
        fail("manifest Maps deduplication mismatch")
        return
    if manifest.get("SpriteUris").size() != 11:
        fail("manifest SpriteUris count mismatch")
        return
    if manifest.get("PaletteUris").size() != 2 or manifest.get("NightPaletteUris").size() != 1:
        fail("manifest PaletteUris/NightPaletteUris count mismatch")
        return
    if manifest.get("PartyRoleSpriteIds") != PackedInt32Array([1, 2, 3, 4, 5, 6]):
        fail("manifest PartyRoleSpriteIds mismatch")
        return
    if manifest.get("FollowerSpriteIds") != PackedInt32Array([20, 21]):
        fail("manifest FollowerSpriteIds mismatch")
        return

    # Verify NewGameBaseline
    var baseline = manifest.get("NewGameBaseline")
    if baseline == null or baseline.get("SceneId") != 1 or not baseline.get("EnteringScene"):
        fail("NewGameBaseline initial state mismatch")
        return
    if baseline.get("PartyOffsetX") != 160 or baseline.get("PartyOffsetY") != 112 or baseline.get("ChaseRange") != 1:
        fail("NewGameBaseline party offset / chaseRange mismatch")
        return
    var roles = baseline.get("Roles")
    if roles.size() != 6 or roles[0].get("SpriteNum") != 1 or roles[5].get("Level") != 6:
        fail("NewGameBaseline roles mismatch")
        return

    # Verify all 3 scenes load as PalSceneData and scenes 1 and 2 share the same map.
    var scene1 = load(scenes[0].get("SceneResourceUri"))
    var scene2 = load(scenes[1].get("SceneResourceUri"))
    var scene3 = load(scenes[2].get("SceneResourceUri"))
    if scene1 == null or scene2 == null or scene3 == null:
        fail("Scene-{id}.tres missing")
        return
    if scene1.get("SceneId") != 1 or scene1.get("MapId") != 1 or scene1.get("WScriptOnEnter") != 1 or scene1.get("WScriptOnTeleport") != 2:
        fail("Scene 1 metadata mismatch")
        return
    if scene2.get("SceneId") != 2 or scene2.get("MapId") != 1 or scene2.get("WScriptOnEnter") != 3:
        fail("Scene 2 metadata mismatch")
        return
    if scene3.get("SceneId") != 3 or scene3.get("MapId") != 2 or scene3.get("WScriptOnTeleport") != 4:
        fail("Scene 3 metadata mismatch")
        return
    var map1 = scene1.get("Map")
    var map2 = scene3.get("Map")
    if map1 == null or map2 == null or scene2.get("Map") == null:
        fail("Scene map resource missing")
        return
    if map1 != scene2.get("Map") or map1.resource_path != scene2.get("Map").resource_path:
        fail("Scene 1 and Scene 2 did not share deduplicated Map-1.res")
        return
    if map1.resource_path == map2.resource_path:
        fail("Scene 3 must reference distinct Map-2.res")
        return

    # Hand-counted [y,x,h] offsets; all other cells, including opposite halves and transposes, are zero.
    if not verify_compact_map(map1, 1, {0: 0x03022500, 134: 0x07012401, 16383: 0x83022500}):
        return
    # [3,1,1] and [5,7,1]; opposite halves 386/654 and transposes 135/907 must stay empty.
    if not verify_compact_map(map2, 2, {387: 0x02020900, 655: 0x00000C01}):
        return

    # Verify authoritative indexed tile frame (zero legacy PNG/.ctex, ADR-0011)
    var tile_frame = map1.get("Tiles").get("Frames")[0]
    if tile_frame == null or tile_frame.get("Width") != 2 or tile_frame.get("Height") != 2:
        fail("Map 1 tile frame dimensions mismatch")
        return
    if tile_frame.get("Indices") != PackedByteArray([0, 1, 0, 2]) or tile_frame.get("Alpha") != PackedByteArray([255, 255, 0, 255]):
        fail("Map 1 tile Indices/Alpha mismatch")
        return
    if tile_frame.get("Texture") != null:
        fail("Map 1 tile legacy Texture must be null")
        return

    # Verify night palette resource
    var night_pal = load(manifest.get("NightPaletteUris")[0])
    if night_pal == null or night_pal.get("SelectedLighting") != "night" or night_pal.get("Rgb").size() != 768:
        fail("Night palette resource mismatch")
        return

    # Verify GlobalEventObjects.tres
    var globals = load(manifest.get("GlobalEventObjectsUri"))
    if globals == null or globals.get("Objects").size() != 4:
        fail("GlobalEventObjects.tres mismatch")
        return
    if globals.get("Objects")[0].get("OwnerId") != 1 or globals.get("Objects")[0].get("X") != 160 or globals.get("Objects")[3].get("VanishTime") != -3:
        fail("GlobalEventObjects record fields mismatch")
        return

    # Verify EventArchive.tres
    var archive = load(manifest.get("EventArchiveUri"))
    if archive == null or archive.get("FormatVersion") != 1:
        fail("EventArchive.tres missing")
        return
    if archive.get("ObjectScripts").size() != 3 or archive.get("ObjectRecords").size() != 6:
        fail("EventArchive object scripts/records count mismatch")
        return
    if archive.get("InstructionCount") != 5 or archive.get("IndexText") == "" or not archive.get("EventFiles").has("world"):
        fail("EventArchive native events payload mismatch")
        return

    # Verify PalMapScene can be instantiated directly in code without .tscn
    var map_scene_script = load("res://Scripts/Resources/PalMapScene.cs")
    if map_scene_script == null:
        fail("PalMapScene.cs missing")
        return
    for s in [scene1, scene2, scene3]:
        var node = map_scene_script.new()
        node.set("Data", s)
        if node.get("Data") != s:
            node.free()
            fail("PalMapScene Data assignment failed")
            return
        node.free()

    print("PAL_WORLD_VERIFIED")
    quit(0)

func verify_compact_map(native_map: Resource, map_id: int, nonzero_cells: Dictionary) -> bool:
    if native_map.get("MapId") != map_id:
        fail("Expected map %d" % map_id)
        return false
    var raw_cells = native_map.get("RawCells")
    if not (raw_cells is PackedInt32Array) or raw_cells.size() != 16384:
        fail("Map %d must store 16384 packed 32-bit cells" % map_id)
        return false
    for index in range(16384):
        var actual: int = raw_cells[index] & 0xFFFFFFFF
        var expected: int = nonzero_cells.get(index, 0)
        if actual != expected:
            fail("Map %d cell %d: expected 0x%08X, got 0x%08X" % [map_id, index, expected, actual])
            return false
    for removed in ["BottomFrames", "TopFrames", "BottomHeights", "TopHeights", "Blocked"]:
        if removed in native_map:
            fail("Map %d still exports redundant array: %s" % [map_id, removed])
            return false
    return true

func fail(message: String) -> void:
    push_error(message)
    quit(1)
