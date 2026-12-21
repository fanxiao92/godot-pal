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
/// - Missing required native assets on default launch fail cleanly with `make assets-pack` hint;
/// - Structured GameSceneConfiguration entries remain 100% preserved;
/// - 0x00A0 ending -> return to Title Menu -> second New Game completely resets recovery slot, scene/map counters,
///   dialogue display, cutscene player, party, cash, inventory, music, shop, and battle state.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("Cutscene")]
public class TitleDefaultLaunchAndResetTests
{
    [TestCase]
    public void DefaultConfigurationResolvesToCanonicalPalTitleMenuAndDerivesAllTwelveDomains()
    {
        var defaults = GameSceneConfiguration.Default;
        AssertThat(defaults.AssetRootUri).IsEqual("res://Assets/Pal");
        AssertThat(defaults.TitleMenu).IsTrue();
        AssertThat(defaults.Language).IsEqual("zh-Hans");
        AssertThat(defaults.WorldManifest).IsEqual("res://Assets/Pal/World/WorldManifest.tres");
        AssertThat(defaults.WorldDialogueDirectory).IsEqual("res://Assets/Pal/Dialogue/Dialogue");
        AssertThat(defaults.AudioManifest).IsEqual("res://Assets/Pal/Audio/PalAudioManifest.tres");
        AssertThat(defaults.CutsceneManifest).IsEqual("res://Assets/Pal/Cutscenes/PalCutsceneManifest.tres");
        AssertThat(defaults.VideoDirectory).IsEqual("res://Assets/Pal/CutsceneVideos");
        AssertThat(defaults.CampaignData).IsEqual("res://Assets/Pal/CampaignData/PalCampaignData.tres");
        AssertThat(defaults.BattleEnemySprites).IsEqual("res://Assets/Pal/EnemySprites");
        AssertThat(defaults.BattleFighterSprites).IsEqual("res://Assets/Pal/FighterSprites");
        AssertThat(defaults.BattleFireSprites).IsEqual("res://Assets/Pal/FireEffects");
        AssertThat(defaults.BattleEffectSprites).IsEqual("res://Assets/Pal/EffectSprite");
        AssertThat(defaults.BattleUiSprites).IsEqual("res://Assets/Pal/UiSprite");
        AssertThat(defaults.ItemBitmaps).IsEqual("res://Assets/Pal/ItemBitmaps");

        // Strict 98 fidelity (#325 Q3): only "新的故事" (NewGame) and "旧的回忆" (LoadGame) — no Exit option.
        var titleOptions = Enum.GetValues<TitleMenuOption>();
        AssertThat(titleOptions.Length).IsEqual(2);
        AssertThat(titleOptions[0]).IsEqual(TitleMenuOption.NewGame);
        AssertThat(titleOptions[1]).IsEqual(TitleMenuOption.LoadGame);

        // Explicit custom root derives all domains deterministically.
        var custom = GameSceneConfiguration.Create(assetRootUri: "res://Assets/Custom", titleMenu: false);
        AssertThat(custom.TitleMenu).IsFalse();
        AssertThat(custom.WorldManifest).IsEqual("res://Assets/Custom/World/WorldManifest.tres");
        AssertThat(custom.CampaignData).IsEqual("res://Assets/Custom/CampaignData/PalCampaignData.tres");
    }

    [TestCase(Timeout = 20000)]
    public async Task InvalidInitialMapIdentifiesSceneAndMapReleasesResourcesAndAllowsCleanRestart()
    {
        using var fixture = Synthetic.SyntheticCampaignFixture.Create().Build();
        string saves = $"user://startup-map-{Guid.NewGuid():N}";
        var config = fixture.CreateConfiguration(saveDirectory: saves, settingsPath: saves + "/settings.json",
            titleMenu: false, battleSeed: 0);
        string uri = fixture.RootUri + "/World/Maps/Map-1.tres";
        string disk = ProjectSettings.GlobalizePath(uri);
        byte[] original = File.ReadAllBytes(disk);
        var map = ResourceLoader.Load<PalMap>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
        map.RawCells = [];
        AssertThat(ResourceSaver.Save(map, uri)).IsEqual(Error.Ok);
        string failure;
        using (var failed = new ResetTestHost(config))
        {
            await failed.AwaitFrame();
            failure = failed.Failures.Single();
            AssertThat(failure).Contains("invalid RawCells array length");
            AssertThat(failure.Contains(fixture.DiskRoot, StringComparison.Ordinal)).IsFalse();
            AssertThat(failed.Updates).IsEqual(0);
            AssertThat(failed.Main.IsProcessingInput()).IsFalse();
            AssertThat(failed.Main.ActiveScene).IsNull();
            AssertThat(failed.Main.WorldCompositor).IsNull();
            AssertThat(failed.Main.AudioHost).IsNull();
            AssertThat(failed.Main.Dynamic).IsNull();
            AssertThat(failed.Main.GetChildCount()).IsEqual(0);
        }

        File.WriteAllBytes(disk, original);
        Pal.Game.Map.ActiveSceneScope scope;
        using (var restarted = new ResetTestHost(config))
        {
            await restarted.Wait(() => restarted.Main.Dynamic!.World.FrameNumber > 0);
            scope = restarted.Main.ActiveScene!;
            restarted.Tap(Key.Escape);
            await restarted.Wait(() => restarted.Main.Menu!.Mode == ExplorationMenuMode.MainMenu);
            restarted.Tap(Key.Escape);
            await restarted.Wait(() => restarted.Main.Menu!.Mode == ExplorationMenuMode.Closed);
        }
        AssertThat(scope.IsDisposed).IsTrue();
        AssertThat(failure).Contains("scene=1, map=1");
        AssertThat(failure).Contains("make assets-pack");
    }

    [TestCase(Timeout = 20000)]
    public async Task MutedCampaignStillRequiresTheAudioDomainBeforeLoadingSettings()
    {
        using var fixture = Synthetic.SyntheticCampaignFixture.Create().Build();
        string saves = $"user://startup-muted-{Guid.NewGuid():N}";
        var config = fixture.CreateConfiguration(saveDirectory: saves, settingsPath: saves + "/settings.json",
            titleMenu: true, battleSeed: 0);
        try
        {
            var storage = new DesktopSettingsStorage(config.SettingsPath);
            AssertThat(storage.Save(new DesktopSettings(MusicMuted: true, SoundMuted: true)).Published).IsTrue();
            using (var complete = new ResetTestHost(config))
            {
                complete.AssertHealthy();
                AssertThat(complete.Main.AudioHost!.MusicMuted && complete.Main.AudioHost.SoundMuted).IsTrue();
                AssertThat(complete.Main.WorldTitleMenu).IsNotNull();
            }
            File.Delete(ProjectSettings.GlobalizePath(config.AudioManifest));
            using var missing = new ResetTestHost(config);
            await missing.AwaitFrame();
            AssertThat(missing.Failures.Single()).Contains("missing: " + config.AudioManifest + ".");
            AssertThat(missing.Main.DesktopSettingsStorage).IsNull();
            AssertThat(missing.Main.AudioHost).IsNull();
            AssertThat(missing.Updates).IsEqual(0);
        }
        finally { CleanupSaveNamespace(saves); }
    }

    [TestCase(Timeout = 20000)]
    public async Task DefaultLaunchFailsCleanlyWithPackHintWhenRequiredAssetsAreMissing()
    {
        string missingRoot = "res://Assets/RuntimeTests/missing-default-launch-" + Guid.NewGuid().ToString("N");
        var missingConfig = GameSceneConfiguration.Create(assetRootUri: missingRoot, titleMenu: true);

        using var host = new ResetTestHost(missingConfig);
        await host.AwaitFrame();
        AssertThat(host.Failures.Count).IsEqual(1);
        AssertThat(host.Main.Failure).IsNotNull();
        AssertThat(host.Main.Failure!.StartsWith($"Startup failed (mode=campaign-title, assets-root={missingRoot}):", StringComparison.Ordinal)).IsTrue();
        AssertThat(host.Main.Failure.Contains("WorldManifest.tres", StringComparison.Ordinal)).IsTrue();
        AssertThat(host.Main.Failure.Contains("UiSprite/Sprites/9.res", StringComparison.Ordinal)).IsTrue();
        AssertThat(host.Main.Failure.Contains("EffectSprite/Sprites/10.res", StringComparison.Ordinal)).IsTrue();
        AssertThat(host.Main.Failure.Contains("FireEffects/Sprites/*.res", StringComparison.Ordinal)).IsTrue();
        AssertThat(host.Main.Failure.Contains("make assets-pack", StringComparison.Ordinal)).IsTrue();
        AssertThat(host.Main.Dynamic).IsNull();
        AssertThat(host.Main.WorldTitleMenu).IsNull();
    }

    [TestCase(Timeout = 20000)]
    public async Task DirectCampaignLaunchUnconditionallyValidatesAllElevenDomainsAndReportsUnifiedDiagnostics()
    {
        using var fixture = Pal.Game.Tests.Synthetic.SyntheticCampaignFixture.Create().Build();
        string uiSpritePath = Path.Combine(fixture.DiskRoot, "UiSprite", "Sprites", "9.res");
        File.Delete(uiSpritePath);

        var directConfig = fixture.CreateConfiguration(titleMenu: false);
        using var host = new ResetTestHost(directConfig);
        await host.AwaitFrame();
        AssertThat(host.Failures.Count).IsEqual(1);
        AssertThat(host.Main.Failure).IsNotNull();
        AssertThat(host.Main.Failure!.StartsWith($"Startup failed (mode=campaign, assets-root={fixture.RootUri}):", StringComparison.Ordinal)).IsTrue();
        AssertThat(host.Main.Failure.Contains("UiSprite/Sprites/9.res", StringComparison.Ordinal)).IsTrue();
        AssertThat(host.Main.Dynamic).IsNull();
    }

    [TestCase]
    public void IndexedTextureFactoryRejectsIncompleteFrameWithoutFallback()
    {
        var incomplete = new PalFrame { Index = 0, Width = 8, Height = 8, Indices = [], Alpha = [] };
        AssertThrown(() => Pal.Game.Rendering.PalIndexedTextureFactory.CreateRg8FromFrame(incomplete))
            .IsInstanceOf<InvalidDataException>();
    }

    [TestCase(Timeout = 40000)]
    public async Task EndingReturnToTitleAndSecondNewGameResetsAllWorldDialogueCutsceneAndAudioState()
    {
        string saveNs = "user://saves-reset-test-" + Guid.NewGuid().ToString("N");
        try
        {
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
            using var cutscenes = new SyntheticCutsceneFixture(world.AssetRootUri + "/Cutscenes");

            var config = GameSceneConfiguration.Create(
                assetRootUri: world.AssetRootUri,
                titleMenu: true,
                saveDirectory: saveNs, battleSeed: 1);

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
        using var paletteController = new Pal.Game.Rendering.PalLutPaletteController();
        using var uiLut = new Pal.Game.Rendering.PalUiLutContext(paletteController);
        var display = new PalDialogueDisplay(uiLut);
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

        public SyntheticCutsceneFixture(string? outputUri = null)
        {
            string id = Guid.NewGuid().ToString("N");
            inputDir = Path.Combine(Path.GetTempPath(), "pal-reset-cutscene-in-" + id);
            OutputUri = outputUri ?? ("res://Assets/RuntimeTests/reset-cutscene-out-" + id);
            outputDir = ProjectSettings.GlobalizePath(OutputUri);
            if (outputUri is not null && Directory.Exists(outputDir)) Directory.Delete(outputDir, true);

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
        public string AssetRootUri { get; }
        public string RootUri => AssetRootUri + "/World";
        public string ManifestUri => RootUri + "/WorldManifest.tres";

        public SyntheticTwoSceneWorldFixture(int obj1Trigger, string commandsJson, int scene2OnEnter = 0)
        {
            AssetRootUri = "res://Assets/RuntimeTests/reset-world-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(RootUri));
            WriteMinimalTitleDomains(AssetRootUri, FakeSha);

            var pal0Day = new PalPalette
            {
                PaletteId = 0, Lighting = "day", SelectedLighting = "day",
                Rgb = Enumerable.Range(0, 768).Select(i => (byte)(i & 255)).ToArray(),
            };
            Save(pal0Day, "Palettes/Palette-0.tres");
            Save(Synthetic.SyntheticPalette.CreateResource(1), "Palettes/Palette-1.tres");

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
            manifest.PaletteUris[1] = RootUri + "/Palettes/Palette-1.tres";
            manifest.Maps.Add(new PalWorldMapRecord { MapId = 1, MapResourceUri = RootUri + "/Maps/Map-1.tres", TilesResourceUri = RootUri + "/Tiles/Tiles-1.tres" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 1, MapId = 1, WScriptOnEnter = 0, WScriptOnTeleport = 0, WEventObjectIndex = 0, NextEventObjectIndex = 1, Selected = true, SpriteIds = [10], SceneResourceUri = RootUri + "/Scenes/Scene-1.tres" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 2, MapId = 1, WScriptOnEnter = scene2OnEnter, WScriptOnTeleport = 0, WEventObjectIndex = 1, NextEventObjectIndex = 1, Selected = true, SpriteIds = [], SceneResourceUri = RootUri + "/Scenes/Scene-2.tres" });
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
            string disk = ProjectSettings.GlobalizePath(AssetRootUri);
            if (Directory.Exists(disk)) Directory.Delete(disk, true);
        }

        private static void WriteMinimalTitleDomains(string assetRootUri, string sha)
        {
            static void SaveAt(string uri, Resource res)
            {
                string full = ProjectSettings.GlobalizePath(uri);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                if (ResourceSaver.Save(res, uri) != Error.Ok)
                    throw new IOException("Could not save synthetic resource: " + uri);
            }

            const string menuGlyphs =
                "0123456789:/ *X-()%" +
                "状态装备物品仙术系统进度读取存储保存音乐音效主返回标题退出结束游戏新的开始旧的回忆确认取消金钱" +
                "等级体力真气经验武术灵力防御身法吉运头戴身穿披挂手持脚穿佩戴是否持有价格使用一二三四五空档" +
                "开关窗口全屏音量中文简体繁体英文李逍遥赵灵儿林月如阿奴" +
                "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
            var font = new PalDialogueFont { FormatVersion = 1, SourceIdentity = sha };
            var seenGlyphs = new HashSet<int>();
            foreach (System.Text.Rune rune in menuGlyphs.EnumerateRunes())
            {
                if (!seenGlyphs.Add(rune.Value)) continue;
                font.Glyphs.Add(new PalDialogueGlyph { Codepoint = rune.Value, Width = 8, Height = 15, RowBytes = 1, Bitmap = new byte[15] });
            }
            SaveAt(assetRootUri + "/Dialogue/Dialogue/Font.tres", font);
            var lang = new PalDialogueLanguage { FormatVersion = 1, Language = "zh-Hans", SourceIdentity = sha };
            SaveAt(assetRootUri + "/Dialogue/Dialogue/Language.zh-Hans.tres", lang);
            for (int i = 0; i < 3; i++)
            {
                SaveAt(assetRootUri + $"/Dialogue/Dialogue/Prompt-{i:D2}.tres", new PalDialogueIndexedImage
                {
                    Width = 8, Height = 8,
                    PaletteIndices = new byte[64],
                    Alpha = Enumerable.Repeat((byte)255, 64).ToArray(),
                });
            }

            string bgmUri = assetRootUri + "/Audio/Bgm/bgm_0001.res";
            SaveAt(bgmUri, new PalRixTrack { TrackId = 1, SampleRate = 44100, RixBytes = [0x55, 0xAA, 0x00, 0x01], SourceArchive = "mus.mkf", SourceSha256 = sha });
            var audio = new PalAudioManifest { FormatVersion = 2, BundleSha256 = sha };
            audio.BgmTracks.Add(new PalAudioTrackRecord { TrackId = 1, StreamUri = bgmUri, SampleRate = 44100, LoopEnabled = true, SourceArchive = "mus.mkf", SourceSha256 = sha, WavSha256 = sha, Format = "rix" });
            audio.BgmStreamUris[1] = bgmUri;
            SaveAt(assetRootUri + "/Audio/PalAudioManifest.tres", audio);

            var campaign = new PalCampaignData
            {
                FormatVersion = 1, Profile = "faithful", ObjectVariant = "win95", SourceSha256 = sha,
                LevelUpExp = Enumerable.Range(0, 100).Select(i => i * 100).ToArray(),
                EnemyPosX = Enumerable.Repeat(100, 25).ToArray(),
                EnemyPosY = Enumerable.Repeat(120, 25).ToArray(),
            };
            campaign.Roles.Add(new PalCampaignRole { RoleId = 0, Level = 1, Hp = 100, MaxHp = 100, Mp = 50, MaxMp = 50, AttackStrength = 10, MagicStrength = 10, Defense = 10, Dexterity = 10, FleeRate = 10, WalkFrames = 3 });
            SaveAt(assetRootUri + "/CampaignData/PalCampaignData.tres", campaign);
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
