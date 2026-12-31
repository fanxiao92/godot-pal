using Pal.Rpg.Exploration.Persistence;
using Xunit;

namespace Pal.Rpg.Tests.Exploration.Persistence;

public sealed class SceneObjectStatePersistenceTests
{
    [Fact]
    public void ScenePlacementId_IsolatesSameAssetInstancesInSameScene_AndSamePlacementNamesAcrossScenes()
    {
        var innScene = new SceneId("scene.suzhou_inn");
        var dungeonScene = new SceneId("scene.sword_tomb");
        var chestA = new ScenePlacementId(innScene, new PlacementId("chest_01"));
        var chestB = new ScenePlacementId(innScene, new PlacementId("chest_02"));
        var dungeonChestA = new ScenePlacementId(dungeonScene, new PlacementId("chest_01"));

        Assert.NotEqual(chestA, chestB);
        Assert.NotEqual(chestA, dungeonChestA);

        var store = new SceneObjectStateStore(SceneObjectFieldSchema.Default);

        // Opening chest_01 in inn must not affect chest_02 in inn or chest_01 in dungeon
        Assert.True(store.SetBool(chestA, SceneObjectStandardFields.IsOpened, true).IsSuccess);

        SceneObjectFieldReadResult<bool> readChestA = store.GetBool(chestA, SceneObjectStandardFields.IsOpened);
        Assert.True(readChestA.IsSuccess);
        Assert.True(readChestA.HasValue);
        Assert.True(readChestA.Value);

        SceneObjectFieldReadResult<bool> readChestB = store.GetBool(chestB, SceneObjectStandardFields.IsOpened);
        Assert.True(readChestB.IsSuccess);
        Assert.False(readChestB.HasValue);

        SceneObjectFieldReadResult<bool> readDungeonChestA = store.GetBool(dungeonChestA, SceneObjectStandardFields.IsOpened);
        Assert.True(readDungeonChestA.IsSuccess);
        Assert.False(readDungeonChestA.HasValue);

        Assert.Equal(1, store.DirtyObjectCount);
        Assert.True(store.HasDirtyState(chestA));
        Assert.False(store.HasDirtyState(chestB));
        Assert.True(store.HasDirtyStateForScene(innScene));
        Assert.False(store.HasDirtyStateForScene(dungeonScene));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" scene_a")]
    [InlineData("scene_a ")]
    [InlineData("scene\n01")]
    public void ScenePlacementIdentity_RejectsInvalidIdentifiers(string? rawValue)
    {
        Assert.False(SceneId.TryCreate(rawValue, out SceneId parsedScene));
        Assert.False(parsedScene.IsValid);
        Assert.Throws<ArgumentException>(() => new SceneId(rawValue!));

        Assert.False(PlacementId.TryCreate(rawValue, out PlacementId parsedPlacement));
        Assert.False(parsedPlacement.IsValid);
        Assert.Throws<ArgumentException>(() => new PlacementId(rawValue!));

        Assert.False(ScenePlacementId.TryCreate(rawValue, "valid_placement", out ScenePlacementId badScene));
        Assert.False(badScene.IsValid);

        Assert.False(ScenePlacementId.TryCreate("valid_scene", rawValue, out ScenePlacementId badPlacement));
        Assert.False(badPlacement.IsValid);

        Assert.False(SceneObjectFieldKey.TryCreate(rawValue, out SceneObjectFieldKey badField));
        Assert.False(badField.IsValid);
        Assert.Throws<ArgumentException>(() => new SceneObjectFieldKey(rawValue!));
    }

    [Fact]
    public void SceneObjectFieldSchema_IncludesAllStandardFields_AndRejectsInvalidExtensions()
    {
        SceneObjectFieldSchema defaultSchema = SceneObjectFieldSchema.Default;
        Assert.Equal(4, defaultSchema.Count);
        Assert.True(defaultSchema.ContainsField(SceneObjectStandardFields.IsRemoved));
        Assert.True(defaultSchema.ContainsField(SceneObjectStandardFields.IsOpened));
        Assert.True(defaultSchema.ContainsField(SceneObjectStandardFields.IsUnlocked));
        Assert.True(defaultSchema.ContainsField(SceneObjectStandardFields.StatePhase));

        Assert.Equal(PersistenceValueKind.Bool, defaultSchema.DefinitionsByKey[SceneObjectStandardFields.IsRemoved].Kind);
        Assert.Equal(PersistenceValueKind.Bool, defaultSchema.DefinitionsByKey[SceneObjectStandardFields.IsOpened].Kind);
        Assert.Equal(PersistenceValueKind.Bool, defaultSchema.DefinitionsByKey[SceneObjectStandardFields.IsUnlocked].Kind);
        Assert.Equal(PersistenceValueKind.Int32, defaultSchema.DefinitionsByKey[SceneObjectStandardFields.StatePhase].Kind);

        // Collision with built-in standard field
        SceneObjectFieldSchemaResult standardCollision = SceneObjectFieldSchema.TryCreate(
        [
            SceneObjectFieldDefinition.Bool(SceneObjectStandardFields.IsUnlocked),
        ]);
        Assert.True(standardCollision.IsFailure);
        Assert.Contains(standardCollision.Errors, e => e.Code == PersistenceErrorCode.DuplicateKey);

        // Duplicate extension field
        var leverField = new SceneObjectFieldKey("MazeLeverPosition");
        SceneObjectFieldSchemaResult duplicateExtension = SceneObjectFieldSchema.TryCreate(
        [
            SceneObjectFieldDefinition.Int32(leverField, minValue: 0, maxValue: 3),
            SceneObjectFieldDefinition.Int32(leverField, minValue: 0, maxValue: 2),
        ]);
        Assert.True(duplicateExtension.IsFailure);
        Assert.Contains(duplicateExtension.Errors, e => e.Code == PersistenceErrorCode.DuplicateKey);

        // Null entry, invalid key, invalid kind, bounds on Bool, inverted Int32 bounds
        SceneObjectFieldSchemaResult invalidBatch = SceneObjectFieldSchema.TryCreate(
        [
            null!,
            SceneObjectFieldDefinition.Bool(SceneObjectFieldKey.Invalid),
            new SceneObjectFieldDefinition(new SceneObjectFieldKey("BadKind"), default),
            new SceneObjectFieldDefinition(new SceneObjectFieldKey("BoolWithBounds"), PersistenceValueKind.Bool, MinValue: 0, MaxValue: 1),
            SceneObjectFieldDefinition.Int32(new SceneObjectFieldKey("InvertedRange"), minValue: 5, maxValue: 2),
        ]);
        Assert.True(invalidBatch.IsFailure);
        Assert.Contains(invalidBatch.Errors, e => e.Code == PersistenceErrorCode.NullEntry);
        Assert.Contains(invalidBatch.Errors, e => e.Code == PersistenceErrorCode.InvalidKey);
        Assert.Contains(invalidBatch.Errors, e => e.Code == PersistenceErrorCode.InvalidValueKind);
        Assert.Contains(invalidBatch.Errors, e => e.Code == PersistenceErrorCode.BoundsNotAllowedForBool);
        Assert.Contains(invalidBatch.Errors, e => e.Code == PersistenceErrorCode.InvalidBounds);

        Assert.Throws<ArgumentException>(() => SceneObjectFieldSchema.Create(
        [
            SceneObjectFieldDefinition.Bool(SceneObjectStandardFields.IsRemoved),
        ]));
    }

    [Fact]
    public void SceneObjectStateStore_PatchesSingleFieldOfUnloadedSceneObject_WithoutTouchingOtherFields()
    {
        var switchLitKey = new SceneObjectFieldKey("SwitchLit");
        var dialStepKey = new SceneObjectFieldKey("MazeDialStep");

        SceneObjectFieldSchema schema = SceneObjectFieldSchema.Create(
        [
            SceneObjectFieldDefinition.Bool(switchLitKey),
            SceneObjectFieldDefinition.Int32(dialStepKey, minValue: 0, maxValue: 3),
        ]);

        var store = new SceneObjectStateStore(schema);
        var unloadedSceneB = new SceneId("scene.dungeon_b");
        var ironGate = new ScenePlacementId(unloadedSceneB, new PlacementId("iron_gate_east"));
        var puzzleMechanism = new ScenePlacementId(unloadedSceneB, new PlacementId("mechanism_altar"));

        // Cross-scene write from scene A targeting unloaded scene B's iron gate: only unlock it
        PersistenceWriteResult unlockResult = store.SetBool(ironGate, SceneObjectStandardFields.IsUnlocked, true);
        Assert.True(unlockResult.IsSuccess);
        Assert.True(unlockResult.Changed);

        // Only IsUnlocked is recorded; IsOpened, IsRemoved, StatePhase, and custom fields remain unpatched
        Assert.True(store.TryGetObjectPatch(ironGate, out SceneObjectStatePatch? gatePatch));
        SceneObjectFieldEntry singleGateField = Assert.Single(gatePatch!.Fields);
        Assert.Equal(SceneObjectStandardFields.IsUnlocked, singleGateField.FieldKey);
        Assert.Equal(PersistenceValue.FromBool(true), singleGateField.Value);

        Assert.False(store.GetBool(ironGate, SceneObjectStandardFields.IsOpened).HasValue);
        Assert.False(store.GetBool(ironGate, SceneObjectStandardFields.IsRemoved).HasValue);
        Assert.False(store.GetInt32(ironGate, SceneObjectStandardFields.StatePhase).HasValue);
        Assert.False(store.GetBool(ironGate, switchLitKey).HasValue);

        // Multi-stage maze puzzle mechanism uses both standard StatePhase and custom Bool/Int32 fields
        Assert.True(store.SetInt32(puzzleMechanism, SceneObjectStandardFields.StatePhase, 2).IsSuccess);
        Assert.True(store.SetBool(puzzleMechanism, switchLitKey, true).IsSuccess);
        Assert.True(store.SetInt32(puzzleMechanism, dialStepKey, 3).IsSuccess);

        Assert.Equal(2, store.GetInt32(puzzleMechanism, SceneObjectStandardFields.StatePhase).Value);
        Assert.True(store.GetBool(puzzleMechanism, switchLitKey).Value);
        Assert.Equal(3, store.GetInt32(puzzleMechanism, dialStepKey).Value);
        Assert.False(store.GetBool(puzzleMechanism, SceneObjectStandardFields.IsRemoved).HasValue);

        // Writing same value again reports Changed = false
        PersistenceWriteResult idempotentWrite = store.SetInt32(puzzleMechanism, dialStepKey, 3);
        Assert.True(idempotentWrite.IsSuccess);
        Assert.False(idempotentWrite.Changed);
    }

    [Fact]
    public void SceneObjectStateStore_FailClosed_OnInvalidFieldTypeMismatchAndOutOfRangeWithoutGhostObjects()
    {
        var dialStepKey = new SceneObjectFieldKey("MazeDialStep");
        var undeclaredField = new SceneObjectFieldKey("FreeformBlackboardKey");

        SceneObjectFieldSchema schema = SceneObjectFieldSchema.Create(
        [
            SceneObjectFieldDefinition.Int32(dialStepKey, minValue: 0, maxValue: 3),
        ]);

        var store = new SceneObjectStateStore(schema);
        var gate = new ScenePlacementId(new SceneId("scene.crypt"), new PlacementId("door_01"));

        // Invalid placement id
        Assert.Equal(
            PersistenceErrorCode.InvalidPlacementId,
            store.SetBool(ScenePlacementId.Invalid, SceneObjectStandardFields.IsOpened, true).ErrorCode);
        Assert.Equal(
            PersistenceErrorCode.InvalidPlacementId,
            store.GetBool(ScenePlacementId.Invalid, SceneObjectStandardFields.IsOpened).ErrorCode);

        // Invalid and unknown field keys
        Assert.Equal(
            PersistenceErrorCode.InvalidKey,
            store.SetBool(gate, SceneObjectFieldKey.Invalid, true).ErrorCode);
        Assert.Equal(
            PersistenceErrorCode.UnknownKey,
            store.SetBool(gate, undeclaredField, true).ErrorCode);
        Assert.Equal(
            PersistenceErrorCode.UnknownKey,
            store.GetBool(gate, undeclaredField).ErrorCode);
        Assert.Equal(
            PersistenceErrorCode.UnknownKey,
            store.GetField(gate, undeclaredField).ErrorCode);

        // Type mismatches (even when object has no dirty patches yet)
        Assert.Equal(
            PersistenceErrorCode.TypeMismatch,
            store.SetInt32(gate, SceneObjectStandardFields.IsOpened, 1).ErrorCode);
        Assert.Equal(
            PersistenceErrorCode.TypeMismatch,
            store.SetBool(gate, SceneObjectStandardFields.StatePhase, true).ErrorCode);
        Assert.Equal(
            PersistenceErrorCode.TypeMismatch,
            store.GetInt32(gate, SceneObjectStandardFields.IsOpened).ErrorCode);
        Assert.Equal(
            PersistenceErrorCode.TypeMismatch,
            store.GetBool(gate, dialStepKey).ErrorCode);

        // Invalid PersistenceValue
        Assert.Equal(
            PersistenceErrorCode.InvalidValue,
            store.SetField(gate, SceneObjectStandardFields.IsOpened, PersistenceValue.Invalid).ErrorCode);

        // Out-of-range Int32 never clamps and never creates a ghost dirty object
        Assert.Equal(PersistenceErrorCode.ValueOutOfRange, store.SetInt32(gate, dialStepKey, -1).ErrorCode);
        Assert.Equal(PersistenceErrorCode.ValueOutOfRange, store.SetInt32(gate, dialStepKey, 4).ErrorCode);

        Assert.Equal(0, store.DirtyObjectCount);
        Assert.False(store.HasDirtyState(gate));
        Assert.False(store.TryGetObjectPatch(gate, out _));
        Assert.Empty(store.ExportSceneDirtyObjects(gate.SceneId));
    }

    [Fact]
    public void SceneObjectStateStore_ExportBySceneAndAll_IsDeterministicOrdinalAndImmutable()
    {
        var customA = new SceneObjectFieldKey("AlphaFlag");
        var customZ = new SceneObjectFieldKey("ZetaCounter");
        SceneObjectFieldSchema schema = SceneObjectFieldSchema.Create(
        [
            SceneObjectFieldDefinition.Bool(customA),
            SceneObjectFieldDefinition.Int32(customZ, minValue: 0, maxValue: 10),
        ]);

        var store = new SceneObjectStateStore(schema);
        var sceneB = new SceneId("scene.b");
        var sceneA = new SceneId("scene.a");

        // Write in reverse/scrambled insertion order
        var bObjZ = new ScenePlacementId(sceneB, new PlacementId("obj_z"));
        var bObjA = new ScenePlacementId(sceneB, new PlacementId("obj_a"));
        var aObjM = new ScenePlacementId(sceneA, new PlacementId("obj_m"));

        Assert.True(store.SetInt32(bObjZ, customZ, 4).IsSuccess);
        Assert.True(store.SetBool(bObjZ, SceneObjectStandardFields.IsRemoved, true).IsSuccess);
        Assert.True(store.SetBool(bObjZ, customA, false).IsSuccess);
        Assert.True(store.SetBool(bObjA, SceneObjectStandardFields.IsOpened, true).IsSuccess);
        Assert.True(store.SetInt32(aObjM, SceneObjectStandardFields.StatePhase, 1).IsSuccess);

        // Export for scene.b must be sorted by PlacementId Ordinal, and fields sorted by FieldKey Ordinal
        IReadOnlyList<SceneObjectStatePatch> sceneBPatches = store.ExportSceneDirtyObjects(sceneB);
        Assert.Equal([bObjA, bObjZ], sceneBPatches.Select(p => p.PlacementId).ToArray());
        Assert.Equal(
            [customA, SceneObjectStandardFields.IsRemoved, customZ],
            sceneBPatches[1].Fields.Select(f => f.FieldKey).ToArray());

        // Export across all scenes sorted by (SceneId, PlacementId) Ordinal
        IReadOnlyList<SceneObjectStatePatch> allPatches = store.ExportAllDirtyObjects();
        Assert.Equal([aObjM, bObjA, bObjZ], allPatches.Select(p => p.PlacementId).ToArray());

        // Exported collections and patches are frozen
        Assert.Throws<NotSupportedException>(() => ((ICollection<SceneObjectStatePatch>)sceneBPatches).Clear());
        Assert.Throws<NotSupportedException>(() => ((ICollection<SceneObjectFieldEntry>)sceneBPatches[1].Fields).Clear());
        Assert.Throws<NotSupportedException>(() =>
            ((IDictionary<SceneObjectFieldKey, PersistenceValue>)sceneBPatches[1].FieldsByKey).Clear());

        // Export for invalid SceneId fails closed
        Assert.Throws<ArgumentException>(() => store.ExportSceneDirtyObjects(SceneId.Invalid));

        // Subsequent mutations do not alter previously exported patches
        Assert.True(store.SetBool(bObjZ, SceneObjectStandardFields.IsUnlocked, true).IsSuccess);
        Assert.Equal(3, sceneBPatches[1].Fields.Count);
        Assert.False(sceneBPatches[1].TryGetField(SceneObjectStandardFields.IsUnlocked, out _));
    }

    [Fact]
    public void SceneObjectStateStore_ReplaceAllDirtyObjects_IsAtomicAndRejectsInvalidPayloads()
    {
        var dialStepKey = new SceneObjectFieldKey("MazeDialStep");
        SceneObjectFieldSchema schema = SceneObjectFieldSchema.Create(
        [
            SceneObjectFieldDefinition.Int32(dialStepKey, minValue: 0, maxValue: 3),
        ]);

        var store = new SceneObjectStateStore(schema);
        var scene1 = new SceneId("scene.1");
        var scene2 = new SceneId("scene.2");
        var chest1 = new ScenePlacementId(scene1, new PlacementId("chest_1"));
        var door2 = new ScenePlacementId(scene2, new PlacementId("door_2"));

        Assert.True(store.SetBool(chest1, SceneObjectStandardFields.IsOpened, true).IsSuccess);

        // Invalid replacement: out-of-range + unknown key + duplicate PlacementId -> fails with zero pollution
        var badPatch1 = new SceneObjectStatePatch(
            door2,
            [new SceneObjectFieldEntry(dialStepKey, PersistenceValue.FromInt32(99))]);
        var badPatch2 = new SceneObjectStatePatch(
            door2,
            [new SceneObjectFieldEntry(new SceneObjectFieldKey("UnknownField"), PersistenceValue.FromBool(true))]);

        PersistenceValidationResult failedReplace = store.ReplaceAllDirtyObjects([badPatch1, badPatch2]);
        Assert.True(failedReplace.IsFailure);
        Assert.Contains(failedReplace.Errors, e => e.Code == PersistenceErrorCode.ValueOutOfRange);
        Assert.Contains(failedReplace.Errors, e => e.Code == PersistenceErrorCode.DuplicatePlacementId);

        // Live store completely preserved
        Assert.Equal(1, store.DirtyObjectCount);
        Assert.True(store.GetBool(chest1, SceneObjectStandardFields.IsOpened).Value);
        Assert.False(store.HasDirtyStateForScene(scene2));

        // Valid replacement atomically swaps both patches and per-scene index
        var validPatch = new SceneObjectStatePatch(
            door2,
            [
                new SceneObjectFieldEntry(SceneObjectStandardFields.IsUnlocked, PersistenceValue.FromBool(true)),
                new SceneObjectFieldEntry(dialStepKey, PersistenceValue.FromInt32(2)),
            ]);

        PersistenceValidationResult okReplace = store.ReplaceAllDirtyObjects([validPatch]);
        Assert.True(okReplace.IsValid);
        Assert.Equal(1, store.DirtyObjectCount);
        Assert.False(store.HasDirtyStateForScene(scene1));
        Assert.True(store.HasDirtyStateForScene(scene2));
        Assert.False(store.GetBool(chest1, SceneObjectStandardFields.IsOpened).HasValue);
        Assert.True(store.GetBool(door2, SceneObjectStandardFields.IsUnlocked).Value);
        Assert.Equal(2, store.GetInt32(door2, dialStepKey).Value);
    }
}