using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using Pal.Game.Rendering;
using Pal.Game.UI;

namespace Pal.Game.Tests.E2E;

internal static class UiQaAudit
{
    // Independent FBP 0 acceptance coordinates. Never derive these from the presenter.
    private static readonly (int X, int Y)[] Slots = [(190, 0), (248, 40), (252, 102), (202, 134), (142, 142), (82, 126)];

    // Wait for an actual post-draw in the first selection colour. Never change a live LUT or mask text.
    internal static bool IsCapturePhase(Main main)
    {
        if (main.WorldTitleMenuOverlay is { Visible: true } title) return title.SelectedBlinkSlot == 0;
        if (main.ShopView is { Visible: true } shop) return shop.SelectedBlinkSlot == 0;
        return main.MenuView is not { Visible: true } menu || menu.SelectedBlinkSlot == 0;
    }

    internal static void Inspect(UiCheckpoint c, Main main, ProbeSnapshot snap, Image image)
    {
        if (c.Mode is "TitleMain" or "LoadSlotSelect")
        {
            c.Actual = snap.TitlePhase == "MainMenu" ? "TitleMain" : snap.TitlePhase;
            var title = main.WorldTitleMenuOverlay;
            if (c.Mode != c.Actual || !snap.UiTitleOverlayVisible || title == null)
            {
                c.Errors.Add("标题菜单未显示或阶段不符");
                return;
            }
            bool slots = c.Mode == "LoadSlotSelect";
            int selected = slots ? title.SelectedLoadSlot - 1 : (int)title.SelectedMainOption;
            Selection(c, slots ? selected + 1 : selected);
            if (title.IsLoadSlotMenuVisible != slots || title.IsMainMenuVisible == slots || !snap.TitleHasMainMenuFbp ||
                title.ActiveBoxPlans.Count != (slots ? 5 : 0) || title.HasLoadError || title.LoadSlotOccupied.Any(x => x))
                c.Errors.Add("标题背景、空槽或选择框不符");
            Rows(c, title.TextBuffer, slots ? 5 : 2, selected, slots ? 207 : 128, slots ? 16 : 95,
                slots ? 38 : 18, 80, slots ? (byte)0x1F : PalMenuView.NormalTextPaletteIndex);
            return;
        }
        bool shop = c.Mode is "BuyList" or "BuyConfirm";
        c.Actual = shop ? snap.ShopMode : snap.MenuMode;
        if (c.Actual != c.Mode || (shop ? !snap.UiShopViewVisible : !snap.UiMenuViewVisible))
        {
            c.Errors.Add($"应显示 {c.Mode}，当前 {c.Actual ?? "无"}，请核对面板可见性");
            return;
        }
        if (shop)
        {
            var view = main.ShopView!;
            var session = main.Shop!;
            bool confirm = c.Mode == "BuyConfirm";
            Selection(c, confirm ? session.ConfirmIndex : session.SelectedBuyItem);
            int row = Math.Min(4, session.SelectedBuyItem);
            Ink(c, view.TextBuffer, 120, 16 + 16 * row, 192, "商品选中行", PalMenuView.HighlightTextPaletteIndex);
            Ink(c, view.TextBuffer, 14, 100, 36, "余额");
            Ink(c, view.TextBuffer, 14, 134, 36, "持有数量");
            var products = session.BuyRowsView();
            var item = products[session.SelectedBuyItem];
            c.ObjectId = item.ObjectId;
            c.RowCount = products.Count;
            if (session.SelectedBuyItem == 0 && item.ObjectId != 167) c.Errors.Add("武器店首件商品不符");
            if (item.Bitmap > 0 && view.PresentedItemBitmap?.ObjectId != item.ObjectId) c.Errors.Add("预览与选中商品不符");
            if (!view.HasItemPreviewBox70 || view.RenderedNumberDigitCount == 0 || view.RenderedCursorFrame == null)
                c.Errors.Add("缺少预览框、数字或光标");
            if (view.ConfirmBoxCount != (confirm ? 2 : 0)) c.Errors.Add("买入确认框数量不符");
            if (confirm)
                for (int i = 0; i < 2; i++)
                    Ink(c, view.TextBuffer, 104 + i * 74, 122, 40, i == 0 ? "否" : "是",
                        i == session.ConfirmIndex ? PalMenuView.HighlightTextPaletteIndex : PalMenuView.NormalTextPaletteIndex);
            return;
        }

        var menu = main.Menu!;
        var mv = main.MenuView!;
        var text = mv.TextBuffer;
        switch (c.Mode)
        {
            case "MainMenu":
                Selection(c, menu.SelectedEntry);
                if (menu.Entries.Count != 5 || mv.RenderedCursorFrame == null || mv.ActiveBoxPlans.Count != 2 ||
                    mv.RenderedNumberDigitCount == 0 || !mv.ActiveBoxPlans.Any(p => p.BodyRect.Position == Vector2I.Zero))
                    c.Errors.Add("主菜单框、金额、光标或五项入口不完整");
                Ink(c, text, 10, 10, 34, "金钱", 0);
                Rows(c, text, 5, menu.SelectedEntry, 20, 48, 18, 54);
                break;
            case "SystemItems":
                Selection(c, menu.SelectedSystemItem);
                if (mv.SystemItemLines.Count != 10 || mv.RenderedCursorFrame != PalUiSpriteSheet.CursorActive || mv.ActiveBoxPlans.Count != 1
                    || !new Rect2I(0, 0, 320, 200).Encloses(mv.ActiveBoxPlans[0].TotalRect))
                    c.Errors.Add("系统菜单未完整展示十个选项、光标或菜单框");
                Rows(c, text, 10, menu.SelectedSystemItem, 68, 12, 17, 200);
                break;
            case "SystemMenu":
                Selection(c, menu.SelectedSaveSlot);
                if (mv.ActiveBoxPlans.Count != 5 || mv.RenderedCursorFrame == null || mv.RenderedNumberDigitCount < 5 ||
                    snap.MenuSystemIntent != (c.Id.StartsWith("UI-SAVE-", StringComparison.Ordinal) ? "Save" : "Load"))
                    c.Errors.Add("槽位框、光标、次数或存读档意图不符");
                if (mv.SystemItemLines.Count != 5 || mv.SystemItemLines.Any(s => !s.Any(ch => ch is >= '\u4e00' and <= '\u9fff')))
                    c.Errors.Add("进度槽中文名称不完整");
                Rows(c, text, 5, menu.SelectedSaveSlot - 1, 122, 16, 34, 80);
                break;
            case "Items":
                var items = menu.ItemsView();
                Inventory(c, mv, menu.SelectedEquipItem, items.Select(r => (r.ObjectId, r.Enabled)).ToArray(),
                    c.Id == "UI-ITEMS-001" ? null : 272);
                break;
            case "MagicList":
                var magic = menu.MagicListView();
                c.RowCount = magic.Count;
                c.ObjectId = menu.SelectedMagic;
                if (magic.Count != 1 || menu.SelectedMagic != 296 || magic[0].ObjectId != menu.SelectedMagic ||
                    mv.ActiveBoxPlans.Count != 2 || mv.RenderedNumberDigitCount < 2 ||
                    mv.RenderedCursorFrame != (magic[0].Enabled ? PalUiSpriteSheet.CursorActive : PalUiSpriteSheet.CursorInactive))
                    c.Errors.Add("初始仙术、真气框或光标不符");
                if (magic.Count > 0)
                    Ink(c, text, 35, 54, 84, "仙术首项", magic[0].Enabled ? PalMenuView.HighlightTextPaletteIndex : (byte)0x1C);
                break;
            case "Status":
                var status = menu.StatusView();
                Selection(c, menu.StatusMemberIndex);
                if (mv.ActiveFullscreenFbpId != 0 || mv.RenderedPortraitCount != 1 ||
                    mv.RenderedPortraitId != main.RoleLiveState!.Roles[status.RoleId].Avatar)
                    c.Errors.Add("状态底图或角色头像编号不符");
                Ink(c, text, 110, 8, 78, "姓名", 0x2C);
                Ink(c, text, 244, 8, 34, "金钱", PalMenuView.NormalTextPaletteIndex);
                foreach (int y in new[] { 6, 32, 54, 76, 98, 118, 138, 158, 178 })
                    Ink(c, text, 6, y, 34, $"属性 y={y}", PalMenuView.NormalTextPaletteIndex);
                int[] parts = status.Equipment.Select(g => g.Part).ToArray();
                if (mv.RenderedBallBitmapCount != parts.Length) c.Errors.Add("装备数与图标数不符");
                foreach (int part in parts)
                {
                    var (x, y) = Slots[part];
                    Ink(c, text, x + 5, y + 38, 42, $"装备名称 {part}", 0xBE);
                }
                c.Errors.AddRange(StatusPixels(image, parts));
                string bad = OS.GetEnvironment("PAL_UI_QA_REJECT_STATUS");
                if (c.Id == "UI-STATUS-001" && !string.IsNullOrWhiteSpace(bad))
                {
                    var rejected = Load(bad);
                    c.RejectedStatusFindings.AddRange(StatusPixels(rejected, parts));
                    if (c.RejectedStatusFindings.Count == 0) c.Errors.Add("已知错图未被检出");
                }
                break;
            case "EquipItems":
                Inventory(c, mv, menu.SelectedEquipItem, menu.EquipItemsView().Select(r => (r.ObjectId, r.Enabled)).ToArray(),
                    c.Id == "UI-EQUIP-001" ? null : 167);
                break;
            case "EquipRoles":
                Selection(c, menu.SelectedEquipRole);
                var gear = menu.EquipRolesView();
                c.ObjectId = gear.ObjectId;
                var role = gear.Roles[menu.SelectedEquipRole];
                if (mv.ActiveFullscreenFbpId != 1 || mv.ActiveBoxPlans.Count != 1 || mv.RenderedBallBitmapCount != 1 ||
                    mv.HasItemPreviewBox70 || gear.ObjectId != 167 || gear.Amount != 1 || mv.RenderedNumberDigitCount < 6 ||
                    mv.RenderedCursorFrame != (role.Eligible ? PalUiSpriteSheet.CursorActive : PalUiSpriteSheet.CursorInactive))
                    c.Errors.Add("装备预览、角色框、属性或购入物品不符");
                Ink(c, text, 5, 70, 80, "装备标题", 0x2C);
                Ink(c, text, 15, 108, 64, "装备角色", role.Eligible ? PalMenuView.HighlightTextPaletteIndex : (byte)0x1C);
                for (int i = 0; i < role.GearBySlot.Count; i++)
                    if (role.GearBySlot[i].Length > 0) Ink(c, text, 130, 11 + i * 22, 90, $"当前装备 {i}", PalMenuView.NormalTextPaletteIndex);
                break;
            default: throw new InvalidDataException($"No layout contract for {c.Mode}");
        }
    }

    // This route visits the empty bag, then a single quest item or a single purchase.
    // A populated grid has its own preview box; FBP 1 and the empty grid do not.
    private static void Inventory(UiCheckpoint c, PalMenuView view, int cursor, (int Id, bool Enabled)[] rows, int? expected)
    {
        c.RowCount = rows.Length;
        Selection(c, cursor);
        if (view.ActiveBoxPlans.Count != 1 || view.ActiveBoxPlans[0].BodyRect.Position != new Vector2I(2, 0))
            c.Errors.Add("背包网格框缺失或错位");
        if (expected == null)
        {
            if (rows.Length != 0 || view.RenderedCursorFrame != null || view.PresentedItemBitmap != null ||
                view.HasItemPreviewBox70 || view.RenderedBallBitmapCount != 0 || view.RenderedNumberDigitCount != 0)
                c.Errors.Add("空库存残留物品、光标、数量或预览框");
            return;
        }
        if (cursor >= 0 && cursor < rows.Length) c.ObjectId = rows[cursor].Id;
        if (rows.Length != 1 || c.ObjectId != expected || !rows[0].Enabled || !view.HasItemPreviewBox70 ||
            view.RenderedCursorFrame != PalUiSpriteSheet.CursorActive || view.RenderedNumberDigitCount == 0 ||
            view.PresentedItemBitmap?.ObjectId != expected || view.RenderedBallBitmapCount != 1)
            c.Errors.Add($"背包首项、数量、光标或预览与物品 {expected} 不符");
        Ink(c, view.TextBuffer, 15, 12, 80, "背包首项", PalMenuView.HighlightTextPaletteIndex);
    }

    private static void Rows(UiCheckpoint c, PalIndexedTextBuffer text, int count, int selected, int x, int y, int pitch,
        int width, byte normal = PalMenuView.NormalTextPaletteIndex)
    {
        c.RowCount ??= count;
        if (selected < 0 || selected >= count) c.Errors.Add("光标不在可见行内");
        for (int i = 0; i < count; i++)
            Ink(c, text, x, y + pitch * i, width, $"第 {i + 1} 行", i == selected ? PalMenuView.HighlightTextPaletteIndex : normal);
    }

    private static void Selection(UiCheckpoint c, int actual)
    {
        c.ActualSelection = actual;
        if (actual != c.Selection) c.Errors.Add($"选中项应为 {c.Selection}，实际 {actual}");
    }

    private static void Ink(UiCheckpoint c, PalIndexedTextBuffer text, int x, int y, int w, string label, byte? color = null)
    {
        for (int py = y; py < y + 16; py++)
        for (int px = x; px < x + w; px++)
        {
            var pixel = text.GetPixel(px, py);
            if (pixel.Alpha != 0 && (color == null ? pixel.Index != 0 : pixel.Index == color)) return;
        }
        c.Errors.Add($"{label}：区域 ({x},{y},{w},16) 缺少预期字色");
    }

    // Independent GPU checks for this fixed day-palette new-game scene. A nonblack frame
    // or a populated CPU text buffer alone does not prove the portrait and gear reached it.
    internal static List<string> StatusPixels(Image image, int[] parts)
    {
        var issues = new List<string>();
        int Bright(int x, int y, int w, int h)
        {
            int n = 0;
            for (int j = y; j < y + h; j++)
            for (int i = x; i < x + w; i++)
            {
                var p = image.GetPixel(i, j);
                if (Math.Max(p.R, Math.Max(p.G, p.B)) > 175f / 255) n++;
            }
            return n;
        }
        if (Bright(110, 8, 64, 16) < 100) issues.Add("GPU：姓名未出现在头像上方");
        if (Bright(110, 30, 78, 91) < 500) issues.Add("GPU：头像区为空或错位");
        if (Bright(60, 35, 6, 8) < 5) issues.Add("GPU：等级数值错位");
        foreach (int part in parts)
        {
            var (x, y) = Slots[part];
            var fill = image.GetPixel(x + 1, y + 1);
            int ink = 0;
            for (int j = y; j < y + 37; j++)
            for (int i = x + 1; i < x + 47; i++)
                if (image.GetPixel(i, j) != fill) ink++;
            if (ink < 40 || Bright(x, y + 38, 48, 16) < 12) issues.Add($"GPU：槽 {part} 图标或名称缺失");
        }
        return issues;
    }

    private static Image Load(string path)
    {
        var image = new Image();
        if (image.Load(path) == Error.Ok && image.GetWidth() == 320 && image.GetHeight() == 200) return image;
        throw new InvalidDataException("Expected a readable 320x200 review image.");
    }

    internal static void Compare(UiCheckpoint c, Image actual, string output, string goldenDir)
    {
        // An image alone is not approval. This separate read-only per-case receipt also binds
        // the language, schema version and content identity, independently of cache location.
        string root = Path.Combine(goldenDir, UiQaPlan.Scenario);
        string receipt = Path.Combine(root, c.Id + ".approved.json");
        if (!File.Exists(receipt)) return;
        var pin = JsonSerializer.Deserialize<Approval>(File.ReadAllText(receipt));
        string source = Path.Combine(root, c.Id + ".png");
        if (pin == null || pin.Version != 1 || pin.Id != c.Id || pin.Language != "zh-Hans" ||
            string.IsNullOrEmpty(c.ContentIdentity) || pin.ContentIdentity != c.ContentIdentity ||
            !File.Exists(source) || pin.Sha256 != GoldenComparator.Sha256File(source))
        {
            c.Errors.Add("基准批准记录与图片、语言或资源版本不匹配");
            return;
        }
        string local = Directory.CreateDirectory(Path.Combine(output, "review")).FullName;
        string copy = Path.Combine(local, c.Id + "-baseline.png");
        File.Copy(source, copy, overwrite: false);
        if (GoldenComparator.Sha256File(copy) != pin.Sha256) throw new IOException("Baseline changed during comparison.");
        c.GoldenSha256 = pin.Sha256;
        var baseline = Load(copy);
        var (percent, delta) = GoldenComparator.ComputeDiff(actual, baseline);
        c.DiffPercent = percent;
        if (percent > 0 && delta.SavePng(Path.Combine(local, c.Id + "-diff.png")) != Error.Ok)
            throw new IOException("Cannot save UI diff.");
        if (percent > 1) c.Errors.Add("整帧差异超过 1%");
        foreach (var (name, area) in Regions(c.Mode))
        {
            double pct = percent == 0 ? 0 : GoldenComparator.ComputeDiff(actual.GetRegion(area), baseline.GetRegion(area)).DiffPercent;
            c.RegionDiff[name] = pct;
            if (pct > 1) c.Errors.Add($"{name}差异 {pct:0.##}%");
        }
    }

    private static IEnumerable<(string Name, Rect2I Rect)> Regions(string mode)
    {
        if (mode == "Status")
        {
            yield return ("头像", new(110, 30, 78, 91));
            yield return ("姓名", new(110, 8, 78, 16));
            yield return ("属性", new(6, 6, 82, 188));
            yield return ("金钱", new(244, 8, 74, 16));
            for (int i = 0; i < Slots.Length; i++) yield return ($"装备 {i}", new(Slots[i].X, Slots[i].Y, 48, 54));
        }
        else if (mode is "BuyList" or "BuyConfirm")
        {
            yield return ("商品图标", new(22, 18, 48, 48));
            yield return ("余额", new(12, 96, 72, 26));
            yield return ("持有量", new(12, 130, 72, 26));
            yield return ("商品行", new(104, 16, 208, 32));
            if (mode == "BuyConfirm") yield return ("确认框", new(92, 118, 134, 26));
        }
        else if (mode == "EquipRoles")
        {
            yield return ("装备预览", new(16, 16, 48, 48));
            yield return ("装备名称", new(5, 70, 80, 16));
            yield return ("角色", new(4, 108, 76, 18));
            yield return ("当前装备", new(130, 11, 90, 126));
            yield return ("五维", new(260, 14, 30, 96));
        }
        else if (mode is "Items" or "EquipItems")
        {
            yield return ("首项", new(15, 12, 96, 18));
            yield return ("说明", new(75, 150, 245, 48));
            yield return ("预览", new(8, 147, 48, 48));
        }
        else if (mode == "MagicList")
        {
            yield return ("仙术首项", new(35, 54, 87, 18));
            yield return ("真气", new(15, 14, 72, 8));
            yield return ("说明", new(102, 0, 218, 48));
        }
        else if (mode == "TitleMain") yield return ("标题选项", new(128, 95, 80, 34));
        else if (mode == "LoadSlotSelect")
            for (int i = 0; i < 5; i++) yield return ($"进度 {i + 1}", new(200, 16 + i * 38, 106, 16));
        else if (mode == "SystemMenu")
            for (int i = 0; i < 5; i++) yield return ($"槽 {i + 1}", new(108, 16 + i * 34, 134, 16));
        else if (mode == "MainMenu")
        {
            yield return ("菜单", new(10, 48, 64, 90));
            yield return ("金钱框", new(0, 0, 94, 32));
        }
        else if (mode == "SystemItems")
            for (int i = 0; i < 10; i++) yield return ($"设置 {i + 1}", new(48, 12 + i * 17, 220, 16));
        else throw new InvalidDataException($"No regions for {mode}");
    }

    private sealed record Approval(int Version, string Id, string Language, string ContentIdentity, string Sha256);
}
