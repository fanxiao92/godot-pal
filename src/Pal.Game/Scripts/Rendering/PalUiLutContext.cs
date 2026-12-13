using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using Pal.Core.Menu;
using Pal.Core.State;

namespace Pal.Game.Rendering;

/// <summary>Shared Route C UI 256x1 LUT shader context for overlay UI nodes (#415 / M14-4).
/// Always binds to an external <see cref="PalLutPaletteController"/> (e.g. <see cref="PalOffscreenCompositor.Palette"/>);
/// local fallback LUTs are forbidden.
/// Overlay UI materials never pass through <c>BackupIndexViewport</c> and never mutate raw palette slots.</summary>
public sealed class PalUiLutContext : IDisposable
{
    public const string UiLutShaderUri = "res://Shaders/pal_ui_lut.gdshader";
    private const string UiLutShaderFileName = "pal_ui_lut.gdshader";

    private readonly Shader uiLutShader;
    private readonly List<ShaderMaterial> managedMaterials = new();
    private PalLutPaletteController? externalPalette;
    private bool disposed;

    /// <summary>Shared default material for normal RG8 UI slices (color_shift=0, no mono tint, no blink).</summary>
    public ShaderMaterial SharedDefaultMaterial { get; }

    /// <summary>Shared shadow material for 6px box drop shadows (shadow_only=true, shadow_alpha=0.5).</summary>
    public ShaderMaterial SharedShadowMaterial { get; }

    /// <summary>Shared text material for batched indexed text buffers with dynamic 0xF9 sentinel blink.</summary>
    public ShaderMaterial SharedTextMaterial { get; }

    /// <summary>Currently active 256x1 RGBA8 LUT texture.</summary>
    public ImageTexture ActiveLutTexture => GetActiveController().LutTexture;

    /// <summary>Currently bound <see cref="PalLutPaletteController"/>.</summary>
    public PalLutPaletteController ActivePaletteController => GetActiveController();

    /// <summary>True after <see cref="Dispose"/> has been called.</summary>
    public bool IsDisposed => disposed;

    /// <summary>Current <c>selected_blink_slot</c> uniform on <see cref="SharedTextMaterial"/> (<c>-1</c> or <c>0..5</c>).</summary>
    public int SelectedBlinkSlot { get; private set; }

    public PalUiLutContext(PalLutPaletteController externalPalette)
    {
        ArgumentNullException.ThrowIfNull(externalPalette);
        uiLutShader = LoadUiLutShader();
        this.externalPalette = externalPalette;

        SharedDefaultMaterial = CreateManagedMaterial(colorShift: 0, monoColorIndex: -1, selectedBlinkSlot: -1, shadowOnly: false, shadowAlpha: 0.5f);
        SharedShadowMaterial = CreateManagedMaterial(colorShift: 0, monoColorIndex: -1, selectedBlinkSlot: -1, shadowOnly: true, shadowAlpha: 0.5f);
        SharedTextMaterial = CreateManagedMaterial(colorShift: 0, monoColorIndex: -1, selectedBlinkSlot: 0, shadowOnly: false, shadowAlpha: 0.5f);
        SelectedBlinkSlot = 0;
    }

    /// <summary>Rebinds an external <see cref="PalLutPaletteController"/> and updates <c>palette_lut</c>
    /// on all managed UI materials.</summary>
    public void BindExternalPalette(PalLutPaletteController palette)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(palette);
        externalPalette = palette;

        var lut = ActiveLutTexture;
        for (int i = 0; i < managedMaterials.Count; i++)
            managedMaterials[i].SetShaderParameter("palette_lut", lut);
    }

    /// <summary>Updates the <c>selected_blink_slot</c> uniform on <see cref="SharedTextMaterial"/>
    /// from <see cref="SelectedBlinkClock"/> (<c>0..5</c>, or <c>-1</c> to disable sentinel remapping).</summary>
    public void SetSelectedBlinkSlot(int slot)
    {
        ThrowIfDisposed();
        int normalized = slot < 0 ? -1 : Math.Clamp(slot, 0, SelectedBlinkClock.SlotCount - 1);
        SelectedBlinkSlot = normalized;
        SharedTextMaterial.SetShaderParameter("selected_blink_slot", normalized);
    }

    /// <summary>Creates a new UI LUT <see cref="ShaderMaterial"/> bound to this context's active 256x1 LUT
    /// (supporting <c>color_shift</c>, <c>mono_color_index</c>, <c>selected_blink_slot</c>, and <c>shadow_only</c>).</summary>
    public ShaderMaterial CreateMaterial(
        int colorShift = 0,
        int monoColorIndex = -1,
        int selectedBlinkSlot = -1,
        bool shadowOnly = false,
        float shadowAlpha = 0.5f)
    {
        ThrowIfDisposed();
        return CreateManagedMaterial(colorShift, monoColorIndex, selectedBlinkSlot, shadowOnly, shadowAlpha);
    }

    private ShaderMaterial CreateManagedMaterial(
        int colorShift,
        int monoColorIndex,
        int selectedBlinkSlot,
        bool shadowOnly,
        float shadowAlpha)
    {
        var material = new ShaderMaterial { Shader = uiLutShader };
        material.SetShaderParameter("palette_lut", ActiveLutTexture);
        material.SetShaderParameter("color_shift", colorShift);
        material.SetShaderParameter("mono_color_index", monoColorIndex);
        material.SetShaderParameter("selected_blink_slot", selectedBlinkSlot);
        material.SetShaderParameter("shadow_only", shadowOnly);
        material.SetShaderParameter("shadow_alpha", shadowAlpha);
        managedMaterials.Add(material);
        return material;
    }

    private PalLutPaletteController GetActiveController()
    {
        ThrowIfDisposed();
        return externalPalette ?? throw new InvalidOperationException("PalUiLutContext has no bound external palette controller.");
    }

    private void ThrowIfDisposed()
    {
        if (disposed)
            throw new ObjectDisposedException(nameof(PalUiLutContext));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        for (int i = 0; i < managedMaterials.Count; i++)
            managedMaterials[i].SetShaderParameter("palette_lut", default);
        managedMaterials.Clear();
        externalPalette = null;
    }

    private static Shader LoadUiLutShader()
    {
        if (ResourceLoader.Exists(UiLutShaderUri))
        {
            var loaded = ResourceLoader.Load<Shader>(UiLutShaderUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            if (loaded is not null) return loaded;
        }

        var assembly = typeof(PalUiLutContext).Assembly;
        string? embeddedName = null;
        foreach (string candidate in assembly.GetManifestResourceNames())
        {
            if (candidate.EndsWith(UiLutShaderFileName, StringComparison.OrdinalIgnoreCase))
            {
                embeddedName = candidate;
                break;
            }
        }
        if (embeddedName is null)
            throw new InvalidDataException($"Route C UI LUT shader missing from both '{UiLutShaderUri}' and embedded resources.");

        using var stream = assembly.GetManifestResourceStream(embeddedName)
            ?? throw new InvalidDataException($"Failed to open embedded Route C UI LUT shader '{embeddedName}'.");
        using var reader = new StreamReader(stream);
        return new Shader { Code = reader.ReadToEnd() };
    }
}
