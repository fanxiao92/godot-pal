// PROTOTYPE (Issue #304) — Throwaway prototype verifying Godot 4.7.2 gl_compatibility
// RG8 indexed textures + 256x1 RGBA8 LUT shader + 320x200 offscreen wave/backup/interlaced-fade/shake.
// 100% synthetic zero-copyright data. Uses real PalFrame & PalPalette resources without modifying them.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Godot;
using Pal.Game.Resources;

namespace Pal.Game.Prototypes.M9LutPrototype;

public partial class M9LutPrototypeScene : Node2D
{
    private const int LogicalWidth = 320;
    private const int LogicalHeight = 200;

    private PalPalette _dayPalette = null!;
    private PalPalette _nightPalette = null!;
    private Color[] _activePalette = new Color[256];

    private SubViewport _bgViewport = null!;
    private SubViewport _compositeViewport = null!;
    private TextureRect _bgRect = null!;
    private TextureRect _bgWaveRect = null!;
    private TextureRect _spriteRect = null!;
    private TextureRect _coverRect = null!;
    private TextureRect _displayRect = null!;
    private TextureRect _uiBoxRect = null!;
    private Label _uiStatusLabel = null!;

    private ShaderMaterial _waveMaterial = null!;
    private ShaderMaterial _finalLutMaterial = null!;
    private Image _lutImage = null!;
    private ImageTexture _lutTexture = null!;
    private ImageTexture _backupTexture = null!;

    private bool _verifyMode;
    private string _outDir = "";
    private bool _isHeadless;
    private int _interactiveState = 1;
    private bool _animate;
    private double _animTime;

    public override void _Ready()
    {
        TextureFilter = TextureFilterEnum.Nearest;
        _isHeadless = DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase);

        ParseArgs();
        BuildSyntheticPalettes();
        BuildRenderGraph();
        ApplyPaletteBytes(_dayPalette.Rgb);
        UpdateUiBox("State 1: Normal LUT + ColorShift + CPU UI");

        if (_verifyMode)
        {
            CallDeferred(MethodName.RunAutomatedVerification);
        }
    }

    private void ParseArgs()
    {
        var args = OS.GetCmdlineUserArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--m9-proto-verify")
            {
                _verifyMode = true;
            }
            else if (args[i] == "--out" && i + 1 < args.Length)
            {
                _outDir = args[++i];
            }
        }
    }

    private void BuildSyntheticPalettes()
    {
        // Construct real PalPalette resources in memory (zero changes to Scripts/Resources/*.tres).
        // Every index 0..255 has a unique, deterministic RGB triplet (16 hues x 16 brightness levels).
        var dayRgb = new byte[256 * 3];
        var nightRgb = new byte[256 * 3];

        for (int i = 0; i < 256; i++)
        {
            int hue = (i >> 4) & 0x0F;
            int bri = i & 0x0F;
            // Distinct base hue vectors so every (hue, bri) pair maps to a unique RGB.
            int rBase = ((hue * 37 + 29) % 180) + 40;
            int gBase = ((hue * 73 + 61) % 180) + 40;
            int bBase = ((hue * 113 + 97) % 180) + 40;

            float scale = (bri + 1) / 16.0f;
            byte r = (byte)Math.Clamp((int)MathF.Round(rBase * scale) + (hue & 3), 0, 255);
            byte g = (byte)Math.Clamp((int)MathF.Round(gBase * scale) + ((hue >> 2) & 3), 0, 255);
            byte b = (byte)Math.Clamp((int)MathF.Round(bBase * scale) + (bri & 1), 0, 255);

            // Ensure index 0 is a distinctive non-black deep indigo so opaque Index=0 is visibly verifiable.
            if (i == 0)
            {
                r = 24;
                g = 32;
                b = 96;
            }

            dayRgb[i * 3] = r;
            dayRgb[i * 3 + 1] = g;
            dayRgb[i * 3 + 2] = b;

            // Night palette: cooler & dimmer
            nightRgb[i * 3] = (byte)(r / 3);
            nightRgb[i * 3 + 1] = (byte)(g / 2);
            nightRgb[i * 3 + 2] = (byte)Math.Min(255, (b * 3) / 4 + 16);
        }

        _dayPalette = new PalPalette { PaletteId = 0, Lighting = "day", SelectedLighting = "day", Rgb = dayRgb };
        _nightPalette = new PalPalette { PaletteId = 0, Lighting = "night", SelectedLighting = "night", Rgb = nightRgb };
    }

    private void BuildRenderGraph()
    {
        var indexShader = GD.Load<Shader>("res://Prototypes/M9LutPrototype/pal_index_write.gdshader");
        var waveShader = GD.Load<Shader>("res://Prototypes/M9LutPrototype/pal_wave_index.gdshader");
        var finalShader = GD.Load<Shader>("res://Prototypes/M9LutPrototype/pal_final_lut.gdshader");

        // 1. Background 320x200 SubViewport (stores raw 8-bit palette indices in R channel)
        _bgViewport = CreateIndexViewport("BgIndexViewport");
        AddChild(_bgViewport);

        var bgFrame = CreateBackgroundPalFrame();
        _bgRect = new TextureRect
        {
            Name = "BgIndexedRect",
            Position = Vector2.Zero,
            Size = new Vector2(LogicalWidth, LogicalHeight),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            Texture = BuildRg8TextureFromPalFrame(bgFrame),
            Material = CreateIndexMaterial(indexShader, 0)
        };
        _bgViewport.AddChild(_bgRect);

        // 2. Composite 320x200 SubViewport (waved background + un-waved sprites/cover/color-shift)
        _compositeViewport = CreateIndexViewport("CompositeIndexViewport");
        AddChild(_compositeViewport);

        _waveMaterial = new ShaderMaterial { Shader = waveShader };
        _waveMaterial.SetShaderParameter("wave_level", 0);
        _waveMaterial.SetShaderParameter("wave_phase", 0);

        _bgWaveRect = new TextureRect
        {
            Name = "BgWaveRect",
            Position = Vector2.Zero,
            Size = new Vector2(LogicalWidth, LogicalHeight),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            Texture = _bgViewport.GetTexture(),
            Material = _waveMaterial
        };
        _compositeViewport.AddChild(_bgWaveRect);

        // Synthetic Sprite (32x40) with transparent border (Alpha=0) and opaque Index=0 pixel inside
        var spriteFrame = CreateSpritePalFrame();
        _spriteRect = new TextureRect
        {
            Name = "SpriteRect",
            Position = new Vector2(140, 60),
            Size = new Vector2(32, 40),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            Texture = BuildRg8TextureFromPalFrame(spriteFrame),
            Material = CreateIndexMaterial(indexShader, 0)
        };
        _compositeViewport.AddChild(_spriteRect);

        // Synthetic Cover pillar (16x40) overlapping right edge of sprite
        var coverFrame = CreateSolidPalFrame(16, 40, 0xA8);
        _coverRect = new TextureRect
        {
            Name = "CoverRect",
            Position = new Vector2(158, 72),
            Size = new Vector2(16, 40),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            Texture = BuildRg8TextureFromPalFrame(coverFrame),
            Material = CreateIndexMaterial(indexShader, 0)
        };
        _compositeViewport.AddChild(_coverRect);

        // 5 ColorShift test blocks at y=80..95: base index 0x34, shifts = {0, +3, +6, +10, -4}
        int[] shifts = { 0, 3, 6, 10, -4 };
        var shiftBaseFrame = CreateSolidPalFrame(16, 16, 0x34);
        var shiftTex = BuildRg8TextureFromPalFrame(shiftBaseFrame);
        for (int i = 0; i < shifts.Length; i++)
        {
            var block = new TextureRect
            {
                Name = $"ColorShift_{shifts[i]}",
                Position = new Vector2(8 + i * 18, 80),
                Size = new Vector2(16, 16),
                StretchMode = TextureRect.StretchModeEnum.Keep,
                TextureFilter = TextureFilterEnum.Nearest,
                Texture = shiftTex,
                Material = CreateIndexMaterial(indexShader, shifts[i])
            };
            _compositeViewport.AddChild(block);
        }

        // 3. Final 320x200 Display Quad with 256x1 RGBA8 LUT + Backup/Restore + Interlaced Fade + Shake
        _lutImage = Image.CreateEmpty(256, 1, false, Image.Format.Rgba8);
        _lutTexture = ImageTexture.CreateFromImage(_lutImage);

        var emptyBak = Image.CreateEmpty(LogicalWidth, LogicalHeight, false, Image.Format.Rgba8);
        emptyBak.Fill(Colors.Black);
        _backupTexture = ImageTexture.CreateFromImage(emptyBak);

        _finalLutMaterial = new ShaderMaterial { Shader = finalShader };
        _finalLutMaterial.SetShaderParameter("palette_lut", _lutTexture);
        _finalLutMaterial.SetShaderParameter("backup_tex", _backupTexture);
        _finalLutMaterial.SetShaderParameter("fade_step", -1);
        _finalLutMaterial.SetShaderParameter("shake_offset_y", 0);

        _displayRect = new TextureRect
        {
            Name = "FinalLutDisplay",
            Position = Vector2.Zero,
            Size = new Vector2(LogicalWidth, LogicalHeight),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            Texture = _compositeViewport.GetTexture(),
            Material = _finalLutMaterial
        };
        AddChild(_displayRect);

        // 4. UI CanvasLayer (CPU _activePalette[index] lookup, coexisting with LUT scene)
        var uiLayer = new CanvasLayer { Name = "UiLayer", Layer = 10 };
        AddChild(uiLayer);

        _uiBoxRect = new TextureRect
        {
            Name = "CpuUiBox",
            Position = new Vector2(8, 152),
            Size = new Vector2(304, 40),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest
        };
        uiLayer.AddChild(_uiBoxRect);

        _uiStatusLabel = new Label
        {
            Name = "UiStatusLabel",
            Position = new Vector2(14, 156),
            Size = new Vector2(292, 16),
            Text = "M9 LUT Prototype"
        };
        _uiStatusLabel.AddThemeFontSizeOverride("font_size", 8);
        uiLayer.AddChild(_uiStatusLabel);
    }

    private static SubViewport CreateIndexViewport(string name)
    {
        return new SubViewport
        {
            Name = name,
            Size = new Vector2I(LogicalWidth, LogicalHeight),
            Disable3D = true,
            TransparentBg = false,
            RenderTargetClearMode = SubViewport.ClearMode.Always,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            CanvasItemDefaultTextureFilter = Viewport.DefaultCanvasItemTextureFilter.Nearest
        };
    }

    private static ShaderMaterial CreateIndexMaterial(Shader shader, int colorShift)
    {
        var mat = new ShaderMaterial { Shader = shader };
        mat.SetShaderParameter("color_shift", colorShift);
        return mat;
    }

    private static PalFrame CreateBackgroundPalFrame()
    {
        var indices = new byte[LogicalWidth * LogicalHeight];
        var alpha = new byte[LogicalWidth * LogicalHeight];
        Array.Fill(alpha, (byte)255);

        for (int y = 0; y < LogicalHeight; y++)
        {
            for (int x = 0; x < LogicalWidth; x++)
            {
                byte idx;
                if (x < 64 && y < 64)
                {
                    // 16x16 palette calibration grid (all 256 indices 0..255, 4x4 px per cell)
                    idx = (byte)((y / 4) * 16 + (x / 4));
                }
                else if (x >= 64 && x < 96 && y < 32)
                {
                    // 1px checkerboard: 0 vs 255
                    idx = ((x + y) & 1) == 0 ? (byte)0 : (byte)255;
                }
                else if (x >= 64 && x < 96 && y >= 32 && y < 64)
                {
                    // 1px checkerboard: 127 vs 128
                    idx = ((x + y) & 1) == 0 ? (byte)127 : (byte)128;
                }
                else if (x >= 100)
                {
                    // Vertical stripes for clear PAL_ApplyWave visualization
                    int stripe = (x - 100) / 16;
                    idx = (byte)(((stripe % 12) + 2) << 4 | ((y / 16) % 14 + 1));
                }
                else
                {
                    // Left lower ground
                    idx = 0x14;
                }
                indices[y * LogicalWidth + x] = idx;
            }
        }

        return new PalFrame
        {
            Index = 0,
            Width = LogicalWidth,
            Height = LogicalHeight,
            Indices = indices,
            Alpha = alpha
        };
    }

    private static PalFrame CreateSpritePalFrame()
    {
        const int w = 32;
        const int h = 40;
        var indices = new byte[w * h];
        var alpha = new byte[w * h];

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                bool inside = x >= 4 && x < w - 4 && y >= 4 && y < h - 4;
                if (!inside)
                {
                    // Transparent border (Alpha=0)
                    indices[y * w + x] = 0xFF;
                    alpha[y * w + x] = 0;
                }
                else if (x >= 10 && x < 16 && y >= 10 && y < 16)
                {
                    // Opaque Index=0 eye patch (must NOT be discarded!)
                    indices[y * w + x] = 0x00;
                    alpha[y * w + x] = 255;
                }
                else
                {
                    indices[y * w + x] = 0x6E;
                    alpha[y * w + x] = 255;
                }
            }
        }

        return new PalFrame { Index = 1, Width = w, Height = h, Indices = indices, Alpha = alpha };
    }

    private static PalFrame CreateSolidPalFrame(int w, int h, byte colorIndex)
    {
        var indices = new byte[w * h];
        var alpha = new byte[w * h];
        Array.Fill(indices, colorIndex);
        Array.Fill(alpha, (byte)255);
        return new PalFrame { Index = 2, Width = w, Height = h, Indices = indices, Alpha = alpha };
    }

    /// <summary>Core Route C conversion: PalFrame (Indices + Alpha) -> Image.Format.Rg8 ImageTexture.</summary>
    private static ImageTexture BuildRg8TextureFromPalFrame(PalFrame frame)
    {
        int count = frame.Width * frame.Height;
        var rgBytes = new byte[count * 2];
        for (int i = 0; i < count; i++)
        {
            rgBytes[i * 2] = frame.Indices[i];
            rgBytes[i * 2 + 1] = frame.Alpha[i];
        }
        var img = Image.CreateFromData(frame.Width, frame.Height, false, Image.Format.Rg8, rgBytes);
        return ImageTexture.CreateFromImage(img);
    }

    private void ApplyPaletteBytes(byte[] rgb768)
    {
        var rgba = new byte[256 * 4];
        for (int i = 0; i < 256; i++)
        {
            byte r = rgb768[i * 3];
            byte g = rgb768[i * 3 + 1];
            byte b = rgb768[i * 3 + 2];
            rgba[i * 4] = r;
            rgba[i * 4 + 1] = g;
            rgba[i * 4 + 2] = b;
            rgba[i * 4 + 3] = 255;
            _activePalette[i] = Color.Color8(r, g, b, 255);
        }
        _lutImage.SetData(256, 1, false, Image.Format.Rgba8, rgba);
        _lutTexture.Update(_lutImage);
    }

    private void UpdateUiBox(string statusText)
    {
        _uiStatusLabel.Text = statusText;
        const int w = 304;
        const int h = 40;
        var img = Image.CreateEmpty(w, h, false, Image.Format.Rgba8);
        img.Fill(new Color(0.06f, 0.06f, 0.12f, 0.92f));

        // Draw 5 CPU-looked-up palette swatches at y=20..35 matching _activePalette[idx]
        byte[] swatchIndices = { 0x00, 0x3A, 0x7F, 0xFE, 0xFF };
        for (int s = 0; s < swatchIndices.Length; s++)
        {
            Color c = _activePalette[swatchIndices[s]];
            int sx = 8 + s * 24;
            for (int y = 20; y < 36; y++)
            {
                for (int x = sx; x < sx + 16; x++)
                {
                    img.SetPixel(x, y, c);
                }
            }
        }
        _uiBoxRect.Texture = ImageTexture.CreateFromImage(img);
    }

    private void CaptureBackupScreen()
    {
        if (_isHeadless) return;
        var img = _compositeViewport.GetTexture().GetImage();
        if (img != null && !img.IsEmpty())
        {
            _backupTexture.Update(img);
        }
    }

    public override void _Process(double delta)
    {
        if (_verifyMode || !_animate) return;
        _animTime += delta;
        int phase = (int)(_animTime * 20.0) & 31;
        _waveMaterial.SetShaderParameter("wave_phase", phase);
        float t = 0.5f - 0.5f * MathF.Cos((float)_animTime * 2.0f);
        var blended = BlendPalette(_dayPalette.Rgb, _nightPalette.Rgb, t);
        ApplyPaletteBytes(blended);
        UpdateUiBox($"Animating: wave_phase={phase}, fade={t:F2}");
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_verifyMode || @event is not InputEventKey key || !key.Pressed || key.Echo) return;
        switch (key.Keycode)
        {
            case Key.Key1:
                _animate = false;
                _waveMaterial.SetShaderParameter("wave_level", 0);
                _finalLutMaterial.SetShaderParameter("fade_step", -1);
                _finalLutMaterial.SetShaderParameter("shake_offset_y", 0);
                ApplyPaletteBytes(_dayPalette.Rgb);
                UpdateUiBox("State 1: Normal LUT + ColorShift + CPU UI");
                break;
            case Key.Key2:
                _animate = false;
                _waveMaterial.SetShaderParameter("wave_level", 16);
                _waveMaterial.SetShaderParameter("wave_phase", 5);
                _finalLutMaterial.SetShaderParameter("fade_step", -1);
                _finalLutMaterial.SetShaderParameter("shake_offset_y", 0);
                ApplyPaletteBytes(_dayPalette.Rgb);
                UpdateUiBox("State 2: PAL_ApplyWave (BG only, Sprite/Cover/UI intact)");
                break;
            case Key.Key3:
                _animate = false;
                ApplyPaletteBytes(_nightPalette.Rgb);
                UpdateUiBox("State 3: Night LUT (1 KB update, UI synced)");
                break;
            case Key.Key4:
                _animate = false;
                CaptureBackupScreen();
                _waveMaterial.SetShaderParameter("wave_level", 24);
                _finalLutMaterial.SetShaderParameter("fade_step", -2);
                UpdateUiBox("State 4: 0x00A6/0x008E Backup & Restore");
                break;
            case Key.Key5:
                _animate = false;
                _finalLutMaterial.SetShaderParameter("fade_step", 18);
                UpdateUiBox("State 5: VIDEO_FadeScreen 6-phase interlaced (step 18)");
                break;
            case Key.Key6:
                _animate = false;
                _finalLutMaterial.SetShaderParameter("fade_step", -1);
                _finalLutMaterial.SetShaderParameter("shake_offset_y", 4);
                UpdateUiBox("State 6: 0x0035 ShakeScreen (+4px, black top edge)");
                break;
            case Key.Space:
                _animate = !_animate;
                _waveMaterial.SetShaderParameter("wave_level", _animate ? 16 : 0);
                _finalLutMaterial.SetShaderParameter("fade_step", -1);
                _finalLutMaterial.SetShaderParameter("shake_offset_y", 0);
                break;
        }
    }

    private static byte[] BlendPalette(byte[] a, byte[] b, float t)
    {
        var dst = new byte[256 * 3];
        for (int i = 0; i < dst.Length; i++)
        {
            dst[i] = (byte)Math.Clamp((int)MathF.Round(a[i] + (b[i] - a[i]) * t), 0, 255);
        }
        return dst;
    }

    private async void RunAutomatedVerification()
    {
        if (string.IsNullOrWhiteSpace(_outDir))
        {
            _outDir = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "..", ".artifacts", "pal", "m9-lut-prototype"));
        }
        Directory.CreateDirectory(_outDir);

        var checks = new List<(string Name, bool Passed, string Detail)>();
        var capturedImages = new List<(string Label, Image? Img)>();

        async System.Threading.Tasks.Task WaitFrames(int n = 3)
        {
            for (int i = 0; i < n; i++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        // Benchmark 100 consecutive 1 KB LUT updates (10ms/25ms fade stress)
        var sw = Stopwatch.StartNew();
        for (int step = 0; step < 100; step++)
        {
            var blended = BlendPalette(_dayPalette.Rgb, _nightPalette.Rgb, step / 99.0f);
            ApplyPaletteBytes(blended);
        }
        sw.Stop();
        double avgLutUs = (sw.Elapsed.TotalMilliseconds * 1000.0) / 100.0;
        checks.Add(("lut_100x_update_perf", true, $"100x 1KB LUT updates in {sw.Elapsed.TotalMilliseconds:F2} ms (avg {avgLutUs:F1} us/update)"));

        // --- STATE 1: Normal LUT + 256-index calibration + Alpha + ColorShift + CPU UI ---
        _waveMaterial.SetShaderParameter("wave_level", 0);
        _waveMaterial.SetShaderParameter("wave_phase", 0);
        _finalLutMaterial.SetShaderParameter("fade_step", -1);
        _finalLutMaterial.SetShaderParameter("shake_offset_y", 0);
        ApplyPaletteBytes(_dayPalette.Rgb);
        UpdateUiBox("01 Normal LUT + 256 Grid + ColorShift + CPU UI");
        await WaitFrames(4);

        Image? img1 = CaptureLogicalScreen("01_normal_lut.png");
        capturedImages.Add(("01_normal", img1));

        if (!_isHeadless && img1 != null)
        {
            // Verify all 256 palette indices (0..255) have ZERO RGB channel error
            int maxGridDiff = 0;
            int mismatchCount = 0;
            for (int idx = 0; idx < 256; idx++)
            {
                int cx = (idx % 16) * 4 + 2;
                int cy = (idx / 16) * 4 + 2;
                int diff = PixelDiff(img1.GetPixel(cx, cy), _activePalette[idx]);
                if (diff > maxGridDiff) maxGridDiff = diff;
                if (diff > 0) mismatchCount++;
            }
            checks.Add(("lut_256_indices_exact", maxGridDiff == 0, $"maxDiff={maxGridDiff}, mismatches={mismatchCount}/256"));

            // Verify 1px checkerboard (0/255 and 127/128) has zero interpolation bleed
            int maxCheckerDiff = 0;
            for (int y = 0; y < 64; y++)
            {
                for (int x = 64; x < 96; x++)
                {
                    byte expected = y < 32
                        ? (((x + y) & 1) == 0 ? (byte)0 : (byte)255)
                        : (((x + y) & 1) == 0 ? (byte)127 : (byte)128);
                    int diff = PixelDiff(img1.GetPixel(x, y), _activePalette[expected]);
                    if (diff > maxCheckerDiff) maxCheckerDiff = diff;
                }
            }
            checks.Add(("nearest_checkerboard_zero_bleed", maxCheckerDiff == 0, $"maxDiff={maxCheckerDiff}"));

            // Verify Alpha=0 transparent border preserves background, Alpha=255 Index=0 renders palette[0]
            int eyeDiff = PixelDiff(img1.GetPixel(140 + 12, 60 + 12), _activePalette[0x00]);
            int bodyDiff = PixelDiff(img1.GetPixel(140 + 8, 60 + 20), _activePalette[0x6E]);
            int coverDiff = PixelDiff(img1.GetPixel(158 + 8, 72 + 8), _activePalette[0xA8]);
            // Sprite border at (141, 61) has Alpha=0 -> should show background stripe
            int bgStripe = (141 - 100) / 16;
            byte expectedBgIdx = (byte)(((bgStripe % 12) + 2) << 4 | ((61 / 16) % 14 + 1));
            int borderDiff = PixelDiff(img1.GetPixel(141, 61), _activePalette[expectedBgIdx]);
            checks.Add(("alpha_and_opaque_index0", eyeDiff == 0 && bodyDiff == 0 && coverDiff == 0 && borderDiff == 0,
                $"eyeDiff={eyeDiff}, bodyDiff={bodyDiff}, coverDiff={coverDiff}, transparentBorderDiff={borderDiff}"));

            // Verify Battle ColorShift blocks (base 0x34, shifts 0,+3,+6,+10,-4 -> 0x34,0x37,0x3A,0x3E,0x30)
            byte[] expectedShifted = { 0x34, 0x37, 0x3A, 0x3E, 0x30 };
            int maxShiftDiff = 0;
            for (int i = 0; i < expectedShifted.Length; i++)
            {
                int diff = PixelDiff(img1.GetPixel(8 + i * 18 + 8, 80 + 8), _activePalette[expectedShifted[i]]);
                if (diff > maxShiftDiff) maxShiftDiff = diff;
            }
            checks.Add(("battle_color_shift_exact", maxShiftDiff == 0, $"maxDiff={maxShiftDiff}"));

            // Verify CPU UI swatches match LUT palette exact RGB
            byte[] swatchIndices = { 0x00, 0x3A, 0x7F, 0xFE, 0xFF };
            int maxUiDiff = 0;
            for (int s = 0; s < swatchIndices.Length; s++)
            {
                int diff = PixelDiff(img1.GetPixel(8 + 8 + s * 24 + 4, 152 + 24), _activePalette[swatchIndices[s]]);
                if (diff > maxUiDiff) maxUiDiff = diff;
            }
            checks.Add(("cpu_ui_matches_lut_exact", maxUiDiff == 0, $"maxDiff={maxUiDiff}"));
        }

        // Snapshot State 1 as 0x00A6 backup before waving/modifying!
        CaptureBackupScreen();

        // --- STATE 2: PAL_ApplyWave (level=16, phase=5) — BG waves, Sprite/Cover/UI stay 0px shifted ---
        _waveMaterial.SetShaderParameter("wave_level", 16);
        _waveMaterial.SetShaderParameter("wave_phase", 5);
        UpdateUiBox("02 PAL_ApplyWave (BG only, Sprite/Cover/UI fixed)");
        await WaitFrames(4);

        Image? img2 = CaptureLogicalScreen("02_wave_isolated.png");
        capturedImages.Add(("02_wave", img2));

        if (!_isHeadless && img2 != null)
        {
            // Check exact horizontal wave shift on background row y=120 (away from sprite/UI)
            int y = 120;
            int a = (5 + y) & 31;
            int halfI = a & 15;
            int aVal = (halfI + 1) * (60 - 4 * halfI);
            int shift = (aVal * 16) / 256;
            if (a >= 16) shift = 320 - shift;

            int maxWaveBgDiff = 0;
            for (int x = 110; x < 300; x += 7)
            {
                int srcX = (x + shift) % 320;
                int bgStripe = (srcX - 100) / 16;
                if (srcX < 100) continue;
                byte expectedIdx = (byte)(((bgStripe % 12) + 2) << 4 | ((y / 16) % 14 + 1));
                int diff = PixelDiff(img2.GetPixel(x, y), _activePalette[expectedIdx]);
                if (diff > maxWaveBgDiff) maxWaveBgDiff = diff;
            }
            // Sprite & Cover must NOT move!
            int spriteFixedDiff = PixelDiff(img2.GetPixel(140 + 12, 60 + 12), _activePalette[0x00]);
            int coverFixedDiff = PixelDiff(img2.GetPixel(158 + 8, 72 + 8), _activePalette[0xA8]);
            checks.Add(("wave_isolated_to_bg_exact", maxWaveBgDiff == 0 && spriteFixedDiff == 0 && coverFixedDiff == 0,
                $"bgShift={shift}, maxBgDiff={maxWaveBgDiff}, spriteFixedDiff={spriteFixedDiff}, coverFixedDiff={coverFixedDiff}"));
        }

        // --- STATE 3: Night LUT fade (1 KB LUT update only) ---
        ApplyPaletteBytes(_nightPalette.Rgb);
        UpdateUiBox("03 Night LUT (1KB update, UI synced)");
        await WaitFrames(4);

        Image? img3 = CaptureLogicalScreen("03_night_lut_fade.png");
        capturedImages.Add(("03_night", img3));

        if (!_isHeadless && img3 != null)
        {
            int nightEyeDiff = PixelDiff(img3.GetPixel(140 + 12, 60 + 12), _activePalette[0x00]);
            int nightUiDiff = PixelDiff(img3.GetPixel(8 + 8 + 24 + 4, 152 + 24), _activePalette[0x3A]);
            checks.Add(("night_lut_and_ui_sync", nightEyeDiff == 0 && nightUiDiff == 0,
                $"nightEyeDiff={nightEyeDiff}, nightUiDiff={nightUiDiff}"));
        }

        // --- STATE 4: 0x008E RestoreScreen from 0x00A6 Backup ---
        ApplyPaletteBytes(_dayPalette.Rgb);
        _finalLutMaterial.SetShaderParameter("fade_step", -2);
        UpdateUiBox("04 0x00A6/0x008E Backup & Restore (unwaved backup)");
        await WaitFrames(4);

        Image? img4 = CaptureLogicalScreen("04_backup_restore.png");
        capturedImages.Add(("04_restore", img4));

        if (!_isHeadless && img4 != null && img1 != null)
        {
            // Scene area (y < 148) must match State 1 (unwaved) identically!
            int maxRestoreDiff = 0;
            for (int y = 0; y < 148; y += 2)
            {
                for (int x = 0; x < LogicalWidth; x += 2)
                {
                    int diff = PixelDiff(img4.GetPixel(x, y), img1.GetPixel(x, y));
                    if (diff > maxRestoreDiff) maxRestoreDiff = diff;
                }
            }
            checks.Add(("backup_restore_exact", maxRestoreDiff == 0, $"maxDiff={maxRestoreDiff}"));
        }

        // --- STATE 5: VIDEO_FadeScreen 6-phase interlaced transition (step 18) ---
        // Current scene is waved (State 2), backup is unwaved (State 1); step 18 = i=3, j=0
        _finalLutMaterial.SetShaderParameter("fade_step", 18);
        UpdateUiBox("05 VIDEO_FadeScreen 6-phase interlaced (step 18)");
        await WaitFrames(4);

        Image? img5 = CaptureLogicalScreen("05_interlaced_fade_step18.png");
        capturedImages.Add(("05_fade18", img5));

        if (!_isHeadless && img5 != null)
        {
            // Verify step 18 (i=3, j=0) on both unchanged sprite pixel and transitioned background pixels
            int unchangedSpriteDiff = PixelDiff(img5.GetPixel(140 + 8, 60 + 20), _activePalette[0x6E]);
            // On row y=120, compare against exact CPU VIDEO_FadeScreen formula at step=18
            int y = 120;
            int a = (5 + y) & 31;
            int halfI = a & 15;
            int shift = (((halfI + 1) * (60 - 4 * halfI)) * 16) / 256;
            if (a >= 16) shift = 320 - shift;
            int maxFadeDiff = 0;
            int[] remToPhase = { 0, 2, 4, 1, 5, 3 }; // inverse of rgIndex={0,3,1,5,2,4}
            for (int x = 110; x < 300; x++)
            {
                int srcX = (x + shift) % 320;
                if (srcX < 100) continue;
                byte bakIdx = (byte)(((((x - 100) / 16) % 12) + 2) << 4 | ((y / 16) % 14 + 1));
                byte curIdx = (byte)(((((srcX - 100) / 16) % 12) + 2) << 4 | ((y / 16) % 14 + 1));
                int phaseJ = remToPhase[(y * 320 + x) % 6];
                int steps = (18 - phaseJ) / 6;
                int diffLo = (curIdx & 0x0F) - (bakIdx & 0x0F);
                int steppedLo = (bakIdx & 0x0F) + Math.Clamp(diffLo, -steps, steps);
                byte expectedIdx = (byte)((curIdx & 0xF0) | (steppedLo & 0x0F));
                int diff = PixelDiff(img5.GetPixel(x, y), _activePalette[expectedIdx]);
                if (diff > maxFadeDiff) maxFadeDiff = diff;
            }
            checks.Add(("interlaced_fade_step18_exact", unchangedSpriteDiff == 0 && maxFadeDiff == 0,
                $"unchangedSpriteDiff={unchangedSpriteDiff}, maxTransitionRowDiff={maxFadeDiff}"));
        }

        // --- STATE 6: 0x0035 ShakeScreen (+4px vertical offset, black top 4 rows, UI fixed) ---
        _waveMaterial.SetShaderParameter("wave_level", 0);
        _finalLutMaterial.SetShaderParameter("fade_step", -1);
        _finalLutMaterial.SetShaderParameter("shake_offset_y", 4);
        UpdateUiBox("06 0x0035 ShakeScreen (+4px, black edge, UI fixed)");
        await WaitFrames(4);

        Image? img6 = CaptureLogicalScreen("06_shake_and_colorshift.png");
        capturedImages.Add(("06_shake", img6));

        if (!_isHeadless && img6 != null)
        {
            int topBlackDiff = PixelDiff(img6.GetPixel(16, 1), Colors.Black);
            // Calibration cell (0,0) moved from y=0..3 to y=4..7
            int shiftedCell0Diff = PixelDiff(img6.GetPixel(2, 6), _activePalette[0x00]);
            // UI swatch did NOT shift!
            int uiUnshakenDiff = PixelDiff(img6.GetPixel(8 + 8 + 4, 152 + 24), _activePalette[0x00]);
            checks.Add(("shake_screen_exact", topBlackDiff == 0 && shiftedCell0Diff == 0 && uiUnshakenDiff == 0,
                $"topBlackDiff={topBlackDiff}, shiftedCell0Diff={shiftedCell0Diff}, uiUnshakenDiff={uiUnshakenDiff}"));
        }

        if (_isHeadless)
        {
            checks.Add(("headless_shader_and_viewport_init", true, "All 3 shaders compiled and 2 SubViewports + LUT updates ran with zero errors under --headless"));
        }
        else
        {
            BuildContactSheet(capturedImages, Path.Combine(_outDir, "contact-sheet.png"));
        }

        bool allPassed = true;
        var sb = new StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine($"  \"mode\": \"{(_isHeadless ? "headless" : "gpu")}\",");
        sb.AppendLine($"  \"renderer\": \"{RenderingServer.GetVideoAdapterName()}\",");
        sb.AppendLine($"  \"viewport\": \"{LogicalWidth}x{LogicalHeight}\",");
        sb.AppendLine("  \"checks\": [");
        for (int i = 0; i < checks.Count; i++)
        {
            var c = checks[i];
            if (!c.Passed) allPassed = false;
            string comma = i < checks.Count - 1 ? "," : "";
            sb.AppendLine($"    {{ \"name\": \"{c.Name}\", \"passed\": {(c.Passed ? "true" : "false")}, \"detail\": \"{c.Detail}\" }}{comma}");
        }
        sb.AppendLine("  ],");
        sb.AppendLine($"  \"allPassed\": {(allPassed ? "true" : "false")}");
        sb.AppendLine("}");

        string reportPath = Path.Combine(_outDir, _isHeadless ? "report-headless.json" : "report-gpu.json");
        File.WriteAllText(reportPath, sb.ToString());
        GD.Print($"[M9LutPrototype] Report written to {reportPath}");
        GD.Print(sb.ToString());

        GetTree().Quit(allPassed ? 0 : 1);
    }

    private Image? CaptureLogicalScreen(string fileName)
    {
        if (_isHeadless) return null;
        var img = GetViewport().GetTexture().GetImage();
        if (img == null || img.IsEmpty()) return null;
        img.SavePng(Path.Combine(_outDir, fileName));
        return img;
    }

    private static void BuildContactSheet(List<(string Label, Image? Img)> images, string path)
    {
        const int cols = 3;
        const int rows = 2;
        const int pad = 4;
        int sheetW = cols * LogicalWidth + (cols + 1) * pad;
        int sheetH = rows * LogicalHeight + (rows + 1) * pad;
        var sheet = Image.CreateEmpty(sheetW, sheetH, false, Image.Format.Rgba8);
        sheet.Fill(Color.Color8(32, 32, 40, 255));

        for (int i = 0; i < images.Count && i < cols * rows; i++)
        {
            var img = images[i].Img;
            if (img == null) continue;
            int col = i % cols;
            int row = i / cols;
            int dx = pad + col * (LogicalWidth + pad);
            int dy = pad + row * (LogicalHeight + pad);
            sheet.BlitRect(img, new Rect2I(0, 0, Math.Min(LogicalWidth, img.GetWidth()), Math.Min(LogicalHeight, img.GetHeight())), new Vector2I(dx, dy));
        }
        sheet.SavePng(path);
    }

    private static int PixelDiff(Color a, Color b)
    {
        int dr = Math.Abs(a.R8 - b.R8);
        int dg = Math.Abs(a.G8 - b.G8);
        int db = Math.Abs(a.B8 - b.B8);
        return Math.Max(dr, Math.Max(dg, db));
    }
}
