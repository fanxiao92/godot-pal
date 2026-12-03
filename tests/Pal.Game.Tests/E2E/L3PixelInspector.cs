using System;
using System.Collections.Generic;
using System.IO;
using Godot;

namespace Pal.Game.Tests.E2E;

/// <summary>Structured L3 320x200 GPU pixel integrity metrics (ADR-0013 / M12-2 #376).</summary>
public sealed class PixelIntegrityMetrics
{
    public int Width { get; init; }
    public int Height { get; init; }
    public double NonBlackPixelRatio { get; init; }
    public int DistinctColorBuckets { get; init; }
    /// <summary>Non-black ratio outside the lower-center title menu and bottom dialogue strip.</summary>
    public double MainViewportPerimeterRatio { get; init; }
    /// <summary>Non-black ratio in the lower-center title/menu overlay zone (x: 96..224, y: 108..176).</summary>
    public double CenterUiZoneRatio { get; init; }
    /// <summary>Non-black ratio in the bottom dialogue strip (y: 140..200).</summary>
    public double BottomDialogueZoneRatio { get; init; }
    /// <summary>Non-black ratio in the upper half of the 320x200 logical viewport (y: 0..100).</summary>
    public double UpperHalfRatio { get; init; }
    public bool AllowBlackFrame { get; init; }
    public bool BlackFrameExempted { get; init; }
    public bool Passed { get; init; }
    public string? FailureReason { get; init; }
}

/// <summary>
/// L3 GPU 320x200 zoned pixel integrity inspector (M12-2 #376):
/// - Computes nonBlackPixelRatio, distinctColorBuckets (12-bit RGB quantization), and main-viewport vs UI-overlay zoned activity;
/// - Rejects pure black / near-black frames, single-color collapsed frames, and "black main viewport + UI overlay residue" (#366);
/// - Legitimate black transition frames must explicitly declare allowBlackFrame: true.
/// </summary>
public static class L3PixelInspector
{
    public const int ExpectedWidth = 320;
    public const int ExpectedHeight = 200;
    public const double DefaultMinNonBlackRatio = 0.02;
    public const int DefaultMinDistinctColorBuckets = 2;
    private const float BlackChannelThreshold = 8f / 255f;

    public static PixelIntegrityMetrics Inspect(
        Image? image,
        string label,
        bool allowBlackFrame = false,
        double minNonBlackRatio = DefaultMinNonBlackRatio,
        int minDistinctColorBuckets = DefaultMinDistinctColorBuckets)
    {
        if (image is null)
            throw new InvalidDataException($"Captured image '{label}' is null.");

        var size = image.GetSize();
        if (size.X != ExpectedWidth || size.Y != ExpectedHeight)
            throw new InvalidDataException(
                $"Captured image '{label}' size {size.X}x{size.Y} does not match expected {ExpectedWidth}x{ExpectedHeight}.");

        int totalPixels = size.X * size.Y;
        int nonBlack = 0;
        int perimeterTotal = 0, perimeterNonBlack = 0;
        int centerUiTotal = 0, centerUiNonBlack = 0;
        int bottomUiTotal = 0, bottomUiNonBlack = 0;
        int upperTotal = 0, upperNonBlack = 0;
        var buckets = new HashSet<int>();

        for (int y = 0; y < size.Y; y++)
        {
            bool inUpper = y < 100;
            bool inBottomUi = y >= 140;
            bool inCenterUiY = y >= 108 && y < 176;

            for (int x = 0; x < size.X; x++)
            {
                Color c = image.GetPixel(x, y);
                bool isNonBlack = c.R > BlackChannelThreshold
                    || c.G > BlackChannelThreshold
                    || c.B > BlackChannelThreshold;

                if (isNonBlack) nonBlack++;

                int r4 = Math.Clamp((int)(c.R * 15.999f), 0, 15);
                int g4 = Math.Clamp((int)(c.G * 15.999f), 0, 15);
                int b4 = Math.Clamp((int)(c.B * 15.999f), 0, 15);
                buckets.Add((r4 << 8) | (g4 << 4) | b4);

                bool inCenterUi = inCenterUiY && x >= 96 && x < 224;
                if (inCenterUi)
                {
                    centerUiTotal++;
                    if (isNonBlack) centerUiNonBlack++;
                }
                if (inBottomUi)
                {
                    bottomUiTotal++;
                    if (isNonBlack) bottomUiNonBlack++;
                }
                if (inUpper)
                {
                    upperTotal++;
                    if (isNonBlack) upperNonBlack++;
                }
                if (!inCenterUi && !inBottomUi)
                {
                    perimeterTotal++;
                    if (isNonBlack) perimeterNonBlack++;
                }
            }
        }

        double nonBlackRatio = totalPixels == 0 ? 0.0 : (double)nonBlack / totalPixels;
        double perimeterRatio = perimeterTotal == 0 ? 0.0 : (double)perimeterNonBlack / perimeterTotal;
        double centerUiRatio = centerUiTotal == 0 ? 0.0 : (double)centerUiNonBlack / centerUiTotal;
        double bottomUiRatio = bottomUiTotal == 0 ? 0.0 : (double)bottomUiNonBlack / bottomUiTotal;
        double upperRatio = upperTotal == 0 ? 0.0 : (double)upperNonBlack / upperTotal;
        int distinctBuckets = buckets.Count;

        string? failure = null;
        bool exempted = false;

        if (nonBlackRatio < minNonBlackRatio)
        {
            if (allowBlackFrame)
                exempted = true;
            else
                failure = $"L3 pixel check failed for '{label}': near-black frame (nonBlackPixelRatio={nonBlackRatio:0.####} < {minNonBlackRatio:0.####}). Declare allowBlackFrame: true for intentional black transitions.";
        }
        else if (perimeterRatio < 0.01 && (centerUiRatio >= 0.03 || bottomUiRatio >= 0.03))
        {
            if (allowBlackFrame)
                exempted = true;
            else
                failure = $"L3 pixel check failed for '{label}': main viewport is black while UI overlay residue is visible (mainPerimeter={perimeterRatio:0.####}, centerUi={centerUiRatio:0.####}, bottomUi={bottomUiRatio:0.####}).";
        }
        else if (distinctBuckets < minDistinctColorBuckets)
        {
            if (allowBlackFrame && nonBlackRatio < 0.05)
                exempted = true;
            else
                failure = $"L3 pixel check failed for '{label}': insufficient color diversity (distinctColorBuckets={distinctBuckets} < {minDistinctColorBuckets}).";
        }

        return new PixelIntegrityMetrics
        {
            Width = size.X,
            Height = size.Y,
            NonBlackPixelRatio = Math.Round(nonBlackRatio, 5),
            DistinctColorBuckets = distinctBuckets,
            MainViewportPerimeterRatio = Math.Round(perimeterRatio, 5),
            CenterUiZoneRatio = Math.Round(centerUiRatio, 5),
            BottomDialogueZoneRatio = Math.Round(bottomUiRatio, 5),
            UpperHalfRatio = Math.Round(upperRatio, 5),
            AllowBlackFrame = allowBlackFrame,
            BlackFrameExempted = exempted,
            Passed = failure is null,
            FailureReason = failure
        };
    }

    public static PixelIntegrityMetrics InspectAndEnforce(
        Image? image,
        string label,
        bool allowBlackFrame = false)
    {
        var metrics = Inspect(image, label, allowBlackFrame);
        if (!metrics.Passed)
            throw new InvalidDataException(metrics.FailureReason ?? $"L3 pixel integrity check failed for '{label}'.");
        return metrics;
    }
}
