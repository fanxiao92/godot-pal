using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Game.Rendering;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests.E2E;

/// <summary>
/// T3 GPU YAML End-to-End regression suite. Invoked exclusively by
/// `make e2e` (`Pal.Build test e2e --gpu`) via e2e-gpu.runsettings; excluded from T1 headless CI.
/// </summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("E2E"), TestCategory("RealAssets")]
public class E2EScenarioSuite
{
    // The adapter's case timeout is Int64. Every configured phase is separately bounded
    // by the checked Int32 native session timeout transported by the public front door.
    public const long ScenarioCaseTimeoutMs = int.MaxValue;

    [TestCase(Timeout = ScenarioCaseTimeoutMs)]
    public async Task Run_configured_yaml_scenario()
    {
        string scenarioPath = OS.GetEnvironment("PAL_E2E_SCENARIO_PATH");
        AssertThat(string.IsNullOrWhiteSpace(scenarioPath)).IsFalse();
        AssertThat(File.Exists(scenarioPath)).IsTrue();

        string artifactsDir = OS.GetEnvironment("PAL_E2E_ARTIFACTS_DIR");
        string goldenDir = OS.GetEnvironment("PAL_E2E_GOLDEN_DIR");
        AssertThat(string.IsNullOrWhiteSpace(artifactsDir)).IsFalse();
        AssertThat(string.IsNullOrWhiteSpace(goldenDir)).IsFalse();

        int phaseIndex = int.TryParse(OS.GetEnvironment("PAL_E2E_PHASE_INDEX"), out int parsed) ? parsed : 0;
        bool updateGolden = OS.GetEnvironment("PAL_E2E_UPDATE_GOLDEN") == "1";
        string commitSha = OS.GetEnvironment("PAL_E2E_COMMIT_SHA") ?? "";

        var doc = YamlScenarioDocument.Parse(File.ReadAllText(scenarioPath, Encoding.UTF8));
        Pal.Game.Rendering.PalAssetConsumptionProbe.EnableAndReset();
        try
        {
            var result = await YamlE2ERunner.RunAsync(doc, phaseIndex, artifactsDir, goldenDir, updateGolden, commitSha);
            AssertThat(result.Status).IsEqual("passed");
            AssertThat(result.ProbePassed).IsTrue();
        }
        finally
        {
            WriteSanitizedConsumedAssetsJson(Path.Combine(artifactsDir, "consumed-assets.json"), mergeExisting: true);
            PalAssetConsumptionProbe.Disable();
        }
    }

    /// <summary>Merges current Layer C probe counts with any existing sanitized <paramref name="outputPath"/>
    /// and writes strictly sanitized <c>consumed-assets.json</c> (zero copyrighted text, raw bytes, or paths).</summary>
    public static PalAssetConsumptionSnapshot WriteSanitizedConsumedAssetsJson(string outputPath, bool mergeExisting = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        var current = PalAssetConsumptionProbe.Snapshot();
        var merged = new SortedDictionary<string, SortedDictionary<int, int>>(StringComparer.Ordinal);

        if (mergeExisting && File.Exists(outputPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(outputPath, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("categories", out var catsEl) && catsEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var catProp in catsEl.EnumerateObject())
                    {
                        if (catProp.Value.ValueKind != JsonValueKind.Object) continue;
                        var map = new SortedDictionary<int, int>();
                        foreach (var idProp in catProp.Value.EnumerateObject())
                        {
                            if (int.TryParse(idProp.Name, out int id) && idProp.Value.TryGetInt32(out int cnt) && cnt > 0)
                                map[id] = cnt;
                        }
                        merged[catProp.Name] = map;
                    }
                }
            }
            catch (JsonException) { }
        }

        foreach (var (cat, bucket) in current.Categories)
        {
            if (!merged.TryGetValue(cat, out var map))
            {
                map = new SortedDictionary<int, int>();
                merged[cat] = map;
            }
            foreach (var (id, cnt) in bucket)
                map[id] = map.TryGetValue(id, out int prev) ? prev + cnt : cnt;
        }

        var lit = new List<int>();
        var unlit = new List<int>();
        merged.TryGetValue("uiSlice", out var mergedUi);
        for (int f = 0; f < PalAssetConsumptionProbe.UiSpriteTrackedFrameCount; f++)
        {
            if (mergedUi is not null && mergedUi.TryGetValue(f, out int hits) && hits > 0)
                lit.Add(f);
            else
                unlit.Add(f);
        }

        var payload = new
        {
            formatVersion = PalAssetConsumptionProbe.FormatVersion,
            categories = merged.ToDictionary(
                static kv => kv.Key,
                static kv => kv.Value.ToDictionary(static inner => inner.Key.ToString(), static inner => inner.Value)),
            uiSpriteSummary = new
            {
                totalTrackedFrames = PalAssetConsumptionProbe.UiSpriteTrackedFrameCount,
                litCount = lit.Count,
                litFrames = lit,
                unlitFrames = unlit,
            },
        };

        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }) + "\n";
        File.WriteAllText(outputPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        return new PalAssetConsumptionSnapshot(
            PalAssetConsumptionProbe.FormatVersion,
            merged.ToDictionary(static kv => kv.Key, static kv => (IReadOnlyDictionary<int, int>)kv.Value),
            new UiSpriteCoverageSummary(PalAssetConsumptionProbe.UiSpriteTrackedFrameCount, lit.Count, lit.ToArray(), unlit.ToArray()));
    }
}

// The graphical world starts touch scripts only after presenting the interaction pose.
// Headless runs intentionally start them synchronously and cannot cover this boundary.
[TestSuite, RequireGodotRuntime, TestCategory("E2E")]
public class WorldTriggerDrawTests
{
    [TestCase]
    public async Task Pending_touch_receives_a_real_draw_when_automatic_rendering_pauses()
    {
        AssertThat(DisplayServer.GetName()).IsNotEqual("headless");
        // On entry enable a nearby touch event. Its script moves the party, then waits one tick.
        using var fixture = new MultiSceneWorldHostTests.SyntheticNativeWorldFixture(
            scene1OnEnter: 1, scene1OnTeleport: 0, scene2OnEnter: 0, scene2OnTeleport: 0,
            scene3OnEnter: 0, scene3OnTeleport: 0, obj1Trigger: 3, obj4Trigger: 0, commandsJson: """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setTriggerMode","eventObjectId":1,"mode":6,"next":"L0002","source":{"index":1,"opcode":64,"operands":[1,6,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"moveParty","xOffset":48,"yOffset":48,"layerUnits":0,"next":"L0004","source":{"index":3,"opcode":110,"operands":[48,48,0]}},
              {"label":"L0004","op":"waitUpdate","frames":1,"runTriggers":0,"updateGestures":0,"next":"L0005","source":{"index":4,"opcode":9,"operands":[1,0,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
            ]
            """);
        bool automatic = RenderingServer.RenderLoopEnabled;
        int draws = 0;
        void OnDraw() => draws++;
        try
        {
            RenderingServer.RenderLoopEnabled = false;
            using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
                assetRootUri: fixture.AssetRootUri, titleMenu: false, language: "en",
                saveDirectory: "user://trigger-draw-" + Guid.NewGuid().ToString("N")));
            await host.Wait(() => host.Main.Dynamic?.PendingTrigger != null);
            var session = host.Main.Dynamic!;
            AssertThat(session.Trigger is null).IsTrue();
            AssertThat(session.Current.Leader.Y).IsEqual(112);
            RenderingServer.FramePostDraw += OnDraw;
            Task NextUpdate() => host.Wait(() => true);
            await YamlE2ERunner.AwaitWorldFrameAsync(host.Main, NextUpdate);
            AssertThat(draws).IsEqual(1);
            AssertThat(session.Trigger is not null).IsTrue();
            await YamlE2ERunner.AwaitWorldFrameAsync(host.Main, NextUpdate);
            AssertThat(draws).IsEqual(1);
            RenderingServer.RenderLoopEnabled = automatic;
            await host.Wait(() => session.PendingTrigger == null && session.Trigger == null);
            AssertThat(session.Current.Leader.Y).IsEqual(160);
        }
        finally
        {
            RenderingServer.FramePostDraw -= OnDraw;
            RenderingServer.RenderLoopEnabled = automatic;
        }
    }
}

/// <summary>
/// Headless-safe smoke tests for YAML scenario parsing and GoldenComparator logic so Linux CI
/// always verifies the E2E harness compiles and passes unit-level contracts without a GPU.
/// </summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("Smoke")]
public class E2EHarnessSmokeTests
{
    [TestCase]
    public void Yaml_parser_and_golden_comparator_enforce_strict_0_1_contract()
    {
        string yaml = """
            name: sample-smoke
            version: "1"
            timeoutSeconds: 30
            tolerancePercent: 1.0
            args:
              - --m3-static-acceptance
            steps:
              - action: wait
                condition: "updates >= 1"
              - action: capture
                name: "01-start"
            """;
        var doc = YamlScenarioDocument.Parse(yaml);
        AssertThat(doc.Name).IsEqual("sample-smoke");
        AssertThat(doc.ResolveSessionsForPhase(0).Count).IsEqual(1);
        AssertThat(doc.ResolveSessionsForPhase(0)[0].Steps.Count).IsEqual(2);

        string tmp = Path.Combine(Path.GetTempPath(), "pal-e2e-smoke-" + Guid.NewGuid().ToString("N"));
        string art = Path.Combine(tmp, "artifacts");
        string gold = Path.Combine(tmp, "goldens");
        Directory.CreateDirectory(art);
        Directory.CreateDirectory(gold);
        try
        {
            var imgA = Image.CreateEmpty(320, 200, false, Image.Format.Rgba8);
            imgA.Fill(new Color(0.1f, 0.2f, 0.3f, 1f));
            for (int x = 0; x < 160; x++)
                for (int y = 0; y < 100; y++)
                    imgA.SetPixel(x, y, new Color(0.8f, 0.6f, 0.2f, 1f));

            // 1. Missing golden must fail strictly (never silently skip)
            var missing = GoldenComparator.CompareOrUpdate(imgA, "smoke", "1", "01-frame", 1.0, art, gold, updateGolden: false, "abc1234");
            AssertThat(missing.Status).IsEqual("failed");
            AssertThat(missing.Error!.Contains("Missing golden")).IsTrue();

            // 2. Explicit update-golden writes baseline & manifest
            var updated = GoldenComparator.CompareOrUpdate(imgA, "smoke", "1", "01-frame", 1.0, art, gold, updateGolden: true, "abc1234");
            AssertThat(updated.Status).IsEqual("updated");
            AssertThat(File.Exists(Path.Combine(gold, "golden-manifest.json"))).IsTrue();

            // 3. Identical image passes with 0% diff
            var matched = GoldenComparator.CompareOrUpdate(imgA, "smoke", "1", "01-frame", 1.0, art, gold, updateGolden: false, "abc1234");
            AssertThat(matched.Status).IsEqual("passed");
            AssertThat(matched.DiffPercent).IsEqual(0.0);

            // 4. Forged image exceeding tolerance fails and emits diff.png
            var imgB = Image.CreateEmpty(320, 200, false, Image.Format.Rgba8);
            imgB.Fill(new Color(0.9f, 0.1f, 0.1f, 1f));
            imgB.SetPixel(0, 0, new Color(0.0f, 0.0f, 0.0f, 1f));
            var failed = GoldenComparator.CompareOrUpdate(imgB, "smoke", "1", "01-frame", 1.0, art, gold, updateGolden: false, "abc1234");
            AssertThat(failed.Status).IsEqual("failed");
            AssertThat(failed.DiffPercent > 1.0).IsTrue();
            AssertThat(string.IsNullOrEmpty(failed.DiffPath)).IsFalse();
            AssertThat(File.Exists(Path.Combine(art, failed.DiffPath!))).IsTrue();
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        }
    }

    [TestCase]
    public void Audio_manifest_forwarding_and_m9a_probe_fields_work_headless()
    {
        var session = new YamlScenarioSession
        {
            Name = "m9a",
            Language = "zh-Hans",
            SaveNamespace = "user://t3-e2e-m9a-rendering-audio",
        };
        GameSceneConfiguration cfg = YamlE2ERunner.BuildConfiguration(session);
        AssertThat(cfg.AssetRootUri).IsEqual("res://Assets/Pal");
        AssertThat(cfg.WorldManifest).IsEqual("res://Assets/Pal/World/WorldManifest.tres");
        AssertThat(cfg.AudioManifest).IsEqual("res://Assets/Pal/Audio/PalAudioManifest.tres");
        AssertThat(cfg.SaveDirectory).IsEqual("user://t3-e2e-m9a-rendering-audio");
        AssertThat(cfg.TitleMenu).IsFalse();

        // ProbeSnapshot evaluates M9-A compositor/palette/audio fields cleanly
        var snap = new ProbeSnapshot
        {
            WorldPaletteId = 0,
            WorldNightPalette = true,
            CompositorActive = true,
            CompositorWaveLevel = 10,
            CompositorShakeOffsetY = -6,
            CompositorFadeStep = 36,
            CompositorHasBackup = true,
            CompositorIsShowingBackup = false,
            CompositorBackupCount = 1,
            CompositorRestoreCount = 1,
            CompositorBgCommands = 40,
            CompositorFgCommands = 8,
            CompositorLutUpdates = 3,
            AudioActive = true,
            AudioBgmId = 4,
            AudioBgmLoop = true,
            AudioIsPlaying = true,
            AudioBgmStreamLoaded = true,
            AudioBgmPlayerPlaying = true,
            AudioFadePhase = "Idle",
            AudioTotalSfxDispatched = 2,
            AudioLastSfxId = 1,
            AudioLastSfxLoaded = true,
        };
        AssertThat(snap.Evaluate("compositor.active == true && compositor.waveLevel == 10 && compositor.bgCommands > 0 && compositor.fgCommands > 0", out _)).IsTrue();
        AssertThat(snap.Evaluate("compositor.shakeOffsetY != 0 && compositor.fadeStep == 36 && compositor.hasBackup == true && compositor.backupCount >= 1 && compositor.restoreCount >= 1", out _)).IsTrue();
        AssertThat(snap.Evaluate("world.nightPalette == true && world.paletteId == 0 && compositor.lutUpdates >= 2", out _)).IsTrue();
        AssertThat(snap.Evaluate("audio.active == true && audio.bgmId == 4 && audio.bgmStreamLoaded == true && audio.bgmPlayerPlaying == true && audio.totalSfxDispatched >= 2 && audio.lastSfxId == 1 && audio.lastSfxLoaded == true", out _)).IsTrue();

        // Canonical M9-A YAML scenario parses cleanly
        string scenariosDir = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "E2E", "Scenarios"));
        string m9aYaml = Path.Combine(scenariosDir, "m9a-rendering-and-audio.yaml");
        AssertThat(File.Exists(m9aYaml)).IsTrue();
        var doc = YamlScenarioDocument.Parse(File.ReadAllText(m9aYaml, Encoding.UTF8));
        AssertThat(doc.Name).IsEqual("m9a-rendering-and-audio");
        AssertThat(doc.ResolveSessionsForPhase(0)[0].Steps.Count > 10).IsTrue();
    }

    [TestCase]
    public void Cutscene_manifest_forwarding_and_m9b_probe_fields_and_yaml_work_headless()
    {
        var session = new YamlScenarioSession
        {
            Name = "m9b",
            TitleMenu = true,
            Language = "zh-Hans",
            SaveDirectory = "user://t3-e2e-m9b-title",
        };
        GameSceneConfiguration cfg = YamlE2ERunner.BuildConfiguration(session);
        AssertThat(cfg.TitleMenu).IsTrue();
        AssertThat(cfg.AudioManifest).IsEqual("res://Assets/Pal/Audio/PalAudioManifest.tres");
        AssertThat(cfg.CutsceneManifest).IsEqual("res://Assets/Pal/Cutscenes/PalCutsceneManifest.tres");
        AssertThat(cfg.VideoDirectory).IsEqual("res://Assets/Pal/CutsceneVideos");
        AssertThat(cfg.CampaignData).IsEqual("res://Assets/Pal/CampaignData/PalCampaignData.tres");

        // M9-B ProbeSnapshot fields evaluate cleanly
        var snap = new ProbeSnapshot
        {
            TitleActive = true,
            TitlePhase = "MainMenu",
            TitleSelectedOption = "LoadGame",
            TitleSelectedLoadSlot = 1,
            TitleHasLogoOrRng6 = true,
            TitleHasTitleSplash = true,
            TitleHasMainMenuFbp = true,
            CutsceneActive = true,
            CutsceneOverlayVisible = true,
            CutsceneRngFramesPresented = 4,
            CutsceneFbpFramesPresented = 2,
            CutsceneCanvasHasBackup = true,
            CutsceneCanvasFirstPixel = 0,
            WorldPlayingRngFlag = true,
            WorldScreenClearRevision = 1,
            EndingActive = false,
            EndingCompleted = true,
            EndingCompletedCount = 1,
            EndingStopped = true,
            EndingSignalCount = 1,
            EndingStepsExecuted = 20,
            BattleBgColorShift = 5,
            BattleWaveLevel = 2,
            BattlePersistentBakeCount = 1,
            BattleSortedSpriteCount = 4,
            BattleSortedSpritesOrdered = true,
            BattleHasMagicSprite = true,
            BattleHasSummonSprite = true,
            BattleCastSegmentPhase = "PreMagic",
            BattleDispatchedSfxCount = 2,
        };
        AssertThat(snap.Evaluate("title.active == true && title.phase == MainMenu && title.selectedOption == LoadGame && title.hasMainMenuFbp == true", out _)).IsTrue();
        AssertThat(snap.Evaluate("cutscene.active == true && cutscene.rngFramesPresented >= 2 && cutscene.canvasHasBackup == true && world.playingRngFlag == true && world.screenClearRevision >= 1", out _)).IsTrue();
        AssertThat(snap.Evaluate("ending.completed == true && ending.stopped == true && ending.signalCount == 1 && ending.stepsExecuted >= 10", out _)).IsTrue();
        AssertThat(snap.Evaluate("battle.sortedSpritesOrdered == true && battle.hasMagicSprite == true && battle.hasSummonSprite == true && battle.bgColorShift != 0 && battle.persistentBakeCount >= 1 && battle.castSegmentPhase == PreMagic", out _)).IsTrue();

        // Canonical M9-B YAML scenarios parse cleanly
        string scenariosDir = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "E2E", "Scenarios"));
        string m9bTitleYaml = Path.Combine(scenariosDir, "m9b-title-cutscene-and-ending.yaml");
        AssertThat(File.Exists(m9bTitleYaml)).IsTrue();

        var titleDoc = YamlScenarioDocument.Parse(File.ReadAllText(m9bTitleYaml, Encoding.UTF8));
        AssertThat(titleDoc.Name).IsEqual("m9b-title-cutscene-and-ending");
        AssertThat(titleDoc.Phases.Count).IsEqual(3);
    }

    [TestCase]
    public void M12_L2_world_campaign_and_ui_visibility_probes_and_invariants_work_headless()
    {
        var consistent = new ProbeSnapshot
        {
            TitleActive = true,
            TitlePhase = "MainMenu",
            TitleVideoPlaying = false,
            TitleOverlayVisible = true,
            UiTitleOverlayVisible = true,
            WorldBattleActive = true,
            WorldBattleMode = "AttackMenu",
            WorldBattleEnemyCount = 2,
            WorldBattleEnemyHpTotal = 120,
            WorldBattlePlayerHpTotal = 200,
            WorldBattleAutoBattle = false,
            WorldBattleCompletedCount = 1,
            WorldBattleLastOutcome = "Won",
            WorldConfirmActive = true,
            WorldConfirmSelectionIsYes = true,
            ShopActive = true,
            ShopMode = "BuyList",
            ShopSelectedBuyItem = 1,
            PartyCount = 2,
            PartyLeaderRoleId = 0,
            PartyLeaderHp = 180,
            PartyLeaderMaxHp = 200,
            PartyLeaderMp = 50,
            PartyLeaderLevel = 3,
            PartyCash = 500,
            PartyInventorySlots = 4,
            UiMenuViewVisible = false,
            UiConfirmDialogShown = true,
            UiBattleViewVisible = true,
            UiShopViewVisible = true,
            CompositorActive = true,
            CompositorFinalDisplayVisible = true,
            CompositorLutNonBlackCount = 240,
        };
        AssertThat(consistent.Evaluate("worldBattle.active == true && worldBattle.enemyCount == 2 && worldBattle.completedCount == 1 && worldBattle.lastOutcome == Won", out _)).IsTrue();
        AssertThat(consistent.Evaluate("worldConfirm.active == true && worldConfirm.selectionIsYes == true && shop.active == true && shop.mode == BuyList", out _)).IsTrue();
        AssertThat(consistent.Evaluate("party.count == 2 && party.leaderRoleId == 0 && party.cash == 500 && party.inventorySlots == 4", out _)).IsTrue();
        AssertThat(consistent.Evaluate("ui.titleOverlayVisible == true && ui.confirmDialogShown == true && ui.battleViewVisible == true && compositor.finalDisplayVisible == true && compositor.lutNonBlackCount == 240", out _)).IsTrue();
        AssertThat(consistent.ValidateUiVisibilityInvariants().Count).IsEqual(0);

        // Model/UI drift must be caught by L2 visibility invariant validator
        var drifted = new ProbeSnapshot
        {
            TitleActive = true,
            TitlePhase = "NewGameIntro",
            TitleVideoPlaying = true,
            UiTitleOverlayVisible = true, // BUG: title menu stuck visible during 3.ogv!
            WorldConfirmActive = true,
            UiConfirmDialogShown = false, // BUG: confirm dialog hidden!
            CompositorActive = true,
            CompositorFinalDisplayVisible = false,
        };
        var issues = drifted.ValidateUiVisibilityInvariants();
        AssertThat(issues.Count).IsEqual(3);
    }

    [TestCase]
    public void M12_L3_zoned_pixel_inspector_and_diagnostic_bundle_enforce_fail_closed_contract()
    {
        // 1. Pure black frame -> fail-closed unless allowBlackFrame: true
        var black = Image.CreateEmpty(320, 200, false, Image.Format.Rgba8);
        black.Fill(new Color(0f, 0f, 0f, 1f));
        var blackRes = L3PixelInspector.Inspect(black, "pure-black", allowBlackFrame: false);
        AssertThat(blackRes.Passed).IsFalse();
        AssertThat(blackRes.FailureReason!.Contains("allowBlackFrame")).IsTrue();

        // Explicit allowBlackFrame: true exempts intentional black transition frames
        var blackExempt = L3PixelInspector.Inspect(black, "transition-black", allowBlackFrame: true);
        AssertThat(blackExempt.Passed).IsTrue();
        AssertThat(blackExempt.BlackFrameExempted).IsTrue();

        // 2. Main viewport black + center UI overlay residue (#366 regression pattern) -> fail-closed!
        var residue = Image.CreateEmpty(320, 200, false, Image.Format.Rgba8);
        residue.Fill(new Color(0f, 0f, 0f, 1f));
        for (int y = 120; y < 162; y++)
        for (int x = 108; x < 212; x++)
        {
            float c = ((x + y) % 5) / 5f + 0.15f;
            residue.SetPixel(x, y, new Color(c, c * 0.8f, 0.2f, 1f));
        }
        var residueRes = L3PixelInspector.Inspect(residue, "black-plus-ui", allowBlackFrame: false);
        AssertThat(residueRes.Passed).IsFalse();
        AssertThat(residueRes.FailureReason!.Contains("UI overlay residue")).IsTrue();
        AssertThat(residueRes.MainViewportPerimeterRatio < 0.01).IsTrue();
        AssertThat(residueRes.CenterUiZoneRatio >= 0.03).IsTrue();

        // 3. Single solid non-black color -> fail-closed (insufficient color diversity)
        var solid = Image.CreateEmpty(320, 200, false, Image.Format.Rgba8);
        solid.Fill(new Color(0.2f, 0.4f, 0.6f, 1f));
        var solidRes = L3PixelInspector.Inspect(solid, "solid-blue", allowBlackFrame: false);
        AssertThat(solidRes.Passed).IsFalse();
        AssertThat(solidRes.DistinctColorBuckets).IsEqual(1);

        // 4. Normal multi-color scene -> passes and writes valid Diagnostic Bundle manifest
        var scene = Image.CreateEmpty(320, 200, false, Image.Format.Rgba8);
        for (int y = 0; y < 200; y++)
        for (int x = 0; x < 320; x++)
            scene.SetPixel(x, y, new Color((x % 64) / 64f, (y % 64) / 64f, ((x + y) % 32) / 32f, 1f));
        var sceneRes = L3PixelInspector.Inspect(scene, "normal-scene", allowBlackFrame: false);
        AssertThat(sceneRes.Passed).IsTrue();
        AssertThat(sceneRes.DistinctColorBuckets >= 16).IsTrue();

        string tmp = Path.Combine(Path.GetTempPath(), "pal-m12-l3-bundle-" + Guid.NewGuid().ToString("N"));
        try
        {
            string manifestPath = DiagnosticBundleWriter.AppendCheckpoint(
                tmp,
                "c1-s0",
                "abc1234",
                new DiagnosticCheckpointEntry
                {
                    CheckpointId = "c1-s0/01-inn",
                    Scenario = "c1-s0",
                    SegmentName = "S0",
                    FrameName = "01-inn",
                    TimestampUtc = DateTime.UtcNow.ToString("O"),
                    ScreenshotPath = "screenshots/c1-s0/01-inn.png",
                    ProbePath = "probes/c1-s0/01-inn.json",
                    ExpectedGoal = "Inn room awake",
                    PixelMetrics = sceneRes,
                    RecentActions = ["key_tap:Enter", "advance_dialogue"]
                });
            AssertThat(File.Exists(manifestPath)).IsTrue();
            var read = DiagnosticBundleWriter.ReadManifest(tmp);
            AssertThat(read.SchemaVersion).IsEqual(1);
            AssertThat(read.Checkpoints.Count).IsEqual(1);
            AssertThat(read.Checkpoints[0].SegmentName).IsEqual("S0");
            AssertThat(read.Checkpoints[0].PixelMetrics!.Passed).IsTrue();
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        }
    }

    [TestCase]
    public async Task M12_3_observation_policy_action_contract_replay_trace_and_segment_checkpoints_work_headless()
    {
        var steps = new List<YamlScenarioStep>
        {
            new() { Action = "key_tap", Key = "Enter", Repeat = 1 },
            new() { Action = "world_confirm", ConfirmYes = true },
            new() { Action = "walk_to", TargetX = 512, TargetY = 512, AutoBattleOnEncounter = true },
            new() { Action = "advance_ending" },
            new() { Action = "capture", Name = "01-check", AllowBlackFrame = false }
        };
        IPlaytestPolicy yamlPolicy = new ScriptedYamlPolicy("c1-s0", steps);
        var obs = new PlaytestObservation { Scenario = "c1-s0", SegmentName = "S0", SubGoal = "Enter inn" };
        var a1 = await yamlPolicy.DecideNextAsync(obs);
        var a2 = await yamlPolicy.DecideNextAsync(obs);
        var aWalk = await yamlPolicy.DecideNextAsync(obs);
        var aEnd = await yamlPolicy.DecideNextAsync(obs);
        var a3 = await yamlPolicy.DecideNextAsync(obs);
        var a4 = await yamlPolicy.DecideNextAsync(obs);
        AssertThat(a1!.Kind).IsEqual("key_tap");
        AssertThat(a2!.Kind).IsEqual("world_confirm");
        AssertThat(aWalk!.Kind).IsEqual("walk_to");
        AssertThat(aWalk.AutoBattleOnEncounter).IsTrue();
        AssertThat(aEnd!.Kind).IsEqual("advance_ending");
        AssertThat(a3!.Kind).IsEqual("capture");
        AssertThat(a4).IsNull();

        string tmp = Path.Combine(Path.GetTempPath(), "pal-m12-3-policy-" + Guid.NewGuid().ToString("N"));
        try
        {
            // ReplayTrace round-trip & offline ReplayTracePolicy
            var trace = new ReplayTraceDocument
            {
                PolicyName = "test-ai",
                Scenario = "c1-s0",
                SegmentName = "S0",
                RecordedAtUtc = DateTime.UtcNow.ToString("O"),
                Entries =
                [
                    new ReplayTraceEntry { StepIndex = 0, Action = a1 },
                    new ReplayTraceEntry { StepIndex = 1, Action = a2 }
                ]
            };
            string tracePath = Path.Combine(tmp, "trace.json");
            trace.Save(tracePath);
            var loaded = ReplayTraceDocument.Load(tracePath);
            var replayPolicy = new ReplayTracePolicy(loaded);
            AssertThat((await replayPolicy.DecideNextAsync(obs))!.Kind).IsEqual("key_tap");
            AssertThat((await replayPolicy.DecideNextAsync(obs))!.Kind).IsEqual("world_confirm");
            AssertThat(await replayPolicy.DecideNextAsync(obs)).IsNull();

            // SegmentCheckpointStore export + SHA256 verification + fail-closed tamper/missing check
            string chkDir = Path.Combine(tmp, "checkpoints");
            byte[] payload = Encoding.UTF8.GetBytes("{\"schemaVersion\":2,\"sceneId\":2}");
            var meta = SegmentCheckpointStore.ExportRawSaveBytes(chkDir, "S0", payload, new ProbeSnapshot { WorldSceneId = 2, PartyCount = 1 });
            AssertThat(meta.SceneId).IsEqual(2);
            var (verifiedMeta, verifiedBytes) = SegmentCheckpointStore.LoadVerifiedCheckpoint(chkDir, "S0");
            AssertThat(verifiedMeta.SaveSha256).IsEqual(meta.SaveSha256);
            AssertThat(verifiedBytes.SequenceEqual(payload)).IsTrue();

            // Missing predecessor must fail-closed
            AssertThrown(() => SegmentCheckpointStore.LoadVerifiedCheckpoint(chkDir, "S99"))
                .IsInstanceOf<FileNotFoundException>();

            // Tampered payload must fail-closed on SHA256 mismatch
            File.WriteAllBytes(SegmentCheckpointStore.GetSavePath(chkDir, "S0"), Encoding.UTF8.GetBytes("{\"tampered\":true}"));
            AssertThrown(() => SegmentCheckpointStore.LoadVerifiedCheckpoint(chkDir, "S0"))
                .IsInstanceOf<InvalidDataException>();
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        }
    }

    [TestCase]
    public async Task M12_4_external_policy_bridge_ndjson_protocol_and_offline_replay_work_headless()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", ".."));
        string palCliDll = Path.Combine(repoRoot, "tools", "Pal.Build", "bin", "Debug", "net10.0", "Pal.Build.dll");
        string[] policyArgs = File.Exists(palCliDll)
            ? [palCliDll, "c1-demo-policy"]
            : ["run", "--project", Path.Combine(repoRoot, "tools", "Pal.Build", "Pal.Build.csproj"), "--", "c1-demo-policy"];

        using var bridge = new ExternalPolicyBridge(
            "c1-demo-ai",
            System.Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            policyArgs,
            stepTimeoutMs: 15000);

        var obs0 = new PlaytestObservation { StepIndex = 0, Scenario = "c1-ai", SegmentName = "S0-sub", SubGoal = "Explore" };
        var act0 = await bridge.DecideNextAsync(obs0);
        AssertThat(act0).IsNotNull();
        AssertThat(act0!.Kind).IsEqual("key_hold");
        AssertThat(act0.Key).IsEqual("Right");

        var obs1 = new PlaytestObservation { StepIndex = 1, Scenario = "c1-ai", SegmentName = "S0-sub", SubGoal = "Capture" };
        var act1 = await bridge.DecideNextAsync(obs1);
        AssertThat(act1).IsNotNull();
        AssertThat(act1!.Kind).IsEqual("capture");

        var obs2 = new PlaytestObservation { StepIndex = 2, Scenario = "c1-ai", SegmentName = "S0-sub", SubGoal = "Done" };
        var act2 = await bridge.DecideNextAsync(obs2);
        AssertThat(act2).IsNull(); // stop -> null

        // Offline ReplayTrace reproduces the exact external policy sequence without starting any external process
        var trace = new ReplayTraceDocument
        {
            PolicyName = bridge.Name,
            Scenario = "c1-ai",
            SegmentName = "S0-sub",
            RecordedAtUtc = DateTime.UtcNow.ToString("O"),
            Entries =
            [
                new ReplayTraceEntry { StepIndex = 0, Action = act0 },
                new ReplayTraceEntry { StepIndex = 1, Action = act1 }
            ]
        };
        var replay = new ReplayTracePolicy(trace);
        AssertThat((await replay.DecideNextAsync(obs0))!.Kind).IsEqual("key_hold");
        AssertThat((await replay.DecideNextAsync(obs1))!.Kind).IsEqual("capture");
        AssertThat(await replay.DecideNextAsync(obs2)).IsNull();
    }

    [TestCase]
    public void All_e2e_yaml_scenarios_respect_timeout_hierarchy_and_checkrange_bounds()
    {
        string testProjRoot = Path.GetFullPath(ProjectSettings.GlobalizePath("res://"));
        string runSettingsPath = Path.Combine(testProjRoot, "e2e-gpu.runsettings");
        AssertThat(File.Exists(runSettingsPath)).IsTrue();
        string runSettingsXml = File.ReadAllText(runSettingsPath, Encoding.UTF8);
        var match = System.Text.RegularExpressions.Regex.Match(runSettingsXml, @"<TestSessionTimeout>(\d+)</TestSessionTimeout>");
        AssertThat(match.Success).IsTrue();
        int sessionTimeoutMs = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        AssertThat(E2EScenarioSuite.ScenarioCaseTimeoutMs == int.MaxValue)
            .OverrideFailureMessage("The configured YAML case must support every checked Int32 VSTest phase scope, with each actual phase retaining its own finite native session timeout.")
            .IsTrue();
        var settings = System.Xml.Linq.XDocument.Parse(runSettingsXml);
        int compileTimeoutMs = int.Parse(settings.Descendants("CompileProcessTimeout").Single().Value, System.Globalization.CultureInfo.InvariantCulture);
        int connectTimeoutMs = int.Parse(settings.Descendants("GodotConnectTimeout").Single().Value, System.Globalization.CultureInfo.InvariantCulture);

        string scenariosDir = Path.Combine(testProjRoot, "E2E", "Scenarios");
        string[] yamlFiles = Directory.GetFiles(scenariosDir, "*.yaml", SearchOption.TopDirectoryOnly);
        AssertThat(yamlFiles.Length > 0).IsTrue();

        foreach (string yamlFile in yamlFiles)
        {
            var doc = YamlScenarioDocument.Parse(File.ReadAllText(yamlFile, Encoding.UTF8));
            int phaseCount = Math.Max(1, doc.Phases.Count);
            for (int phase = 0; phase < phaseCount; phase++)
            {
                var budget = doc.CreateRunBudget(phase, 0);
                long expectedSession = Math.Max(sessionTimeoutMs,
                    checked(budget.MaximumDurationMilliseconds + 30_000 + compileTimeoutMs + connectTimeoutMs + 60_000));
                AssertThat(budget.RequiredSessionTimeoutMilliseconds == expectedSession
                    && expectedSession <= E2EScenarioSuite.ScenarioCaseTimeoutMs)
                    .OverrideFailureMessage($"Scenario '{Path.GetFileName(yamlFile)}' phase {phase} must fit its declared shared battle pool, existing native session minimum, case margin and independent compile/connect guards.")
                    .IsTrue();
            }

            var allSteps = Enumerable.Range(0, phaseCount).SelectMany(doc.ResolveSessionsForPhase).SelectMany(session => session.Steps);
            foreach (var step in allSteps)
            {
                if (!string.IsNullOrWhiteSpace(step.Condition))
                    ProbeSnapshot.ValidateExpressionSyntax(step.Condition);
                foreach (string expr in step.Assertions)
                    ProbeSnapshot.ValidateExpressionSyntax(expr);
                if (!string.Equals(step.Action, "walk_to", StringComparison.OrdinalIgnoreCase))
                    continue;
                AssertThat(step.TargetX >= 160 && step.TargetX < 1856)
                    .OverrideFailureMessage($"Scenario '{Path.GetFileName(yamlFile)}' has walk_to targetX={step.TargetX} outside StaticSceneRules default checkRange [160, 1856).")
                    .IsTrue();
            }
        }
    }
}
