using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core;
using Pal.Core.Audio;
using Pal.Core.Events;
using Pal.Extract;
using Pal.Game.Battle;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using Pal.Game.Rendering;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M15-1 (#454) dedicated T1 self-check suite for <see cref="SyntheticCampaignFixture"/>
/// and its reusable in-memory sub-builders. Verifies:
/// 1. Component-level sub-builders (<see cref="SyntheticPalette"/>, <see cref="SyntheticFont"/>,
///    <see cref="SyntheticUiSprite"/>, <see cref="SyntheticAudio"/>, <see cref="SyntheticIndexedFrame"/>).
/// 2. GUID-isolated directory lifecycle and immediate <see cref="IDisposable.Dispose"/> cleanup.
/// 3. In-process <see cref="Main._Ready"/> startup across all 11 required formal domains plus
///    builder customization overrides.
/// 4. Process-level <see cref="SyntheticCampaignFixture.BuildPckPair"/> via production
///    <see cref="Pal.Game.Editor.PackExternalAssets"/> passing <see cref="ExternalAssetPackPolicy"/>
///    and default-launch <see cref="Main._Ready"/> in an isolated child Godot process.
/// 5. Layer A <see cref="CampaignClosureAuditor"/> full-closure self-check with zero test exemptions.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("SyntheticFixture")]
public class SyntheticCampaignFixtureTests
{
    [TestCase]
    public void Memory_sub_builders_satisfy_native_palette_font_ui_sprite_and_audio_contracts()
    {
        PalPalette palette = SyntheticPalette.CreateResource(paletteId: 0, lighting: "day");
        AssertThat(palette.Rgb.Length).IsEqual(768);
        AssertThat(SyntheticPalette.CreateColors().Length).IsEqual(256);

        PalDialogueFont font = SyntheticFont.Create(["自定义测试ABC123!"]);
        AssertThat(font.FormatVersion).IsEqual(1);
        AssertThat(font.LineHeight).IsEqual(16);
        AssertThat(font.HasGlyph('A')).IsTrue();
        AssertThat(font.HasGlyph('1')).IsTrue();
        AssertThat(font.HasGlyph('!')).IsTrue();
        AssertThat(font.HasGlyph('自')).IsTrue();
        AssertThat(font.HasGlyph('。')).IsTrue();
        // Verify deterministic bitmap read without throwing
        _ = font.GetGlyph('A').IsSet(1, 2);
        _ = font.GetGlyph('自').IsSet(2, 2);

        PalUiSpriteSheet uiSheet = SyntheticUiSprite.CreateSheet();
        AssertThat(uiSheet.SpriteId).IsEqual(SyntheticUiSprite.UiSpriteId);
        AssertThat(uiSheet.FrameCount).IsEqual(SyntheticUiSprite.CanonicalFrameCount);
        PalBattleHudLayer.ValidateRequiredBattleUiSlices(uiSheet);

        PalRixTrack rix = SyntheticAudio.CreateRixTrack(trackId: 1);
        RixTrackInfo rixInfo = RixSequencer.Validate(rix.RixBytes);
        AssertThat(rixInfo.InstrumentCount).IsEqual(1);

        AudioStreamWav sfx = SyntheticAudio.CreateSfxWav();
        AssertThat(sfx.Format).IsEqual(AudioStreamWav.FormatEnum.Qoa);
        AssertThat(sfx.Stereo).IsFalse();
        AssertThat(sfx.Data.Length).IsEqual(QoaContainer.ComputeMonoEncodedByteLength(SyntheticAudio.DefaultSfxSampleCount));
        QoaContainer.ValidateMonoContainer(sfx.Data, SyntheticAudio.DefaultSfxSampleRate, SyntheticAudio.DefaultSfxSampleCount);
    }

    [TestCase]
    public void Guid_isolation_and_dispose_cleanup_leave_zero_residual_directories()
    {
        string firstDir;
        string secondDir;
        string firstRootUri;
        using (SyntheticCampaignFixture second = SyntheticCampaignFixture.Create().Build())
        {
            secondDir = second.DiskRoot;
            using (SyntheticCampaignFixture first = SyntheticCampaignFixture.Create().Build())
            {
                firstDir = first.DiskRoot;
                firstRootUri = first.RootUri;
                AssertThat(first.Guid).IsNotEqual(second.Guid);
                AssertThat(first.RootUri.StartsWith("res://Tests/RuntimeCampaign/", StringComparison.Ordinal)).IsTrue();
                AssertThat(Directory.Exists(firstDir)).IsTrue();
                AssertThat(Directory.Exists(secondDir)).IsTrue();

                // Prototype byte copy must keep per-fixture GUID paths, zero ResourceCache leakage,
                // and independent deserialized Godot object instances across concurrent fixtures.
                string[] checkRels =
                [
                    "World/WorldManifest.tres",
                    "World/Scenes/Scene-1.tres",
                    "World/Maps/Map-1.tres",
                    "World/Tiles/Tiles-1.tres",
                    "World/Sprites/Sprite-10.tres",
                    "World/Palettes/Palette-0.tres",
                    "Dialogue/Dialogue/Font.tres",
                    "Audio/Bgm/bgm_0001.res",
                    "Audio/Sfx/sfx_0000.res",
                    "Cutscenes/Fbp/fbp_0000.res",
                    "UiSprite/Sprites/9.res",
                    "FighterSprites/Sprites/0.res",
                ];
                foreach (string rel in checkRels)
                {
                    AssertThat(ResourceLoader.HasCached($"{first.RootUri}/{rel}")).IsFalse();
                    AssertThat(ResourceLoader.HasCached($"{second.RootUri}/{rel}")).IsFalse();
                }

                PalRixTrack bgm1 = ResourceLoader.Load<PalRixTrack>($"{first.RootUri}/Audio/Bgm/bgm_0001.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
                PalRixTrack bgm2 = ResourceLoader.Load<PalRixTrack>($"{second.RootUri}/Audio/Bgm/bgm_0001.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
                AssertThat(bgm1.GetInstanceId()).IsNotEqual(bgm2.GetInstanceId());
                AssertThat(bgm1.RixBytes.SequenceEqual(bgm2.RixBytes)).IsTrue();

                PalFbpImage fbp1 = ResourceLoader.Load<PalFbpImage>($"{first.RootUri}/Cutscenes/Fbp/fbp_0000.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
                PalFbpImage fbp2 = ResourceLoader.Load<PalFbpImage>($"{second.RootUri}/Cutscenes/Fbp/fbp_0000.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
                AssertThat(fbp1.GetInstanceId()).IsNotEqual(fbp2.GetInstanceId());
                AssertThat(fbp1.Indices.SequenceEqual(fbp2.Indices)).IsTrue();
            }

            // First fixture is now deleted from disk: second must still resolve all external links locally.
            AssertThat(Directory.Exists(firstDir)).IsFalse();
            string sceneText = File.ReadAllText(Path.Combine(secondDir, "World", "Scenes", "Scene-1.tres"));
            string mapText = File.ReadAllText(Path.Combine(secondDir, "World", "Maps", "Map-1.tres"));
            AssertThat(sceneText.Contains(second.RootUri, StringComparison.Ordinal)).IsTrue();
            AssertThat(sceneText.Contains(firstRootUri, StringComparison.Ordinal)).IsFalse();
            AssertThat(sceneText.Contains("uid://", StringComparison.Ordinal)).IsFalse();
            AssertThat(mapText.Contains(second.RootUri, StringComparison.Ordinal)).IsTrue();
            AssertThat(mapText.Contains(firstRootUri, StringComparison.Ordinal)).IsFalse();
            AssertThat(mapText.Contains("uid://", StringComparison.Ordinal)).IsFalse();

            PalSceneData scene2 = ResourceLoader.Load<PalSceneData>($"{second.RootUri}/World/Scenes/Scene-1.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            AssertThat(scene2.Palette!.Rgb.Length).IsEqual(SyntheticPalette.RgbByteLength);
            AssertThat(scene2.Map!.Blocked.Length).IsEqual(16384);
            AssertThat(scene2.Map.Blocked.All(b => b == 0)).IsTrue();
            AssertThat(scene2.Map.Tiles!.Frames.Count).IsEqual(2);
            AssertThat(scene2.Sprites.Count).IsEqual(2);
            AssertThat(scene2.Sprites[0].Frames.Count).IsEqual(16);
            AssertThat(scene2.Sprites[1].Frames.Count).IsEqual(16);

            PalDialogueFont font2 = ResourceLoader.Load<PalDialogueFont>($"{second.RootUri}/Dialogue/Dialogue/Font.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            AssertThat(font2.HasGlyph('A') && font2.HasGlyph('音')).IsTrue();

            PalSprite ui2 = ResourceLoader.Load<PalSprite>($"{second.RootUri}/UiSprite/Sprites/9.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            AssertThat(ui2.Frames.Count).IsEqual(SyntheticUiSprite.CanonicalFrameCount);
        }

        AssertThat(Directory.Exists(firstDir)).IsFalse();
        AssertThat(Directory.Exists(secondDir)).IsFalse();

        // Distinct spec overrides must bypass or segregate prototype cache keys without cross-talk.
        const string customIdentity = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        byte[] customFbp = Enumerable.Repeat((byte)77, PalFbpImage.ExpectedByteLength).ToArray();
        using (SyntheticCampaignFixture custom = SyntheticCampaignFixture.Create()
            .WithSourceIdentity(customIdentity)
            .WithBlockedCell(1, 5, true)
            .WithWords("zh-Hans", words => words[999] = "龥")
            .WithBattlefieldFbps(new Dictionary<int, byte[]> { [0] = customFbp })
            .WithPreMagicIndices(2)
            .Build())
        {
            PalMap map = ResourceLoader.Load<PalMap>($"{custom.RootUri}/World/Maps/Map-1.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            AssertThat(map.Blocked[5]).IsEqual((byte)1);
            AssertThat(map.Blocked[6]).IsEqual((byte)0);
            AssertThat(map.Tiles!.Frames.Count).IsEqual(2);

            PalDialogueFont font = ResourceLoader.Load<PalDialogueFont>($"{custom.RootUri}/Dialogue/Dialogue/Font.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            AssertThat(font.SourceIdentity).IsEqual(customIdentity);
            AssertThat(font.HasGlyph('龥')).IsTrue();

            PalFbpImage fbp = ResourceLoader.Load<PalFbpImage>($"{custom.RootUri}/Cutscenes/Fbp/fbp_0000.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            AssertThat(fbp.SourceSha256).IsEqual(customIdentity);
            AssertThat(fbp.Indices[0]).IsEqual((byte)77);

            PalSprite effect = ResourceLoader.Load<PalSprite>($"{custom.RootUri}/EffectSprite/Sprites/10.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            AssertThat(effect.Frames.Count).IsEqual(45);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task In_process_main_boots_all_11_required_domains_and_respects_overrides()
    {
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setState","eventObjectId":2,"state":7,"next":"L0002","source":{"index":1,"opcode":73,"operands":[2,7,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using SyntheticCampaignFixture fixture = SyntheticCampaignFixture.Create()
            .WithEventObject1Trigger(1)
            .WithCommandsJson(commandsJson)
            .WithWords("zh-Hans", words => words[101] = "合成伤药")
            .Build();

        // Verify all 11 required domain files exist on disk / res:// before booting Main.
        AssertThat(ResourceLoader.Exists(fixture.WorldManifestUri)).IsTrue();
        AssertThat(ResourceLoader.Exists($"{fixture.DialogueDirectoryUri}/Font.tres")).IsTrue();
        AssertThat(ResourceLoader.Exists($"{fixture.DialogueDirectoryUri}/Language.zh-Hans.tres")).IsTrue();
        AssertThat(ResourceLoader.Exists($"{fixture.DialogueDirectoryUri}/Language.en.tres")).IsTrue();
        AssertThat(ResourceLoader.Exists(fixture.AudioManifestUri)).IsTrue();
        AssertThat(ResourceLoader.Exists(fixture.CutsceneManifestUri)).IsTrue();
        AssertThat(ResourceLoader.Exists(fixture.CampaignDataUri)).IsTrue();
        AssertThat(ResourceLoader.Exists($"{fixture.UiSpritesDirectoryUri}/Sprites/9.res")).IsTrue();
        AssertThat(ResourceLoader.Exists($"{fixture.EffectSpritesDirectoryUri}/Sprites/10.res")).IsTrue();
        AssertThat(ResourceLoader.Exists($"{fixture.FireSpritesDirectoryUri}/Sprites/0.res")).IsTrue();
        AssertThat(ResourceLoader.Exists($"{fixture.FighterSpritesDirectoryUri}/Sprites/0.res")).IsTrue();
        AssertThat(ResourceLoader.Exists($"{fixture.EnemySpritesDirectoryUri}/Sprites/1.res")).IsTrue();
        AssertThat(ResourceLoader.Exists($"{fixture.ItemBitmapsDirectoryUri}/Sprites/0.res")).IsTrue();

        var uiSprite = ResourceLoader.Load<PalSprite>($"{fixture.UiSpritesDirectoryUri}/Sprites/9.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        AssertThat(uiSprite).IsNotNull();
        PalBattleHudLayer.ValidateRequiredBattleUiSlices(new PalUiSpriteSheet(uiSprite!));

        string saveRoot = "user://m15-1-selfcheck-" + Guid.NewGuid().ToString("N");
        GameSceneConfiguration config = fixture.CreateConfiguration(language: "zh-Hans", saveDirectory: saveRoot, battleSeed: 42);
        using var host = new MultiSceneWorldHostTests.WorldHost(config);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            AssertThat(host.Main.Failure).IsNull();
            AssertThat(host.Main.AudioHost).IsNotNull();
            AssertThat(host.Main.WorldCutsceneManifest).IsNotNull();
            AssertThat(host.Main.WorldCampaign).IsNotNull();
            AssertThat(host.Main.WorldCampaign!.Words[101]).IsEqual("合成伤药");

            // Trigger event object 1 -> verifies custom script override runs cleanly.
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.Dynamic!.World.AllObjects.Single(o => o.Id == 2).State == 7);
        }
        finally
        {
            string fullSave = ProjectSettings.GlobalizePath(saveRoot);
            if (Directory.Exists(fullSave)) Directory.Delete(fullSave, recursive: true);
        }
    }

    [TestCase(Timeout = 30000)]
    public async Task BuildPckPair_passes_ExternalAssetPackPolicy_and_default_launch_Main_Ready()
    {
        string outDir = Path.Combine(Path.GetTempPath(), "pal-m15-1-pck-" + Guid.NewGuid().ToString("N"));
        try
        {
            using SyntheticCampaignFixture fixture = SyntheticCampaignFixture.Create().Build();
            string manifest = ProjectSettings.GlobalizePath(fixture.WorldManifestUri);
            string looseWorld = File.ReadAllText(manifest);
            string root = Path.GetDirectoryName(fixture.DiskRoot)!;
            var before = Directory.GetDirectories(root).ToHashSet();
            SyntheticPckPairResult packed = fixture.BuildPckPair(outDir, "synthetic:m15-1:selfcheck");

            AssertThat(before.SetEquals(Directory.GetDirectories(root))).IsTrue();
            AssertThat(looseWorld).Contains(fixture.RootUri);
            AssertThat(File.ReadAllText(manifest)).IsEqual(looseWorld);
            AssertThat(File.Exists(packed.AssetsPackPath)).IsTrue();
            AssertThat(File.Exists(packed.AudioPackPath)).IsTrue();
            AssertThat(packed.PackResult.PackCount).IsEqual(2);
            AssertThat(packed.PackResult.AssetsFileCount).IsGreater(0);
            AssertThat(packed.PackResult.AudioFileCount).IsGreater(0);

            // Validate pack directory discovery against ExternalAssetPackPolicy.
            ExternalAssetPackLocation location = ExternalAssetPackPolicy.ResolveLocation(
                cliAssetsPackDir: outDir,
                envAssetsPackDir: null,
                isTemplateBuild: false,
                executableDir: null,
                worktreeLocalPackDir: null);
            string[] topLevelFiles = Directory.EnumerateFiles(outDir, "*", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!)
                .ToArray();
            ExternalAssetPackPlan plan = ExternalAssetPackPolicy.BuildMountPlan(location, locationExists: true, topLevelFiles);
            AssertThat(plan.Packs.Count).IsEqual(2);

            // Boot a clean child Godot process with ONLY --assets-pck-dir (default launch = IsDefaultLaunch=true,
            // runs ExternalAssetPackMounter + ExternalAssetPackPolicy.ValidateManifest + Main._Ready 11-domain load).
            MainProcessTests.ProcessResult result = await MainProcessTests.RunMain("--assets-pck-dir", outDir);
            AssertThat(result.ExitCode).IsEqual(0);
            AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsTrue();
            AssertThat(result.Text.Contains("ERROR:", StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            if (Directory.Exists(outDir))
                Directory.Delete(outDir, recursive: true);
        }
    }

    [TestCase]
    public void Builder_BuildPckPair_materializes_only_staging_and_removes_it_on_pack_failure()
    {
        string root = ProjectSettings.GlobalizePath($"res://{SyntheticCampaignFixture.RuntimeCampaignRelativeRoot}");
        Directory.CreateDirectory(root);
        string blocker = Path.Combine(root, $"blocked-output-{Guid.NewGuid():N}");
        var before = Directory.GetDirectories(root).ToHashSet();
        string[] during = [];
        string stagedWorld = string.Empty;

        // The filter runs before PackSpec's finally, while any extra loose fixture is still live.
        bool CaptureRoots()
        {
            during = Directory.GetDirectories(root).Except(before).ToArray();
            if (during.Length == 1)
                stagedWorld = File.ReadAllText(Path.Combine(during[0], "World", "WorldManifest.tres"));
            return true;
        }

        try
        {
            File.WriteAllText(blocker, string.Empty);
            SyntheticCampaignFixture.Create().BuildPckPair(blocker);
            throw new InvalidOperationException("Packing into a file must fail.");
        }
        catch (InvalidDataException error) when (CaptureRoots())
        {
            AssertThat(error.Message).Contains("output path is an existing file");
            AssertThat(during.Length).IsEqual(1);
            AssertThat(stagedWorld).Contains(SyntheticCampaignFixture.PackVirtualRoot + "/World/");
            AssertThat(stagedWorld.Contains(SyntheticCampaignFixture.RuntimeCampaignRelativeRoot, StringComparison.Ordinal)).IsFalse();
            AssertThat(before.SetEquals(Directory.GetDirectories(root))).IsTrue();
        }
        finally { File.Delete(blocker); }
    }

    [TestCase]
    public void Synthetic_fixture_passes_Layer_A_CampaignClosureAuditor_with_zero_exemptions()
    {
        using SyntheticCampaignFixture fixture = SyntheticCampaignFixture.Create().Build();

        // Build matching binary chunks representing the exact synthetic campaign (1 scene, 2 event objects,
        // 6 roles, Store 0 & 1, Enemy 1, EnemyTeam 1, Item 101, BattleField 0, and scripts referencing
        // Dialogue 1, Portrait 1, BGM 1, SFX 1, RNG 0, FBP 0/1/2, MGO 1, Store 1, Battle Team 1).
        var chunks = BuildMatchingSyntheticAuditChunks();
        CampaignClosureAvailability availability = CampaignClosureAuditor.CreatePreparedAvailability(
            fixture.DiskRoot);

        CampaignClosureReport report = CampaignClosureAuditor.AuditFromChunks(
            chunks.EventObjects,
            chunks.Scenes,
            chunks.Objects,
            chunks.Scripts,
            chunks.Stores,
            chunks.Enemies,
            chunks.EnemyTeams,
            chunks.Roles,
            chunks.Magics,
            chunks.BattleFields,
            hasDataEffectSprite: true,
            availability,
            isArchiveChunkPresentAndEmpty: (_, _) => false,
            isArchiveChunkNonEmpty: (arch, id) => arch switch
            {
                "pat.mkf" => id is 0 or 1 or 3,
                "fbp.mkf" => id is 0 or 1 or 2 or 3 or 4,
                "mgo.mkf" => id is 1 or 71 or 73,
                "rng.mkf" => id is 0 or 6,
                "mus.mkf" => id is 1 or 2 or 3 or 4 or 5,
                "sounds.mkf" => id is 0 or 1 or 28 or 29 or 45 or 47 or 78 or 212,
                _ => true,
            });

        AssertThat(report.Passed).OverrideFailureMessage(CampaignClosureAuditor.FormatSummary(report)).IsTrue();
        AssertThat(report.TotalMissing).IsEqual(0);
        AssertThat(report.TotalFound).IsEqual(report.TotalRequired);
        AssertThat(report.TotalRequired).IsGreater(0);
        foreach (ClosureCategoryReport category in report.Categories)
        {
            AssertThat(category.MissingCount)
                .OverrideFailureMessage($"Category '{category.Category}' missing IDs: [{string.Join(", ", category.MissingIds)}]")
                .IsEqual(0);
        }
    }

    private sealed record SyntheticAuditChunks(
        byte[] EventObjects,
        byte[] Scenes,
        byte[] Objects,
        byte[] Scripts,
        byte[] Stores,
        byte[] Enemies,
        byte[] EnemyTeams,
        byte[] Roles,
        byte[] Magics,
        byte[] BattleFields);

    private static SyntheticAuditChunks BuildMatchingSyntheticAuditChunks()
    {
        // 2 event objects (32 bytes each) with SpriteId 10 and 11.
        var eventObjects = new byte[2 * 32];
        BinaryPrimitives.WriteUInt16LittleEndian(eventObjects.AsSpan(0 * 32 + 16, 2), 10);
        BinaryPrimitives.WriteUInt16LittleEndian(eventObjects.AsSpan(1 * 32 + 16, 2), 11);

        // 1 scene + 1 sentinel boundary record (8 bytes each): Scene 1 -> Map 1, objects [0..2).
        var scenes = new byte[2 * 8];
        BinaryPrimitives.WriteUInt16LittleEndian(scenes.AsSpan(0, 2), 1); // MapId = 1
        BinaryPrimitives.WriteUInt16LittleEndian(scenes.AsSpan(6, 2), 0); // start = 0
        BinaryPrimitives.WriteUInt16LittleEndian(scenes.AsSpan(14, 2), 2); // end = 2

        // Objects (WIN95 14 bytes per object; 103 entries is divisible by 14 but not 12 so variant is unambiguous).
        var objects = new byte[103 * 14];
        BinaryPrimitives.WriteUInt16LittleEndian(objects.AsSpan(101 * 14 + 0, 2), 1); // bitmap = 1 (item icon 1)
        BinaryPrimitives.WriteUInt16LittleEndian(objects.AsSpan(101 * 14 + 2, 2), 100); // price = 100
        BinaryPrimitives.WriteUInt16LittleEndian(objects.AsSpan(101 * 14 + 12, 2), 32); // sellable flag

        // Scripts (8 bytes each) referencing Dialogue 1, Portrait 1, BGM 1, SFX 1, RNG 0, FBP 0, Store 1, Battle Team 1.
        var scripts = new List<byte[]>();
        void AddOp(ushort op, ushort a = 0, ushort b = 0, ushort c = 0)
        {
            var rec = new byte[8];
            BinaryPrimitives.WriteUInt16LittleEndian(rec.AsSpan(0, 2), op);
            BinaryPrimitives.WriteUInt16LittleEndian(rec.AsSpan(2, 2), a);
            BinaryPrimitives.WriteUInt16LittleEndian(rec.AsSpan(4, 2), b);
            BinaryPrimitives.WriteUInt16LittleEndian(rec.AsSpan(6, 2), c);
            scripts.Add(rec);
        }
        AddOp(0x003C, 1); // SetDialogUpper -> portrait 1
        AddOp(0xFFFF, 1); // ShowDialog -> message 1
        AddOp(0x0043, 1); // SetMusic -> BGM 1
        AddOp(0x0047, 1); // PlaySound -> SFX 1
        AddOp(0x0036, 0); // SetPlayingRng -> RNG 0
        AddOp(0x0076, 0); // ShowFbp -> FBP 0
        AddOp(0x0026, 1); // ShowBuyMenu -> Store 1
        AddOp(0x0007, 1); // StartBattle -> EnemyTeam 1
        AddOp(0x0000);    // End
        byte[] scriptRaw = scripts.SelectMany(x => x).ToArray();

        // Stores (18 bytes each): Store 0 (alchemy) and Store 1 (shop with item 101).
        var stores = new byte[2 * 18];
        BinaryPrimitives.WriteUInt16LittleEndian(stores.AsSpan(1 * 18 + 0, 2), 101);

        // Enemies (70 bytes each): Enemy 0 (placeholder) and Enemy 1.
        const int enemyRecordBytes = 70;
        var enemies = new byte[2 * enemyRecordBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(enemies.AsSpan(1 * enemyRecordBytes + 0, 2), 1); // idle frames

        // EnemyTeams (10 bytes each): Team 0 (empty) and Team 1 (enemy 1, then 0xFFFF sentinels).
        var enemyTeams = new byte[2 * 10];
        for (int i = 0; i < 10; i++) enemyTeams[i] = 0xFF;
        BinaryPrimitives.WriteUInt16LittleEndian(enemyTeams.AsSpan(10, 2), 1);
        for (int i = 12; i < 20; i++) enemyTeams[i] = 0xFF;

        // PlayerRoles (900 bytes): 6 roles, row 1 = BattleSprite (0..5), row 2 = SpriteNum (1..6).
        var roles = new byte[900];
        for (int r = 0; r < 6; r++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(roles.AsSpan((1 * 6 + r) * 2, 2), (ushort)r);
            BinaryPrimitives.WriteUInt16LittleEndian(roles.AsSpan((2 * 6 + r) * 2, 2), (ushort)(r + 1));
        }

        // Magics (32 bytes each): 1 entry with effect = 1 (FIRE.MKF #1).
        var magics = new byte[32];
        BinaryPrimitives.WriteUInt16LittleEndian(magics.AsSpan(0, 2), 1);

        // BattleFields (12 bytes each): 1 entry (BattleField 0).
        var battleFields = new byte[12];

        return new SyntheticAuditChunks(
            eventObjects, scenes, objects, scriptRaw, stores, enemies, enemyTeams, roles, magics, battleFields);
    }
}
