using System;
using System.Linq;
using Godot;
using Pal.Game.Resources;

namespace Pal.Game.Tests.Synthetic;

/// <summary>Pure C# copyright-free 256-color palette generator for component tests and
/// <see cref="SyntheticCampaignFixture"/>.</summary>
public static class SyntheticPalette
{
    public const int ColorCount = 256;
    public const int RgbByteLength = ColorCount * 3;

    public static byte[] CreateRgb(int seed = 0)
    {
        var rgb = new byte[RgbByteLength];
        for (int i = 0; i < ColorCount; i++)
        {
            int idx = (i + seed * 13) & 0xFF;
            rgb[i * 3 + 0] = (byte)((idx * 5) & 0xFF);
            rgb[i * 3 + 1] = (byte)(((idx * 3) + 32) & 0xFF);
            rgb[i * 3 + 2] = (byte)(((idx * 7) + 64) & 0xFF);
        }
        // Keep index 0 dark and index 255 bright for readable synthetic contrast.
        rgb[0] = 0; rgb[1] = 0; rgb[2] = 0;
        rgb[255 * 3 + 0] = 255; rgb[255 * 3 + 1] = 255; rgb[255 * 3 + 2] = 255;
        return rgb;
    }

    public static Color[] CreateColors(int seed = 0)
    {
        byte[] rgb = CreateRgb(seed);
        return Enumerable.Range(0, ColorCount)
            .Select(i => Color.Color8(rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2]))
            .ToArray();
    }

    public static PalPalette CreateResource(int paletteId = 0, string lighting = "day", int seed = 0) =>
        new()
        {
            PaletteId = paletteId,
            Lighting = lighting,
            SelectedLighting = lighting,
            Rgb = CreateRgb(seed + paletteId),
        };
}
