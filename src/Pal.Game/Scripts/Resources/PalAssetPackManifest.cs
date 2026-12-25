using Godot;
using Pal.Core;

namespace Pal.Game.Resources;

/// <summary>Native Godot Resource metadata manifest embedded inside external asset packs
/// (<c>pal-assets.pck</c>, <c>pal-audio.pck</c>, and optional <c>pal-patch-*.pck</c>)
/// for versionless native validation (ADR-0019).</summary>
[GlobalClass]
public partial class PalAssetPackManifest : Resource
{
    // PAL0006: keep C# defaults at "" so Godot serialization always emits explicit keys.
    [Export] public string PackKind { get; set; } = "";
    [Export] public string PrepareSignature { get; set; } = "";

    // AssetRoot is optional on the wire. Validate it when supplied without adding an exported field.
    internal bool HasValidRoot { get; private set; } = true;

    public override bool _Set(StringName property, Variant value)
    {
        if (property != "AssetRoot") return base._Set(property, value);
        HasValidRoot = value.VariantType == Variant.Type.String && value.AsString() == ExternalAssetPackPolicy.CanonicalAssetRootUri;
        return true;
    }
}
