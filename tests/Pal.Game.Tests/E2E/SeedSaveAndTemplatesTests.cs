using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Cutscene;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Game.Cutscene;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests.E2E;

/// <summary>M10-B1 (#342) verification:
/// - All 8 de-copyrighted sparse PlayerSaveV2 JSON templates (c1..c8) strictly pass PlayerSaveJson.Decode
///   + PlayerSaveContract after substituting a 64-hex SHA256 for __ACTIVE_MANIFEST_SHA256__;
/// - YAML schema parses requiredScope and seed_save step parameters;
/// - seed_save injects live Main.SaveContentIdentity and loads through the real Title Menu and System Menu
///   on a synthetic --world-manifest;
/// - Content identity mismatch is rejected fail-closed by both Title Menu Load and System Menu Load;
/// - StateProbe captures and evaluates perf.* monitors (staticMemoryBytes, orphanNodeCount, nodeCount,
///   videoMemBytes, gcHeapBytes).</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("Smoke")]
public class SeedSaveAndTemplatesTests
{
    private static readonly (string FileName, int ExpectedSceneId, int[] ExpectedParty, bool ExpectedNightPalette, int ExpectedSavedTimes)[] CanonicalTemplates =
    [
        ("c1-yuhang.json", 2, [0], false, 1),
        ("c2-suzhou.json", 40, [0, 1], false, 2),
        ("c3-baihe-yangzhou.json", 76, [0, 1, 2], true, 3),
        ("c4-jingcheng.json", 120, [0, 2], false, 4),
        ("c5-shushan-suoyaota.json", 160, [0, 2], false, 5),
        ("c6-shenggu-dali.json", 205, [0, 4], false, 6),
        ("c7-miaojiang-final.json", 260, [0, 1, 3], false, 7),
        ("c8-ending.json", 280, [0, 1, 3], false, 8),
    ];

    [TestCase]
    public void All_c1_through_c8_templates_pass_strict_v2_decode_and_schema_supports_seed_save()
    {
        string templatesDir = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "E2E", "Templates"));
        AssertThat(Directory.Exists(templatesDir)).IsTrue();
        AssertThat(File.Exists(Path.Combine(templatesDir, ".gdignore"))).IsTrue();
        AssertThat(Directory.GetFiles(templatesDir, "*.uid", SearchOption.AllDirectories).Length).IsEqual(0);

        string syntheticSha = new('a', 64);
        foreach (var (fileName, expectedSceneId, expectedParty, expectedNightPalette, expectedSavedTimes) in CanonicalTemplates)
        {
            string relPath = "Templates/" + fileName;
            string fullPath = YamlE2ERunner.ResolveTemplatePath(relPath);
            AssertThat(File.Exists(fullPath)).IsTrue();

            string rawText = File.ReadAllText(fullPath, Encoding.UTF8);
            AssertThat(rawText.Contains(YamlE2ERunner.ActiveManifestSha256Placeholder, StringComparison.Ordinal)).IsTrue();

            byte[] hydratedBytes = YamlE2ERunner.HydrateSaveTemplateBytes(relPath, syntheticSha, slot: 1);
            PlayerSaveV2 decoded = PlayerSaveJson.Decode(hydratedBytes, syntheticSha);

            AssertThat(decoded.FormatVersion).IsEqual(PlayerSaveContract.CurrentVersion);
            AssertThat(decoded.SaveSlot).IsEqual(1);
            AssertThat(decoded.SavedTimes).IsEqual(expectedSavedTimes);
            AssertThat(decoded.ContentIdentity).IsEqual(syntheticSha);
            AssertThat(decoded.Roles.Count).IsEqual(PlayerSaveContract.RoleCount);
            AssertThat(decoded.PartyRoleIds.ToArray()).ContainsExactly(expectedParty);
            AssertThat(decoded.World.SceneId).IsEqual(expectedSceneId);
            AssertThat(decoded.World.NightPalette).IsEqual(expectedNightPalette);
            AssertThat(decoded.World.Trail.Count).IsEqual(PlayerSaveContract.TrailLength);

            // Re-slot hydration writes valid V2 JSON bound to the requested slot.
            byte[] slot3Bytes = YamlE2ERunner.HydrateSaveTemplateBytes(relPath, syntheticSha, slot: 3);
            PlayerSaveV2 slot3Decoded = PlayerSaveJson.Decode(slot3Bytes, syntheticSha);
            AssertThat(slot3Decoded.SaveSlot).IsEqual(3);
        }

        // Verify chapter-specific sparse structures (C4 object delta, C5 dynamic map sceneScripts, C6/C7 magics)
        PlayerSaveV2 c4 = PlayerSaveJson.Decode(
            YamlE2ERunner.HydrateSaveTemplateBytes("Templates/c4-jingcheng.json", syntheticSha, slot: 1), syntheticSha);
        AssertThat(c4.World.Objects.Count >= 1).IsTrue();

        PlayerSaveV2 c5 = PlayerSaveJson.Decode(
            YamlE2ERunner.HydrateSaveTemplateBytes("Templates/c5-shushan-suoyaota.json", syntheticSha, slot: 1), syntheticSha);
        AssertThat(c5.World.SceneScripts.Count >= 1).IsTrue();

        PlayerSaveV2 c7 = PlayerSaveJson.Decode(
            YamlE2ERunner.HydrateSaveTemplateBytes("Templates/c7-miaojiang-final.json", syntheticSha, slot: 1), syntheticSha);
        AssertThat(c7.Roles[0].Level >= 50).IsTrue();
        AssertThat(c7.Roles[0].Magics.Count >= 1).IsTrue();
        AssertThat(c7.Inventory.Count >= 1).IsTrue();

        // Verify YAML schema parses structured config and seed_save fields cleanly
        string yaml = """
            name: m10-b1-seed-smoke
            version: "1"
            titleMenu: true
            saveNamespace: "user://e2e-m10-b1-smoke"
            steps:
              - action: seed_save
                template: "Templates/c1-yuhang.json"
                slot: 2
                contentIdentity: "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
            """;
        var doc = YamlScenarioDocument.Parse(yaml);
        AssertThat(doc.TitleMenu).IsTrue();
        var step = doc.ResolveSessionsForPhase(0)[0].Steps[0];
        AssertThat(step.Action).IsEqual("seed_save");
        AssertThat(step.Template).IsEqual("Templates/c1-yuhang.json");
        AssertThat(step.Slot).IsEqual(2);
        AssertThat(step.ContentIdentity).IsEqual("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
    }

    [TestCase(Timeout = 30000)]
    public async Task Seed_save_injects_live_identity_and_loads_via_real_title_and_system_menu()
    {
        string saveNs = "user://saves-b1-seed-live-" + Guid.NewGuid().ToString("N");
        try
        {
            using var world = SyntheticCampaignFixture.Create()
                .WithScenes(s => { s.Clear(); s.Add(new SyntheticSceneSpec(1, 1)); s.Add(new SyntheticSceneSpec(2, 1)); })
                .Build();
            var config = world.CreateConfiguration(saveDirectory: saveNs, titleMenu: true);

            using var host = new SeedSaveTestHost(config);
            await host.Wait(() => host.Updates >= 1);
            AssertThat(host.Main.SaveContentIdentity).IsEqual(world.SourceIdentity);

            // Seed C1 template into Slot 1 using live Main.SaveContentIdentity
            PlayerSaveWriteResult write1 = YamlE2ERunner.SeedSaveFromTemplate(
                host.Main, "Templates/c1-yuhang.json", slot: 1, saveNamespace: saveNs);
            AssertThat(write1.Published).IsTrue();
            AssertThat(host.Main.SaveStorage!.SlotExists(1)).IsTrue();

            // Load Slot 1 through the REAL Title Menu flow: IntroLogo -> IntroTitleSplash -> MainMenu -> LoadGame -> Slot 1
            // Advance any active intro phases one phase at a time until MainMenu is reached.
            while (host.Main.TitleMenuSnapshot!.Phase != TitleMenuPhase.MainMenu)
            {
                var prevPhase = host.Main.TitleMenuSnapshot.Phase;
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase != prevPhase);
            }
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.SelectedOption == TitleMenuOption.LoadGame);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.LoadSlotSelect
                && host.Main.TitleMenuSnapshot.SelectedLoadSlot == 1);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing
                && host.Main.Dynamic!.World.SceneId == 2
                && host.Main.CurrentRecoverySlot == 1);

            AssertThat(host.Main.TitleMenuSnapshot!.LastLoadError).IsNull();
            AssertThat(host.Main.Exploration!.Leader.X).IsEqual(256);
            AssertThat(host.Main.Exploration.Leader.Y).IsEqual(192);
            AssertThat(host.Main.WorldLoadFailureTerminal).IsFalse();

            // Also verify System Menu Load path using seed_save into Slot 2
            PlayerSaveWriteResult write2 = YamlE2ERunner.SeedSaveFromTemplate(
                host.Main, "Templates/c1-yuhang.json", slot: 2, saveNamespace: saveNs);
            AssertThat(write2.Published).IsTrue();

            var menu = host.Main.Menu!;
            host.Tap(Key.Escape);
            await host.Wait(() => menu.Mode == ExplorationMenuMode.MainMenu);
            if (menu.SelectedEntry != 1)
            {
                host.Tap(Key.Down);
                await host.Wait(() => menu.SelectedEntry == 1);
            }
            host.Tap(Key.Enter);
            await host.Wait(() => menu.Mode == ExplorationMenuMode.SystemItems);
            if (menu.SelectedSystemItem != 1)
            {
                host.Tap(Key.Down);
                await host.Wait(() => menu.SelectedSystemItem == 1);
            }
            host.Tap(Key.Enter);
            await host.Wait(() => menu.Mode == ExplorationMenuMode.SystemMenu
                && menu.SystemIntent == ExplorationSystemIntent.Load);
            while (menu.SelectedSaveSlot < 2)
            {
                int cur = menu.SelectedSaveSlot;
                host.Tap(Key.Down);
                await host.Wait(() => menu.SelectedSaveSlot > cur);
            }
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Menu!.Mode == ExplorationMenuMode.Closed
                && host.Main.CurrentRecoverySlot == 2
                && host.Main.Dynamic!.World.SceneId == 2);

            AssertThat(host.Main.WorldLoadFailureTerminal).IsFalse();
            host.AssertHealthy();
        }
        finally
        {
            CleanupSaveNamespace(saveNs);
        }
    }

    [TestCase(Timeout = 30000)]
    public async Task Seed_save_content_identity_mismatch_is_rejected_fail_closed()
    {
        string saveNs = "user://saves-b1-mismatch-" + Guid.NewGuid().ToString("N");
        try
        {
            using var world = SyntheticCampaignFixture.Create()
                .WithScenes(s => { s.Clear(); s.Add(new SyntheticSceneSpec(1, 1)); s.Add(new SyntheticSceneSpec(2, 1)); })
                .Build();
            var config = world.CreateConfiguration(saveDirectory: saveNs, titleMenu: true);

            using var host = new SeedSaveTestHost(config);
            await host.Wait(() => host.Updates >= 1);

            string wrongSha = new('f', 64);
            AssertThat(host.Main.SaveContentIdentity).IsNotNull();
            AssertThat(wrongSha).IsNotEqual(host.Main.SaveContentIdentity!);

            PlayerSaveWriteResult written = YamlE2ERunner.SeedSaveFromTemplate(
                host.Main, "Templates/c1-yuhang.json", slot: 1, saveNamespace: saveNs, contentIdentityOverride: wrongSha);
            AssertThat(written.Published).IsTrue();

            // 1. Real Title Menu Load must reject fail-closed and stay on LoadSlotSelect with LastLoadError.
            // Advance any active intro phases one phase at a time until MainMenu is reached.
            while (host.Main.TitleMenuSnapshot!.Phase != TitleMenuPhase.MainMenu)
            {
                var prevPhase = host.Main.TitleMenuSnapshot.Phase;
                host.Tap(Key.Enter);
                await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase != prevPhase);
            }
            host.Tap(Key.Down);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.SelectedOption == TitleMenuOption.LoadGame);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.LoadSlotSelect);
            host.Tap(Key.Enter);
            await host.Wait(() => !string.IsNullOrEmpty(host.Main.TitleMenuSnapshot!.LastLoadError));

            AssertThat(host.Main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.LoadSlotSelect);
            AssertThat(host.Main.TitleMenuSnapshot.LastLoadError!.Contains("$.contentIdentity", StringComparison.Ordinal)).IsTrue();
            AssertThat(host.Main.CurrentRecoverySlot).IsNull();

            // 2. Enter New Game, then attempt to load mismatched Slot 1 via REAL System Menu -> fail-closed terminal.
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.MainMenu);
            host.Tap(Key.Up);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.SelectedOption == TitleMenuOption.NewGame);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing
                && !host.Main.Dynamic!.World.EnteringScene);
            AssertThat(host.Main.Dynamic!.World.SceneId).IsEqual(1);

            var menu = host.Main.Menu!;
            host.Tap(Key.Escape);
            await host.Wait(() => menu.Mode == ExplorationMenuMode.MainMenu);
            if (menu.SelectedEntry != 1)
            {
                host.Tap(Key.Down);
                await host.Wait(() => menu.SelectedEntry == 1);
            }
            host.Tap(Key.Enter);
            await host.Wait(() => menu.Mode == ExplorationMenuMode.SystemItems);
            if (menu.SelectedSystemItem != 1)
            {
                host.Tap(Key.Down);
                await host.Wait(() => menu.SelectedSystemItem == 1);
            }
            host.Tap(Key.Enter);
            await host.Wait(() => menu.Mode == ExplorationMenuMode.SystemMenu
                && menu.SystemIntent == ExplorationSystemIntent.Load);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldLoadFailureTerminal);

            AssertThat(host.Main.WorldLoadFailureTerminal).IsTrue();
            AssertThat(host.Main.WorldLoadFailure!.Contains("$.contentIdentity", StringComparison.Ordinal)).IsTrue();
            AssertThat(host.Main.Dynamic.World.SceneId).IsEqual(1);
            AssertThat(host.Main.CurrentRecoverySlot).IsNull();
            host.AssertHealthy();
        }
        finally
        {
            CleanupSaveNamespace(saveNs);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task StateProbe_captures_and_evaluates_perf_monitors()
    {
        using var world = SyntheticCampaignFixture.Create()
            .WithScenes(s => { s.Clear(); s.Add(new SyntheticSceneSpec(1, 1)); s.Add(new SyntheticSceneSpec(2, 1)); })
            .Build();
        var config = world.CreateConfiguration(titleMenu: false);
        using var host = new SeedSaveTestHost(config);
        await host.Wait(() => host.Updates >= 1);

        ProbeSnapshot snap = ProbeSnapshot.Capture(host.Main, host.Updates);
        AssertThat(snap.PerfStaticMemoryBytes > 0).IsTrue();
        AssertThat(snap.PerfOrphanNodeCount >= 0).IsTrue();
        AssertThat(snap.PerfNodeCount >= 1).IsTrue();
        AssertThat(snap.PerfVideoMemBytes >= 0).IsTrue();
        AssertThat(snap.PerfGcHeapBytes > 0).IsTrue();

        AssertThat(snap.Evaluate(
            "perf.staticMemoryBytes > 0 && perf.orphanNodeCount >= 0 && perf.nodeCount >= 1 && perf.videoMemBytes >= 0 && perf.gcHeapBytes > 0",
            out _)).IsTrue();
        host.AssertHealthy();
    }

    private static void CleanupSaveNamespace(string saveNamespace)
    {
        string path = ProjectSettings.GlobalizePath(saveNamespace);
        if (Directory.Exists(path))
            Directory.Delete(path, true);
    }

    private sealed class SyntheticTwoSceneWorldFixture : IDisposable
    {
        public const string FakeSha = "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";
        public string RootUri { get; }
        public string ManifestUri => RootUri + "/WorldManifest.tres";

        public SyntheticTwoSceneWorldFixture()
        {
            RootUri = "res://Assets/RuntimeTests/b1-seed-world-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(RootUri));

            var pal0Day = new PalPalette
            {
                PaletteId = 0, Lighting = "day", SelectedLighting = "day",
                Rgb = Enumerable.Range(0, 768).Select(i => (byte)(i & 255)).ToArray(),
            };
            Save(pal0Day, "Palettes/Palette-0.tres");

            var map1 = SaveMap(1);
            var sprites = new Dictionary<int, PalSprite>();
            var spriteUris = new Godot.Collections.Dictionary<int, string>();
            foreach (int sid in new[] { 1, 2, 3, 4, 5, 6, 10 })
            {
                string rel = $"Sprites/Sprite-{sid}.tres";
                sprites[sid] = SaveSprite(sid, rel);
                spriteUris[sid] = RootUri + "/" + rel;
            }

            var globalObjs = new[]
            {
                new PalGlobalEventObject
                {
                    OwnerId = 1, X = 144, Y = 120, State = 1, VanishTime = 0, Layer = 0,
                    TriggerMode = 1, TriggerEntry = 0, SpriteId = 10, SpriteFrames = 1, Direction = 0, CurrentFrame = 0,
                }
            };
            Save(new PalGlobalEventObjects { FormatVersion = 1, SourceIdentity = FakeSha, Objects = globalObjs }, "GlobalEventObjects.tres");

            string commandsJson = """[{"op":"end","mode":"keep","label":"L0000","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}]""";
            string indexText = """
                {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":1,"byteLength":8,"sha256":"eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee"},"files":["world"]}
                """;
            string fileText = $$"""
                {"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":{{commandsJson}}}
                """;
            var archive = new PalEventArchive
            {
                FormatVersion = 1, SourceIdentity = FakeSha, InstructionCount = 1, IndexText = indexText,
            };
            archive.EventFiles["world"] = fileText;
            Save(archive, "EventArchive.tres");

            var scene1 = new PalSceneData
            {
                SceneId = 1, MapId = 1, WScriptOnEnter = 0, WScriptOnTeleport = 0,
                WEventObjectIndex = 0, NextEventObjectIndex = 1, BundleSha256 = FakeSha,
                SpriteIds = [10], Map = map1, Palette = pal0Day,
            };
            scene1.Sprites.Add(sprites[10]);
            Save(scene1, "Scenes/Scene-1.tres");

            var scene2 = new PalSceneData
            {
                SceneId = 2, MapId = 1, WScriptOnEnter = 0, WScriptOnTeleport = 0,
                WEventObjectIndex = 1, NextEventObjectIndex = 1, BundleSha256 = FakeSha,
                SpriteIds = [], Map = map1, Palette = pal0Day,
            };
            Save(scene2, "Scenes/Scene-2.tres");

            var baseline = new PalWorldNewGameBaseline
            {
                FormatVersion = 1, SceneId = 1, EnteringScene = true,
                PartyOffsetX = 160, PartyOffsetY = 112, PartyRoleIds = [0],
            };
            for (int r = 0; r < 6; r++)
            {
                baseline.Roles.Add(new PalWorldRoleBaseline
                {
                    RoleId = r, SpriteNum = r + 1, Level = r + 1, MaxHp = 100, Hp = 100, MaxMp = 50, Mp = 50,
                    Equipment = new int[6], AttackStrength = 20, MagicStrength = 15, Defense = 10,
                    Dexterity = 12, FleeRate = 10, WalkFrames = 3, Magic = [],
                });
            }

            var manifest = new PalWorldManifest
            {
                FormatVersion = 1,
                BundleSha256 = FakeSha,
                ScenesSelection = "1,2",
                TotalSceneCount = 2,
                SelectedSceneIds = [1, 2],
                DefaultPaletteId = 0,
                DefaultLighting = "day",
                SpriteUris = spriteUris,
                PartyRoleSpriteIds = [1, 2, 3, 4, 5, 6],
                PartyRoleWalkFrames = [3, 3, 3, 3, 3, 3],
                PartyRoleNameWords = [0, 0, 0, 0, 0, 0],
                FollowerSpriteIds = [],
                GlobalEventObjectsUri = RootUri + "/GlobalEventObjects.tres",
                EventArchiveUri = RootUri + "/EventArchive.tres",
                NewGameBaseline = baseline,
            };
            manifest.PaletteUris[0] = RootUri + "/Palettes/Palette-0.tres";
            manifest.Maps.Add(new PalWorldMapRecord { MapId = 1, MapResourceUri = RootUri + "/Maps/Map-1.tres", TilesResourceUri = RootUri + "/Tiles/Tiles-1.tres" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 1, MapId = 1, WScriptOnEnter = 0, WScriptOnTeleport = 0, WEventObjectIndex = 0, NextEventObjectIndex = 1, Selected = true, SpriteIds = [10], SceneResourceUri = RootUri + "/Scenes/Scene-1.tres" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 2, MapId = 1, WScriptOnEnter = 0, WScriptOnTeleport = 0, WEventObjectIndex = 1, NextEventObjectIndex = 1, Selected = true, SpriteIds = [], SceneResourceUri = RootUri + "/Scenes/Scene-2.tres" });
            Save(manifest, "WorldManifest.tres");
        }

        private PalMap SaveMap(int mapId)
        {
            var tiles = new PalTiles { MapId = mapId };
            for (int f = 0; f < 2; f++)
            {
                var img = Image.CreateEmpty(32, 15, false, Image.Format.Rgba8);
                img.Fill(new Color(0.2f, 0.3f, 0.4f, 1f));
                tiles.Frames.Add(new PalFrame
                {
                    Index = f, Width = 32, Height = 15,
                    Indices = new byte[32 * 15], Alpha = Enumerable.Repeat((byte)255, 32 * 15).ToArray(),
                    Texture = ImageTexture.CreateFromImage(img),
                });
            }
            Save(tiles, $"Tiles/Tiles-{mapId}.tres");
            const int cells = 16384;
            var topFrames = new int[cells];
            Array.Fill(topFrames, -1);
            var map = new PalMap
            {
                MapId = mapId, Width = 64, Height = 128, HalfRows = 2,
                DecodedByteLength = 65536, CellOrder = "[y,x,h]",
                RawCells = new long[cells], BottomFrames = new int[cells],
                TopFrames = topFrames, BottomHeights = new int[cells],
                TopHeights = new int[cells], Blocked = new byte[cells],
                Tiles = tiles,
            };
            Save(map, $"Maps/Map-{mapId}.tres");
            return map;
        }

        private PalSprite SaveSprite(int spriteId, string relativePath)
        {
            var sprite = new PalSprite { SpriteId = spriteId, DecodedByteLength = 256, FrameCount = 12 };
            for (int f = 0; f < 12; f++)
            {
                var img = Image.CreateEmpty(16, 24, false, Image.Format.Rgba8);
                img.Fill(new Color(0.7f, 0.5f, 0.3f, 1f));
                sprite.Frames.Add(new PalFrame
                {
                    Index = f, Width = 16, Height = 24,
                    Indices = new byte[16 * 24], Alpha = Enumerable.Repeat((byte)255, 16 * 24).ToArray(),
                    Texture = ImageTexture.CreateFromImage(img),
                });
            }
            Save(sprite, relativePath);
            return sprite;
        }

        private void Save(Resource res, string relativePath)
        {
            string full = ProjectSettings.GlobalizePath(RootUri + "/" + relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            if (ResourceSaver.Save(res, RootUri + "/" + relativePath) != Error.Ok)
                throw new IOException("Could not save synthetic fixture resource: " + relativePath);
        }

        public void Dispose()
        {
            string disk = ProjectSettings.GlobalizePath(RootUri);
            if (Directory.Exists(disk)) Directory.Delete(disk, true);
        }
    }

    private sealed class SeedSaveTestHost : IDisposable
    {
        private readonly ISceneRunner runner;
        public Main Main { get; }
        public List<string> Failures { get; } = [];
        public int Updates { get; private set; }

        public SeedSaveTestHost(GameSceneConfiguration selection)
        {
            Main = new Main();
            Main.Configure(selection);
            Main.Failed += OnFailed;
            Main.UpdateCompleted += OnUpdated;
            try { runner = ISceneRunner.Load(Main, autoFree: true); }
            catch
            {
                Main.Failed -= OnFailed;
                Main.UpdateCompleted -= OnUpdated;
                if (GodotObject.IsInstanceValid(Main)) Main.Free();
                throw;
            }
        }

        private void OnFailed(string msg) => Failures.Add(msg);
        private void OnUpdated() => Updates++;

        public void AssertHealthy()
        {
            AssertThat(Main.Failure).IsNull();
            AssertThat(Failures.Count).IsEqual(0);
        }

        public void Tap(Key key)
        {
            runner.SimulateKeyPress(key);
            runner.SimulateKeyRelease(key);
        }

        public async Task Wait(Func<bool> predicate, int timeoutMs = 8000)
        {
            ulong start = Time.GetTicksMsec();
            while (!predicate())
            {
                AssertHealthy();
                if (Time.GetTicksMsec() - start > (ulong)timeoutMs)
                    throw new TimeoutException($"Timed out after {timeoutMs}ms; updates={Updates}; failure={Main.Failure}");
                await runner.AwaitIdleFrame();
            }
            AssertHealthy();
        }

        public void Dispose()
        {
            Main.Failed -= OnFailed;
            Main.UpdateCompleted -= OnUpdated;
            runner.Dispose();
        }
    }
}
