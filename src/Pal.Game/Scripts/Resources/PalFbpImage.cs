using Godot;

namespace Pal.Game.Resources;

/// <summary>Binary native Godot resource (.res) storing one 320x200 (64,000-byte) 8-bit indexed
/// FBP bitmap for Route C LUT cutscene, title menu, and ending rendering (M9-9 #314).</summary>
[GlobalClass]
public partial class PalFbpImage : Resource
{
    public const int ExpectedWidth = 320;
    public const int ExpectedHeight = 200;
    public const int ExpectedByteLength = ExpectedWidth * ExpectedHeight;

    [Export] public int FbpId { get; set; }
    [Export] public int Width { get; set; } = ExpectedWidth;
    [Export] public int Height { get; set; } = ExpectedHeight;
    [Export] public byte[] Indices { get; set; } = System.Array.Empty<byte>();
    [Export] public string SourceArchive { get; set; } = "fbp.mkf";
    [Export] public string SourceSha256 { get; set; } = "";
    [Export] public string IndicesSha256 { get; set; } = "";
}
