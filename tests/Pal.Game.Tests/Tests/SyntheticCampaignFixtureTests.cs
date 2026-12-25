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
using Pal.Game.Dialogue;
using Pal.Game.Profiles;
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
                    "World/WorldManifest.res",
                    "World/Scenes/Scene-1.res",
                    "World/Maps/Map-1.res",
                    "World/Tiles/Tiles-1.res",
                    "World/Sprites/Sprite-10.res",
                    "World/Palettes/Palette-0.res",
                    "Dialogue/Dialogue/Font.res",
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
            PalWorldManifest manifest2 = ResourceLoader.Load<PalWorldManifest>(second.WorldManifestUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            AssertThat(manifest2.GlobalEventObjectsUri.StartsWith(second.RootUri, StringComparison.Ordinal)).IsTrue();
            AssertThat(manifest2.GlobalEventObjectsUri.Contains(firstRootUri, StringComparison.Ordinal)).IsFalse();

            PalSceneData scene2 = ResourceLoader.Load<PalSceneData>($"{second.RootUri}/World/Scenes/Scene-1.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            AssertThat(scene2.Palette!.Rgb.Length).IsEqual(SyntheticPalette.RgbByteLength);
            AssertThat(scene2.Map!.RawCells.Length).IsEqual(16384);
            AssertThat(scene2.Map.RawCells.All(cell => (cell & 0x2000) == 0)).IsTrue();
            AssertThat(scene2.Map.Tiles!.Frames.Count).IsEqual(2);
            AssertThat(scene2.Sprites.Count).IsEqual(2);
            AssertThat(scene2.Sprites[0].Frames.Count).IsEqual(16);
            AssertThat(scene2.Sprites[1].Frames.Count).IsEqual(16);

            PalDialogueFont font2 = ResourceLoader.Load<PalDialogueFont>($"{second.RootUri}/Dialogue/Dialogue/Font.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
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
            PalMap map = ResourceLoader.Load<PalMap>($"{custom.RootUri}/World/Maps/Map-1.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            AssertThat((map.RawCells[5] & 0x2000) != 0).IsTrue();
            AssertThat((map.RawCells[6] & 0x2000) != 0).IsFalse();
            AssertThat(map.Tiles!.Frames.Count).IsEqual(2);

            PalDialogueFont font = ResourceLoader.Load<PalDialogueFont>($"{custom.RootUri}/Dialogue/Dialogue/Font.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            AssertThat(font.SourceIdentity).IsEqual(customIdentity);
            AssertThat(font.HasGlyph('龥')).IsTrue();

            PalFbpImage fbp = ResourceLoader.Load<PalFbpImage>($"{custom.RootUri}/Cutscenes/Fbp/fbp_0000.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            AssertThat(fbp.SourceSha256).IsEqual(customIdentity);
            AssertThat(fbp.Indices[0]).IsEqual((byte)77);

            PalSprite effect = ResourceLoader.Load<PalSprite>($"{custom.RootUri}/EffectSprite/Sprites/10.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            AssertThat(effect.Frames.Count).IsEqual(45);
        }
    }

    [TestCase]
    public void Failed_materialization_cleans_only_its_own_campaign_and_pack_staging_roots()
    {
        var spec = new SyntheticCampaignSpec();
        string guid = Guid.NewGuid().ToString("N");
        string failedGuid = Guid.NewGuid().ToString("N");
        string root;
        using (var fixture = new SyntheticCampaignFixture(spec, guid))
        {
            root = fixture.DiskRoot;
            string parent = Path.GetDirectoryName(root)!;
            // Leave other palettes to be written before the default palette lookup fails.
            spec.PaletteIds.Remove(0);
            AssertThrown(() => { using var failed = new SyntheticCampaignFixture(spec, failedGuid); })
                .IsInstanceOf<KeyNotFoundException>();
            AssertThat(Directory.Exists(Path.Combine(parent, failedGuid))).IsFalse();
            AssertThrown(() => fixture.BuildPckPair(Path.Combine(root, "packs")))
                .IsInstanceOf<KeyNotFoundException>();
            AssertThat(Directory.EnumerateDirectories(parent, $"{guid}-pck-*").Any()).IsFalse();
            AssertThat(Directory.Exists(root)).IsTrue();
        }
        AssertThat(Directory.Exists(root)).IsFalse();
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
        AssertThat(ResourceLoader.Exists($"{fixture.DialogueDirectoryUri}/Font.res")).IsTrue();
        AssertThat(ResourceLoader.Exists($"{fixture.DialogueDirectoryUri}/Language.zh-Hans.res")).IsTrue();
        AssertThat(ResourceLoader.Exists($"{fixture.DialogueDirectoryUri}/Language.en.res")).IsTrue();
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

    [TestCase]
    public void CollectSourceEntriesRedactsDisappearingSource()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string source = Path.Combine(fixture.DiskRoot, "private-source");
        Directory.CreateDirectory(Path.Combine(source, "World"));
        File.WriteAllText(Path.Combine(source, "World", "sample.res"), "synthetic");
        AssertThat(CampaignClosureAuditor.FindPreparedRemap(source)).IsNull();

        var collect = typeof(Pal.Game.Editor.PackExternalAssets).GetMethod("CollectSourceEntries",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        Type entries = collect.GetParameters().Last().ParameterType;
        object?[] arguments = [source, true, true, Activator.CreateInstance(entries), Activator.CreateInstance(entries)];
        collect.Invoke(null, arguments);
        Directory.Move(source, source + "-moved");
        Exception? failure = null;
        try { collect.Invoke(null, arguments); }
        catch (System.Reflection.TargetInvocationException error) { failure = error.InnerException; }
        AssertThat(failure is InvalidDataException).OverrideFailureMessage("Late collection propagated a filesystem exception").IsTrue();
        AssertThat(failure!.Message).IsEqual("Cannot collect prepared assets for packing.");
        AssertThat(failure.InnerException).IsNull();
        AssertThat(failure.ToString().Contains(source, StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 30000)]
    public async Task BuildPckPair_passes_ExternalAssetPackPolicy_and_default_launch_Main_Ready()
    {
        string outDir = Path.Combine(Path.GetTempPath(), "pal-m15-1-pck-" + Guid.NewGuid().ToString("N"));
        try
        {
            using SyntheticCampaignFixture fixture = SyntheticCampaignFixture.Create().Build();
            string manifest = ProjectSettings.GlobalizePath(fixture.WorldManifestUri);
            byte[] looseWorldBytes = File.ReadAllBytes(manifest);
            string looseWorldRoot = ResourceLoader.Load<PalWorldManifest>(
                fixture.WorldManifestUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep).GlobalEventObjectsUri;
            string root = Path.GetDirectoryName(fixture.DiskRoot)!;
            var before = Directory.GetDirectories(root).ToHashSet();
            SyntheticPckPairResult packed = fixture.BuildPckPair(outDir, "synthetic:m15-1:selfcheck");

            var availability = CampaignClosureAuditor.CreatePacksAvailability(outDir);
            AssertThat(availability.HasDialogueMessage(1)).IsTrue();
            AssertThat(availability.HasStore(0)).IsTrue();
            AssertThat(availability.HasStore(1)).IsTrue();

            AssertThat(before.SetEquals(Directory.GetDirectories(root))).IsTrue();
            AssertThat(looseWorldRoot).Contains(fixture.RootUri);
            AssertThat(File.ReadAllBytes(manifest).SequenceEqual(looseWorldBytes)).IsTrue();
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
        string stagedWorldUri = string.Empty;

        // The filter runs before PackSpec's finally, while any extra loose fixture is still live.
        bool CaptureRoots()
        {
            during = Directory.GetDirectories(root).Except(before).ToArray();
            if (during.Length == 1)
            {
                string dirName = Path.GetFileName(during[0]);
                string stagedManifestUri = $"res://{SyntheticCampaignFixture.RuntimeCampaignRelativeRoot}/{dirName}/World/WorldManifest.res";
                var manifest = ResourceLoader.Load<PalWorldManifest>(stagedManifestUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
                stagedWorldUri = manifest.GlobalEventObjectsUri;
            }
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
            AssertThat(stagedWorldUri).Contains(SyntheticCampaignFixture.PackVirtualRoot + "/World/");
            AssertThat(stagedWorldUri.Contains(SyntheticCampaignFixture.RuntimeCampaignRelativeRoot, StringComparison.Ordinal)).IsFalse();
            AssertThat(before.SetEquals(Directory.GetDirectories(root))).IsTrue();
        }
        finally { File.Delete(blocker); }
    }

    [TestCase]
    public void UncompressedDomainResourcesAreRejectedOnlyWhenConsumed()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string fire = fixture.FireSpritesDirectoryUri + "/Sprites/0.res";
        string tiles = fixture.RootUri + "/World/Tiles/Tiles-1.res";
        var audio = NativeAudioManifest.Load(fixture.AudioManifestUri);
        var cutscenes = NativeCutsceneManifest.Load(fixture.CutsceneManifestUri);
        var failures = new List<string>();

        void Check(string uri, Action consume)
        {
            var resource = ResourceLoader.Load(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            AssertThat(ResourceSaver.Save(resource, uri)).IsEqual(Error.Ok);
            AssertThat(File.ReadAllBytes(ProjectSettings.GlobalizePath(uri)).AsSpan().StartsWith("RSRC"u8)).IsTrue();
            AssertThat(ResourceLoader.Load(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep).GetType() == resource.GetType()).IsTrue();
            try { consume(); failures.Add(uri + " accepted"); }
            catch (InvalidDataException error)
            {
                if (!error.Message.Contains(uri + ":", StringComparison.Ordinal)
                    || !error.Message.Contains("RSCC", StringComparison.Ordinal) || error.Message.Split("make assets-pack").Length != 2)
                    failures.Add(uri + " wrong diagnostic: " + error.Message);
            }
        }

        var campaign = NativeCampaignData.Load(fixture.CampaignDataUri, "zh-Hans", fireSpritesDirectory: fixture.FireSpritesDirectoryUri);
        Check(fire, () => campaign.LoadBattleFireSprite(0));
        AssertThat(campaign.LoadBattleFireSprite(999)).IsNull();
        Check(audio.SfxTracksById[45].StreamUri, () => audio.LoadSfxStream(45));
        Check(cutscenes.FbpImageUris[2], () => cutscenes.LoadFbpImage(2));
        var world = NativeWorldManifest.Load(fixture.WorldManifestUri);
        Check(tiles, () => { using var scope = Map.ActiveSceneScope.Load(world, 1, null); });
        Check(fixture.CampaignDataUri, () => NativeCampaignData.Load(fixture.CampaignDataUri, "zh-Hans"));
        AssertThat(failures.Count).OverrideFailureMessage("RSCC violations: " + string.Join("; ", failures)).IsEqual(0);
    }

    [TestCase("text")]
    [TestCase("plain")]
    [TestCase("remap-plain")]
    [TestCase("compressed")]
    [TestCase("remap-compressed")]
    public void CampaignChecksSerializedRoleBeforeLoading(string format)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = fixture.CampaignDataUri;
        var data = ResourceLoader.Load<PalCampaignData>(root, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        var role = data.Roles[0];
        string uri = fixture.RootUri + (format == "text" ? "/Role.tres" : "/Role.res");
        if (format is "text" or "plain")
            AssertThat(ResourceSaver.Save(role, uri)).IsEqual(Error.Ok);
        else
            SyntheticCampaignFixture.RewriteDomainResource(role, uri);
        role.SetPathCache(uri);
        SyntheticCampaignFixture.RewriteDomainResource(data, root);
        AssertThat(NativeContentDependencies.Dependencies(root).Contains(uri)).IsTrue();
        if (format.StartsWith("remap-", StringComparison.Ordinal))
        {
            string target = fixture.RootUri + "/Patch.res";
            if (format == "remap-plain") AssertThat(ResourceSaver.Save(role, target)).IsEqual(Error.Ok);
            else SyntheticCampaignFixture.RewriteDomainResource(role, target);
            File.WriteAllText(ProjectSettings.GlobalizePath(uri) + ".remap", $"[remap]\n\npath=\"{target}\"\n");
        }

        if (format is "compressed" or "remap-compressed")
        {
            var loaded = NativeCampaignData.Load(root, "zh-Hans");
            AssertThat(loaded.Data.Roles[0].RoleId).IsEqual(role.RoleId);
            return;
        }
        CheckRejectedDependency(uri, () => NativeCampaignData.Load(root, "zh-Hans"));
    }

    [TestCase]
    public void FireChecksSerializedFrameOnlyWhenRequested()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string root = fixture.FireSpritesDirectoryUri + "/Sprites/0.res";
        var sprite = ResourceLoader.Load<PalSprite>(root, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        string uri = fixture.RootUri + "/Frame.tres";
        AssertThat(ResourceSaver.Save(sprite.Frames[0], uri)).IsEqual(Error.Ok);
        sprite.Frames[0].SetPathCache(uri);
        SyntheticCampaignFixture.RewriteDomainResource(sprite, root);
        AssertThat(NativeContentDependencies.Dependencies(root).Contains(uri)).IsTrue();
        var campaign = NativeCampaignData.Load(fixture.CampaignDataUri, "zh-Hans", fireSpritesDirectory: fixture.FireSpritesDirectoryUri);
        AssertThat(campaign.LoadBattleFireSprite(999)).IsNull();
        CheckRejectedDependency(uri, () => campaign.LoadBattleFireSprite(0));
    }

    private static void CheckRejectedDependency(string uri, Action load)
    {
        string? failure = null;
        try { load(); }
        catch (InvalidDataException error) { failure = error.Message; }
        AssertThat(failure is not null).OverrideFailureMessage("Accepted invalid serialized dependency").IsTrue();
        AssertThat(failure!).Contains(uri);
        AssertThat(failure!.Split("make assets-pack").Length).IsEqual(2);
    }

    [TestCase]
    public void UnsupportedDependencyEncodingReportsOnlyOwner()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string owner = fixture.RootUri + "/Owner.tres";
        File.WriteAllText(ProjectSettings.GlobalizePath(owner), """
            [gd_resource type="Resource" format=3]

            [ext_resource type="Resource" path="res://sentinel::private.res" id="1"]

            [resource]
            metadata/child = ExtResource("1")
            """);
        string? failure = null;
        try { _ = NativeContentDependencies.Dependencies(owner).ToArray(); }
        catch (InvalidDataException error) { failure = error.Message; }
        AssertThat(failure == owner + ": unsupported dependency encoding")
            .OverrideFailureMessage("Unsupported encoding diagnostic must contain only the owner and error type").IsTrue();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void FireMissingRemapTargetIsNotAnEmptyChunk(bool original)
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var campaign = NativeCampaignData.Load(fixture.CampaignDataUri, "zh-Hans", fireSpritesDirectory: fixture.FireSpritesDirectoryUri);
        string uri = fixture.FireSpritesDirectoryUri + "/Sprites/0.res";
        string path = ProjectSettings.GlobalizePath(uri);
        if (!original) File.Delete(path);
        AssertThat(Godot.FileAccess.FileExists(uri)).IsEqual(original);
        string target = fixture.RootUri + "/absent.res";
        File.WriteAllText(path + ".remap", $"[remap]\n\npath=\"{target}\"\n");
        AssertThat(Godot.FileAccess.FileExists(uri + ".remap")).IsTrue();
        AssertThat(Godot.FileAccess.FileExists(target)).IsFalse();
        AssertThat(campaign.LoadBattleFireSprite(999)).IsNull();
        string? failure = null;
        try { AssertThat(campaign.LoadBattleFireSprite(0)).IsNull(); }
        catch (InvalidDataException error) { failure = error.Message; }
        AssertThat(failure is not null).OverrideFailureMessage("FIRE missing remap target returned an empty chunk").IsTrue();
        AssertThat(failure!).Contains(uri + ":");
        AssertThat(failure!.Split("make assets-pack").Length).IsEqual(2);
    }

    [TestCase]
    public void FireRemapOverridesOriginalAndRequiresAPath()
    {
        using var fixture = SyntheticCampaignFixture.Create().WithFireEffects(3).Build();
        var campaign = NativeCampaignData.Load(fixture.CampaignDataUri, "zh-Hans", fireSpritesDirectory: fixture.FireSpritesDirectoryUri);
        string directory = fixture.FireSpritesDirectoryUri + "/Sprites/";
        string uri = directory + "0.res";
        string remap = ProjectSettings.GlobalizePath(uri) + ".remap";
        File.WriteAllText(remap, "[remap]\n\nother=1\n");
        string? failure = null;
        try { campaign.LoadFireEffectSprite(0); }
        catch (InvalidDataException error) { failure = error.Message; }
        AssertThat(failure is not null).IsTrue();
        AssertThat(failure!).Contains(uri + ":");
        AssertThat(failure!.Split("make assets-pack").Length).IsEqual(2);
        File.WriteAllText(remap, $"[remap]\n\npath=\"{directory}3.res\"\n");
        AssertThat(campaign.LoadFireEffectSprite(0)!.SpriteId).IsEqual(3);
        File.WriteAllText(ProjectSettings.GlobalizePath(directory + "999.res.remap"), $"[remap]\n\npath=\"{directory}3.res\"\n");
        AssertThat(campaign.LoadBattleFireSprite(999)!.SpriteId).IsEqual(3);
    }

    [TestCase]
    public void SpriteDirectoryOmitsUnsafeChildButKeepsSafeUri()
    {
        var probe = typeof(Main).GetMethod("SpriteDirectoryFailure", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, bool, string?>>();
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string directory = fixture.RootUri + "/Probe";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(directory));
        string unsafePath = ProjectSettings.GlobalizePath(directory + "/sentinel make assets-pack.res");
        File.WriteAllText(unsafePath, "RSCC");
        string? failure = probe(directory, true);
        AssertThat(failure is not null && !failure.Contains("sentinel", StringComparison.Ordinal)).OverrideFailureMessage("Sprite startup exposed unsafe name").IsTrue();
        AssertThat(failure!).Contains(directory + "/*.res");
        AssertThat(failure!).Contains("RSCC");
        AssertThat(failure!).Contains("<omitted>");
        string uri = directory + "/0.res";
        string safePath = ProjectSettings.GlobalizePath(uri);
        File.Copy(ProjectSettings.GlobalizePath(fixture.FireSpritesDirectoryUri + "/Sprites/0.res"), safePath);
        AssertThat(probe(directory, true)).IsNull();
        File.Delete(unsafePath);
        File.WriteAllText(safePath, "RSCC");
        AssertThat(probe(directory, true)!).Contains(uri);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SpriteDirectoryChecksRsccEnvelopeWithoutLoadingFrames(bool overlay)
    {
        // Invoke only the startup directory probe: synthetic table bytes must never be deserialized.
        var probe = typeof(Main).GetMethod("SpriteDirectoryFailure", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, bool, string?>>();
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string directory = fixture.RootUri + "/Probe";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(directory));
        string uri = directory + "/0.res";
        string original = ProjectSettings.GlobalizePath(uri);
        byte[] valid = File.ReadAllBytes(ProjectSettings.GlobalizePath(fixture.FireSpritesDirectoryUri + "/Sprites/0.res"));
        File.WriteAllBytes(original, valid);
        string target = overlay ? fixture.RootUri + "/export.res" : uri;
        if (overlay) File.WriteAllText(original + ".remap", $"[remap]\n\npath=\"{target}\"\n");
        string path = ProjectSettings.GlobalizePath(target);
        File.WriteAllBytes(path, valid);
        AssertThat(probe(directory, true)).IsNull();

        static byte[] Envelope(uint mode = 2, uint block = 4, uint length = 4, uint first = 1, uint last = 0)
        {
            byte[] bytes = new byte[29];
            "RSCC"u8.CopyTo(bytes);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), mode);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), block);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), length);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), first);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20), last);
            "RSCC"u8.CopyTo(bytes.AsSpan(25));
            return bytes;
        }

        // The exact multiple has an extra empty slot. This proves metadata only, not a valid frame.
        File.WriteAllBytes(path, Envelope(mode: 1));
        AssertThat(probe(directory, true)).IsNull();
        byte[] badTrailer = Envelope();
        badTrailer[^1] = 0;
        var accepted = new List<string>();
        void Reject(string label, byte[] bytes)
        {
            File.WriteAllBytes(path, bytes);
            string? diagnostic = probe(directory, true);
            if (diagnostic is null) accepted.Add(label);
            else AssertThat(diagnostic).Contains(uri);
        }
        Reject("magic", "RSCC"u8.ToArray());
        Reject("mode", Envelope(mode: 0));
        Reject("block", Envelope(block: 0));
        Reject("large-block", Envelope(block: uint.MaxValue, first: 5));
        Reject("empty", Envelope(length: 0, first: 5));
        Reject("length", Envelope(block: 64 * 1024 * 1024, length: 128 * 1024 * 1024 + 1));
        Reject("count", Envelope(block: 1, length: 128 * 1024 * 1024));
        Reject("table", Envelope(length: 16));
        Reject("zero", Envelope(first: 0, last: 1));
        Reject("partial", Envelope(length: 5));
        Reject("sum", Envelope(first: uint.MaxValue, last: 2));
        Reject("trailer", badTrailer);
        File.WriteAllBytes(ProjectSettings.GlobalizePath(directory + "/1.res"), valid);
        AssertThat(probe(directory, true)).IsNull();
        AssertThat(accepted.Count).OverrideFailureMessage("Accepted RSCC defects: " + string.Join(",", accepted)).IsEqual(0);
    }

    [TestCase]
    public void FireTypeMismatchIsNotAnEmptyChunk()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var campaign = NativeCampaignData.Load(fixture.CampaignDataUri, "zh-Hans", fireSpritesDirectory: fixture.FireSpritesDirectoryUri);
        string uri = fixture.FireSpritesDirectoryUri + "/Sprites/0.res";
        string path = ProjectSettings.GlobalizePath(uri);
        byte[] original = File.ReadAllBytes(path);
        File.Copy(ProjectSettings.GlobalizePath(fixture.DialogueDirectoryUri + "/Prompt-00.res"), path, overwrite: true);
        AssertThat(File.ReadAllBytes(path).AsSpan().StartsWith("RSCC"u8)).IsTrue();
        AssertThat(ResourceLoader.Load(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) is PalDialogueIndexedImage).IsTrue();
        foreach (Func<int, PalSprite?> load in new Func<int, PalSprite?>[] { campaign.LoadFireEffectSprite, campaign.LoadBattleFireSprite })
        {
            AssertThat(load(999)).IsNull();
            string? failure = null;
            try { AssertThat(load(0)).IsNull(); }
            catch (InvalidCastException) { /* A raw cast error is not the domain diagnostic either. */ }
            catch (InvalidDataException error) { failure = error.Message; }
            AssertThat(failure is not null).OverrideFailureMessage("FIRE type mismatch lacked InvalidDataException").IsTrue();
            AssertThat(failure!).Contains(uri);
            AssertThat(failure!).Contains("PalSprite");
            AssertThat(failure!.Split("make assets-pack").Length).IsEqual(2);
        }
        File.WriteAllBytes(path, original);
        var sprite = campaign.LoadBattleFireSprite(0);
        AssertThat(sprite is not null).IsTrue();
        AssertThat(ReferenceEquals(sprite, campaign.LoadFireEffectSprite(0))).IsTrue();
    }

    [TestCase]
    public void MissingRegisteredResourcesNameExactUriAndOneRebuildCommand()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var audio = NativeAudioManifest.Load(fixture.AudioManifestUri);
        var cutscenes = NativeCutsceneManifest.Load(fixture.CutsceneManifestUri);
        AssertThat(audio.LoadSfxStream(999)).IsNull();
        AssertThat(cutscenes.LoadRngMovie(999)).IsNull();
        AssertThat(cutscenes.LoadFbpImage(999)).IsNull();
        AssertThat(cutscenes.LoadMgoSprite(999)).IsNull();
        RemoveAndCheck(audio.SfxTracksById[45].StreamUri, () => audio.LoadSfxStream(45));
        RemoveAndCheck(cutscenes.RngMovieUris[6], () => cutscenes.LoadRngMovie(6));
        RemoveAndCheck(cutscenes.FbpImageUris[2], () => cutscenes.LoadFbpImage(2));
        RemoveAndCheck(cutscenes.MgoSpriteUris[73], () => cutscenes.LoadMgoSprite(73));
        RemoveAndCheck(fixture.AudioManifestUri, () => NativeAudioManifest.Load(fixture.AudioManifestUri));
        RemoveAndCheck(fixture.CutsceneManifestUri, () => NativeCutsceneManifest.Load(fixture.CutsceneManifestUri));
        RemoveAndCheck(fixture.CampaignDataUri, () => NativeCampaignData.Load(fixture.CampaignDataUri, "zh-Hans"));
    }

    [TestCase]
    public void TriggerDialogueReportsMissingPromptAtTheConfiguredRoot()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration("zh-Hans", $"user://trigger-{fixture.Guid}"));
        var archive = ResourceLoader.Load<PalEventArchive>(fixture.RootUri + "/World/EventArchive.res", cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        File.WriteAllText(Path.Combine(fixture.DiskRoot, "index.json"), archive.IndexText);
        File.WriteAllText(Path.Combine(fixture.DiskRoot, "world.json"), archive.EventFiles["world"]);
        var trigger = new PalTriggerDialogue();
        try
        {
            RemoveAndCheck(fixture.DialogueDirectoryUri + "/Prompt-02.res", () => trigger.Initialize(
                host.Main.Display!, fixture.RootUri + "/index.json", fixture.DialogueDirectoryUri,
                SyntheticPalette.CreateColors(), host.Main.ActiveScene!.SceneData));
        }
        finally { trigger.Free(); }
    }

    private static void RemoveAndCheck(string uri, Action load)
    {
        File.Delete(ProjectSettings.GlobalizePath(uri));
        string? failure = null;
        try { load(); }
        catch (InvalidDataException error) { failure = error.Message; }
        AssertThat(failure!).Contains(uri);
        AssertThat(failure!.Split("make assets-pack").Length).IsEqual(2);
    }

    [TestCase]
    public void Synthetic_fixture_passes_Layer_A_CampaignClosureAuditor_with_zero_exemptions()
    {
        using SyntheticCampaignFixture fixture = SyntheticCampaignFixture.Create().Build();

        foreach (string file in Directory.EnumerateFiles(fixture.DiskRoot, "*", SearchOption.AllDirectories))
        {
            AssertThat(Path.GetExtension(file)).IsEqual(".res");
            AssertThat(File.ReadAllBytes(file).AsSpan().StartsWith("RSCC"u8)).IsTrue();
        }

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
