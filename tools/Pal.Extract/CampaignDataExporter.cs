using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Pal.Extract;

public sealed record CampaignSourceFile(string File, string Sha256);

public sealed record CampaignWordEntry(int Id, string Text);

public sealed record CampaignWordDatEntry(int Id, string Text, string RawHex);

/// <summary>Extracts complete 6-role campaign data tables and vocabulary (SLF [BEGIN WORDS] / WORD.DAT)
/// into a single strict JSON document (campaign-data.json) for offline Godot native resource preparation.
/// Covers all 6 roles (0..5, including role 5 and non-zero initial equipment), store 0 alchemy table,
/// enemy collectValue/dualMove/steal/attackEquivItem, enemy-team, magic, battlefield, battle-effect-index,
/// enemy-pos formation, full object union records, and vocabulary tables.</summary>
public static class CampaignDataExporter
{
    public const int FormatVersion = 1;
    public const string ProfileName = "faithful-campaign";
    public const string OutputFileName = "campaign-data.json";
    private const int MaximumChunkBytes = 64 * 1024 * 1024;
    private const int MaximumOptionalFileBytes = 32 * 1024 * 1024;
    private const int DefaultWordDatLength = 10;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static void Export(string input, string output)
    {
        string destination = ExportPaths.Validate(input, output, ["SSS.MKF", "DATA.MKF", "m_chs.slf", "m_eng.slf", "WORD.DAT"]);
        var archives = MkfArchive.OpenRequired(input, ["SSS.MKF", "DATA.MKF"]);
        try
        {
            var archiveByName = archives.ToDictionary(archive => archive.Name, StringComparer.Ordinal);
            var sssArchive = archiveByName["SSS.MKF"];
            var dataArchive = archiveByName["DATA.MKF"];

            var sources = new List<CampaignSourceFile>();
            foreach (MkfArchive archive in archives)
                sources.Add(new CampaignSourceFile(archive.Name, archive.Sha256));

            byte[]? chsSlfBytes = ReadOptionalFile(input, "m_chs.slf", sources);
            byte[]? engSlfBytes = ReadOptionalFile(input, "m_eng.slf", sources);
            byte[]? wordDatBytes = ReadOptionalFile(input, "WORD.DAT", sources);

            byte[] sssObjectChunk = sssArchive.ReadChunk(ObjectUnionTable.Chunk, MaximumChunkBytes);
            byte[]? sssScriptChunk = sssArchive.Chunks.Count > ObjectUnionTable.ScriptEvidenceChunk
                ? sssArchive.ReadChunk(ObjectUnionTable.ScriptEvidenceChunk, MaximumChunkBytes)
                : null;

            JsonObject document = BuildFromChunks(
                sssObjectChunk,
                sssScriptChunk,
                dataArchive.ReadChunk(DataTables.Store.Chunk, MaximumChunkBytes),
                dataArchive.ReadChunk(DataTables.Enemy.Chunk, MaximumChunkBytes),
                dataArchive.ReadChunk(DataTables.EnemyTeam.Chunk, MaximumChunkBytes),
                dataArchive.ReadChunk(DataTables.PlayerRoles.Chunk, MaximumChunkBytes),
                dataArchive.ReadChunk(DataTables.Magic.Chunk, MaximumChunkBytes),
                dataArchive.ReadChunk(DataTables.BattleField.Chunk, MaximumChunkBytes),
                dataArchive.ReadChunk(DataTables.LevelUpMagic.Chunk, MaximumChunkBytes),
                dataArchive.ReadChunk(DataTables.BattleEffectIndex.Chunk, MaximumChunkBytes),
                dataArchive.ReadChunk(DataTables.EnemyPos.Chunk, MaximumChunkBytes),
                dataArchive.ReadChunk(DataTables.LevelUpExp.Chunk, MaximumChunkBytes),
                sources,
                chsSlfBytes,
                engSlfBytes,
                wordDatBytes);

            ValidateDocument(document);
            Directory.CreateDirectory(destination);
            ExportSupport.WriteJson(destination, OutputFileName, document);
        }
        finally
        {
            foreach (MkfArchive archive in archives) archive.Dispose();
        }
    }

    public static JsonObject BuildFromChunks(
        byte[] sssObjectChunk,
        byte[]? sssScriptChunk,
        byte[] storeChunk,
        byte[] enemyChunk,
        byte[] enemyTeamChunk,
        byte[] playerRolesChunk,
        byte[] magicChunk,
        byte[] battleFieldChunk,
        byte[] levelUpMagicChunk,
        byte[] battleEffectIndexChunk,
        byte[] enemyPosChunk,
        byte[] levelUpExpChunk,
        IReadOnlyList<CampaignSourceFile> sources,
        byte[]? chsSlfBytes = null,
        byte[]? engSlfBytes = null,
        byte[]? wordDatBytes = null)
    {
        ArgumentNullException.ThrowIfNull(sources);

        JsonObject storeDoc = DecodeValidated(DataTables.Store, storeChunk);
        JsonObject enemyDoc = DecodeValidated(DataTables.Enemy, enemyChunk);
        JsonObject enemyTeamDoc = DecodeValidated(DataTables.EnemyTeam, enemyTeamChunk);
        JsonObject playerRolesDoc = DecodeValidated(DataTables.PlayerRoles, playerRolesChunk);
        JsonObject magicDoc = DecodeValidated(DataTables.Magic, magicChunk);
        JsonObject battleFieldDoc = DecodeValidated(DataTables.BattleField, battleFieldChunk);
        JsonObject levelUpMagicDoc = DecodeValidated(DataTables.LevelUpMagic, levelUpMagicChunk);
        JsonObject battleEffectIndexDoc = DecodeValidated(DataTables.BattleEffectIndex, battleEffectIndexChunk);
        JsonObject enemyPosDoc = DecodeValidated(DataTables.EnemyPos, enemyPosChunk);
        JsonObject levelUpExpDoc = DecodeValidated(DataTables.LevelUpExp, levelUpExpChunk);

        ObjectUnionVariant objectVariant = ObjectUnionTable.DetectVariant(sssObjectChunk.Length);
        ObjectViewEvidence objectEvidence = ObjectUnionTable.ReadViewEvidence(
            storeChunk, enemyChunk, enemyTeamChunk, playerRolesChunk, sssScriptChunk);
        JsonObject objectDoc = ObjectUnionTable.DecodeTable(sssObjectChunk, objectEvidence);
        ObjectUnionTable.ValidateDocument(sssObjectChunk.Length, objectDoc);

        JsonArray playerRoleRecords = StrictJson.RequiredArray(playerRolesDoc, "records");
        if (playerRoleRecords.Count != 1)
            throw new InvalidDataException("player-roles: expected exactly 1 record.");
        JsonObject baseline = playerRoleRecords[0]!.AsObject();

        JsonArray levelUpExpRecords = StrictJson.RequiredArray(levelUpExpDoc, "records");
        if (levelUpExpRecords.Count != 1)
            throw new InvalidDataException("level-up-exp: expected exactly 1 record.");

        JsonArray battleEffectRecords = StrictJson.RequiredArray(battleEffectIndexDoc, "records");
        if (battleEffectRecords.Count != 1)
            throw new InvalidDataException("battle-effect-index: expected exactly 1 record.");

        JsonArray enemyPosRecords = StrictJson.RequiredArray(enemyPosDoc, "records");
        if (enemyPosRecords.Count != 1)
            throw new InvalidDataException("enemy-pos: expected exactly 1 record.");

        // 1. All 6 roles (0..5), including role 5 and non-zero initial equipment.
        // LEVELUPMAGIC_ALL (DATA chunk 6) defines columns for roles 0..4; role 5 has an empty list.
        JsonArray levelUpMagicRows = StrictJson.RequiredArray(levelUpMagicDoc, "records");
        var rolesArray = new JsonArray();
        for (int roleId = 0; roleId < 6; roleId++)
        {
            var equipment = new JsonArray();
            for (int slot = 0; slot < 6; slot++)
                equipment.Add((int)StrictJson.Word(baseline["equipment"]![slot]![roleId]));

            var elementalResistance = new JsonArray();
            for (int elem = 0; elem < 5; elem++)
                elementalResistance.Add((int)StrictJson.Word(baseline["elementalResistance"]![elem]![roleId]));

            var magics = new JsonArray();
            for (int slot = 0; slot < 32; slot++)
                magics.Add((int)StrictJson.Word(baseline["magic"]![slot]![roleId]));

            var learnList = new JsonArray();
            if (roleId < 5)
            {
                foreach (JsonNode? rowNode in levelUpMagicRows)
                {
                    JsonObject pair = rowNode!["roles"]![roleId]!.AsObject();
                    learnList.Add(new JsonObject
                    {
                        ["level"] = StrictJson.Int(pair, "level"),
                        ["magicId"] = StrictJson.Int(pair, "magicId"),
                    });
                }
            }

            rolesArray.Add(new JsonObject
            {
                ["roleId"] = roleId,
                ["avatar"] = (int)StrictJson.Word(baseline["avatar"]![roleId]),
                ["battleSprite"] = (int)StrictJson.Word(baseline["battleSprite"]![roleId]),
                ["spriteNum"] = (int)StrictJson.Word(baseline["spriteNum"]![roleId]),
                ["nameWord"] = (int)StrictJson.Word(baseline["name"]![roleId]),
                ["attackAll"] = (int)StrictJson.Word(baseline["attackAll"]![roleId]),
                ["level"] = (int)StrictJson.Word(baseline["level"]![roleId]),
                ["maxHp"] = (int)StrictJson.Word(baseline["maxHp"]![roleId]),
                ["maxMp"] = (int)StrictJson.Word(baseline["maxMp"]![roleId]),
                ["hp"] = (int)StrictJson.Word(baseline["hp"]![roleId]),
                ["mp"] = (int)StrictJson.Word(baseline["mp"]![roleId]),
                ["equipment"] = equipment,
                ["attackStrength"] = (int)StrictJson.Word(baseline["attackStrength"]![roleId]),
                ["magicStrength"] = (int)StrictJson.Word(baseline["magicStrength"]![roleId]),
                ["defense"] = (int)StrictJson.Word(baseline["defense"]![roleId]),
                ["dexterity"] = (int)StrictJson.Word(baseline["dexterity"]![roleId]),
                ["fleeRate"] = (int)StrictJson.Word(baseline["fleeRate"]![roleId]),
                ["poisonResistance"] = (int)StrictJson.Word(baseline["poisonResistance"]![roleId]),
                ["elementalResistance"] = elementalResistance,
                ["coveredBy"] = (int)StrictJson.Word(baseline["coveredBy"]![roleId]),
                ["magics"] = magics,
                ["walkFrames"] = (int)StrictJson.Word(baseline["walkFrames"]![roleId]),
                ["cooperativeMagic"] = (int)StrictJson.Word(baseline["cooperativeMagic"]![roleId]),
                ["deathSound"] = (int)StrictJson.Word(baseline["deathSound"]![roleId]),
                ["attackSound"] = (int)StrictJson.Word(baseline["attackSound"]![roleId]),
                ["weaponSound"] = (int)StrictJson.Word(baseline["weaponSound"]![roleId]),
                ["criticalSound"] = (int)StrictJson.Word(baseline["criticalSound"]![roleId]),
                ["magicSound"] = (int)StrictJson.Word(baseline["magicSound"]![roleId]),
                ["coverSound"] = (int)StrictJson.Word(baseline["coverSound"]![roleId]),
                ["dyingSound"] = (int)StrictJson.Word(baseline["dyingSound"]![roleId]),
                ["levelUpMagics"] = learnList,
            });
        }

        // 2. Level-up experience table (100 WORDs)
        JsonArray levelUpExp = levelUpExpRecords[0]!["levelUpExp"]!.DeepClone().AsArray();

        // 3. Stores (all records including store 0 for 0x0034 alchemy)
        var storesArray = new JsonArray();
        JsonArray storeRows = StrictJson.RequiredArray(storeDoc, "records");
        for (int storeId = 0; storeId < storeRows.Count; storeId++)
        {
            storesArray.Add(new JsonObject
            {
                ["storeId"] = storeId,
                ["items"] = storeRows[storeId]!["items"]!.DeepClone(),
            });
        }

        // 4. Enemies (all records including collectValue, dualMove, stealItem, attackEquivItem, sounds)
        var enemiesArray = new JsonArray();
        JsonArray enemyRows = StrictJson.RequiredArray(enemyDoc, "records");
        for (int enemyId = 0; enemyId < enemyRows.Count; enemyId++)
        {
            JsonObject row = enemyRows[enemyId]!.AsObject();
            var entry = new JsonObject { ["enemyId"] = enemyId };
            foreach (KeyValuePair<string, JsonNode?> kv in row)
                entry[kv.Key] = kv.Value?.DeepClone();
            enemiesArray.Add(entry);
        }

        // 5. Enemy teams (all records, preserving 0 empty slot and 0xFFFF skip)
        var enemyTeamsArray = new JsonArray();
        JsonArray teamRows = StrictJson.RequiredArray(enemyTeamDoc, "records");
        for (int teamId = 0; teamId < teamRows.Count; teamId++)
        {
            enemyTeamsArray.Add(new JsonObject
            {
                ["teamId"] = teamId,
                ["enemies"] = teamRows[teamId]!["enemies"]!.DeepClone(),
            });
        }

        // 6. Magics (all records, normalized with both summonEffect and layerOffset)
        var magicsArray = new JsonArray();
        JsonArray magicRows = StrictJson.RequiredArray(magicDoc, "records");
        for (int magicId = 0; magicId < magicRows.Count; magicId++)
        {
            JsonObject row = magicRows[magicId]!.AsObject();
            int type = StrictJson.Int(row, "type");
            magicsArray.Add(new JsonObject
            {
                ["magicId"] = magicId,
                ["effect"] = StrictJson.Int(row, "effect"),
                ["type"] = type,
                ["xOffset"] = StrictJson.Int(row, "xOffset"),
                ["yOffset"] = StrictJson.Int(row, "yOffset"),
                ["summonEffect"] = type == 9 ? StrictJson.Int(row, "summonEffect") : 0,
                ["layerOffset"] = type == 9 ? 0 : StrictJson.Int(row, "layerOffset"),
                ["speed"] = StrictJson.Int(row, "speed"),
                ["keepEffect"] = StrictJson.Int(row, "keepEffect"),
                ["fireDelay"] = StrictJson.Int(row, "fireDelay"),
                ["effectTimes"] = StrictJson.Int(row, "effectTimes"),
                ["shake"] = StrictJson.Int(row, "shake"),
                ["wave"] = StrictJson.Int(row, "wave"),
                ["unknown"] = StrictJson.Int(row, "unknown"),
                ["costMp"] = StrictJson.Int(row, "costMp"),
                ["baseDamage"] = StrictJson.Int(row, "baseDamage"),
                ["elemental"] = StrictJson.Int(row, "elemental"),
                ["sound"] = StrictJson.Int(row, "sound"),
            });
        }

        // 7. BattleFields (all records, preserving signed magicEffect[5])
        var battleFieldsArray = new JsonArray();
        JsonArray battleFieldRows = StrictJson.RequiredArray(battleFieldDoc, "records");
        for (int bfId = 0; bfId < battleFieldRows.Count; bfId++)
        {
            JsonObject row = battleFieldRows[bfId]!.AsObject();
            battleFieldsArray.Add(new JsonObject
            {
                ["battleFieldId"] = bfId,
                ["screenWave"] = StrictJson.Int(row, "screenWave"),
                ["magicEffect"] = row["magicEffect"]!.DeepClone(),
            });
        }

        // 8. Battle effect index (10 sprite rows)
        var battleEffectArray = new JsonArray();
        JsonArray spriteRows = battleEffectRecords[0]!["sprites"]!.AsArray();
        for (int i = 0; i < spriteRows.Count; i++)
        {
            JsonObject row = spriteRows[i]!.AsObject();
            battleEffectArray.Add(new JsonObject
            {
                ["spriteIndex"] = i,
                ["preMagicEffectIndex"] = StrictJson.Int(row, "preMagicEffectIndex"),
                ["attackEffectIndex"] = StrictJson.Int(row, "attackEffectIndex"),
            });
        }

        // 9. Enemy positions (5x5 formation grid, row-major slot * 5 + maxEnemyIndex)
        var enemyPositionsArray = new JsonArray();
        JsonArray posGrid = enemyPosRecords[0]!["positions"]!.AsArray();
        for (int slot = 0; slot < 5; slot++)
        {
            JsonArray row = posGrid[slot]!.AsArray();
            for (int maxEnemyIndex = 0; maxEnemyIndex < 5; maxEnemyIndex++)
            {
                JsonObject cell = row[maxEnemyIndex]!.AsObject();
                enemyPositionsArray.Add(new JsonObject
                {
                    ["slot"] = slot,
                    ["maxEnemyIndex"] = maxEnemyIndex,
                    ["x"] = StrictJson.Int(cell, "x"),
                    ["y"] = StrictJson.Int(cell, "y"),
                });
            }
        }

        // 10. Objects (all SSS.MKF chunk 2 records with resolved view + lossless rawWords)
        int wordsPerObject = (int)objectVariant;
        JsonArray objectRows = StrictJson.RequiredArray(objectDoc, "records");
        var objectsArray = new JsonArray();
        for (int objectId = 0; objectId < objectRows.Count; objectId++)
        {
            string view = StrictJson.String(objectRows[objectId]!.AsObject(), "view");
            var rawWords = new JsonArray();
            int baseByte = objectId * wordsPerObject * 2;
            for (int w = 0; w < wordsPerObject; w++)
                rawWords.Add((int)BinaryPrimitives.ReadUInt16LittleEndian(sssObjectChunk.AsSpan(baseByte + w * 2)));
            objectsArray.Add(new JsonObject
            {
                ["objectId"] = objectId,
                ["view"] = view,
                ["rawWords"] = rawWords,
            });
        }

        // 11. Vocabulary tables (SLF [BEGIN WORDS] + optional WORD.DAT)
        var zhHansWords = new JsonArray();
        if (chsSlfBytes is not null)
        {
            foreach (CampaignWordEntry word in ParseSlfWords(DecodeStrictUtf8(chsSlfBytes, "m_chs.slf"), "m_chs.slf"))
                zhHansWords.Add(new JsonObject { ["id"] = word.Id, ["text"] = word.Text });
        }

        var enWords = new JsonArray();
        if (engSlfBytes is not null)
        {
            foreach (CampaignWordEntry word in ParseSlfWords(DecodeStrictUtf8(engSlfBytes, "m_eng.slf"), "m_eng.slf"))
                enWords.Add(new JsonObject { ["id"] = word.Id, ["text"] = word.Text });
        }

        var wordDatArray = new JsonArray();
        if (wordDatBytes is not null)
        {
            foreach (CampaignWordDatEntry word in ParseWordDat(wordDatBytes, DefaultWordDatLength))
                wordDatArray.Add(new JsonObject { ["id"] = word.Id, ["text"] = word.Text, ["rawHex"] = word.RawHex });
        }

        var sourcesArray = new JsonArray();
        foreach (CampaignSourceFile source in sources)
        {
            sourcesArray.Add(new JsonObject
            {
                ["file"] = source.File,
                ["sha256"] = source.Sha256,
            });
        }

        return new JsonObject
        {
            ["formatVersion"] = FormatVersion,
            ["profile"] = ProfileName,
            ["objectVariant"] = objectVariant == ObjectUnionVariant.Win95 ? "win95" : "dos",
            ["sources"] = sourcesArray,
            ["roles"] = rolesArray,
            ["levelUpExp"] = levelUpExp,
            ["stores"] = storesArray,
            ["enemies"] = enemiesArray,
            ["enemyTeams"] = enemyTeamsArray,
            ["magics"] = magicsArray,
            ["battleFields"] = battleFieldsArray,
            ["battleEffectIndex"] = battleEffectArray,
            ["enemyPositions"] = enemyPositionsArray,
            ["objects"] = objectsArray,
            ["words"] = new JsonObject
            {
                ["zhHans"] = zhHansWords,
                ["en"] = enWords,
                ["wordDat"] = wordDatArray,
            },
        };
    }

    /// <summary>Parses the first [BEGIN WORDS]..[END WORDS] section of an SDLPAL SLF language file
    /// (reference/sdlpal/text.c PAL_ReadMessageFile ST_WORD + PAL_ParseLine).</summary>
    public static IReadOnlyList<CampaignWordEntry> ParseSlfWords(string content, string sourceName)
    {
        ArgumentNullException.ThrowIfNull(content);
        var entries = new SortedDictionary<int, string>();
        using var reader = new StringReader(content);
        string? line;
        bool inWords = false;
        bool sawWordsSection = false;
        int lineNumber = 0;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;
            if (!inWords)
            {
                if (!sawWordsSection && line.StartsWith("[BEGIN WORDS]", StringComparison.Ordinal))
                {
                    inWords = true;
                    sawWordsSection = true;
                }
                continue;
            }
            if (line.StartsWith("[END WORDS]", StringComparison.Ordinal))
            {
                inWords = false;
                continue;
            }
            string trimmedStart = line.TrimStart();
            if (trimmedStart.Length == 0 || trimmedStart[0] == '#') continue;
            int eq = trimmedStart.IndexOf('=');
            if (eq <= 0) continue;
            string idText = trimmedStart[..eq].Trim();
            if (!int.TryParse(idText, NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id > ushort.MaxValue)
                throw new InvalidDataException($"{sourceName}:{lineNumber}: invalid word ID '{idText}'.");
            string text = trimmedStart[(eq + 1)..];
            entries[id] = text;
        }
        if (inWords)
            throw new InvalidDataException($"{sourceName}:{lineNumber}: [BEGIN WORDS] section is not terminated.");
        return entries.Select(kv => new CampaignWordEntry(kv.Key, kv.Value)).ToArray();
    }

    /// <summary>Parses a binary WORD.DAT file of fixed-width records (default 10 bytes per word,
    /// matching reference/sdlpal/text.c PAL_InitText). Trailing NULs and ASCII spaces are stripped;
    /// valid UTF-8 decodes to Text, while raw non-UTF-8 bytes (e.g. GBK/Big5) preserve lossless RawHex.</summary>
    public static IReadOnlyList<CampaignWordDatEntry> ParseWordDat(ReadOnlySpan<byte> bytes, int wordLength = DefaultWordDatLength)
    {
        if (wordLength <= 0) throw new ArgumentOutOfRangeException(nameof(wordLength));
        if (bytes.Length == 0) return [];
        int count = (bytes.Length + wordLength - 1) / wordLength;
        var result = new List<CampaignWordDatEntry>(count);
        byte[] buffer = new byte[wordLength];
        for (int i = 0; i < count; i++)
        {
            Array.Clear(buffer, 0, wordLength);
            int start = i * wordLength;
            int copyLen = Math.Min(wordLength, bytes.Length - start);
            bytes.Slice(start, copyLen).CopyTo(buffer);
            string rawHex = Convert.ToHexStringLower(buffer);
            int end = wordLength;
            while (end > 0 && (buffer[end - 1] == 0 || buffer[end - 1] == (byte)' '))
                end--;
            string text;
            if (end == 0)
            {
                text = "";
            }
            else
            {
                try { text = StrictUtf8.GetString(buffer, 0, end); }
                catch (DecoderFallbackException) { text = ""; }
            }
            result.Add(new CampaignWordDatEntry(i, text, rawHex));
        }
        return result;
    }

    public static void ValidateDocument(JsonObject document)
    {
        StrictJson.ValidateKeys(document, OutputFileName,
            "formatVersion", "profile", "objectVariant", "sources", "roles", "levelUpExp",
            "stores", "enemies", "enemyTeams", "magics", "battleFields",
            "battleEffectIndex", "enemyPositions", "objects", "words");
        if (StrictJson.Int(document, "formatVersion") != FormatVersion
            || StrictJson.String(document, "profile") != ProfileName)
            throw new InvalidDataException($"{OutputFileName}: unsupported formatVersion or profile.");
        string variant = StrictJson.String(document, "objectVariant");
        if (variant is not ("win95" or "dos"))
            throw new InvalidDataException($"{OutputFileName}: objectVariant must be 'win95' or 'dos'.");
        int expectedObjectWords = variant == "win95" ? 7 : 6;

        JsonArray roles = StrictJson.RequiredArray(document, "roles");
        if (roles.Count != 6)
            throw new InvalidDataException($"{OutputFileName}: roles must contain exactly 6 entries (0..5).");
        for (int i = 0; i < 6; i++)
        {
            JsonObject role = roles[i]?.AsObject() ?? throw new InvalidDataException($"{OutputFileName}: roles[{i}] must be an object.");
            if (StrictJson.Int(role, "roleId") != i)
                throw new InvalidDataException($"{OutputFileName}: roles[{i}].roleId must equal {i}.");
            if (StrictJson.RequiredArray(role, "equipment").Count != 6)
                throw new InvalidDataException($"{OutputFileName}: roles[{i}].equipment must have 6 slots.");
            if (StrictJson.RequiredArray(role, "elementalResistance").Count != 5)
                throw new InvalidDataException($"{OutputFileName}: roles[{i}].elementalResistance must have 5 elements.");
            if (StrictJson.RequiredArray(role, "magics").Count != 32)
                throw new InvalidDataException($"{OutputFileName}: roles[{i}].magics must have 32 slots.");
            _ = StrictJson.RequiredArray(role, "levelUpMagics");
        }

        if (StrictJson.RequiredArray(document, "levelUpExp").Count != 100)
            throw new InvalidDataException($"{OutputFileName}: levelUpExp must have 100 entries.");
        if (StrictJson.RequiredArray(document, "stores").Count == 0)
            throw new InvalidDataException($"{OutputFileName}: stores must contain at least store 0.");
        if (StrictJson.RequiredArray(document, "enemies").Count == 0)
            throw new InvalidDataException($"{OutputFileName}: enemies must not be empty.");
        if (StrictJson.RequiredArray(document, "enemyTeams").Count == 0)
            throw new InvalidDataException($"{OutputFileName}: enemyTeams must not be empty.");
        if (StrictJson.RequiredArray(document, "magics").Count == 0)
            throw new InvalidDataException($"{OutputFileName}: magics must not be empty.");
        if (StrictJson.RequiredArray(document, "battleFields").Count == 0)
            throw new InvalidDataException($"{OutputFileName}: battleFields must not be empty.");
        if (StrictJson.RequiredArray(document, "battleEffectIndex").Count != 10)
            throw new InvalidDataException($"{OutputFileName}: battleEffectIndex must have 10 entries.");
        if (StrictJson.RequiredArray(document, "enemyPositions").Count != 25)
            throw new InvalidDataException($"{OutputFileName}: enemyPositions must have 25 entries.");

        JsonArray objects = StrictJson.RequiredArray(document, "objects");
        if (objects.Count == 0)
            throw new InvalidDataException($"{OutputFileName}: objects must not be empty.");
        for (int i = 0; i < objects.Count; i++)
        {
            JsonObject obj = objects[i]?.AsObject() ?? throw new InvalidDataException($"{OutputFileName}: objects[{i}] must be an object.");
            if (StrictJson.RequiredArray(obj, "rawWords").Count != expectedObjectWords)
                throw new InvalidDataException($"{OutputFileName}: objects[{i}].rawWords must have {expectedObjectWords} words.");
        }

        JsonObject words = document["words"] as JsonObject
            ?? throw new InvalidDataException($"{OutputFileName}: words must be an object.");
        StrictJson.ValidateKeys(words, $"{OutputFileName}.words", "zhHans", "en", "wordDat");
        _ = StrictJson.RequiredArray(words, "zhHans");
        _ = StrictJson.RequiredArray(words, "en");
        _ = StrictJson.RequiredArray(words, "wordDat");
    }

    private static JsonObject DecodeValidated(DataTableDescriptor descriptor, byte[] chunk)
    {
        JsonObject doc = DataTableSchema.DecodeTable(descriptor, chunk);
        DataTableSchema.ValidateDocument(descriptor, doc);
        return doc;
    }

    private static byte[]? ReadOptionalFile(string inputDirectory, string fileName, List<CampaignSourceFile> sources)
    {
        string? match = Directory.EnumerateFiles(inputDirectory)
            .FirstOrDefault(path => string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase));
        if (match is null) return null;
        PathLinkGuard.RejectReparsePoints(match, $"{fileName}: links/reparse points are not supported.");
        var info = new FileInfo(match);
        if (info.Length > MaximumOptionalFileBytes)
            throw new InvalidDataException($"{fileName}: exceeds maximum size of {MaximumOptionalFileBytes} bytes.");
        byte[] bytes = File.ReadAllBytes(match);
        sources.Add(new CampaignSourceFile(fileName, Convert.ToHexStringLower(SHA256.HashData(bytes))));
        return bytes;
    }

    private static string DecodeStrictUtf8(byte[] bytes, string sourceName)
    {
        ReadOnlySpan<byte> span = bytes;
        if (span.StartsWith(Encoding.UTF8.Preamble)) span = span[Encoding.UTF8.Preamble.Length..];
        try { return StrictUtf8.GetString(span); }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException($"{sourceName}: invalid UTF-8.", exception);
        }
    }
}
