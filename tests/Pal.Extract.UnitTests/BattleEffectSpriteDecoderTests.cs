using System.Buffers.Binary;
using System.Security.Cryptography;
using Pal.Extract;
using Xunit;

namespace Pal.Extract.Tests;

// DATA.MKF chunk 10 (lpEffectSprite, M9-8 #313): uncompressed PAL sprite containing
// 3-frame normal attack effect groups (attackEffectIndex * 3) and 10-frame cast startup
// groups (preMagicEffectIndex * 10 + 15) read via PAL_MKFReadChunk(..., 10, fpDATA).
public sealed class BattleEffectSpriteDecoderTests
{
    private static byte[] BuildUncompressedSprite(int frameCount, bool includeExtraSentinelZero = true)
    {
        int tableWords = frameCount + (includeExtraSentinelZero ? 1 : 0);
        int headerBytes = tableWords * 2;
        const int frameBytes = 6;
        byte[] buffer = new byte[headerBytes + frameCount * frameBytes];
        for (int i = 0; i < frameCount; i++)
        {
            int byteOffset = headerBytes + i * frameBytes;
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(i * 2), (ushort)(byteOffset / 2));
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(byteOffset), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(byteOffset + 2), 1);
            buffer[byteOffset + 4] = 1;
            buffer[byteOffset + 5] = (byte)((i % 250) + 1);
        }
        if (includeExtraSentinelZero)
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(frameCount * 2), 0);
        return buffer;
    }

    [Fact]
    public void Decode_uncompressed_chunk10_preserves_attack_and_pre_magic_frames()
    {
        // 15 attack frames (5 groups * 3) + 10 pre-magic startup frames = 25 nominal frames.
        byte[] raw = BuildUncompressedSprite(25, includeExtraSentinelZero: true);

        var sprite = BattleEffectSpriteDecoder.Decode(raw, maximumPixels: 1024);

        Assert.Equal(10, BattleEffectSpriteDecoder.DataMkfChunkIndex);
        Assert.Equal(3, BattleEffectSpriteDecoder.AttackFrameCount);
        Assert.Equal(15, BattleEffectSpriteDecoder.PreMagicFrameOffset);
        Assert.Equal(10, BattleEffectSpriteDecoder.PreMagicFrameCount);
        Assert.Equal(raw.Length, sprite.DecodedByteLength);
        Assert.Equal(25, sprite.FrameCount);
        Assert.Equal(25, sprite.Frames.Length);

        var (atkStart, atkCount) = BattleEffectSpriteDecoder.GetAttackFrameRange(attackEffectIndex: 2);
        Assert.Equal((6, 3), (atkStart, atkCount));
        Assert.Equal(new byte[] { 7 }, sprite.Frames[atkStart].Pixels);

        var (preStart, preCount) = BattleEffectSpriteDecoder.GetPreMagicFrameRange(preMagicEffectIndex: 0);
        Assert.Equal((15, 10), (preStart, preCount));
        Assert.Equal(new byte[] { 16 }, sprite.Frames[preStart].Pixels);
        Assert.Equal(new byte[] { 25 }, sprite.Frames[preStart + preCount - 1].Pixels);
    }

    [Fact]
    public void Describe_effect_chunk_and_sprite_use_uncompressed_raw_metadata()
    {
        byte[] raw = BuildUncompressedSprite(13, includeExtraSentinelZero: true);
        var sprite = BattleEffectSpriteDecoder.Decode(raw, maximumPixels: 1024);

        var chunkEntry = BattleEffectSpriteDecoder.DescribeChunk(10, raw, sprite);
        Assert.Equal(10, (int)chunkEntry["index"]!);
        Assert.Equal(raw.Length, (int)chunkEntry["byteLength"]!);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(raw)), (string)chunkEntry["sha256"]!);
        Assert.Equal("raw", (string)chunkEntry["compression"]!);
        Assert.Equal(13, (int)chunkEntry["frameCount"]!);
        Assert.Equal("sprites/10.json", (string)chunkEntry["sprite"]!);

        var spriteDoc = BattleEffectSpriteDecoder.DescribeSprite(10, "data.mkf", sprite);
        Assert.Equal(10, (int)spriteDoc["chunk"]!);
        Assert.Equal("data.mkf", (string)spriteDoc["source"]!["archive"]!);
        Assert.Equal("uncompressed", (string)spriteDoc["source"]!["encoding"]!);
        Assert.Equal("PAL sprite WORD offset table + RLE frames", (string)spriteDoc["source"]!["frameLayout"]!);
        Assert.Equal(13, spriteDoc["frames"]!.AsArray().Count);

        var empty = BattleEffectSpriteDecoder.DescribeChunk(10, [], null);
        Assert.Equal("empty", (string)empty["compression"]!);
    }

    [Fact]
    public void Decode_rejects_empty_or_malformed_uncompressed_sprite()
    {
        Assert.Throws<InvalidDataException>(() => BattleEffectSpriteDecoder.Decode([], 1024));
        Assert.Throws<InvalidDataException>(() => BattleEffectSpriteDecoder.Decode([4, 0, 8, 0], 1024));
    }

    [Fact]
    public void BattleImageExporter_recognizes_effect_archive()
    {
        Assert.True(BattleImageExporter.IsKnownArchive("effect"));
    }
}
