using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Godot;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Core.State;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.UI;

/// <summary>Route C native exploration-menu presentation (#418 / M14-7 Batch U3).
/// Renders all exploration menu pages through RG8 indexed textures + shared 256x1 LUT:
/// - Main menu / role select / stat boxes: <c>gpSpriteUI 0..8</c> nine-slice
/// - Item / magic list boxes: <c>gpSpriteUI 9..17</c> nine-slice + <c>69</c>/<c>67</c> cursors
/// - 5 save slots: <c>gpSpriteUI 44..46</c> single-line boxes + yellow digits <c>19..28</c>
/// - Status page: fullscreen <c>FBP 0</c> + <c>RGM</c> portrait + <c>BALL</c> gear icons + slash <c>39</c> / digits
/// - Equip role page: fullscreen <c>FBP 1</c> + <c>BALL</c> icon + cyan digits <c>56..65</c> + <c>0..8</c> boxes
/// - Item preview box: <c>gpSpriteUI 70</c> + RG8 <c>BALL</c> bitmap
/// - Item/magic descriptions: restricted read-only <c>ScriptDesc</c> text lines
/// - Desktop system menu: unified native visuals with explicit <see cref="ExplorationSystemItemOrigin"/>
/// Zero system fallback font paths; missing glyphs fail closed.</summary>
public sealed partial class PalMenuView : Node2D
{
    public const byte NormalTextPaletteIndex = 0x4F;
    public const byte HighlightTextPaletteIndex = SelectedBlinkClock.SentinelPaletteIndex;
    public const byte DisabledTextPaletteIndex = 0x1A;
    public const int SpriteSlash = 39;

    // palcfg.c: BALL starts one pixel inside each fixed FBP 0 box. Empty slots stay empty.
    private static readonly (int X, int Y)[] StatusEquipIcons =
    [
        (190, 0), (248, 40), (252, 102), (202, 134), (142, 142), (82, 126),
    ];

    private readonly PalUiLutContext lutContext;
    private readonly TextureRect fullscreenFbpRect;
    private readonly PalUiBoxLayer boxLayer;
    private readonly PalIndexedDrawLayer sliceLayer;
    private readonly PalIndexedTextBuffer textBuffer;
    private readonly TextureRect textRect;

    private readonly List<PalUiBoxDrawPlan> activeBoxPlans = new();
    private readonly List<(int Index, Rect2I Rect)> interactiveItemRects = new();
    private readonly Dictionary<int, ImageTexture> ballRg8Cache = new();
    private readonly Dictionary<int, ImageTexture> portraitRg8Cache = new();

    private ExplorationMenuSession? menu;
    private PalUiSpriteSheet? uiSpriteSheet;
    private PalFbpImage? statusFbp0;
    private PalFbpImage? equipFbp1;
    private ImageTexture? statusFbp0Texture;
    private ImageTexture? equipFbp1Texture;
    private IReadOnlyDictionary<int, PalDialogueIndexedImage>? portraits;
    private RuntimeObjectUnionTable? objectTable;
    private IReadOnlyDictionary<int, PalSprite>? itemBitmaps;
    private (int ObjectId, int Bitmap, PalFrame Frame)? presentedItemBitmap;
    private string[] systemItemLines = [];
    private string[] renderedDescriptionLines = [];

    internal ExplorationMenuMode Mode => menu?.Mode ?? ExplorationMenuMode.Closed;
    public IReadOnlyList<string> SystemItemLines => systemItemLines;
    public IReadOnlyList<string> RenderedDescriptionLines => renderedDescriptionLines;
    public IReadOnlyList<PalUiBoxDrawPlan> ActiveBoxPlans => activeBoxPlans;
    public int? ActiveFullscreenFbpId { get; private set; }
    public int? RenderedCursorFrame { get; private set; }
    public bool HasItemPreviewBox70 { get; private set; }
    public int RenderedPortraitCount { get; private set; }
    public int? RenderedPortraitId { get; private set; }
    public int RenderedBallBitmapCount { get; private set; }
    public int RenderedNumberDigitCount { get; private set; }
    public int SelectedBlinkSlot { get; private set; }
    public PalUiLutContext LutContext => lutContext;
    public PalIndexedTextBuffer TextBuffer => textBuffer;
    /// <summary>Logical 320x200 hit-test rectangles for currently visible interactive entries/rows/slots.</summary>
    public IReadOnlyList<(int Index, Rect2I Rect)> InteractiveItemRects => interactiveItemRects;
    /// <summary>Total item/magic row count for the last presented paginated list (0 outside grid lists).</summary>
    public int LastTotalItemCount { get; private set; }

    /// <summary>Hit-tests a logical 320x200 touch point against the currently presented interactive entries.</summary>
    public bool TryHitTestInteractiveItem(Vector2 point, out int index)
    {
        var pt = new Vector2I((int)point.X, (int)point.Y);
        for (int i = 0; i < interactiveItemRects.Count; i++)
        {
            if (interactiveItemRects[i].Rect.HasPoint(pt))
            {
                index = interactiveItemRects[i].Index;
                return true;
            }
        }
        index = -1;
        return false;
    }

    /// <summary>The selected item row's presented BALL bitmap (object id, bitmap word, frame size);
    /// null while no item row is selected or the binding carries empty-chunk word 0.</summary>
    public (int ObjectId, int Bitmap, int Width, int Height)? PresentedItemBitmap =>
        presentedItemBitmap is { } bitmap ? (bitmap.ObjectId, bitmap.Bitmap, bitmap.Frame.Width, bitmap.Frame.Height) : null;

    public PalMenuView(PalUiLutContext sharedLutContext)
    {
        ArgumentNullException.ThrowIfNull(sharedLutContext);
        Name = "PalMenuView";
        TextureFilter = TextureFilterEnum.Nearest;

        lutContext = sharedLutContext;

        fullscreenFbpRect = new TextureRect
        {
            Name = "MenuFullscreenFbp",
            Position = Vector2.Zero,
            Size = new Vector2(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Material = lutContext.SharedDefaultMaterial,
            Visible = false,
        };
        AddChild(fullscreenFbpRect);

        boxLayer = new PalUiBoxLayer { Name = "MenuBoxLayer" };
        boxLayer.BindLutContext(lutContext);
        AddChild(boxLayer);

        sliceLayer = new PalIndexedDrawLayer
        {
            Name = "MenuSliceLayer",
            TextureFilter = TextureFilterEnum.Nearest,
            Material = lutContext.SharedDefaultMaterial,
        };
        AddChild(sliceLayer);

        textBuffer = new PalIndexedTextBuffer(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight);
        textRect = new TextureRect
        {
            Name = "MenuIndexedText",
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
        PalUiSpriteSheet? uiSheet,
        PalFbpImage? statusFbp0 = null,
        PalFbpImage? equipFbp1 = null,
        IReadOnlyDictionary<int, PalDialogueIndexedImage>? portraits = null,
        RuntimeObjectUnionTable? objectTable = null)
    {
        uiSpriteSheet = uiSheet;
        this.objectTable = objectTable;
        if (!ReferenceEquals(this.statusFbp0, statusFbp0))
        {
            this.statusFbp0 = statusFbp0;
            statusFbp0Texture = statusFbp0 is not null ? BuildFbpRg8(statusFbp0) : null;
        }
        if (!ReferenceEquals(this.equipFbp1, equipFbp1))
        {
            this.equipFbp1 = equipFbp1;
            equipFbp1Texture = equipFbp1 is not null ? BuildFbpRg8(equipFbp1) : null;
        }
        if (portraits is not null)
        {
            this.portraits = portraits;
            portraitRg8Cache.Clear();
        }
    }

    /// <summary>Preflight for every text the current menu state would draw. Throws with the font's
    /// resource path when any rune has no glyph; zero fallback font permitted.</summary>
    internal static void ValidateTexts(PalDialogueFont font, IEnumerable<string> texts)
    {
        ArgumentNullException.ThrowIfNull(font);
        var checkedGlyphs = new HashSet<int>();
        foreach (string text in texts)
        {
            foreach (Rune rune in text.EnumerateRunes())
            {
                if (checkedGlyphs.Add(rune.Value))
                {
                    try { font.GetGlyph(rune.Value).IsSet(0, 0); }
                    catch (InvalidDataException error) { throw new InvalidDataException($"{font.ResourcePath}: {error.Message}", error); }
                }
            }
        }
    }

    /// <summary>Publishes the session's current state into Route C layers. Composition and strict bitmap
    /// glyph validation happen here so any missing glyph fails closed before rendering.</summary>
    public void Present(
        ExplorationMenuSession menu,
        PalDialogueFont font,
        Color[] palette,
        IReadOnlyDictionary<int, PalSprite>? itemBitmaps = null,
        IReadOnlyList<string>? descriptionLines = null,
        uint nowMs = 0,
        int? statusPortraitId = null,
        IReadOnlyList<int>? saveSlotTimes = null,
        uint cash = 0, string cashLabel = "CASH", IReadOnlyList<string>? saveSlotLabels = null)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(palette);
        if (palette.Length != 256)
            throw new InvalidDataException("Menu rendering requires the active 256-color scene palette.");

        this.menu = menu;
        this.itemBitmaps = itemBitmaps;
        SelectedBlinkSlot = SelectedBlinkClock.ComputeSlot(nowMs);
        lutContext.SetSelectedBlinkSlot(SelectedBlinkSlot);

        activeBoxPlans.Clear();
        interactiveItemRects.Clear();
        LastTotalItemCount = 0;
        ActiveFullscreenFbpId = null;
        RenderedCursorFrame = null;
        HasItemPreviewBox70 = false;
        RenderedPortraitCount = 0;
        RenderedPortraitId = null;
        RenderedBallBitmapCount = 0;
        RenderedNumberDigitCount = 0;
        presentedItemBitmap = null;
        systemItemLines = [];
        renderedDescriptionLines = descriptionLines?.Where(static s => !string.IsNullOrWhiteSpace(s)).ToArray() ?? [];

        fullscreenFbpRect.Visible = false;
        textBuffer.Clear();
        var slices = new List<(Texture2D Texture, Vector2 Position)>();

        if (menu.Mode == ExplorationMenuMode.Closed)
        {
            CommitLayers(slices);
            return;
        }

        var entryLabels = Enumerable.Range(0, menu.Entries.Count).Select(menu.EntryLabel).ToArray();
        var textsToValidate = new List<string>(entryLabels);
        textsToValidate.AddRange(renderedDescriptionLines);
        if (menu.Mode is ExplorationMenuMode.MainMenu or ExplorationMenuMode.Status)
            textsToValidate.Add(cashLabel);

        switch (menu.Mode)
        {
            case ExplorationMenuMode.MainMenu:
            {
                ValidateTexts(font, textsToValidate);
                EmitNineSlice(0, new Rect2I(6, 42, 72, entryLabels.Length * 18 + 12));
                // uigame.c PAL_ShowCash: single-line box at the top left.
                activeBoxPlans.Add(PalUiBoxDrawer.BuildSingleLinePlan(RequireUiSpriteSheet(), Vector2I.Zero, 5));
                textBuffer.DrawText(font, cashLabel, 10, 10, 0, withShadow: false);
                EmitDigits((int)Math.Min(cash, 999999u), 6, 49, 14, PalUiSpriteSheet.YellowDigitsStart, slices);
                for (int i = 0; i < entryLabels.Length; i++)
                {
                    bool selected = i == menu.SelectedEntry;
                    int y = 48 + i * 18;
                    interactiveItemRects.Add((i, new Rect2I(6, y, 72, 18)));
                    if (selected)
                        EmitCursor(PalUiSpriteSheet.CursorActive, 10, y + 4, slices);
                    textBuffer.DrawText(font, entryLabels[i], 20, y, selected ? HighlightTextPaletteIndex : NormalTextPaletteIndex);
                }
                break;
            }

            case ExplorationMenuMode.Status:
            {
                var view = menu.StatusView();
                string[] statLabels =
                [
                    view.Name, view.LevelLabel, view.HpLabel, view.MpLabel, view.ExperienceLabel,
                    view.AttackLabel, view.MagicPowerLabel, view.DefenseLabel, view.DexterityLabel, view.FleeRateLabel,
                ];
                string[] gearNames = view.Equipment.Select(e => e.Name).ToArray();
                var poisonRows = view.Poisons.Select(p => (p.Name, Info: objectTable?.GetPoison(p.PoisonId)))
                    .Where(p => p.Info is not { PoisonLevel: > 3 }).ToArray();
                textsToValidate.AddRange(statLabels);
                textsToValidate.AddRange(gearNames);
                textsToValidate.AddRange(poisonRows.Select(p => p.Name));
                ValidateTexts(font, textsToValidate);

                if (statusFbp0Texture is not null)
                {
                    fullscreenFbpRect.Texture = statusFbp0Texture;
                    fullscreenFbpRect.Visible = true;
                    ActiveFullscreenFbpId = 0;
                    PalAssetConsumptionProbe.RecordFullscreenFbp(0);
                }
                else
                {
                    EmitNineSlice(0, new Rect2I(4, 4, 312, 192));
                }

                // Role RGM portrait
                if (statusPortraitId is int pid && TryGetPortraitTexture(pid, out var portraitTex))
                {
                    slices.Add((portraitTex, new Vector2(110, 30)));
                    RenderedPortraitId = pid;
                    RenderedPortraitCount++;
                }

                textBuffer.DrawText(font, view.Name, 110, 8, 0x2C);
                textBuffer.DrawText(font, view.ExperienceLabel, 6, 6, NormalTextPaletteIndex);
                EmitDigits(view.Experience, 5, 58, 6, PalUiSpriteSheet.YellowDigitsStart, slices);
                EmitDigits(view.NextLevelExperience, 5, 58, 15, PalUiSpriteSheet.CyanDigitsStart, slices);

                textBuffer.DrawText(font, view.LevelLabel, 6, 32, NormalTextPaletteIndex);
                EmitDigits(view.Level, 2, 54, 35, PalUiSpriteSheet.YellowDigitsStart, slices);
                textBuffer.DrawText(font, view.HpLabel, 6, 54, NormalTextPaletteIndex);
                EmitStatusVital(view.Hp, view.MaxHp, 56, slices);
                textBuffer.DrawText(font, view.MpLabel, 6, 76, NormalTextPaletteIndex);
                EmitStatusVital(view.Mp, view.MaxMp, 78, slices);

                (string Label, int Value)[] attrs =
                [
                    (view.AttackLabel, view.Attack),
                    (view.MagicPowerLabel, view.MagicPower),
                    (view.DefenseLabel, view.Defense),
                    (view.DexterityLabel, view.Dexterity),
                    (view.FleeRateLabel, view.FleeRate),
                ];
                for (int i = 0; i < attrs.Length; i++)
                {
                    int y = 98 + i * 20;
                    textBuffer.DrawText(font, attrs[i].Label, 6, y, NormalTextPaletteIndex);
                    EmitDigits(attrs[i].Value, 4, 42, y + 4, PalUiSpriteSheet.YellowDigitsStart, slices);
                }

                // Project extension (#526): keep all six cash digits clear of the two bottom gear slots.
                textBuffer.DrawText(font, cashLabel, 244, 8, NormalTextPaletteIndex);
                EmitDigits((int)Math.Min(cash, 999999u), 6, 282, 12, PalUiSpriteSheet.YellowDigitsStart, slices);

                foreach (var gear in view.Equipment)
                {
                    var (x, y) = StatusEquipIcons[gear.Part];
                    if (TryResolveBallTexture(gear.ObjectId, out var ballTex))
                    {
                        slices.Add((ballTex, new Vector2(x, y)));
                        RenderedBallBitmapCount++;
                    }
                    int width = gear.Name.EnumerateRunes().Sum(rune => font.GetGlyph(rune.Value).Width);
                    int nameX = Math.Min(x + 5, textBuffer.Width - width);
                    textBuffer.DrawText(font, gear.Name, nameX, y + 38, 0xBE);
                }
                for (int i = 0; i < poisonRows.Length && i < 8; i++)
                {
                    var (name, info) = poisonRows[i];
                    byte color = info is null ? NormalTextPaletteIndex : unchecked((byte)(info.Color + 10));
                    textBuffer.DrawText(font, name, 185, 58 + i * 18, color);
                }
                break;
            }

            case ExplorationMenuMode.EquipItems:
            {
                EmitInventoryGrid(menu.EquipItemsView(), menu.SelectedEquipItem,
                    static row => (row.ObjectId, row.Name, row.Amount, row.Enabled, false, 0), font, textsToValidate, slices);
                break;
            }

            case ExplorationMenuMode.EquipRoles:
            {
                var selection = menu.EquipRolesView();
                int selected = Math.Clamp(menu.SelectedEquipRole, 0, Math.Max(0, selection.Roles.Count - 1));
                var gearNames = selection.Roles[selected].GearBySlot;
                textsToValidate.Add(selection.Name);
                textsToValidate.AddRange(selection.Roles.Select(r => r.Name));
                textsToValidate.AddRange(gearNames);
                ValidateTexts(font, textsToValidate);

                if (equipFbp1Texture is not null)
                {
                    fullscreenFbpRect.Texture = equipFbp1Texture;
                    fullscreenFbpRect.Visible = true;
                    ActiveFullscreenFbpId = 1;
                    PalAssetConsumptionProbe.RecordFullscreenFbp(1);
                }

                // The default FBP 1 already carries the stat and equipment labels (palcfg.c).
                textBuffer.DrawText(font, selection.Name, 5, 70, 0x2C);
                EmitDigits(selection.Amount, 2, 51, 57, PalUiSpriteSheet.CyanDigitsStart, slices);
                if (TryResolveBallTexture(selection.ObjectId, out var equipBall))
                {
                    slices.Add((equipBall, new Vector2(16, 16)));
                    RenderedBallBitmapCount++;
                }
                activeBoxPlans.Add(PalUiBoxDrawer.BuildNineSlicePlan(RequireUiSpriteSheet(), new Vector2I(2, 95),
                    selection.Roles.Count - 1, 3));
                for (int i = 0; i < selection.Roles.Count; i++)
                {
                    var role = selection.Roles[i];
                    int y = 108 + i * 18;
                    interactiveItemRects.Add((i, new Rect2I(2, y, 98, 18)));
                    if (i == selected)
                        EmitCursor(role.Eligible ? PalUiSpriteSheet.CursorActive : PalUiSpriteSheet.CursorInactive, 4, y + 4, slices);
                    textBuffer.DrawText(font, role.Name, 15, y, MenuRowColor(role.Eligible, i == selected));
                }
                for (int i = 0; i < gearNames.Count; i++)
                    textBuffer.DrawText(font, gearNames[i], 130, 11 + i * 22, NormalTextPaletteIndex);
                var stats = selection.Attributes;
                EmitDigits(stats.Attack, 5, 260, 14, PalUiSpriteSheet.CyanDigitsStart, slices);
                EmitDigits(stats.MagicPower, 5, 260, 36, PalUiSpriteSheet.CyanDigitsStart, slices);
                EmitDigits(stats.Defense, 5, 260, 58, PalUiSpriteSheet.CyanDigitsStart, slices);
                EmitDigits(stats.Dexterity, 5, 260, 80, PalUiSpriteSheet.CyanDigitsStart, slices);
                EmitDigits(stats.FleeRate, 5, 260, 102, PalUiSpriteSheet.CyanDigitsStart, slices);
                break;
            }

            case ExplorationMenuMode.Items:
            case ExplorationMenuMode.ItemScript:
            {
                EmitInventoryGrid(menu.ItemsView(), menu.SelectedEquipItem,
                    static row => (row.ObjectId, row.Name, row.Amount, row.Enabled, row.Equipped, row.Bitmap),
                    font, textsToValidate, slices);
                break;
            }

            case ExplorationMenuMode.ItemTargets:
            {
                var selection = menu.ItemTargetsView();
                var chosen = selection.Targets[menu.SelectedUseRole];
                textsToValidate.Add(selection.Name);
                EmitTargetPanel(font, textsToValidate, selection.Targets.Select(t => t.Name).ToArray(), menu.SelectedUseRole,
                    selection.Attributes, (selection.HpLabel, chosen.Hp, chosen.MaxHp),
                    (selection.MpLabel, chosen.Mp, chosen.MaxMp), slices);
                EmitItemPreviewBox(120, 80, slices);
                presentedItemBitmap = ResolveItemBitmap(selection.ObjectId, selection.Bitmap);
                if (presentedItemBitmap is { } targetBitmap)
                {
                    slices.Add((GetOrCreateBallTexture(targetBitmap.ObjectId, targetBitmap.Frame), new Vector2(127, 88)));
                    RenderedBallBitmapCount++;
                }
                textBuffer.DrawText(font, selection.Name, 116, 143, 0xBE);
                EmitDigits(selection.Amount, 2, 170, 133, PalUiSpriteSheet.CyanDigitsStart, slices);
                break;
            }

            case ExplorationMenuMode.MagicCasters:
            {
                var rows = menu.MagicCastersView();
                int selected = Math.Clamp(menu.SelectedMagicCaster, 0, Math.Max(0, rows.Count - 1));
                string[] casterNames = rows.Select(r => r.Name).ToArray();
                textsToValidate.AddRange(casterNames);
                ValidateTexts(font, textsToValidate);

                EmitNineSlice(0, new Rect2I(8, 16, 128, Math.Max(48, casterNames.Length * 18 + 12)));
                for (int i = 0; i < rows.Count; i++)
                {
                    bool isSel = i == selected;
                    bool alive = rows[i].Alive;
                    int y = 24 + i * 18;
                    interactiveItemRects.Add((i, new Rect2I(8, y, 128, 18)));
                    if (isSel)
                        EmitCursor(alive ? PalUiSpriteSheet.CursorActive : PalUiSpriteSheet.CursorInactive, 14, y + 4, slices);
                    textBuffer.DrawText(font, rows[i].Name, 26, y, isSel && alive ? HighlightTextPaletteIndex : (alive ? NormalTextPaletteIndex : DisabledTextPaletteIndex));
                }
                break;
            }

            case ExplorationMenuMode.MagicList:
            case ExplorationMenuMode.MagicOnUse:
            case ExplorationMenuMode.MagicOnSuccess:
            {
                var rows = menu.MagicListView();
                int selected = 0;
                for (int i = 0; i < rows.Count; i++)
                    if (rows[i].ObjectId == menu.SelectedMagic) { selected = i; break; }
                const int columns = ExplorationMenuSession.GridColumns, lines = ExplorationMenuSession.MagicRowsPerPage;
                // magicmenu.c centers the current row with up to two preceding lines.
                int first = Math.Max(0, selected / columns - lines / 2) * columns;
                int end = Math.Min(rows.Count, first + columns * lines);
                for (int i = first; i < end; i++) textsToValidate.Add(rows[i].Name);
                ValidateTexts(font, textsToValidate);
                var sheet = RequireUiSpriteSheet();
                activeBoxPlans.Add(PalUiBoxDrawer.BuildNineSlicePlan(sheet, new Vector2I(10, 42), lines - 1, 16, 1, 0));
                LastTotalItemCount = rows.Count;
                for (int i = first; i < end; i++)
                {
                    int x = 35 + (i - first) % columns * 87;
                    int y = 54 + (i - first) / columns * 18;
                    interactiveItemRects.Add((i, new Rect2I(x - 7, y, 85, 18)));
                    var row = rows[i];
                    textBuffer.DrawText(font, row.Name, x, y, MenuRowColor(row.Enabled, i == selected));
                    if (i == selected)
                        EmitCursor(row.Enabled ? PalUiSpriteSheet.CursorActive : PalUiSpriteSheet.CursorInactive, x + 25, y + 10, slices);
                }
                if (rows.Count > 0)
                {
                    activeBoxPlans.Add(PalUiBoxDrawer.BuildSingleLinePlan(sheet, Vector2I.Zero, 5));
                    EmitFraction(rows[selected].CostMp, menu.CasterMp, 15, 14, PalUiSpriteSheet.YellowDigitsStart, slices,
                        digits: 5, maxDigitBase: PalUiSpriteSheet.CyanDigitsStart);
                }
                for (int i = 0; i < renderedDescriptionLines.Length && i < 3; i++)
                    textBuffer.DrawText(font, renderedDescriptionLines[i], 102, i * 16, NormalTextPaletteIndex);
                break;
            }

            case ExplorationMenuMode.MagicTargets:
            {
                var selection = menu.MagicTargetsView();
                var chosen = selection.Targets[menu.SelectedMagicTarget];
                textsToValidate.Add(selection.Name);
                EmitTargetPanel(font, textsToValidate, selection.Targets.Select(t => t.Name).ToArray(), menu.SelectedMagicTarget,
                    selection.Attributes, (selection.HpLabel, chosen.Hp, chosen.MaxHp),
                    (selection.MpLabel, chosen.Mp, chosen.MaxMp), slices);
                textBuffer.DrawText(font, selection.Name, 116, 88, 0xBE);
                textBuffer.DrawText(font, selection.MpLabel, 125, 110, 0xBB);
                EmitFraction(selection.CostMp, selection.CasterMp, 120, 132, PalUiSpriteSheet.YellowDigitsStart, slices,
                    digits: 5, maxDigitBase: PalUiSpriteSheet.CyanDigitsStart);
                break;
            }

            case ExplorationMenuMode.SystemItems:
            {
                systemItemLines = Enumerable.Range(0, menu.SystemItemCount).Select(menu.SystemItemLabel).ToArray();
                textsToValidate.AddRange(systemItemLines);
                // Zero fallback font: every system-menu row (both authentic WORD 11..15 and desktop extensions)
                // must pass strict bitmap glyph validation.
                ValidateTexts(font, textsToValidate);

                // Ten 16px glyph rows plus shadows need a 17px pitch. Size the tiled body
                // from the sheet's actual borders, leaving room for the 6px box shadow.
                var sheet = RequireUiSpriteSheet();
                var corner = sheet.GetSlice(0);
                int height = menu.HasExtendedSystemItems ? 192 : 64;
                int rows = (height - corner.Height - sheet.GetSlice(6).Height) / sheet.GetSlice(3).Height;
                int columns = (240 - corner.Width - sheet.GetSlice(2).Width) / sheet.GetSlice(1).Width;
                activeBoxPlans.Add(PalUiBoxDrawer.BuildNineSlicePlan(sheet, new Vector2I(40, 2), rows, columns));
                for (int i = 0; i < systemItemLines.Length; i++)
                {
                    bool isSel = i == menu.SelectedSystemItem;
                    int y = 12 + i * 17;
                    interactiveItemRects.Add((i, new Rect2I(40, y, 240, 17)));
                    if (isSel)
                        EmitCursor(PalUiSpriteSheet.CursorActive, 48, y + (16 - sheet.GetSlice(PalUiSpriteSheet.CursorActive).Height) / 2, slices);
                    textBuffer.DrawText(font, systemItemLines[i], 68, y, isSel ? HighlightTextPaletteIndex : NormalTextPaletteIndex);
                }
                break;
            }

            case ExplorationMenuMode.SystemMenu:
            {
                systemItemLines = Enumerable.Range(0, PlayerSaveContract.SaveSlotCount)
                    .Select(i => saveSlotLabels is not null && i < saveSlotLabels.Count
                        ? saveSlotLabels[i] : $"Slot {(PlayerSaveContract.FirstSlot + i).ToString(CultureInfo.InvariantCulture)}").ToArray();
                textsToValidate.AddRange(systemItemLines);
                ValidateTexts(font, textsToValidate);

                for (int i = 0; i < systemItemLines.Length; i++)
                {
                    int slotNum = PlayerSaveContract.FirstSlot + i;
                    bool isSel = slotNum == menu.SelectedSaveSlot;
                    int y = 12 + i * 34;
                    interactiveItemRects.Add((slotNum, new Rect2I(100, y, 160, 26)));
                    EmitSingleLine(new Rect2I(100, y, 160, 26));
                    if (isSel)
                        EmitCursor(PalUiSpriteSheet.CursorActive, 108, y + 8, slices);
                    textBuffer.DrawText(font, systemItemLines[i], 122, y + 4, isSel ? HighlightTextPaletteIndex : NormalTextPaletteIndex);
                    int savedTimes = saveSlotTimes is not null && i < saveSlotTimes.Count ? saveSlotTimes[i] : 0;
                    EmitDigits(savedTimes, 5, 212, y + 8, PalUiSpriteSheet.YellowDigitsStart, slices);
                }
                break;
            }
        }

        CommitLayers(slices);
    }

    private void CommitLayers(List<(Texture2D Texture, Vector2 Position)> slices)
    {
        boxLayer.SetPlans(activeBoxPlans);
        sliceLayer.SetCommands(slices.ToArray());
        textBuffer.Commit();
    }

    private PalUiSpriteSheet RequireUiSpriteSheet() =>
        uiSpriteSheet ?? throw new InvalidOperationException("PalMenuView requires bound gpSpriteUI (PalUiSpriteSheet) before presenting.");

    private void EmitNineSlice(int style, Rect2I rect)
    {
        var sheet = RequireUiSpriteSheet();
        int rows = Math.Max(1, (rect.Size.Y - 16) / 16);
        int cols = Math.Max(1, (rect.Size.X - 16) / 16);
        activeBoxPlans.Add(PalUiBoxDrawer.BuildNineSlicePlan(sheet, rect.Position, rows, cols, style));
    }

    private void EmitSingleLine(Rect2I rect)
    {
        var sheet = RequireUiSpriteSheet();
        int length = Math.Max(1, (rect.Size.X - 16) / 16);
        activeBoxPlans.Add(PalUiBoxDrawer.BuildSingleLinePlan(sheet, rect.Position, length));
    }

    private void EmitCursor(int cursorFrame, int x, int y, List<(Texture2D, Vector2)> slices)
    {
        RenderedCursorFrame = cursorFrame;
        var slice = RequireUiSpriteSheet().GetSlice(cursorFrame);
        slices.Add((slice.Texture, new Vector2(x, y)));
    }

    private void EmitItemPreviewBox(int x, int y, List<(Texture2D, Vector2)> slices)
    {
        var slice = RequireUiSpriteSheet().GetSlice(PalUiSpriteSheet.ItemPreviewBox);
        slices.Add((slice.Texture, new Vector2(x, y)));
        HasItemPreviewBox70 = true;
    }

    // ui.h: inactive and selected-inactive never use the blinking selection index.
    private static byte MenuRowColor(bool enabled, bool selected) => enabled
        ? (selected ? HighlightTextPaletteIndex : NormalTextPaletteIndex)
        : (selected ? (byte)0x1C : (byte)0x18);

    private void EmitInventoryGrid<T>(IReadOnlyList<T> rows, int cursor,
        Func<T, (int Id, string Name, int Amount, bool Enabled, bool Equipped, int Bitmap)> project,
        PalDialogueFont font, List<string> texts, List<(Texture2D, Vector2)> slices)
    {
        const int columns = ExplorationMenuSession.GridColumns, lines = ExplorationMenuSession.ItemRowsPerPage;
        int selected = Math.Clamp(cursor, 0, Math.Max(0, rows.Count - 1));
        // itemmenu.c keeps up to four complete rows above the selection, even near the end.
        int first = Math.Max(0, selected / columns - (lines + 1) / 2) * columns;
        int end = Math.Min(rows.Count, first + lines * columns);
        for (int i = first; i < end; i++) texts.Add(project(rows[i]).Name);
        ValidateTexts(font, texts);
        LastTotalItemCount = rows.Count;
        activeBoxPlans.Add(PalUiBoxDrawer.BuildNineSlicePlan(RequireUiSpriteSheet(), new Vector2I(2, 0), lines - 1, 17, 1, 0));
        for (int i = first; i < end; i++)
        {
            var row = project(rows[i]);
            int x = 15 + (i - first) % columns * 100;
            int y = 12 + (i - first) / columns * 18;
            interactiveItemRects.Add((i, new Rect2I(x - 3, y, 98, 18)));
            byte color = row.Equipped ? (byte)0xC8 : MenuRowColor(row.Enabled, i == selected);
            textBuffer.DrawText(font, row.Name, x, y, color);
            if (!row.Equipped) EmitDigits(row.Amount, 2, x + 81, y + 5, PalUiSpriteSheet.CyanDigitsStart, slices);
            if (i != selected) continue;
            EmitCursor(row.Enabled ? PalUiSpriteSheet.CursorActive : PalUiSpriteSheet.CursorInactive, x + 25, y + 10, slices);
            int bitmap = objectTable?.GetItem(row.Id)?.Bitmap ?? row.Bitmap;
            presentedItemBitmap = ResolveItemBitmap(row.Id, bitmap);
            EmitItemPreviewBox(0, 140, slices);
            if (presentedItemBitmap is { } preview)
            {
                slices.Add((GetOrCreateBallTexture(row.Id, preview.Frame), new Vector2(8, 147)));
                RenderedBallBitmapCount++;
            }
        }
        for (int i = 0; i < renderedDescriptionLines.Length && i < 3; i++)
            textBuffer.DrawText(font, renderedDescriptionLines[i], 75, 150 + i * 16, NormalTextPaletteIndex);
    }

    private void EmitTargetPanel(PalDialogueFont font, List<string> texts, string[] names, int selected,
        ExplorationMenuAttributes stats, (string Label, int Value, int Max) hp, (string Label, int Value, int Max) mp,
        List<(Texture2D, Vector2)> slices)
    {
        string[] labels = [stats.LevelLabel, hp.Label, mp.Label, stats.AttackLabel, stats.MagicPowerLabel,
            stats.DefenseLabel, stats.DexterityLabel, stats.FleeRateLabel];
        texts.AddRange(names);
        texts.AddRange(labels);
        ValidateTexts(font, texts);
        activeBoxPlans.Add(PalUiBoxDrawer.BuildNineSlicePlan(RequireUiSpriteSheet(), new Vector2I(110, 2), 8, 11));
        for (int i = 0; i < names.Length; i++)
        {
            int y = 16 + 20 * i;
            interactiveItemRects.Add((i, new Rect2I(112, y, 86, 20)));
            if (i == selected) EmitCursor(PalUiSpriteSheet.CursorActive, 114, y + 4, slices);
            textBuffer.DrawText(font, names[i], 125, y, MenuRowColor(true, i == selected));
        }
        for (int i = 0; i < labels.Length; i++)
            textBuffer.DrawText(font, labels[i], 200, 16 + i * 18, 0xBB);
        const int yellow = PalUiSpriteSheet.YellowDigitsStart, cyan = PalUiSpriteSheet.CyanDigitsStart;
        EmitDigits(stats.Level, 5, 234, 20, yellow, slices);
        EmitFraction(hp.Value, hp.Max, 234, 38, yellow, slices, digits: 5, maxDigitBase: cyan);
        EmitFraction(mp.Value, mp.Max, 234, 56, yellow, slices, digits: 5, maxDigitBase: cyan);
        EmitDigits(stats.Attack, 5, 234, 74, yellow, slices);
        EmitDigits(stats.MagicPower, 5, 234, 92, yellow, slices);
        EmitDigits(stats.Defense, 5, 234, 110, yellow, slices);
        EmitDigits(stats.Dexterity, 5, 234, 128, yellow, slices);
        EmitDigits(stats.FleeRate, 5, 234, 146, yellow, slices);
    }

    private void EmitStatusVital(int current, int max, int y, List<(Texture2D, Vector2)> slices)
    {
        EmitDigits(current, 4, 42, y, PalUiSpriteSheet.YellowDigitsStart, slices);
        var slash = RequireUiSpriteSheet().GetSlice(SpriteSlash);
        slices.Add((slash.Texture, new Vector2(65, y + 2)));
        EmitDigits(max, 4, 63, y + 5, PalUiSpriteSheet.BlueDigitsStart, slices);
    }

    private void EmitFraction(int current, int max, int x, int y, int digitBase, List<(Texture2D, Vector2)> slices,
        int digits = 4, int? maxDigitBase = null)
    {
        EmitDigits(current, digits, x, y, digitBase, slices);
        var slash = RequireUiSpriteSheet().GetSlice(SpriteSlash);
        int slashX = x + digits * 6 + 2;
        slices.Add((slash.Texture, new Vector2(slashX, y)));
        EmitDigits(max, digits, slashX + 8, y, maxDigitBase ?? digitBase, slices);
    }

    private void EmitDigits(int value, int maxDigits, int originX, int originY, int digitBase, List<(Texture2D, Vector2)> slices)
    {
        var sheet = RequireUiSpriteSheet();
        int clamped = Math.Clamp(value, 0, maxDigits switch { 6 => 999999, 5 => 99999, _ => 9999 });
        Span<int> digits = stackalloc int[maxDigits];
        int count = 0;
        do
        {
            digits[count++] = clamped % 10;
            clamped /= 10;
        } while (clamped > 0 && count < maxDigits);

        int start = Math.Max(0, maxDigits - count);
        for (int i = 0; i < count; i++)
        {
            int d = digits[count - 1 - i];
            var slice = sheet.GetSlice(digitBase + d);
            slices.Add((slice.Texture, new Vector2(originX + (start + i) * 6, originY)));
            RenderedNumberDigitCount++;
        }
    }

    private (int ObjectId, int Bitmap, PalFrame Frame)? ResolveItemBitmap(int objectId, int bitmap)
    {
        if (bitmap == 0) return null;
        if (itemBitmaps is null || !itemBitmaps.TryGetValue(objectId, out PalSprite? sprite))
            throw new InvalidDataException($"Use-menu object {objectId} bitmap {bitmap} has no prepared native item bitmap.");
        var frame = sprite.Frames.FirstOrDefault(candidate => candidate.Index == 0)
            ?? throw new InvalidDataException($"BALL chunk {bitmap} has no frame for use-menu object {objectId}.");
        return (objectId, bitmap, frame);
    }

    private bool TryResolveBallTexture(int objectId, out ImageTexture texture)
    {
        if (ballRg8Cache.TryGetValue(objectId, out texture!))
            return true;
        if (itemBitmaps is not null && itemBitmaps.TryGetValue(objectId, out var sprite))
        {
            var frame = sprite.Frames.FirstOrDefault(c => c.Index == 0);
            if (frame is not null)
            {
                texture = GetOrCreateBallTexture(objectId, frame);
                return true;
            }
        }
        texture = null!;
        return false;
    }

    private ImageTexture GetOrCreateBallTexture(int objectId, PalFrame frame)
    {
        if (ballRg8Cache.TryGetValue(objectId, out var cached))
            return cached;
        var tex = PalIndexedTextureFactory.CreateRg8FromFrame(frame);
        ballRg8Cache[objectId] = tex;
        return tex;
    }

    private bool TryGetPortraitTexture(int portraitId, out ImageTexture texture)
    {
        if (portraitRg8Cache.TryGetValue(portraitId, out texture!))
            return true;
        if (portraits is not null && portraits.TryGetValue(portraitId, out var img)
            && img.Width > 0 && img.Height > 0 && img.PaletteIndices is not null && img.Alpha is not null)
        {
            texture = PalIndexedTextureFactory.CreateRg8FromIndices(img.Width, img.Height, img.PaletteIndices, img.Alpha);
            portraitRg8Cache[portraitId] = texture;
            return true;
        }
        texture = null!;
        return false;
    }

    private static ImageTexture BuildFbpRg8(PalFbpImage fbp)
    {
        byte[] opaqueAlpha = new byte[fbp.Width * fbp.Height];
        Array.Fill(opaqueAlpha, (byte)255);
        return PalIndexedTextureFactory.CreateRg8FromIndices(fbp.Width, fbp.Height, fbp.Indices, opaqueAlpha);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ballRg8Cache.Clear();
            portraitRg8Cache.Clear();
            textBuffer.Dispose();
        }
        base.Dispose(disposing);
    }
}
