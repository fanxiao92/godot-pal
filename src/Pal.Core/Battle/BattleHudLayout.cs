using System;
using System.Collections.Generic;

namespace Pal.Core.Battle;

/// <summary>Integer logical-screen rectangle on the 320x200 battle canvas.</summary>
public readonly record struct HudRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public bool Intersects(HudRect other) =>
        Width > 0 && Height > 0 && other.Width > 0 && other.Height > 0
        && X < other.Right && Right > other.X
        && Y < other.Bottom && Bottom > other.Y;

    public bool Contains(HudRect inner) =>
        inner.Width >= 0 && inner.Height >= 0
        && inner.X >= X && inner.Y >= Y
        && inner.Right <= Right && inner.Bottom <= Bottom;
}

public enum BattleHudCommand
{
    Attack = 0,
    Magic = 1,
    Item = 2, // Submenu of Misc, never a separate quadrant.
    Misc = 3,
    CooperativeMagic = 4,
}

public enum BattleHudMode
{
    AttackMenu,
    TargetMenu,
    MagicMenu,
    ItemMenu,
    AllyTargetMenu,
    Resolving,
    Feedback,
    HookDialogue,
    Settlement,
}

public enum BattleHudStatusTone
{
    None = 0,
    Dead = 1,
    Defend = 2,
    Poison = 3,
    Status = 4,
    Boost = 5,
}

public sealed record BattleHudPlayerInput(
    int PartyIndex,
    int RoleId,
    string Name,
    int Hp,
    int MaxHp,
    int Mp,
    int MaxMp,
    bool IsSelecting,
    bool IsDefending,
    bool IsSilenced,
    bool IsPoisoned,
    int BoostSum,
    IReadOnlyList<BattleStatus> ActiveStatuses)
{
    public byte? PoisonColor { get; init; }
}

public enum BattleHudQuadrantState
{
    Active = 0,
    Normal = 1,
    Disabled = 2,
}

public sealed record BattleHudInput(
    BattleHudMode Mode,
    IReadOnlyList<BattleHudPlayerInput> Players,
    int? SelectingPlayerIndex,
    BattleHudCommand ActiveCommand,
    bool AutoBattle,
    string? SubmenuText,
    string? FeedbackText,
    string? SettlementText)
{
    public bool CooperativeMagicAvailable { get; init; } = true;
}

public sealed record BattleHudQuadrantLayout(
    BattleHudCommand Command,
    HudRect Bounds,
    string ShortLabel,
    string FallbackAscii,
    bool IsHighlighted,
    bool IsEnabled)
{
    public BattleHudQuadrantState State =>
        !IsEnabled ? BattleHudQuadrantState.Disabled
        : IsHighlighted ? BattleHudQuadrantState.Active
        : BattleHudQuadrantState.Normal;
}

public sealed record BattleHudStatusBoxLayout(
    int PartyIndex,
    int RoleId,
    string DisplayName,
    string PortraitInitial,
    HudRect BoxBounds,
    HudRect PortraitBounds,
    HudRect HpTextBounds,
    HudRect HpBarBounds,
    HudRect MpTextBounds,
    HudRect MpBarBounds,
    HudRect StatusBadgeBounds,
    string HpText,
    string MpText,
    float HpRatio,
    float MpRatio,
    bool IsSelecting,
    bool IsDead,
    bool IsPoisoned,
    bool IsDefending,
    string? StatusTag,
    BattleHudStatusTone StatusTone)
{
    public IReadOnlyList<BattleStatus> ActiveStatuses { get; init; } = [];
    public byte? PoisonColor { get; init; }
}

public sealed record BattleHudBannerLayout(
    HudRect Bounds,
    HudRect TextBounds,
    string Text);

public sealed record BattleHudLayoutSnapshot(
    HudRect ScreenBounds,
    bool CommandMenuVisible,
    HudRect CommandMenuBounds,
    IReadOnlyList<BattleHudQuadrantLayout> Quadrants,
    IReadOnlyList<BattleHudStatusBoxLayout> StatusBoxes,
    BattleHudBannerLayout? SubmenuBanner,
    BattleHudBannerLayout? FeedbackBanner,
    BattleHudBannerLayout? SettlementBanner);

/// <summary>Pure deterministic layout calculator for the classic 320x200 battle bottom HUD:
/// left 4-quadrant command diamond (uibattle.c:813-816) and right 1-3 independent party status
/// boxes (uibattle.c:925 PAL_PlayerInfoBox at x = 91 + 77 * i).</summary>
public static class BattleHudLayout
{
    public const int ScreenWidth = 320;
    public const int ScreenHeight = 200;
    public const int StatusBoxStartX = 91;
    public const int StatusBoxStepX = 77;
    public const int StatusBoxY = 162;
    public const int StatusBoxWidth = 74;
    public const int StatusBoxHeight = 36;
    public const int CompactGlyphHeight = 6;

    public static int MeasureCompactPixelWidth(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int width = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            int glyphW = c switch
            {
                '/' => 3,
                ':' => 2,
                ' ' => 3,
                _ => 4,
            };
            width += glyphW;
            if (i + 1 < text.Length) width += 1;
        }
        return width;
    }

    public static BattleHudLayoutSnapshot Compute(BattleHudInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var screen = new HudRect(0, 0, ScreenWidth, ScreenHeight);
        bool commandMenuVisible = input.Mode is BattleHudMode.AttackMenu
            or BattleHudMode.TargetMenu
            or BattleHudMode.MagicMenu
            or BattleHudMode.ItemMenu
            or BattleHudMode.AllyTargetMenu;

        var commandMenuBounds = new HudRect(2, 140, 80, 54);
        var quadrants = Array.Empty<BattleHudQuadrantLayout>();
        if (commandMenuVisible)
        {
            bool selectingSilenced = input.SelectingPlayerIndex is int selIdx
                && selIdx >= 0 && selIdx < input.Players.Count
                && input.Players[selIdx].IsSilenced;
            bool magicEnabled = !selectingSilenced;
            bool coopEnabled = input.CooperativeMagicAvailable;
            BattleHudCommand highlighted = input.AutoBattle || input.ActiveCommand == BattleHudCommand.Item
                ? BattleHudCommand.Misc : input.ActiveCommand;
            if ((highlighted == BattleHudCommand.Magic && !magicEnabled)
                || (highlighted == BattleHudCommand.CooperativeMagic && !coopEnabled))
            {
                highlighted = BattleHudCommand.Attack;
            }

            quadrants =
            [
                new BattleHudQuadrantLayout(
                    BattleHudCommand.Attack,
                    new HudRect(29, 140, 26, 18),
                    ShortLabel: "攻",
                    FallbackAscii: "ATK",
                    IsHighlighted: highlighted == BattleHudCommand.Attack,
                    IsEnabled: true),
                new BattleHudQuadrantLayout(
                    BattleHudCommand.Magic,
                    new HudRect(2, 158, 26, 18),
                    ShortLabel: "仙",
                    FallbackAscii: "MAG",
                    IsHighlighted: highlighted == BattleHudCommand.Magic && magicEnabled,
                    IsEnabled: magicEnabled),
                new BattleHudQuadrantLayout(
                    BattleHudCommand.CooperativeMagic,
                    new HudRect(56, 158, 26, 18),
                    ShortLabel: "合",
                    FallbackAscii: "COOP",
                    IsHighlighted: highlighted == BattleHudCommand.CooperativeMagic && coopEnabled,
                    IsEnabled: coopEnabled),
                new BattleHudQuadrantLayout(
                    BattleHudCommand.Misc,
                    new HudRect(29, 176, 26, 18),
                    ShortLabel: input.AutoBattle ? "自" : "杂",
                    FallbackAscii: input.AutoBattle ? "AUT" : "MISC",
                    IsHighlighted: highlighted == BattleHudCommand.Misc,
                    IsEnabled: true),
            ];
        }

        int partyCount = Math.Min(input.Players.Count, 3);
        var statusBoxes = new BattleHudStatusBoxLayout[partyCount];
        for (int i = 0; i < partyCount; i++)
        {
            var p = input.Players[i];
            int boxX = StatusBoxStartX + StatusBoxStepX * i;
            var boxBounds = new HudRect(boxX, StatusBoxY, StatusBoxWidth, StatusBoxHeight);
            var portraitBounds = new HudRect(boxX + 2, StatusBoxY + 3, 22, 28);
            var hpTextBounds = new HudRect(boxX + 26, StatusBoxY + 3, 46, CompactGlyphHeight);
            var hpBarBounds = new HudRect(boxX + 26, StatusBoxY + 11, 45, 3);
            var mpTextBounds = new HudRect(boxX + 26, StatusBoxY + 17, 46, CompactGlyphHeight);
            var mpBarBounds = new HudRect(boxX + 26, StatusBoxY + 25, 45, 3);
            var statusBadgeBounds = new HudRect(boxX + 26, StatusBoxY + 29, 45, CompactGlyphHeight);

            int hp = Math.Clamp(p.Hp, 0, 9999);
            int maxHp = Math.Clamp(Math.Max(p.MaxHp, hp), 0, 9999);
            int mp = Math.Clamp(p.Mp, 0, 9999);
            int maxMp = Math.Clamp(Math.Max(p.MaxMp, mp), 0, 9999);

            string hpText = $"{hp}/{maxHp}";
            string mpText = $"{mp}/{maxMp}";
            float hpRatio = maxHp > 0 ? Math.Clamp((float)hp / maxHp, 0f, 1f) : 0f;
            float mpRatio = maxMp > 0 ? Math.Clamp((float)mp / maxMp, 0f, 1f) : 0f;
            string displayName = string.IsNullOrWhiteSpace(p.Name) ? $"P{i + 1}" : p.Name.Trim();
            string portraitInitial = FirstRuneOrFallback(displayName, $"P{i + 1}");
            bool isDead = hp <= 0;
            (string? statusTag, BattleHudStatusTone statusTone) = ResolveStatusBadge(isDead, p.IsDefending, p.ActiveStatuses, p.IsPoisoned, p.BoostSum);

            statusBoxes[i] = new BattleHudStatusBoxLayout(
                PartyIndex: p.PartyIndex,
                RoleId: p.RoleId,
                DisplayName: displayName,
                PortraitInitial: portraitInitial,
                BoxBounds: boxBounds,
                PortraitBounds: portraitBounds,
                HpTextBounds: hpTextBounds,
                HpBarBounds: hpBarBounds,
                MpTextBounds: mpTextBounds,
                MpBarBounds: mpBarBounds,
                StatusBadgeBounds: statusBadgeBounds,
                HpText: hpText,
                MpText: mpText,
                HpRatio: hpRatio,
                MpRatio: mpRatio,
                IsSelecting: p.IsSelecting,
                IsDead: isDead,
                IsPoisoned: p.IsPoisoned,
                IsDefending: p.IsDefending,
                StatusTag: statusTag,
                StatusTone: statusTone) { PoisonColor = p.PoisonColor, ActiveStatuses = p.ActiveStatuses };
        }

        BattleHudBannerLayout? submenuBanner = commandMenuVisible && !string.IsNullOrWhiteSpace(input.SubmenuText)
            ? new BattleHudBannerLayout(
                new HudRect(91, 138, 228, 21),
                new HudRect(95, 140, 220, 17),
                input.SubmenuText.Trim())
            : null;

        BattleHudBannerLayout? feedbackBanner = input.Mode == BattleHudMode.Feedback && !string.IsNullOrWhiteSpace(input.FeedbackText)
            ? new BattleHudBannerLayout(
                new HudRect(80, 134, 160, 22),
                new HudRect(86, 137, 148, 16),
                input.FeedbackText.Trim())
            : null;

        BattleHudBannerLayout? settlementBanner = input.Mode == BattleHudMode.Settlement && !string.IsNullOrWhiteSpace(input.SettlementText)
            ? new BattleHudBannerLayout(
                new HudRect(20, 62, 280, 28),
                new HudRect(28, 68, 264, 16),
                input.SettlementText.Trim())
            : null;

        return new BattleHudLayoutSnapshot(
            ScreenBounds: screen,
            CommandMenuVisible: commandMenuVisible,
            CommandMenuBounds: commandMenuVisible ? commandMenuBounds : new HudRect(0, 0, 0, 0),
            Quadrants: quadrants,
            StatusBoxes: statusBoxes,
            SubmenuBanner: submenuBanner,
            FeedbackBanner: feedbackBanner,
            SettlementBanner: settlementBanner);
    }

    private static string FirstRuneOrFallback(string text, string fallback)
    {
        foreach (var rune in text.EnumerateRunes())
            return rune.ToString();
        return fallback;
    }

    private static (string? Tag, BattleHudStatusTone Tone) ResolveStatusBadge(
        bool isDead,
        bool isDefending,
        IReadOnlyList<BattleStatus> statuses,
        bool isPoisoned,
        int boostSum)
    {
        if (isDead) return ("KO", BattleHudStatusTone.Dead);
        if (isDefending) return ("DEF", BattleHudStatusTone.Defend);
        if (statuses is { Count: > 0 })
        {
            string? tag = statuses[0] switch
            {
                BattleStatus.Confused => "CNF",
                BattleStatus.Paralyzed => "PAR",
                BattleStatus.Sleep => "SLP",
                BattleStatus.Silence => "SIL",
                BattleStatus.Puppet => "PUP",
                BattleStatus.Bravery => "ATK+",
                BattleStatus.Protect => "DEF+",
                BattleStatus.Haste => "SPD+",
                BattleStatus.DualAttack => "2X",
                _ => null,
            };
            if (tag is not null) return (tag, BattleHudStatusTone.Status);
        }
        if (isPoisoned) return ("PSN", BattleHudStatusTone.Poison);
        if (boostSum != 0) return (boostSum > 0 ? $"+{boostSum}" : $"{boostSum}", BattleHudStatusTone.Boost);
        return (null, BattleHudStatusTone.None);
    }
}
