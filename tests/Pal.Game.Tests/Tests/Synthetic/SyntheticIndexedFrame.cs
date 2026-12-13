using System;
using System.Linq;
using Godot;
using Pal.Game.Resources;

namespace Pal.Game.Tests.Synthetic;

/// <summary>Pure C# copyright-free 8-bit indexed frame/sprite/dialogue-image generator for
/// component tests and <see cref="SyntheticCampaignFixture"/>.</summary>
public static class SyntheticIndexedFrame
{
    public const string DefaultSourceIdentity = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    public static PalFrame Create(
        int index,
        int width,
        int height,
        byte colorIndex = 1,
        byte alpha = 255,
        int sourceOffset = 0,
        bool createRgbaTexture = false)
    {
        int pixels = checked(width * height);
        var indices = new byte[pixels];
        var alphaPlane = new byte[pixels];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int pos = y * width + x;
                // Deterministic checkerboard pattern so synthetic frames are non-degenerate.
                indices[pos] = (byte)(((colorIndex + ((x ^ y) & 1)) & 0xFE) | 1);
                alphaPlane[pos] = alpha;
            }
        }

        ImageTexture? texture = null;
        if (createRgbaTexture)
        {
            var img = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
            img.Fill(new Color(((colorIndex * 17) % 255) / 255f, 0.45f, 0.65f, alpha / 255f));
            texture = ImageTexture.CreateFromImage(img);
        }

        return new PalFrame
        {
            Index = index,
            SourceOffset = sourceOffset,
            Width = width,
            Height = height,
            Indices = indices,
            Alpha = alphaPlane,
            Texture = texture!,
        };
    }

    public static PalSprite CreateSprite(
        int spriteId,
        int frameCount = 1,
        int width = 16,
        int height = 24,
        byte baseColorIndex = 1,
        bool createRgbaTexture = false)
    {
        var sprite = new PalSprite
        {
            SpriteId = spriteId,
            DecodedByteLength = checked(frameCount * width * height),
            FrameCount = frameCount,
        };
        for (int f = 0; f < frameCount; f++)
        {
            byte color = (byte)(((baseColorIndex + spriteId + f) % 250) + 1);
            sprite.Frames.Add(Create(f, width, height, color, 255, f * 16, createRgbaTexture));
        }
        return sprite;
    }

    public static PalDialogueIndexedImage CreateDialogueImage(
        int width = 16,
        int height = 16,
        byte colorIndex = 2,
        string sourceIdentity = DefaultSourceIdentity)
    {
        int pixels = checked(width * height);
        return new PalDialogueIndexedImage
        {
            Width = width,
            Height = height,
            SourceIdentity = sourceIdentity,
            PaletteIndices = Enumerable.Repeat(colorIndex, pixels).ToArray(),
            Alpha = Enumerable.Repeat((byte)255, pixels).ToArray(),
        };
    }

    public static PalCutsceneSprite CreateCutsceneSprite(
        int spriteId,
        int frameCount = 1,
        int width = 16,
        int height = 16,
        byte colorIndex = 3,
        string sourceIdentity = DefaultSourceIdentity)
    {
        int pixelsPerFrame = checked(width * height);
        var widths = new int[frameCount];
        var heights = new int[frameCount];
        var offsets = new int[frameCount + 1];
        var indices = new byte[checked(frameCount * pixelsPerFrame)];
        var alpha = new byte[indices.Length];

        for (int f = 0; f < frameCount; f++)
        {
            widths[f] = width;
            heights[f] = height;
            offsets[f] = f * pixelsPerFrame;
            Array.Fill(indices, (byte)(((colorIndex + f) % 250) + 1), offsets[f], pixelsPerFrame);
            Array.Fill(alpha, (byte)255, offsets[f], pixelsPerFrame);
        }
        offsets[frameCount] = indices.Length;

        return new PalCutsceneSprite
        {
            SpriteId = spriteId,
            FrameCount = frameCount,
            FrameWidths = widths,
            FrameHeights = heights,
            FramePixelOffsets = offsets,
            IndicesBlob = indices,
            AlphaBlob = alpha,
            SourceArchive = "mgo.mkf",
            SourceSha256 = sourceIdentity,
            SpriteSha256 = sourceIdentity,
        };
    }
}
