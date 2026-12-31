using Pal.Rpg.Exploration.Persistence;
using Xunit;

namespace Pal.Rpg.Tests.Exploration.Persistence;

public sealed class StoryProgressPersistenceTests
{
    [Fact]
    public void StoryProgressStore_ReadsDeclaredDefaults_AndTracksOnlyDirtyEntries()
    {
        var bridgeOpenedKey = new StoryProgressKey("chapter1.bridge_opened");
        var chapterStageKey = new StoryProgressKey("chapter1.stage");
        var trustScoreKey = new StoryProgressKey("npc.ling_er.trust");

        StoryProgressSchema schema = StoryProgressSchema.Create(
        [
            StoryProgressKeyDefinition.Bool(bridgeOpenedKey, defaultValue: false),
            StoryProgressKeyDefinition.Int32(chapterStageKey, defaultValue: 1, minValue: 0, maxValue: 5),
            StoryProgressKeyDefinition.Int32(trustScoreKey, defaultValue: 10, minValue: -20, maxValue: 100),
        ]);

        var store = new StoryProgressStore(schema);

        Assert.Equal(0, store.DirtyCount);
        Assert.Empty(store.ExportDirtyEntries());

        PersistenceReadResult<bool> initialBridge = store.GetBool(bridgeOpenedKey);
        Assert.True(initialBridge.IsSuccess);
        Assert.False(initialBridge.Value);

        PersistenceReadResult<int> initialStage = store.GetInt32(chapterStageKey);
        Assert.True(initialStage.IsSuccess);
        Assert.Equal(1, initialStage.Value);

        // Mutate both away from defaults
        PersistenceWriteResult writeBridge = store.SetBool(bridgeOpenedKey, true);
        Assert.True(writeBridge.IsSuccess);
        Assert.True(writeBridge.Changed);

        PersistenceWriteResult writeStage = store.SetInt32(chapterStageKey, 3);
        Assert.True(writeStage.IsSuccess);
        Assert.True(writeStage.Changed);

        Assert.Equal(2, store.DirtyCount);
        Assert.True(store.IsDirty(bridgeOpenedKey));
        Assert.True(store.IsDirty(chapterStageKey));
        Assert.False(store.IsDirty(trustScoreKey));

        Assert.True(store.GetBool(bridgeOpenedKey).Value);
        Assert.Equal(3, store.GetInt32(chapterStageKey).Value);
        Assert.Equal(10, store.GetInt32(trustScoreKey).Value);

        // Writing back to declared default automatically removes from dirty set
        PersistenceWriteResult resetStage = store.SetInt32(chapterStageKey, 1);
        Assert.True(resetStage.IsSuccess);
        Assert.True(resetStage.Changed);
        Assert.Equal(1, store.DirtyCount);
        Assert.False(store.IsDirty(chapterStageKey));
        Assert.Equal(1, store.GetInt32(chapterStageKey).Value);

        // Idempotent write to same value reports Changed = false
        PersistenceWriteResult repeatBridge = store.SetBool(bridgeOpenedKey, true);
        Assert.True(repeatBridge.IsSuccess);
        Assert.False(repeatBridge.Changed);

        IReadOnlyList<StoryProgressEntry> dirty = store.ExportDirtyEntries();
        StoryProgressEntry entry = Assert.Single(dirty);
        Assert.Equal(bridgeOpenedKey, entry.Key);
        Assert.Equal(PersistenceValue.FromBool(true), entry.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" leading.space")]
    [InlineData("trailing.space ")]
    [InlineData("contains\nnewline")]
    [InlineData("contains\ttab")]
    public void StoryProgressKey_RejectsInvalidIdentifiers(string? rawKey)
    {
        Assert.False(StoryProgressKey.TryCreate(rawKey, out StoryProgressKey parsed));
        Assert.False(parsed.IsValid);
        Assert.Equal(StoryProgressKey.Invalid, parsed);
        Assert.Throws<ArgumentException>(() => new StoryProgressKey(rawKey!));
    }

    [Fact]
    public void StoryProgressSchema_TryCreate_RejectsInvalidSchemaDefinitions()
    {
        var validKey = new StoryProgressKey("main.stage");

        // Null collection
        StoryProgressSchemaResult nullCollection = StoryProgressSchema.TryCreate(null);
        Assert.True(nullCollection.IsFailure);
        Assert.Null(nullCollection.Schema);
        Assert.Contains(nullCollection.Errors, e => e.Code == PersistenceErrorCode.NullCollection);

        // Null entry
        StoryProgressSchemaResult nullEntry = StoryProgressSchema.TryCreate([null!]);
        Assert.True(nullEntry.IsFailure);
        Assert.Contains(nullEntry.Errors, e => e.Code == PersistenceErrorCode.NullEntry);

        // Invalid (default) key
        StoryProgressSchemaResult invalidKey = StoryProgressSchema.TryCreate(
        [
            StoryProgressKeyDefinition.Bool(StoryProgressKey.Invalid),
        ]);
        Assert.True(invalidKey.IsFailure);
        Assert.Contains(invalidKey.Errors, e => e.Code == PersistenceErrorCode.InvalidKey);

        // Duplicate key
        StoryProgressSchemaResult duplicateKey = StoryProgressSchema.TryCreate(
        [
            StoryProgressKeyDefinition.Bool(validKey, false),
            StoryProgressKeyDefinition.Int32(validKey, 0),
        ]);
        Assert.True(duplicateKey.IsFailure);
        Assert.Contains(duplicateKey.Errors, e => e.Code == PersistenceErrorCode.DuplicateKey);

        // Mismatched default value kind
        StoryProgressSchemaResult mismatchedDefault = StoryProgressSchema.TryCreate(
        [
            new StoryProgressKeyDefinition(validKey, PersistenceValueKind.Bool, PersistenceValue.FromInt32(1)),
        ]);
        Assert.True(mismatchedDefault.IsFailure);
        Assert.Contains(mismatchedDefault.Errors, e => e.Code == PersistenceErrorCode.TypeMismatch);

        // Invalid value kind and invalid default value
        StoryProgressSchemaResult invalidKind = StoryProgressSchema.TryCreate(
        [
            new StoryProgressKeyDefinition(validKey, default, PersistenceValue.Invalid),
        ]);
        Assert.True(invalidKind.IsFailure);
        Assert.Contains(invalidKind.Errors, e => e.Code == PersistenceErrorCode.InvalidValueKind);

        StoryProgressSchemaResult invalidDefault = StoryProgressSchema.TryCreate(
        [
            new StoryProgressKeyDefinition(validKey, PersistenceValueKind.Bool, PersistenceValue.Invalid),
        ]);
        Assert.True(invalidDefault.IsFailure);
        Assert.Contains(invalidDefault.Errors, e => e.Code == PersistenceErrorCode.InvalidValue);

        // Bounds specified on Bool key
        StoryProgressSchemaResult boolBounds = StoryProgressSchema.TryCreate(
        [
            new StoryProgressKeyDefinition(validKey, PersistenceValueKind.Bool, PersistenceValue.FromBool(false), MinValue: 0, MaxValue: 1),
        ]);
        Assert.True(boolBounds.IsFailure);
        Assert.Contains(boolBounds.Errors, e => e.Code == PersistenceErrorCode.BoundsNotAllowedForBool);

        // Inverted bounds (MinValue > MaxValue)
        StoryProgressSchemaResult invertedBounds = StoryProgressSchema.TryCreate(
        [
            StoryProgressKeyDefinition.Int32(validKey, defaultValue: 5, minValue: 10, maxValue: 2),
        ]);
        Assert.True(invertedBounds.IsFailure);
        Assert.Contains(invertedBounds.Errors, e => e.Code == PersistenceErrorCode.InvalidBounds);

        // Default outside declared bounds
        StoryProgressSchemaResult outOfRangeDefault = StoryProgressSchema.TryCreate(
        [
            StoryProgressKeyDefinition.Int32(validKey, defaultValue: 11, minValue: 0, maxValue: 10),
        ]);
        Assert.True(outOfRangeDefault.IsFailure);
        Assert.Contains(outOfRangeDefault.Errors, e => e.Code == PersistenceErrorCode.ValueOutOfRange);

        Assert.Throws<ArgumentException>(() => StoryProgressSchema.Create(
        [
            StoryProgressKeyDefinition.Int32(validKey, defaultValue: -1, minValue: 0, maxValue: 10),
        ]));
    }

    [Fact]
    public void StoryProgressStore_FailClosed_OnUnknownKeyTypeMismatchAndOutOfRangeWithoutDirtyPollution()
    {
        var flagKey = new StoryProgressKey("story.flag");
        var counterKey = new StoryProgressKey("story.counter");
        var undeclaredKey = new StoryProgressKey("story.typo_key");

        StoryProgressSchema schema = StoryProgressSchema.Create(
        [
            StoryProgressKeyDefinition.Bool(flagKey, defaultValue: false),
            StoryProgressKeyDefinition.Int32(counterKey, defaultValue: 2, minValue: 0, maxValue: 5),
        ]);

        var store = new StoryProgressStore(schema);
        Assert.True(store.SetInt32(counterKey, 4).IsSuccess);

        // Invalid key reads/writes
        Assert.Equal(PersistenceErrorCode.InvalidKey, store.GetBool(StoryProgressKey.Invalid).ErrorCode);
        Assert.Equal(PersistenceErrorCode.InvalidKey, store.GetInt32(StoryProgressKey.Invalid).ErrorCode);
        Assert.Equal(PersistenceErrorCode.InvalidKey, store.SetBool(StoryProgressKey.Invalid, true).ErrorCode);
        Assert.Equal(PersistenceErrorCode.InvalidKey, store.ResetToDefault(StoryProgressKey.Invalid).ErrorCode);

        // Unknown key reads/writes
        Assert.Equal(PersistenceErrorCode.UnknownKey, store.GetBool(undeclaredKey).ErrorCode);
        Assert.Equal(PersistenceErrorCode.UnknownKey, store.GetInt32(undeclaredKey).ErrorCode);
        Assert.Equal(PersistenceErrorCode.UnknownKey, store.GetValue(undeclaredKey).ErrorCode);
        Assert.Equal(PersistenceErrorCode.UnknownKey, store.SetBool(undeclaredKey, true).ErrorCode);
        Assert.Equal(PersistenceErrorCode.UnknownKey, store.SetInt32(undeclaredKey, 1).ErrorCode);
        Assert.Equal(PersistenceErrorCode.UnknownKey, store.ResetToDefault(undeclaredKey).ErrorCode);

        // Type mismatches on read and write
        Assert.Equal(PersistenceErrorCode.TypeMismatch, store.GetInt32(flagKey).ErrorCode);
        Assert.Equal(PersistenceErrorCode.TypeMismatch, store.GetBool(counterKey).ErrorCode);
        Assert.Equal(PersistenceErrorCode.TypeMismatch, store.SetInt32(flagKey, 1).ErrorCode);
        Assert.Equal(PersistenceErrorCode.TypeMismatch, store.SetBool(counterKey, true).ErrorCode);

        // Invalid PersistenceValue
        Assert.Equal(PersistenceErrorCode.InvalidValue, store.SetValue(flagKey, PersistenceValue.Invalid).ErrorCode);

        // Out-of-range Int32 must fail-closed (never clamp)
        PersistenceWriteResult belowMin = store.SetInt32(counterKey, -1);
        Assert.True(belowMin.IsFailure);
        Assert.Equal(PersistenceErrorCode.ValueOutOfRange, belowMin.ErrorCode);

        PersistenceWriteResult aboveMax = store.SetInt32(counterKey, 6);
        Assert.True(aboveMax.IsFailure);
        Assert.Equal(PersistenceErrorCode.ValueOutOfRange, aboveMax.ErrorCode);

        // Exact boundaries are accepted
        Assert.True(store.SetInt32(counterKey, 0).IsSuccess);
        Assert.Equal(0, store.GetInt32(counterKey).Value);
        Assert.True(store.SetInt32(counterKey, 5).IsSuccess);
        Assert.Equal(5, store.GetInt32(counterKey).Value);

        // Failed operations never added phantom dirty keys or corrupted existing state
        Assert.Equal(1, store.DirtyCount);
        Assert.False(store.IsDirty(flagKey));
        Assert.False(store.IsDirty(undeclaredKey));
        StoryProgressEntry onlyDirty = Assert.Single(store.ExportDirtyEntries());
        Assert.Equal(counterKey, onlyDirty.Key);
        Assert.Equal(PersistenceValue.FromInt32(5), onlyDirty.Value);
    }

    [Fact]
    public void StoryProgressStore_ExportsDeterministicOrdinalOrder_AndFreezesCollections()
    {
        var keyZ = new StoryProgressKey("z.ending");
        var keyA = new StoryProgressKey("a.prologue");
        var keyB = new StoryProgressKey("B.uppercase_before_lowercase");

        StoryProgressSchema schema = StoryProgressSchema.Create(
        [
            StoryProgressKeyDefinition.Bool(keyZ, false),
            StoryProgressKeyDefinition.Bool(keyA, false),
            StoryProgressKeyDefinition.Int32(keyB, 0),
        ]);

        // Schema collections are sorted by Ordinal and genuinely frozen
        Assert.Equal([keyB, keyA, keyZ], schema.Definitions.Select(d => d.Key).ToArray());
        Assert.Throws<NotSupportedException>(() => ((ICollection<StoryProgressKeyDefinition>)schema.Definitions).Clear());
        Assert.Throws<NotSupportedException>(() =>
            ((IDictionary<StoryProgressKey, StoryProgressKeyDefinition>)schema.DefinitionsByKey).Clear());

        var store = new StoryProgressStore(schema);
        Assert.True(store.SetBool(keyZ, true).IsSuccess);
        Assert.True(store.SetBool(keyA, true).IsSuccess);
        Assert.True(store.SetInt32(keyB, 7).IsSuccess);

        IReadOnlyList<StoryProgressEntry> exported = store.ExportDirtyEntries();
        Assert.Equal([keyB, keyA, keyZ], exported.Select(e => e.Key).ToArray());
        Assert.Throws<NotSupportedException>(() => ((ICollection<StoryProgressEntry>)exported).Clear());

        // Subsequent store mutations do not affect earlier exported snapshot
        Assert.True(store.ResetToDefault(keyZ).IsSuccess);
        Assert.Equal(3, exported.Count);
        Assert.Equal(2, store.DirtyCount);
    }

    [Fact]
    public void StoryProgressStore_ReplaceAllDirtyEntries_IsAtomicAndNormalizesDefaults()
    {
        var flagKey = new StoryProgressKey("chapter.flag");
        var countKey = new StoryProgressKey("chapter.count");
        var otherKey = new StoryProgressKey("chapter.other");

        StoryProgressSchema schema = StoryProgressSchema.Create(
        [
            StoryProgressKeyDefinition.Bool(flagKey, defaultValue: false),
            StoryProgressKeyDefinition.Int32(countKey, defaultValue: 0, minValue: 0, maxValue: 10),
            StoryProgressKeyDefinition.Bool(otherKey, defaultValue: true),
        ]);

        var store = new StoryProgressStore(schema);
        Assert.True(store.SetBool(flagKey, true).IsSuccess);
        Assert.True(store.SetInt32(countKey, 3).IsSuccess);

        // Invalid replacement (out of range + duplicate key) must fail with zero pollution
        PersistenceValidationResult failedReplace = store.ReplaceAllDirtyEntries(
        [
            new StoryProgressEntry(flagKey, PersistenceValue.FromBool(false)),
            new StoryProgressEntry(countKey, PersistenceValue.FromInt32(99)),
            new StoryProgressEntry(flagKey, PersistenceValue.FromBool(true)),
        ]);
        Assert.True(failedReplace.IsFailure);
        Assert.Contains(failedReplace.Errors, e => e.Code == PersistenceErrorCode.ValueOutOfRange);
        Assert.Contains(failedReplace.Errors, e => e.Code == PersistenceErrorCode.DuplicateKey);

        // Live state untouched
        Assert.True(store.GetBool(flagKey).Value);
        Assert.Equal(3, store.GetInt32(countKey).Value);
        Assert.Equal(2, store.DirtyCount);

        // Valid replacement replaces all dirty state and strips entries matching schema defaults
        PersistenceValidationResult okReplace = store.ReplaceAllDirtyEntries(
        [
            new StoryProgressEntry(flagKey, PersistenceValue.FromBool(false)), // matches default -> stripped
            new StoryProgressEntry(otherKey, PersistenceValue.FromBool(false)), // differs from default -> kept
        ]);
        Assert.True(okReplace.IsValid);
        Assert.False(store.GetBool(flagKey).Value);
        Assert.Equal(0, store.GetInt32(countKey).Value);
        Assert.False(store.GetBool(otherKey).Value);
        StoryProgressEntry onlyDirty = Assert.Single(store.ExportDirtyEntries());
        Assert.Equal(otherKey, onlyDirty.Key);
        Assert.Equal(PersistenceValue.FromBool(false), onlyDirty.Value);
    }
}