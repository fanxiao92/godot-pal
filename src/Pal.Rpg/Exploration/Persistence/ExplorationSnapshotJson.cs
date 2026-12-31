using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Pal.Rpg.Exploration.Persistence;

/// <summary>
/// Structured error codes produced by zero-file-I/O <see cref="ExplorationSnapshotJson"/> encoding and decoding.
/// </summary>
public enum ExplorationSnapshotJsonErrorCode
{
    None = 0,
    EmptyInput = 1,
    InputTooLarge = 2,
    MalformedJson = 3,
    InvalidRootType = 4,
    UnsupportedFormatVersion = 5,
    DuplicateJsonKey = 6,
    MissingRequiredField = 7,
    UnknownJsonField = 8,
    InvalidFieldType = 9,
    InvalidValue = 10,
    UnknownSchemaKey = 11,
    SchemaTypeMismatch = 12,
    ValueOutOfRange = 13,
    DuplicatePlacementId = 14,
    EmptyPatch = 15,
}

/// <summary>
/// Structured JSON codec diagnostic carrying exact JSON path, error code, and human-readable detail.
/// </summary>
public sealed record ExplorationSnapshotJsonDiagnostic(
    ExplorationSnapshotJsonErrorCode Code,
    string JsonPath,
    string Detail);

/// <summary>
/// Immutable result of decoding an <see cref="ExplorationSnapshot"/> from a JSON string.
/// </summary>
public sealed class ExplorationSnapshotDecodeResult
{
    private ExplorationSnapshotDecodeResult(
        ExplorationSnapshot? snapshot,
        IReadOnlyList<ExplorationSnapshotJsonDiagnostic> diagnostics)
    {
        Snapshot = snapshot;
        Diagnostics = diagnostics;
    }

    public bool IsSuccess => Snapshot is not null && Diagnostics.Count == 0;

    public bool IsFailure => !IsSuccess;

    public ExplorationSnapshot? Snapshot { get; }

    public IReadOnlyList<ExplorationSnapshotJsonDiagnostic> Diagnostics { get; }

    internal static ExplorationSnapshotDecodeResult Success(ExplorationSnapshot snapshot)
        => new(snapshot, ReadOnlyCollection<ExplorationSnapshotJsonDiagnostic>.Empty);

    internal static ExplorationSnapshotDecodeResult Failure(
        ExplorationSnapshotJsonErrorCode code,
        string jsonPath,
        string detail)
        => new(null, Array.AsReadOnly([new ExplorationSnapshotJsonDiagnostic(code, jsonPath, detail)]));

    internal static ExplorationSnapshotDecodeResult Failure(List<ExplorationSnapshotJsonDiagnostic> diagnostics)
        => new(null, PersistenceCollectionHelper.FreezeList(diagnostics));
}

/// <summary>
/// Deterministic, zero-file-I/O <see cref="System.Text.Json"/> string/UTF-8 encoder and fail-closed
/// decoder for Release 2.0 <see cref="ExplorationSnapshot"/>.
/// </summary>
public static class ExplorationSnapshotJson
{
    /// <summary>
    /// Frozen maximum JSON nesting depth for Release 2.0 exploration snapshots:
    /// root object (1) -> sceneObjects array (2) -> object (3) -> fields object (4) -> primitive value.
    /// </summary>
    public const int MaxJsonDepth = 6;

    /// <summary>
    /// Pre-decode character safety cap (4 MiB characters) to prevent unbounded parse allocations.
    /// </summary>
    public const int MaxJsonChars = 4 * 1024 * 1024;

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        MaxDepth = MaxJsonDepth,
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
    };

    private static readonly string[] RootRequiredFields =
    [
        "formatVersion",
        "currentSceneId",
        "playerSpawn",
        "storyProgress",
        "sceneObjects",
    ];

    private static readonly string[] PlayerSpawnRequiredFields =
    [
        "x",
        "y",
        "z",
        "facing",
    ];

    private static readonly string[] PlayerSpawnOptionalFields =
    [
        "anchorId",
    ];

    private static readonly string[] SceneObjectRequiredFields =
    [
        "sceneId",
        "placementId",
        "fields",
    ];

    public static byte[] EncodeToUtf8(ExplorationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (snapshot.FormatVersion != ExplorationSnapshot.CurrentFormatVersion)
        {
            throw new ArgumentException(
                $"ExplorationSnapshot FormatVersion must be {ExplorationSnapshot.CurrentFormatVersion}, got {snapshot.FormatVersion}.",
                nameof(snapshot));
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", snapshot.FormatVersion);
            writer.WriteString("currentSceneId", snapshot.CurrentSceneId.Value);

            writer.WriteStartObject("playerSpawn");
            writer.WriteNumber("x", snapshot.PlayerSpawn.X);
            writer.WriteNumber("y", snapshot.PlayerSpawn.Y);
            writer.WriteNumber("z", snapshot.PlayerSpawn.Z);
            writer.WriteString("facing", FormatFacing(snapshot.PlayerSpawn.Facing));
            if (snapshot.PlayerSpawn.AnchorId is not null)
            {
                writer.WriteString("anchorId", snapshot.PlayerSpawn.AnchorId);
            }

            writer.WriteEndObject();

            writer.WriteStartObject("storyProgress");
            IReadOnlyList<StoryProgressEntry> storyEntries = snapshot.StoryProgressEntries;
            for (int i = 0; i < storyEntries.Count; i++)
            {
                StoryProgressEntry entry = storyEntries[i];
                WritePersistenceValueProperty(writer, entry.Key.Value, entry.Value);
            }

            writer.WriteEndObject();

            writer.WriteStartArray("sceneObjects");
            IReadOnlyList<SceneObjectStatePatch> patches = snapshot.SceneObjectPatches;
            for (int i = 0; i < patches.Count; i++)
            {
                SceneObjectStatePatch patch = patches[i];
                writer.WriteStartObject();
                writer.WriteString("sceneId", patch.PlacementId.SceneId.Value);
                writer.WriteString("placementId", patch.PlacementId.PlacementId.Value);
                writer.WriteStartObject("fields");
                IReadOnlyList<SceneObjectFieldEntry> fields = patch.Fields;
                for (int f = 0; f < fields.Count; f++)
                {
                    SceneObjectFieldEntry field = fields[f];
                    WritePersistenceValueProperty(writer, field.FieldKey.Value, field.Value);
                }

                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    public static string Encode(ExplorationSnapshot snapshot)
        => Encoding.UTF8.GetString(EncodeToUtf8(snapshot));

    public static ExplorationSnapshotDecodeResult TryDecode(
        string? json,
        StoryProgressSchema storySchema,
        SceneObjectFieldSchema sceneObjectSchema)
    {
        ArgumentNullException.ThrowIfNull(storySchema);
        ArgumentNullException.ThrowIfNull(sceneObjectSchema);

        if (string.IsNullOrWhiteSpace(json))
        {
            return ExplorationSnapshotDecodeResult.Failure(
                ExplorationSnapshotJsonErrorCode.EmptyInput,
                "$",
                "Exploration snapshot JSON input cannot be null, empty, or whitespace.");
        }

        if (json.Length > MaxJsonChars)
        {
            return ExplorationSnapshotDecodeResult.Failure(
                ExplorationSnapshotJsonErrorCode.InputTooLarge,
                "$",
                $"Exploration snapshot JSON length ({json.Length}) exceeds safety limit of {MaxJsonChars} characters.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, ParseOptions);
        }
        catch (JsonException ex)
        {
            return ExplorationSnapshotDecodeResult.Failure(
                ExplorationSnapshotJsonErrorCode.MalformedJson,
                "$",
                $"Exploration snapshot JSON is malformed or exceeds max depth {MaxJsonDepth}: {ex.Message}");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ExplorationSnapshotDecodeResult.Failure(
                    ExplorationSnapshotJsonErrorCode.InvalidRootType,
                    "$",
                    $"Exploration snapshot JSON root must be an object, found {root.ValueKind}.");
            }

            var diagnostics = new List<ExplorationSnapshotJsonDiagnostic>();

            // Check duplicate keys on the root object first so duplicated formatVersion cannot bypass the gate.
            CheckImmediateDuplicateKeys(root, "$", diagnostics);
            if (diagnostics.Count > 0)
            {
                return ExplorationSnapshotDecodeResult.Failure(diagnostics);
            }

            // First-priority FormatVersion gate: unsupported versions fail-closed immediately with zero migration.
            if (!root.TryGetProperty("formatVersion", out JsonElement versionElement))
            {
                return ExplorationSnapshotDecodeResult.Failure(
                    ExplorationSnapshotJsonErrorCode.MissingRequiredField,
                    "$.formatVersion",
                    "Required field 'formatVersion' is missing.");
            }

            if (versionElement.ValueKind != JsonValueKind.Number || !versionElement.TryGetInt32(out int formatVersion))
            {
                return ExplorationSnapshotDecodeResult.Failure(
                    ExplorationSnapshotJsonErrorCode.InvalidFieldType,
                    "$.formatVersion",
                    "Field 'formatVersion' must be a 32-bit integer.");
            }

            if (formatVersion != ExplorationSnapshot.CurrentFormatVersion)
            {
                return ExplorationSnapshotDecodeResult.Failure(
                    ExplorationSnapshotJsonErrorCode.UnsupportedFormatVersion,
                    "$.formatVersion",
                    $"Unsupported exploration snapshot formatVersion {formatVersion}; expected exactly {ExplorationSnapshot.CurrentFormatVersion} (no silent migration).");
            }

            // Reject duplicate JSON keys anywhere inside the document before validating fields.
            CheckNestedDuplicateKeys(root, "$", diagnostics);
            if (diagnostics.Count > 0)
            {
                return ExplorationSnapshotDecodeResult.Failure(diagnostics);
            }

            ValidateObjectKeys(root, "$", RootRequiredFields, null, diagnostics);
            if (diagnostics.Count > 0)
            {
                return ExplorationSnapshotDecodeResult.Failure(diagnostics);
            }

            SceneId currentSceneId = ParseSceneId(root.GetProperty("currentSceneId"), "$.currentSceneId", diagnostics);
            ExplorationPlayerSpawn playerSpawn = ParsePlayerSpawn(root.GetProperty("playerSpawn"), "$.playerSpawn", diagnostics);
            List<StoryProgressEntry> storyEntries = ParseStoryProgress(
                root.GetProperty("storyProgress"),
                "$.storyProgress",
                storySchema,
                diagnostics);
            List<SceneObjectStatePatch> scenePatches = ParseSceneObjects(
                root.GetProperty("sceneObjects"),
                "$.sceneObjects",
                sceneObjectSchema,
                diagnostics);

            if (diagnostics.Count > 0)
            {
                return ExplorationSnapshotDecodeResult.Failure(diagnostics);
            }

            storyEntries.Sort(static (left, right) => left.Key.CompareTo(right.Key));
            scenePatches.Sort(static (left, right) => left.PlacementId.CompareTo(right.PlacementId));

            var snapshot = new ExplorationSnapshot(
                formatVersion,
                currentSceneId,
                playerSpawn,
                PersistenceCollectionHelper.FreezeList(storyEntries),
                PersistenceCollectionHelper.FreezeList(scenePatches));

            return ExplorationSnapshotDecodeResult.Success(snapshot);
        }
    }

    private static void WritePersistenceValueProperty(Utf8JsonWriter writer, string propertyName, PersistenceValue value)
    {
        if (value.TryGetBool(out bool boolValue))
        {
            writer.WriteBoolean(propertyName, boolValue);
            return;
        }

        if (value.TryGetInt32(out int intValue))
        {
            writer.WriteNumber(propertyName, intValue);
            return;
        }

        throw new InvalidOperationException(
            $"Unsupported PersistenceValue kind '{value.Kind}' while encoding property '{propertyName}'.");
    }

    private static void CheckImmediateDuplicateKeys(
        JsonElement objectElement,
        string path,
        List<ExplorationSnapshotJsonDiagnostic> diagnostics)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in objectElement.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                    ExplorationSnapshotJsonErrorCode.DuplicateJsonKey,
                    $"{path}.{property.Name}",
                    $"Duplicate JSON key '{property.Name}' at '{path}'."));
            }
        }
    }

    private static void CheckNestedDuplicateKeys(
        JsonElement element,
        string path,
        List<ExplorationSnapshotJsonDiagnostic> diagnostics)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                string childPath = $"{path}.{property.Name}";
                if (!seen.Add(property.Name))
                {
                    diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                        ExplorationSnapshotJsonErrorCode.DuplicateJsonKey,
                        childPath,
                        $"Duplicate JSON key '{property.Name}' at '{path}'."));
                }

                CheckNestedDuplicateKeys(property.Value, childPath, diagnostics);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
            {
                CheckNestedDuplicateKeys(
                    item,
                    string.Create(CultureInfo.InvariantCulture, $"{path}[{index}]"),
                    diagnostics);
                index++;
            }
        }
    }

    private static void ValidateObjectKeys(
        JsonElement element,
        string path,
        string[] required,
        string[]? optional,
        List<ExplorationSnapshotJsonDiagnostic> diagnostics)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!ContainsOrdinal(required, property.Name)
                && (optional is null || !ContainsOrdinal(optional, property.Name)))
            {
                diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                    ExplorationSnapshotJsonErrorCode.UnknownJsonField,
                    $"{path}.{property.Name}",
                    $"Unknown JSON field '{property.Name}' at '{path}'."));
            }
        }

        for (int i = 0; i < required.Length; i++)
        {
            string key = required[i];
            if (!element.TryGetProperty(key, out _))
            {
                diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                    ExplorationSnapshotJsonErrorCode.MissingRequiredField,
                    $"{path}.{key}",
                    $"Required JSON field '{key}' is missing at '{path}'."));
            }
        }
    }

    private static SceneId ParseSceneId(
        JsonElement element,
        string path,
        List<ExplorationSnapshotJsonDiagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                ExplorationSnapshotJsonErrorCode.InvalidFieldType,
                path,
                "SceneId must be a JSON string."));
            return SceneId.Invalid;
        }

        string? raw = element.GetString();
        if (!SceneId.TryCreate(raw, out SceneId sceneId))
        {
            diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                ExplorationSnapshotJsonErrorCode.InvalidValue,
                path,
                "SceneId must be a non-empty identifier without leading/trailing whitespace or control characters."));
            return SceneId.Invalid;
        }

        return sceneId;
    }

    private static PlacementId ParsePlacementId(
        JsonElement element,
        string path,
        List<ExplorationSnapshotJsonDiagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                ExplorationSnapshotJsonErrorCode.InvalidFieldType,
                path,
                "PlacementId must be a JSON string."));
            return PlacementId.Invalid;
        }

        string? raw = element.GetString();
        if (!PlacementId.TryCreate(raw, out PlacementId placementId))
        {
            diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                ExplorationSnapshotJsonErrorCode.InvalidValue,
                path,
                "PlacementId must be a non-empty identifier without leading/trailing whitespace or control characters."));
            return PlacementId.Invalid;
        }

        return placementId;
    }

    private static ExplorationPlayerSpawn ParsePlayerSpawn(
        JsonElement element,
        string path,
        List<ExplorationSnapshotJsonDiagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                ExplorationSnapshotJsonErrorCode.InvalidFieldType,
                path,
                "playerSpawn must be a JSON object."));
            return ExplorationPlayerSpawn.Invalid;
        }

        int beforeErrors = diagnostics.Count;
        ValidateObjectKeys(element, path, PlayerSpawnRequiredFields, PlayerSpawnOptionalFields, diagnostics);
        if (diagnostics.Count > beforeErrors)
        {
            return ExplorationPlayerSpawn.Invalid;
        }

        bool validX = TryParseFiniteDouble(element.GetProperty("x"), $"{path}.x", diagnostics, out double x);
        bool validY = TryParseFiniteDouble(element.GetProperty("y"), $"{path}.y", diagnostics, out double y);
        bool validZ = TryParseFiniteDouble(element.GetProperty("z"), $"{path}.z", diagnostics, out double z);
        bool validFacing = TryParseFacing(element.GetProperty("facing"), $"{path}.facing", diagnostics, out ExplorationFacing facing);

        string? anchorId = null;
        bool validAnchor = true;
        if (element.TryGetProperty("anchorId", out JsonElement anchorElement)
            && anchorElement.ValueKind != JsonValueKind.Null)
        {
            if (anchorElement.ValueKind != JsonValueKind.String)
            {
                diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                    ExplorationSnapshotJsonErrorCode.InvalidFieldType,
                    $"{path}.anchorId",
                    "playerSpawn.anchorId must be a JSON string or null."));
                validAnchor = false;
            }
            else
            {
                anchorId = anchorElement.GetString();
                if (!PersistenceKeyValidation.IsValidIdentifier(anchorId))
                {
                    diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                        ExplorationSnapshotJsonErrorCode.InvalidValue,
                        $"{path}.anchorId",
                        "playerSpawn.anchorId must be a valid non-empty identifier."));
                    validAnchor = false;
                }
            }
        }

        return validX && validY && validZ && validFacing && validAnchor
            ? new ExplorationPlayerSpawn(x, y, z, facing, anchorId)
            : ExplorationPlayerSpawn.Invalid;
    }

    private static List<StoryProgressEntry> ParseStoryProgress(
        JsonElement element,
        string path,
        StoryProgressSchema storySchema,
        List<ExplorationSnapshotJsonDiagnostic> diagnostics)
    {
        var entries = new List<StoryProgressEntry>();
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                ExplorationSnapshotJsonErrorCode.InvalidFieldType,
                path,
                "storyProgress must be a JSON object."));
            return entries;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            string entryPath = $"{path}.{property.Name}";
            if (!StoryProgressKey.TryCreate(property.Name, out StoryProgressKey key))
            {
                diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                    ExplorationSnapshotJsonErrorCode.InvalidValue,
                    entryPath,
                    $"Story progress key '{property.Name}' is not a valid identifier."));
                continue;
            }

            if (!storySchema.TryGetDefinition(key, out StoryProgressKeyDefinition? definition))
            {
                diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                    ExplorationSnapshotJsonErrorCode.UnknownSchemaKey,
                    entryPath,
                    $"Story progress key '{key.Value}' is not declared in StoryProgressSchema."));
                continue;
            }

            if (!TryParseTypedPersistenceValue(
                    property.Value,
                    definition.Kind,
                    definition.MinValue,
                    definition.MaxValue,
                    entryPath,
                    key.Value,
                    diagnostics,
                    out PersistenceValue parsedValue))
            {
                continue;
            }

            entries.Add(new StoryProgressEntry(key, parsedValue));
        }

        return entries;
    }

    private static List<SceneObjectStatePatch> ParseSceneObjects(
        JsonElement element,
        string path,
        SceneObjectFieldSchema fieldSchema,
        List<ExplorationSnapshotJsonDiagnostic> diagnostics)
    {
        var patches = new List<SceneObjectStatePatch>();
        if (element.ValueKind != JsonValueKind.Array)
        {
            diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                ExplorationSnapshotJsonErrorCode.InvalidFieldType,
                path,
                "sceneObjects must be a JSON array."));
            return patches;
        }

        var seenPlacements = new HashSet<ScenePlacementId>();
        int index = 0;
        foreach (JsonElement patchElement in element.EnumerateArray())
        {
            string itemPath = string.Create(CultureInfo.InvariantCulture, $"{path}[{index}]");
            index++;

            if (patchElement.ValueKind != JsonValueKind.Object)
            {
                diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                    ExplorationSnapshotJsonErrorCode.InvalidFieldType,
                    itemPath,
                    "Each sceneObjects entry must be a JSON object."));
                continue;
            }

            int beforeKeyErrors = diagnostics.Count;
            ValidateObjectKeys(patchElement, itemPath, SceneObjectRequiredFields, null, diagnostics);
            if (diagnostics.Count > beforeKeyErrors)
            {
                continue;
            }

            SceneId sceneId = ParseSceneId(patchElement.GetProperty("sceneId"), $"{itemPath}.sceneId", diagnostics);
            PlacementId placementId = ParsePlacementId(patchElement.GetProperty("placementId"), $"{itemPath}.placementId", diagnostics);

            JsonElement fieldsElement = patchElement.GetProperty("fields");
            string fieldsPath = $"{itemPath}.fields";
            if (fieldsElement.ValueKind != JsonValueKind.Object)
            {
                diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                    ExplorationSnapshotJsonErrorCode.InvalidFieldType,
                    fieldsPath,
                    "sceneObjects[].fields must be a JSON object."));
                continue;
            }

            ScenePlacementId? compositeId = null;
            if (sceneId.IsValid && placementId.IsValid)
            {
                var id = new ScenePlacementId(sceneId, placementId);
                if (!seenPlacements.Add(id))
                {
                    diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                        ExplorationSnapshotJsonErrorCode.DuplicatePlacementId,
                        itemPath,
                        $"Duplicate ScenePlacementId '{id}' in sceneObjects."));
                    continue;
                }

                compositeId = id;
            }

            var fieldEntries = new List<SceneObjectFieldEntry>();
            int beforeFieldErrors = diagnostics.Count;
            foreach (JsonProperty fieldProp in fieldsElement.EnumerateObject())
            {
                string fieldPath = $"{fieldsPath}.{fieldProp.Name}";
                if (!SceneObjectFieldKey.TryCreate(fieldProp.Name, out SceneObjectFieldKey fieldKey))
                {
                    diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                        ExplorationSnapshotJsonErrorCode.InvalidValue,
                        fieldPath,
                        $"Scene object field key '{fieldProp.Name}' is not a valid identifier."));
                    continue;
                }

                if (!fieldSchema.TryGetDefinition(fieldKey, out SceneObjectFieldDefinition? definition))
                {
                    diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                        ExplorationSnapshotJsonErrorCode.UnknownSchemaKey,
                        fieldPath,
                        $"Scene object field '{fieldKey.Value}' is not declared in SceneObjectFieldSchema."));
                    continue;
                }

                if (!TryParseTypedPersistenceValue(
                        fieldProp.Value,
                        definition.Kind,
                        definition.MinValue,
                        definition.MaxValue,
                        fieldPath,
                        fieldKey.Value,
                        diagnostics,
                        out PersistenceValue parsedValue))
                {
                    continue;
                }

                fieldEntries.Add(new SceneObjectFieldEntry(fieldKey, parsedValue));
            }

            if (fieldEntries.Count == 0 && diagnostics.Count == beforeFieldErrors)
            {
                diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                    ExplorationSnapshotJsonErrorCode.EmptyPatch,
                    fieldsPath,
                    "Scene object patch must contain at least one field."));
                continue;
            }

            if (compositeId.HasValue && diagnostics.Count == beforeFieldErrors)
            {
                patches.Add(new SceneObjectStatePatch(compositeId.Value, fieldEntries));
            }
        }

        return patches;
    }

    private static bool TryParseTypedPersistenceValue(
        JsonElement element,
        PersistenceValueKind expectedKind,
        int? minValue,
        int? maxValue,
        string path,
        string keyName,
        List<ExplorationSnapshotJsonDiagnostic> diagnostics,
        out PersistenceValue value)
    {
        if (expectedKind == PersistenceValueKind.Bool)
        {
            if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                value = PersistenceValue.FromBool(element.GetBoolean());
                return true;
            }

            diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                ExplorationSnapshotJsonErrorCode.SchemaTypeMismatch,
                path,
                $"Key '{keyName}' expects Bool but JSON token was {element.ValueKind}."));
            value = PersistenceValue.Invalid;
            return false;
        }

        if (expectedKind == PersistenceValueKind.Int32)
        {
            if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out int intValue))
            {
                diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                    ExplorationSnapshotJsonErrorCode.SchemaTypeMismatch,
                    path,
                    $"Key '{keyName}' expects an Int32 integer."));
                value = PersistenceValue.Invalid;
                return false;
            }

            if (!PersistenceValueValidation.IsWithinBounds(intValue, minValue, maxValue))
            {
                diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                    ExplorationSnapshotJsonErrorCode.ValueOutOfRange,
                    path,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Value {intValue} for key '{keyName}' is outside declared bounds {PersistenceValueValidation.FormatBounds(minValue, maxValue)}.")));
                value = PersistenceValue.Invalid;
                return false;
            }

            value = PersistenceValue.FromInt32(intValue);
            return true;
        }

        diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
            ExplorationSnapshotJsonErrorCode.InvalidValue,
            path,
            $"Unsupported schema value kind '{expectedKind}' for key '{keyName}'."));
        value = PersistenceValue.Invalid;
        return false;
    }

    private static bool TryParseFiniteDouble(
        JsonElement element,
        string path,
        List<ExplorationSnapshotJsonDiagnostic> diagnostics,
        out double value)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out value) || !double.IsFinite(value))
        {
            diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                ExplorationSnapshotJsonErrorCode.InvalidFieldType,
                path,
                $"Field '{path}' must be a finite JSON number."));
            value = 0.0;
            return false;
        }

        return true;
    }

    private static bool TryParseFacing(
        JsonElement element,
        string path,
        List<ExplorationSnapshotJsonDiagnostic> diagnostics,
        out ExplorationFacing facing)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                ExplorationSnapshotJsonErrorCode.InvalidFieldType,
                path,
                "playerSpawn.facing must be a JSON string."));
            facing = default;
            return false;
        }

        string? raw = element.GetString();
        facing = raw switch
        {
            "South" => ExplorationFacing.South,
            "North" => ExplorationFacing.North,
            "West" => ExplorationFacing.West,
            "East" => ExplorationFacing.East,
            "SouthWest" => ExplorationFacing.SouthWest,
            "SouthEast" => ExplorationFacing.SouthEast,
            "NorthWest" => ExplorationFacing.NorthWest,
            "NorthEast" => ExplorationFacing.NorthEast,
            _ => default,
        };

        if (!ExplorationPlayerSpawn.IsValidFacing(facing))
        {
            diagnostics.Add(new ExplorationSnapshotJsonDiagnostic(
                ExplorationSnapshotJsonErrorCode.InvalidValue,
                path,
                $"Unsupported playerSpawn.facing '{raw}'."));
            return false;
        }

        return true;
    }

    private static string FormatFacing(ExplorationFacing facing)
        => facing switch
        {
            ExplorationFacing.South => "South",
            ExplorationFacing.North => "North",
            ExplorationFacing.West => "West",
            ExplorationFacing.East => "East",
            ExplorationFacing.SouthWest => "SouthWest",
            ExplorationFacing.SouthEast => "SouthEast",
            ExplorationFacing.NorthWest => "NorthWest",
            ExplorationFacing.NorthEast => "NorthEast",
            _ => throw new ArgumentOutOfRangeException(nameof(facing), facing, "Unsupported ExplorationFacing."),
        };

    private static bool ContainsOrdinal(string[] allowed, string candidate)
    {
        for (int i = 0; i < allowed.Length; i++)
        {
            if (string.Equals(allowed[i], candidate, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
