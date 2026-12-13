using Godot;
using Godot.Collections;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Pal.Game.Editor;

/// <summary>Converts descriptive source/coordinate JSON metadata into native Godot Variant dictionaries
/// during offline preparation. Never referenced by runtime scripts.</summary>
internal static class PreparationJsonMetadata
{
    internal static Dictionary FromJson(JsonElement element)
    {
        var result = new Dictionary();
        foreach (var p in element.EnumerateObject()) result[p.Name] = Value(p.Value);
        return result;
    }

    private static Variant Value(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => FromJson(element),
        JsonValueKind.Array => new Godot.Collections.Array(element.EnumerateArray().Select(Value)),
        JsonValueKind.String => element.GetString()!,
        JsonValueKind.Number => element.GetInt64(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => default,
        _ => throw new InvalidDataException("unsupported metadata value"),
    };
}
