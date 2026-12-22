using System;
using System.Collections.Generic;
using System.Linq;
using Pal.Core.Battle;
using Xunit;

namespace Pal.Core.UnitTests.Battle;

public sealed class BattleHudLayoutTests
{
    private static BattleHudPlayerInput MakePlayer(
        int index,
        int roleId,
        string name,
        int hp,
        int maxHp,
        int mp,
        int maxMp,
        bool isSelecting = false,
        bool isDefending = false,
        bool isSilenced = false,
        bool isPoisoned = false,
        int boostSum = 0,
        params BattleStatus[] statuses) =>
        new(index, roleId, name, hp, maxHp, mp, maxMp, isSelecting, isDefending, isSilenced, isPoisoned, boostSum, statuses);

    private static void AssertNoOverlapsAndInBounds(BattleHudLayoutSnapshot layout)
    {
        var screen = new HudRect(0, 0, BattleHudLayout.ScreenWidth, BattleHudLayout.ScreenHeight);
        Assert.Equal(screen, layout.ScreenBounds);

        // 1. All quadrants in bounds and pairwise disjoint
        if (layout.CommandMenuVisible)
        {
            Assert.Equal(4, layout.Quadrants.Count);
            Assert.True(screen.Contains(layout.CommandMenuBounds), $"CommandMenuBounds {layout.CommandMenuBounds} out of screen.");
            for (int i = 0; i < layout.Quadrants.Count; i++)
            {
                var qi = layout.Quadrants[i];
                Assert.True(screen.Contains(qi.Bounds), $"Quadrant {qi.Command} out of screen: {qi.Bounds}");
                Assert.True(layout.CommandMenuBounds.Contains(qi.Bounds), $"Quadrant {qi.Command} outside CommandMenuBounds.");
                for (int j = i + 1; j < layout.Quadrants.Count; j++)
                    Assert.False(qi.Bounds.Intersects(layout.Quadrants[j].Bounds),
                        $"Quadrants {qi.Command} and {layout.Quadrants[j].Command} overlap.");
            }
        }

        // 2. All status boxes in bounds, pairwise disjoint, disjoint from command menu, internal regions disjoint & fitted
        for (int i = 0; i < layout.StatusBoxes.Count; i++)
        {
            var box = layout.StatusBoxes[i];
            Assert.True(screen.Contains(box.BoxBounds), $"StatusBox[{i}] out of screen: {box.BoxBounds}");
            if (layout.CommandMenuVisible)
                Assert.False(box.BoxBounds.Intersects(layout.CommandMenuBounds),
                    $"StatusBox[{i}] {box.BoxBounds} overlaps CommandMenuBounds {layout.CommandMenuBounds}.");

            for (int j = i + 1; j < layout.StatusBoxes.Count; j++)
                Assert.False(box.BoxBounds.Intersects(layout.StatusBoxes[j].BoxBounds),
                    $"StatusBox[{i}] and StatusBox[{j}] overlap.");

            // Internal regions inside BoxBounds and disjoint
            Assert.True(box.BoxBounds.Contains(box.PortraitBounds), $"Portrait outside BoxBounds for slot {i}");
            Assert.True(box.BoxBounds.Contains(box.HpTextBounds), $"HpText outside BoxBounds for slot {i}");
            Assert.True(box.BoxBounds.Contains(box.HpBarBounds), $"HpBar outside BoxBounds for slot {i}");
            Assert.True(box.BoxBounds.Contains(box.MpTextBounds), $"MpText outside BoxBounds for slot {i}");
            Assert.True(box.BoxBounds.Contains(box.MpBarBounds), $"MpBar outside BoxBounds for slot {i}");
            Assert.True(box.BoxBounds.Contains(box.StatusBadgeBounds), $"StatusBadge outside BoxBounds for slot {i}");

            var innerRects = new[] { box.PortraitBounds, box.HpTextBounds, box.HpBarBounds, box.MpTextBounds, box.MpBarBounds, box.StatusBadgeBounds };
            for (int a = 0; a < innerRects.Length; a++)
                for (int b = a + 1; b < innerRects.Length; b++)
                    Assert.False(innerRects[a].Intersects(innerRects[b]),
                        $"Internal rects {a} and {b} overlap inside StatusBox[{i}].");

            // Compact pixel HP/MP text fits strictly inside allocated bounds
            int hpWidth = BattleHudLayout.MeasureCompactPixelWidth(box.HpText);
            int mpWidth = BattleHudLayout.MeasureCompactPixelWidth(box.MpText);
            Assert.True(hpWidth <= box.HpTextBounds.Width,
                $"HpText '{box.HpText}' width {hpWidth}px overflows HpTextBounds width {box.HpTextBounds.Width}px.");
            Assert.True(mpWidth <= box.MpTextBounds.Width,
                $"MpText '{box.MpText}' width {mpWidth}px overflows MpTextBounds width {box.MpTextBounds.Width}px.");
        }

        // 3. Banners in bounds and disjoint from command menu and status boxes
        if (layout.SubmenuBanner is { } sub)
        {
            Assert.True(screen.Contains(sub.Bounds), $"SubmenuBanner out of screen: {sub.Bounds}");
            Assert.True(sub.Bounds.Contains(sub.TextBounds), "SubmenuBanner TextBounds outside Bounds.");
            if (layout.CommandMenuVisible)
                Assert.False(sub.Bounds.Intersects(layout.CommandMenuBounds), "SubmenuBanner overlaps CommandMenuBounds.");
            foreach (var box in layout.StatusBoxes)
                Assert.False(sub.Bounds.Intersects(box.BoxBounds), "SubmenuBanner overlaps StatusBox.");
        }

        if (layout.FeedbackBanner is { } fb)
        {
            Assert.True(screen.Contains(fb.Bounds), $"FeedbackBanner out of screen: {fb.Bounds}");
            foreach (var box in layout.StatusBoxes)
                Assert.False(fb.Bounds.Intersects(box.BoxBounds), "FeedbackBanner overlaps StatusBox.");
        }

        if (layout.SettlementBanner is { } settle)
        {
            Assert.True(screen.Contains(settle.Bounds), $"SettlementBanner out of screen: {settle.Bounds}");
            foreach (var box in layout.StatusBoxes)
                Assert.False(settle.Bounds.Intersects(box.BoxBounds), "SettlementBanner overlaps StatusBox.");
        }
    }

    [Fact]
    public void Diamond_reserves_right_for_cooperative_magic_and_highlights_bottom_for_items()
    {
        var players = new[] { MakePlayer(0, 0, "A", 100, 100, 20, 20, isSelecting: true) };
        var layout = BattleHudLayout.Compute(new BattleHudInput(
            BattleHudMode.ItemMenu, players, 0, BattleHudCommand.Item, false, "Herb", null, null));

        Assert.Equal(BattleHudCommand.Attack, layout.Quadrants.MinBy(q => q.Bounds.Y)!.Command);
        Assert.Equal(BattleHudCommand.Magic, layout.Quadrants.MinBy(q => q.Bounds.X)!.Command);
        Assert.Equal(BattleHudCommand.CooperativeMagic, layout.Quadrants.MaxBy(q => q.Bounds.X)!.Command);
        var bottom = layout.Quadrants.MaxBy(q => q.Bounds.Y)!;
        Assert.Equal(BattleHudCommand.Misc, bottom.Command);
        Assert.Equal(bottom, Assert.Single(layout.Quadrants, q => q.IsHighlighted));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)] // L4-F02 Team 19 regression case (2 party members)
    [InlineData(3)] // Max 3 party members
    public void Multi_party_formations_have_zero_overlap_and_never_concat_enemy_hp(int partyCount)
    {
        var names = new[] { "李逍遥", "赵灵儿", "林月如" };
        var players = Enumerable.Range(0, partyCount)
            .Select(i => MakePlayer(i, i, names[i], hp: 173 + i * 30, maxHp: 240 + i * 20, mp: 85 + i * 15, maxMp: 120 + i * 10, isSelecting: i == 0))
            .ToArray();

        var input = new BattleHudInput(
            BattleHudMode.AttackMenu,
            players,
            SelectingPlayerIndex: 0,
            ActiveCommand: BattleHudCommand.Attack,
            AutoBattle: false,
            SubmenuText: null,
            FeedbackText: null,
            SettlementText: null);

        var layout = BattleHudLayout.Compute(input);

        Assert.True(layout.CommandMenuVisible);
        Assert.Equal(partyCount, layout.StatusBoxes.Count);
        AssertNoOverlapsAndInBounds(layout);

        // Verify each status box carries only its own party member's HP/MP (never enemy HP)
        for (int i = 0; i < partyCount; i++)
        {
            var box = layout.StatusBoxes[i];
            Assert.Equal($"{players[i].Hp}/{players[i].MaxHp}", box.HpText);
            Assert.Equal($"{players[i].Mp}/{players[i].MaxMp}", box.MpText);
            Assert.Equal(names[i][..1], box.PortraitInitial);
            Assert.Equal(i == 0, box.IsSelecting);
        }

        // Attack quadrant highlighted in AttackMenu
        Assert.Single(layout.Quadrants, q => q.Command == BattleHudCommand.Attack && q.IsHighlighted);
    }

    [Fact]
    public void Four_digit_max_hp_and_mp_fit_strictly_inside_status_box_without_overflow()
    {
        var players = new[]
        {
            MakePlayer(0, 0, "李逍遥", 9999, 9999, 9999, 9999, isSelecting: true, isDefending: true),
            MakePlayer(1, 1, "赵灵儿", 0, 9999, 0, 9999, isPoisoned: true),
            MakePlayer(2, 2, "林月如", 1234, 5678, 4321, 8765, boostSum: 45, statuses: BattleStatus.Silence),
        };

        var input = new BattleHudInput(
            BattleHudMode.MagicMenu,
            players,
            SelectingPlayerIndex: 0,
            ActiveCommand: BattleHudCommand.Magic,
            AutoBattle: false,
            SubmenuText: "仙术:天剑",
            FeedbackText: null,
            SettlementText: null);

        var layout = BattleHudLayout.Compute(input);

        Assert.Equal(3, layout.StatusBoxes.Count);
        AssertNoOverlapsAndInBounds(layout);
        Assert.Equal("9999/9999", layout.StatusBoxes[0].HpText);
        Assert.Equal("9999/9999", layout.StatusBoxes[0].MpText);
        Assert.True(layout.StatusBoxes[0].IsDefending);
        Assert.Equal(BattleHudStatusTone.Defend, layout.StatusBoxes[0].StatusTone);
        Assert.True(layout.StatusBoxes[1].IsDead);
        Assert.Equal(BattleHudStatusTone.Dead, layout.StatusBoxes[1].StatusTone);
        Assert.True(layout.StatusBoxes[1].IsPoisoned);
        Assert.Equal(BattleHudStatusTone.Status, layout.StatusBoxes[2].StatusTone);
        Assert.NotNull(layout.SubmenuBanner);
        Assert.Equal("仙术:天剑", layout.SubmenuBanner!.Text);
        Assert.Single(layout.Quadrants, q => q.Command == BattleHudCommand.Magic && q.IsHighlighted);
    }

    [Fact]
    public void Silenced_selecting_member_disables_magic_quadrant_and_feedback_hides_command_menu()
    {
        var players = new[]
        {
            MakePlayer(0, 0, "李逍遥", 150, 200, 60, 80, isSelecting: true, isSilenced: true, statuses: BattleStatus.Silence),
        };

        var menuLayout = BattleHudLayout.Compute(new BattleHudInput(
            BattleHudMode.AttackMenu, players, SelectingPlayerIndex: 0,
            ActiveCommand: BattleHudCommand.Attack, AutoBattle: false, null, null, null));

        var magicQuad = menuLayout.Quadrants.Single(q => q.Command == BattleHudCommand.Magic);
        Assert.False(magicQuad.IsEnabled);
        AssertNoOverlapsAndInBounds(menuLayout);

        var feedbackLayout = BattleHudLayout.Compute(new BattleHudInput(
            BattleHudMode.Feedback, players, SelectingPlayerIndex: null,
            ActiveCommand: BattleHudCommand.Attack, AutoBattle: false, null, FeedbackText: "会心", SettlementText: null));

        Assert.False(feedbackLayout.CommandMenuVisible);
        Assert.NotNull(feedbackLayout.FeedbackBanner);
        Assert.Equal("会心", feedbackLayout.FeedbackBanner!.Text);
        AssertNoOverlapsAndInBounds(feedbackLayout);
    }

    [Fact]
    public void Cooperative_quadrant_supports_three_states_and_falls_back_when_unavailable()
    {
        var players = new[]
        {
            MakePlayer(0, 0, "李逍遥", 150, 200, 60, 80, isSelecting: true),
            MakePlayer(1, 1, "赵灵儿", 150, 200, 60, 80),
        };

        var disabledLayout = BattleHudLayout.Compute(new BattleHudInput(
            BattleHudMode.AttackMenu, players, SelectingPlayerIndex: 0,
            ActiveCommand: BattleHudCommand.CooperativeMagic, AutoBattle: false, null, null, null)
        {
            CooperativeMagicAvailable = false,
        });

        var coopDisabled = disabledLayout.Quadrants.Single(q => q.Command == BattleHudCommand.CooperativeMagic);
        Assert.False(coopDisabled.IsEnabled);
        Assert.False(coopDisabled.IsHighlighted);
        Assert.Equal(BattleHudQuadrantState.Disabled, coopDisabled.State);
        Assert.Equal(BattleHudQuadrantState.Active, disabledLayout.Quadrants.Single(q => q.Command == BattleHudCommand.Attack).State);
        Assert.Equal(BattleHudQuadrantState.Normal, disabledLayout.Quadrants.Single(q => q.Command == BattleHudCommand.Misc).State);

        var activeLayout = BattleHudLayout.Compute(new BattleHudInput(
            BattleHudMode.AttackMenu, players, SelectingPlayerIndex: 0,
            ActiveCommand: BattleHudCommand.CooperativeMagic, AutoBattle: false, null, null, null)
        {
            CooperativeMagicAvailable = true,
        });

        var coopActive = activeLayout.Quadrants.Single(q => q.Command == BattleHudCommand.CooperativeMagic);
        Assert.True(coopActive.IsEnabled);
        Assert.True(coopActive.IsHighlighted);
        Assert.Equal(BattleHudQuadrantState.Active, coopActive.State);
        Assert.Equal(BattleHudQuadrantState.Normal, activeLayout.Quadrants.Single(q => q.Command == BattleHudCommand.Attack).State);
    }
}
