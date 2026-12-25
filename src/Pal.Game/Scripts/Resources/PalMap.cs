using Godot;
using Godot.Collections;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalMap : Resource
{
    [Export] public int MapId { get; set; } = 0;
    [Export] public int Width { get; set; } = 64;
    [Export] public int Height { get; set; } = 128;
    [Export] public int HalfRows { get; set; } = 2;
    [Export] public int DecodedByteLength { get; set; } = 65536;
    [Export] public string CellOrder { get; set; } = "[y,x,h]";
    [Export] public Dictionary Source { get; set; } = new();
    [Export] public Dictionary Coordinates { get; set; } = new();
    [Export] public Dictionary PreviewMetadata { get; set; } = new();
    [Export] public Texture2D Preview { get; set; } = null!;
    [Export] public PalTiles Tiles { get; set; } = null!;
    // Godot's PackedInt32Array stores the original [y,x,h] DWORDs; preserve bit 31 via unchecked casts.
    [Export] public int[] RawCells { get; set; } = System.Array.Empty<int>();
}
