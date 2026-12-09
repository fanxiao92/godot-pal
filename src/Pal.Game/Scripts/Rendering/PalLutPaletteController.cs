using System;
using Godot;
using Pal.Core.State;

namespace Pal.Game.Rendering;

/// <summary>Owns the shared 256x1 RGBA8 LUT texture for Route C rendering.
/// Each palette update writes only 1 KB (Image.SetData + ImageTexture.Update) and keeps
/// both PaletteRgb and Godot Color[] views synchronized for UI/dialogue _activePalette[index] lookup.</summary>
public sealed class PalLutPaletteController : IDisposable
{
    public const int PaletteSize = ScreenTransitionSession.PaletteSize;

    private readonly byte[] lutRgba = new byte[PaletteSize * 4];
    private readonly PaletteRgb[] activePalette = new PaletteRgb[PaletteSize];
    private readonly Color[] activeColors = new Color[PaletteSize];
    private Image? lutImage;
    private ImageTexture? lutTexture;
    private bool disposed;

    public ImageTexture LutTexture => lutTexture ?? throw new ObjectDisposedException(nameof(PalLutPaletteController));
    public ReadOnlySpan<PaletteRgb> ActivePalette => activePalette;
    public Color[] ActiveColors => activeColors;
    public int LutUpdateCount { get; private set; }

    public PalLutPaletteController()
    {
        lutImage = Image.CreateEmpty(PaletteSize, 1, false, Image.Format.Rgba8);
        for (int i = 0; i < PaletteSize; i++)
        {
            lutRgba[i * 4 + 3] = 255;
            activeColors[i] = new Color(0f, 0f, 0f, 1f);
        }
        lutImage.SetData(PaletteSize, 1, false, Image.Format.Rgba8, lutRgba);
        lutTexture = ImageTexture.CreateFromImage(lutImage);
    }

    public PaletteRgb[] CopyActivePalette()
    {
        var copy = new PaletteRgb[PaletteSize];
        Array.Copy(activePalette, copy, PaletteSize);
        return copy;
    }

    public Color[] CopyActiveColors()
    {
        var copy = new Color[PaletteSize];
        Array.Copy(activeColors, copy, PaletteSize);
        return copy;
    }

    public void SetPalette(ReadOnlySpan<PaletteRgb> palette)
    {
        if (disposed) throw new ObjectDisposedException(nameof(PalLutPaletteController));
        if (palette.Length != PaletteSize)
            throw new ArgumentException($"Expected {PaletteSize} palette entries, got {palette.Length}.", nameof(palette));

        for (int i = 0; i < PaletteSize; i++)
        {
            var c = palette[i];
            activePalette[i] = c;
            activeColors[i] = new Color(c.R / 255f, c.G / 255f, c.B / 255f, 1f);
            lutRgba[i * 4] = c.R;
            lutRgba[i * 4 + 1] = c.G;
            lutRgba[i * 4 + 2] = c.B;
            lutRgba[i * 4 + 3] = 255;
        }

        lutImage!.SetData(PaletteSize, 1, false, Image.Format.Rgba8, lutRgba);
        lutTexture!.Update(lutImage);
        LutUpdateCount++;
        PalAssetConsumptionProbe.RecordPalette(0);
    }

    public void SetPalette(ReadOnlySpan<Color> colors)
    {
        if (disposed) throw new ObjectDisposedException(nameof(PalLutPaletteController));
        if (colors.Length != PaletteSize)
            throw new ArgumentException($"Expected {PaletteSize} palette colors, got {colors.Length}.", nameof(colors));

        for (int i = 0; i < PaletteSize; i++)
        {
            byte r = (byte)Math.Clamp((int)MathF.Round(colors[i].R * 255f), 0, 255);
            byte g = (byte)Math.Clamp((int)MathF.Round(colors[i].G * 255f), 0, 255);
            byte b = (byte)Math.Clamp((int)MathF.Round(colors[i].B * 255f), 0, 255);
            activePalette[i] = new PaletteRgb(r, g, b);
            activeColors[i] = new Color(r / 255f, g / 255f, b / 255f, 1f);
            lutRgba[i * 4] = r;
            lutRgba[i * 4 + 1] = g;
            lutRgba[i * 4 + 2] = b;
            lutRgba[i * 4 + 3] = 255;
        }

        lutImage!.SetData(PaletteSize, 1, false, Image.Format.Rgba8, lutRgba);
        lutTexture!.Update(lutImage);
        LutUpdateCount++;
        PalAssetConsumptionProbe.RecordPalette(0);
    }

    public void SetPaletteBytes(ReadOnlySpan<byte> rgb768) =>
        SetPalette(PalIndexedTextureFactory.FromRgbBytes(rgb768));

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        // Drop C# references so Godot's RefCounted lifecycle releases Image/ImageTexture safely without racing GC finalizers.
        lutImage = null;
        lutTexture = null;
    }
}
