using System;
using System.Collections.Generic;
using Godot;
using Pal.Core.Menu;
using Pal.Core.State;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.Cutscene;

/// <summary>Route C authentic WIN95 Title Main Menu ("新的故事" / "旧的回忆") and 5-slot Load Save
/// overlay (#416 / M14-5 Batch U1). Renders directly over FBP 2 using batched RG8 indexed bitmap
/// text (<see cref="PalIndexedTextBuffer"/>), GPU 0xF9..0xFE 6-color blink, and <c>gpSpriteUI</c>
/// single-line boxes (<c>44..46</c>) with yellow saved-times digits (<c>19..28</c>).
/// Contains zero legacy <see cref="ColorRect"/> backdrops or <see cref="Label"/> nodes.</summary>
public partial class PalTitleMenuOverlay : Node2D
{
    public const byte NormalTextPaletteIndex = 0x4F;
    public const byte MutedTextPaletteIndex = 0x1F;
    public const byte ErrorTextPaletteIndex = 0x2F;

    private const int MainMenuTextX = 128;
    private const int MainMenuNewGameY = 95;
    private const int MainMenuLoadGameY = 113;

    private const int LoadSlotBoxX = 195;
    private const int LoadSlotFirstY = 7;
    private const int LoadSlotPitchY = 38;
    private const int LoadSlotBoxMidTiles = 6;
    private const int LoadSlotTextOffsetX = 12;
    private const int LoadSlotTextOffsetY = 9;
    private const int LoadSlotDigitRightX = 304;
    private const int LoadSlotDigitOffsetY = 12;

    internal static IReadOnlyList<string> DefaultSlotLabels { get; } = Array.AsReadOnly(new[] { "进度一", "进度二", "进度三", "进度四", "进度五" });

    private readonly PalUiLutContext lutContext;
    private readonly PalUiBoxLayer boxLayer;
    private readonly PalIndexedTextBuffer textBuffer;
    private readonly TextureRect textRect;
    private readonly List<PalUiBoxDrawPlan> activeBoxPlans = new();

    private PalDialogueFont? boundFont;
    private PalUiSpriteSheet? boundUiSheet;
    private string newGameText = "新的故事";
    private string loadGameText = "旧的回忆";
    private string[] slotBaseTexts = [.. DefaultSlotLabels];

    public bool IsMainMenuVisible { get; private set; }
    public bool IsLoadSlotMenuVisible { get; private set; }
    public TitleMenuOption SelectedMainOption { get; private set; } = TitleMenuOption.NewGame;
    public int SelectedLoadSlot { get; private set; } = 1;
    public IReadOnlyList<string> MainMenuItemTexts { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<string> LoadSlotItemTexts { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<bool> LoadSlotOccupied { get; private set; } = new bool[PalTitleMenuController.SlotCount];
    public IReadOnlyList<int> LoadSlotSavedTimes { get; private set; } = new int[PalTitleMenuController.SlotCount];
    public bool HasLoadError { get; private set; }
    public string LoadErrorText { get; private set; } = string.Empty;
    public IReadOnlyList<PalUiBoxDrawPlan> ActiveBoxPlans => activeBoxPlans;
    public int DigitSliceCount { get; private set; }
    public int SelectedBlinkSlot => lutContext.SelectedBlinkSlot;
    public PalUiLutContext LutContext => lutContext;
    public PalIndexedTextBuffer TextBuffer => textBuffer;

    /// <summary>Logical 320x200 hit-test rectangle for a Title Main Menu option.</summary>
    public Rect2I GetMainMenuOptionRect(TitleMenuOption option) => option switch
    {
        TitleMenuOption.NewGame => new Rect2I(MainMenuTextX - 12, MainMenuNewGameY - 4, 88, 18),
        TitleMenuOption.LoadGame => new Rect2I(MainMenuTextX - 12, MainMenuLoadGameY - 4, 88, 18),
        _ => throw new ArgumentOutOfRangeException(nameof(option), option, "Unsupported title menu option."),
    };

    /// <summary>Logical 320x200 hit-test rectangle for a 1-based Load Save slot (1..5).</summary>
    public Rect2I GetLoadSlotRect(int slot)
    {
        if (slot < 1 || slot > PalTitleMenuController.SlotCount)
            throw new ArgumentOutOfRangeException(nameof(slot), slot, "Load slot must be in 1..5.");
        int boxY = LoadSlotFirstY + (slot - 1) * LoadSlotPitchY;
        return new Rect2I(LoadSlotBoxX, boxY, 116, 34);
    }

    /// <summary>Hit-tests a logical 320x200 touch point against the visible Title Main Menu options.</summary>
    public bool TryHitTestMainOption(Vector2 point, out TitleMenuOption option)
    {
        if (IsMainMenuVisible)
        {
            if (GetMainMenuOptionRect(TitleMenuOption.NewGame).HasPoint(new Vector2I((int)point.X, (int)point.Y)))
            {
                option = TitleMenuOption.NewGame;
                return true;
            }
            if (GetMainMenuOptionRect(TitleMenuOption.LoadGame).HasPoint(new Vector2I((int)point.X, (int)point.Y)))
            {
                option = TitleMenuOption.LoadGame;
                return true;
            }
        }
        option = default;
        return false;
    }

    /// <summary>Hit-tests a logical 320x200 touch point against the visible 5-slot Load Save list.</summary>
    public bool TryHitTestLoadSlot(Vector2 point, out int slot)
    {
        if (IsLoadSlotMenuVisible)
        {
            var pt = new Vector2I((int)point.X, (int)point.Y);
            for (int candidate = 1; candidate <= PalTitleMenuController.SlotCount; candidate++)
            {
                if (GetLoadSlotRect(candidate).HasPoint(pt))
                {
                    slot = candidate;
                    return true;
                }
            }
        }
        slot = 0;
        return false;
    }

    public PalTitleMenuOverlay(PalUiLutContext sharedLutContext)
    {
        ArgumentNullException.ThrowIfNull(sharedLutContext);
        Name = "PalTitleMenuOverlay";
        ZIndex = 120;
        Position = Vector2.Zero;
        TextureFilter = TextureFilterEnum.Nearest;
        Visible = false;

        lutContext = sharedLutContext;

        boxLayer = new PalUiBoxLayer { Name = "TitleBoxLayer" };
        boxLayer.BindLutContext(lutContext);
        AddChild(boxLayer);

        textBuffer = new PalIndexedTextBuffer(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight);
        textRect = new TextureRect
        {
            Name = "TitleIndexedTextLayer",
            Position = Vector2.Zero,
            Size = new Vector2(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Texture = textBuffer.Texture,
            Material = lutContext.SharedTextMaterial,
        };
        AddChild(textRect);
    }

    public void BindResources(
        PalDialogueFont? font,
        PalUiSpriteSheet? uiSheet,
        string? newGameLabel = null,
        string? loadGameLabel = null,
        IReadOnlyList<string>? slotLabels = null)
    {
        boundFont = font;
        boundUiSheet = uiSheet;
        if (!string.IsNullOrWhiteSpace(newGameLabel))
            newGameText = newGameLabel;
        if (!string.IsNullOrWhiteSpace(loadGameLabel))
            loadGameText = loadGameLabel;
        if (slotLabels is { Count: >= PalTitleMenuController.SlotCount })
        {
            slotBaseTexts = new string[PalTitleMenuController.SlotCount];
            for (int i = 0; i < PalTitleMenuController.SlotCount; i++)
                slotBaseTexts[i] = string.IsNullOrWhiteSpace(slotLabels[i]) ? DefaultSlotLabels[i] : slotLabels[i];
        }
    }

    public void BindExternalPalette(PalLutPaletteController palette)
    {
        lutContext.BindExternalPalette(palette);
    }

    public void UpdateBlinkClock(uint nowMs)
    {
        lutContext.SetSelectedBlinkSlot(SelectedBlinkClock.ComputeSlot(nowMs));
    }

    public void UpdateFromSnapshot(TitleMenuSnapshot snapshot, ReadOnlySpan<PaletteRgb> activePalette, uint nowMs = 0)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        lutContext.SetSelectedBlinkSlot(SelectedBlinkClock.ComputeSlot(nowMs));

        bool showMain = snapshot.Phase == TitleMenuPhase.MainMenu && !snapshot.IsPlayingVideo;
        bool showSlots = snapshot.Phase == TitleMenuPhase.LoadSlotSelect && !snapshot.IsPlayingVideo;
        IsMainMenuVisible = showMain;
        IsLoadSlotMenuVisible = showSlots;
        SelectedMainOption = snapshot.SelectedOption;
        SelectedLoadSlot = snapshot.SelectedLoadSlot;
        Visible = showMain || showSlots;

        activeBoxPlans.Clear();
        DigitSliceCount = 0;
        textBuffer.Clear();

        if (!Visible)
        {
            boxLayer.Clear();
            textBuffer.Commit();
            HasLoadError = false;
            LoadErrorText = string.Empty;
            return;
        }

        if (showMain)
        {
            MainMenuItemTexts = [newGameText, loadGameText];
            HasLoadError = false;
            LoadErrorText = string.Empty;
            boxLayer.Clear();

            if (boundFont is not null)
            {
                bool newGameSelected = snapshot.SelectedOption == TitleMenuOption.NewGame;
                TryDrawText(newGameText, MainMenuTextX, MainMenuNewGameY, newGameSelected, NormalTextPaletteIndex);
                TryDrawText(loadGameText, MainMenuTextX, MainMenuLoadGameY, !newGameSelected, NormalTextPaletteIndex);
            }
            textBuffer.Commit();
            return;
        }

        // LoadSlotSelect: 5 single-line boxes (44..46) with 6px shadow + yellow saved-times digits (19..28)
        var occupiedCopy = new bool[PalTitleMenuController.SlotCount];
        var savedTimesCopy = new int[PalTitleMenuController.SlotCount];
        var itemTexts = new string[PalTitleMenuController.SlotCount];
        var extraSlices = new List<(Texture2D Texture, Vector2 Position)>();

        for (int i = 0; i < PalTitleMenuController.SlotCount; i++)
        {
            int slotNumber = i + 1;
            bool isSelected = snapshot.SelectedLoadSlot == slotNumber;
            bool occupied = i < snapshot.SlotOccupied.Length && snapshot.SlotOccupied[i];
            int savedTimes = snapshot.SlotSavedTimes is not null && i < snapshot.SlotSavedTimes.Length
                ? Math.Max(0, snapshot.SlotSavedTimes[i])
                : 0;
            occupiedCopy[i] = occupied;
            savedTimesCopy[i] = savedTimes;
            itemTexts[i] = slotBaseTexts[i];

            int boxY = LoadSlotFirstY + i * LoadSlotPitchY;
            if (boundUiSheet is not null)
            {
                var plan = PalUiBoxDrawer.BuildSingleLinePlan(
                    boundUiSheet,
                    new Vector2I(LoadSlotBoxX, boxY),
                    LoadSlotBoxMidTiles,
                    PalUiBoxDrawer.DefaultShadowOffset);
                activeBoxPlans.Add(plan);

                if (occupied)
                    AppendYellowDigits(boundUiSheet, savedTimes, LoadSlotDigitRightX, boxY + LoadSlotDigitOffsetY, extraSlices);
            }

            if (boundFont is not null)
            {
                byte colorIndex = occupied ? NormalTextPaletteIndex : MutedTextPaletteIndex;
                TryDrawText(slotBaseTexts[i], LoadSlotBoxX + LoadSlotTextOffsetX, boxY + LoadSlotTextOffsetY, isSelected, colorIndex);
            }
        }

        LoadSlotOccupied = occupiedCopy;
        LoadSlotSavedTimes = savedTimesCopy;
        LoadSlotItemTexts = itemTexts;
        DigitSliceCount = extraSlices.Count;
        boxLayer.SetPlans(activeBoxPlans, extraSlices);

        HasLoadError = !string.IsNullOrWhiteSpace(snapshot.LastLoadError);
        LoadErrorText = HasLoadError ? snapshot.LastLoadError! : string.Empty;
        if (HasLoadError && boundFont is not null)
            TryDrawText(LoadErrorText, 12, 182, selected: false, ErrorTextPaletteIndex);

        textBuffer.Commit();
    }

    private void TryDrawText(string text, int x, int y, bool selected, byte normalColorIndex)
    {
        if (boundFont is null || string.IsNullOrEmpty(text))
            return;
        if (!CanRenderAllRunes(boundFont, text))
            return;

        if (selected)
            textBuffer.DrawSelectedText(boundFont, text, x, y);
        else
            textBuffer.DrawText(boundFont, text, x, y, normalColorIndex);
    }

    private static bool CanRenderAllRunes(PalDialogueFont font, string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (!font.HasGlyph(rune.Value))
                return false;
        }
        return true;
    }

    private static void AppendYellowDigits(
        PalUiSpriteSheet sheet,
        int value,
        int rightEdgeX,
        int topY,
        List<(Texture2D Texture, Vector2 Position)> target)
    {
        string digits = Math.Max(0, value).ToString(System.Globalization.CultureInfo.InvariantCulture);
        int cursorX = rightEdgeX;
        for (int i = digits.Length - 1; i >= 0; i--)
        {
            int d = digits[i] - '0';
            PalUiSlice slice = sheet.GetSlice(PalUiSpriteSheet.YellowDigitsStart + d);
            cursorX -= slice.Width;
            target.Add((slice.Texture, new Vector2(cursorX, topY)));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            textBuffer.Dispose();
        }
        base.Dispose(disposing);
    }
}
