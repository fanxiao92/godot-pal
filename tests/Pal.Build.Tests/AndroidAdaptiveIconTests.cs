using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Pal.Build.Packaging;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class AndroidAdaptiveIconTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private const string MainIconKey = "launcher_icons/main_192x192";
    private const string ForegroundIconKey = "launcher_icons/adaptive_foreground_432x432";
    private const string BackgroundIconKey = "launcher_icons/adaptive_background_432x432";
    private const string MonochromeIconKey = "launcher_icons/adaptive_monochrome_432x432";

    // Android Adaptive Icon 66% safe zone diameter on a 432x432 canvas = 285.12px -> radius = 142.56px.
    private const double AdaptiveCanvasSize = 432.0;
    private const double AdaptiveCenter = AdaptiveCanvasSize / 2.0;
    private const double SafeCircleRadius = AdaptiveCanvasSize * 0.66 / 2.0;

    [Fact]
    public void AndroidExportPreset_ExplicitlyBindsAllAdaptiveAndLegacyLauncherIcons()
    {
        var repoRoot = PalCliProcessRunner.FindRepositoryRoot();
        var options = ReadAndroidPresetOptions(repoRoot);

        foreach (var key in new[] { MainIconKey, ForegroundIconKey, BackgroundIconKey, MonochromeIconKey })
        {
            Assert.True(options.TryGetValue(key, out var rawValue), $"Missing '{key}' in Android [preset.*.options].");
            var resPath = Unquote(rawValue!);
            Assert.StartsWith("res://", resPath, StringComparison.Ordinal);
            Assert.EndsWith(".png", resPath, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("icon.svg", resPath, StringComparison.OrdinalIgnoreCase);

            var diskPath = ResolveResPath(repoRoot, resPath);
            Assert.True(File.Exists(diskPath), $"Bound launcher icon '{resPath}' does not exist on disk at '{diskPath}'.");
        }
    }

    [Fact]
    public void AdaptiveBackgroundIcon_Is432x432FullBleedOpaqueSquareWithoutRoundedCorners()
    {
        var repoRoot = PalCliProcessRunner.FindRepositoryRoot();
        var options = ReadAndroidPresetOptions(repoRoot);
        var path = ResolveResPath(repoRoot, Unquote(options[BackgroundIconKey]));
        var png = MinimalPngReader.ReadRgba(path);

        Assert.Equal(432, png.Width);
        Assert.Equal(432, png.Height);

        var transparentCount = 0;
        for (var i = 3; i < png.Rgba.Length; i += 4)
        {
            if (png.Rgba[i] != 255)
            {
                transparentCount++;
            }
        }

        Assert.Equal(0, transparentCount);

        // Verify all 4 corners are dark (no white/light rounded frame border).
        foreach (var (x, y) in new[] { (0, 0), (431, 0), (0, 431), (431, 431) })
        {
            var (r, g, b, a) = png.GetPixel(x, y);
            Assert.Equal(255, a);
            Assert.True(r < 80 && g < 80 && b < 100, $"Expected dark full-bleed corner at ({x},{y}), got RGBA({r},{g},{b},{a}).");
        }
    }

    [Fact]
    public void AdaptiveForegroundIcon_Is432x432TransparentAndStrictlyInside66PercentSafeCircle()
    {
        var repoRoot = PalCliProcessRunner.FindRepositoryRoot();
        var options = ReadAndroidPresetOptions(repoRoot);
        var path = ResolveResPath(repoRoot, Unquote(options[ForegroundIconKey]));
        var png = MinimalPngReader.ReadRgba(path);

        Assert.Equal(432, png.Width);
        Assert.Equal(432, png.Height);

        // Corners must be fully transparent.
        foreach (var (x, y) in new[] { (0, 0), (431, 0), (0, 431), (431, 431) })
        {
            Assert.Equal(0, png.GetPixel(x, y).A);
        }

        var visiblePixels = 0;
        var outsideSafeCirclePixels = 0;
        var maxRadiusSeen = 0.0;

        for (var y = 0; y < png.Height; y++)
        {
            for (var x = 0; x < png.Width; x++)
            {
                var (_, _, _, a) = png.GetPixel(x, y);
                if (a == 0)
                {
                    continue;
                }

                visiblePixels++;
                var dx = (x + 0.5) - AdaptiveCenter;
                var dy = (y + 0.5) - AdaptiveCenter;
                var dist = Math.Sqrt((dx * dx) + (dy * dy));
                if (dist > maxRadiusSeen)
                {
                    maxRadiusSeen = dist;
                }

                if (dist > SafeCircleRadius)
                {
                    outsideSafeCirclePixels++;
                }
            }
        }

        Assert.True(visiblePixels > 5_000, $"Expected substantial foreground artwork, found only {visiblePixels} non-transparent pixels.");
        Assert.True(
            outsideSafeCirclePixels == 0,
            $"Found {outsideSafeCirclePixels} non-transparent pixel(s) outside the 66% safe circle (radius {SafeCircleRadius:F2}px; max observed radius {maxRadiusSeen:F2}px).");
    }

    [Fact]
    public void AdaptiveMonochromeIcon_Is432x432PureWhiteSilhouetteInside66PercentSafeCircle()
    {
        var repoRoot = PalCliProcessRunner.FindRepositoryRoot();
        var options = ReadAndroidPresetOptions(repoRoot);
        var path = ResolveResPath(repoRoot, Unquote(options[MonochromeIconKey]));
        var png = MinimalPngReader.ReadRgba(path);

        Assert.Equal(432, png.Width);
        Assert.Equal(432, png.Height);

        var visiblePixels = 0;
        var nonWhitePixels = 0;
        var outsideSafeCirclePixels = 0;

        for (var y = 0; y < png.Height; y++)
        {
            for (var x = 0; x < png.Width; x++)
            {
                var (r, g, b, a) = png.GetPixel(x, y);
                if (a == 0)
                {
                    continue;
                }

                visiblePixels++;
                if (r != 255 || g != 255 || b != 255)
                {
                    nonWhitePixels++;
                }

                var dx = (x + 0.5) - AdaptiveCenter;
                var dy = (y + 0.5) - AdaptiveCenter;
                var dist = Math.Sqrt((dx * dx) + (dy * dy));
                if (dist > SafeCircleRadius)
                {
                    outsideSafeCirclePixels++;
                }
            }
        }

        Assert.True(visiblePixels > 5_000, $"Expected substantial monochrome silhouette, found only {visiblePixels} non-transparent pixels.");
        Assert.Equal(0, nonWhitePixels);
        Assert.Equal(0, outsideSafeCirclePixels);
    }

    [Fact]
    public void LegacyMainIcon_Is192x192OpaqueFallback()
    {
        var repoRoot = PalCliProcessRunner.FindRepositoryRoot();
        var options = ReadAndroidPresetOptions(repoRoot);
        var path = ResolveResPath(repoRoot, Unquote(options[MainIconKey]));
        var png = MinimalPngReader.ReadRgba(path);

        Assert.Equal(192, png.Width);
        Assert.Equal(192, png.Height);

        var transparentCount = 0;
        for (var i = 3; i < png.Rgba.Length; i += 4)
        {
            if (png.Rgba[i] != 255)
            {
                transparentCount++;
            }
        }

        Assert.Equal(0, transparentCount);
    }

    private static Dictionary<string, string> ReadAndroidPresetOptions(string repoRoot)
    {
        var exportPresetsPath = Path.Combine(repoRoot, "src", "Pal.Game", "export_presets.cfg");
        var lines = File.ReadAllText(exportPresetsPath, Utf8NoBom)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n');

        string? currentSection = null;
        string? androidPresetId = null;
        var optionsByPreset = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                currentSection = line[1..^1];
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0 || currentSection is null)
            {
                continue;
            }

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();

            if (currentSection.StartsWith("preset.", StringComparison.Ordinal) &&
                !currentSection.EndsWith(".options", StringComparison.Ordinal) &&
                string.Equals(key, "name", StringComparison.Ordinal) &&
                string.Equals(Unquote(value), AndroidPackager.AndroidPresetName, StringComparison.Ordinal))
            {
                androidPresetId = currentSection["preset.".Length..];
            }
            else if (currentSection.StartsWith("preset.", StringComparison.Ordinal) &&
                     currentSection.EndsWith(".options", StringComparison.Ordinal))
            {
                var id = currentSection["preset.".Length..^".options".Length];
                if (!optionsByPreset.TryGetValue(id, out var map))
                {
                    map = new Dictionary<string, string>(StringComparer.Ordinal);
                    optionsByPreset[id] = map;
                }

                map[key] = value;
            }
        }

        Assert.NotNull(androidPresetId);
        Assert.True(optionsByPreset.TryGetValue(androidPresetId!, out var androidOptions));
        return androidOptions!;
    }

    private static string Unquote(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"'
            ? trimmed[1..^1]
            : trimmed;
    }

    private static string ResolveResPath(string repoRoot, string resPath)
    {
        var relative = resPath["res://".Length..].Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(repoRoot, "src", "Pal.Game", relative);
    }

    private sealed record DecodedPng(int Width, int Height, byte[] Rgba)
    {
        public (byte R, byte G, byte B, byte A) GetPixel(int x, int y)
        {
            var idx = ((y * Width) + x) * 4;
            return (Rgba[idx], Rgba[idx + 1], Rgba[idx + 2], Rgba[idx + 3]);
        }
    }

    private static class MinimalPngReader
    {
        private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];

        public static DecodedPng ReadRgba(string path)
        {
            var data = File.ReadAllBytes(path);
            if (data.Length < 33 || !data.AsSpan(0, 8).SequenceEqual(PngSignature))
            {
                throw new InvalidDataException($"File '{path}' is not a valid PNG.");
            }

            var width = 0;
            var height = 0;
            byte bitDepth = 0;
            byte colorType = 0;
            using var idatStream = new MemoryStream();

            var offset = 8;
            while (offset + 12 <= data.Length)
            {
                var chunkLen = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4)));
                var chunkType = Encoding.ASCII.GetString(data, offset + 4, 4);
                var dataStart = offset + 8;
                if (chunkLen < 0 || dataStart + chunkLen + 4 > data.Length)
                {
                    throw new InvalidDataException($"Truncated PNG chunk '{chunkType}' in '{path}'.");
                }

                if (chunkType == "IHDR")
                {
                    width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(dataStart, 4)));
                    height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(dataStart + 4, 4)));
                    bitDepth = data[dataStart + 8];
                    colorType = data[dataStart + 9];
                    var interlace = data[dataStart + 12];
                    if (bitDepth != 8 || (colorType != 2 && colorType != 6) || interlace != 0)
                    {
                        throw new NotSupportedException(
                            $"Unsupported PNG format in '{path}' (bitDepth={bitDepth}, colorType={colorType}, interlace={interlace}).");
                    }
                }
                else if (chunkType == "IDAT")
                {
                    idatStream.Write(data, dataStart, chunkLen);
                }
                else if (chunkType == "IEND")
                {
                    break;
                }

                offset = dataStart + chunkLen + 4;
            }

            if (width <= 0 || height <= 0)
            {
                throw new InvalidDataException($"Missing or invalid IHDR in '{path}'.");
            }

            var bpp = colorType == 6 ? 4 : 3;
            var stride = width * bpp;
            var raw = new byte[height * (stride + 1)];

            idatStream.Position = 0;
            using (var zlib = new ZLibStream(idatStream, CompressionMode.Decompress, leaveOpen: true))
            {
                var totalRead = 0;
                while (totalRead < raw.Length)
                {
                    var n = zlib.Read(raw, totalRead, raw.Length - totalRead);
                    if (n <= 0)
                    {
                        throw new InvalidDataException($"Unexpected EOF decompressing PNG IDAT in '{path}'.");
                    }

                    totalRead += n;
                }
            }

            var recon = new byte[height * stride];
            for (var y = 0; y < height; y++)
            {
                var filter = raw[y * (stride + 1)];
                var srcRow = (y * (stride + 1)) + 1;
                var dstRow = y * stride;

                for (var x = 0; x < stride; x++)
                {
                    var rawByte = raw[srcRow + x];
                    var a = x >= bpp ? recon[dstRow + x - bpp] : 0;
                    var b = y > 0 ? recon[dstRow - stride + x] : 0;
                    var c = (x >= bpp && y > 0) ? recon[dstRow - stride + x - bpp] : 0;

                    recon[dstRow + x] = filter switch
                    {
                        0 => rawByte,
                        1 => (byte)(rawByte + a),
                        2 => (byte)(rawByte + b),
                        3 => (byte)(rawByte + ((a + b) / 2)),
                        4 => (byte)(rawByte + PaethPredictor(a, b, c)),
                        _ => throw new InvalidDataException($"Unsupported PNG filter type {filter} in '{path}'."),
                    };
                }
            }

            var rgba = new byte[width * height * 4];
            if (bpp == 4)
            {
                Buffer.BlockCopy(recon, 0, rgba, 0, rgba.Length);
            }
            else
            {
                for (var i = 0; i < width * height; i++)
                {
                    rgba[i * 4] = recon[i * 3];
                    rgba[(i * 4) + 1] = recon[(i * 3) + 1];
                    rgba[(i * 4) + 2] = recon[(i * 3) + 2];
                    rgba[(i * 4) + 3] = 255;
                }
            }

            return new DecodedPng(width, height, rgba);
        }

        private static int PaethPredictor(int a, int b, int c)
        {
            var p = a + b - c;
            var pa = Math.Abs(p - a);
            var pb = Math.Abs(p - b);
            var pc = Math.Abs(p - c);
            if (pa <= pb && pa <= pc)
            {
                return a;
            }

            return pb <= pc ? b : c;
        }
    }
}
