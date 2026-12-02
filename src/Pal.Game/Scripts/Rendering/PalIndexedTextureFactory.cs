using System;
using Godot;
using Pal.Core.State;
using Pal.Game.Resources;

namespace Pal.Game.Rendering;

/// <summary>Route C indexed texture and palette conversion utilities.
/// Builds RG8 textures (R = 8-bit palette index, G = alpha) once from existing PalFrame.Indices/Alpha
/// with zero changes to Scripts/Resources/*.tres bindings.</summary>
public static class PalIndexedTextureFactory
{
    public const int PaletteSize = ScreenTransitionSession.PaletteSize;

    /// <summary>Constructs an RG8 ImageTexture from an existing PalFrame's Indices and Alpha arrays.</summary>
    public static ImageTexture CreateRg8FromFrame(PalFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Width <= 0 || frame.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(frame), "PalFrame dimensions must be positive.");

        long expected = (long)frame.Width * frame.Height;
        if (frame.Indices is not null && frame.Alpha is not null
            && frame.Indices.Length == expected && frame.Alpha.Length == expected)
        {
            return CreateRg8FromIndices(frame.Width, frame.Height, frame.Indices, frame.Alpha);
        }

        // Defensive fallback for minimal synthetic frames that lack raw Indices/Alpha arrays:
        // emit an opaque zero-index RG8 texture of the exact frame dimensions.
        var emptyRg = new byte[checked((int)(expected * 2))];
        for (int i = 0; i < expected; i++)
            emptyRg[i * 2 + 1] = 255;
        var fallbackImg = Image.CreateFromData(frame.Width, frame.Height, false, Image.Format.Rg8, emptyRg);
        return ImageTexture.CreateFromImage(fallbackImg);
    }

    /// <summary>Constructs an RG8 ImageTexture directly from raw 8-bit palette indices and optional alpha bytes
    /// (opaque 255 when alpha is empty). Reusable for FBP, RNG, FIRE.MKF, and battle sprites.</summary>
    public static ImageTexture CreateRg8FromIndices(
        int width,
        int height,
        ReadOnlySpan<byte> indices,
        ReadOnlySpan<byte> alpha = default)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Texture dimensions must be positive.");
        int pixelCount = checked(width * height);
        if (indices.Length != pixelCount)
            throw new ArgumentException($"Expected {pixelCount} index bytes, got {indices.Length}.", nameof(indices));
        if (!alpha.IsEmpty && alpha.Length != pixelCount)
            throw new ArgumentException($"Expected {pixelCount} alpha bytes, got {alpha.Length}.", nameof(alpha));

        var rg = new byte[checked(pixelCount * 2)];
        WriteRg8Bytes(rg, pixelCount, indices, alpha);

        var img = Image.CreateFromData(width, height, false, Image.Format.Rg8, rg);
        return ImageTexture.CreateFromImage(img);
    }

    /// <summary>Updates an existing 320x200 (or matching) RG8 ImageTexture in place from 8-bit indices.</summary>
    public static void UpdateRg8FromIndices(
        ImageTexture target,
        int width,
        int height,
        ReadOnlySpan<byte> indices,
        ReadOnlySpan<byte> alpha = default)
    {
        byte[]? rgBuffer = null;
        Image? scratchImage = null;
        UpdateRg8FromIndices(target, width, height, indices, alpha, ref rgBuffer, ref scratchImage);
    }

    /// <summary>Updates an existing RG8 ImageTexture in place while reusing caller-owned <paramref name="rgBuffer"/>
    /// and <paramref name="scratchImage"/> across consecutive same-size updates with zero per-frame allocations.</summary>
    public static void UpdateRg8FromIndices(
        ImageTexture target,
        int width,
        int height,
        ReadOnlySpan<byte> indices,
        ReadOnlySpan<byte> alpha,
        ref byte[]? rgBuffer,
        ref Image? scratchImage)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Texture dimensions must be positive.");
        int pixelCount = checked(width * height);
        if (indices.Length != pixelCount)
            throw new ArgumentException($"Expected {pixelCount} index bytes, got {indices.Length}.", nameof(indices));
        if (!alpha.IsEmpty && alpha.Length != pixelCount)
            throw new ArgumentException($"Expected {pixelCount} alpha bytes, got {alpha.Length}.", nameof(alpha));

        int byteCount = checked(pixelCount * 2);
        if (rgBuffer is null || rgBuffer.Length != byteCount)
            rgBuffer = new byte[byteCount];

        WriteRg8Bytes(rgBuffer, pixelCount, indices, alpha);

        if (scratchImage is null
            || scratchImage.GetWidth() != width
            || scratchImage.GetHeight() != height
            || scratchImage.GetFormat() != Image.Format.Rg8)
        {
            scratchImage = Image.CreateFromData(width, height, false, Image.Format.Rg8, rgBuffer);
        }
        else
        {
            scratchImage.SetData(width, height, false, Image.Format.Rg8, rgBuffer);
        }

        target.Update(scratchImage);
    }

    private static void WriteRg8Bytes(byte[] destination, int pixelCount, ReadOnlySpan<byte> indices, ReadOnlySpan<byte> alpha)
    {
        if (alpha.IsEmpty)
        {
            for (int i = 0; i < pixelCount; i++)
            {
                destination[i * 2] = indices[i];
                destination[i * 2 + 1] = 255;
            }
        }
        else
        {
            for (int i = 0; i < pixelCount; i++)
            {
                destination[i * 2] = indices[i];
                destination[i * 2 + 1] = alpha[i];
            }
        }
    }

    public static PaletteRgb[] FromRgbBytes(ReadOnlySpan<byte> rgb768)
    {
        if (rgb768.Length != PaletteSize * 3)
            throw new ArgumentException($"Expected {PaletteSize * 3} RGB bytes, got {rgb768.Length}.", nameof(rgb768));
        var result = new PaletteRgb[PaletteSize];
        for (int i = 0; i < PaletteSize; i++)
            result[i] = new PaletteRgb(rgb768[i * 3], rgb768[i * 3 + 1], rgb768[i * 3 + 2]);
        return result;
    }

    public static PaletteRgb[] ToPaletteRgb(ReadOnlySpan<Color> colors)
    {
        if (colors.Length != PaletteSize)
            throw new ArgumentException($"Expected {PaletteSize} palette colors, got {colors.Length}.", nameof(colors));
        var result = new PaletteRgb[PaletteSize];
        for (int i = 0; i < PaletteSize; i++)
        {
            result[i] = new PaletteRgb(
                (byte)Math.Clamp((int)MathF.Round(colors[i].R * 255f), 0, 255),
                (byte)Math.Clamp((int)MathF.Round(colors[i].G * 255f), 0, 255),
                (byte)Math.Clamp((int)MathF.Round(colors[i].B * 255f), 0, 255));
        }
        return result;
    }

    public static Color[] ToColors(ReadOnlySpan<PaletteRgb> palette)
    {
        if (palette.Length != PaletteSize)
            throw new ArgumentException($"Expected {PaletteSize} palette entries, got {palette.Length}.", nameof(palette));
        var result = new Color[PaletteSize];
        for (int i = 0; i < PaletteSize; i++)
            result[i] = new Color(palette[i].R / 255f, palette[i].G / 255f, palette[i].B / 255f, 1f);
        return result;
    }
}

/// <summary>Reusable RG8 pixel buffer and Godot Image holder for consecutive same-size texture updates
/// (e.g. 320x200 cutscene frames and battle persistent background baking) with zero per-frame allocations.</summary>
public sealed class PalRg8FrameBuffer : IDisposable
{
    private byte[]? rgBuffer;
    private Image? scratchImage;

    public byte[]? Buffer => rgBuffer;
    public Image? Image => scratchImage;

    public void UpdateTexture(
        ImageTexture target,
        int width,
        int height,
        ReadOnlySpan<byte> indices,
        ReadOnlySpan<byte> alpha = default)
    {
        PalIndexedTextureFactory.UpdateRg8FromIndices(
            target,
            width,
            height,
            indices,
            alpha,
            ref rgBuffer,
            ref scratchImage);
    }

    public void Dispose()
    {
        // Drop C# references so Godot's RefCounted lifecycle releases Image safely without racing GC finalizers.
        scratchImage = null;
        rgBuffer = null;
    }
}
