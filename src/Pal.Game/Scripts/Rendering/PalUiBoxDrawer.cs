using System;
using System.Collections.Generic;
using Godot;

namespace Pal.Game.Rendering;

/// <summary>One positioned RG8 UI slice draw command emitted by <see cref="PalUiBoxDrawer"/>.</summary>
public readonly record struct PalUiSliceCommand(
    int FrameIndex,
    ImageTexture Texture,
    Vector2I Position);

/// <summary>Computed draw plan for a classic PAL nine-slice box (<c>0..8</c> / <c>9..17</c>) or
/// single-line box (<c>44..46</c>) with optional 6px shadow (<c>PAL_CreateBoxWithShadow</c> /
/// <c>PAL_CreateSingleLineBoxWithShadow</c>).</summary>
public sealed record PalUiBoxDrawPlan(
    Rect2I BodyRect,
    Rect2I TotalRect,
    int ShadowOffset,
    IReadOnlyList<PalUiSliceCommand> ShadowCommands,
    IReadOnlyList<PalUiSliceCommand> ForegroundCommands);

/// <summary>Builds exact classic PAL nine-slice (<c>gpSpriteUI 0..8</c> / <c>9..17</c>) and
/// single-line (<c>gpSpriteUI 44..46</c>) box plans with 6px shadow offset
/// (matching <c>reference/sdlpal/ui.c</c> <c>PAL_CreateBoxWithShadow</c> and
/// <c>PAL_CreateSingleLineBoxWithShadow</c>).</summary>
public static class PalUiBoxDrawer
{
    public const int DefaultShadowOffset = 6;

    /// <summary>Builds a nine-slice box draw plan using <c>gpSpriteUI</c> frames <c>0..8</c> (style 0)
    /// or <c>9..17</c> (style 1) with <paramref name="rows"/> interior rows, <paramref name="columns"/>
    /// interior columns, and <paramref name="shadowOffset"/> px drop shadow (default 6px).</summary>
    public static PalUiBoxDrawPlan BuildNineSlicePlan(
        PalUiSpriteSheet sheet,
        Vector2I position,
        int rows,
        int columns,
        int style = 0,
        int shadowOffset = DefaultShadowOffset)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (rows < 0)
            throw new ArgumentOutOfRangeException(nameof(rows), "rows must be non-negative.");
        if (columns < 0)
            throw new ArgumentOutOfRangeException(nameof(columns), "columns must be non-negative.");
        if (style is not (0 or 1))
            throw new ArgumentOutOfRangeException(nameof(style), "Nine-slice box style must be 0 (frames 0..8) or 1 (frames 9..17).");
        if (shadowOffset < 0)
            throw new ArgumentOutOfRangeException(nameof(shadowOffset), "shadowOffset must be non-negative.");

        int baseFrame = style * 9;
        var borders = new PalUiSlice[3, 3];
        for (int r = 0; r < 3; r++)
        for (int c = 0; c < 3; c++)
            borders[r, c] = sheet.GetSlice(baseFrame + r * 3 + c);

        int bodyWidth = borders[0, 0].Width + borders[0, 1].Width * columns + borders[0, 2].Width;
        int bodyHeight = borders[0, 0].Height + borders[1, 0].Height * rows + borders[2, 0].Height;
        var bodyRect = new Rect2I(position.X, position.Y, bodyWidth, bodyHeight);
        var totalRect = new Rect2I(position.X, position.Y, bodyWidth + shadowOffset, bodyHeight + shadowOffset);

        int totalRows = rows + 2;
        int totalCols = columns + 2;
        int tileCount = totalRows * totalCols;
        var shadows = new List<PalUiSliceCommand>(shadowOffset > 0 ? tileCount : 0);
        var foregrounds = new List<PalUiSliceCommand>(tileCount);

        int y = position.Y;
        for (int i = 0; i < totalRows; i++)
        {
            int x = position.X;
            int m = i == 0 ? 0 : (i == totalRows - 1 ? 2 : 1);
            for (int j = 0; j < totalCols; j++)
            {
                int n = j == 0 ? 0 : (j == totalCols - 1 ? 2 : 1);
                PalUiSlice slice = borders[m, n];
                if (shadowOffset > 0)
                    shadows.Add(new PalUiSliceCommand(slice.FrameIndex, slice.Texture, new Vector2I(x + shadowOffset, y + shadowOffset)));
                foregrounds.Add(new PalUiSliceCommand(slice.FrameIndex, slice.Texture, new Vector2I(x, y)));
                x += slice.Width;
            }
            y += borders[m, 0].Height;
        }

        return new PalUiBoxDrawPlan(bodyRect, totalRect, shadowOffset, shadows, foregrounds);
    }

    /// <summary>Builds a single-line box draw plan using <c>gpSpriteUI</c> frames <c>44</c> (left),
    /// <c>45</c> (mid repeated <paramref name="length"/> times), and <c>46</c> (right) with
    /// <paramref name="shadowOffset"/> px drop shadow (default 6px).</summary>
    public static PalUiBoxDrawPlan BuildSingleLinePlan(
        PalUiSpriteSheet sheet,
        Vector2I position,
        int length,
        int shadowOffset = DefaultShadowOffset)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (length < 0)
            throw new ArgumentOutOfRangeException(nameof(length), "length must be non-negative.");
        if (shadowOffset < 0)
            throw new ArgumentOutOfRangeException(nameof(shadowOffset), "shadowOffset must be non-negative.");

        PalUiSlice left = sheet.GetSlice(PalUiSpriteSheet.SingleLineLeft);
        PalUiSlice mid = sheet.GetSlice(PalUiSpriteSheet.SingleLineMid);
        PalUiSlice right = sheet.GetSlice(PalUiSpriteSheet.SingleLineRight);

        int bodyWidth = left.Width + mid.Width * length + right.Width;
        int bodyHeight = left.Height;
        var bodyRect = new Rect2I(position.X, position.Y, bodyWidth, bodyHeight);
        var totalRect = new Rect2I(position.X, position.Y, bodyWidth + shadowOffset, bodyHeight + shadowOffset);

        int tileCount = length + 2;
        var shadows = new List<PalUiSliceCommand>(shadowOffset > 0 ? tileCount : 0);
        var foregrounds = new List<PalUiSliceCommand>(tileCount);

        int x = position.X;
        int y = position.Y;
        AddSlice(left, x, y, shadowOffset, shadows, foregrounds);
        x += left.Width;

        for (int i = 0; i < length; i++)
        {
            AddSlice(mid, x, y, shadowOffset, shadows, foregrounds);
            x += mid.Width;
        }

        AddSlice(right, x, y, shadowOffset, shadows, foregrounds);

        return new PalUiBoxDrawPlan(bodyRect, totalRect, shadowOffset, shadows, foregrounds);
    }

    private static void AddSlice(
        PalUiSlice slice,
        int x,
        int y,
        int shadowOffset,
        List<PalUiSliceCommand> shadows,
        List<PalUiSliceCommand> foregrounds)
    {
        if (shadowOffset > 0)
            shadows.Add(new PalUiSliceCommand(slice.FrameIndex, slice.Texture, new Vector2I(x + shadowOffset, y + shadowOffset)));
        foregrounds.Add(new PalUiSliceCommand(slice.FrameIndex, slice.Texture, new Vector2I(x, y)));
    }
}

/// <summary>Two-pass overlay <see cref="Node2D"/> that renders <see cref="PalUiBoxDrawPlan"/> instances
/// using <see cref="PalUiLutContext.SharedShadowMaterial"/> for 6px shadows and
/// <see cref="PalUiLutContext.SharedDefaultMaterial"/> for foreground RG8 slices.</summary>
public partial class PalUiBoxLayer : Node2D
{
    private readonly PalIndexedDrawLayer shadowLayer;
    private readonly PalIndexedDrawLayer foregroundLayer;

    public int ShadowCommandCount => shadowLayer.CommandCount;
    public int ForegroundCommandCount => foregroundLayer.CommandCount;

    public PalUiBoxLayer()
    {
        Name = "PalUiBoxLayer";
        TextureFilter = TextureFilterEnum.Nearest;

        shadowLayer = new PalIndexedDrawLayer
        {
            Name = "BoxShadowLayer",
            TextureFilter = TextureFilterEnum.Nearest,
        };
        AddChild(shadowLayer);

        foregroundLayer = new PalIndexedDrawLayer
        {
            Name = "BoxForegroundLayer",
            TextureFilter = TextureFilterEnum.Nearest,
        };
        AddChild(foregroundLayer);
    }

    /// <summary>Binds this box layer to a shared <see cref="PalUiLutContext"/>.</summary>
    public void BindLutContext(PalUiLutContext lutContext)
    {
        ArgumentNullException.ThrowIfNull(lutContext);
        shadowLayer.Material = lutContext.SharedShadowMaterial;
        foregroundLayer.Material = lutContext.SharedDefaultMaterial;
    }

    /// <summary>Submits one or more box plans (plus optional extra foreground RG8 slices) for batched drawing.</summary>
    public void SetPlans(
        IReadOnlyList<PalUiBoxDrawPlan> plans,
        IReadOnlyList<(Texture2D Texture, Vector2 Position)>? extraForegroundSlices = null)
    {
        ArgumentNullException.ThrowIfNull(plans);

        int shadowTotal = 0;
        int fgTotal = extraForegroundSlices?.Count ?? 0;
        for (int i = 0; i < plans.Count; i++)
        {
            shadowTotal += plans[i].ShadowCommands.Count;
            fgTotal += plans[i].ForegroundCommands.Count;
        }

        var shadowCmds = new (Texture2D, Vector2)[shadowTotal];
        var fgCmds = new (Texture2D, Vector2)[fgTotal];
        int si = 0;
        int fi = 0;

        for (int i = 0; i < plans.Count; i++)
        {
            var plan = plans[i];
            for (int j = 0; j < plan.ShadowCommands.Count; j++)
            {
                var cmd = plan.ShadowCommands[j];
                shadowCmds[si++] = (cmd.Texture, new Vector2(cmd.Position.X, cmd.Position.Y));
            }
            for (int j = 0; j < plan.ForegroundCommands.Count; j++)
            {
                var cmd = plan.ForegroundCommands[j];
                fgCmds[fi++] = (cmd.Texture, new Vector2(cmd.Position.X, cmd.Position.Y));
            }
        }

        if (extraForegroundSlices is not null)
        {
            for (int i = 0; i < extraForegroundSlices.Count; i++)
                fgCmds[fi++] = extraForegroundSlices[i];
        }

        shadowLayer.SetCommands(shadowCmds);
        foregroundLayer.SetCommands(fgCmds);
    }

    public void Clear()
    {
        shadowLayer.Clear();
        foregroundLayer.Clear();
    }

    public override void _ExitTree()
    {
        if (GodotObject.IsInstanceValid(shadowLayer))
            shadowLayer.Material = null;
        if (GodotObject.IsInstanceValid(foregroundLayer))
            foregroundLayer.Material = null;
    }
}
