using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using Pal.Game.Resources;

namespace Pal.Game.Rendering;

/// <summary>One cached RG8 indexed UI slice (R = 8-bit palette index, G = alpha) ready for shared LUT rendering.</summary>
public readonly record struct PalUiSlice(
    int FrameIndex,
    ImageTexture Texture,
    int Width,
    int Height);

/// <summary>Shared RG8 indexed slice table wrapping <c>gpSpriteUI</c> (<c>DATA.MKF</c> chunk 9) or any
/// <see cref="PalSprite"/> (#415 / M14-4). Lazily builds and caches RG8 <see cref="ImageTexture"/> slices
/// so all overlay UI views share the same GPU textures with zero per-frame rebuilding.</summary>
public sealed class PalUiSpriteSheet
{
    // Well-known gpSpriteUI (DATA.MKF chunk 9) frame indices from reference/sdlpal/ui.c & uibattle.c
    public const int BoxStyle0Start = 0;       // 0..8  (3x3 nine-slice style 0)
    public const int BoxStyle1Start = 9;       // 9..17 (3x3 nine-slice style 1)
    public const int YellowDigitsStart = 19;   // 19..28 (0..9 yellow digits)
    public const int BlueDigitsStart = 29;     // 29..38 (0..9 blue digits)
    public const int SingleLineLeft = 44;      // 44..46 (single-line box left/mid/right)
    public const int SingleLineMid = 45;
    public const int SingleLineRight = 46;
    public const int LevelUpArrow = 47;
    public const int CyanDigitsStart = 56;     // 56..65 (0..9 cyan digits)
    public const int BattleTargetArrowStart = 66; // 66..69
    public const int CursorInactive = 67;
    public const int CursorActive = 69;
    public const int ItemPreviewBox = 70;

    private readonly PalSprite sourceSprite;
    private readonly Dictionary<int, PalUiSlice> cache = new();

    public int SpriteId => sourceSprite.SpriteId;
    public int FrameCount => sourceSprite.Frames.Count;
    public int CachedSliceCount => cache.Count;

    public PalUiSpriteSheet(PalSprite sourceSprite)
    {
        ArgumentNullException.ThrowIfNull(sourceSprite);
        this.sourceSprite = sourceSprite;
    }

    public bool HasFrame(int frameIndex) =>
        frameIndex >= 0
        && frameIndex < sourceSprite.Frames.Count
        && sourceSprite.Frames[frameIndex] is { Width: > 0, Height: > 0 } frame
        && frame.Index == frameIndex;

    /// <summary>Returns the cached RG8 slice for <paramref name="frameIndex"/>, failing closed with
    /// <see cref="InvalidDataException"/> if the frame is missing or invalid.</summary>
    public PalUiSlice GetSlice(int frameIndex)
    {
        if (TryGetSlice(frameIndex, out var slice))
            return slice;
        throw new InvalidDataException(
            $"UI sprite {sourceSprite.SpriteId} is missing required frame {frameIndex} (available frames: {sourceSprite.Frames.Count}).");
    }

    public bool TryGetSlice(int frameIndex, out PalUiSlice slice)
    {
        if (cache.TryGetValue(frameIndex, out slice))
        {
            PalAssetConsumptionProbe.RecordUiSlice(frameIndex);
            return true;
        }

        if (!HasFrame(frameIndex))
        {
            slice = default;
            return false;
        }

        PalFrame frame = sourceSprite.Frames[frameIndex];
        ImageTexture rg8 = PalIndexedTextureFactory.CreateRg8FromFrame(frame);
        slice = new PalUiSlice(frameIndex, rg8, frame.Width, frame.Height);
        cache[frameIndex] = slice;
        PalAssetConsumptionProbe.RecordUiSlice(frameIndex);
        return true;
    }
}
