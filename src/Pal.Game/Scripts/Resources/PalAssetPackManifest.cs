using Godot;

namespace Pal.Game.Resources;

/// <summary>Native Godot Resource metadata manifest embedded inside external asset packs
/// (<c>pal-assets.pck</c>, <c>pal-audio.pck</c>, and optional <c>pal-patch-*.pck</c>)
/// so runtime mounting enforces strict version compatibility with zero JSON (M11-1 #357, ADR-0010).</summary>
[GlobalClass]
public partial class PalAssetPackManifest : Resource
{
    // PAL0006: keep C# defaults at 0 / "" so Godot .tres serialization always emits explicit keys.
    [Export] public int FormatVersion { get; set; } = 0;
    [Export] public string PackKind { get; set; } = "";
    [Export] public string PrepareSignature { get; set; } = "";
}
