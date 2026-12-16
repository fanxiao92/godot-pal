using System.Text.Json.Nodes;

namespace Pal.Extract;

/// <summary>Classification of a registered file in a 98 WIN95 raw data directory.</summary>
public enum RawArchiveKind
{
    FixedStructureMkf,
    IndexPoolMkf,
    CompanionFile,
    DosExempt
}

/// <summary>Explicit registration for a 98 WIN95 MKF archive, core companion file, or DOS-exempt file.</summary>
public sealed record RawArchiveRegistration(
    string FileName,
    RawArchiveKind Kind,
    bool Required,
    string Role,
    string? ExemptReason = null);

/// <summary>Audit policy for a chunk inside a fixed-structure 98 WIN95 archive.</summary>
public enum FixedChunkAuditPolicy
{
    Audited,
    Exempt
}

/// <summary>Explicit per-chunk declaration for a fixed-structure 98 WIN95 archive (DATA/SSS/PAT/RNG).</summary>
public sealed record FixedArchiveChunkDeclaration(
    string ArchiveName,
    int ChunkIndex,
    string Role,
    FixedChunkAuditPolicy Policy,
    string? ExemptReason = null);

/// <summary>Per-archive fixed-structure declaration enumerating every chunk index 0..ExpectedChunkCount-1.</summary>
public sealed record FixedArchiveDeclaration(
    string ArchiveName,
    int ExpectedChunkCount,
    IReadOnlyList<FixedArchiveChunkDeclaration> Chunks);

/// <summary>
/// Single static source of truth for 《仙剑奇侠传 1998 柔情版》(WIN95) engine-hardcoded global assets
/// and fixed-structure archive per-chunk declarations (DATA/SSS/PAT/RNG).
/// Consumed uniformly by exporters (<see cref="WorldBundleExporter"/>, <see cref="CutsceneExporter"/>),
/// closure auditors (<see cref="CampaignClosureAuditor"/>), and asset preparation (<c>Pal.Build</c> <c>AssetStagingPipeline</c>).
/// </summary>
public static class Win95AssetBaseline
{
    public const int FormatVersion = 1;

    // -------------------------------------------------------------------------
    // DATA.MKF hardcoded sprite chunks (#9, #10, #12)
    // -------------------------------------------------------------------------

    /// <summary>DATA.MKF chunk 9: gpSpriteUI (UI boxes, digits, battle icons, portraits frame, arrows).</summary>
    public const int DataUiSpriteChunk = 9;

    /// <summary>DATA.MKF chunk 10: lpEffectSprite (battle slash, pre-magic, confused-hit effects).</summary>
    public const int DataBattleEffectSpriteChunk = 10;

    /// <summary>DATA.MKF chunk 12: dialogue wait/prompt cursor frames (0..2).</summary>
    public const int DataDialogPromptSpriteChunk = 12;

    /// <summary>Engine-hardcoded DATA.MKF sprite chunks (#9, #10, #12).</summary>
    public static IReadOnlyList<int> HardcodedDataSpriteChunks { get; } =
        [DataUiSpriteChunk, DataBattleEffectSpriteChunk, DataDialogPromptSpriteChunk];

    // -------------------------------------------------------------------------
    // FBP.MKF hardcoded full-screen bitmaps (0..4, 59..77)
    // -------------------------------------------------------------------------

    /// <summary>FBP.MKF chunk 0: status menu full-screen background (uigame.c BITMAPNUM_STATUS).</summary>
    public const int StatusMenuFbpId = 0;

    /// <summary>FBP.MKF chunk 1: equip menu full-screen background (uigame.c BITMAPNUM_EQUIP).</summary>
    public const int EquipMenuFbpId = 1;

    /// <summary>FBP.MKF chunk 2: opening title main menu background (uigame.c BITMAPNUM_MAINMENU).</summary>
    public const int MainMenuFbpId = 2;

    /// <summary>FBP.MKF chunks 3, 4: WIN95 title splash upper/lower scrolling bitmaps (main.c:42-43).</summary>
    public static IReadOnlyList<int> TitleSplashFbpIds { get; } = [3, 4];

    /// <summary>FBP.MKF chunks 59..77: WIN95 ending/credits full-screen bitmaps (ending.c).</summary>
    public static IReadOnlyList<int> EndingFbpIds { get; } =
        [59, 60, 61, 62, 63, 64, 65, 66, 67, 68, 69, 70, 71, 72, 73, 74, 75, 76, 77];

    /// <summary>All engine-hardcoded FBP.MKF bitmap IDs (0..4 and 59..77).</summary>
    public static IReadOnlyList<int> HardcodedFbpIds { get; } =
        [0, 1, 2, 3, 4, 59, 60, 61, 62, 63, 64, 65, 66, 67, 68, 69, 70, 71, 72, 73, 74, 75, 76, 77];

    // -------------------------------------------------------------------------
    // MGO.MKF cutscene-dedicated sprites (71, 73, 571, 572, 635)
    // -------------------------------------------------------------------------

    /// <summary>MGO.MKF chunk 0x47 (71): title splash logo text (main.c:44 SPRITENUM_SPLASH_TITLE).</summary>
    public const int TitleTextMgoId = 0x47;

    /// <summary>MGO.MKF chunk 0x49 (73): title splash white crane (main.c:45 SPRITENUM_SPLASH_CRANE).</summary>
    public const int WhiteCraneMgoId = 0x49;

    /// <summary>All 5 cutscene-dedicated MGO.MKF sprite IDs (title 71/73 + ending 571/572/635).</summary>
    public static IReadOnlyList<int> HardcodedMgoIds { get; } = [71, 73, 571, 572, 635];

    // -------------------------------------------------------------------------
    // RNG.MKF hardcoded movies (6, 10, 11)
    // -------------------------------------------------------------------------

    /// <summary>RNG.MKF chunk 6: Softstar trademark splash movie (main.c:200 PAL_TrademarkScreen).</summary>
    public const int TrademarkRngId = 6;

    /// <summary>RNG.MKF chunks 10, 11: ending sequence movies (ending.c:453, 460).</summary>
    public static IReadOnlyList<int> EndingRngIds { get; } = [10, 11];

    /// <summary>All engine-hardcoded RNG.MKF movie IDs (6, 10, 11).</summary>
    public static IReadOnlyList<int> HardcodedRngIds { get; } = [6, 10, 11];

    // -------------------------------------------------------------------------
    // PAT.MKF hardcoded palettes (intro 1/3 + ending/default 0/4/5/8)
    // -------------------------------------------------------------------------

    /// <summary>PAT.MKF chunk 1: title splash palette (main.c:224 PAL_SplashScreen).</summary>
    public const int TitleSplashPaletteId = 1;

    /// <summary>PAT.MKF chunk 3: trademark intro palette (main.c:199 PAL_TrademarkScreen).</summary>
    public const int TrademarkPaletteId = 3;

    /// <summary>WIN95 intro palettes (PAT 1 title splash, PAT 3 trademark screen).</summary>
    public static IReadOnlyList<int> IntroPaletteIds { get; } = [1, 3];

    /// <summary>WIN95 PAL_EndingScreen palettes (PAT 0, 4, 5, 8).</summary>
    public static IReadOnlyList<int> EndingPaletteIds { get; } = [0, 4, 5, 8];

    /// <summary>Union of engine-hardcoded PAT.MKF palette IDs (0, 1, 3, 4, 5, 8).</summary>
    public static IReadOnlyList<int> HardcodedPaletteIds { get; } = [0, 1, 3, 4, 5, 8];

    // -------------------------------------------------------------------------
    // MUS.MKF hardcoded BGM tracks (8 fixed BGMs)
    // -------------------------------------------------------------------------

    /// <summary>
    /// All 8 engine-hardcoded MUS.MKF BGM IDs in 98 WIN95:
    /// 2 (boss victory, battle.c:1032), 3 (normal victory, battle.c:1032),
    /// 4 (opening menu, ui.h:47 RIX_NUM_OPENINGMENU), 5 (title splash, main.c:46 NUM_RIX_TITLE),
    /// 9 (ending credits, ending.c:496), 17 (ending 0x11, ending.c:448),
    /// 25 (ending 0x19, ending.c:430), 26 (ending 0x1a, ending.c:424).
    /// </summary>
    public static IReadOnlyList<int> HardcodedBgmIds { get; } = [2, 3, 4, 5, 9, 17, 25, 26];

    // -------------------------------------------------------------------------
    // SOUNDS.MKF hardcoded SFX tracks (7 fixed SFXs)
    // -------------------------------------------------------------------------

    /// <summary>
    /// All 7 engine-hardcoded SOUNDS.MKF SFX IDs in 98 WIN95:
    /// 0 (battle evade/miss, fight.c:1122), 28 (battle escape/steal, fight.c:2300),
    /// 29 (battle coop/flee, fight.c:3875), 45 (battle flee/escape, battle.c:1397/1459),
    /// 47 (battle transition, script.c:2982), 78 (battle UI selection, uibattle.c:618),
    /// 212 (script battle trigger, script.c:2939).
    /// </summary>
    public static IReadOnlyList<int> HardcodedSfxIds { get; } = [0, 28, 29, 45, 47, 78, 212];

    // -------------------------------------------------------------------------
    // Fixed-structure archive per-chunk declarations (DATA / SSS / PAT / RNG)
    // -------------------------------------------------------------------------

    public static FixedArchiveDeclaration DataArchive { get; } = new(
        "data.mkf",
        15,
        [
            new("data.mkf", 0, "Store", FixedChunkAuditPolicy.Audited),
            new("data.mkf", 1, "Enemy", FixedChunkAuditPolicy.Audited),
            new("data.mkf", 2, "EnemyTeam", FixedChunkAuditPolicy.Audited),
            new("data.mkf", 3, "PlayerRoles", FixedChunkAuditPolicy.Audited),
            new("data.mkf", 4, "Magic", FixedChunkAuditPolicy.Audited),
            new("data.mkf", 5, "BattleField", FixedChunkAuditPolicy.Audited),
            new("data.mkf", 6, "LevelUpMagic", FixedChunkAuditPolicy.Audited),
            new("data.mkf", 7, "UnusedRetailEmpty7", FixedChunkAuditPolicy.Exempt, "Retail 98 WIN95 DATA.MKF chunk 7 is unused/empty."),
            new("data.mkf", 8, "UnusedRetailEmpty8", FixedChunkAuditPolicy.Exempt, "Retail 98 WIN95 DATA.MKF chunk 8 is unused/empty."),
            new("data.mkf", 9, "UiSprite", FixedChunkAuditPolicy.Audited),
            new("data.mkf", 10, "BattleEffectSprite", FixedChunkAuditPolicy.Audited),
            new("data.mkf", 11, "BattleEffectIndex", FixedChunkAuditPolicy.Audited),
            new("data.mkf", 12, "DialogPromptSprite", FixedChunkAuditPolicy.Audited),
            new("data.mkf", 13, "EnemyPos", FixedChunkAuditPolicy.Audited),
            new("data.mkf", 14, "LevelUpExp", FixedChunkAuditPolicy.Audited),
        ]);

    public static FixedArchiveDeclaration SssArchive { get; } = new(
        "sss.mkf",
        5,
        [
            new("sss.mkf", 0, "EventObject", FixedChunkAuditPolicy.Audited),
            new("sss.mkf", 1, "Scene", FixedChunkAuditPolicy.Audited),
            new("sss.mkf", 2, "ObjectUnion", FixedChunkAuditPolicy.Audited),
            new("sss.mkf", 3, "DosMessageIndex", FixedChunkAuditPolicy.Exempt, "DOS M.MSG index chunk; 98 WIN95 uses m_chs.slf / m_eng.slf."),
            new("sss.mkf", 4, "ScriptEntry", FixedChunkAuditPolicy.Audited),
        ]);

    public static FixedArchiveDeclaration PatArchive { get; } = new(
        "pat.mkf",
        9,
        [
            new("pat.mkf", 0, "DefaultGameplayAndMainMenuPalette", FixedChunkAuditPolicy.Audited),
            new("pat.mkf", 1, "TitleSplashPalette", FixedChunkAuditPolicy.Audited),
            new("pat.mkf", 2, "SceneScriptPalette2", FixedChunkAuditPolicy.Audited),
            new("pat.mkf", 3, "TrademarkIntroPalette", FixedChunkAuditPolicy.Audited),
            new("pat.mkf", 4, "EndingPalette4", FixedChunkAuditPolicy.Audited),
            new("pat.mkf", 5, "EndingPalette5", FixedChunkAuditPolicy.Audited),
            new("pat.mkf", 6, "SceneScriptPalette6", FixedChunkAuditPolicy.Audited),
            new("pat.mkf", 7, "SceneScriptPalette7", FixedChunkAuditPolicy.Audited),
            new("pat.mkf", 8, "EndingPalette8", FixedChunkAuditPolicy.Audited),
        ]);

    public static FixedArchiveDeclaration RngArchive { get; } = new(
        "rng.mkf",
        12,
        [
            new("rng.mkf", 0, "ScriptCutsceneRng0", FixedChunkAuditPolicy.Audited),
            new("rng.mkf", 1, "ScriptCutsceneRng1", FixedChunkAuditPolicy.Audited),
            new("rng.mkf", 2, "ScriptCutsceneRng2", FixedChunkAuditPolicy.Audited),
            new("rng.mkf", 3, "ScriptCutsceneRng3", FixedChunkAuditPolicy.Audited),
            new("rng.mkf", 4, "ScriptCutsceneRng4", FixedChunkAuditPolicy.Audited),
            new("rng.mkf", 5, "ScriptCutsceneRng5", FixedChunkAuditPolicy.Audited),
            new("rng.mkf", 6, "TrademarkIntroRng", FixedChunkAuditPolicy.Audited),
            new("rng.mkf", 7, "ScriptCutsceneRng7", FixedChunkAuditPolicy.Audited),
            new("rng.mkf", 8, "ScriptCutsceneRng8", FixedChunkAuditPolicy.Audited),
            new("rng.mkf", 9, "ScriptCutsceneRng9", FixedChunkAuditPolicy.Audited),
            new("rng.mkf", 10, "EndingRng10", FixedChunkAuditPolicy.Audited),
            new("rng.mkf", 11, "EndingRng11", FixedChunkAuditPolicy.Audited),
        ]);

    /// <summary>All 4 fixed-structure 98 WIN95 archives (DATA, SSS, PAT, RNG).</summary>
    public static IReadOnlyList<FixedArchiveDeclaration> FixedArchives { get; } =
        [DataArchive, SssArchive, PatArchive, RngArchive];

    // -------------------------------------------------------------------------
    // Raw directory archive registry: 15 WIN95 MKFs + core companions + DOS exemptions
    // -------------------------------------------------------------------------

    /// <summary>
    /// Complete registration of all 15 98 WIN95 MKF archives (4 fixed-structure + 11 index-pool),
    /// core companion files (m_chs.slf, optional m_eng.slf), and DOS-exempt files.
    /// </summary>
    public static IReadOnlyList<RawArchiveRegistration> RegisteredRawArchives { get; } =
    [
        // 4 Fixed-structure MKF archives
        new("sss.mkf", RawArchiveKind.FixedStructureMkf, true, "Event objects, scenes, object union, and script entries (5 chunks)"),
        new("data.mkf", RawArchiveKind.FixedStructureMkf, true, "Game data tables and UI/battle/dialog sprites (15 chunks)"),
        new("pat.mkf", RawArchiveKind.FixedStructureMkf, true, "256-color day/night palettes (9 chunks)"),
        new("rng.mkf", RawArchiveKind.FixedStructureMkf, true, "Cutscene differential movies (12 chunks)"),

        // 11 Large index-pool MKF archives
        new("map.mkf", RawArchiveKind.IndexPoolMkf, true, "Scene map tile layouts"),
        new("gop.mkf", RawArchiveKind.IndexPoolMkf, true, "Scene map tilesets"),
        new("mgo.mkf", RawArchiveKind.IndexPoolMkf, true, "World, NPC, party, and cutscene sprites"),
        new("abc.mkf", RawArchiveKind.IndexPoolMkf, true, "Battle enemy sprites"),
        new("f.mkf", RawArchiveKind.IndexPoolMkf, true, "Player and summon battle fighter sprites"),
        new("fire.mkf", RawArchiveKind.IndexPoolMkf, true, "Spell visual effect sprites"),
        new("ball.mkf", RawArchiveKind.IndexPoolMkf, true, "Item icon bitmaps"),
        new("fbp.mkf", RawArchiveKind.IndexPoolMkf, true, "Full-screen bitmaps (UI backgrounds, battlefields, title, cutscenes, ending)"),
        new("rgm.mkf", RawArchiveKind.IndexPoolMkf, true, "Dialogue character portraits"),
        new("mus.mkf", RawArchiveKind.IndexPoolMkf, true, "RIX/OPL2 background music tracks"),
        new("sounds.mkf", RawArchiveKind.IndexPoolMkf, true, "WIN95 WAV sound effects"),

        // Core WIN95 companion files
        new("m_chs.slf", RawArchiveKind.CompanionFile, true, "98 WIN95 Simplified Chinese messages and vocabulary"),
        new("m_eng.slf", RawArchiveKind.CompanionFile, false, "Optional English messages and vocabulary"),

        // DOS-exempt legacy files
        new("voc.mkf", RawArchiveKind.DosExempt, false, "DosVocSfxArchive", "DOS VOC SFX archive; 98 WIN95 uses sounds.mkf."),
        new("midi.mkf", RawArchiveKind.DosExempt, false, "OptionalMidiArchive", "Optional MIDI music archive; 98 WIN95 runtime uses mus.mkf (RIX/OPL2)."),
        new("m.msg", RawArchiveKind.DosExempt, false, "DosMessageFile", "DOS message text file; 98 WIN95 uses m_chs.slf / m_eng.slf."),
        new("word.dat", RawArchiveKind.DosExempt, false, "DosWordFile", "DOS vocabulary file; 98 WIN95 uses m_chs.slf / m_eng.slf."),
        new("desc.dat", RawArchiveKind.DosExempt, false, "DosDescFile", "DOS item/magic description file; 98 WIN95 uses script-driven descriptions."),
        new("wor16.fon", RawArchiveKind.DosExempt, false, "DosBitmapFont", "DOS 16x16 bitmap font; 98 WIN95 runtime uses extracted glyph atlas."),
        new("wor16.asc", RawArchiveKind.DosExempt, false, "DosAsciiFont", "DOS 8x16 ASCII font; 98 WIN95 runtime uses extracted glyph atlas."),
    ];

    public static RawArchiveRegistration? TryGetRawArchive(string fileName) =>
        RegisteredRawArchives.FirstOrDefault(a => string.Equals(a.FileName, fileName, StringComparison.OrdinalIgnoreCase));

    public static FixedArchiveDeclaration GetFixedArchive(string archiveName) =>
        FixedArchives.FirstOrDefault(a => string.Equals(a.ArchiveName, archiveName, StringComparison.OrdinalIgnoreCase))
        ?? throw new KeyNotFoundException($"Unknown fixed-structure archive: {archiveName}");

    /// <summary>Serializes the complete static baseline declaration to sanitized JSON for tooling/scripts.</summary>
    public static JsonObject ToJson()
    {
        var fixedArchivesArray = new JsonArray();
        foreach (FixedArchiveDeclaration archive in FixedArchives)
        {
            var chunksArray = new JsonArray();
            foreach (FixedArchiveChunkDeclaration chunk in archive.Chunks)
            {
                var obj = new JsonObject
                {
                    ["index"] = chunk.ChunkIndex,
                    ["role"] = chunk.Role,
                    ["policy"] = chunk.Policy.ToString(),
                };
                if (chunk.ExemptReason is not null)
                    obj["exemptReason"] = chunk.ExemptReason;
                chunksArray.Add(obj);
            }
            fixedArchivesArray.Add(new JsonObject
            {
                ["archive"] = archive.ArchiveName,
                ["expectedChunkCount"] = archive.ExpectedChunkCount,
                ["chunks"] = chunksArray,
            });
        }

        var registeredArray = new JsonArray();
        foreach (RawArchiveRegistration reg in RegisteredRawArchives)
        {
            var obj = new JsonObject
            {
                ["fileName"] = reg.FileName,
                ["kind"] = reg.Kind.ToString(),
                ["required"] = reg.Required,
                ["role"] = reg.Role,
            };
            if (reg.ExemptReason is not null)
                obj["exemptReason"] = reg.ExemptReason;
            registeredArray.Add(obj);
        }

        return new JsonObject
        {
            ["formatVersion"] = FormatVersion,
            ["baseline"] = "pal-98-win95",
            ["hardcoded"] = new JsonObject
            {
                ["dataSpriteChunks"] = IntArray(HardcodedDataSpriteChunks),
                ["fbpIds"] = IntArray(HardcodedFbpIds),
                ["mgoIds"] = IntArray(HardcodedMgoIds),
                ["rngIds"] = IntArray(HardcodedRngIds),
                ["introPaletteIds"] = IntArray(IntroPaletteIds),
                ["endingPaletteIds"] = IntArray(EndingPaletteIds),
                ["paletteIds"] = IntArray(HardcodedPaletteIds),
                ["bgmIds"] = IntArray(HardcodedBgmIds),
                ["sfxIds"] = IntArray(HardcodedSfxIds),
            },
            ["fixedArchives"] = fixedArchivesArray,
            ["registeredRawArchives"] = registeredArray,
        };
    }

    private static JsonArray IntArray(IReadOnlyList<int> ids) =>
        new(ids.Select(id => JsonValue.Create(id)).ToArray());
}
