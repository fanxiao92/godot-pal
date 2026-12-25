using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

namespace Pal.Game.Tests.E2E;

// A planned checkpoint exists before its first input. A failed walk or missing capture therefore
// cannot silently reduce the denominator. No inventory, party or save state is injected.
internal sealed record UiCheckpoint(string Id, string Label, string Mode, int? Selection = null)
{
    public string? Actual { get; set; }
    public int? ActualSelection { get; set; }
    public int? ObjectId { get; set; }
    public int? RowCount { get; set; }
    public int? SceneId { get; set; }
    public string? Sha256 { get; set; }
    public string? ContentIdentity { get; set; }
    public string? GoldenSha256 { get; set; }
    public double? DiffPercent { get; set; }
    public Dictionary<string, double> RegionDiff { get; } = new();
    public List<string> Errors { get; } = new();
    public List<string> RejectedStatusFindings { get; } = new();
}

internal sealed class UiQaPlan
{
    public const string Scenario = "ui-qa";
    private readonly List<UiCheckpoint> checks = new();
    private readonly List<YamlScenarioStep> steps;
    private readonly string panel;
    private readonly string output;

    public UiQaPlan(YamlScenarioSession session, string panel, string scenarioDirectory, string output)
    {
        steps = session.Steps;
        this.panel = panel;
        this.output = output;
        if (Includes("title"))
        {
            session.TitleMenu = true;
            var opening = steps.ToArray();
            steps.Clear();
            VisitTitle();
            if (panel != "title")
            {
                Tap("Escape", "Up");
                AssertState("title.phase == MainMenu && title.selectedOption == NewGame");
                Tap("Enter");
                steps.Add(new() { Action = "skip_cutscene", Condition = "title.phase == Playing && world.sceneId == 1", TimeoutMs = 25000 });
                steps.AddRange(opening);
            }
        }
        if (panel != "title") VisitInnMenus();
        if (Includes("shop") || Includes("equip") || Includes("items")) VisitShop(scenarioDirectory);
        if (checks.Count == 0) throw new InvalidDataException("Unknown UI panel.");
        Persist();
    }

    private void VisitTitle()
    {
        steps.Add(new() { Action = "wait", Condition = "updates >= 1 && title.phase == IntroLogo", TimeoutMs = 25000 });
        Tap("Enter");
        AssertState("title.phase == IntroTitleSplash");
        Tap("Enter");
        Frame("UI-TITLE-001", "标题 · 新游戏", "TitleMain", 0);
        Tap("Down");
        Frame("UI-TITLE-002", "标题 · 读取进度", "TitleMain", 1);
        Tap("Enter");
        for (int i = 1; i <= 5; i++)
        {
            if (i != 1) Tap("Down");
            Frame($"UI-TITLE-{i + 2:000}", $"标题 · 空进度槽 {i}", "LoadSlotSelect", i);
        }
    }

    private void VisitInnMenus()
    {
        Tap("Escape");
        if (Includes("menu"))
        {
            string[] entries = ["状态", "装备", "物品", "仙术", "系统"];
            for (int i = 0; i < entries.Length; i++)
            {
                Frame($"UI-MENU-{i + 1:000}", $"主菜单 · {entries[i]}", "MainMenu", i);
                Tap("Down");
            }
            AssertState("menu.mode == MainMenu");
        }
        if (Includes("status"))
        {
            Tap("Enter");
            Frame("UI-STATUS-001", "新游戏 · 姓名、头像、属性和装备槽", "Status", 0);
            Tap("Escape", "Escape");
        }
        if (Includes("equip"))
        {
            Tap("Down", "Enter");
            Frame("UI-EQUIP-001", "新游戏 · 空装备网格", "EquipItems", 0);
            Tap("Escape", "Up");
        }
        if (Includes("system") || Includes("slots")) VisitSystem();
        if (Includes("items"))
        {
            Tap("Down", "Down", "Enter");
            Frame("UI-ITEMS-001", "新游戏 · 空物品网格", "Items", 0);
            Tap("Escape", "Escape", "Up", "Up");
        }
        if (Includes("magic"))
        {
            Tap("Up", "Up", "Enter");
            Frame("UI-MAGIC-001", "仙术 · 单人初始列表", "MagicList");
        }
        Tap("Escape");
        AssertState("menu.mode == Closed && ui.menuViewVisible == false");
    }

    private void VisitSystem()
    {
        Tap("Up", "Enter");
        string[] labels = ["存档", "读档", "音乐", "音效", "总音量", "音乐音量", "音效音量", "返回标题", "退出游戏", "移动模式"];
        for (int i = 0; i < labels.Length; i++)
        {
            if (Includes("system")) Frame($"UI-SYSTEM-{i + 1:000}", $"系统 · {labels[i]}", "SystemItems", i);
            if (i < 2 && Includes("slots"))
            {
                Tap("Enter");
                string intent = i == 0 ? "Save" : "Load";
                AssertState($"menu.mode == SystemMenu && menu.systemIntent == {intent}");
                for (int slot = 1; slot <= 5; slot++)
                {
                    Frame($"UI-{intent.ToUpperInvariant()}-{slot:000}", $"{labels[i]} · 光标在槽 {slot}", "SystemMenu", slot);
                    Tap("Down");
                }
                AssertState("menu.selectedSaveSlot == 1");
                Tap("Escape");
            }
            Tap("Down");
        }
        Tap("Escape", "Down");
    }

    private bool Includes(string name) => panel == "all" || panel == name;

    private void Tap(params string[] keys)
    {
        foreach (string key in keys) steps.Add(new() { Action = "key_tap", Key = key });
    }

    private void AssertState(string condition) => steps.Add(new() { Action = "assert", Assertions = [condition] });

    private void Frame(string id, string label, string mode, int? selected = null)
    {
        if (checks.Any(c => c.Id == id)) throw new InvalidDataException($"Duplicate UI checkpoint: {id}");
        checks.Add(new(id, label, mode, selected));
        steps.Add(new() { Action = "capture", Name = id, ExpectedGoal = label, SettleFrames = 2 });
    }

    private void VisitShop(string scenarioDirectory)
    {
        // Reuse the canonical inn quests and walk to the smith, not its save/export/load relay.
        var chapter = YamlScenarioDocument.Parse(File.ReadAllText(Path.Combine(scenarioDirectory, "c1-yuhang-s0-s2.yaml")));
        var inn = chapter.Phases.Single(p => p.Name == "S0").Steps;
        var town = chapter.Phases.Single(p => p.Name == "S1").Steps;
        int start = inn.FindIndex(s => s.Name == "s0-04-scene2-inn-2f");
        int end = inn.FindIndex(s => s.Name == "s0-06-scene4-taoist-and-aunt-ready");
        int exit = town.FindIndex(s => s.Action == "walk_to");
        int shop = town.FindIndex(s => s.Name == "s1-02-shop-open");
        if (start < 0 || end <= start || exit < 0 || shop <= exit)
            throw new InvalidDataException("UI visit lost a chapter checkpoint. Review the Yuhang route.");
        foreach (var step in inn[(start + 1)..end].Concat(town[exit..shop]))
        {
            if (step.Action == "capture") continue;
            if (step.Action is not ("wait" or "walk_to" or "advance_dialogue" or "menu_use_item" or "assert"))
                throw new InvalidDataException($"Review new action on the UI visit: {step.Action}");
            if (step.Action == "menu_use_item" && step.ObjectId == 272 && Includes("items"))
            {
                steps.Add(new() { Action = "ui_select_item", ObjectId = 272 });
                Frame("UI-ITEMS-002", "客栈 · 使用前选中剧情道具", "Items", 0);
                Tap("Escape");
                if (panel == "items") return;
            }
            steps.Add(step);
        }
        if (Includes("items") && !checks.Any(c => c.Id == "UI-ITEMS-002"))
            throw new InvalidDataException("Missing inn quest item on the UI route.");
        AssertState("shop.mode == BuyList && ui.shopViewVisible == true");
        if (Includes("shop"))
        {
            Frame("UI-SHOP-001", "武器店 · 商品与余额", "BuyList", 0);
            Tap("Enter");
            Frame("UI-SHOP-002", "购买确认 · 默认否", "BuyConfirm", 0);
            Tap("Down");
            Frame("UI-SHOP-003", "购买确认 · 是", "BuyConfirm", 1);
            Tap("Escape");
            Frame("UI-SHOP-004", "取消后返回商品列表", "BuyList", 0);
            Tap("Down");
            Frame("UI-SHOP-005", "第二件商品 · 切换预览与持有量", "BuyList", 1);
            Tap("Up");
        }
        if (Includes("equip"))
        {
            steps.Add(new() { Action = "shop_interact", ShopAction = "buy", ItemIndex = 0, TimeoutMs = 20000 });
            AssertState("shop.active == false && party.inventorySlots >= 1");
            steps.Add(new() { Action = "ui_open_equipment" });
            Frame("UI-EQUIP-002", "购入装备 · 库存行", "EquipItems", 0);
            Tap("Enter");
            Frame("UI-EQUIP-003", "角色选择 · 物品预览及现有装备", "EquipRoles", 0);
            Tap("Escape", "Escape", "Escape");
            AssertState("menu.mode == Closed && ui.menuViewVisible == false");
        }
        else steps.Add(new() { Action = "shop_interact", ShopAction = "close" });
    }

    public void Observe(Main main, ProbeSnapshot snap, Image image, FrameComparisonResult result, string goldenDir)
    {
        var check = checks.Single(c => c.Id == result.FrameName);
        if (check.Sha256 != null) throw new InvalidDataException("UI checkpoint captured twice.");
        check.Sha256 = result.ActualSha256;
        check.ContentIdentity = main.SaveContentIdentity;
        check.SceneId = snap.WorldSceneId;
        UiQaAudit.Inspect(check, main, snap, image);
        UiQaAudit.Compare(check, image, output, goldenDir);
        Persist();
    }

    private void Persist() => File.WriteAllText(Path.Combine(output, "ui-observations.json"),
        JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true }));
}
