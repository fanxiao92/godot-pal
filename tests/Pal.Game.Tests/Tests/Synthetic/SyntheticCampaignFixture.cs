using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Godot;
using Pal.Core;
using Pal.Core.Settings;
using Pal.Game.Editor;
using Pal.Game.Resources;

namespace Pal.Game.Tests.Synthetic;

/// <summary>Result of <see cref="SyntheticCampaignFixture.BuildPckPair"/> produced via
/// production <see cref="PackExternalAssets.Pack"/>.</summary>
public sealed record SyntheticPckPairResult(
    string OutDir,
    string AssetsPackPath,
    string AudioPackPath,
    string PrepareSignature,
    PackExternalAssetsResult PackResult);

/// <summary>Scene specification for <see cref="SyntheticCampaignBuilder"/>.</summary>
public sealed record SyntheticSceneSpec(
    int SceneId,
    int MapId,
    int WScriptOnEnter = 0,
    int WScriptOnTeleport = 0,
    int WEventObjectIndex = 0,
    int NextEventObjectIndex = 2,
    int[]? SpriteIds = null);

/// <summary>Pure C# copyright-free minimal 11-domain campaign fixture materialized into a
/// GUID-isolated directory under <c>tests/Pal.Game.Tests/Tests/RuntimeCampaign/&lt;guid&gt;/</c>
/// (deleted immediately on <see cref="Dispose"/>).
/// Also provides <see cref="BuildPckPair"/> reusing production <see cref="PackExternalAssets.Pack"/>
/// for process-level external <c>.pck</c> mount tests.</summary>
public sealed class SyntheticCampaignFixture : IDisposable
{
    public const string RuntimeCampaignRelativeRoot = "Tests/RuntimeCampaign";
    /// <summary>Canonical external <c>.pck</c> virtual root matching <see cref="PackExternalAssets"/>.</summary>
    public const string PackVirtualRoot = ExternalAssetPackPolicy.CanonicalAssetRootUri;
    public const string DefaultSourceIdentity = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    public const string DefaultPrepareSignature = "synthetic:m15-1:v1";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly ConcurrentDictionary<string, byte[]> PrototypeBytes = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (string ProtoRootUri, string Text)> PrototypeMapTemplates = new(StringComparer.Ordinal);
    private static readonly string[] EnsureMissingDomainsFontTexts = ["开始新游戏", "读取进度", "存储进度", "系统", "状态", "道具", "法术", "装备", "是", "否"];
    private static readonly byte[] EnsureMissingDomainsFbpIndices = Enumerable.Repeat((byte)1, PalFbpImage.ExpectedByteLength).ToArray();
    private static readonly string EnsureMissingDomainsFbpKey =
        $"fbp:0:{DefaultSourceIdentity}:{Convert.ToHexString(SHA256.HashData(EnsureMissingDomainsFbpIndices))}";
    private readonly SyntheticCampaignSpec spec;

    internal SyntheticCampaignFixture(SyntheticCampaignSpec spec, string guid)
    {
        this.spec = spec;
        Guid = guid;
        RootUri = $"res://{RuntimeCampaignRelativeRoot}/{guid}";
        DiskRoot = ProjectSettings.GlobalizePath(RootUri);
        SourceIdentity = spec.SourceIdentity;
        MaterializeTo(RootUri, DiskRoot, spec, spec.EventObjects.ToArray());
    }

    public string Guid { get; }
    public string RootUri { get; }
    public string DiskRoot { get; }
    public string SourceIdentity { get; }

    // All 11 required formal domain URIs
    public string WorldManifestUri => $"{RootUri}/World/WorldManifest.tres";
    public string DialogueDirectoryUri => $"{RootUri}/Dialogue/Dialogue";
    public string AudioManifestUri => $"{RootUri}/Audio/PalAudioManifest.tres";
    public string CutsceneManifestUri => $"{RootUri}/Cutscenes/PalCutsceneManifest.tres";
    public string CampaignDataUri => $"{RootUri}/CampaignData/PalCampaignData.tres";
    public string UiSpritesDirectoryUri => $"{RootUri}/UiSprite";
    public string EffectSpritesDirectoryUri => $"{RootUri}/EffectSprite";
    public string FireSpritesDirectoryUri => $"{RootUri}/FireEffects";
    public string FighterSpritesDirectoryUri => $"{RootUri}/FighterSprites";
    public string EnemySpritesDirectoryUri => $"{RootUri}/EnemySprites";
    public string ItemBitmapsDirectoryUri => $"{RootUri}/ItemBitmaps";

    /// <summary>Creates a new fluent <see cref="SyntheticCampaignBuilder"/> pre-populated with
    /// minimal copyright-free data across all 11 required formal domains.</summary>
    public static SyntheticCampaignBuilder Create() => new();

    /// <summary>Materializes minimal valid resources for any of the 11 required formal domains that
    /// are not already present under <paramref name="assetRootUri"/> (for specialized test fixtures
    /// that author only a subset of domains such as custom World scenes or custom CampaignData).</summary>
    public static void EnsureMissingDomains(string assetRootUri)
    {
        string root = assetRootUri.TrimEnd('/');
        string diskRoot = ProjectSettings.GlobalizePath(root);
        Directory.CreateDirectory(diskRoot);

        // 2. Dialogue
        if (!Godot.FileAccess.FileExists($"{root}/Dialogue/Dialogue/Font.tres"))
        {
            SavePrototypeBytes(root, "Dialogue/Dialogue/Font.tres",
                ComputeFontCacheKey(EnsureMissingDomainsFontTexts, DefaultSourceIdentity),
                () => SyntheticFont.Create(EnsureMissingDomainsFontTexts, DefaultSourceIdentity));
        }
        foreach (string lang in new[] { "zh-Hans", "en" })
        {
            if (!Godot.FileAccess.FileExists($"{root}/Dialogue/Dialogue/Language.{lang}.tres"))
            {
                string currentLang = lang;
                SavePrototypeBytes(root, $"Dialogue/Dialogue/Language.{currentLang}.tres",
                    $"ensure-lang:{currentLang}:{DefaultSourceIdentity}",
                    () => new PalDialogueLanguage
                    {
                        FormatVersion = 1,
                        Language = currentLang,
                        SourceIdentity = DefaultSourceIdentity,
                    });
            }
        }
        for (int promptFrame = 0; promptFrame < 3; promptFrame++)
        {
            int frame = promptFrame;
            string rel = $"Dialogue/Dialogue/Prompt-{frame:D2}.tres";
            if (!Godot.FileAccess.FileExists($"{root}/{rel}"))
            {
                SavePrototypeBytes(root, rel, $"prompt:{frame}:{DefaultSourceIdentity}",
                    () => SyntheticIndexedFrame.CreateDialogueImage(16, 16, (byte)(10 + frame), DefaultSourceIdentity));
            }
        }

        // 3. Audio
        if (!Godot.FileAccess.FileExists($"{root}/Audio/PalAudioManifest.tres"))
        {
            string bgmRel = "Audio/Bgm/bgm_0001.res";
            string bgmUri = $"{root}/{bgmRel}";
            SavePrototypeBytes(root, bgmRel, $"bgm:1:{DefaultSourceIdentity}",
                () => SyntheticAudio.CreateRixTrack(1, SyntheticAudio.DefaultRixSampleRate, DefaultSourceIdentity));
            var audioManifest = new PalAudioManifest
            {
                FormatVersion = 2,
                BundleSha256 = DefaultSourceIdentity,
            };
            audioManifest.BgmTracks.Add(new PalAudioTrackRecord
            {
                TrackId = 1,
                StreamUri = bgmUri,
                SampleRate = SyntheticAudio.DefaultRixSampleRate,
                SampleCount = 0,
                LoopEnabled = true,
                LoopBeginSample = 0,
                LoopEndSample = 0,
                SourceArchive = "mus.mkf",
                SourceSha256 = DefaultSourceIdentity,
                WavSha256 = DefaultSourceIdentity,
                Format = "rix",
            });
            audioManifest.BgmStreamUris[1] = bgmUri;
            Save(root, audioManifest, "Audio/PalAudioManifest.tres");
        }

        // 4. Cutscenes
        if (!Godot.FileAccess.FileExists($"{root}/Cutscenes/PalCutsceneManifest.tres"))
        {
            var cutsceneManifest = new PalCutsceneManifest
            {
                FormatVersion = 1,
                BundleSha256 = DefaultSourceIdentity,
            };
            string fbpRel = "Cutscenes/Fbp/fbp_0000.res";
            SavePrototypeBytes(root, fbpRel, EnsureMissingDomainsFbpKey, () => new PalFbpImage
            {
                FbpId = 0,
                Width = PalFbpImage.ExpectedWidth,
                Height = PalFbpImage.ExpectedHeight,
                Indices = EnsureMissingDomainsFbpIndices.ToArray(),
                SourceArchive = "fbp.mkf",
                SourceSha256 = DefaultSourceIdentity,
                IndicesSha256 = DefaultSourceIdentity,
            });
            cutsceneManifest.FbpImageUris[0] = $"{root}/{fbpRel}";
            Save(root, cutsceneManifest, "Cutscenes/PalCutsceneManifest.tres");
        }

        // 5. CampaignData
        if (!Godot.FileAccess.FileExists($"{root}/CampaignData/PalCampaignData.tres"))
        {
            SavePrototypeBytes(root, "CampaignData/PalCampaignData.tres", $"ensure-campaign:{DefaultSourceIdentity}", () =>
            {
                var defaultSpec = new SyntheticCampaignSpec();
                var campaign = new PalCampaignData
                {
                    FormatVersion = 1,
                    Profile = "faithful",
                    ObjectVariant = "win95",
                    SourceSha256 = DefaultSourceIdentity,
                    LevelUpExp = Enumerable.Range(0, 100).Select(i => i * 100).ToArray(),
                    EnemyPosX = Enumerable.Repeat(100, 25).ToArray(),
                    EnemyPosY = Enumerable.Repeat(120, 25).ToArray(),
                };
                foreach (PalCampaignRole role in defaultSpec.Roles) campaign.Roles.Add(CloneRole(role));
                foreach (PalCampaignEnemy enemy in defaultSpec.Enemies) campaign.Enemies.Add(CloneEnemy(enemy));
                foreach (PalCampaignEnemyTeam team in defaultSpec.EnemyTeams) campaign.EnemyTeams.Add(new PalCampaignEnemyTeam { TeamId = team.TeamId, Enemies = team.Enemies.ToArray() });
                foreach (PalCampaignObject obj in defaultSpec.Objects) campaign.Objects.Add(new PalCampaignObject { ObjectId = obj.ObjectId, View = obj.View, RawWords = obj.RawWords.ToArray() });
                return campaign;
            });
        }

        // 6. UiSprite
        if (!Godot.FileAccess.FileExists($"{root}/UiSprite/Sprites/9.res") && !Godot.FileAccess.FileExists($"{root}/UiSprite/Sprites/9.tres"))
            SavePrototypeBytes(root, "UiSprite/Sprites/9.res", "ui:9", () => SyntheticUiSprite.Create());

        // 7. EffectSprite
        if (!Godot.FileAccess.FileExists($"{root}/EffectSprite/Sprites/10.res") && !Godot.FileAccess.FileExists($"{root}/EffectSprite/Sprites/10.tres"))
            SavePrototypeBytes(root, "EffectSprite/Sprites/10.res", "eff:10:4",
                () => SyntheticIndexedFrame.CreateSprite(10, frameCount: 4, width: 24, height: 24, baseColorIndex: 30));

        // 8..11. Sprite/Bitmap directories
        if (!HasAnySpriteFile(Path.Combine(diskRoot, "FireEffects", "Sprites")))
            SavePrototypeBytes(root, "FireEffects/Sprites/0.res", "fire:0",
                () => SyntheticIndexedFrame.CreateSprite(0, frameCount: 4, width: 24, height: 24, baseColorIndex: 40));
        if (!HasAnySpriteFile(Path.Combine(diskRoot, "FighterSprites", "Sprites")))
        {
            for (int fid = 0; fid <= 4; fid++)
            {
                int id = fid;
                SavePrototypeBytes(root, $"FighterSprites/Sprites/{id}.res", $"fighter:{id}",
                    () => SyntheticIndexedFrame.CreateSprite(id, frameCount: 11, width: 24, height: 32, baseColorIndex: 50));
            }
        }
        if (!HasAnySpriteFile(Path.Combine(diskRoot, "EnemySprites", "Sprites")))
        {
            for (int eid = 1; eid <= 2; eid++)
            {
                int id = eid;
                SavePrototypeBytes(root, $"EnemySprites/Sprites/{id}.res", $"enemy:{id}",
                    () => SyntheticIndexedFrame.CreateSprite(id, frameCount: 4, width: 32, height: 32, baseColorIndex: 60));
            }
        }
        if (!HasAnySpriteFile(Path.Combine(diskRoot, "ItemBitmaps", "Sprites")))
            SavePrototypeBytes(root, "ItemBitmaps/Sprites/1.res", "item:1",
                () => SyntheticIndexedFrame.CreateSprite(1, frameCount: 1, width: 24, height: 24, baseColorIndex: 70));
    }

    private static bool HasAnySpriteFile(string diskDir)
    {
        if (!Directory.Exists(diskDir)) return false;
        return Directory.EnumerateFiles(diskDir, "*.res").Any()
            || Directory.EnumerateFiles(diskDir, "*.tres").Any();
    }

    /// <summary>Builds a <see cref="GameSceneConfiguration"/> pointing at all 11 required formal domains
    /// of this fixture.</summary>
    public GameSceneConfiguration CreateConfiguration(
        string language = "zh-Hans",
        string? saveDirectory = null,
        bool titleMenu = false,
        ulong? battleSeed = 1,
        string? settingsPath = null,
        RuntimePlatform? platformOverride = null)
    {
        return GameSceneConfiguration.Create(
            assetRootUri: RootUri,
            titleMenu: titleMenu,
            language: language,
            saveDirectory: string.IsNullOrWhiteSpace(saveDirectory) ? "user://saves" : saveDirectory,
            settingsPath: string.IsNullOrWhiteSpace(settingsPath) ? DesktopSettingsStorage.DefaultPath : settingsPath,
            battleSeed: battleSeed,
            platformOverride: platformOverride);
    }

    /// <summary>Packs all 11 synthetic domains into a formal dual <c>.pck</c> pair
    /// (<c>pal-assets.pck</c> + <c>pal-audio.pck</c>) with native <see cref="PalAssetPackManifest"/>
    /// by directly reusing production <see cref="PackExternalAssets.Pack"/>.</summary>
    public SyntheticPckPairResult BuildPckPair(string outDir, string? prepareSignature = null) =>
        PackSpec(spec, Guid, outDir, prepareSignature);

    internal static SyntheticPckPairResult PackSpec(
        SyntheticCampaignSpec spec, string guid, string outDir, string? prepareSignature)
    {
        if (string.IsNullOrWhiteSpace(outDir))
            throw new ArgumentException("Output directory must not be empty.", nameof(outDir));

        string signature = string.IsNullOrWhiteSpace(prepareSignature) ? DefaultPrepareSignature : prepareSignature;
        string fullOutDir = Path.GetFullPath(outDir);
        string stagingGuid = $"{guid}-pck-{System.Guid.NewGuid():N}";
        string stagingRootUri = $"res://{RuntimeCampaignRelativeRoot}/{stagingGuid}";
        string stagingDiskRoot = ProjectSettings.GlobalizePath(stagingRootUri);

        try
        {
            // Materialize into a temporary staging dir, then rewrite all text .tres URIs from the
            // staging res:// path to PackVirtualRoot so mounted .pck resources resolve cleanly.
            // ResourceSaver may assign subresource IDs. Each pack owns its event records.
            var events = spec.EventObjects.Select(obj => (PalGlobalEventObject)obj.Duplicate()).ToArray();
            MaterializeTo(stagingRootUri, stagingDiskRoot, spec, events);
            RewriteTresRootUri(stagingDiskRoot, stagingRootUri, PackVirtualRoot);

            PackExternalAssetsResult packResult = PackExternalAssets.Pack(new PackExternalAssets.PackOptions(
                SourceDir: stagingDiskRoot,
                OutDir: fullOutDir,
                Only: PackDomainFilter.All,
                PrepareSignature: signature));

            return new SyntheticPckPairResult(
                OutDir: fullOutDir,
                AssetsPackPath: Path.Combine(fullOutDir, ExternalAssetPackPolicy.AssetsPackFileName),
                AudioPackPath: Path.Combine(fullOutDir, ExternalAssetPackPolicy.AudioPackFileName),
                PrepareSignature: signature,
                PackResult: packResult);
        }
        finally
        {
            DeleteDirectorySafe(stagingDiskRoot);
        }
    }

    public void Dispose()
    {
        DeleteDirectorySafe(DiskRoot);
    }

    private static void RewriteTresRootUri(string diskRoot, string fromRootUri, string toRootUri)
    {
        foreach (string file in Directory.EnumerateFiles(diskRoot, "*.tres", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file, Utf8NoBom);
            if (!text.Contains(fromRootUri, StringComparison.Ordinal))
                continue;
            File.WriteAllText(file, text.Replace(fromRootUri, toRootUri, StringComparison.Ordinal), Utf8NoBom);
        }
    }

    private static void MaterializeTo(
        string rootUri, string diskRoot, SyntheticCampaignSpec spec, PalGlobalEventObject[] events)
    {
        Directory.CreateDirectory(diskRoot);

        // ------------------------------------------------------------------
        // 1. World domain (World/*)
        // ------------------------------------------------------------------
        string worldRoot = $"{rootUri}/World";
        var palettesById = new Dictionary<int, PalPalette>();
        foreach (int paletteId in spec.PaletteIds)
        {
            int pid = paletteId;
            var day = SavePrototypeRef(rootUri, $"World/Palettes/Palette-{pid}.tres", $"pal:{pid}:day",
                () => SyntheticPalette.CreateResource(pid, "day"));
            SavePrototypeBytes(rootUri, $"World/Palettes/Palette-{pid}-night.tres", $"pal:{pid}:night",
                () => SyntheticPalette.CreateResource(pid, "night"));
            palettesById[pid] = day;
        }
        PalPalette defaultPalette = palettesById[0];

        var mapsById = new Dictionary<int, PalMap>();
        foreach (int mapId in spec.Scenes.Select(s => s.MapId).Union(spec.DynamicMapIds).Order())
        {
            spec.BlockedCellsByMap.TryGetValue(mapId, out HashSet<int>? blockedCells);
            mapsById[mapId] = SaveMap(rootUri, mapId, blockedCells);
        }

        var allWorldSpriteIds = new SortedSet<int>(spec.WorldSpriteIds);
        foreach (PalGlobalEventObject obj in events)
        {
            if (obj.SpriteId > 0) allWorldSpriteIds.Add(obj.SpriteId);
        }
        foreach (SyntheticSceneSpec scene in spec.Scenes)
        {
            if (scene.SpriteIds is null) continue;
            foreach (int sid in scene.SpriteIds)
                if (sid > 0) allWorldSpriteIds.Add(sid);
        }

        var spritesById = new Dictionary<int, PalSprite>();
        var spriteUris = new Godot.Collections.Dictionary<int, string>();
        foreach (int sid in allWorldSpriteIds)
        {
            int id = sid;
            string rel = $"World/Sprites/Sprite-{id}.tres";
            spritesById[id] = SavePrototypeRef(rootUri, rel, $"wspr:{id}",
                () => SyntheticIndexedFrame.CreateSprite(id, frameCount: 16, width: 16, height: 24, createRgbaTexture: true));
            spriteUris[id] = $"{rootUri}/{rel}";
        }

        Save(rootUri, new PalGlobalEventObjects
        {
            FormatVersion = 1,
            SourceIdentity = spec.SourceIdentity,
            Objects = events,
        }, "World/GlobalEventObjects.tres");

        var parsedCmds = JsonNode.Parse(spec.CommandsJson)!.AsArray();
        int instructionCount = parsedCmds.Count;
        string indexText = $$"""
            {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{instructionCount}},"byteLength":{{instructionCount * 8}},"sha256":"{{spec.SourceIdentity}}"},"files":["world"]}
            """;
        string fileText = $$"""
            {"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":{{spec.CommandsJson}}}
            """;
        var archive = new PalEventArchive
        {
            FormatVersion = 1,
            SourceIdentity = spec.SourceIdentity,
            InstructionCount = instructionCount,
            IndexText = indexText,
        };
        archive.EventFiles["world"] = fileText;
        Save(rootUri, archive, "World/EventArchive.tres");

        var baseline = new PalWorldNewGameBaseline
        {
            FormatVersion = 1,
            SceneId = 1,
            EnteringScene = true,
            PartyOffsetX = 160,
            PartyOffsetY = 112,
            PartyRoleIds = spec.BaselinePartyRoleIds.ToArray(),
        };
        foreach (PalCampaignRole role in spec.Roles)
        {
            baseline.Roles.Add(new PalWorldRoleBaseline
            {
                RoleId = role.RoleId,
                SpriteNum = role.SpriteNum,
                Level = role.Level,
                MaxHp = role.MaxHp,
                Hp = role.Hp,
                MaxMp = role.MaxMp,
                Mp = role.Mp,
                Equipment = role.Equipment.ToArray(),
                AttackStrength = role.AttackStrength,
                AttackAll = role.AttackAll,
                MagicStrength = role.MagicStrength,
                Defense = role.Defense,
                Dexterity = role.Dexterity,
                FleeRate = role.FleeRate,
                WalkFrames = role.WalkFrames,
                CooperativeMagic = role.CooperativeMagic,
                Magic = role.Magics.ToArray(),
            });
        }

        var worldManifest = new PalWorldManifest
        {
            FormatVersion = 1,
            BundleSha256 = spec.SourceIdentity,
            ScenesSelection = string.Join(",", spec.Scenes.Select(s => s.SceneId)),
            TotalSceneCount = spec.Scenes.Count,
            SelectedSceneIds = spec.Scenes.Select(s => s.SceneId).ToArray(),
            DefaultPaletteId = 0,
            DefaultLighting = "day",
            SpriteUris = spriteUris,
            PartyRoleSpriteIds = spec.Roles.Select(r => r.SpriteNum).ToArray(),
            PartyRoleWalkFrames = spec.Roles.Select(r => r.WalkFrames).ToArray(),
            PartyRoleNameWords = Enumerable.Repeat(0, spec.Roles.Count).ToArray(),
            FollowerSpriteIds = spec.FollowerSpriteIds,
            GlobalEventObjectsUri = $"{worldRoot}/GlobalEventObjects.tres",
            EventArchiveUri = $"{worldRoot}/EventArchive.tres",
            NewGameBaseline = baseline,
        };
        foreach (int paletteId in spec.PaletteIds)
        {
            worldManifest.PaletteUris[paletteId] = $"{worldRoot}/Palettes/Palette-{paletteId}.tres";
            worldManifest.NightPaletteUris[paletteId] = $"{worldRoot}/Palettes/Palette-{paletteId}-night.tres";
        }
        foreach (int mapId in mapsById.Keys.Order())
        {
            worldManifest.Maps.Add(new PalWorldMapRecord
            {
                MapId = mapId,
                MapResourceUri = $"{worldRoot}/Maps/Map-{mapId}.tres",
                TilesResourceUri = $"{worldRoot}/Tiles/Tiles-{mapId}.tres",
            });
        }
        foreach (SyntheticSceneSpec scene in spec.Scenes)
        {
            int[] sceneSpriteIds = scene.SpriteIds ?? [];
            var sceneData = new PalSceneData
            {
                SceneId = scene.SceneId,
                MapId = scene.MapId,
                WScriptOnEnter = scene.WScriptOnEnter,
                WScriptOnTeleport = scene.WScriptOnTeleport,
                WEventObjectIndex = scene.WEventObjectIndex,
                NextEventObjectIndex = scene.NextEventObjectIndex,
                BundleSha256 = spec.SourceIdentity,
                SpriteIds = sceneSpriteIds,
                Map = mapsById[scene.MapId],
                Palette = defaultPalette,
            };
            foreach (int sid in sceneSpriteIds)
                sceneData.Sprites.Add(spritesById[sid]);
            string relScene = $"World/Scenes/Scene-{scene.SceneId}.tres";
            Save(rootUri, sceneData, relScene);
            worldManifest.Scenes.Add(new PalWorldSceneRecord
            {
                SceneId = scene.SceneId,
                MapId = scene.MapId,
                WScriptOnEnter = scene.WScriptOnEnter,
                WScriptOnTeleport = scene.WScriptOnTeleport,
                WEventObjectIndex = scene.WEventObjectIndex,
                NextEventObjectIndex = scene.NextEventObjectIndex,
                Selected = true,
                SpriteIds = sceneSpriteIds,
                SceneResourceUri = $"{rootUri}/{relScene}",
            });
        }
        Save(rootUri, worldManifest, "World/WorldManifest.tres");

        // ------------------------------------------------------------------
        // 2. Dialogue domain (Dialogue/Dialogue/*)
        // ------------------------------------------------------------------
        var extraFontTexts = new List<string>();
        foreach (var (_, words) in spec.WordsByLanguage)
            extraFontTexts.AddRange(words.Values);
        foreach (var (_, ranges) in spec.MessagesByLanguage)
        {
            foreach (PalDialogueMessageRange range in ranges)
            {
                foreach (PalDialogueMessageEntry entry in range.Entries)
                {
                    if (!string.IsNullOrEmpty(entry.Text))
                        extraFontTexts.Add(entry.Text);
                }
            }
        }
        SavePrototypeBytes(rootUri, "Dialogue/Dialogue/Font.tres",
            ComputeFontCacheKey(extraFontTexts, spec.SourceIdentity),
            () => SyntheticFont.Create(extraFontTexts, spec.SourceIdentity));

        foreach (string lang in new[] { "zh-Hans", "en" })
        {
            var langRes = new PalDialogueLanguage
            {
                FormatVersion = 1,
                Language = lang,
                SourceIdentity = spec.SourceIdentity,
            };
            if (spec.MessagesByLanguage.TryGetValue(lang, out List<PalDialogueMessageRange>? ranges))
            {
                foreach (PalDialogueMessageRange range in ranges)
                    langRes.Messages.Add(CloneMessageRange(range));
            }
            if (spec.WordsByLanguage.TryGetValue(lang, out Dictionary<int, string>? words))
            {
                foreach ((int wordId, string wordText) in words)
                    langRes.Words[wordId] = wordText;
            }
            Save(rootUri, langRes, $"Dialogue/Dialogue/Language.{lang}.tres");
        }
        for (int promptFrame = 0; promptFrame < 3; promptFrame++)
        {
            int frame = promptFrame;
            SavePrototypeBytes(rootUri, $"Dialogue/Dialogue/Prompt-{frame:D2}.tres",
                $"prompt:{frame}:{spec.SourceIdentity}",
                () => SyntheticIndexedFrame.CreateDialogueImage(16, 16, (byte)(10 + frame), spec.SourceIdentity));
        }
        foreach (int portraitId in spec.PortraitIds)
        {
            int pid = portraitId;
            SavePrototypeBytes(rootUri, $"Dialogue/Dialogue/Portrait-{pid:D3}.tres",
                $"portrait:{pid}:{spec.SourceIdentity}",
                () => SyntheticIndexedFrame.CreateDialogueImage(48, 48, (byte)((pid % 200) + 20), spec.SourceIdentity));
        }

        // ------------------------------------------------------------------
        // 3. Audio domain (Audio/*)
        // ------------------------------------------------------------------
        var audioManifest = new PalAudioManifest
        {
            FormatVersion = 2,
            BundleSha256 = spec.SourceIdentity,
        };
        foreach (int bgmId in spec.BgmTrackIds)
        {
            int id = bgmId;
            string rel = $"Audio/Bgm/bgm_{id:D4}.res";
            string uri = $"{rootUri}/{rel}";
            SavePrototypeBytes(rootUri, rel, $"bgm:{id}:{spec.SourceIdentity}",
                () => SyntheticAudio.CreateRixTrack(id, SyntheticAudio.DefaultRixSampleRate, spec.SourceIdentity));
            audioManifest.BgmTracks.Add(new PalAudioTrackRecord
            {
                TrackId = id,
                StreamUri = uri,
                SampleRate = SyntheticAudio.DefaultRixSampleRate,
                SampleCount = 0,
                LoopEnabled = true,
                LoopBeginSample = 0,
                LoopEndSample = 0,
                SourceArchive = "mus.mkf",
                SourceSha256 = spec.SourceIdentity,
                WavSha256 = spec.SourceIdentity,
                Format = "rix",
            });
            audioManifest.BgmStreamUris[id] = uri;
        }
        foreach (int sfxId in spec.SfxTrackIds)
        {
            string rel = $"Audio/Sfx/sfx_{sfxId:D4}.res";
            string uri = $"{rootUri}/{rel}";
            SavePrototypeBytes(rootUri, rel, "sfx:default",
                () => SyntheticAudio.CreateSfxWav(SyntheticAudio.DefaultSfxSampleRate, SyntheticAudio.DefaultSfxSampleCount));
            audioManifest.SfxTracks.Add(new PalAudioTrackRecord
            {
                TrackId = sfxId,
                StreamUri = uri,
                SampleRate = SyntheticAudio.DefaultSfxSampleRate,
                SampleCount = SyntheticAudio.DefaultSfxSampleCount,
                LoopEnabled = false,
                LoopBeginSample = 0,
                LoopEndSample = 0,
                SourceArchive = "sounds.mkf",
                SourceSha256 = spec.SourceIdentity,
                WavSha256 = spec.SourceIdentity,
                Format = "qoa",
            });
            audioManifest.SfxStreamUris[sfxId] = uri;
        }
        Save(rootUri, audioManifest, "Audio/PalAudioManifest.tres");

        // ------------------------------------------------------------------
        // 4. Cutscenes domain (Cutscenes/*)
        // ------------------------------------------------------------------
        var cutsceneManifest = new PalCutsceneManifest
        {
            FormatVersion = 1,
            BundleSha256 = spec.SourceIdentity,
        };
        foreach ((int fbpId, byte[] indices) in spec.FbpImages.OrderBy(kv => kv.Key))
        {
            int id = fbpId;
            byte[] data = indices;
            string rel = $"Cutscenes/Fbp/fbp_{id:D4}.res";
            string fbpKey = $"fbp:{id}:{spec.SourceIdentity}:{Convert.ToHexString(SHA256.HashData(data))}";
            SavePrototypeBytes(rootUri, rel, fbpKey, () => new PalFbpImage
            {
                FbpId = id,
                Width = PalFbpImage.ExpectedWidth,
                Height = PalFbpImage.ExpectedHeight,
                Indices = data.ToArray(),
                SourceArchive = "fbp.mkf",
                SourceSha256 = spec.SourceIdentity,
                IndicesSha256 = spec.SourceIdentity,
            });
            cutsceneManifest.FbpImageUris[id] = $"{rootUri}/{rel}";
        }
        foreach (int rngId in spec.RngMovieIds)
        {
            int id = rngId;
            string rel = $"Cutscenes/Rng/rng_{id:D4}.res";
            SavePrototypeBytes(rootUri, rel, $"rng:{id}:{spec.SourceIdentity}", () => new PalRngMovie
            {
                MovieId = id,
                Width = PalFbpImage.ExpectedWidth,
                Height = PalFbpImage.ExpectedHeight,
                FrameCount = 1,
                FrameOffsets = [0, 0],
                FrameBytecodeBlob = [],
                SourceArchive = "rng.mkf",
                SourceSha256 = spec.SourceIdentity,
                BinarySha256 = spec.SourceIdentity,
            });
            cutsceneManifest.RngMovieUris[id] = $"{rootUri}/{rel}";
            cutsceneManifest.RngFrameCounts[id] = 1;
        }
        foreach (int mgoId in spec.MgoSpriteIds)
        {
            int id = mgoId;
            string rel = $"Cutscenes/Sprites/mgo_{id:D4}.res";
            SavePrototypeBytes(rootUri, rel, $"mgo:{id}:{spec.SourceIdentity}",
                () => SyntheticIndexedFrame.CreateCutsceneSprite(id, frameCount: 1, width: 16, height: 16, sourceIdentity: spec.SourceIdentity));
            cutsceneManifest.MgoSpriteUris[id] = $"{rootUri}/{rel}";
            cutsceneManifest.MgoFrameCounts[id] = 1;
        }
        Save(rootUri, cutsceneManifest, "Cutscenes/PalCutsceneManifest.tres");

        // ------------------------------------------------------------------
        // 5. CampaignData domain (CampaignData/PalCampaignData.tres)
        // ------------------------------------------------------------------
        var campaign = new PalCampaignData
        {
            FormatVersion = 1,
            Profile = "faithful",
            ObjectVariant = "win95",
            SourceSha256 = spec.SourceIdentity,
            BattleEffectPreMagicIndices = spec.PreMagicIndices,
            LevelUpExp = Enumerable.Range(0, 100).Select(i => i * 100).ToArray(),
            EnemyPosX = Enumerable.Repeat(100, 25).ToArray(),
            EnemyPosY = Enumerable.Repeat(120, 25).ToArray(),
        };
        foreach (PalCampaignRole role in spec.Roles) campaign.Roles.Add(CloneRole(role));
        foreach (PalCampaignStore store in spec.Stores) campaign.Stores.Add(new PalCampaignStore { StoreId = store.StoreId, Items = store.Items.ToArray() });
        foreach (PalCampaignEnemy enemy in spec.Enemies) campaign.Enemies.Add(CloneEnemy(enemy));
        foreach (PalCampaignEnemyTeam team in spec.EnemyTeams) campaign.EnemyTeams.Add(new PalCampaignEnemyTeam { TeamId = team.TeamId, Enemies = team.Enemies.ToArray() });
        foreach (PalCampaignMagic magic in spec.Magics) campaign.Magics.Add(CloneMagic(magic));
        foreach (PalCampaignObject obj in spec.Objects) campaign.Objects.Add(new PalCampaignObject { ObjectId = obj.ObjectId, View = obj.View, RawWords = obj.RawWords.ToArray() });
        foreach (PalCampaignBattleField bf in spec.BattleFields)
        {
            campaign.BattleFields.Add(new PalCampaignBattleField
            {
                BattleFieldId = bf.BattleFieldId,
                ScreenWave = bf.ScreenWave,
                MagicEffect = bf.MagicEffect.ToArray(),
            });
        }
        if (spec.WordsByLanguage.TryGetValue("zh-Hans", out Dictionary<int, string>? zhWords))
        {
            foreach ((int id, string text) in zhWords) campaign.WordsZhHans[id] = text;
        }
        if (spec.WordsByLanguage.TryGetValue("en", out Dictionary<int, string>? enWords))
        {
            foreach ((int id, string text) in enWords) campaign.WordsEn[id] = text;
        }
        Save(rootUri, campaign, "CampaignData/PalCampaignData.tres");

        // ------------------------------------------------------------------
        // 6..11. Native sprite/bitmap domains
        // ------------------------------------------------------------------
        // 6. UiSprite (DATA.MKF #9 — 71 frames)
        SavePrototypeBytes(rootUri, "UiSprite/Sprites/9.res", "ui:9", () => SyntheticUiSprite.Create());

        // 7. EffectSprite (DATA.MKF #10)
        int effectFrames = spec.PreMagicIndices.Length == 0 ? 4 : 25 + 10 * spec.PreMagicIndices.Max();
        SavePrototypeBytes(rootUri, "EffectSprite/Sprites/10.res", $"eff:10:{effectFrames}",
            () => SyntheticIndexedFrame.CreateSprite(10, effectFrames, width: 24, height: 24, baseColorIndex: 30));

        // 8. FireEffects (FIRE.MKF)
        foreach (int fireId in spec.FireEffectIds)
        {
            int id = fireId;
            SavePrototypeBytes(rootUri, $"FireEffects/Sprites/{id}.res", $"fire:{id}",
                () => SyntheticIndexedFrame.CreateSprite(id, frameCount: 4, width: 24, height: 24, baseColorIndex: 40));
        }

        // 9. FighterSprites (F.MKF)
        foreach (int fighterId in spec.FighterSpriteIds)
        {
            int id = fighterId;
            SavePrototypeBytes(rootUri, $"FighterSprites/Sprites/{id}.res", $"fighter:{id}",
                () => SyntheticIndexedFrame.CreateSprite(id, frameCount: 11, width: 24, height: 32, baseColorIndex: 50));
        }

        // 10. EnemySprites (ABC.MKF)
        foreach (int enemySpriteId in spec.EnemySpriteIds)
        {
            int id = enemySpriteId;
            SavePrototypeBytes(rootUri, $"EnemySprites/Sprites/{id}.res", $"enemy:{id}",
                () => SyntheticIndexedFrame.CreateSprite(id, frameCount: 4, width: 32, height: 32, baseColorIndex: 60));
        }

        // 11. ItemBitmaps (BALL.MKF)
        foreach (int itemBitmapId in spec.ItemBitmapIds)
        {
            int id = itemBitmapId;
            SavePrototypeBytes(rootUri, $"ItemBitmaps/Sprites/{id}.res", $"item:{id}",
                () => SyntheticIndexedFrame.CreateSprite(id, frameCount: 1, width: 24, height: 24, baseColorIndex: 70));
        }
    }

    private static PalMap SaveMap(string rootUri, int mapId, HashSet<int>? blockedCells)
    {
        string tilesRel = $"World/Tiles/Tiles-{mapId}.tres";
        string tilesKey = $"tiles:{mapId}";
        PalTiles CreateTiles()
        {
            var created = new PalTiles { MapId = mapId };
            for (int f = 0; f < 2; f++)
                created.Frames.Add(SyntheticIndexedFrame.Create(f, 32, 15, (byte)(2 + f), alpha: 255, createRgbaTexture: true));
            return created;
        }

        string rel = $"World/Maps/Map-{mapId}.tres";
        bool unblocked = blockedCells is null || blockedCells.Count == 0;
        string mapKey = $"map:{mapId}";
        if (unblocked && PrototypeMapTemplates.TryGetValue(mapKey, out var cachedMap))
        {
            SavePrototypeBytes(rootUri, tilesRel, tilesKey, CreateTiles);
            string uri = $"{rootUri}/{rel}";
            string full = ProjectSettings.GlobalizePath(uri);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, cachedMap.Text.Replace(cachedMap.ProtoRootUri, rootUri, StringComparison.Ordinal), Utf8NoBom);
            var stub = new PalMap();
            stub.SetPathCache(uri);
            return stub;
        }

        var tiles = SavePrototypeRef(rootUri, tilesRel, tilesKey, CreateTiles);

        const int cells = 16384;
        var topFrames = new int[cells];
        Array.Fill(topFrames, -1);
        var rawCells = new long[cells];
        var blocked = new byte[cells];
        if (blockedCells is not null)
        {
            foreach (int cell in blockedCells)
            {
                if (cell >= 0 && cell < cells)
                {
                    blocked[cell] = 1;
                    rawCells[cell] = 0x2000;
                }
            }
        }
        var map = new PalMap
        {
            MapId = mapId,
            Width = 64,
            Height = 128,
            HalfRows = 2,
            DecodedByteLength = 65536,
            CellOrder = "[y,x,h]",
            Tiles = tiles,
            RawCells = rawCells,
            BottomFrames = new int[cells],
            TopFrames = topFrames,
            BottomHeights = new int[cells],
            TopHeights = new int[cells],
            Blocked = blocked,
        };
        PalMap saved = Save(rootUri, map, rel);
        if (unblocked)
        {
            string full = ProjectSettings.GlobalizePath($"{rootUri}/{rel}");
            string text = File.ReadAllText(full, Utf8NoBom);
            if (text.Contains("uid://", StringComparison.Ordinal))
                throw new InvalidOperationException($"Map prototype unexpectedly contained a UID: {rel}");
            string expectedTilesRef = $"path=\"{rootUri}/{tilesRel}\"";
            int first = text.IndexOf(rootUri, StringComparison.Ordinal);
            if (first < 0
                || text.IndexOf(rootUri, first + rootUri.Length, StringComparison.Ordinal) >= 0
                || !text.Contains(expectedTilesRef, StringComparison.Ordinal))
                throw new InvalidOperationException($"Map prototype expected exactly one tiles rootUri reference: {rel}");
            PrototypeMapTemplates.TryAdd(mapKey, (rootUri, text));
        }
        return saved;
    }

    private static string ComputeFontCacheKey(IEnumerable<string> extraTexts, string sourceIdentity)
    {
        var chars = new SortedSet<char>();
        foreach (string text in extraTexts)
        {
            if (string.IsNullOrEmpty(text)) continue;
            foreach (char ch in text)
            {
                if (ch >= 0x20) chars.Add(ch);
            }
        }
        string extra = chars.Count == 0 ? string.Empty : new string(chars.ToArray());
        return $"font:{sourceIdentity}:{Convert.ToHexString(SHA256.HashData(Utf8NoBom.GetBytes(extra)))}";
    }

    private static void SavePrototypeBytes(string rootUri, string rel, string cacheKey, Func<Resource> factory)
    {
        string uri = $"{rootUri}/{rel}";
        string full = ProjectSettings.GlobalizePath(uri);
        if (PrototypeBytes.TryGetValue(cacheKey, out byte[]? cached))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, cached);
            return;
        }
        Save(rootUri, factory(), rel);
        byte[] bytes = File.ReadAllBytes(full);
        ValidateSelfContainedPrototype(rel, rootUri, bytes);
        PrototypeBytes.TryAdd(cacheKey, bytes);
    }

    private static T SavePrototypeRef<T>(string rootUri, string rel, string cacheKey, Func<T> factory)
        where T : Resource, new()
    {
        string uri = $"{rootUri}/{rel}";
        string full = ProjectSettings.GlobalizePath(uri);
        if (PrototypeBytes.TryGetValue(cacheKey, out byte[]? cached))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, cached);
            var stub = new T();
            stub.SetPathCache(uri);
            return stub;
        }
        T saved = Save(rootUri, factory(), rel);
        byte[] bytes = File.ReadAllBytes(full);
        ValidateSelfContainedPrototype(rel, rootUri, bytes);
        PrototypeBytes.TryAdd(cacheKey, bytes);
        return saved;
    }

    private static void ValidateSelfContainedPrototype(string rel, string rootUri, byte[] bytes)
    {
        if (rel.EndsWith(".tres", StringComparison.OrdinalIgnoreCase))
        {
            string text = Utf8NoBom.GetString(bytes);
            if (text.Contains("uid://", StringComparison.Ordinal))
                throw new InvalidOperationException($"Self-contained prototype unexpectedly contained a UID: {rel}");
            if (text.Contains(rootUri, StringComparison.Ordinal))
                throw new InvalidOperationException($"Self-contained prototype unexpectedly referenced rootUri: {rel}");
            return;
        }
        if (bytes.AsSpan().IndexOf(Utf8NoBom.GetBytes(rootUri)) >= 0)
            throw new InvalidOperationException($"Binary prototype unexpectedly referenced rootUri: {rel}");
        if (bytes.AsSpan().IndexOf("uid://"u8) >= 0)
            throw new InvalidOperationException($"Binary prototype unexpectedly contained a UID string: {rel}");
    }

    private static T Save<T>(string rootUri, T resource, string rel) where T : Resource
    {
        string uri = $"{rootUri}/{rel}";
        string full = ProjectSettings.GlobalizePath(uri);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        Error err = ResourceSaver.Save(resource, uri);
        if (err != Error.Ok)
            throw new InvalidOperationException($"Failed to save synthetic resource '{uri}': {err}");
        resource.SetPathCache(uri);
        return resource;
    }

    private static PalDialogueMessageRange CloneMessageRange(PalDialogueMessageRange src)
    {
        var clone = new PalDialogueMessageRange
        {
            StartMessageId = src.StartMessageId,
            EndMessageId = src.EndMessageId,
        };
        foreach (PalDialogueMessageEntry entry in src.Entries)
            clone.Entries.Add(new PalDialogueMessageEntry { Kind = entry.Kind, Text = entry.Text });
        return clone;
    }

    private static PalCampaignRole CloneRole(PalCampaignRole src) =>
        new()
        {
            RoleId = src.RoleId,
            Avatar = src.Avatar,
            BattleSprite = src.BattleSprite,
            SpriteNum = src.SpriteNum,
            NameWord = src.NameWord,
            AttackAll = src.AttackAll,
            Level = src.Level,
            MaxHp = src.MaxHp,
            Hp = src.Hp,
            MaxMp = src.MaxMp,
            Mp = src.Mp,
            Equipment = src.Equipment.ToArray(),
            AttackStrength = src.AttackStrength,
            MagicStrength = src.MagicStrength,
            Defense = src.Defense,
            Dexterity = src.Dexterity,
            FleeRate = src.FleeRate,
            PoisonResistance = src.PoisonResistance,
            ElementalResistance = src.ElementalResistance.ToArray(),
            CoveredBy = src.CoveredBy,
            Magics = src.Magics.ToArray(),
            WalkFrames = src.WalkFrames,
            CooperativeMagic = src.CooperativeMagic,
            DeathSound = src.DeathSound,
            AttackSound = src.AttackSound,
            WeaponSound = src.WeaponSound,
            CriticalSound = src.CriticalSound,
            MagicSound = src.MagicSound,
            CoverSound = src.CoverSound,
            DyingSound = src.DyingSound,
        };

    private static PalCampaignMagic CloneMagic(PalCampaignMagic src) =>
        new()
        {
            MagicId = src.MagicId,
            Effect = src.Effect,
            Type = src.Type,
            XOffset = src.XOffset,
            YOffset = src.YOffset,
            SummonEffect = src.SummonEffect,
            LayerOffset = src.LayerOffset,
            Speed = src.Speed,
            KeepEffect = src.KeepEffect,
            FireDelay = src.FireDelay,
            EffectTimes = src.EffectTimes,
            Shake = src.Shake,
            Wave = src.Wave,
            Unknown = src.Unknown,
            CostMp = src.CostMp,
            BaseDamage = src.BaseDamage,
            Elemental = src.Elemental,
            Sound = src.Sound,
        };

    private static PalCampaignEnemy CloneEnemy(PalCampaignEnemy src) =>
        new()
        {
            EnemyId = src.EnemyId,
            IdleFrames = src.IdleFrames,
            MagicFrames = src.MagicFrames,
            AttackFrames = src.AttackFrames,
            IdleAnimSpeed = src.IdleAnimSpeed,
            ActWaitFrames = src.ActWaitFrames,
            YPosOffset = src.YPosOffset,
            AttackSound = src.AttackSound,
            ActionSound = src.ActionSound,
            MagicSound = src.MagicSound,
            DeathSound = src.DeathSound,
            CallSound = src.CallSound,
            Health = src.Health,
            Exp = src.Exp,
            Cash = src.Cash,
            Level = src.Level,
            MagicId = src.MagicId,
            MagicRate = src.MagicRate,
            AttackEquivItemId = src.AttackEquivItemId,
            AttackEquivItemRate = src.AttackEquivItemRate,
            StealItemId = src.StealItemId,
            StealItemCount = src.StealItemCount,
            AttackStrength = src.AttackStrength,
            MagicStrength = src.MagicStrength,
            Defense = src.Defense,
            Dexterity = src.Dexterity,
            FleeRate = src.FleeRate,
            PoisonResistance = src.PoisonResistance,
            ElementalResistance = src.ElementalResistance.ToArray(),
            PhysicalResistance = src.PhysicalResistance,
            DualMove = src.DualMove,
            CollectValue = src.CollectValue,
        };

    private static void DeleteDirectorySafe(string diskPath)
    {
        if (!Directory.Exists(diskPath))
            return;
        try
        {
            Directory.Delete(diskPath, recursive: true);
        }
        catch (IOException)
        {
            // Retry once after clearing read-only attributes if any.
            foreach (string file in Directory.GetFiles(diskPath, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(diskPath, recursive: true);
        }
    }
}

internal sealed class SyntheticCampaignSpec
{
    public string SourceIdentity { get; set; } = SyntheticCampaignFixture.DefaultSourceIdentity;
    public string CommandsJson { get; set; } = """
        [
          {"label":"L0000","op":"end","mode":"keep","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}
        ]
        """;
    public List<SyntheticSceneSpec> Scenes { get; } =
    [
        new SyntheticSceneSpec(SceneId: 1, MapId: 1, WEventObjectIndex: 0, NextEventObjectIndex: 2, SpriteIds: [10, 11]),
    ];
    public HashSet<int> DynamicMapIds { get; } = [];
    public Dictionary<int, HashSet<int>> BlockedCellsByMap { get; } = new();
    public SortedSet<int> PaletteIds { get; } = [0, 1, 3];
    public SortedSet<int> WorldSpriteIds { get; } = [1, 2, 3, 4, 5, 6, 10, 11];
    public int[] FollowerSpriteIds { get; set; } = [];
    public List<PalGlobalEventObject> EventObjects { get; } =
    [
        new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = 0, SpriteId = 10, SpriteFrames = 1 },
        new PalGlobalEventObject { OwnerId = 2, X = 224, Y = 160, State = 2, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 },
    ];
    public List<int> BaselinePartyRoleIds { get; } = [0];
    public List<PalCampaignRole> Roles { get; } = BuildDefaultRoles();
    public List<PalCampaignStore> Stores { get; } =
    [
        new PalCampaignStore { StoreId = 0, Items = [201, 202, 203] },
        new PalCampaignStore { StoreId = 1, Items = [101] },
    ];
    public List<PalCampaignEnemy> Enemies { get; } =
    [
        new PalCampaignEnemy
        {
            EnemyId = 1,
            IdleFrames = 1,
            IdleAnimSpeed = 1,
            AttackFrames = 1,
            Health = 10,
            Exp = 50,
            Cash = 120,
            Level = 1,
            AttackStrength = 5,
            Defense = 1,
            Dexterity = 1,
            FleeRate = 1,
            ElementalResistance = new int[5],
        },
    ];
    public List<PalCampaignEnemyTeam> EnemyTeams { get; } =
    [
        new PalCampaignEnemyTeam { TeamId = 1, Enemies = [1] },
    ];
    public List<PalCampaignMagic> Magics { get; } = [];
    public List<PalCampaignObject> Objects { get; } =
    [
        new PalCampaignObject { ObjectId = 101, View = "item", RawWords = [0, 100, 0, 0, 0, 0, 32] },
        new PalCampaignObject { ObjectId = 201, View = "item", RawWords = [0, 20, 0, 0, 0, 0, 32] },
        new PalCampaignObject { ObjectId = 202, View = "item", RawWords = [0, 30, 0, 0, 0, 0, 32] },
        new PalCampaignObject { ObjectId = 203, View = "item", RawWords = [0, 40, 0, 0, 0, 0, 32] },
    ];
    public List<PalCampaignBattleField> BattleFields { get; } =
    [
        new PalCampaignBattleField { BattleFieldId = 0, ScreenWave = 0, MagicEffect = new int[5] },
    ];
    public Dictionary<string, List<PalDialogueMessageRange>> MessagesByLanguage { get; } = new(StringComparer.Ordinal)
    {
        ["zh-Hans"] =
        [
            new PalDialogueMessageRange
            {
                StartMessageId = 1,
                EndMessageId = 1,
                Entries = [new PalDialogueMessageEntry { Kind = PalDialogueMessageEntry.EntryKind.Text, Text = "合成测试对话" }],
            },
        ],
        ["en"] =
        [
            new PalDialogueMessageRange
            {
                StartMessageId = 1,
                EndMessageId = 1,
                Entries = [new PalDialogueMessageEntry { Kind = PalDialogueMessageEntry.EntryKind.Text, Text = "Synthetic dialogue" }],
            },
        ],
    };
    public Dictionary<string, Dictionary<int, string>> WordsByLanguage { get; } = new(StringComparer.Ordinal)
    {
        ["zh-Hans"] = new()
        {
            [101] = "止血草",
            [201] = "鼠儿果",
            [202] = "还魂香",
            [203] = "天仙玉露",
        },
        ["en"] = new()
        {
            [101] = "Herb",
            [201] = "Berry",
            [202] = "Incense",
            [203] = "Dew",
        },
    };
    public SortedSet<int> PortraitIds { get; } = [1];
    public Dictionary<int, byte[]> FbpImages { get; } = new()
    {
        [0] = CreateSyntheticFbp(0),
        [1] = CreateSyntheticFbp(1),
        [2] = CreateSyntheticFbp(2),
        [3] = CreateSyntheticFbp(3),
        [4] = CreateSyntheticFbp(4),
    };
    public SortedSet<int> RngMovieIds { get; } = [0, 6];
    public SortedSet<int> MgoSpriteIds { get; } = [1, 71, 73];
    public SortedSet<int> BgmTrackIds { get; } = [1, 2, 3, 4, 5];
    public SortedSet<int> SfxTrackIds { get; } = [0, 1, 28, 29, 45, 47, 78, 212];
    public SortedSet<int> EnemySpriteIds { get; } = [0, 1];
    public int[] PreMagicIndices { get; set; } = [];
    public SortedSet<int> FighterSpriteIds { get; } = [0, 1, 2, 3, 4, 5];
    public SortedSet<int> FireEffectIds { get; } = [0, 1];
    public SortedSet<int> ItemBitmapIds { get; } = [0, 1];

    internal static byte[] CreateSyntheticFbp(int fbpId)
    {
        var data = new byte[PalFbpImage.ExpectedByteLength];
        for (int i = 0; i < data.Length; i++)
            data[i] = (byte)(((i + fbpId * 17) % 250) + 1);
        return data;
    }

    private static List<PalCampaignRole> BuildDefaultRoles()
    {
        var list = new List<PalCampaignRole>(6);
        for (int r = 0; r < 6; r++)
        {
            list.Add(new PalCampaignRole
            {
                RoleId = r,
                BattleSprite = r,
                SpriteNum = r + 1,
                Level = 1,
                MaxHp = 100,
                Hp = 100,
                MaxMp = 50,
                Mp = 50,
                Equipment = new int[6],
                Magics = new int[32],
                ElementalResistance = new int[5],
                AttackStrength = 90,
                MagicStrength = 20,
                Defense = 20,
                Dexterity = 50,
                FleeRate = 99,
                WalkFrames = 3,
            });
        }
        return list;
    }
}

/// <summary>Fluent builder for <see cref="SyntheticCampaignFixture"/>.</summary>
public sealed class SyntheticCampaignBuilder
{
    private readonly SyntheticCampaignSpec spec = new();

    public SyntheticCampaignBuilder WithSourceIdentity(string sha256)
    {
        spec.SourceIdentity = sha256;
        return this;
    }

    public SyntheticCampaignBuilder WithCommandsJson(string commandsJson)
    {
        spec.CommandsJson = commandsJson;
        return this;
    }

    public SyntheticCampaignBuilder WithEventObject1Trigger(int triggerEntry)
    {
        if (spec.EventObjects.Count > 0)
            spec.EventObjects[0].TriggerEntry = triggerEntry;
        return this;
    }

    public SyntheticCampaignBuilder WithEventObjects(params PalGlobalEventObject[] objects)
    {
        spec.EventObjects.Clear();
        spec.EventObjects.AddRange(objects);
        return this;
    }

    internal SyntheticCampaignBuilder WithFollowerSprites(params int[] spriteIds)
    {
        spec.FollowerSpriteIds = spriteIds;
        spec.WorldSpriteIds.UnionWith(spriteIds);
        return this;
    }

    public SyntheticCampaignBuilder WithScenes(Action<List<SyntheticSceneSpec>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(spec.Scenes);
        return this;
    }

    public SyntheticCampaignBuilder WithAdditionalScene(SyntheticSceneSpec scene)
    {
        spec.Scenes.Add(scene);
        return this;
    }

    internal SyntheticCampaignBuilder WithDynamicMaps(IEnumerable<int> mapIds)
    {
        spec.DynamicMapIds.UnionWith(mapIds);
        return this;
    }

    public SyntheticCampaignBuilder WithBlockedCell(int mapId, int cellIndex, bool blocked = true)
    {
        if (!spec.BlockedCellsByMap.TryGetValue(mapId, out HashSet<int>? set))
        {
            set = new HashSet<int>();
            spec.BlockedCellsByMap[mapId] = set;
        }
        if (blocked) set.Add(cellIndex);
        else set.Remove(cellIndex);
        return this;
    }

    public SyntheticCampaignBuilder WithPalettes(params int[] paletteIds)
    {
        foreach (int id in paletteIds) spec.PaletteIds.Add(id);
        return this;
    }

    public SyntheticCampaignBuilder WithBaselineParty(params int[] roleIds)
    {
        spec.BaselinePartyRoleIds.Clear();
        spec.BaselinePartyRoleIds.AddRange(roleIds);
        return this;
    }

    public SyntheticCampaignBuilder WithRoles(Action<List<PalCampaignRole>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(spec.Roles);
        return this;
    }

    public SyntheticCampaignBuilder WithEnemies(Action<List<PalCampaignEnemy>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(spec.Enemies);
        return this;
    }

    public SyntheticCampaignBuilder WithEnemyTeams(Action<List<PalCampaignEnemyTeam>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(spec.EnemyTeams);
        return this;
    }

    public SyntheticCampaignBuilder WithMagics(Action<List<PalCampaignMagic>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(spec.Magics);
        return this;
    }

    public SyntheticCampaignBuilder WithStores(Action<List<PalCampaignStore>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(spec.Stores);
        return this;
    }

    public SyntheticCampaignBuilder WithObjects(Action<List<PalCampaignObject>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(spec.Objects);
        return this;
    }

    public SyntheticCampaignBuilder WithBattleFields(Action<List<PalCampaignBattleField>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(spec.BattleFields);
        return this;
    }

    public SyntheticCampaignBuilder WithDialogueMessages(string language, Action<List<PalDialogueMessageRange>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        if (!spec.MessagesByLanguage.TryGetValue(language, out List<PalDialogueMessageRange>? list))
        {
            list = new List<PalDialogueMessageRange>();
            spec.MessagesByLanguage[language] = list;
        }
        configure(list);
        return this;
    }

    public SyntheticCampaignBuilder WithWords(string language, Action<Dictionary<int, string>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        if (!spec.WordsByLanguage.TryGetValue(language, out Dictionary<int, string>? dict))
        {
            dict = new Dictionary<int, string>();
            spec.WordsByLanguage[language] = dict;
        }
        configure(dict);
        return this;
    }

    public SyntheticCampaignBuilder WithPortraits(params int[] portraitIds)
    {
        foreach (int id in portraitIds) spec.PortraitIds.Add(id);
        return this;
    }

    public SyntheticCampaignBuilder WithBattlefieldFbps(IReadOnlyDictionary<int, byte[]> fbps)
    {
        ArgumentNullException.ThrowIfNull(fbps);
        foreach ((int id, byte[] bytes) in fbps) spec.FbpImages[id] = bytes.ToArray();
        return this;
    }

    public SyntheticCampaignBuilder WithFbpIds(params int[] fbpIds)
    {
        foreach (int id in fbpIds)
            spec.FbpImages.TryAdd(id, SyntheticCampaignSpec.CreateSyntheticFbp(id));
        return this;
    }

    public SyntheticCampaignBuilder WithRngMovies(params int[] rngIds)
    {
        foreach (int id in rngIds) spec.RngMovieIds.Add(id);
        return this;
    }

    public SyntheticCampaignBuilder WithMgoSprites(params int[] mgoIds)
    {
        foreach (int id in mgoIds) spec.MgoSpriteIds.Add(id);
        return this;
    }

    public SyntheticCampaignBuilder WithBgmTracks(params int[] bgmIds)
    {
        foreach (int id in bgmIds) spec.BgmTrackIds.Add(id);
        return this;
    }

    public SyntheticCampaignBuilder WithSfxTracks(params int[] sfxIds)
    {
        foreach (int id in sfxIds) spec.SfxTrackIds.Add(id);
        return this;
    }

    public SyntheticCampaignBuilder WithEnemySprites(params int[] ids)
    {
        foreach (int id in ids) spec.EnemySpriteIds.Add(id);
        return this;
    }

    public SyntheticCampaignBuilder WithPreMagicIndices(params int[] indices)
    {
        spec.PreMagicIndices = indices;
        return this;
    }

    public SyntheticCampaignBuilder WithFighterSprites(params int[] ids)
    {
        foreach (int id in ids) spec.FighterSpriteIds.Add(id);
        return this;
    }

    public SyntheticCampaignBuilder WithFireEffects(params int[] ids)
    {
        foreach (int id in ids) spec.FireEffectIds.Add(id);
        return this;
    }

    public SyntheticCampaignBuilder WithItemBitmaps(params int[] ids)
    {
        foreach (int id in ids) spec.ItemBitmapIds.Add(id);
        return this;
    }

    internal string SourceIdentity => spec.SourceIdentity;

    /// <summary>Packs directly from the spec without creating a separate loose campaign.</summary>
    public SyntheticPckPairResult BuildPckPair(string outDir, string? prepareSignature = null) =>
        SyntheticCampaignFixture.PackSpec(spec, Guid.NewGuid().ToString("N"), outDir, prepareSignature);

    public SyntheticCampaignFixture Build() =>
        new(spec, System.Guid.NewGuid().ToString("N"));
}
