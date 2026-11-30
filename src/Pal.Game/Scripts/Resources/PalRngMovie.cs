using System;
using System.Collections.Generic;
using Godot;

namespace Pal.Game.Resources;

/// <summary>Binary native Godot resource (.res) storing one unpacked PAL RNG movie as raw
/// YJ2-decompressed differential frame bytecodes (never expanded into RGBA).
/// Purely additive (M9-9 #314); independent of PalWorldManifest.</summary>
[GlobalClass]
public partial class PalRngMovie : Resource
{
    [Export] public int MovieId { get; set; }
    [Export] public int Width { get; set; } = 320;
    [Export] public int Height { get; set; } = 200;
    [Export] public int FrameCount { get; set; }
    /// <summary>Prefix-sum offsets of length FrameCount + 1 indexing into <see cref="FrameBytecodeBlob"/>.</summary>
    [Export] public int[] FrameOffsets { get; set; } = System.Array.Empty<int>();
    [Export] public byte[] FrameBytecodeBlob { get; set; } = System.Array.Empty<byte>();
    [Export] public string SourceArchive { get; set; } = "rng.mkf";
    [Export] public string SourceSha256 { get; set; } = "";
    [Export] public string BinarySha256 { get; set; } = "";

    /// <summary>Returns zero-copy ReadOnlyMemory slices for each frame's raw differential bytecode,
    /// ready for consumption by <see cref="Pal.Core.Cutscene.RngPlaybackSession"/>.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> GetFrameBytecodes()
    {
        if (FrameCount == 0)
            return System.Array.Empty<ReadOnlyMemory<byte>>();
        if (FrameOffsets is null || FrameOffsets.Length != FrameCount + 1)
            throw new InvalidOperationException($"PalRngMovie {MovieId}: FrameOffsets length must be FrameCount + 1 ({FrameCount + 1}).");

        byte[] blob = FrameBytecodeBlob ?? System.Array.Empty<byte>();
        var result = new ReadOnlyMemory<byte>[FrameCount];
        for (int i = 0; i < FrameCount; i++)
        {
            int start = FrameOffsets[i];
            int end = FrameOffsets[i + 1];
            if (start < 0 || end < start || end > blob.Length)
                throw new InvalidOperationException($"PalRngMovie {MovieId}: invalid frame {i} bounds [{start}..{end}] for blob length {blob.Length}.");
            result[i] = end == start ? ReadOnlyMemory<byte>.Empty : blob.AsMemory(start, end - start);
        }
        return result;
    }
}
