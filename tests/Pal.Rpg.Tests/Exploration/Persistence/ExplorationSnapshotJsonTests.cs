using System.Text;
using Pal.Rpg.Exploration.Persistence;
using Xunit;

namespace Pal.Rpg.Tests.Exploration.Persistence;

public sealed class ExplorationSnapshotJsonTests
{
    private static StoryProgressSchema CreateStorySchema()
        => StoryProgressSchema.Create(
        [
            StoryProgressKeyDefinition.Bool(new StoryProgressKey("ch1.met_elder"), defaultValue: false),
            StoryProgressKeyDefinition.Bool(new StoryProgressKey("ch1.bridge_open"), defaultValue: true),
            StoryProgressKeyDefinition.Int32(new StoryProgressKey("ch1.stage"), defaultValue: 0, minValue: 0, maxValue: 10),
            StoryProgressKeyDefinition.Int32(new StoryProgressKey("global.reputation"), defaultValue: 50, minValue: -100, maxValue: 100),
        ]);

    private static SceneObjectFieldSchema CreateSceneFieldSchema()
        => SceneObjectFieldSchema.Create(
        [
            SceneObjectFieldDefinition.Bool(new SceneObjectFieldKey("PuzzleLit")),
            SceneObjectFieldDefinition.Int32(new SceneObjectFieldKey("DialPosition"), minValue: 0, maxValue: 3),
        ]);

    [Fact]
    public void SnapshotAndJson_RoundTripsDeterministicallyAndIdenticalAcrossDifferentMutationOrders()
    {
        StoryProgressSchema storySchema = CreateStorySchema();
        SceneObjectFieldSchema fieldSchema = CreateSceneFieldSchema();

        var sceneA = new SceneId("scene.village_a");
        var sceneB = new SceneId("scene.dungeon_b");
        var spawn = new ExplorationPlayerSpawn(12.5, -0.0, -4.25, ExplorationFacing.SouthEast, "inn_door");

        // Store pair 1: mutate in order A
        var story1 = new StoryProgressStore(storySchema);
        Assert.True(story1.SetInt32(new StoryProgressKey("global.reputation"), -25).IsSuccess);
        Assert.True(story1.SetBool(new StoryProgressKey("ch1.met_elder"), true).IsSuccess);
        Assert.True(story1.SetInt32(new StoryProgressKey("ch1.stage"), 4).IsSuccess);
        // Writing back to default removes from dirty set.
        Assert.True(story1.SetBool(new StoryProgressKey("ch1.bridge_open"), false).IsSuccess);
        Assert.True(story1.SetBool(new StoryProgressKey("ch1.bridge_open"), true).IsSuccess);

        var objects1 = new SceneObjectStateStore(fieldSchema);
        var bDoor = new ScenePlacementId(sceneB, new PlacementId("door_iron_01"));
        var aChest2 = new ScenePlacementId(sceneA, new PlacementId("chest_02"));
        var aChest1 = new ScenePlacementId(sceneA, new PlacementId("chest_01"));
        Assert.True(objects1.SetInt32(bDoor, new SceneObjectFieldKey("DialPosition"), 2).IsSuccess);
        Assert.True(objects1.SetBool(bDoor, SceneObjectStandardFields.IsUnlocked, true).IsSuccess);
        Assert.True(objects1.SetBool(aChest2, SceneObjectStandardFields.IsOpened, true).IsSuccess);
        Assert.True(objects1.SetBool(aChest1, new SceneObjectFieldKey("PuzzleLit"), true).IsSuccess);
        Assert.True(objects1.SetInt32(aChest1, SceneObjectStandardFields.StatePhase, 3).IsSuccess);

        // Store pair 2: mutate identical logical state in reverse order
        var story2 = new StoryProgressStore(storySchema);
        Assert.True(story2.SetInt32(new StoryProgressKey("ch1.stage"), 4).IsSuccess);
        Assert.True(story2.SetBool(new StoryProgressKey("ch1.met_elder"), true).IsSuccess);
        Assert.True(story2.SetInt32(new StoryProgressKey("global.reputation"), -25).IsSuccess);

        var objects2 = new SceneObjectStateStore(fieldSchema);
        Assert.True(objects2.SetInt32(aChest1, SceneObjectStandardFields.StatePhase, 3).IsSuccess);
        Assert.True(objects2.SetBool(aChest1, new SceneObjectFieldKey("PuzzleLit"), true).IsSuccess);
        Assert.True(objects2.SetBool(aChest2, SceneObjectStandardFields.IsOpened, true).IsSuccess);
        Assert.True(objects2.SetBool(bDoor, SceneObjectStandardFields.IsUnlocked, true).IsSuccess);
        Assert.True(objects2.SetInt32(bDoor, new SceneObjectFieldKey("DialPosition"), 2).IsSuccess);

        ExplorationSnapshot snap1 = ExplorationSnapshot.Capture(sceneA, spawn, story1, objects1);
        ExplorationSnapshot snap2 = ExplorationSnapshot.Capture(sceneA, new ExplorationPlayerSpawn(12.5, 0.0, -4.25, ExplorationFacing.SouthEast, "inn_door"), story2, objects2);

        string json1A = ExplorationSnapshotJson.Encode(snap1);
        string json1B = ExplorationSnapshotJson.Encode(snap1);
        string json2 = ExplorationSnapshotJson.Encode(snap2);
        byte[] bytes1 = ExplorationSnapshotJson.EncodeToUtf8(snap1);
        byte[] bytes2 = ExplorationSnapshotJson.EncodeToUtf8(snap2);

        // Repeated encodings and different mutation orders are byte-for-byte identical.
        Assert.Equal(json1A, json1B);
        Assert.Equal(json1A, json2);
        Assert.Equal(bytes1, bytes2);
        Assert.Equal(Encoding.UTF8.GetBytes(json1A), bytes1);

        // Round-trip decode produces exact matching immutable snapshot.
        ExplorationSnapshotDecodeResult decodedResult = ExplorationSnapshotJson.TryDecode(json1A, storySchema, fieldSchema);
        Assert.True(decodedResult.IsSuccess);
        Assert.Empty(decodedResult.Diagnostics);
        ExplorationSnapshot decoded = Assert.IsType<ExplorationSnapshot>(decodedResult.Snapshot);

        Assert.Equal(ExplorationSnapshot.CurrentFormatVersion, decoded.FormatVersion);
        Assert.Equal(sceneA, decoded.CurrentSceneId);
        Assert.Equal(new ExplorationPlayerSpawn(12.5, 0.0, -4.25, ExplorationFacing.SouthEast, "inn_door"), decoded.PlayerSpawn);

        // Story progress sorted by Ordinal key order.
        Assert.Equal(
            [
                new StoryProgressEntry(new StoryProgressKey("ch1.met_elder"), PersistenceValue.FromBool(true)),
                new StoryProgressEntry(new StoryProgressKey("ch1.stage"), PersistenceValue.FromInt32(4)),
                new StoryProgressEntry(new StoryProgressKey("global.reputation"), PersistenceValue.FromInt32(-25)),
            ],
            decoded.StoryProgressEntries);

        // Scene object patches sorted by (SceneId, PlacementId) and fields sorted by FieldKey.
        Assert.Equal(3, decoded.SceneObjectPatches.Count);
        Assert.Equal(bDoor, decoded.SceneObjectPatches[0].PlacementId);
        Assert.Equal(aChest1, decoded.SceneObjectPatches[1].PlacementId);
        Assert.Equal(aChest2, decoded.SceneObjectPatches[2].PlacementId);

        Assert.Equal(
            [
                new SceneObjectFieldEntry(new SceneObjectFieldKey("DialPosition"), PersistenceValue.FromInt32(2)),
                new SceneObjectFieldEntry(SceneObjectStandardFields.IsUnlocked, PersistenceValue.FromBool(true)),
            ],
            decoded.SceneObjectPatches[0].Fields);

        // Re-encoding decoded snapshot produces identical JSON.
        Assert.Equal(json1A, ExplorationSnapshotJson.Encode(decoded));

        // Collections are truly immutable.
        Assert.False(decoded.StoryProgressEntries is List<StoryProgressEntry>);
        Assert.Throws<NotSupportedException>(() => ((IList<StoryProgressEntry>)decoded.StoryProgressEntries).Clear());
        Assert.False(decoded.SceneObjectPatches is List<SceneObjectStatePatch>);
        Assert.Throws<NotSupportedException>(() => ((IList<SceneObjectStatePatch>)decoded.SceneObjectPatches).Clear());
    }

    [Theory]
    [InlineData(null, ExplorationSnapshotJsonErrorCode.EmptyInput)]
    [InlineData("", ExplorationSnapshotJsonErrorCode.EmptyInput)]
    [InlineData("   ", ExplorationSnapshotJsonErrorCode.EmptyInput)]
    [InlineData("{not-json", ExplorationSnapshotJsonErrorCode.MalformedJson)]
    [InlineData("[]", ExplorationSnapshotJsonErrorCode.InvalidRootType)]
    [InlineData("{\"formatVersion\":1,}", ExplorationSnapshotJsonErrorCode.MalformedJson)]
    [InlineData("{\"formatVersion\":0,\"currentSceneId\":\"s\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.UnsupportedFormatVersion)]
    [InlineData("{\"formatVersion\":2,\"currentSceneId\":\"s\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.UnsupportedFormatVersion)]
    [InlineData("{\"formatVersion\":99,\"futureField\":true}", ExplorationSnapshotJsonErrorCode.UnsupportedFormatVersion)]
    [InlineData("{\"formatVersion\":\"1\",\"currentSceneId\":\"s\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.InvalidFieldType)]
    [InlineData("{\"currentSceneId\":\"s\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.MissingRequiredField)]
    public void TryDecode_RejectsMalformedJsonAndInvalidFormatVersions_FailClosed(
        string? rawJson,
        ExplorationSnapshotJsonErrorCode expectedCode)
    {
        ExplorationSnapshotDecodeResult result = ExplorationSnapshotJson.TryDecode(
            rawJson,
            CreateStorySchema(),
            CreateSceneFieldSchema());

        Assert.True(result.IsFailure);
        Assert.Null(result.Snapshot);
        Assert.Contains(result.Diagnostics, d => d.Code == expectedCode);
    }

    [Theory]
    [InlineData("{\"formatVersion\":1,\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.DuplicateJsonKey)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"x\":1,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.DuplicateJsonKey)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{\"ch1.met_elder\":true,\"ch1.met_elder\":false},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.DuplicateJsonKey)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[{\"sceneId\":\"scene.a\",\"placementId\":\"chest_1\",\"fields\":{\"IsOpened\":true,\"IsOpened\":false}}]}", ExplorationSnapshotJsonErrorCode.DuplicateJsonKey)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[{\"sceneId\":\"scene.a\",\"placementId\":\"chest_1\",\"fields\":{\"IsOpened\":true}},{\"sceneId\":\"scene.a\",\"placementId\":\"chest_1\",\"fields\":{\"IsUnlocked\":true}}]}", ExplorationSnapshotJsonErrorCode.DuplicatePlacementId)]
    public void TryDecode_RejectsDuplicateKeysAndDuplicatePlacements_FailClosed(
        string rawJson,
        ExplorationSnapshotJsonErrorCode expectedCode)
    {
        ExplorationSnapshotDecodeResult result = ExplorationSnapshotJson.TryDecode(
            rawJson,
            CreateStorySchema(),
            CreateSceneFieldSchema());

        Assert.True(result.IsFailure);
        Assert.Null(result.Snapshot);
        Assert.Contains(result.Diagnostics, d => d.Code == expectedCode);
    }

    [Theory]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{\"unknown.flag\":true},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.UnknownSchemaKey)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{\"ch1.met_elder\":1},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.SchemaTypeMismatch)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{\"ch1.stage\":true},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.SchemaTypeMismatch)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{\"ch1.stage\":1.5},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.SchemaTypeMismatch)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{\"ch1.stage\":11},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.ValueOutOfRange)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{\"ch1.stage\":-1},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.ValueOutOfRange)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[{\"sceneId\":\"scene.a\",\"placementId\":\"door_1\",\"fields\":{\"UnknownField\":true}}]}", ExplorationSnapshotJsonErrorCode.UnknownSchemaKey)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[{\"sceneId\":\"scene.a\",\"placementId\":\"door_1\",\"fields\":{\"IsOpened\":1}}]}", ExplorationSnapshotJsonErrorCode.SchemaTypeMismatch)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[{\"sceneId\":\"scene.a\",\"placementId\":\"door_1\",\"fields\":{\"DialPosition\":4}}]}", ExplorationSnapshotJsonErrorCode.ValueOutOfRange)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[{\"sceneId\":\"scene.a\",\"placementId\":\"door_1\",\"fields\":{}}]}", ExplorationSnapshotJsonErrorCode.EmptyPatch)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"DiagonalInvalid\"},\"storyProgress\":{},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.InvalidValue)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"extraField\":123,\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.UnknownJsonField)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"  \",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.InvalidValue)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{\"ch1.stage\":2147483648},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.SchemaTypeMismatch)]
    [InlineData("{\"formatVersion\":1,\"currentSceneId\":\"scene.a\",\"playerSpawn\":{\"x\":0,\"y\":0,\"z\":0,\"facing\":\"South\"},\"storyProgress\":{\"ch1.met_elder\":null},\"sceneObjects\":[]}", ExplorationSnapshotJsonErrorCode.SchemaTypeMismatch)]
    public void TryDecode_RejectsSchemaViolationsTypeMismatchesBoundsAndUnknownFields_FailClosed(
        string rawJson,
        ExplorationSnapshotJsonErrorCode expectedCode)
    {
        ExplorationSnapshotDecodeResult result = ExplorationSnapshotJson.TryDecode(
            rawJson,
            CreateStorySchema(),
            CreateSceneFieldSchema());

        Assert.True(result.IsFailure);
        Assert.Null(result.Snapshot);
        Assert.Contains(result.Diagnostics, d => d.Code == expectedCode);
    }

    [Fact]
    public void EmptyStoresAndOmittedAnchorId_RoundTripDeterministically_AndRejectInvalidConstructionOrEncode()
    {
        StoryProgressSchema storySchema = CreateStorySchema();
        SceneObjectFieldSchema fieldSchema = CreateSceneFieldSchema();

        var emptyStory = new StoryProgressStore(storySchema);
        var emptyObjects = new SceneObjectStateStore(fieldSchema);
        var spawnWithoutAnchor = new ExplorationPlayerSpawn(0.0, 0.0, 0.0, ExplorationFacing.North);

        ExplorationSnapshot snapshot = ExplorationSnapshot.Capture(
            new SceneId("scene.start"),
            spawnWithoutAnchor,
            emptyStory,
            emptyObjects);

        string json = ExplorationSnapshotJson.Encode(snapshot);
        Assert.DoesNotContain("anchorId", json, StringComparison.Ordinal);

        ExplorationSnapshotDecodeResult decoded = ExplorationSnapshotJson.TryDecode(json, storySchema, fieldSchema);
        Assert.True(decoded.IsSuccess);
        Assert.Empty(decoded.Snapshot!.StoryProgressEntries);
        Assert.Empty(decoded.Snapshot.SceneObjectPatches);
        Assert.Null(decoded.Snapshot.PlayerSpawn.AnchorId);
        Assert.Equal(spawnWithoutAnchor, decoded.Snapshot.PlayerSpawn);

        // Non-finite spawn coordinates and invalid facing fail-closed on construction.
        Assert.Throws<ArgumentException>(() => new ExplorationPlayerSpawn(double.NaN, 0, 0, ExplorationFacing.South));
        Assert.Throws<ArgumentException>(() => new ExplorationPlayerSpawn(0, double.PositiveInfinity, 0, ExplorationFacing.South));
        Assert.Throws<ArgumentException>(() => new ExplorationPlayerSpawn(0, 0, 0, (ExplorationFacing)0));
        Assert.Throws<ArgumentException>(() => new ExplorationPlayerSpawn(0, 0, 0, ExplorationFacing.South, "   "));

        // Unsupported FormatVersion cannot be encoded.
        var wrongVersion = new ExplorationSnapshot(
            new SceneId("scene.start"),
            spawnWithoutAnchor,
            [],
            [],
            formatVersion: 2);
        Assert.Throws<ArgumentException>(() => ExplorationSnapshotJson.Encode(wrongVersion));

        // Excessive JSON nesting depth rejected fail-closed.
        string deeplyNested = "{\"a\":{\"b\":{\"c\":{\"d\":{\"e\":{\"f\":{\"g\":1}}}}}}}";
        ExplorationSnapshotDecodeResult deepResult = ExplorationSnapshotJson.TryDecode(deeplyNested, storySchema, fieldSchema);
        Assert.True(deepResult.IsFailure);
        Assert.Contains(deepResult.Diagnostics, d => d.Code == ExplorationSnapshotJsonErrorCode.MalformedJson);

        // ValidateAgainstSchemas reports schema mismatches cleanly.
        var invalidSchemaSnap = new ExplorationSnapshot(
            new SceneId("scene.start"),
            spawnWithoutAnchor,
            [new StoryProgressEntry(new StoryProgressKey("unknown.key"), PersistenceValue.FromBool(true))],
            [
                new SceneObjectStatePatch(
                    new ScenePlacementId(new SceneId("scene.start"), new PlacementId("p1")),
                    [new SceneObjectFieldEntry(new SceneObjectFieldKey("DialPosition"), PersistenceValue.FromInt32(99))]),
            ]);
        PersistenceValidationResult validation = invalidSchemaSnap.ValidateAgainstSchemas(storySchema, fieldSchema);
        Assert.True(validation.IsFailure);
        Assert.Contains(validation.Errors, e => e.Code == PersistenceErrorCode.UnknownKey);
        Assert.Contains(validation.Errors, e => e.Code == PersistenceErrorCode.ValueOutOfRange);
    }
}
