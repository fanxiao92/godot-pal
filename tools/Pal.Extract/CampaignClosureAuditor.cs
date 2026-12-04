using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Pal.Extract;

public sealed record ClosureCategoryReport(
    string Category,
    int RequiredCount,
    int FoundCount,
    int MissingCount,
    IReadOnlyList<int> MissingIds);

public sealed record CampaignClosureAvailability(
    Func<int, bool> HasMap,
    Func<int, bool> HasSprite,
    Func<int, bool> HasPalette,
    Func<int, bool> HasPortrait,
    Func<int, bool> HasDialogueMessage,
    Func<int, bool> HasAudioBgm,
    Func<int, bool> HasAudioSfx,
    Func<int, bool> HasCutsceneRng,
    Func<int, bool> HasCutsceneFbp,
    Func<int, bool> HasCutsceneMgo,
    Func<int, bool> HasBattleEnemySprite,
    Func<int, bool> HasBattleFighterSprite,
    Func<int, bool> HasBattleFireEffect,
    Func<int, bool> HasBattleEffectSprite,
    Func<int, bool> HasItemIcon,
    Func<int, bool> HasStore);

public sealed record CampaignClosureReport(
    int FormatVersion,
    int SceneCount,
    int ScriptInstructionCount,
    bool Passed,
    int TotalRequired,
    int TotalFound,
    int TotalMissing,
    IReadOnlyList<ClosureCategoryReport> Categories);

/// <summary>
/// Offline static full-closure auditor for all scenes in SSS.MKF (up to 300) and DATA.MKF tables.
/// Verifies 100% of required campaign references exist in a prepared (T3Real .tres/.res) or
/// extracted (.json/.bin/.wav) output tree across maps, sprites, palettes, portraits, dialogue
/// messages, audio (BGM/SFX), cutscenes (RNG/FBP/MGO), battle visuals (ABC/F/FIRE/DATA#10),
/// item icons (BALL), and store tables. Emits zero copyrighted text and zero private paths.
/// </summary>
public static partial class CampaignClosureAuditor
{
    public const int FormatVersion = 1;
    private const int MaximumChunkBytes = 64 * 1024 * 1024;
    private const int ScriptRecordBytes = 8;
    private const int MaxPlayerRoles = 6;

    // Script opcodes referencing external campaign assets (verified against OpcodeRegistry.cs).
    private const ushort OpcodeStartBattle = 0x0007;
    private const ushort OpcodeShowBuyMenu = 0x0026;
    private const ushort OpcodeChangeBattleSprite = 0x0031;
    private const ushort OpcodeTransformCollectedEnemies = 0x0034;
    private const ushort OpcodeSetPlayingRng = 0x0036;
    private const ushort OpcodeSetDialogUpper = 0x003C;
    private const ushort OpcodeSetDialogLower = 0x003D;
    private const ushort OpcodeSetMusic = 0x0043;
    private const ushort OpcodeSetBattleMusic = 0x0045;
    private const ushort OpcodePlaySound = 0x0047;
    private const ushort OpcodeSetBattlefield = 0x004A;
    private const ushort OpcodeShowFbp = 0x0076;
    private const ushort OpcodePlayCdMusic = 0x00A3;
    private const ushort OpcodeScrollFbp = 0x00A4;
    private const ushort OpcodeShowFbpWithEffectSprite = 0x00A5;
    private const ushort OpcodeShowDialog = 0xFFFF;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static CampaignClosureReport Audit(
        string rawDirectory,
        string preparedDirectory,
        string? templatesDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(rawDirectory) || !Directory.Exists(rawDirectory))
            throw new InvalidDataException("Raw data directory does not exist.");
        if (string.IsNullOrWhiteSpace(preparedDirectory) || !Directory.Exists(preparedDirectory))
            throw new InvalidDataException("Prepared output directory does not exist.");
        if (templatesDirectory is not null && (string.IsNullOrWhiteSpace(templatesDirectory) || !Directory.Exists(templatesDirectory)))
            throw new InvalidDataException("Templates directory does not exist.");

        PathLinkGuard.RejectReparsePoints(rawDirectory, "Raw data directory links/reparse points are not supported.");

        var requiredArchives = MkfArchive.OpenRequired(rawDirectory, ["sss.mkf", "data.mkf"], 65536);
        var optionalArchives = new Dictionary<string, MkfArchive>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var byName = requiredArchives.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
            MkfArchive sssArchive = byName["sss.mkf"];
            MkfArchive dataArchive = byName["data.mkf"];

            var presentOptionalNames = new[] { "rgm.mkf", "mus.mkf", "sounds.mkf", "rng.mkf", "fbp.mkf", "mgo.mkf", "abc.mkf", "f.mkf", "fire.mkf", "ball.mkf", "pat.mkf" }
                .Where(optName => FindArchiveFile(rawDirectory, optName) is not null)
                .ToArray();
            if (presentOptionalNames.Length > 0)
            {
                foreach (MkfArchive opt in MkfArchive.OpenRequired(rawDirectory, presentOptionalNames, 65536))
                    optionalArchives[opt.Name] = opt;
            }

            byte[] eventObjectsRaw = sssArchive.ReadChunk(0, MaximumChunkBytes);
            byte[] scenesRaw = sssArchive.ReadChunk(1, MaximumChunkBytes);
            byte[] objectsRaw = sssArchive.ReadChunk(ObjectUnionTable.Chunk, MaximumChunkBytes);
            byte[] scriptRaw = sssArchive.ReadChunk(ObjectUnionTable.ScriptEvidenceChunk, MaximumChunkBytes);

            byte[] storeRaw = dataArchive.ReadChunk(DataTables.Store.Chunk, MaximumChunkBytes);
            byte[] enemyRaw = dataArchive.ReadChunk(DataTables.Enemy.Chunk, MaximumChunkBytes);
            byte[] enemyTeamRaw = dataArchive.ReadChunk(DataTables.EnemyTeam.Chunk, MaximumChunkBytes);
            byte[] playerRolesRaw = dataArchive.ReadChunk(DataTables.PlayerRoles.Chunk, MaximumChunkBytes);
            byte[] magicRaw = dataArchive.ReadChunk(DataTables.Magic.Chunk, MaximumChunkBytes);
            byte[] battleFieldRaw = dataArchive.ReadChunk(DataTables.BattleField.Chunk, MaximumChunkBytes);
            bool hasDataEffectSprite = dataArchive.Chunks.Count > BattleEffectSpriteDecoder.DataMkfChunkIndex
                && dataArchive.Chunks[BattleEffectSpriteDecoder.DataMkfChunkIndex].ByteLength > 0;

            HashSet<int> availableMessages = LoadAvailableDialogueMessages(preparedDirectory);
            HashSet<int> availableStores = LoadAvailableStores(preparedDirectory);

            var availability = new CampaignClosureAvailability(
                HasMap: id => HasMap(preparedDirectory, id),
                HasSprite: id => HasWorldSprite(preparedDirectory, id),
                HasPalette: id => HasPalette(preparedDirectory, id),
                HasPortrait: id => HasPortrait(preparedDirectory, id),
                HasDialogueMessage: id => availableMessages.Contains(id),
                HasAudioBgm: id => HasAudioBgm(preparedDirectory, id),
                HasAudioSfx: id => HasAudioSfx(preparedDirectory, id),
                HasCutsceneRng: id => HasCutsceneRng(preparedDirectory, id),
                HasCutsceneFbp: id => HasCutsceneFbp(preparedDirectory, id),
                HasCutsceneMgo: id => HasCutsceneMgo(preparedDirectory, id),
                HasBattleEnemySprite: id => HasBattleSprite(preparedDirectory, "EnemySprites", id),
                HasBattleFighterSprite: id => HasFighterSprite(preparedDirectory, id),
                HasBattleFireEffect: id => HasBattleSprite(preparedDirectory, "FireEffects", id),
                HasBattleEffectSprite: id => HasBattleSprite(preparedDirectory, "EffectSprite", id),
                HasItemIcon: id => HasBattleSprite(preparedDirectory, "ItemBitmaps", id),
                HasStore: id => availableStores.Contains(id));

            return AuditFromChunks(
                eventObjectsRaw,
                scenesRaw,
                objectsRaw,
                scriptRaw,
                storeRaw,
                enemyRaw,
                enemyTeamRaw,
                playerRolesRaw,
                magicRaw,
                battleFieldRaw,
                hasDataEffectSprite,
                availability,
                isArchiveChunkPresentAndEmpty: (archiveName, chunkId) =>
                    optionalArchives.TryGetValue(archiveName, out MkfArchive? archive)
                    && chunkId >= 0 && chunkId < archive.Chunks.Count && archive.Chunks[chunkId].ByteLength == 0,
                isArchiveChunkNonEmpty: (archiveName, chunkId) =>
                    IsArchiveChunkNonEmpty(optionalArchives, archiveName, chunkId, defaultWhenAbsent: false),
                templatesDirectory: templatesDirectory);
        }
        finally
        {
            foreach (var archive in requiredArchives) archive.Dispose();
            foreach (var archive in optionalArchives.Values) archive.Dispose();
        }
    }

    public static CampaignClosureReport AuditFromChunks(
        byte[] eventObjectsRaw,
        byte[] scenesRaw,
        byte[] objectsRaw,
        byte[] scriptRaw,
        byte[] storeRaw,
        byte[] enemyRaw,
        byte[] enemyTeamRaw,
        byte[] playerRolesRaw,
        byte[] magicRaw,
        byte[] battleFieldRaw,
        bool hasDataEffectSprite,
        CampaignClosureAvailability availability,
        Func<string, int, bool>? isArchiveChunkPresentAndEmpty = null,
        Func<string, int, bool>? isArchiveChunkNonEmpty = null,
        string? templatesDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(availability);
        isArchiveChunkPresentAndEmpty ??= (_, _) => false;
        isArchiveChunkNonEmpty ??= (_, _) => true;

        if (eventObjectsRaw.Length % 32 != 0)
            throw new InvalidDataException("sss.mkf: chunk 0: truncated 32-byte EVENTOBJECT record.");
        if (scenesRaw.Length % 8 != 0)
            throw new InvalidDataException("sss.mkf: chunk 1: truncated 8-byte SCENE record.");
        int totalSceneCount = scenesRaw.Length / 8 - 1;
        if (totalSceneCount < 1)
            throw new InvalidDataException("sss.mkf: chunk 1: requires at least one scene plus its ending boundary record.");
        if (scriptRaw.Length % ScriptRecordBytes != 0)
            throw new InvalidDataException("sss.mkf: chunk 4: truncated 8-byte script record.");
        if (playerRolesRaw.Length != 900)
            throw new InvalidDataException("data.mkf: chunk 3: PLAYERROLES requires exactly 900 bytes.");

        int totalEventObjects = eventObjectsRaw.Length / 32;
        int scriptInstructionCount = scriptRaw.Length / ScriptRecordBytes;
        bool hasEnding = WorldBundleExporter.HasEndingScript(scriptRaw);

        // 1. Maps & Sprites across ALL scenes
        var requiredMaps = new SortedSet<int>();
        var requiredSprites = new SortedSet<int>();
        for (int sceneId = 1; sceneId <= totalSceneCount; sceneId++)
        {
            int offset = (sceneId - 1) * 8;
            int mapId = Word(scenesRaw, offset);
            int start = Word(scenesRaw, offset + 6);
            int end = Word(scenesRaw, offset + 14);
            if (start > end || end > totalEventObjects)
                throw new InvalidDataException($"sss.mkf: chunk 1: scene {sceneId} object range out of bounds.");
            if (mapId > 0) requiredMaps.Add(mapId);
            for (int objIdx = start; objIdx < end; objIdx++)
            {
                int spriteNum = Word(eventObjectsRaw, objIdx * 32 + 16);
                if (spriteNum > 0) requiredSprites.Add(spriteNum);
            }
        }

        foreach (int mapId in WorldBundleExporter.CollectDynamicMapIds(scriptRaw, selectedSceneIds: null))
            requiredMaps.Add(mapId);

        for (int roleId = 0; roleId < MaxPlayerRoles; roleId++)
        {
            int spriteNum = RoleWord(playerRolesRaw, 2, roleId);
            if (spriteNum > 0) requiredSprites.Add(spriteNum);
        }
        foreach (int spriteId in WorldBundleExporter.CollectFollowerSpriteIds(scriptRaw))
            requiredSprites.Add(spriteId);
        foreach (int spriteId in WorldBundleExporter.CollectPlayerOverrideSpriteIds(scriptRaw))
            requiredSprites.Add(spriteId);

        // 2. Palettes (default 0 + script 0x008B + engine-hardcoded intro PAT 1/3 + ending PAT 0/4/5/8)
        var requiredPalettes = new SortedSet<int> { 0 };
        foreach (int pid in WorldBundleExporter.CollectScriptPaletteIds(scriptRaw))
            requiredPalettes.Add(pid);
        foreach (int pid in Win95AssetBaseline.IntroPaletteIds)
            if (hasEnding || isArchiveChunkNonEmpty("pat.mkf", pid))
                requiredPalettes.Add(pid);
        if (hasEnding)
        {
            foreach (int pid in Win95AssetBaseline.EndingPaletteIds)
                requiredPalettes.Add(pid);
        }

        // 3. Scan all script instructions for portraits, messages, audio, cutscenes, battles, stores
        var requiredPortraits = new SortedSet<int>();
        var requiredMessages = new SortedSet<int>();
        var requiredBgm = new SortedSet<int>();
        var requiredSfx = new SortedSet<int>();
        var requiredRng = new SortedSet<int>();
        var requiredFbp = new SortedSet<int>();
        var requiredMgo = new SortedSet<int>();
        var requiredEnemyTeams = new SortedSet<int>();
        var requiredFighterSprites = new SortedSet<int>();
        var requiredStores = new SortedSet<int>();

        for (int i = 0; i < scriptInstructionCount; i++)
        {
            int pos = i * ScriptRecordBytes;
            ushort op = Word(scriptRaw, pos);
            ushort p0 = Word(scriptRaw, pos + 2);
            ushort p1 = Word(scriptRaw, pos + 4);

            switch (op)
            {
                case OpcodeStartBattle:
                    requiredEnemyTeams.Add(p0);
                    break;
                case OpcodeShowBuyMenu:
                    requiredStores.Add(p0);
                    break;
                case OpcodeTransformCollectedEnemies:
                    requiredStores.Add(0);
                    break;
                case OpcodeChangeBattleSprite:
                    requiredFighterSprites.Add(p0);
                    break;
                case OpcodeSetPlayingRng:
                    requiredRng.Add(p0);
                    break;
                case OpcodeSetDialogUpper:
                case OpcodeSetDialogLower:
                    if (p0 > 0) requiredPortraits.Add(p0);
                    break;
                case OpcodeSetMusic:
                case OpcodeSetBattleMusic:
                    if (p0 > 0) requiredBgm.Add(p0);
                    break;
                case OpcodePlayCdMusic:
                    if (p1 > 0) requiredBgm.Add(p1);
                    break;
                case OpcodePlaySound:
                    if (p0 > 0) requiredSfx.Add(p0);
                    break;
                case OpcodeSetBattlefield:
                case OpcodeShowFbp:
                case OpcodeScrollFbp:
                case OpcodeShowFbpWithEffectSprite:
                    if (p0 != 0xFFFF) requiredFbp.Add(p0);
                    break;
                case OpcodeShowDialog:
                    if (p0 > 0) requiredMessages.Add(p0);
                    break;
            }
        }

        // 4. Role avatars, battle sprites, and role SFX from DATA.MKF chunk 3
        JsonObject playerRolesDoc = DataTableSchema.DecodeTable(DataTables.PlayerRoles, playerRolesRaw);
        JsonObject roleBaseline = StrictJson.RequiredArray(playerRolesDoc, "records")[0]!.AsObject();
        string[] roleSoundFields = ["deathSound", "attackSound", "weaponSound", "criticalSound", "magicSound", "coverSound", "dyingSound"];
        for (int roleId = 0; roleId < MaxPlayerRoles; roleId++)
        {
            int avatar = (int)StrictJson.Word(roleBaseline["avatar"]![roleId]);
            if (avatar > 0) requiredPortraits.Add(avatar);

            int battleSprite = (int)StrictJson.Word(roleBaseline["battleSprite"]![roleId]);
            requiredFighterSprites.Add(battleSprite);

            foreach (string sf in roleSoundFields)
            {
                int snd = (int)StrictJson.Word(roleBaseline[sf]![roleId]);
                if (snd > 0) requiredSfx.Add(snd);
            }
        }

        // 5. Enemies, EnemyTeams, Magics, BattleFields, Objects
        JsonObject enemyDoc = DataTableSchema.DecodeTable(DataTables.Enemy, enemyRaw);
        JsonArray enemyRows = StrictJson.RequiredArray(enemyDoc, "records");
        string[] enemySoundFields = ["attackSound", "actionSound", "magicSound", "deathSound", "callSound"];
        foreach (JsonNode? rowNode in enemyRows)
        {
            JsonObject row = rowNode!.AsObject();
            foreach (string sf in enemySoundFields)
            {
                int snd = StrictJson.Int(row, sf);
                if (snd > 0) requiredSfx.Add(snd);
            }
        }

        JsonObject enemyTeamDoc = DataTableSchema.DecodeTable(DataTables.EnemyTeam, enemyTeamRaw);
        JsonArray teamRows = StrictJson.RequiredArray(enemyTeamDoc, "records");

        ObjectViewEvidence viewEvidence = ObjectUnionTable.ReadViewEvidence(
            storeRaw, enemyRaw, enemyTeamRaw, playerRolesRaw, scriptRaw);
        JsonObject objectDoc = ObjectUnionTable.DecodeTable(objectsRaw, viewEvidence);
        JsonArray objectRows = StrictJson.RequiredArray(objectDoc, "records");
        ObjectUnionVariant objectVariant = ObjectUnionTable.DetectVariant(objectsRaw.Length);
        int wordsPerObject = (int)objectVariant;

        var requiredEnemySprites = new SortedSet<int>();
        var requiredItemIcons = new SortedSet<int>();
        var validItemObjectIds = new HashSet<int>();
        var validMagicObjectIds = new HashSet<int>();
        for (int objId = 0; objId < objectRows.Count; objId++)
        {
            string view = StrictJson.String(objectRows[objId]!.AsObject(), "view");
            int word0 = Word(objectsRaw, objId * wordsPerObject * 2);
            if (view == "enemy" && word0 < enemyRows.Count)
                requiredEnemySprites.Add(word0);
            else if (view == "item")
            {
                validItemObjectIds.Add(objId);
                if (word0 > 0) requiredItemIcons.Add(word0);
            }
            else if (view == "magic")
            {
                validMagicObjectIds.Add(objId);
            }
        }
        foreach (int teamId in requiredEnemyTeams)
        {
            if (teamId < 0 || teamId >= teamRows.Count) continue;
            foreach (JsonNode? slotNode in teamRows[teamId]!["enemies"]!.AsArray())
            {
                int enemyObjId = slotNode!.GetValue<int>();
                if (enemyObjId <= 0 || enemyObjId == 0xFFFF || enemyObjId >= objectRows.Count) continue;
                int enemyId = Word(objectsRaw, enemyObjId * wordsPerObject * 2);
                if (enemyId < enemyRows.Count)
                    requiredEnemySprites.Add(enemyId);
            }
        }

        var requiredFireEffects = new SortedSet<int>();
        JsonObject magicDoc = DataTableSchema.DecodeTable(DataTables.Magic, magicRaw);
        foreach (JsonNode? rowNode in StrictJson.RequiredArray(magicDoc, "records"))
        {
            JsonObject row = rowNode!.AsObject();
            int type = StrictJson.Int(row, "type");
            int effect = StrictJson.Int(row, "effect");
            int sound = StrictJson.Int(row, "sound");
            if (sound > 0) requiredSfx.Add(sound);
            if (type == 9)
            {
                int summonEffect = StrictJson.Int(row, "summonEffect");
                requiredFighterSprites.Add(summonEffect + 10);
            }
            else if (effect > 0 && effect != 0xFFFF)
            {
                requiredFireEffects.Add(effect);
            }
        }

        JsonObject battleFieldDoc = DataTableSchema.DecodeTable(DataTables.BattleField, battleFieldRaw);
        int battleFieldCount = StrictJson.RequiredArray(battleFieldDoc, "records").Count;
        for (int bf = 0; bf < battleFieldCount; bf++)
            requiredFbp.Add(bf);

        // Engine-hardcoded global assets from Win95AssetBaseline (single static source of truth)
        foreach (int id in Win95AssetBaseline.HardcodedBgmIds)
            if (isArchiveChunkNonEmpty("mus.mkf", id))
                requiredBgm.Add(id);
        foreach (int id in Win95AssetBaseline.HardcodedSfxIds)
            if (isArchiveChunkNonEmpty("sounds.mkf", id))
                requiredSfx.Add(id);
        foreach (int id in Win95AssetBaseline.HardcodedRngIds)
            if (isArchiveChunkNonEmpty("rng.mkf", id))
                requiredRng.Add(id);
        foreach (int id in Win95AssetBaseline.HardcodedFbpIds)
            if (isArchiveChunkNonEmpty("fbp.mkf", id))
                requiredFbp.Add(id);
        foreach (int id in Win95AssetBaseline.HardcodedMgoIds)
            if (isArchiveChunkNonEmpty("mgo.mkf", id))
                requiredMgo.Add(id);

        // Filter optional-archive-backed references so empty (0-byte) raw chunks are not flagged missing.
        requiredPortraits.RemoveWhere(id => isArchiveChunkPresentAndEmpty("rgm.mkf", id));
        requiredBgm.RemoveWhere(id => isArchiveChunkPresentAndEmpty("mus.mkf", id));
        requiredSfx.RemoveWhere(id => isArchiveChunkPresentAndEmpty("sounds.mkf", id));
        requiredRng.RemoveWhere(id => isArchiveChunkPresentAndEmpty("rng.mkf", id));
        requiredFbp.RemoveWhere(id => isArchiveChunkPresentAndEmpty("fbp.mkf", id));
        requiredMgo.RemoveWhere(id => isArchiveChunkPresentAndEmpty("mgo.mkf", id));
        requiredEnemySprites.RemoveWhere(id => isArchiveChunkPresentAndEmpty("abc.mkf", id));
        requiredFighterSprites.RemoveWhere(id => isArchiveChunkPresentAndEmpty("f.mkf", id));
        requiredFireEffects.RemoveWhere(id => isArchiveChunkPresentAndEmpty("fire.mkf", id));
        requiredItemIcons.RemoveWhere(id => isArchiveChunkPresentAndEmpty("ball.mkf", id));

        var requiredEffectSprite = new SortedSet<int>();
        if (hasDataEffectSprite)
            requiredEffectSprite.Add(Win95AssetBaseline.DataBattleEffectSpriteChunk);

        var categories = new List<ClosureCategoryReport>
        {
            CheckIds("maps", requiredMaps, availability.HasMap),
            CheckIds("sprites", requiredSprites, availability.HasSprite),
            CheckIds("palettes", requiredPalettes, availability.HasPalette),
            CheckIds("portraits", requiredPortraits, availability.HasPortrait),
            CheckIds("dialogueMessages", requiredMessages, availability.HasDialogueMessage),
            CheckIds("audioBgm", requiredBgm, availability.HasAudioBgm),
            CheckIds("audioSfx", requiredSfx, availability.HasAudioSfx),
            CheckIds("cutsceneRng", requiredRng, availability.HasCutsceneRng),
            CheckIds("cutsceneFbp", requiredFbp, availability.HasCutsceneFbp),
            CheckIds("cutsceneMgo", requiredMgo, availability.HasCutsceneMgo),
            CheckIds("battleEnemySprites", requiredEnemySprites, availability.HasBattleEnemySprite),
            CheckIds("battleFighterSprites", requiredFighterSprites, availability.HasBattleFighterSprite),
            CheckIds("battleFireEffects", requiredFireEffects, availability.HasBattleFireEffect),
            CheckIds("battleEffectSprite", requiredEffectSprite, availability.HasBattleEffectSprite),
            CheckIds("itemIcons", requiredItemIcons, availability.HasItemIcon),
            CheckIds("stores", requiredStores, availability.HasStore),
        };

        if (!string.IsNullOrWhiteSpace(templatesDirectory))
        {
            AppendTemplateClosureCategories(
                categories,
                templatesDirectory,
                totalSceneCount,
                validMagicObjectIds,
                validItemObjectIds);
        }

        int totalRequired = categories.Sum(c => c.RequiredCount);
        int totalFound = categories.Sum(c => c.FoundCount);
        int totalMissing = categories.Sum(c => c.MissingCount);

        return new CampaignClosureReport(
            FormatVersion,
            totalSceneCount,
            scriptInstructionCount,
            totalMissing == 0,
            totalRequired,
            totalFound,
            totalMissing,
            categories);
    }

    public static JsonObject ToJson(CampaignClosureReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var categoriesArray = new JsonArray();
        foreach (var cat in report.Categories)
        {
            categoriesArray.Add(new JsonObject
            {
                ["category"] = cat.Category,
                ["required"] = cat.RequiredCount,
                ["found"] = cat.FoundCount,
                ["missing"] = cat.MissingCount,
                ["missingIds"] = new JsonArray(cat.MissingIds.Select(id => JsonValue.Create(id)).ToArray()),
            });
        }
        return new JsonObject
        {
            ["formatVersion"] = report.FormatVersion,
            ["command"] = "audit-campaign-closure",
            ["sceneCount"] = report.SceneCount,
            ["scriptInstructionCount"] = report.ScriptInstructionCount,
            ["passed"] = report.Passed,
            ["totalRequired"] = report.TotalRequired,
            ["totalFound"] = report.TotalFound,
            ["totalMissing"] = report.TotalMissing,
            ["categories"] = categoriesArray,
        };
    }

    public static string FormatSummary(CampaignClosureReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var sb = new StringBuilder();
        sb.AppendLine(FormattableString.Invariant(
            $"Campaign Closure Audit: {(report.Passed ? "PASS" : "FAIL")} (scenes={report.SceneCount}, scripts={report.ScriptInstructionCount}, required={report.TotalRequired}, found={report.TotalFound}, missing={report.TotalMissing})"));
        foreach (var cat in report.Categories)
        {
            string status = cat.MissingCount == 0 ? "OK" : "MISSING";
            string sample = cat.MissingIds.Count > 0
                ? $" [{string.Join(", ", cat.MissingIds.Take(10))}{(cat.MissingIds.Count > 10 ? ", ..." : "")}]"
                : "";
            sb.AppendLine(FormattableString.Invariant(
                $"  - {cat.Category,-20} {status,-7} found={cat.FoundCount}/{cat.RequiredCount} missing={cat.MissingCount}{sample}"));
        }
        return sb.ToString();
    }

    public static void WriteReportJson(CampaignClosureReport report, string outputFilePath)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (string.IsNullOrWhiteSpace(outputFilePath))
            throw new InvalidDataException("Output report path must not be empty.");
        string full = Path.GetFullPath(outputFilePath);
        PathLinkGuard.RejectReparsePoints(full, "Output report path links/reparse points are not supported.");
        string? parent = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        string json = ToJson(report).ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        File.WriteAllText(full, json, StrictUtf8);
    }

    private static void AppendTemplateClosureCategories(
        List<ClosureCategoryReport> categories,
        string templatesDirectory,
        int totalSceneCount,
        HashSet<int> validMagicObjectIds,
        HashSet<int> validItemObjectIds)
    {
        string[] files = Directory.GetFiles(templatesDirectory, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (files.Length == 0)
            throw new InvalidDataException($"No *.json PlayerSaveV2 templates found in templates directory.");

        var templateScenes = new SortedSet<int>();
        var templateMagics = new SortedSet<int>();
        var templateItems = new SortedSet<int>();

        foreach (string file in files)
        {
            JsonObject doc = JsonNode.Parse(File.ReadAllText(file, StrictUtf8))?.AsObject()
                ?? throw new InvalidDataException($"{Path.GetFileName(file)}: expected JSON object.");

            if (doc["world"] is JsonObject world && world["sceneId"] is JsonValue sceneVal && sceneVal.TryGetValue<int>(out int sid))
                templateScenes.Add(sid);

            if (doc["roles"] is JsonArray roles)
            {
                foreach (JsonNode? roleNode in roles)
                {
                    if (roleNode is not JsonObject roleObj) continue;
                    if (roleObj["magics"] is JsonArray magics)
                    {
                        foreach (JsonNode? m in magics)
                            if (m is JsonValue mv && mv.TryGetValue<int>(out int mid) && mid > 0)
                                templateMagics.Add(mid);
                    }
                    if (roleObj["equipment"] is JsonArray equip)
                    {
                        foreach (JsonNode? e in equip)
                            if (e is JsonValue ev && ev.TryGetValue<int>(out int eid) && eid > 0)
                                templateItems.Add(eid);
                    }
                }
            }

            if (doc["inventory"] is JsonArray inventory)
            {
                foreach (JsonNode? invNode in inventory)
                {
                    if (invNode is not JsonObject invObj) continue;
                    if (invObj["itemId"] is JsonValue iv && iv.TryGetValue<int>(out int iid) && iid > 0)
                        templateItems.Add(iid);
                }
            }
        }

        categories.Add(CheckIds("templateScenes", templateScenes, id => id >= 1 && id <= totalSceneCount));
        categories.Add(CheckIds("templateMagics", templateMagics, validMagicObjectIds.Contains));
        categories.Add(CheckIds("templateItems", templateItems, validItemObjectIds.Contains));
    }

    private static ClosureCategoryReport CheckIds(string category, SortedSet<int> required, Func<int, bool> exists)
    {
        var missing = new List<int>();
        int found = 0;
        foreach (int id in required)
        {
            if (exists(id)) found++;
            else missing.Add(id);
        }
        return new ClosureCategoryReport(category, required.Count, found, missing.Count, missing);
    }

    private static bool HasMap(string root, int id) =>
        File.Exists(Path.Combine(root, "World", "Maps", $"Map-{id}.tres"))
        || File.Exists(Path.Combine(root, "World", "maps", $"{id}", "map.json"));

    private static bool HasWorldSprite(string root, int id) =>
        File.Exists(Path.Combine(root, "World", "Sprites", $"Sprite-{id}.tres"))
        || File.Exists(Path.Combine(root, "World", "sprites", $"{id}.json"));

    private static bool HasPalette(string root, int id) =>
        File.Exists(Path.Combine(root, "World", "Palettes", $"Palette-{id}.tres"))
        || File.Exists(Path.Combine(root, "World", "palettes", $"{id}.json"));

    private static bool HasPortrait(string root, int id) =>
        File.Exists(Path.Combine(root, "Dialogue", "Dialogue", $"Portrait-{id:D3}.tres"))
        || File.Exists(Path.Combine(root, "Dialogue", "portraits", $"{id}.json"))
        || File.Exists(Path.Combine(root, "Dialogue", "portraits", $"portrait-{id:D3}.json"));

    private static bool HasAudioBgm(string root, int id) =>
        File.Exists(Path.Combine(root, "Audio", "Bgm", $"bgm_{id:D4}.res"))
        || File.Exists(Path.Combine(root, "Audio", "bgm", $"bgm_{id:D4}.wav"));

    private static bool HasAudioSfx(string root, int id) =>
        File.Exists(Path.Combine(root, "Audio", "Sfx", $"sfx_{id:D4}.res"))
        || File.Exists(Path.Combine(root, "Audio", "sfx", $"sfx_{id:D4}.wav"));

    private static bool HasCutsceneRng(string root, int id) =>
        File.Exists(Path.Combine(root, "Cutscenes", "Rng", $"rng_{id:D4}.res"))
        || File.Exists(Path.Combine(root, "Cutscenes", "rng", $"rng_{id:D4}.bin"));

    private static bool HasCutsceneFbp(string root, int id) =>
        File.Exists(Path.Combine(root, "Cutscenes", "Fbp", $"fbp_{id:D4}.res"))
        || File.Exists(Path.Combine(root, "Cutscenes", "fbp", $"fbp_{id:D4}.bin"));

    private static bool HasCutsceneMgo(string root, int id) =>
        File.Exists(Path.Combine(root, "Cutscenes", "Sprites", $"mgo_{id:D4}.res"))
        || File.Exists(Path.Combine(root, "Cutscenes", "sprites", $"mgo_{id:D4}.json"));

    private static bool HasBattleSprite(string root, string domainDir, int id) =>
        File.Exists(Path.Combine(root, domainDir, "Sprites", $"{id}.res"))
        || File.Exists(Path.Combine(root, domainDir, "Sprites", $"{id}.tres"))
        || File.Exists(Path.Combine(root, domainDir, "sprites", $"{id}.json"));

    private static bool HasFighterSprite(string root, int id) =>
        HasBattleSprite(root, "FighterSprites", id);

    private static HashSet<int> LoadAvailableDialogueMessages(string root)
    {
        var ids = new HashSet<int>();
        string tresPath = Path.Combine(root, "Dialogue", "Dialogue", "Language.zh-Hans.tres");
        if (File.Exists(tresPath))
        {
            string text = File.ReadAllText(tresPath, StrictUtf8);
            int? pendingStart = null;
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("[sub_resource", StringComparison.Ordinal) || line.StartsWith("[resource]", StringComparison.Ordinal))
                {
                    pendingStart = null;
                    continue;
                }
                Match startMatch = StartMessageIdRegex().Match(line);
                if (startMatch.Success && int.TryParse(startMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int s))
                {
                    pendingStart = s;
                    continue;
                }
                Match endMatch = EndMessageIdRegex().Match(line);
                if (endMatch.Success && pendingStart is int start && int.TryParse(endMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int e))
                {
                    for (int m = start; m <= e; m++) ids.Add(m);
                    pendingStart = null;
                }
            }
            return ids;
        }

        string jsonPath = Path.Combine(root, "Dialogue", "zh-Hans.json");
        if (File.Exists(jsonPath))
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(jsonPath));
            if (doc.RootElement.TryGetProperty("messages", out JsonElement messages) && messages.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in messages.EnumerateArray())
                {
                    if (item.TryGetProperty("startMessageId", out JsonElement sEl)
                        && item.TryGetProperty("endMessageId", out JsonElement eEl)
                        && sEl.TryGetInt32(out int start) && eEl.TryGetInt32(out int end))
                    {
                        for (int m = start; m <= end; m++) ids.Add(m);
                    }
                }
            }
        }
        return ids;
    }

    private static HashSet<int> LoadAvailableStores(string root)
    {
        var ids = new HashSet<int>();
        string tresPath = Path.Combine(root, "CampaignData", "PalCampaignData.tres");
        if (File.Exists(tresPath))
        {
            string text = File.ReadAllText(tresPath, StrictUtf8);
            foreach (Match m in StoreIdRegex().Matches(text))
            {
                if (int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                    ids.Add(id);
            }
            // Godot ResourceSaver omits default int properties (StoreId = 0) on PalCampaignStore sub-resources.
            // Detect PalCampaignStore sub-resources that carry Items = PackedInt32Array(...) without StoreId = N.
            if (!ids.Contains(0) && Regex.IsMatch(text, @"PalCampaignStore\.cs""\s+id=""([^""]+)"""))
            {
                string storeExtId = Regex.Match(text, @"PalCampaignStore\.cs""\s+id=""([^""]+)""").Groups[1].Value;
                string[] blocks = text.Split("[sub_resource ", StringSplitOptions.RemoveEmptyEntries);
                foreach (string block in blocks)
                {
                    if (block.Contains($"ExtResource(\"{storeExtId}\")", StringComparison.Ordinal)
                        && !StoreIdRegex().IsMatch(block))
                    {
                        ids.Add(0);
                        break;
                    }
                }
            }
            return ids;
        }

        string jsonPath = Path.Combine(root, "CampaignData", CampaignDataExporter.OutputFileName);
        if (File.Exists(jsonPath))
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(jsonPath));
            if (doc.RootElement.TryGetProperty("stores", out JsonElement stores) && stores.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in stores.EnumerateArray())
                {
                    if (item.TryGetProperty("storeId", out JsonElement idEl) && idEl.TryGetInt32(out int id))
                        ids.Add(id);
                }
            }
        }
        return ids;
    }

    private static string? FindArchiveFile(string directory, string fileName) =>
        Directory.EnumerateFiles(directory)
            .FirstOrDefault(p => string.Equals(Path.GetFileName(p), fileName, StringComparison.OrdinalIgnoreCase));

    private static bool IsArchiveChunkNonEmpty(
        Dictionary<string, MkfArchive> optionalArchives,
        string archiveName,
        int chunkId,
        bool defaultWhenAbsent)
    {
        if (!optionalArchives.TryGetValue(archiveName, out MkfArchive? archive))
            return defaultWhenAbsent;
        return chunkId >= 0 && chunkId < archive.Chunks.Count && archive.Chunks[chunkId].ByteLength > 0;
    }

    private static void FilterNonEmptyChunks(
        SortedSet<int> ids,
        Dictionary<string, MkfArchive> optionalArchives,
        string archiveName)
    {
        if (!optionalArchives.TryGetValue(archiveName, out MkfArchive? archive))
            return;
        ids.RemoveWhere(id => id >= 0 && id < archive.Chunks.Count && archive.Chunks[id].ByteLength == 0);
    }

    private static int RoleWord(byte[] playerRolesRaw, int row, int roleId) =>
        Word(playerRolesRaw, (row * MaxPlayerRoles + roleId) * 2);

    private static ushort Word(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset));

    [GeneratedRegex(@"^StartMessageId\s*=\s*(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex StartMessageIdRegex();

    [GeneratedRegex(@"^EndMessageId\s*=\s*(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex EndMessageIdRegex();

    [GeneratedRegex(@"^\s*StoreId\s*=\s*(\d+)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex StoreIdRegex();
}
