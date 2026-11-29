using System.Text.Json.Nodes;

namespace Pal.Extract;

/// <summary>
/// Decodes DATA.MKF chunk 10 (g_Battle.lpEffectSprite, battle.c:1788-1790): an uncompressed PAL sprite
/// (WORD offset table + RLE frames) holding 3-frame normal attack effect groups (attackEffectIndex * 3,
/// fight.c:2055/2133) and 10-frame cast startup groups (preMagicEffectIndex * 10 + 15, fight.c:2387-2396).
/// </summary>
public static class BattleEffectSpriteDecoder
{
    /// <summary>DATA.MKF chunk index for g_Battle.lpEffectSprite (battle.c:1790).</summary>
    public const int DataMkfChunkIndex = 10;

    /// <summary>Consecutive frames per normal attack effect group (fight.c:2055/2133).</summary>
    public const int AttackFrameCount = 3;

    /// <summary>Base frame offset for cast startup (pre-magic) effect groups (fight.c:2389).</summary>
    public const int PreMagicFrameOffset = 15;

    /// <summary>Consecutive frames per cast startup (pre-magic) effect group (fight.c:2388/2394).</summary>
    public const int PreMagicFrameCount = 10;

    /// <summary>Returns the (startFrame, frameCount) range in lpEffectSprite for a normal attack effect group.</summary>
    public static (int StartFrame, int FrameCount) GetAttackFrameRange(int attackEffectIndex)
    {
        if (attackEffectIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(attackEffectIndex));
        return (attackEffectIndex * AttackFrameCount, AttackFrameCount);
    }

    /// <summary>Returns the (startFrame, frameCount) range in lpEffectSprite for a cast startup (pre-magic) group.</summary>
    public static (int StartFrame, int FrameCount) GetPreMagicFrameRange(int preMagicEffectIndex)
    {
        if (preMagicEffectIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(preMagicEffectIndex));
        return (preMagicEffectIndex * PreMagicFrameCount + PreMagicFrameOffset, PreMagicFrameCount);
    }

    /// <exception cref="InvalidDataException">Chunk is not a decodable uncompressed PAL effect sprite.</exception>
    public static DecodedBattleSprite Decode(ReadOnlySpan<byte> chunk, int maximumPixels)
    {
        if (chunk.Length == 0)
            throw new InvalidDataException("Effect sprite chunk is empty.");
        return BattleImageDecoder.DecodeSpriteBuffer(chunk.ToArray(), maximumPixels);
    }

    /// <summary>index.json manifest entry for uncompressed DATA.MKF chunk 10.</summary>
    public static JsonObject DescribeChunk(int index, ReadOnlySpan<byte> chunk, DecodedBattleSprite? sprite) =>
        BattleImageDecoder.DescribeChunk(index, chunk, sprite, chunk.Length == 0 ? "empty" : "raw");

    /// <summary>sprites/10.json document for uncompressed DATA.MKF chunk 10.</summary>
    public static JsonObject DescribeSprite(int chunkIndex, string archiveName, DecodedBattleSprite sprite) =>
        BattleImageDecoder.DescribeSprite(chunkIndex, archiveName, sprite, "uncompressed", "PAL sprite WORD offset table + RLE frames");
}
