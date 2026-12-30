#nullable enable
using System;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Pure-data Godot Resource declaring gameplay tag strings for a GAS Config Directory.
/// </summary>
[Tool]
[GlobalClass]
public partial class GasTagCatalogResource : Resource
{
    [Export]
    public global::Godot.Collections.Array<string> Tags { get; set; } = new();

    /// <summary>
    /// Extracts raw tag strings in declaration order without mutating this resource.
    /// </summary>
    public string?[] ExtractRawTags()
    {
        global::Godot.Collections.Array<string>? tags = Tags;
        if (tags is null || tags.Count == 0)
        {
            return Array.Empty<string?>();
        }

        var result = new string?[tags.Count];
        for (int i = 0; i < tags.Count; i++)
        {
            result[i] = tags[i];
        }

        return result;
    }

    /// <summary>
    /// Converts this resource into an immutable pure .NET <see cref="GameplayTagCatalog"/>.
    /// </summary>
    public GameplayTagCatalog ToSpec()
    {
        string?[] rawTags = ExtractRawTags();
        if (GameplayTagCatalog.TryCreate(rawTags, out GameplayTagCatalog? catalog, out GasValidationReport report) &&
            catalog is not null)
        {
            return catalog;
        }

        string reason = report.Diagnostics.Count > 0
            ? report.Diagnostics[0].Message
            : "Tag catalog contains invalid tag declarations.";
        throw new InvalidOperationException($"Failed to convert GasTagCatalogResource to GameplayTagCatalog: {reason}");
    }
}
