using System;
using System.IO;
using System.Text;
using Godot;
using Pal.Core.Menu;
using Pal.Game.Resources;

namespace Pal.Game.Rendering;

/// <summary>Batched 8-bit indexed text buffer backed by <see cref="PalRg8FrameBuffer"/> (#415 / M14-4).
/// Rasterizes bitmap glyphs from <see cref="PalDialogueFont"/> into a single reusable RG8
/// <see cref="ImageTexture"/> (R = 8-bit palette index, G = alpha) with zero per-pixel
/// <c>DrawRect(1x1)</c> calls and zero per-frame allocations after warmup.
/// Selected items write <see cref="SelectedBlinkClock.SentinelPaletteIndex"/> (<c>0xF9</c>) so the
/// GPU UI LUT shader animates the 6-color blink via <c>selected_blink_slot</c> with zero CPU rebuilds.</summary>
public sealed class PalIndexedTextBuffer : IDisposable
{
    public const byte DefaultShadowColorIndex = 0x00;

    private readonly byte[] indices;
    private readonly byte[] alpha;
    private readonly PalRg8FrameBuffer frameBuffer = new();
    private ImageTexture? texture;
    private bool dirty = true;
    private bool disposed;

    public int Width { get; }
    public int Height { get; }

    /// <summary>Reusable RG8 texture containing all batched glyphs drawn since the last <see cref="Clear"/>.</summary>
    public ImageTexture Texture => texture ?? throw new ObjectDisposedException(nameof(PalIndexedTextBuffer));

    /// <summary>Number of GPU texture uploads performed by <see cref="Commit"/>.</summary>
    public int UploadCount { get; private set; }

    /// <summary>Number of glyphs rasterized since the last <see cref="Clear"/>.</summary>
    public int DrawnGlyphCount { get; private set; }

    /// <summary>True when pixel data has changed since the last <see cref="Commit"/>.</summary>
    public bool IsDirty => dirty;

    public PalIndexedTextBuffer(int width = PalOffscreenCompositor.LogicalWidth, int height = PalOffscreenCompositor.LogicalHeight)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Width must be positive.");
        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height), "Height must be positive.");

        Width = width;
        Height = height;
        int pixelCount = checked(width * height);
        indices = new byte[pixelCount];
        alpha = new byte[pixelCount];
        texture = PalIndexedTextureFactory.CreateRg8FromIndices(width, height, indices, alpha);
        dirty = false;
    }

    /// <summary>Clears the text buffer to fully transparent pixels and marks it dirty.</summary>
    public void Clear()
    {
        ThrowIfDisposed();
        Array.Clear(indices);
        Array.Clear(alpha);
        DrawnGlyphCount = 0;
        dirty = true;
    }

    /// <summary>Draws <paramref name="text"/> at (<paramref name="x"/>, <paramref name="y"/>) using
    /// <paramref name="colorIndex"/> and optional 3-pixel drop shadow. Fails closed if any rune is
    /// missing from <paramref name="font"/>. Returns the total horizontal pixel advance.</summary>
    public int DrawText(
        PalDialogueFont font,
        string text,
        int x,
        int y,
        byte colorIndex,
        bool withShadow = true,
        byte shadowColorIndex = DefaultShadowColorIndex)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length == 0)
            return 0;

        int cursorX = x;
        foreach (Rune rune in text.EnumerateRunes())
        {
            PalDialogueGlyph glyph = font.GetGlyph(rune.Value);
            RasterizeGlyph(glyph, cursorX, y, colorIndex, withShadow, shadowColorIndex);
            cursorX += glyph.Width;
            DrawnGlyphCount++;
        }

        dirty = true;
        return cursorX - x;
    }

    /// <summary>Draws selected/highlighted text using <see cref="SelectedBlinkClock.SentinelPaletteIndex"/>
    /// (<c>0xF9</c>) so the shared UI LUT shader dynamically maps it to <c>0xF9..0xFE</c> via
    /// <c>selected_blink_slot</c> without rebuilding the text buffer.</summary>
    public int DrawSelectedText(
        PalDialogueFont font,
        string text,
        int x,
        int y,
        bool withShadow = true,
        byte shadowColorIndex = DefaultShadowColorIndex) =>
        DrawText(font, text, x, y, SelectedBlinkClock.SentinelPaletteIndex, withShadow, shadowColorIndex);

    /// <summary>Uploads pending pixel changes to the RG8 <see cref="ImageTexture"/> via
    /// <see cref="PalRg8FrameBuffer"/>. No-op when the buffer is clean.</summary>
    public bool Commit()
    {
        ThrowIfDisposed();
        if (!dirty)
            return false;

        frameBuffer.UpdateTexture(texture!, Width, Height, indices, alpha);
        dirty = false;
        UploadCount++;
        return true;
    }

    /// <summary>Reads back a single pixel's raw (palette index, alpha) pair for deterministic testing.</summary>
    public (byte Index, byte Alpha) GetPixel(int x, int y)
    {
        ThrowIfDisposed();
        if (x < 0 || x >= Width || y < 0 || y >= Height)
            throw new ArgumentOutOfRangeException(nameof(x), $"Pixel ({x}, {y}) is outside {Width}x{Height}.");
        int offset = y * Width + x;
        return (indices[offset], alpha[offset]);
    }

    private void RasterizeGlyph(
        PalDialogueGlyph glyph,
        int originX,
        int originY,
        byte colorIndex,
        bool withShadow,
        byte shadowColorIndex)
    {
        if (withShadow)
        {
            for (int row = 0; row < glyph.Height; row++)
            for (int col = 0; col < glyph.Width; col++)
            {
                if (!glyph.IsSet(col, row))
                    continue;
                int px = originX + col;
                int py = originY + row;
                Plot(px + 1, py, shadowColorIndex);
                Plot(px, py + 1, shadowColorIndex);
                Plot(px + 1, py + 1, shadowColorIndex);
            }
        }

        for (int row = 0; row < glyph.Height; row++)
        for (int col = 0; col < glyph.Width; col++)
        {
            if (!glyph.IsSet(col, row))
                continue;
            Plot(originX + col, originY + row, colorIndex);
        }
    }

    private void Plot(int x, int y, byte colorIndex)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
            return;
        int offset = y * Width + x;
        indices[offset] = colorIndex;
        alpha[offset] = 255;
    }

    private void ThrowIfDisposed()
    {
        if (disposed)
            throw new ObjectDisposedException(nameof(PalIndexedTextBuffer));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        frameBuffer.Dispose();
        texture = null;
    }
}
