using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Godot;
using Pal.Core;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.Dialogue;

/// <summary>Route C indexed dialogue display (#416 / M14-5 Batch U1).
/// Renders portraits, prompt animations, centered <c>44..46</c> single-line boxes, and bitmap text
/// via RG8 indexed textures and a shared 256x1 LUT (<see cref="PalUiLutContext"/>), eliminating
/// per-pixel CPU RGBA8 rebuilds and staying pixel-synchronized with 0x004F/0x0050/0x0051 fades.</summary>
public partial class PalDialogueDisplay : Control
{
    private const byte TitleColorIndex = 0x8C;

    private readonly PalUiLutContext lutContext;
    private readonly PalUiBoxLayer boxLayer;
    private readonly PalIndexedDrawLayer portraitLayer;
    private readonly PalIndexedDrawLayer promptLayer;
    private readonly PalIndexedTextBuffer textBuffer;
    private readonly TextureRect textRect;
    private readonly Dictionary<PalDialogueIndexedImage, ImageTexture> rg8ImageCache = new();
    private readonly List<PalUiBoxDrawPlan> activeBoxPlans = new(1);

    private DialogueDisplaySession? _session;
    private PalDialogueFont? _font;
    private PalDialogueIndexedImage? _portrait;
    private PalDialogueIndexedImage[] _prompts = [];
    private PalUiSpriteSheet? _uiSheet;
    private Color[] _palette = [];
    private Color[] _activePalette = [];
    private int _portraitId;
    private bool _advancePressed;
    private bool _acceleratePressed;
    private bool _simulationPaused;
    private bool _skipNextFrameDelta;

    public void SetSimulationPaused(bool paused)
    {
        if (_simulationPaused && !paused)
            _skipNextFrameDelta = true;
        _simulationPaused = paused;
    }
    private int _lastPaletteRotation;
    private string _box = "upper";
    private (Texture2D Texture, Vector2 Position)[]? collectedItemLayers;
    private bool failed;

    /// <summary>The dialogue box the current request selected (upper, lower, centerWindow, center).</summary>
    public string DisplayBox => _box;
    public PalUiLutContext LutContext => lutContext;
    public PalIndexedTextBuffer TextBuffer => textBuffer;
    public IReadOnlyList<PalUiBoxDrawPlan> ActiveBoxPlans => activeBoxPlans;
    public Vector2I LastPortraitPosition { get; private set; }
    public Vector2I LastTextOrigin { get; private set; }
    public bool PortraitOnRight => _box is "lower";

    public event Action<Color[]>? ActivePaletteChanged;
    public event Action? BackgroundRestoreRequested;
    // Emitted at the end of the actual update, after palette restoration and redraw scheduling.
    public event Action? UpdateCompleted;
    public event Action<Exception>? Failed;
    public DialogueDisplaySession? Session => _session;
    public DialogueDisplaySnapshot? Current => _session?.Current;
    /// <summary>True while a dialogue session is active and not yet completed.</summary>
    public bool IsActive => _session is not null && _session.Current.Phase != DialogueDisplayPhase.Completed;
    /// <summary>True when the active dialogue accepts an advance press (waiting for advance or centerWindow).</summary>
    public bool AcceptsAdvance => _session is not null
        && (_session.Current.Phase == DialogueDisplayPhase.WaitingForAdvance || _box == "centerWindow");

    /// <summary>Explicitly feeds logical advance/accelerate input from <see cref="Main"/>'s single-frame pipeline.</summary>
    public void SubmitInput(bool advance, bool accelerate)
    {
        if (!IsActive) return;
        _advancePressed |= advance;
        _acceleratePressed |= accelerate;
    }

    public PalDialogueDisplay(PalUiLutContext sharedLutContext)
    {
        ArgumentNullException.ThrowIfNull(sharedLutContext);
        TextureFilter = TextureFilterEnum.Nearest;
        lutContext = sharedLutContext;

        boxLayer = new PalUiBoxLayer { Name = "DialogueBoxLayer" };
        boxLayer.BindLutContext(lutContext);
        AddChild(boxLayer);

        portraitLayer = new PalIndexedDrawLayer
        {
            Name = "DialoguePortraitLayer",
            TextureFilter = TextureFilterEnum.Nearest,
            Material = lutContext.SharedDefaultMaterial,
        };
        AddChild(portraitLayer);

        textBuffer = new PalIndexedTextBuffer(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight);
        textRect = new TextureRect
        {
            Name = "DialogueIndexedTextLayer",
            Position = Vector2.Zero,
            Size = new Vector2(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            MouseFilter = MouseFilterEnum.Ignore,
            Texture = textBuffer.Texture,
            Material = lutContext.SharedTextMaterial,
        };
        AddChild(textRect);

        promptLayer = new PalIndexedDrawLayer
        {
            Name = "DialoguePromptLayer",
            TextureFilter = TextureFilterEnum.Nearest,
            Material = lutContext.SharedDefaultMaterial,
        };
        AddChild(promptLayer);
    }

    public void BindResources(PalUiSpriteSheet? uiSpriteSheet, PalLutPaletteController? externalPalette = null)
    {
        _uiSheet = uiSpriteSheet;
        if (externalPalette is not null)
            lutContext.BindExternalPalette(externalPalette);
    }

    /// <summary>Clears any active dialogue session and queued input, scheduling a blank redraw.</summary>
    public void Clear()
    {
        _session = null;
        collectedItemLayers = null;
        _portrait = null;
        _portraitId = 0;
        _advancePressed = false;
        _acceleratePressed = false;
        _lastPaletteRotation = 0;
        _box = "upper";
        activeBoxPlans.Clear();
        boxLayer.Clear();
        portraitLayer.Clear();
        promptLayer.Clear();
        textBuffer.Clear();
        textBuffer.Commit();
        QueueRedraw();
    }

    public void Start(
        PalDialogueLanguage language,
        PalDialogueFont font,
        PalDialogueIndexedImage portrait,
        PalDialogueIndexedImage[] prompts,
        Color[] currentScenePalette,
        int startMessageId,
        int span,
        int portraitId,
        int commandColor,
        int inheritedColor)
    {
        ArgumentNullException.ThrowIfNull(language);
        ArgumentNullException.ThrowIfNull(portrait);
        DialogueMessageBlock block = language.ToCorePackage().Resolve(startMessageId, span);
        ValidateContent(block, inheritedColor, font, portrait, prompts, currentScenePalette);
        Attach(new DialogueDisplaySession(block, inheritedColor, commandColor), font, portrait, prompts, currentScenePalette, portraitId);
    }

    public void Start(TriggerDialogueRequest request, PalDialogueFont font, PalDialogueIndexedImage? portrait,
        PalDialogueIndexedImage[] prompts, Color[] currentScenePalette)
    {
        ValidateContent(request.Content, request.Context.Color, font, portrait, prompts, currentScenePalette, request.Context.Box);
        _box = request.Context.Box;
        Attach(request.Display, font, portrait, prompts, currentScenePalette, request.Context.PortraitId);
    }

    // script.c 0x0034: the box and BALL image sit at screen center, separate from the text window.
    internal void StartCollectedItem(string text, PalFrame? icon, PalDialogueFont font,
        PalDialogueIndexedImage[] prompts, Color[] palette)
    {
        var block = new DialogueMessageBlock(0, 0, [DialogueMessagePart.FromText(text)]);
        ValidateContent(block, DialogueTextTokenizer.DefaultColor, font, null, prompts, palette, "centerWindow");
        var session = new DialogueDisplaySession(block, DialogueTextTokenizer.DefaultColor, 0, box: "centerWindow");
        var sheet = _uiSheet ?? throw new InvalidOperationException("Alchemy requires a bound UI sprite sheet.");
        var box = sheet.GetSlice(PalUiSpriteSheet.ItemPreviewBox);
        var origin = new Vector2((PalOffscreenCompositor.LogicalWidth - box.Width) / 2,
            (PalOffscreenCompositor.LogicalHeight - box.Height) / 2);
        (Texture2D, Vector2)[] layers = icon is null
            ? [(box.Texture, origin)]
            : [(box.Texture, origin), (PalIndexedTextureFactory.CreateRg8FromFrame(icon), origin + new Vector2(8, 7))];
        _box = "centerWindow";
        Attach(session, font, null, prompts, palette, 0, layers);
    }

    internal static void ValidateContent(DialogueMessageBlock block, int color, PalDialogueFont font,
        PalDialogueIndexedImage? portrait, PalDialogueIndexedImage[] prompts, Color[] currentScenePalette, string box = "upper")
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(prompts);
        if (prompts.Length != 3 || prompts.Any(prompt => prompt is null)) throw new InvalidDataException("Dialogue requires prompt frames 0, 1, and 2.");
        if (currentScenePalette.Length != 256) throw new InvalidDataException("Dialogue rendering requires the active 256-color scene palette.");
        if (portrait is not null) ValidateImage(portrait);
        foreach (PalDialogueIndexedImage prompt in prompts) ValidateImage(prompt);
        // Reuse the Core display rules for preflight instead of interpreting title punctuation
        // as body controls. No input/time is applied to the actual playback session here.
        var preview = new DialogueDisplaySession(block, color, 0, box: box);
        var checkedGlyphs = new HashSet<int>();
        while (preview.Current.Phase != DialogueDisplayPhase.Completed)
        {
            string text = preview.Current.TitleText + string.Concat(preview.Current.VisibleLines
                .SelectMany(line => line.Runs).Select(run => run.Text));
            foreach (Rune rune in text.EnumerateRunes())
                if (checkedGlyphs.Add(rune.Value))
                {
                    try { font.GetGlyph(rune.Value).IsSet(0, 0); }
                    catch (InvalidDataException error) { throw new InvalidDataException($"{font.ResourcePath}: {error.Message}", error); }
                }
            preview.Update(preview.Current.Phase == DialogueDisplayPhase.WaitingForAdvance ? 100u : int.MaxValue, advancePressed: true, acceleratePressed: true);
        }
    }

    private static void ValidateImage(PalDialogueIndexedImage image)
    {
        try { image.Validate(); }
        catch (InvalidDataException error) { throw new InvalidDataException($"{image.ResourcePath}: {error.Message}", error); }
    }

    private void Attach(DialogueDisplaySession session, PalDialogueFont font, PalDialogueIndexedImage? portrait,
        PalDialogueIndexedImage[] prompts, Color[] currentScenePalette, int portraitId,
        (Texture2D Texture, Vector2 Position)[]? itemLayers = null)
    {
        collectedItemLayers = itemLayers;
        _advancePressed = false;
        _acceleratePressed = false;
        _font = font;
        _portrait = portrait;
        _prompts = prompts.ToArray();
        _palette = currentScenePalette.ToArray();
        _activePalette = _palette.ToArray();
        _portraitId = portraitId;
        _session = session;
        _lastPaletteRotation = 0;
        if (!lutContext.IsDisposed)
            lutContext.SetSelectedBlinkSlot(0);
        ActivePaletteChanged?.Invoke(_activePalette.ToArray());
        FocusMode = FocusModeEnum.All;
        if (IsInsideTree())
            GrabFocus();
        ApplySnapshot();
    }

    public override void _Input(InputEvent @event)
    {
        if (_session is null || _session.Current.Phase == DialogueDisplayPhase.Completed
            || @event is not InputEventKey { Pressed: true, Echo: false } key) return;
        bool searchOrMenu = IsSearchOrMenuKey(key);
        if (_session.Current.Phase == DialogueDisplayPhase.WaitingForAdvance || _box == "centerWindow")
            _advancePressed |= IsMappedKey(key);
        else
            _acceleratePressed |= searchOrMenu;
        // Main must also receive direction/alias presses for held movement after return.
        // Consume only Search/Menu, which Main deliberately ignores while triggering.
        if (searchOrMenu) GetViewport().SetInputAsHandled();
    }

    public override void _Process(double delta)
    {
        if (_simulationPaused) return;
        if (_skipNextFrameDelta)
        {
            _skipNextFrameDelta = false;
            delta = 0.0;
        }
        if (_session is null || _session.Current.Phase == DialogueDisplayPhase.Completed) return;
        if (failed) return;
        try
        {
            bool advance = _advancePressed;
            bool accelerate = _acceleratePressed;
            _advancePressed = false;
            _acceleratePressed = false;
            uint elapsed = (uint)Math.Clamp((long)Math.Round(delta * 1000.0), 0L, uint.MaxValue);
            _session.Update(elapsed, advance, accelerate);
            if (_lastPaletteRotation != _session.Current.PaletteRotation)
            {
                _lastPaletteRotation = _session.Current.PaletteRotation;
                _activePalette = CreateActivePalette();
                if (!lutContext.IsDisposed)
                    lutContext.SetSelectedBlinkSlot(_lastPaletteRotation % SelectedBlinkClock.SlotCount);
                ActivePaletteChanged?.Invoke(_activePalette.ToArray());
            }
            if (_session.Current.Phase == DialogueDisplayPhase.Completed && _lastPaletteRotation != 0)
            {
                _lastPaletteRotation = 0;
                _activePalette = _palette.ToArray();
                if (!lutContext.IsDisposed)
                    lutContext.SetSelectedBlinkSlot(0);
                ActivePaletteChanged?.Invoke(_activePalette.ToArray());
            }
            ApplySnapshot();
            UpdateCompleted?.Invoke();
        }
        catch (Exception error)
        {
            failed = true;
            SetProcess(false);
            SetProcessInput(false);
            if (Failed is null) throw;
            Failed.Invoke(error);
        }
    }

    private void ApplySnapshot()
    {
        if (_session!.Current.ClearDisplay) BackgroundRestoreRequested?.Invoke();
        RebuildRouteCLayers();
        QueueRedraw();
    }

    private void RebuildRouteCLayers()
    {
        activeBoxPlans.Clear();
        boxLayer.Clear();
        portraitLayer.Clear();
        promptLayer.Clear();
        textBuffer.Clear();

        if (_session is null || _font is null || _prompts.Length != 3 || _activePalette.Length != 256)
        {
            textBuffer.Commit();
            return;
        }

        DialogueDisplaySnapshot snapshot = _session.Current;
        if (snapshot.Phase == DialogueDisplayPhase.Completed)
        {
            textBuffer.Commit();
            return;
        }

        bool isCenterWindow = _box is "centerWindow";
        bool isCenter = _box is "center" or "centerWindow";
        bool isLower = _box is "lower";
        bool hasPortrait = !isCenter && _portraitId > 0 && _portrait is not null;

        // 1. PAL_StartDialog: lower portraits are centered at (270, 144).
        if (hasPortrait)
        {
            int px = isLower
                ? 270 - _portrait!.Width / 2
                : Math.Max(0, 48 - _portrait!.Width / 2);
            int py = isLower
                ? 144 - _portrait.Height / 2
                : Math.Max(0, 55 - _portrait.Height / 2);
            LastPortraitPosition = new Vector2I(px, py);
            portraitLayer.SetCommands([(GetOrCreateRg8Texture(_portrait), new Vector2(px, py))]);
        }
        else
        {
            LastPortraitPosition = Vector2I.Zero;
            if (collectedItemLayers is not null) portraitLayer.SetCommands(collectedItemLayers);
        }

        // 2. Centered single-line box 44..46 for centerWindow (text.c kDialogCenterWindow)
        int textX;
        int firstLineY;
        if (isCenterWindow)
        {
            // PAL_ShowDialogText measures in half-width cells and pads odd lengths by 4px.
            int cells = MeasureMaxLineWidth(snapshot) / 8;
            int boxX = 160 - cells * 4;
            int boxY = collectedItemLayers is not null ? 30 : 40;
            if (_uiSheet is not null)
            {
                int shadow = collectedItemLayers is not null ? 5 : PalUiBoxDrawer.DefaultShadowOffset;
                activeBoxPlans.Add(PalUiBoxDrawer.BuildSingleLinePlan(_uiSheet, new Vector2I(boxX, boxY), (cells + 1) / 2, shadow));
                boxLayer.SetPlans(activeBoxPlans);
            }
            textX = boxX + 8 + (cells & 1) * 4;
            firstLineY = boxY + 10;
        }
        else if (isCenter)
        {
            textX = 80;
            firstLineY = 40;
        }
        else if (isLower)
        {
            // text.c PAL_StartDialog kDialogLower: lower text band; avoid overlapping right-aligned portrait
            textX = hasPortrait ? 20 : 44;
            firstLineY = 126;
        }
        else
        {
            // upper (default)
            textX = hasPortrait ? 96 : 44;
            firstLineY = 26;
        }

        LastTextOrigin = new Vector2I(textX, firstLineY);

        // 3. Speaker title
        if (snapshot.TitleText.Length > 0)
        {
            int titleX = hasPortrait ? (isLower ? 4 : 80) : 12;
            int titleY = isLower ? 108 : 8;
            textBuffer.DrawText(_font, snapshot.TitleText, titleX, titleY, TitleColorIndex);
        }

        // 4. Body lines into batched RG8 text buffer
        int promptX = textX;
        int promptY = firstLineY;
        foreach (DialogueVisibleLine line in snapshot.VisibleLines)
        {
            promptX = textX;
            promptY = firstLineY + line.LineIndex * 18;
            foreach (DialogueVisibleRun run in line.Runs)
                promptX += textBuffer.DrawText(_font, run.Text, promptX, promptY, (byte)Math.Clamp(run.Color, 0, 255));
        }

        textBuffer.Commit();

        // 5. Waiting-for-advance prompt animation frame (RG8 indexed texture)
        if (!isCenter && snapshot.Phase == DialogueDisplayPhase.WaitingForAdvance)
        {
            var promptImg = _prompts[snapshot.PromptFrame];
            promptLayer.SetCommands([(GetOrCreateRg8Texture(promptImg), new Vector2(promptX, promptY))]);
        }
    }

    private int MeasureMaxLineWidth(DialogueDisplaySnapshot snapshot)
    {
        if (_font is null)
            return 0;
        int maxW = 0;
        foreach (DialogueVisibleLine line in snapshot.VisibleLines)
        {
            int w = 0;
            foreach (DialogueVisibleRun run in line.Runs)
                foreach (Rune rune in run.Text.EnumerateRunes())
                    w += _font.GetGlyph(rune.Value).Width;
            if (w > maxW) maxW = w;
        }
        return maxW;
    }

    private ImageTexture GetOrCreateRg8Texture(PalDialogueIndexedImage image)
    {
        if (rg8ImageCache.TryGetValue(image, out var cached))
            return cached;
        var tex = PalIndexedTextureFactory.CreateRg8FromIndices(image.Width, image.Height, image.PaletteIndices, image.Alpha);
        rg8ImageCache[image] = tex;
        return tex;
    }

    private Color[] CreateActivePalette()
    {
        var active = _palette.ToArray();
        for (int index = 0xF9; index <= 0xFE; index++)
            active[index] = _palette[0xF9 + (index - 0xF9 + _lastPaletteRotation) % 6];
        return active;
    }

    private static bool IsSearchOrMenuKey(InputEventKey key) => key.Keycode is
        Key.Enter or Key.Space or Key.KpEnter or Key.Escape or Key.Insert or Key.Alt or Key.Kp0
        || key.Keycode == Key.Ctrl && key.Location != KeyLocation.Right;

    private static bool IsMappedKey(InputEventKey key) => IsSearchOrMenuKey(key) || key.Keycode is
        Key.Up or Key.Kp8 or Key.Down or Key.Kp2 or Key.Left or Key.Kp4 or Key.Right or Key.Kp6
        or Key.Pageup or Key.Kp9 or Key.Pagedown or Key.Kp3 or Key.Home or Key.Kp7 or Key.End or Key.Kp1
        or Key.R or Key.A or Key.D or Key.E or Key.W or Key.Q or Key.F or Key.S;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            rg8ImageCache.Clear();
            textBuffer.Dispose();
        }
        base.Dispose(disposing);
    }
}
