using System;
using Godot;
using Pal.Core.State;
using Pal.Game.Rendering;

namespace Pal.Game.Cutscene;

/// <summary>Visible Godot UI overlay for the WIN95 Title Main Menu ("新的故事" / "旧的回忆")
/// and 5-slot Load Save list rendered on top of FBP 2 using active Route C palette colors.</summary>
public partial class PalTitleMenuOverlay : Control
{
    public const int SelectedPaletteIndex = 0x4F;
    public const int NormalPaletteIndex = 0x2F;
    public const int MutedPaletteIndex = 0x1F;

    private readonly ColorRect mainMenuBackdrop;
    private readonly Control mainMenuBox;
    private readonly Label newGameLabel;
    private readonly Label loadGameLabel;

    private readonly ColorRect loadSlotBackdrop;
    private readonly Control loadSlotBox;
    private readonly Label loadHeaderLabel;
    private readonly Label[] slotLabels;
    private readonly Label loadErrorLabel;

    public Control MainMenuBox => mainMenuBox;
    public Label NewGameLabel => newGameLabel;
    public Label LoadGameLabel => loadGameLabel;
    public Control LoadSlotBox => loadSlotBox;
    public Label[] SlotLabels => slotLabels;
    public Label LoadErrorLabel => loadErrorLabel;

    public PalTitleMenuOverlay()
    {
        Name = "PalTitleMenuOverlay";
        ZIndex = 120;
        Position = Vector2.Zero;
        Size = new Vector2(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight);
        MouseFilter = MouseFilterEnum.Ignore;
        Visible = false;

        // Main Menu box ("新的故事" / "旧的回忆") positioned in the classic lower-center area over FBP 2
        mainMenuBox = new Control
        {
            Name = "MainMenuBox",
            Position = new Vector2(106, 118),
            Size = new Vector2(108, 46),
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        AddChild(mainMenuBox);

        mainMenuBackdrop = new ColorRect
        {
            Name = "MainMenuBackdrop",
            Position = Vector2.Zero,
            Size = mainMenuBox.Size,
            Color = new Color(0f, 0f, 0f, 0.72f),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        mainMenuBox.AddChild(mainMenuBackdrop);

        newGameLabel = CreateMenuLabel("NewGameOptionLabel", new Vector2(8, 6), new Vector2(92, 16));
        loadGameLabel = CreateMenuLabel("LoadGameOptionLabel", new Vector2(8, 24), new Vector2(92, 16));
        mainMenuBox.AddChild(newGameLabel);
        mainMenuBox.AddChild(loadGameLabel);

        // 5-slot Load Save list ("旧的回忆")
        loadSlotBox = new Control
        {
            Name = "LoadSlotBox",
            Position = new Vector2(68, 36),
            Size = new Vector2(184, 134),
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        AddChild(loadSlotBox);

        loadSlotBackdrop = new ColorRect
        {
            Name = "LoadSlotBackdrop",
            Position = Vector2.Zero,
            Size = loadSlotBox.Size,
            Color = new Color(0f, 0f, 0f, 0.82f),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        loadSlotBox.AddChild(loadSlotBackdrop);

        loadHeaderLabel = CreateMenuLabel("LoadHeaderLabel", new Vector2(10, 6), new Vector2(164, 16));
        loadHeaderLabel.Text = "旧的回忆";
        loadSlotBox.AddChild(loadHeaderLabel);

        slotLabels = new Label[PalTitleMenuController.SlotCount];
        for (int i = 0; i < slotLabels.Length; i++)
        {
            slotLabels[i] = CreateMenuLabel($"SlotLabel{i + 1}", new Vector2(10, 26 + i * 18), new Vector2(164, 16));
            loadSlotBox.AddChild(slotLabels[i]);
        }

        loadErrorLabel = CreateMenuLabel("LoadErrorLabel", new Vector2(10, 116), new Vector2(164, 14));
        loadErrorLabel.Visible = false;
        loadSlotBox.AddChild(loadErrorLabel);
    }

    public void UpdateFromSnapshot(TitleMenuSnapshot snapshot, ReadOnlySpan<PaletteRgb> activePalette)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        bool showMain = snapshot.Phase == TitleMenuPhase.MainMenu && !snapshot.IsPlayingVideo;
        bool showSlots = snapshot.Phase == TitleMenuPhase.LoadSlotSelect && !snapshot.IsPlayingVideo;
        Visible = showMain || showSlots;
        mainMenuBox.Visible = showMain;
        loadSlotBox.Visible = showSlots;

        if (!Visible)
            return;

        Color selectedColor = ResolvePaletteColor(activePalette, SelectedPaletteIndex, new Color(1f, 0.92f, 0.35f, 1f));
        Color normalColor = ResolvePaletteColor(activePalette, NormalPaletteIndex, new Color(0.92f, 0.92f, 0.92f, 1f));
        Color mutedColor = ResolvePaletteColor(activePalette, MutedPaletteIndex, new Color(0.65f, 0.65f, 0.65f, 1f));

        if (showMain)
        {
            bool newGameSelected = snapshot.SelectedOption == TitleMenuOption.NewGame;
            newGameLabel.Text = newGameSelected ? "▶ 新的故事" : "  新的故事";
            loadGameLabel.Text = !newGameSelected ? "▶ 旧的回忆" : "  旧的回忆";
            newGameLabel.AddThemeColorOverride("font_color", newGameSelected ? selectedColor : normalColor);
            loadGameLabel.AddThemeColorOverride("font_color", !newGameSelected ? selectedColor : normalColor);
        }

        if (showSlots)
        {
            loadHeaderLabel.AddThemeColorOverride("font_color", selectedColor);
            for (int i = 0; i < slotLabels.Length; i++)
            {
                int slotNumber = i + 1;
                bool isSelected = snapshot.SelectedLoadSlot == slotNumber;
                bool occupied = i < snapshot.SlotOccupied.Length && snapshot.SlotOccupied[i];
                string cursor = isSelected ? "▶ " : "  ";
                string status = occupied ? "[有存档]" : "[空]";
                slotLabels[i].Text = $"{cursor}进度 {slotNumber}  {status}";
                Color rowColor = isSelected ? selectedColor : (occupied ? normalColor : mutedColor);
                slotLabels[i].AddThemeColorOverride("font_color", rowColor);
            }

            bool hasError = !string.IsNullOrWhiteSpace(snapshot.LastLoadError);
            loadErrorLabel.Visible = hasError;
            if (hasError)
            {
                loadErrorLabel.Text = snapshot.LastLoadError!;
                loadErrorLabel.AddThemeColorOverride("font_color", selectedColor);
            }
        }
    }

    private static Label CreateMenuLabel(string name, Vector2 pos, Vector2 size)
    {
        var label = new Label
        {
            Name = name,
            Position = pos,
            Size = size,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        label.AddThemeFontSizeOverride("font_size", 11);
        return label;
    }

    private static Color ResolvePaletteColor(ReadOnlySpan<PaletteRgb> palette, int index, Color fallback)
    {
        if (palette.Length <= index)
            return fallback;
        var entry = palette[index];
        // Guard against completely black palette entry (e.g. uninitialized synthetic test palette)
        if (entry.R == 0 && entry.G == 0 && entry.B == 0)
            return fallback;
        return new Color(entry.R / 255f, entry.G / 255f, entry.B / 255f, 1f);
    }
}
