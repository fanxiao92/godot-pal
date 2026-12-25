using Pal.Core;
using Pal.Core.Dialogue;

namespace Pal.Extract;

// AssetRoot is optional on the wire (#714). The current PalAssetPackManifest exports only kind and signature.
public sealed record GodotPackManifestData(string PackKind, string PrepareSignature, string? AssetRoot = null);

public sealed record GodotDialogueMessageRangeData(int StartMessageId, int EndMessageId)
{
    public IReadOnlyList<DialogueMessagePart> Entries { get; init; } = [];
}

public sealed record GodotDialogueLanguageData(
    int FormatVersion,
    string Language,
    IReadOnlyList<GodotDialogueMessageRangeData> MessageRanges,
    IReadOnlyDictionary<int, string> Words);

public sealed record GodotCampaignStoreData(int StoreId, IReadOnlyList<int> Items);

public static partial class GodotBinaryResourceReader
{
    // The general resource reader also accepts RSRC. External packs require an actual compressed entry
    // owned by this directory, then the same typed projection (including script identity and optional root).
    public static GodotPackManifestData? ReadExternalPackManifest(Stream stream, GdpcManifest directory,
        IReadOnlySet<GdpcEntry> nonCanonicalEntries, string packFileName)
    {
        var index = new ExternalAssetPackPolicy.PackManifestIndex(packFileName);
        foreach (var entry in directory.Entries)
            index.Visit(entry.Path, entry.Offset, entry.Size, entry.Flags, nonCanonicalEntries.Contains(entry));
        if (index.SeekManifest(stream, directory.FileBase) is not int size) return null;
        byte[] bytes = new byte[size];
        stream.ReadExactly(bytes);
        try
        {
            return ReadPackManifest(bytes);
        }
        catch (InvalidDataException)
        {
            // Reader diagnostics can contain untrusted strings. Report only the canonical contract.
            throw index.InvalidManifest();
        }
    }

    public static GodotPackManifestData ReadPackManifest(ReadOnlySpan<byte> data)
    {
        GodotInternalResource main = ReadTyped(data, "PalAssetPackManifest").MainResource;
        string kind = StringField(main, "PackKind");
        if (!kind.Equals(ExternalAssetPackPolicy.AssetsPackKind, StringComparison.OrdinalIgnoreCase) &&
            !kind.Equals(ExternalAssetPackPolicy.AudioPackKind, StringComparison.OrdinalIgnoreCase) &&
            !kind.Equals(ExternalAssetPackPolicy.PatchPackKind, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsupported manifest PackKind.");
        string signature = StringField(main, "PrepareSignature");
        if (string.IsNullOrWhiteSpace(signature))
            throw new InvalidDataException("Manifest PrepareSignature is empty.");
        string? root = main.Properties.ContainsKey("AssetRoot") ? StringField(main, "AssetRoot") : null;
        if (root is not null && root != ExternalAssetPackPolicy.CanonicalAssetRootUri)
            throw new InvalidDataException("Unsupported manifest AssetRoot.");
        return new GodotPackManifestData(kind, signature, root);
    }

    public static GodotDialogueLanguageData ReadDialogueLanguage(ReadOnlySpan<byte> data)
    {
        var resource = ReadTyped(data, "PalDialogueLanguage");
        var main = resource.MainResource;
        int version = IntField(main, "FormatVersion", 1);
        if (version != 1) throw new InvalidDataException($"Unsupported dialogue FormatVersion {version}.");
        string language = StringField(main, "Language", "zh-Hans");
        if (language is not ("zh-Hans" or "en")) throw new InvalidDataException("Unsupported dialogue Language.");

        var ranges = new List<GodotDialogueMessageRangeData>();
        var seen = new HashSet<(int, int)>();
        foreach (var range in Children(resource, main, "Messages", "PalDialogueMessageRange"))
        {
            int start = IntField(range, "StartMessageId");
            int end = IntField(range, "EndMessageId");
            if (!seen.Add((start, end))) throw new InvalidDataException($"Duplicate Messages range {start}..{end}.");
            var parts = new List<DialogueMessagePart>();
            foreach (var entry in Children(resource, range, "Entries", "PalDialogueMessageEntry"))
            {
                string text = StringField(entry, "Text", "");
                parts.Add(IntField(entry, "Kind") switch
                {
                    0 => DialogueMessagePart.FromText(text),
                    1 => DialogueMessagePart.Clear,
                    _ => throw new InvalidDataException("Unsupported dialogue entry Kind."),
                });
            }

            // Apply the same WORD interval and non-empty entry invariants as the runtime.
            var block = new DialogueMessageBlock(start, end, parts);
            ranges.Add(new GodotDialogueMessageRangeData(start, end) { Entries = block.Parts });
        }

        var words = new Dictionary<int, string>();
        if (main.Properties.TryGetValue("Words", out var value))
        {
            if (!value.TryGetDictionary(out var entries)) throw new InvalidDataException("Words must be a Dictionary.");
            foreach (var (key, word) in entries)
            {
                if (!key.TryGetInt32(out int id) || id is < 0 or > ushort.MaxValue || word.TypeId != VariantString
                    || !word.TryGetString(out string text) || !words.TryAdd(id, text))
                    throw new InvalidDataException("Words requires unique WORD IDs and string values.");
            }
        }

        return new GodotDialogueLanguageData(version, language, ranges, words);
    }

    public static IReadOnlyList<GodotCampaignStoreData> ReadCampaignStores(ReadOnlySpan<byte> data)
    {
        var resource = ReadTyped(data, "PalCampaignData");
        int version = IntField(resource.MainResource, "FormatVersion");
        if (version != 1) throw new InvalidDataException($"Unsupported campaign FormatVersion {version}.");
        bool faithful = StringField(resource.MainResource, "Profile", "") switch
        {
            CampaignDataExporter.ProfileName => true,
            "" or "synthetic-test" => false,
            _ => throw new InvalidDataException("Unsupported campaign Profile."),
        };
        var stores = new List<GodotCampaignStoreData>();
        var seen = new HashSet<int>();
        foreach (var store in Children(resource, resource.MainResource, "Stores", "PalCampaignStore"))
        {
            int id = IntField(store, "StoreId");
            if (id is < 0 or > ushort.MaxValue || !seen.Add(id))
                throw new InvalidDataException($"Invalid or duplicate StoreId {id}.");
            int[] items = [];
            if (store.Properties.TryGetValue("Items", out var value) && (!value.TryGetPackedInt32Array(out items)
                || items.Length > 9 || items.Any(item => item is < 0 or > ushort.MaxValue)))
                throw new InvalidDataException($"Store {id} Items must be a PackedInt32Array of at most nine WORDs.");
            if (faithful && items.Length != 9)
                throw new InvalidDataException($"Store {id} Items must contain exactly nine WORDs for faithful-campaign.");
            stores.Add(new GodotCampaignStoreData(id, items));
        }
        // GetAlchemyItems consumes the first record, not a lookup by StoreId.
        if (faithful && (stores.Count == 0 || stores[0].StoreId != 0))
            throw new InvalidDataException("faithful-campaign Stores must start with StoreId 0.");
        return stores;
    }

    private static GodotBinaryResource ReadTyped(ReadOnlySpan<byte> data, string expected)
    {
        var resource = Read(data);
        if (resource.ResourceType != "Resource" || (resource.ScriptClass is not null && resource.ScriptClass != expected))
            throw new InvalidDataException($"Expected {expected} resource header.");
        RequireIdentity(resource, resource.MainResource, expected, "main");
        return resource;
    }

    private static void RequireIdentity(GodotBinaryResource resource, GodotInternalResource item, string expected,
        string field)
    {
        if (item.Type != "Resource") throw new InvalidDataException($"{field} must be a {expected} Resource.");
        if (!item.Properties.TryGetValue("script", out var script))
            throw new InvalidDataException($"{field} has no {expected} script identity.");

        if (!script.TryGetObjectReference(out var reference) || reference.Kind != GodotObjectRefKind.ExternalResourceIndex)
            throw new InvalidDataException($"{field} must reference an external {expected} script.");
        var external = resource.ExternalResources[reference.Index];
        if (external.Type is not ("Script" or "CSharpScript") || external.Path != $"res://Scripts/Resources/{expected}.cs")
            throw new InvalidDataException($"{field} references the wrong script; expected {expected}.");
    }

    private static IEnumerable<GodotInternalResource> Children(GodotBinaryResource resource, GodotInternalResource parent,
        string field, string expected)
    {
        if (!parent.Properties.TryGetValue(field, out var variant)) yield break;
        if (!variant.TryGetArray(out var items)) throw new InvalidDataException($"{field} must be an Array.");
        foreach (var item in items)
        {
            if (!item.TryGetObjectReference(out var reference) || reference.Kind != GodotObjectRefKind.InternalResource
                || reference.Index == resource.InternalResources.Count - 1)
                throw new InvalidDataException($"{field} must refer to a {expected} subresource, not the main or an external resource.");
            var child = resource.InternalResources[reference.Index];
            RequireIdentity(resource, child, expected, field);
            yield return child;
        }
    }

    // ResourceSaver may omit a default value. A present but malformed value must never use that default.
    private static int IntField(GodotInternalResource item, string field, int fallback = 0)
    {
        if (!item.Properties.TryGetValue(field, out var value)) return fallback;
        return value.TryGetInt32(out int result) ? result : throw new InvalidDataException($"{field} must be an Int32.");
    }

    private static string StringField(GodotInternalResource item, string field, string? fallback = null)
    {
        if (!item.Properties.TryGetValue(field, out var value))
            return fallback ?? throw new InvalidDataException($"Missing string property {field}.");
        return value.TypeId == VariantString && value.TryGetString(out string result)
            ? result : throw new InvalidDataException($"{field} must be a string.");
    }
}
