using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using Pal.Core.Exploration;
using Pal.Game.Resources;

namespace Pal.Game.Rendering;

/// <summary>Route C 320x200 8-bit indexed offscreen compositing pipeline (ADR-0009 / #304 / #309):
///   BgIndexViewport (Background tiles only)
///     -> WaveShader (PAL_ApplyWave, 0x0071)
///     -> CompositeIndexViewport (+ un-waved Leader/Object/Cover + optional FBP/RNG/Battle overlay)
///     -> BackupIndexViewport (UpdateMode.Once pure-GPU backup for 0x00A6/0x008E &amp; 0x0073/0x009B, zero GetImage() CPU readback)
///     -> FinalLutDisplay (320x200 quad sampling 256x1 RGBA8 LUT + 16-level 6-phase interlaced fade + 0x0035 vertical shake).
/// Reusable by world exploration, battle view (#314), FBP/RNG cutscenes (#311), and T3 GPU E2E (#315).</summary>
public partial class PalOffscreenCompositor : Node2D
{
    public const int LogicalWidth = 320;
    public const int LogicalHeight = 200;

    private const string IndexWriteShaderUri = "res://Shaders/pal_index_write.gdshader";
    private const string WaveIndexShaderUri = "res://Shaders/pal_wave_index.gdshader";
    private const string FinalLutShaderUri = "res://Shaders/pal_final_lut.gdshader";

    private readonly Shader indexWriteShader;
    private readonly Shader waveIndexShader;
    private readonly Shader finalLutShader;
    private readonly ShaderMaterial bgIndexMaterial;
    private readonly ShaderMaterial fgIndexMaterial;
    private readonly ShaderMaterial waveMaterial;
    private readonly ShaderMaterial finalLutMaterial;
    private readonly ShaderMaterial fullScreenOverlayMaterial;

    private readonly PalIndexedDrawLayer bgLayer;
    private SceneDrawLayers? sceneLayers;
    private Func<SceneDrawCommand, Texture2D>? sceneTextureResolver;
    private readonly PalIndexedDrawLayer fgLayer;
    private readonly Node2D battleSpriteHost;
    private readonly List<TextureRect> battleSpritePool = new();
    private readonly Dictionary<int, ShaderMaterial> shiftMaterialCache = new();
    private readonly TextureRect bgWaveRect;
    private readonly TextureRect backupCopyRect;
    private readonly TextureRect fullScreenOverlayRect;
    private readonly PalRg8FrameBuffer fullScreenFbpFrameBuffer = new();
    private ImageTexture? fullScreenFbpTexture;

    public PalLutPaletteController Palette { get; }
    public SubViewport BgIndexViewport { get; }
    public SubViewport CompositeIndexViewport { get; }
    public SubViewport BackupIndexViewport { get; }
    public TextureRect FinalDisplay { get; }

    public bool IsHeadless { get; }
    public int BackgroundColorShift { get; private set; }
    public int WaveLevel { get; private set; }
    public int WavePhase { get; private set; }
    public int ShakeOffsetY { get; private set; }
    public int FadeStep { get; private set; } = -1;
    public bool HasBackup { get; private set; }
    public bool IsShowingBackup => FadeStep == -2;
    public int BackupCount { get; private set; }
    public int RestoreCount { get; private set; }
    public int BackgroundCommandCount => bgLayer.CommandCount;
    public int SceneSubmissionCount { get; private set; }
    public int SceneBackgroundBuildCount { get; private set; }
    public int ForegroundCommandCount => fgLayer.CommandCount;
    public int BattleSpriteCount { get; private set; }
    public bool FullScreenOverlayUsesWave { get; private set; }
    public int? ActiveFullScreenFbpId { get; private set; }
    public int FullScreenFbpUploadCount { get; private set; }

    public PalOffscreenCompositor()
    {
        Name = "PalOffscreenCompositor";
        TextureFilter = TextureFilterEnum.Nearest;
        IsHeadless = DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase);

        indexWriteShader = LoadShader(IndexWriteShaderUri, "pal_index_write.gdshader");
        waveIndexShader = LoadShader(WaveIndexShaderUri, "pal_wave_index.gdshader");
        finalLutShader = LoadShader(FinalLutShaderUri, "pal_final_lut.gdshader");

        Palette = new PalLutPaletteController();

        // 1. Background 320x200 SubViewport (raw 8-bit palette indices in R channel)
        BgIndexViewport = CreateIndexViewport("BgIndexViewport", SubViewport.UpdateMode.Always, SubViewport.ClearMode.Always);
        AddChild(BgIndexViewport);

        bgIndexMaterial = CreateIndexedMaterial(0);
        bgLayer = new PalIndexedDrawLayer
        {
            Name = "BgIndexLayer",
            TextureFilter = TextureFilterEnum.Nearest,
            Material = bgIndexMaterial,
        };
        BgIndexViewport.AddChild(bgLayer);

        // 2. Composite 320x200 SubViewport (waved background + un-waved sprites/Cover + optional fullscreen indexed overlay)
        CompositeIndexViewport = CreateIndexViewport("CompositeIndexViewport", SubViewport.UpdateMode.Always, SubViewport.ClearMode.Always);
        AddChild(CompositeIndexViewport);

        waveMaterial = new ShaderMaterial { Shader = waveIndexShader };
        waveMaterial.SetShaderParameter("wave_level", 0);
        waveMaterial.SetShaderParameter("wave_phase", 0);

        bgWaveRect = new TextureRect
        {
            Name = "BgWaveRect",
            Position = Vector2.Zero,
            Size = new Vector2(LogicalWidth, LogicalHeight),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            Texture = BgIndexViewport.GetTexture(),
            Material = waveMaterial,
        };
        CompositeIndexViewport.AddChild(bgWaveRect);

        fgIndexMaterial = CreateIndexedMaterial(0);
        fgLayer = new PalIndexedDrawLayer
        {
            Name = "ForegroundIndexLayer",
            TextureFilter = TextureFilterEnum.Nearest,
            Material = fgIndexMaterial,
        };
        CompositeIndexViewport.AddChild(fgLayer);

        battleSpriteHost = new Node2D
        {
            Name = "BattleIndexedSpriteHost",
            TextureFilter = TextureFilterEnum.Nearest,
            Visible = false,
        };
        CompositeIndexViewport.AddChild(battleSpriteHost);
        shiftMaterialCache[0] = fgIndexMaterial;

        fullScreenOverlayMaterial = CreateIndexedMaterial(0);
        fullScreenOverlayRect = new TextureRect
        {
            Name = "FullScreenIndexedOverlay",
            Position = Vector2.Zero,
            Size = new Vector2(LogicalWidth, LogicalHeight),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            Material = fullScreenOverlayMaterial,
            Visible = false,
        };
        CompositeIndexViewport.AddChild(fullScreenOverlayRect);

        // 3. Pure-GPU 320x200 Backup SubViewport (UpdateMode.Once on BackupScreen — zero GetImage() CPU readback,
        //    so --headless dummy renderer never triggers texture_storage.h:110).
        BackupIndexViewport = CreateIndexViewport("BackupIndexViewport", SubViewport.UpdateMode.Disabled, SubViewport.ClearMode.Never);
        AddChild(BackupIndexViewport);

        backupCopyRect = new TextureRect
        {
            Name = "BackupCopyRect",
            Position = Vector2.Zero,
            Size = new Vector2(LogicalWidth, LogicalHeight),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            Texture = CompositeIndexViewport.GetTexture(),
        };
        BackupIndexViewport.AddChild(backupCopyRect);

        // 4. Final 320x200 Display Quad sampling 256x1 RGBA8 LUT + backup/interlaced fade + vertical shake
        finalLutMaterial = new ShaderMaterial { Shader = finalLutShader };
        finalLutMaterial.SetShaderParameter("palette_lut", Palette.LutTexture);
        finalLutMaterial.SetShaderParameter("backup_tex", BackupIndexViewport.GetTexture());
        finalLutMaterial.SetShaderParameter("fade_step", -1);
        finalLutMaterial.SetShaderParameter("shake_offset_y", 0);

        FinalDisplay = new TextureRect
        {
            Name = "FinalLutDisplay",
            Position = Vector2.Zero,
            Size = new Vector2(LogicalWidth, LogicalHeight),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            Texture = CompositeIndexViewport.GetTexture(),
            Material = finalLutMaterial,
        };
        AddChild(FinalDisplay);
    }

    /// <summary>Creates a pal_index_write ShaderMaterial with the specified low-nibble battle color_shift.</summary>
    public ShaderMaterial CreateIndexedMaterial(int colorShift = 0)
    {
        var material = new ShaderMaterial { Shader = indexWriteShader };
        material.SetShaderParameter("color_shift", colorShift);
        return material;
    }

    /// <summary>Splits a StaticScenePlan into Background (BgIndexViewport, affected by PAL_ApplyWave)
    /// and Foreground (Leader/Object/Cover in CompositeIndexViewport, zero wave displacement).</summary>
    public void SubmitScenePlan(StaticScenePlan plan, Func<SceneDrawCommand, Texture2D> indexedTextureFor)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(indexedTextureFor);

        var layers = plan.Commands as SceneDrawLayers;
        bool reuse = layers is not null && ReferenceEquals(sceneLayers?.Background, layers.Background)
            && sceneTextureResolver == indexedTextureFor;
        var bg = reuse ? null : new List<(Texture2D, Vector2)>(plan.Commands.Count);
        bool sameBatch = reuse && ReferenceEquals(sceneLayers, layers)
            && fgLayer.CommandCount == layers!.Count - layers.Background.Count;
        var fg = sameBatch ? null : new List<(Texture2D, Vector2)>();
        for (int i = reuse ? layers!.Background.Count : 0; i < plan.Commands.Count; i++)
        {
            var cmd = layers is not null && i < layers.Background.Count ? layers.Background[i] : plan.Commands[i];
            var texture = indexedTextureFor(cmd) ?? throw new InvalidOperationException("Indexed scene texture resolver returned null");
            var item = (texture, Position: new Vector2(cmd.Left, cmd.Top));
            if (cmd.Source == SceneDrawSource.Background)
            {
                bg!.Add(item);
                continue;
            }
            if (fg is null)
            {
                // A resident sprite can replace a texture under the same ID and resolver.
                // Keep only the verified prefix if the actual layer no longer matches.
                int index = i - layers!.Background.Count;
                var current = fgLayer.Commands;
                if (ReferenceEquals(current[index].Texture, texture) && current[index].Position == item.Position)
                    continue;
                fg = [.. current[..index]];
            }
            fg.Add(item);
        }

        SetBackgroundColorShift(0);
        ClearBattleSprites();
        if (bg is not null)
        {
            bgLayer.SetCommands(bg.ToArray());
            sceneTextureResolver = layers is null ? null : indexedTextureFor;
            SceneBackgroundBuildCount++;
        }
        bgLayer.Position = layers is null ? Vector2.Zero : new Vector2(layers.BackgroundOffsetX, layers.BackgroundOffsetY);
        if (fg is null) return;
        fgLayer.SetCommands(fg.ToArray());
        sceneLayers = layers;
        SceneSubmissionCount++;
    }

    private void ResetSceneBackground()
    {
        sceneLayers = null;
        sceneTextureResolver = null;
        bgLayer.Position = Vector2.Zero;
    }

    /// <summary>Updates sBackgroundColorShift on BgIndexViewport's indexed write material.</summary>
    public void SetBackgroundColorShift(int colorShift)
    {
        BackgroundColorShift = colorShift;
        bgIndexMaterial.SetShaderParameter("color_shift", colorShift);
    }

    /// <summary>Submits battle background RG8 (affected by sBackgroundColorShift and PAL_ApplyWave)
    /// and Y-sorted foreground RG8 sprites with per-sprite dynamic color_shift (0..10) into Route C.</summary>
    public void SubmitBattleLayers(
        Texture2D backgroundRg8,
        int backgroundColorShift,
        IReadOnlyList<(Texture2D Texture, Vector2 TopLeft, int ColorShift)> foregroundSprites)
    {
        ArgumentNullException.ThrowIfNull(backgroundRg8);
        ArgumentNullException.ThrowIfNull(foregroundSprites);

        SetBackgroundColorShift(backgroundColorShift);
        ResetSceneBackground();
        bgLayer.SetCommands([(backgroundRg8, Vector2.Zero)]);
        fgLayer.Clear();

        battleSpriteHost.Visible = true;
        int count = foregroundSprites.Count;
        BattleSpriteCount = count;
        while (battleSpritePool.Count < count)
        {
            var rect = new TextureRect
            {
                Name = $"BattleSprite{battleSpritePool.Count}",
                StretchMode = TextureRect.StretchModeEnum.Keep,
                TextureFilter = TextureFilterEnum.Nearest,
                Visible = false,
            };
            battleSpriteHost.AddChild(rect);
            battleSpritePool.Add(rect);
        }

        for (int i = 0; i < count; i++)
        {
            var (tex, topLeft, shift) = foregroundSprites[i];
            var rect = battleSpritePool[i];
            rect.Position = topLeft;
            rect.Size = tex.GetSize();
            rect.Texture = tex;
            rect.Material = GetOrCreateShiftMaterial(shift);
            rect.Visible = true;
        }

        for (int i = count; i < battleSpritePool.Count; i++)
        {
            battleSpritePool[i].Visible = false;
            battleSpritePool[i].Texture = null;
        }
    }

    /// <summary>Clears battle foreground sprites when leaving battle or submitting a world scene plan.</summary>
    public void ClearBattleSprites()
    {
        BattleSpriteCount = 0;
        battleSpriteHost.Visible = false;
        for (int i = 0; i < battleSpritePool.Count; i++)
        {
            battleSpritePool[i].Visible = false;
            battleSpritePool[i].Texture = null;
            battleSpritePool[i].Material = null;
        }
    }

    private ShaderMaterial GetOrCreateShiftMaterial(int colorShift)
    {
        if (!shiftMaterialCache.TryGetValue(colorShift, out var material))
        {
            material = CreateIndexedMaterial(colorShift);
            shiftMaterialCache[colorShift] = material;
        }
        return material;
    }

    /// <summary>Unified Route C entry point for displaying a fullscreen 320x200 <see cref="PalFbpImage"/>
    /// (e.g. Status <c>FBP 0</c>, Equipment <c>FBP 1</c>, Title <c>FBP 2</c>, or cutscene FBPs) inside
    /// the offscreen indexed compositing pipeline (#415 / M14-4). Reuses a single 320x200 RG8 texture
    /// via <see cref="PalRg8FrameBuffer"/> with zero per-switch allocations.</summary>
    public void SetFullScreenFbpOverlay(PalFbpImage? fbp, int colorShift = 0, bool applyWave = false)
    {
        if (fbp is null)
        {
            ClearFullScreenFbpOverlay();
            return;
        }

        if (fbp.Width != PalFbpImage.ExpectedWidth
            || fbp.Height != PalFbpImage.ExpectedHeight
            || fbp.Indices is null
            || fbp.Indices.Length != PalFbpImage.ExpectedByteLength)
        {
            throw new InvalidDataException(
                $"Fullscreen FBP {fbp.FbpId} must be {PalFbpImage.ExpectedWidth}x{PalFbpImage.ExpectedHeight} ({PalFbpImage.ExpectedByteLength} bytes).");
        }

        PalAssetConsumptionProbe.RecordFullscreenFbp(fbp.FbpId);

        if (fullScreenFbpTexture is null)
        {
            fullScreenFbpTexture = PalIndexedTextureFactory.CreateRg8FromIndices(
                PalFbpImage.ExpectedWidth,
                PalFbpImage.ExpectedHeight,
                fbp.Indices);
        }
        else
        {
            fullScreenFbpFrameBuffer.UpdateTexture(
                fullScreenFbpTexture,
                PalFbpImage.ExpectedWidth,
                PalFbpImage.ExpectedHeight,
                fbp.Indices);
        }

        FullScreenFbpUploadCount++;
        ActiveFullScreenFbpId = fbp.FbpId;
        SetFullScreenIndexedOverlayCore(fullScreenFbpTexture, colorShift, applyWave);
    }

    /// <summary>Clears any active fullscreen FBP indexed overlay.</summary>
    public void ClearFullScreenFbpOverlay()
    {
        ActiveFullScreenFbpId = null;
        SetFullScreenIndexedOverlayCore(null, colorShift: 0, applyWave: false);
    }

    /// <summary>Displays or clears a 320x200 RG8 indexed full-screen overlay (for FBP / RNG cutscenes).
    /// When <paramref name="applyWave"/> is true, routes the full-screen frame into <see cref="BgIndexViewport"/>
    /// before <c>BgWaveRect</c> so <c>pal_wave_index.gdshader</c> genuinely processes wavy cutscenes (e.g. PAL_EndingAnimation).</summary>
    public void SetFullScreenIndexedOverlay(Texture2D? rg8Texture, int colorShift = 0, bool applyWave = false)
    {
        if (!ReferenceEquals(rg8Texture, fullScreenFbpTexture))
            ActiveFullScreenFbpId = null;
        SetFullScreenIndexedOverlayCore(rg8Texture, colorShift, applyWave);
    }

    // Foreground indices enter the composite viewport after the background wave pass.
    internal void SetCutsceneForeground(Texture2D texture) =>
        fgLayer.SetCommands([(texture, Vector2.Zero)]);

    private void SetFullScreenIndexedOverlayCore(Texture2D? rg8Texture, int colorShift, bool applyWave)
    {
        if (rg8Texture is not null) SetRedFadeRemap(false);
        if (rg8Texture is not null && applyWave)
        {
            SetBackgroundColorShift(colorShift);
            ClearBattleSprites();
            ResetSceneBackground();
            bgLayer.SetCommands([(rg8Texture, Vector2.Zero)]);
            fgLayer.Clear();
            fullScreenOverlayRect.Texture = null;
            fullScreenOverlayRect.Visible = false;
            FullScreenOverlayUsesWave = true;
            return;
        }

        bool wasWavedOverlay = FullScreenOverlayUsesWave;
        FullScreenOverlayUsesWave = false;
        if (wasWavedOverlay)
        {
            ResetSceneBackground();
            bgLayer.Clear();
            fgLayer.Clear();
        }

        fullScreenOverlayMaterial.SetShaderParameter("color_shift", colorShift);
        fullScreenOverlayRect.Texture = rg8Texture;
        fullScreenOverlayRect.Visible = rg8Texture is not null;
    }

    // GPU scene and restored backup have no CPU pixel copy. Remap after composition, before
    // lookup, without touching the shared LUT or remapping later UI and dialogue layers.
    public void SetRedFadeRemap(bool enabled) => finalLutMaterial.SetShaderParameter("remap_old_white", enabled);

    /// <summary>Updates PAL_ApplyWave (0x0071) uniforms on the background-only wave pass.</summary>
    public void SetWave(int level, int phase)
    {
        WaveLevel = level;
        WavePhase = phase & 31;
        waveMaterial.SetShaderParameter("wave_level", WaveLevel);
        waveMaterial.SetShaderParameter("wave_phase", WavePhase);
    }

    /// <summary>Updates 0x0035 vertical shake offset in logical pixels (exposed edges fill black).</summary>
    public void SetShakeOffsetY(int offsetY)
    {
        ShakeOffsetY = offsetY;
        finalLutMaterial.SetShaderParameter("shake_offset_y", ShakeOffsetY);
    }

    /// <summary>Sets VIDEO_FadeScreen fade_step (-1 = normal, -2 = backup restore, 0..71 = 16-level 6-phase interlaced fade).</summary>
    public void SetFadeStep(int fadeStep)
    {
        FadeStep = fadeStep;
        finalLutMaterial.SetShaderParameter("fade_step", FadeStep);
    }

    /// <summary>0x00A6 backupScreen: schedules a pure-GPU UpdateMode.Once copy from CompositeIndexViewport
    /// into BackupIndexViewport without CPU GetImage() readback (headless-safe, zero texture_storage.h:110).</summary>
    public void BackupScreen()
    {
        if (!IsHeadless)
            BackupIndexViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        HasBackup = true;
        BackupCount++;
    }

    /// <summary>0x008E restoreScreen: switches the final display shader to sample backup_tex (fade_step = -2).
    /// No-op when no backup has been captured yet, preventing sampling of an uninitialized black backup buffer.</summary>
    public void RestoreScreen()
    {
        if (!HasBackup)
            return;
        SetFadeStep(-2);
        RestoreCount++;
    }

    /// <summary>Clears an active 0x008E restore overlay back to live scene rendering (fade_step = -1).</summary>
    public void ClearRestoreOverlay()
    {
        if (FadeStep == -2)
            SetFadeStep(-1);
    }

    private bool offscreenResourcesDetached;

    public override void _ExitTree() => DetachOffscreenResources();

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
            DetachOffscreenResources();
    }

    private void DetachOffscreenResources()
    {
        if (offscreenResourcesDetached) return;
        offscreenResourcesDetached = true;

        // Detach all SubViewport ViewportTextures and Materials on the Godot main thread before
        // child SubViewports are freed (both when exiting the SceneTree and when freed directly
        // without ever entering the tree), preventing background GC finalization of ViewportTexture
        // from touching /root off-thread (propagate_notification / mono_object_disposed_baseref).
        if (GodotObject.IsInstanceValid(BgIndexViewport))
            BgIndexViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        if (GodotObject.IsInstanceValid(CompositeIndexViewport))
            CompositeIndexViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        if (GodotObject.IsInstanceValid(BackupIndexViewport))
            BackupIndexViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;

        if (GodotObject.IsInstanceValid(bgWaveRect))
        {
            bgWaveRect.Texture = null;
            bgWaveRect.Material = null;
        }
        if (GodotObject.IsInstanceValid(backupCopyRect))
            backupCopyRect.Texture = null;
        if (GodotObject.IsInstanceValid(FinalDisplay))
        {
            FinalDisplay.Texture = null;
            FinalDisplay.Material = null;
        }
        if (GodotObject.IsInstanceValid(fullScreenOverlayRect))
        {
            fullScreenOverlayRect.Texture = null;
            fullScreenOverlayRect.Material = null;
        }
        if (GodotObject.IsInstanceValid(bgLayer))
            bgLayer.Material = null;
        if (GodotObject.IsInstanceValid(fgLayer))
            fgLayer.Material = null;
        foreach (var spriteRect in battleSpritePool)
        {
            if (GodotObject.IsInstanceValid(spriteRect))
            {
                spriteRect.Texture = null;
                spriteRect.Material = null;
            }
        }
        battleSpritePool.Clear();
        shiftMaterialCache.Clear();

        finalLutMaterial.SetShaderParameter("backup_tex", default);
        finalLutMaterial.SetShaderParameter("palette_lut", default);
        fullScreenFbpFrameBuffer.Dispose();
        fullScreenFbpTexture = null;
        ActiveFullScreenFbpId = null;
        Palette.Dispose();
    }

    private static SubViewport CreateIndexViewport(
        string name,
        SubViewport.UpdateMode updateMode,
        SubViewport.ClearMode clearMode)
    {
        return new SubViewport
        {
            Name = name,
            Size = new Vector2I(LogicalWidth, LogicalHeight),
            Disable3D = true,
            TransparentBg = false,
            RenderTargetClearMode = clearMode,
            RenderTargetUpdateMode = updateMode,
            CanvasItemDefaultTextureFilter = Viewport.DefaultCanvasItemTextureFilter.Nearest,
        };
    }

    private static Shader LoadShader(string resourceUri, string fileName)
    {
        if (ResourceLoader.Exists(resourceUri))
        {
            var loaded = ResourceLoader.Load<Shader>(resourceUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            if (loaded is not null) return loaded;
        }

        var assembly = typeof(PalOffscreenCompositor).Assembly;
        string? embeddedName = null;
        foreach (string candidate in assembly.GetManifestResourceNames())
        {
            if (candidate.EndsWith(fileName, StringComparison.OrdinalIgnoreCase))
            {
                embeddedName = candidate;
                break;
            }
        }
        if (embeddedName is null)
            throw new InvalidDataException($"Route C shader missing from both '{resourceUri}' and embedded resources.");

        using var stream = assembly.GetManifestResourceStream(embeddedName)
            ?? throw new InvalidDataException($"Failed to open embedded Route C shader '{embeddedName}'.");
        using var reader = new StreamReader(stream);
        return new Shader { Code = reader.ReadToEnd() };
    }
}
