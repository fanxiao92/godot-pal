using System;
using System.Collections.Generic;
using System.Text;
using Godot;
using Pal.Core.Battle;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.Battle;

/// <summary>Android dual-mode 320x200 pixel-art battle touch HUD (#667).
/// Renders top compact party bar, bottom-right stepped-fan primary buttons, left-edge auxiliary
/// buttons, right-side full-height Magic/Item drawers, battlefield target hotzones, and read-only
/// party status overlay using the four-class bitmap font (<see cref="PalDialogueFont"/> +
/// <see cref="PalIndexedTextBuffer"/>) with zero system fonts and zero emulated-mouse triggers.</summary>
public sealed partial class PalMobileBattleHud : Node2D
{
    public const byte NormalTextColorIndex = 0x4F;
    public const byte HighlightTextColorIndex = 0x2F;
    public const byte DisabledTextColorIndex = 0x16;
    public const byte WarningTextColorIndex = 0x1B;

    private static readonly HudRect SettingsGearReservedRect = new(303, 2, 16, 16);

    private static readonly Color PanelBg = new(0.08f, 0.10f, 0.16f, 0.88f);
    private static readonly Color PanelBorder = new(0.84f, 0.76f, 0.52f, 0.95f);
    private static readonly Color ActiveBorder = new(1.0f, 0.92f, 0.35f, 1.0f);
    private static readonly Color DisabledBg = new(0.14f, 0.14f, 0.16f, 0.72f);
    private static readonly Color DisabledBorder = new(0.42f, 0.42f, 0.46f, 0.80f);
    private static readonly Color ButtonBg = new(0.14f, 0.18f, 0.28f, 0.92f);
    private static readonly Color PrimaryAttackBg = new(0.38f, 0.16f, 0.14f, 0.94f);
    private static readonly Color ActiveTabBg = new(0.26f, 0.32f, 0.46f, 0.96f);
    private static readonly Color ConfirmBg = new(0.16f, 0.36f, 0.22f, 0.95f);
    private static readonly Color CancelBg = new(0.32f, 0.18f, 0.18f, 0.92f);
    private static readonly Color HpBarColor = new(0.24f, 0.82f, 0.36f, 0.95f);
    private static readonly Color HpLowColor = new(0.90f, 0.28f, 0.22f, 0.95f);
    private static readonly Color MpBarColor = new(0.28f, 0.56f, 0.95f, 0.95f);
    private static readonly Color BarTrackColor = new(0.05f, 0.05f, 0.08f, 0.90f);
    private static readonly Color HotzoneValidFill = new(1.0f, 0.90f, 0.30f, 0.16f);
    private static readonly Color HotzoneValidBorder = new(0.95f, 0.85f, 0.40f, 0.75f);
    private static readonly Color HotzoneSelectedFill = new(1.0f, 0.95f, 0.35f, 0.30f);
    private static readonly Color HotzoneSelectedBorder = new(1.0f, 0.98f, 0.45f, 1.0f);
    private static readonly Color BackdropDim = new(0.0f, 0.0f, 0.0f, 0.42f);

    private readonly MobileBattleHudController controller = new();
    private readonly PalUiLutContext lutContext;
    private readonly PalIndexedTextBuffer textBuffer;
    private readonly TextureRect textRect;

    private BattleDirectIntentCatalog lastCatalog = BattleDirectIntentCatalog.Empty;
    private IReadOnlyList<MobileBattlePartyCard> lastPartyCards = Array.Empty<MobileBattlePartyCard>();
    private IReadOnlyList<MobileBattleActorHotzone> lastEnemyHotzones = Array.Empty<MobileBattleActorHotzone>();
    private IReadOnlyList<MobileBattleActorHotzone> lastAllyHotzones = Array.Empty<MobileBattleActorHotzone>();
    private Func<int, string> lastWordResolver = static id => $"#{id}";
    private PalDialogueFont? font;
    private bool isActive;
    private bool hapticsEnabled = true;

    public event Action<MobileBattleHudAction>? ActionRequested;

    public MobileBattleHudSnapshot? CurrentSnapshot { get; private set; }
    public MobileBattleHudMode CurrentMode => controller.Mode;
    public bool IsActive => Visible && isActive;
    public int DrawnGlyphCount => textBuffer.DrawnGlyphCount;
    public int IgnoredEmulatedMouseCount { get; private set; }
    public int HandledTouchTapCount { get; private set; }

    public PalMobileBattleHud(PalLutPaletteController sharedPalette)
    {
        ArgumentNullException.ThrowIfNull(sharedPalette);
        Name = "PalMobileBattleHud";
        ZIndex = 220;
        TextureFilter = TextureFilterEnum.Nearest;
        Visible = false;

        lutContext = new PalUiLutContext(sharedPalette);
        textBuffer = new PalIndexedTextBuffer(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight);
        textRect = new TextureRect
        {
            Name = "MobileBattleHudText",
            Position = Vector2.Zero,
            Size = new Vector2(PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            TextureFilter = TextureFilterEnum.Nearest,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Texture = textBuffer.Texture,
            Material = lutContext.SharedTextMaterial,
            ZIndex = 1,
        };
        AddChild(textRect);
    }

    public void ResetState()
    {
        controller.ResetToPrimary();
    }

    public void Present(
        BattleDirectIntentCatalog catalog,
        IReadOnlyList<MobileBattlePartyCard> partyCards,
        IReadOnlyList<MobileBattleActorHotzone> enemyHotzones,
        IReadOnlyList<MobileBattleActorHotzone> allyHotzones,
        Func<int, string> resolveWord,
        PalDialogueFont? dialogueFont,
        int opacityPercent,
        bool hapticsEnabled,
        bool visible)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(partyCards);
        ArgumentNullException.ThrowIfNull(enemyHotzones);
        ArgumentNullException.ThrowIfNull(allyHotzones);
        ArgumentNullException.ThrowIfNull(resolveWord);

        lastCatalog = catalog;
        lastPartyCards = partyCards;
        lastEnemyHotzones = enemyHotzones;
        lastAllyHotzones = allyHotzones;
        lastWordResolver = resolveWord;
        font = dialogueFont;
        this.hapticsEnabled = hapticsEnabled;
        isActive = visible;
        Visible = visible;
        Modulate = new Color(1f, 1f, 1f, Math.Clamp(opacityPercent, 40, 100) / 100f);

        if (!visible)
        {
            CurrentSnapshot = null;
            textBuffer.Clear();
            textBuffer.Commit();
            QueueRedraw();
            return;
        }

        RebuildSnapshotAndText();
    }

    public override void _Input(InputEvent @event)
    {
        if (!Visible || !isActive || CurrentSnapshot is null)
            return;

        if (@event is InputEventMouse mouse)
        {
            if (mouse.Device == InputEvent.DeviceIdEmulation)
                IgnoredEmulatedMouseCount++;
            return;
        }

        if (@event is not InputEventScreenTouch touch || !touch.Pressed || touch.Canceled)
            return;

        Vector2 local = GetGlobalTransformWithCanvas().AffineInverse() * touch.Position;
        int lx = (int)MathF.Floor(local.X);
        int ly = (int)MathF.Floor(local.Y);

        // Never intercept the top-right settings gear reserved for #668.
        if (lx >= SettingsGearReservedRect.X && lx < SettingsGearReservedRect.Right
            && ly >= SettingsGearReservedRect.Y && ly < SettingsGearReservedRect.Bottom)
            return;

        var modeBefore = controller.Mode;
        int selectedBefore = controller.SelectedTargetSlot;
        var tabBefore = controller.ActiveItemTab;
        int pageBefore = CurrentSnapshot.Drawer?.PageIndex ?? -1;

        var action = controller.HandleTap(
            lx,
            ly,
            lastCatalog,
            lastPartyCards,
            lastEnemyHotzones,
            lastAllyHotzones,
            lastWordResolver);

        RebuildSnapshotAndText();

        int pageAfter = CurrentSnapshot?.Drawer?.PageIndex ?? -1;
        bool stateChanged = action.Kind != MobileBattleHudActionKind.None
            || controller.Mode != modeBefore
            || controller.SelectedTargetSlot != selectedBefore
            || controller.ActiveItemTab != tabBefore
            || pageAfter != pageBefore;

        if (stateChanged)
        {
            HandledTouchTapCount++;
            if (hapticsEnabled && OS.HasFeature("android"))
                Input.VibrateHandheld(12);
            GetViewport().SetInputAsHandled();
            if (action.Kind != MobileBattleHudActionKind.None)
                ActionRequested?.Invoke(action);
        }
    }

    private void RebuildSnapshotAndText()
    {
        var snapshot = controller.BuildSnapshot(
            lastCatalog,
            lastPartyCards,
            lastEnemyHotzones,
            lastAllyHotzones,
            lastWordResolver);
        CurrentSnapshot = snapshot;

        textBuffer.Clear();
        if (font is not null)
            DrawAllText(snapshot, font);
        textBuffer.Commit();
        QueueRedraw();
    }

    private void DrawAllText(MobileBattleHudSnapshot snapshot, PalDialogueFont activeFont)
    {
        // 1. Top compact party bar.
        foreach (var card in snapshot.PartyCards)
        {
            byte color = card.IsDead ? DisabledTextColorIndex
                : card.IsSelecting ? HighlightTextColorIndex
                : NormalTextColorIndex;
            string shortName = TruncateByPixelWidth(activeFont, card.Name, 32);
            string stats = $"{card.Hp}/{card.Mp}";
            textBuffer.DrawText(activeFont, shortName, card.Bounds.X + 3, card.Bounds.Y + 2, color);
            int statsWidth = MeasureTextWidth(activeFont, stats);
            int statsX = Math.Max(card.Bounds.X + 36, card.Bounds.Right - statsWidth - 3);
            textBuffer.DrawText(activeFont, stats, statsX, card.Bounds.Y + 2, color);
        }

        // 2. Left-edge auxiliary buttons.
        foreach (var aux in snapshot.AuxButtons)
            DrawCenteredButtonLabel(activeFont, aux);

        // 3. Bottom-right stepped-fan primary buttons.
        foreach (var primary in snapshot.PrimaryButtons)
            DrawCenteredButtonLabel(activeFont, primary);

        // 4. Right-side drawer.
        if (snapshot.Drawer is { } drawer)
        {
            if (drawer.UseTabButton is { } useTab && drawer.ThrowTabButton is { } throwTab)
            {
                DrawCenteredButtonLabel(activeFont, useTab);
                DrawCenteredButtonLabel(activeFont, throwTab);
            }
            else
            {
                textBuffer.DrawText(activeFont, drawer.Title, drawer.Bounds.X + 6, drawer.Bounds.Y + 2, HighlightTextColorIndex);
            }

            DrawCenteredButtonLabel(activeFont, drawer.BackButton);
            DrawCenteredButtonLabel(activeFont, drawer.PrevPageButton);
            DrawCenteredButtonLabel(activeFont, drawer.NextPageButton);

            string pageText = $"{drawer.PageIndex + 1}/{drawer.TotalPages}";
            int pageW = MeasureTextWidth(activeFont, pageText);
            textBuffer.DrawText(activeFont, pageText, drawer.Bounds.X + (drawer.Bounds.Width - pageW) / 2, 177, NormalTextColorIndex);

            if (drawer.Rows.Count == 0)
            {
                textBuffer.DrawText(activeFont, "无可选项", drawer.Bounds.X + 36, 92, DisabledTextColorIndex);
            }
            else
            {
                foreach (var row in drawer.Rows)
                {
                    byte rowColor = row.Enabled ? NormalTextColorIndex : DisabledTextColorIndex;
                    byte badgeColor = row.Enabled ? HighlightTextColorIndex : DisabledTextColorIndex;
                    string name = TruncateByPixelWidth(activeFont, row.Name, 96);
                    textBuffer.DrawText(activeFont, name, row.Bounds.X + 4, row.Bounds.Y + 2, rowColor);
                    textBuffer.DrawText(activeFont, row.ScopeBadge, row.Bounds.Right - 60, row.Bounds.Y + 2, badgeColor);
                    int valW = MeasureTextWidth(activeFont, row.ValueText);
                    textBuffer.DrawText(activeFont, row.ValueText, row.Bounds.Right - valW - 4, row.Bounds.Y + 2, rowColor);
                }
            }
        }

        // 5. Target selection prompt & Confirm / Cancel buttons.
        if (snapshot.TargetSelection is { } target)
        {
            DrawCenteredButtonLabel(activeFont, target.ConfirmButton);
            DrawCenteredButtonLabel(activeFont, target.CancelButton);
        }

        // 6. Read-only party status overlay.
        if (snapshot.StatusOverlay is { } overlay)
        {
            textBuffer.DrawText(activeFont, overlay.Title, overlay.Bounds.X + 8, overlay.Bounds.Y + 4, HighlightTextColorIndex);
            DrawCenteredButtonLabel(activeFont, overlay.CloseButton);

            for (int i = 0; i < overlay.PartyCards.Count; i++)
            {
                var card = overlay.PartyCards[i];
                int rowY = overlay.Bounds.Y + 28 + i * 34;
                byte nameColor = card.IsDead ? DisabledTextColorIndex : HighlightTextColorIndex;
                textBuffer.DrawText(activeFont, TruncateByPixelWidth(activeFont, card.Name, 64), overlay.Bounds.X + 10, rowY, nameColor);
                string hpMp = $"HP:{card.Hp}/{card.MaxHp} MP:{card.Mp}/{card.MaxMp}";
                textBuffer.DrawText(activeFont, hpMp, overlay.Bounds.X + 80, rowY, NormalTextColorIndex);

                string statusLine = FormatStatusSummary(card);
                if (statusLine.Length > 0)
                    textBuffer.DrawText(activeFont, statusLine, overlay.Bounds.X + 10, rowY + 16, WarningTextColorIndex);
            }
        }
    }

    public override void _Draw()
    {
        if (!Visible || !isActive || CurrentSnapshot is not { } snapshot)
            return;

        // 1. Battlefield target hotzones (drawn beneath panels).
        if (snapshot.TargetSelection is { } target)
        {
            foreach (var hz in target.Hotzones)
            {
                var rect = ToRect2(hz.Bounds);
                DrawRect(rect, hz.IsSelected ? HotzoneSelectedFill : HotzoneValidFill, filled: true);
                DrawRect(rect, hz.IsSelected ? HotzoneSelectedBorder : HotzoneValidBorder, filled: false, width: hz.IsSelected ? 2f : 1f);
            }
        }

        // 2. Top compact party bar.
        foreach (var card in snapshot.PartyCards)
        {
            var rect = ToRect2(card.Bounds);
            DrawRect(rect, card.IsDead ? DisabledBg : PanelBg, filled: true);
            DrawRect(rect, card.IsSelecting ? ActiveBorder : PanelBorder, filled: false, width: 1f);

            int barX = card.Bounds.X + 3;
            int barW = card.Bounds.Width - 6;
            float hpRatio = card.MaxHp > 0 ? Math.Clamp((float)card.Hp / card.MaxHp, 0f, 1f) : 0f;
            float mpRatio = card.MaxMp > 0 ? Math.Clamp((float)card.Mp / card.MaxMp, 0f, 1f) : 0f;

            DrawRect(new Rect2(barX, card.Bounds.Bottom - 5, barW, 2), BarTrackColor, filled: true);
            if (hpRatio > 0f)
                DrawRect(new Rect2(barX, card.Bounds.Bottom - 5, Math.Max(1f, barW * hpRatio), 2), hpRatio < 0.25f ? HpLowColor : HpBarColor, filled: true);

            DrawRect(new Rect2(barX, card.Bounds.Bottom - 2, barW, 1), BarTrackColor, filled: true);
            if (mpRatio > 0f)
                DrawRect(new Rect2(barX, card.Bounds.Bottom - 2, Math.Max(1f, barW * mpRatio), 1), MpBarColor, filled: true);
        }

        // 3. Left-edge auxiliary buttons.
        foreach (var aux in snapshot.AuxButtons)
            DrawButtonBox(aux, aux.Active ? ActiveTabBg : ButtonBg);

        // 4. Bottom-right stepped-fan primary buttons.
        foreach (var primary in snapshot.PrimaryButtons)
            DrawButtonBox(primary, primary.Id == MobileBattleButtonId.Attack ? PrimaryAttackBg : ButtonBg);

        // 5. Right-side drawer.
        if (snapshot.Drawer is { } drawer)
        {
            DrawRect(new Rect2(0, 24, drawer.Bounds.X, 176), BackdropDim, filled: true);
            DrawRect(ToRect2(drawer.Bounds), PanelBg, filled: true);
            DrawRect(ToRect2(drawer.Bounds), PanelBorder, filled: false, width: 1f);

            if (drawer.UseTabButton is { } useTab && drawer.ThrowTabButton is { } throwTab)
            {
                DrawButtonBox(useTab, useTab.Active ? ActiveTabBg : ButtonBg);
                DrawButtonBox(throwTab, throwTab.Active ? ActiveTabBg : ButtonBg);
            }

            DrawButtonBox(drawer.BackButton, CancelBg);
            DrawButtonBox(drawer.PrevPageButton, ButtonBg);
            DrawButtonBox(drawer.NextPageButton, ButtonBg);

            foreach (var row in drawer.Rows)
            {
                var r = ToRect2(row.Bounds);
                DrawRect(r, row.Enabled ? ButtonBg : DisabledBg, filled: true);
                DrawRect(r, row.Enabled ? PanelBorder : DisabledBorder, filled: false, width: 1f);
            }
        }

        // 6. Target selection Confirm / Cancel buttons.
        if (snapshot.TargetSelection is { } targetSel)
        {
            DrawButtonBox(targetSel.ConfirmButton, ConfirmBg);
            DrawButtonBox(targetSel.CancelButton, CancelBg);
        }

        // 7. Read-only party status overlay.
        if (snapshot.StatusOverlay is { } overlay)
        {
            DrawRect(new Rect2(0, 0, PalOffscreenCompositor.LogicalWidth, PalOffscreenCompositor.LogicalHeight), BackdropDim, filled: true);
            DrawRect(ToRect2(overlay.Bounds), PanelBg, filled: true);
            DrawRect(ToRect2(overlay.Bounds), ActiveBorder, filled: false, width: 1f);
            DrawButtonBox(overlay.CloseButton, CancelBg);
        }
    }

    private void DrawButtonBox(MobileBattleButton button, Color enabledFill)
    {
        var rect = ToRect2(button.Bounds);
        DrawRect(rect, button.Enabled ? enabledFill : DisabledBg, filled: true);
        Color border = !button.Enabled ? DisabledBorder : button.Active ? ActiveBorder : PanelBorder;
        DrawRect(rect, border, filled: false, width: 1f);
    }

    private void DrawCenteredButtonLabel(PalDialogueFont activeFont, MobileBattleButton button)
    {
        byte color = !button.Enabled ? DisabledTextColorIndex
            : button.Active ? HighlightTextColorIndex
            : NormalTextColorIndex;
        int w = MeasureTextWidth(activeFont, button.Label);
        int x = button.Bounds.X + Math.Max(1, (button.Bounds.Width - w) / 2);
        int y = button.Bounds.Y + Math.Max(1, (button.Bounds.Height - activeFont.LineHeight) / 2);
        textBuffer.DrawText(activeFont, button.Label, x, y, color);
    }

    private static string FormatStatusSummary(MobileBattlePartyCard card)
    {
        if (card.IsDead) return "阵亡";
        var parts = new List<string>(4);
        if (card.IsDefending) parts.Add("防");
        if (card.IsPoisoned) parts.Add("毒");
        foreach (var st in card.ActiveStatuses)
        {
            string? tag = st switch
            {
                BattleStatus.Confused => "疯",
                BattleStatus.Paralyzed => "定",
                BattleStatus.Sleep => "眠",
                BattleStatus.Silence => "封",
                _ => null,
            };
            if (tag is not null && !parts.Contains(tag))
                parts.Add(tag);
        }
        return parts.Count == 0 ? string.Empty : string.Join(" ", parts);
    }

    private static int MeasureTextWidth(PalDialogueFont activeFont, string text)
    {
        int width = 0;
        foreach (Rune rune in text.EnumerateRunes())
            width += activeFont.GetGlyph(rune.Value).Width;
        return width;
    }

    private static string TruncateByPixelWidth(PalDialogueFont activeFont, string text, int maxWidth)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        var sb = new StringBuilder(text.Length);
        int used = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            int w = activeFont.GetGlyph(rune.Value).Width;
            if (used + w > maxWidth)
                break;
            sb.Append(rune.ToString());
            used += w;
        }
        return sb.ToString();
    }

    private static Rect2 ToRect2(HudRect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            textBuffer.Dispose();
            lutContext.Dispose();
        }
        base.Dispose(disposing);
    }
}
