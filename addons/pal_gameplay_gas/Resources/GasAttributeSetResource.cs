#nullable enable
using System;
using System.Collections.Generic;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Pure-data Godot Resource declaring the schema of all attributes in a GAS Config Directory.
/// </summary>
[Tool]
[GlobalClass]
public partial class GasAttributeSetResource : Resource
{
    [Export]
    public global::Godot.Collections.Array<GasAttributeResource> Attributes { get; set; } = new();

    /// <summary>
    /// Converts this resource into an immutable pure .NET <see cref="AttributeSetDefinition"/>.
    /// </summary>
    public AttributeSetDefinition ToSpec()
    {
        global::Godot.Collections.Array<GasAttributeResource>? entries = Attributes;
        if (entries is null || entries.Count == 0)
        {
            return AttributeSetDefinition.Create(Array.Empty<AttributeDefinitionDescriptor>());
        }

        var descriptors = new List<AttributeDefinitionDescriptor>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            GasAttributeResource? entry = entries[i];
            if (entry is null)
            {
                throw new InvalidOperationException(
                    $"GasAttributeSetResource.Attributes[{i}] cannot be null.");
            }

            descriptors.Add(entry.ToDescriptor());
        }

        return AttributeSetDefinition.Create(descriptors);
    }
}
