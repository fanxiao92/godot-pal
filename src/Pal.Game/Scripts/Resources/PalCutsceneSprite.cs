using System;
using Godot;

namespace Pal.Game.Resources;

/// <summary>Zero-copy view of one 8-bit indexed frame in a <see cref="PalCutsceneSprite"/>.</summary>
public readonly record struct PalCutsceneSpriteFrame(
    int Width,
    int Height,
    ReadOnlyMemory<byte> Indices,
    ReadOnlyMemory<byte> Alpha);

/// <summary>Binary native Godot resource (.res) storing one MGO cutscene/title/ending sprite
/// (e.g. 0x47 title text, 0x49 white crane, 571/572 ending beast/girl, 0x27b petals)
/// with authoritative 8-bit palette indices and alpha planes (M9-9 #314).</summary>
[GlobalClass]
public partial class PalCutsceneSprite : Resource
{
    [Export] public int SpriteId { get; set; }
    [Export] public int FrameCount { get; set; }
    [Export] public int[] FrameWidths { get; set; } = System.Array.Empty<int>();
    [Export] public int[] FrameHeights { get; set; } = System.Array.Empty<int>();
    /// <summary>Prefix-sum pixel offsets of length FrameCount + 1 indexing into <see cref="IndicesBlob"/> and <see cref="AlphaBlob"/>.</summary>
    [Export] public int[] FramePixelOffsets { get; set; } = System.Array.Empty<int>();
    [Export] public byte[] IndicesBlob { get; set; } = System.Array.Empty<byte>();
    [Export] public byte[] AlphaBlob { get; set; } = System.Array.Empty<byte>();
    [Export] public string SourceArchive { get; set; } = "mgo.mkf";
    [Export] public string SourceSha256 { get; set; } = "";
    [Export] public string SpriteSha256 { get; set; } = "";

    public PalCutsceneSpriteFrame GetFrame(int frameIndex)
    {
        if (frameIndex < 0 || frameIndex >= FrameCount)
            throw new ArgumentOutOfRangeException(nameof(frameIndex), $"Frame index {frameIndex} out of range [0..{FrameCount - 1}].");
        int width = FrameWidths[frameIndex];
        int height = FrameHeights[frameIndex];
        int start = FramePixelOffsets[frameIndex];
        int end = FramePixelOffsets[frameIndex + 1];
        int expected = checked(width * height);
        if (end - start != expected)
            throw new InvalidOperationException($"PalCutsceneSprite {SpriteId} frame {frameIndex}: pixel span {end - start} != {expected}.");
        return new PalCutsceneSpriteFrame(
            width,
            height,
            IndicesBlob.AsMemory(start, expected),
            AlphaBlob.AsMemory(start, expected));
    }
}
