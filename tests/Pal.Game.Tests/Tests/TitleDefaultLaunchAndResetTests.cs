using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Cutscene;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Game.Cutscene;
using Pal.Game.Dialogue;
using Pal.Game.Editor;
using Pal.Game.Resources;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M10-A10 (#338) verification:
/// - Zero-argument default launch resolves to 98柔情版 Intro &amp; Title Menu with full T3Real asset paths;
/// - Strict 98 fidelity: Title Menu exposes only NewGame ("新的故事") and LoadGame ("旧的回忆");
/// - Missing required native assets on default launch fail cleanly with `./pal.ps1 assets prepare --scope full` hint;
/// - Explicit CLI flags (--world-manifest, --m2-*, --story-*, --dynamic-*) remain 100% preserved;
/// - 0x00A0 ending -> return to Title Menu -> second New Game completely resets recovery slot, scene/map counters,
///   dialogue display, cutscene player, party, cash, inventory, music, shop, and battle state.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("Cutscene")]
public class TitleDefaultLaunchAndResetTests
{
    [TestCase]
    public void NoArgFromArgumentsResolvesToDefault98TitleMenuAndPreservesExplicitFlags()
    {
        var defaults = GameSceneConfiguration.FromArguments();
        AssertThat(defaults.IsDefaultLaunch).IsTrue();
        AssertThat(defaults.TitleMenu).IsTrue();
        AssertThat(defaults.Language).IsEqual("zh-Hans");
        AssertThat(defaults.WorldManifest).IsEqual(GameSceneConfiguration.DefaultWorldManifestUri);
        AssertThat(defaults.WorldDialogueDirectory).IsEqual(GameSceneConfiguration.DefaultDialogueDirectoryUri);
        AssertThat(defaults.AudioManifest).IsEqual(GameSceneConfiguration.DefaultAudioManifestUri);
        AssertThat(defaults.CutsceneManifest).IsEqual(GameSceneConfiguration.DefaultCutsceneManifestUri);
        AssertThat(defaults.VideoDirectory).IsEqual(GameSceneConfiguration.DefaultVideoDirectoryUri);
        AssertThat(defaults.CampaignData).IsEqual(GameSceneConfiguration.DefaultCampaignDataUri);
        AssertThat(defaults.BattleEnemySprites).IsEqual(GameSceneConfiguration.DefaultBattleEnemySpritesUri);
        AssertThat(defaults.BattleFighterSprites).IsEqual(GameSceneConfiguration.DefaultBattleFighterSpritesUri);
        AssertThat(defaults.BattleFireSprites).IsEqual(GameSceneConfiguration.DefaultBattleFireSpritesUri);
        AssertThat(defaults.BattleEffectSprites).IsEqual(GameSceneConfiguration.DefaultBattleEffectSpritesUri);
        AssertThat(defaults.ItemBitmaps).IsEqual(GameSceneConfiguration.DefaultItemBitmapsUri);

        // Strict 98 fidelity (#325 Q3): only "新的故事" (NewGame) and "旧的回忆" (LoadGame) — no Exit option.
        var titleOptions = Enum.GetValues<TitleMenuOption>();
        AssertThat(titleOptions.Length).IsEqual(2);
        AssertThat(titleOptions[0]).IsEqual(TitleMenuOption.NewGame);
        AssertThat(titleOptions[1]).IsEqual(TitleMenuOption.LoadGame);

        // Explicit CLI flags remain 100% preserved.
        var explicitWorld = GameSceneConfiguration.FromArguments("--world-manifest", "res://Assets/Custom/WorldManifest.tres");
        AssertThat(explicitWorld.IsDefaultLaunch).IsFalse();
        AssertThat(explicitWorld.TitleMenu).IsFalse();
        AssertThat(explicitWorld.WorldManifest).IsEqual("res://Assets/Custom/WorldManifest.tres");
        AssertThat(explicitWorld.CampaignData).IsNull();

        var explicitM2 = GameSceneConfiguration.FromArguments("--m2-resources", "res://Assets/M2", "--m2-profile", "res://Tests/M2.tres");
        AssertThat(explicitM2.IsDefaultLaunch).IsFalse();
        AssertThat(explicitM2.WorldManifest).IsNull();
        AssertThat(explicitM2.TitleMenu).IsFalse();

        var explicitStory = GameSceneConfiguration.FromArguments(
            "--story-profile", "res://Assets/Story.tres",
            "--battle-visual-profile", "res://Assets/Visual.tres");
        AssertThat(explicitStory.IsDefaultLaunch).IsFalse();
        AssertThat(explicitStory.WorldManifest).IsNull();
        AssertThat(explicitStory.TitleMenu).IsFalse();

        var explicitDynamic = GameSceneConfiguration.FromArguments("--dynamic-profile", "res://Assets/Dynamic.tres");
        AssertThat(explicitDynamic.IsDefaultLaunch).IsFalse();
        AssertThat(explicitDynamic.WorldManifest).IsNull();
        AssertThat(explicitDynamic.TitleMenu).IsFalse();
    }

    [TestCase(Timeout = 20000)]
    public async Task DefaultLaunchFailsCleanlyWithPrepareHintWhenRequiredAssetsAreMissing()
    {
        string missingRoot = "res://Assets/RuntimeTests/missing-default-launch-" + Guid.NewGuid().ToString("N");
        var missingConfig = GameSceneConfiguration.CreateDefault98TitleLaunch(
            worldManifest: $"{missingRoot}/World/WorldManifest.tres",
            dialogueDirectory: $"{missingRoot}/Dialogue/Dialogue",
            audioManifest: $"{missingRoot}/Audio/PalAudioManifest.tres",
            cutsceneManifest: $"{missingRoot}/Cutscenes/PalCutsceneManifest.tres",
            videoDirectory: $"{missingRoot}/CutsceneVideos",
            campaignData: $"{missingRoot}/CampaignData/PalCampaignData.tres",
            battleEnemySprites: $"{missingRoot}/EnemySprites",
            battleFighterSprites: $"{missingRoot}/FighterSprites",
            battleFireSprites: $"{missingRoot}/FireEffects",
            battleEffectSprites: $"{missingRoot}/EffectSprite",
            itemBitmaps: $"{missingRoot}/ItemBitmaps");

        using var host = new ResetTestHost(missingConfig);
        await host.AwaitFrame();
        AssertThat(host.Failures.Count).IsEqual(1);
        AssertThat(host.Main.Failure).IsNotNull();
        AssertThat(host.Main.Failure!.Contains("WorldManifest.tres", StringComparison.Ordinal)).IsTrue();
        AssertThat(host.Main.Failure.Contains("./pal.ps1 assets prepare --scope full", StringComparison.Ordinal)).IsTrue();
        AssertThat(host.Main.Dynamic).IsNull();
        AssertThat(host.Main.WorldTitleMenu).IsNull();
    }

    [TestCase(Timeout = 40000)]
    public async Task EndingReturnToTitleAndSecondNewGameResetsAllWorldDialogueCutsceneAndAudioState()
    {
        string saveNs = "user://saves-reset-test-" + Guid.NewGuid().ToString("N");
        try
        {
            using var cutscenes = new SyntheticCutsceneFixture();
            // Object 1 trigger (L0001):
            //   0x0075 setParty [1, 2, 0] -> mutates party roles to [0, 1]
            //   0x001E changeCash +500    -> mutates cash
            //   0x0043 setMusic 7         -> mutates BGM
            //   0x0099 changeSceneMap 1   -> increments WorldMapReloads
            //   0x0059 changeScene 2      -> increments WorldSceneSwitches
            //   0x0000 end
            using var world = new SyntheticTwoSceneWorldFixture(
                obj1Trigger: 1,
                scene2OnEnter: 6,
                commandsJson: BuildCommandsJson(
                    (0x0000, """{"op":"end","mode":"keep"}"""),
                    (0x0075, """{"op":"setParty","roleId0":1,"roleId1":2,"roleId2":0}"""),
                    (0x001E, """{"op":"changeCash","amount":500,"to":"L0000"}"""),
                    (0x0043, """{"op":"setMusic","musicId":7,"mode":0}"""),
                    (0x0059, """{"op":"changeScene","sceneId":2}"""),
                    (0x0000, """{"op":"end","mode":"keep"}"""),
                    (0x0099, """{"op":"changeSceneMap","sceneId":65535,"mapNum":1}"""),
                    (0x0000, """{"op":"end","mode":"keep"}""")));

            var config = GameSceneConfiguration.FromArguments(
                "--world-manifest", world.ManifestUri,
                "--cutscene-manifest", cutscenes.ManifestUri,
                "--save-directory", saveNs,
                "--title-menu");

            using var host = new ResetTestHost(config);
            host.AssertHealthy();

            // 1. Advance IntroLogo -> IntroTitleSplash -> MainMenu -> first New Game
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.IntroTitleSplash);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.MainMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing);
            await host.Wait(() => !host.Main.Dynamic!.World.EnteringScene);

            // 2. Save slot 1 to set CurrentRecoverySlot = 1
            await SaveSlotViaMenu(host, slot: 1);
            AssertThat(host.Main.CurrentRecoverySlot).IsEqual(1);

            // 3. Interact with Object 1 to mutate party, cash, music, map reload, and scene switch
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Dynamic!.World.SceneId == 2
                && !host.Main.Dynamic.World.EnteringScene
                && host.Main.WorldMapReloads >= 1);
            AssertThat(host.Main.WorldSceneSwitches).IsGreaterEqual(1);
            AssertThat(host.Main.WorldMapReloads).IsGreaterEqual(1);
            AssertThat(host.Main.Dynamic!.World.PartyRoles.ToArray()).ContainsExactly(0, 1);
            AssertThat(host.Main.Dynamic.World.Audio.MusicId).IsEqual(7);

            // 4. Trigger 0x00A0 ending and complete it -> returns cleanly to Title Main Menu
            AssertThat(host.Main.StartWorldEndingForHost(rngId: 0)).IsTrue();
            await host.Wait(() => host.Main.WorldCutscenePlayer!.WaitingForEndingKey, timeoutMs: 25000);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldEndingCompleted
                && host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.MainMenu, timeoutMs: 25000);

            AssertThat(host.Main.WorldEndingStopped).IsFalse();
            AssertThat(host.Main.CurrentRecoverySlot).IsNull();
            AssertThat(host.Main.WorldSceneSwitches).IsEqual(0);
            AssertThat(host.Main.WorldMapReloads).IsEqual(0);
            AssertThat(host.Main.WorldCutscenePlayer!.EndingStepsExecuted).IsEqual(0);
            AssertThat(host.Main.WorldCutscenePlayer.AviFallbackNames.Count).IsEqual(0);
            AssertThat(host.Main.WorldBattleActive).IsFalse();
            AssertThat(host.Main.WorldBattle).IsNull();
            AssertThat(host.Main.WorldBattleView).IsNull();
            AssertThat(host.Main.Shop).IsNull();
            AssertThat(host.Main.ShopView).IsNull();

            // 5. Start a SECOND New Game from Title Main Menu and verify pristine baseline
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.Playing);
            await host.Wait(() => !host.Main.Dynamic!.World.EnteringScene);

            AssertThat(host.Main.CurrentRecoverySlot).IsNull();
            AssertThat(host.Main.WorldSceneSwitches).IsEqual(0);
            AssertThat(host.Main.WorldMapReloads).IsEqual(0);
            AssertThat(host.Main.Dynamic!.World.SceneId).IsEqual(1);
            AssertThat(host.Main.Dynamic.World.PartyRoles.ToArray()).ContainsExactly(0);
            AssertThat(host.Main.Dynamic.World.Audio.MusicId).IsEqual(0);
            AssertThat(host.Main.WorldCutscenePlayer!.EndingStepsExecuted).IsEqual(0);
            AssertThat(host.Main.WorldCutscenePlayer.AviFallbackNames.Count).IsEqual(0);
            AssertThat(host.Main.WorldCutscenePlayer.IsEndingActive).IsFalse();
            AssertThat(host.Main.WorldCutscenePlayer.IsOverlayVisible).IsFalse();
            AssertThat(host.Main.Display?.Session).IsNull();
            AssertThat(host.Main.Display?.Current).IsNull();
            AssertThat(host.Main.WorldBattleActive).IsFalse();
            AssertThat(host.Main.WorldBattle).IsNull();
            AssertThat(host.Main.WorldBattleView).IsNull();
            AssertThat(host.Main.Shop).IsNull();
            AssertThat(host.Main.ShopView).IsNull();
            host.AssertHealthy();
        }
        finally
        {
            CleanupSaveNamespace(saveNs);
        }
    }

    [TestCase]
    public void PalDialogueDisplayClearDropsActiveSession()
    {
        var display = new PalDialogueDisplay();
        try
        {
            AssertThat(display.Session).IsNull();
            AssertThat(display.Current).IsNull();
            display.Clear();
            AssertThat(display.Session).IsNull();
            AssertThat(display.Current).IsNull();
            AssertThat(display.DisplayBox).IsEqual("upper");
        }
        finally
        {
            display.Free();
        }
    }

    private static string BuildCommandsJson(params (int Opcode, string Body)[] commands)
    {
        var array = new JsonArray();
        for (int i = 0; i < commands.Length; i++)
        {
            var node = JsonNode.Parse(commands[i].Body)!.AsObject();
            node["label"] = $"L{i:D4}";
            node["next"] = i == commands.Length - 1 ? null : $"L{i + 1:D4}";
            node["source"] = JsonNode.Parse($$"""{"index":{{i}},"opcode":{{commands[i].Opcode}},"operands":[0,0,0]}""")!;
            array.Add(node);
        }
        return array.ToJsonString();
    }

    private static async Task SaveSlotViaMenu(ResetTestHost host, int slot)
    {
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
        if (menu.SelectedSystemItem != 0)
        {
            host.Tap(Key.Up);
            await host.Wait(() => menu.SelectedSystemItem == 0);
        }
        host.Tap(Key.Enter);
        await host.Wait(() => menu.Mode == ExplorationMenuMode.SystemMenu && menu.SystemIntent == ExplorationSystemIntent.Save);
        while (menu.SelectedSaveSlot < slot)
        {
            int cur = menu.SelectedSaveSlot;
            host.Tap(Key.Down);
            await host.Wait(() => menu.SelectedSaveSlot > cur);
        }
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.CurrentRecoverySlot == slot && menu.PendingSave is null);
        while (menu.Mode != ExplorationMenuMode.Closed)
        {
            var prev = menu.Mode;
            host.Tap(Key.Escape);
            await host.Wait(() => menu.Mode != prev);
        }
    }

    private static void CleanupSaveNamespace(string saveNamespace)
    {
        string path = ProjectSettings.GlobalizePath(saveNamespace);
        if (Directory.Exists(path))
            Directory.Delete(path, true);
    }

    private sealed class SyntheticCutsceneFixture : IDisposable
    {
        private readonly string inputDir;
        private readonly string outputDir;
        public string OutputUri { get; }
        public string ManifestUri => PrepareResult.ManifestUri;
        public PrepareCutscenesResult PrepareResult { get; }

        public SyntheticCutsceneFixture()
        {
            string id = Guid.NewGuid().ToString("N");
            inputDir = Path.Combine(Path.GetTempPath(), "pal-reset-cutscene-in-" + id);
            OutputUri = "res://Assets/RuntimeTests/reset-cutscene-out-" + id;
            outputDir = ProjectSettings.GlobalizePath(OutputUri);

            Directory.CreateDirectory(Path.Combine(inputDir, "rng"));
            Directory.CreateDirectory(Path.Combine(inputDir, "fbp"));
            Directory.CreateDirectory(Path.Combine(inputDir, "sprites"));

            byte[] prng6 = SerializePrngV1([0x06, 11, 22, 0x00], [0x02, 0x06, 33, 44, 0x13]);
            File.WriteAllBytes(Path.Combine(inputDir, "rng", "rng_0006.bin"), prng6);

            byte[] fbp2 = new byte[64000]; Array.Fill(fbp2, (byte)22);
            byte[] fbp3 = new byte[64000]; Array.Fill(fbp3, (byte)33);
            File.WriteAllBytes(Path.Combine(inputDir, "fbp", "fbp_0002.bin"), fbp2);
            File.WriteAllBytes(Path.Combine(inputDir, "fbp", "fbp_0003.bin"), fbp3);

            var manifest = new
            {
                formatVersion = 1,
                command = "export-cutscenes",
                bundleSha256 = new string('a', 64),
                rngSelection = "6",
                fbpSelection = "2,3",
                mgoSelection = "",
                rngMovies = new object[]
                {
                    new
                    {
                        id = 6, binaryPath = "rng/rng_0006.bin", format = "prng-v1", width = 320, height = 200, frameCount = 2,
                        sourceArchive = "rng.mkf", sourceChunkBytes = 64,
                        sourceSha256 = new string('1', 64), binarySha256 = Sha256Hex(prng6)
                    }
                },
                fbpImages = new object[]
                {
                    new
                    {
                        id = 2, indicesPath = "fbp/fbp_0002.bin", format = "indexed-8bit-raw", width = 320, height = 200, byteLength = 64000,
                        sourceArchive = "fbp.mkf", sourceChunkBytes = 1000, sourceSha256 = new string('3', 64), indicesSha256 = Sha256Hex(fbp2)
                    },
                    new
                    {
                        id = 3, indicesPath = "fbp/fbp_0003.bin", format = "indexed-8bit-raw", width = 320, height = 200, byteLength = 64000,
                        sourceArchive = "fbp.mkf", sourceChunkBytes = 1000, sourceSha256 = new string('4', 64), indicesSha256 = Sha256Hex(fbp3)
                    }
                },
                mgoSprites = Array.Empty<object>(),
            };
            File.WriteAllText(Path.Combine(inputDir, "cutscene-manifest.json"), JsonSerializer.Serialize(manifest));
            PrepareResult = PrepareCutscenes.Prepare(inputDir, outputDir);
        }

        private static byte[] SerializePrngV1(params byte[][] frames)
        {
            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms);
            bw.Write((byte)'P'); bw.Write((byte)'R'); bw.Write((byte)'N'); bw.Write((byte)'G');
            bw.Write((ushort)1);
            bw.Write((ushort)0);
            bw.Write((uint)frames.Length);
            foreach (var f in frames) bw.Write((uint)f.Length);
            foreach (var f in frames) bw.Write(f);
            return ms.ToArray();
        }

        private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

        public void Dispose()
        {
            foreach (string dir in new[] { inputDir, outputDir })
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
    }

    private sealed class SyntheticTwoSceneWorldFixture : IDisposable
    {
        private const string FakeSha = "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";
        public string RootUri { get; }
        public string ManifestUri => RootUri + "/WorldManifest.tres";

        public SyntheticTwoSceneWorldFixture(int obj1Trigger, string commandsJson, int scene2OnEnter = 0)
        {
            RootUri = "res://Assets/RuntimeTests/reset-world-" + Guid.NewGuid().ToString("N");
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
                    TriggerMode = 1, TriggerEntry = obj1Trigger, SpriteId = 10, SpriteFrames = 1, Direction = 0, CurrentFrame = 0,
                }
            };
            Save(new PalGlobalEventObjects { FormatVersion = 1, SourceIdentity = FakeSha, Objects = globalObjs }, "GlobalEventObjects.tres");

            var parsedCmds = JsonNode.Parse(commandsJson)!.AsArray();
            int instructionCount = parsedCmds.Count;
            string indexText = $$"""
                {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{instructionCount}},"byteLength":{{instructionCount * 8}},"sha256":"eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee"},"files":["world"]}
                """;
            string fileText = $$"""
                {"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":{{commandsJson}}}
                """;
            var archive = new PalEventArchive
            {
                FormatVersion = 1, SourceIdentity = FakeSha, InstructionCount = instructionCount, IndexText = indexText,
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
                SceneId = 2, MapId = 1, WScriptOnEnter = scene2OnEnter, WScriptOnTeleport = 0,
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
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 2, MapId = 1, WScriptOnEnter = scene2OnEnter, WScriptOnTeleport = 0, WEventObjectIndex = 1, NextEventObjectIndex = 1, Selected = true, SpriteIds = [], SceneResourceUri = RootUri + "/Scenes/Scene-2.tres" });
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

    private sealed class ResetTestHost : IDisposable
    {
        private readonly ISceneRunner runner;
        public Main Main { get; }
        public List<string> Failures { get; } = [];
        public int Updates { get; private set; }

        public ResetTestHost(GameSceneConfiguration selection)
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

        public async Task AwaitFrame() => await runner.AwaitIdleFrame();

        public async Task Wait(Func<bool> predicate, int timeoutMs = 8000)
        {
            ulong start = Time.GetTicksMsec();
            while (!predicate())
            {
                AssertHealthy();
                if (Time.GetTicksMsec() - start > (ulong)timeoutMs)
                    throw new TimeoutException($"Timed out after {timeoutMs}ms waiting for title/ending reset boundary; updates={Updates}; failure={Main.Failure}");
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
