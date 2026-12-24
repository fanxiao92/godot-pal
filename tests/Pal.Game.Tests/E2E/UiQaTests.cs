using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using GdUnit4;
using Godot;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests.E2E;

[TestSuite, RequireGodotRuntime, TestCategory("Smoke")]
public class UiQaTests
{
    [TestCase]
    public void Matrix_is_unique_and_the_real_shop_route_never_imports_saves()
    {
        string dir = Directory.CreateTempSubdirectory("ui-qa-plan-").FullName;
        try
        {
            var scenarios = ProjectSettings.GlobalizePath("res://E2E/Scenarios");
            string yaml = File.ReadAllText(Path.Combine(scenarios, "ui-qa.yaml"));
            var doc = YamlScenarioDocument.Parse(yaml);
            AssertThat(doc.RequireGolden).IsFalse();
            AssertThat(doc.UsePolicyDriver).IsTrue();
            var all = doc.ResolveSessionsForPhase(0).Single();
            _ = new UiQaPlan(all, "all", scenarios, dir);
            var frames = doc.Steps.Where(s => s.Action == "capture").Select(s => s.Name).ToArray();
            AssertThat(frames.Length).IsEqual(44);
            AssertMovementMode(all, expected: true);
            var subset = new System.Collections.Generic.List<string?>();
            foreach (string panel in new[] { "title", "menu", "status", "equip", "shop", "system", "slots", "items", "magic" })
            {
                var session = YamlScenarioDocument.Parse(yaml).ResolveSessionsForPhase(0).Single();
                _ = new UiQaPlan(session, panel, scenarios, dir);
                AssertThat(session.TitleMenu).IsEqual(panel == "title");
                AssertMovementMode(session, expected: panel == "system");
                subset.AddRange(session.Steps.Where(s => s.Action == "capture").Select(s => s.Name));
            }
            AssertThat(frames.Order().SequenceEqual(subset.Order())).IsTrue();
            AssertThat(frames.Distinct().Count()).IsEqual(frames.Length);
            AssertThat(doc.Steps.Any(s => s.Action is "seed_save" or "import_checkpoint" or "export_checkpoint")).IsFalse();
            foreach (var s in doc.Steps)
                foreach (string assertion in s.Assertions) ProbeSnapshot.ValidateExpressionSyntax(assertion);
        }
        finally { Directory.Delete(dir, true); }

        void AssertMovementMode(YamlScenarioSession session, bool expected)
        {
            const string id = "UI-SYSTEM-010";
            const string label = "系统 · 移动模式";
            var captures = session.Steps.Where(s => s.Action == "capture" && s.Name == id).ToArray();
            var checks = JsonSerializer.Deserialize<UiCheckpoint[]>(File.ReadAllText(Path.Combine(dir, "ui-observations.json")))!;
            AssertThat(captures.Length).IsEqual(expected ? 1 : 0);
            AssertThat(checks.Count(c => c.Id == id)).IsEqual(expected ? 1 : 0);
            if (!expected) return;

            AssertThat(captures.Single().ExpectedGoal).IsEqual(label);
            var system = checks.Where(c => c.Mode == "SystemItems").ToArray();
            AssertThat(system.Length).IsEqual(10);
            AssertThat(system[9].Id).IsEqual(id);
            AssertThat(system[9].Label).IsEqual(label);
            AssertThat(system[9].Selection.GetValueOrDefault()).IsEqual(9);
        }
    }

    [TestCase]
    public void Tiny_regional_defect_fails_below_whole_frame_threshold_and_cannot_rewrite_a_pin()
    {
        string dir = Directory.CreateTempSubdirectory("ui-qa-test-").FullName;
        try
        {
            string root = Directory.CreateDirectory(Path.Combine(dir, UiQaPlan.Scenario)).FullName;
            var row = new UiCheckpoint("UI-STATUS-001", "test", "Status") { ContentIdentity = "fixture" };
            string path = Path.Combine(root, row.Id + ".png");
            var actual = Image.CreateEmpty(320, 200, false, Image.Format.Rgba8);
            actual.Fill(Colors.Black);
            AssertThat(UiQaAudit.StatusPixels(actual, [1, 2]).Count).IsEqual(5);
            AssertThat(actual.SavePng(path) == Error.Ok).IsTrue();
            UiQaAudit.Compare(row, actual, dir, dir);
            AssertThat(row.GoldenSha256 is null).IsTrue();
            string hash = GoldenComparator.Sha256File(path);
            File.WriteAllText(Path.Combine(root, row.Id + ".approved.json"), JsonSerializer.Serialize(new
            {
                Version = 1, row.Id, Language = "zh-Hans", row.ContentIdentity, Sha256 = hash
            }));
            var stale = new UiCheckpoint(row.Id, "stale", "Status") { ContentIdentity = "different" };
            UiQaAudit.Compare(stale, actual, dir, dir);
            AssertThat(stale.Errors.Count).IsEqual(1);
            for (int x = 110; x < 120; x++)
            for (int y = 8; y < 12; y++) actual.SetPixel(x, y, Colors.White);
            UiQaAudit.Compare(row, actual, dir, dir);
            AssertThat(row.DiffPercent is > 0 and < 1).IsTrue();
            AssertThat(row.RegionDiff["姓名"] > 1).IsTrue();
            AssertThat(row.Errors.Single().Contains("姓名")).IsTrue();
            AssertThat(GoldenComparator.Sha256File(path)).IsEqual(hash);
        }
        finally { Directory.Delete(dir, true); }
    }
}
