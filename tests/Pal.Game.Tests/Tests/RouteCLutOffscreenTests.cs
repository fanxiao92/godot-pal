using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Pal.Game.Rendering;
using Pal.Game.Resources;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M9-4 (#309) Headless integration tests for Route C 8-bit indexed RG8 + 256x1 RGBA8 LUT
/// and 320x200 offscreen compositing pipeline:
/// - Background vs Sprite/Cover layer separation (PAL_ApplyWave isolated to BgIndexViewport)
/// - 1 KB LUT updates and UI _activePalette[index] synchronization (zero changes to Scripts/Resources/*.tres)
/// - 0x00A6/0x008E pure-GPU / headless-guarded backup &amp; restore with zero dummy-renderer errors
/// - 0x0071 waveScreen, 0x0035 shakeScreen, 0x0073/0x009B 16-level 6-phase interlaced fade
/// - 0x0050/0x0051/0x0053/0x0054 NeedToFadeIn gating, 0x008B setPalette, 0x0080 toggleDayNightPalette, 0x008C colorFade.</summary>
[TestSuite, RequireGodotRuntime, GodotExceptionMonitor]
[TestCategory("Rendering")]
public class RouteCLutOffscreenTests
{
    [TestCase(Timeout = 15000)]
    public async Task Compositor_builds_rg8_textures_separates_background_from_foreground_and_handles_headless_backup_restore_without_error()
    {
        var bgFrame = new PalFrame
        {
            Index = 0,
            Width = 32,
            Height = 15,
            Indices = Enumerable.Repeat((byte)0x24, 32 * 15).ToArray(),
            Alpha = Enumerable.Repeat((byte)255, 32 * 15).ToArray(),
        };
        var spriteFrame = new PalFrame
        {
            Index = 1,
            Width = 16,
            Height = 24,
            Indices = Enumerable.Repeat((byte)0x6E, 16 * 24).ToArray(),
            Alpha = Enumerable.Repeat((byte)255, 16 * 24).ToArray(),
        };

        var bgTex = PalIndexedTextureFactory.CreateRg8FromFrame(bgFrame);
        var fgTex = PalIndexedTextureFactory.CreateRg8FromFrame(spriteFrame);
        AssertThat(bgTex.GetWidth()).IsEqual(32);
        AssertThat(bgTex.GetHeight()).IsEqual(15);
        AssertThat(fgTex.GetWidth()).IsEqual(16);
        AssertThat(fgTex.GetHeight()).IsEqual(24);

        var compositor = new PalOffscreenCompositor();
        using var runner = ISceneRunner.Load(compositor, autoFree: true);
        AssertThat(compositor.IsNodeReady()).IsTrue();

        AssertThat(compositor.BgIndexViewport.Size).IsEqual(new Vector2I(320, 200));
        AssertThat(compositor.CompositeIndexViewport.Size).IsEqual(new Vector2I(320, 200));
        AssertThat(compositor.BackupIndexViewport.Size).IsEqual(new Vector2I(320, 200));
        AssertThat(compositor.FinalDisplay.Size).IsEqual(new Vector2(320, 200));

        // 1 KB LUT update keeps PaletteRgb and UI Color[] views synchronized
        var palette = Enumerable.Range(0, 256)
            .Select(i => new PaletteRgb((byte)i, (byte)((i * 3) & 255), (byte)(255 - i)))
            .ToArray();
        compositor.Palette.SetPalette(palette);
        AssertThat(compositor.Palette.LutUpdateCount).IsEqual(1);
        AssertThat(compositor.Palette.ActivePalette[0x24]).IsEqual(new PaletteRgb(0x24, (byte)((0x24 * 3) & 255), (byte)(255 - 0x24)));
        AssertThat(Mathf.RoundToInt(compositor.Palette.ActiveColors[0x24].R * 255f)).IsEqual(0x24);

        // Background vs Leader/Object/Cover split: only Background goes to BgIndexViewport (affected by wave)
        var plan = new StaticScenePlan(0, 0, 0, 0,
        [
            new(SceneDrawSource.Background, 1, 0, 0, 0, 0, 0),
            new(SceneDrawSource.Background, 1, 0, 32, 0, 0, 0),
            new(SceneDrawSource.Leader, 1, 1, 140, 80, 100, 0),
            new(SceneDrawSource.Object, 10, 1, 160, 80, 104, 0),
            new(SceneDrawSource.Cover, 1, 0, 152, 84, 110, 1),
        ]);
        using var drawn = CanvasDraw.Observe(
            compositor.BgIndexViewport.GetNode<PalIndexedDrawLayer>("BgIndexLayer"),
            compositor.CompositeIndexViewport.GetNode<PalIndexedDrawLayer>("ForegroundIndexLayer"));
        compositor.SubmitScenePlan(plan, cmd => cmd.Source == SceneDrawSource.Background ? bgTex : fgTex);
        AssertThat(compositor.BackgroundCommandCount).IsEqual(2);
        AssertThat(compositor.ForegroundCommandCount).IsEqual(3);

        // Wave, shake, battle color-shift material, and pure-GPU / headless-guarded backup & restore
        compositor.SetWave(12, 7);
        AssertThat(compositor.WaveLevel).IsEqual(12);
        AssertThat(compositor.WavePhase).IsEqual(7);

        compositor.SetShakeOffsetY(-4);
        AssertThat(compositor.ShakeOffsetY).IsEqual(-4);

        var shiftedMat = compositor.CreateIndexedMaterial(colorShift: 6);
        AssertThat(shiftedMat.GetShaderParameter("color_shift").AsInt32()).IsEqual(6);

        // RestoreScreen before BackupScreen (!HasBackup) must be a safe no-op so an uninitialized black backup is never sampled (#372)
        AssertThat(compositor.HasBackup).IsFalse();
        compositor.RestoreScreen();
        AssertThat(compositor.IsShowingBackup).IsFalse();
        AssertThat(compositor.FadeStep).IsEqual(-1);
        AssertThat(compositor.RestoreCount).IsEqual(0);

        compositor.BackupScreen();
        AssertThat(compositor.HasBackup).IsTrue();
        AssertThat(compositor.BackupCount).IsEqual(1);

        compositor.RestoreScreen();
        AssertThat(compositor.IsShowingBackup).IsTrue();
        AssertThat(compositor.FadeStep).IsEqual(-2);
        AssertThat(compositor.RestoreCount).IsEqual(1);

        compositor.SetFadeStep(18);
        AssertThat(compositor.FadeStep).IsEqual(18);
        AssertThat(compositor.IsShowingBackup).IsFalse();

        compositor.SetFadeStep(-1);
        await drawn.WaitAsync();
        AssertThat(compositor.FadeStep).IsEqual(-1);
    }

    [TestCase(Timeout = 30000)]
    public async Task World_host_wires_wave_shake_backup_restore_and_interlaced_fade_scene_on_RouteC_compositor()
    {
        // Scene 1 onEnter (L0001):
        //   L0001: waveScreen level=8, progression=1 (0x0071)
        //   L0002: shakeScreen times=3, level=4 (0x0035)
        //   L0003: backupScreen (0x00A6)
        //   L0004: restoreScreen (0x008E)
        //   L0005: end keep
        // Object 1 Search trigger (L0006):
        //   L0006: fadeScene speed=0 (0x0073 -> 72 substeps x 10ms = 720ms)
        //   L0007: end keep
        using var fixture = new RouteCWorldFixture(
            scene1OnEnter: 1,
            obj1Trigger: 6,
            commandsJson: BuildWaveShakeBackupFadeCommands());

        string saveRoot = "user://m9-routec-effects-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "en",
            saveDirectory: saveRoot,
            battleSeed: 11);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            host.AssertHealthy();
            var compositor = host.Main.WorldCompositor!;
            AssertThat(compositor).IsNotNull();

            bool sawNonZeroShake = false;
            bool sawRestoredBackup = false;
            int maxObservedWaveLevel = 0;
            void SampleEffects()
            {
                if (compositor.ShakeOffsetY != 0) sawNonZeroShake = true;
                if (compositor.IsShowingBackup) sawRestoredBackup = true;
                if (compositor.WaveLevel > maxObservedWaveLevel) maxObservedWaveLevel = compositor.WaveLevel;
            }
            host.Main.UpdateCompleted += SampleEffects;
            try
            {
                // Wait for onEnter to finish returning to Exploring and shake to finish returning to 0
                await host.Wait(() => compositor.BackupCount >= 1
                    && compositor.RestoreCount >= 1
                    && host.Main.Dynamic!.World.ShakeTime == 0
                    && compositor.ShakeOffsetY == 0
                    && host.Main.Dynamic.Phase == DynamicEventPhase.Exploring
                    && host.Main.Dynamic.Trigger is null);
            }
            finally
            {
                host.Main.UpdateCompleted -= SampleEffects;
            }

            AssertThat(compositor.BackgroundCommandCount).IsGreater(0);
            AssertThat(compositor.ForegroundCommandCount).IsGreater(0);
            AssertThat(maxObservedWaveLevel).IsGreaterEqual(8);
            AssertThat(sawNonZeroShake).IsTrue();
            AssertThat(sawRestoredBackup).IsTrue();
            AssertThat(compositor.HasBackup).IsTrue();

            // Trigger 0x0073 fadeScene(speed=0) on Object 1 and observe fade_step advancing through 0..71 -> -1
            bool sawFadeSceneTransition = false;
            int maxFadeStep = -1;
            void SampleFade()
            {
                if (host.Main.ActiveWorldTransition?.Spec.Kind == ScreenTransitionKind.FadeScene)
                    sawFadeSceneTransition = true;
                if (compositor.FadeStep > maxFadeStep)
                    maxFadeStep = compositor.FadeStep;
            }
            host.Main.UpdateCompleted += SampleFade;
            try
            {
                int backupsBefore = compositor.BackupCount;
                host.Tap(Key.Enter);
                await host.Wait(() => sawFadeSceneTransition, maxFrames: 240);
                await host.Wait(() => host.Main.ActiveWorldTransition is null && compositor.FadeStep == -1, maxFrames: 400);
                AssertThat(compositor.BackupCount).IsGreater(backupsBefore);
            }
            finally
            {
                host.Main.UpdateCompleted -= SampleFade;
            }

            AssertThat(sawFadeSceneTransition).IsTrue();
            AssertThat(maxFadeStep).IsGreaterEqual(0);
            host.AssertHealthy();
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 45000)]
    public async Task World_host_wires_NeedToFadeIn_gating_day_night_setPalette_and_colorFade_through_LUT()
    {
        // Scene 1 onEnter (L0001):
        //   L0001: fadeOut delay=1 (0x0050 -> sets NeedToFadeIn=true, fades LUT to black)
        //   L0002: useNightPalette (0x0054 -> gated by NeedToFadeIn, must NOT flash LUT)
        //   L0003: fadeIn delay=1 (0x0051 -> clears NeedToFadeIn, fades LUT into Palette 0 Night)
        //   L0004: end keep
        // Object 1 Search trigger (L0005):
        //   L0005: setPalette paletteId=1 (0x008B -> immediate day-half LUT switch to Palette 1)
        //   L0006: toggleDayNightPalette paletteOnly=1 (0x0080 -> 32 steps x 25ms)
        //   L0007: colorFade color=15, delay=1, fromColor=0 (0x008C -> 64 steps x 10ms monochrome fade)
        //   L0008: end keep
        using var fixture = new RouteCWorldFixture(
            scene1OnEnter: 1,
            obj1Trigger: 5,
            commandsJson: BuildPaletteTransitionCommands());

        string saveRoot = "user://m9-routec-palette-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "en",
            saveDirectory: saveRoot,
            battleSeed: 13);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            host.AssertHealthy();
            var compositor = host.Main.WorldCompositor!;
            int initialLutUpdates = compositor.Palette.LutUpdateCount;

            bool sawFadeOut = false;
            bool sawFadeIn = false;
            void SampleOpening()
            {
                var kind = host.Main.ActiveWorldTransition?.Spec.Kind;
                if (kind == ScreenTransitionKind.FadeOut) sawFadeOut = true;
                if (kind == ScreenTransitionKind.FadeIn) sawFadeIn = true;
            }
            host.Main.UpdateCompleted += SampleOpening;
            try
            {
                await host.Wait(() => sawFadeIn && host.Main.ActiveWorldTransition is null
                    && !host.Main.Dynamic!.World.NeedToFadeIn
                    && host.Main.WorldAppliedNightPalette
                    && host.Main.Dynamic.Phase == DynamicEventPhase.Exploring
                    && host.Main.Dynamic.Trigger is null, maxFrames: 500);
            }
            finally
            {
                host.Main.UpdateCompleted -= SampleOpening;
            }

            AssertThat(sawFadeOut).IsTrue();
            AssertThat(sawFadeIn).IsTrue();
            AssertThat(compositor.Palette.LutUpdateCount).IsGreater(initialLutUpdates + 2);
            // Verify LUT landed on Palette 0 Night entry 15 (distinct from Day)
            AssertThat(compositor.Palette.ActivePalette[15]).IsEqual(fixture.Palette0NightEntry15);

            // Search Object 1 -> runs 0x008B setPalette(1) -> 0x0080 toggleDayNightPalette -> 0x008C colorFade(15, 1, 0)
            bool sawToggleDayNight = false;
            bool sawColorFade = false;
            int lutBeforeTrigger = compositor.Palette.LutUpdateCount;
            void SampleTrigger()
            {
                var kind = host.Main.ActiveWorldTransition?.Spec.Kind;
                if (kind == ScreenTransitionKind.ToggleDayNightPalette) sawToggleDayNight = true;
                if (kind == ScreenTransitionKind.ColorFade) sawColorFade = true;
            }
            host.Main.UpdateCompleted += SampleTrigger;
            try
            {
                host.Tap(Key.Enter);
                await host.Wait(() => sawColorFade && host.Main.ActiveWorldTransition is null
                    && host.Main.Dynamic!.Trigger is null, maxFrames: 600);
            }
            finally
            {
                host.Main.UpdateCompleted -= SampleTrigger;
            }

            AssertThat(sawToggleDayNight).IsTrue();
            AssertThat(sawColorFade).IsTrue();
            AssertThat(host.Main.WorldAppliedPaletteId).IsEqual(1);
            AssertThat(compositor.Palette.LutUpdateCount).IsGreater(lutBeforeTrigger + 4);
            // After monochrome colorFade(color=15, fromColor=0), every LUT entry converges to targetPalette[15]
            AssertThat(compositor.Palette.ActivePalette[0]).IsEqual(compositor.Palette.ActivePalette[15]);
            AssertThat(compositor.Palette.ActivePalette[200]).IsEqual(compositor.Palette.ActivePalette[15]);
            host.AssertHealthy();
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    private static string BuildWaveShakeBackupFadeCommands()
    {
        var cmds = new JsonArray();
        const int total = 8;
        AddCmd(cmds, 0, 0x0000, """{"op":"end","mode":"keep"}""", total);
        AddCmd(cmds, 1, 0x0071, """{"op":"waveScreen","level":8,"progression":1}""", total);
        AddCmd(cmds, 2, 0x0035, """{"op":"shakeScreen","times":3,"level":4}""", total);
        AddCmd(cmds, 3, 0x00A6, """{"op":"backupScreen"}""", total);
        AddCmd(cmds, 4, 0x008E, """{"op":"restoreScreen"}""", total);
        AddCmd(cmds, 5, 0x0000, """{"op":"end","mode":"keep"}""", total);
        AddCmd(cmds, 6, 0x0073, """{"op":"fadeScene","speed":0}""", total);
        AddCmd(cmds, 7, 0x0000, """{"op":"end","mode":"keep"}""", total);
        return cmds.ToJsonString();
    }

    private static string BuildPaletteTransitionCommands()
    {
        var cmds = new JsonArray();
        const int total = 9;
        AddCmd(cmds, 0, 0x0000, """{"op":"end","mode":"keep"}""", total);
        AddCmd(cmds, 1, 0x0050, """{"op":"fadeOut","delay":1}""", total);
        AddCmd(cmds, 2, 0x0054, """{"op":"useNightPalette"}""", total);
        AddCmd(cmds, 3, 0x0051, """{"op":"fadeIn","delay":1}""", total);
        AddCmd(cmds, 4, 0x0000, """{"op":"end","mode":"keep"}""", total);
        AddCmd(cmds, 5, 0x008B, """{"op":"setPalette","paletteId":1}""", total);
        AddCmd(cmds, 6, 0x0080, """{"op":"toggleDayNightPalette","paletteOnly":1}""", total);
        AddCmd(cmds, 7, 0x008C, """{"op":"colorFade","color":15,"delay":1,"fromColor":0}""", total);
        AddCmd(cmds, 8, 0x0000, """{"op":"end","mode":"keep"}""", total);
        return cmds.ToJsonString();
    }

    private static void AddCmd(JsonArray cmds, int index, int opcode, string bodyJson, int total)
    {
        var node = JsonNode.Parse(bodyJson)!.AsObject();
        node["label"] = $"L{index:D4}";
        node["next"] = index == total - 1 ? null : $"L{index + 1:D4}";
        node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""")!;
        cmds.Add(node);
    }

    private static void CleanupNamespace(string saveRoot)
    {
        string path = ProjectSettings.GlobalizePath(saveRoot);
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    private sealed class RouteCWorldFixture : IDisposable
    {
        private const string FakeSha = "2222222222222222222222222222222222222222222222222222222222222222";
        public string AssetRootUri { get; } = "res://Assets/RuntimeTests/RouteC-" + Guid.NewGuid().ToString("N");
        public string RootUri => AssetRootUri + "/World";
        public string ManifestUri => RootUri + "/WorldManifest.tres";
        public PaletteRgb Palette0NightEntry15 { get; }

        public RouteCWorldFixture(int scene1OnEnter, int obj1Trigger, string commandsJson)
        {
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(RootUri));

            // Palette 0 Day/Night + Palette 1 Day/Night (distinct RGB so LUT changes are verifiable)
            byte[] pal0DayRgb = Enumerable.Range(0, 256).SelectMany(i => new[] { (byte)Math.Min(255, i), (byte)120, (byte)80 }).ToArray();
            byte[] pal0NightRgb = Enumerable.Range(0, 256).SelectMany(i => new[] { (byte)(i / 3), (byte)36, (byte)160 }).ToArray();
            byte[] pal1DayRgb = Enumerable.Range(0, 256).SelectMany(i => new[] { (byte)200, (byte)Math.Min(255, i), (byte)48 }).ToArray();
            byte[] pal1NightRgb = Enumerable.Range(0, 256).SelectMany(i => new[] { (byte)64, (byte)(i / 2), (byte)192 }).ToArray();

            Palette0NightEntry15 = new PaletteRgb(pal0NightRgb[15 * 3], pal0NightRgb[15 * 3 + 1], pal0NightRgb[15 * 3 + 2]);

            var pal0Day = Save(new PalPalette { PaletteId = 0, Lighting = "day", SelectedLighting = "day", Rgb = pal0DayRgb }, "Palettes/Palette-0.tres");
            Save(new PalPalette { PaletteId = 0, Lighting = "night", SelectedLighting = "night", Rgb = pal0NightRgb }, "Palettes/Palette-0-night.tres");
            Save(new PalPalette { PaletteId = 1, Lighting = "day", SelectedLighting = "day", Rgb = pal1DayRgb }, "Palettes/Palette-1.tres");
            Save(new PalPalette { PaletteId = 1, Lighting = "night", SelectedLighting = "night", Rgb = pal1NightRgb }, "Palettes/Palette-1-night.tres");

            var map1 = SaveMap(1);
            var spriteUris = new Godot.Collections.Dictionary<int, string>();
            var sprites = new Dictionary<int, PalSprite>();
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
                    TriggerMode = 1, TriggerEntry = obj1Trigger, SpriteId = 10, SpriteFrames = 1, Direction = 0, CurrentFrame = 0,
                }
            };
            Save(new PalGlobalEventObjects { FormatVersion = 1, SourceIdentity = FakeSha, Objects = globalObjs }, "GlobalEventObjects.tres");

            var parsedCmds = JsonNode.Parse(commandsJson)!.AsArray();
            int instructionCount = parsedCmds.Count;
            string indexText = $$"""
                {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{instructionCount}},"byteLength":{{instructionCount * 8}},"sha256":"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc"},"files":["world"]}
                """;
            string fileText = $$"""
                {"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":{{commandsJson}}}
                """;
            var archive = new PalEventArchive
            {
                FormatVersion = 1,
                SourceIdentity = FakeSha,
                InstructionCount = instructionCount,
                IndexText = indexText,
            };
            archive.EventFiles["world"] = fileText;
            Save(archive, "EventArchive.tres");

            var scene1 = new PalSceneData
            {
                SceneId = 1, MapId = 1, WScriptOnEnter = scene1OnEnter, WScriptOnTeleport = 0,
                WEventObjectIndex = 0, NextEventObjectIndex = 1, BundleSha256 = FakeSha,
                SpriteIds = [10], Map = map1, Palette = pal0Day,
            };
            scene1.Sprites.Add(sprites[10]);
            Save(scene1, "Scenes/Scene-1.tres");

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
                ScenesSelection = "1",
                TotalSceneCount = 1,
                SelectedSceneIds = [1],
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
            manifest.NightPaletteUris[0] = RootUri + "/Palettes/Palette-0-night.tres";
            manifest.PaletteUris[1] = RootUri + "/Palettes/Palette-1.tres";
            manifest.NightPaletteUris[1] = RootUri + "/Palettes/Palette-1-night.tres";
            manifest.Maps.Add(new PalWorldMapRecord { MapId = 1, MapResourceUri = RootUri + "/Maps/Map-1.tres", TilesResourceUri = RootUri + "/Tiles/Tiles-1.tres" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 1, MapId = 1, WScriptOnEnter = scene1OnEnter, WScriptOnTeleport = 0, WEventObjectIndex = 0, NextEventObjectIndex = 1, Selected = true, SpriteIds = [10], SceneResourceUri = RootUri + "/Scenes/Scene-1.tres" });
            Save(manifest, "WorldManifest.tres");
            Pal.Game.Tests.Synthetic.SyntheticCampaignFixture.EnsureMissingDomains(AssetRootUri);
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
                    Indices = Enumerable.Repeat((byte)(0x10 + f), 32 * 15).ToArray(),
                    Alpha = Enumerable.Repeat((byte)255, 32 * 15).ToArray(),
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
                Tiles = tiles,
                RawCells = new long[cells], BottomFrames = new int[cells], TopFrames = topFrames,
                BottomHeights = new int[cells], TopHeights = new int[cells], Blocked = new byte[cells],
            };
            return Save(map, $"Maps/Map-{mapId}.tres");
        }

        private PalSprite SaveSprite(int spriteId, string rel)
        {
            var sprite = new PalSprite { SpriteId = spriteId, DecodedByteLength = 256, FrameCount = 12 };
            for (int f = 0; f < 12; f++)
            {
                var img = Image.CreateEmpty(16, 24, false, Image.Format.Rgba8);
                img.Fill(new Color(0.5f, 0.5f, 0.5f, 1f));
                sprite.Frames.Add(new PalFrame
                {
                    Index = f, SourceOffset = f * 16, Width = 16, Height = 24,
                    Indices = Enumerable.Repeat((byte)(0x40 + f), 16 * 24).ToArray(),
                    Alpha = Enumerable.Repeat((byte)255, 16 * 24).ToArray(),
                    Texture = ImageTexture.CreateFromImage(img),
                });
            }
            return Save(sprite, rel);
        }

        private T Save<T>(T resource, string rel) where T : Resource
        {
            string uri = RootUri + "/" + rel;
            string full = ProjectSettings.GlobalizePath(uri);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var err = ResourceSaver.Save(resource, uri);
            if (err != Error.Ok) throw new InvalidOperationException($"Failed to save {uri}: {err}");
            resource.SetPathCache(uri);
            return resource;
        }

        public void Dispose()
        {
            string full = ProjectSettings.GlobalizePath(AssetRootUri);
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    }
}
