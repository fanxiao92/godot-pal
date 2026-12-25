using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Godot;
using Microsoft.Extensions.Logging;
using Pal.Game.Logging;
using Pal.Game.Resources;

namespace Pal.Game.Editor;

// Explicit offline full-campaign data preparation; runtime startup never calls this node.
public partial class PrepareCampaignData : Node
{
    private const int MaximumInputBytes = 32 * 1024 * 1024;
    private const string InputFile = "campaign-data.json";
    private const string OutputFile = "PalCampaignData.res";

    public override void _Ready()
    {
        using var loggingHost = GameLoggingHost.CreateForGodot();
        var logger = loggingHost.LoggerFactory.CreateLogger<PrepareCampaignData>();
        try
        {
            string[] args = OS.GetCmdlineUserArgs();
            Require(args.Length == 4
                && args[0] == "--campaign-input" && !string.IsNullOrWhiteSpace(args[1]) && !args[1].StartsWith("--", StringComparison.Ordinal)
                && args[2] == "--campaign-output" && !string.IsNullOrWhiteSpace(args[3]) && !args[3].StartsWith("--", StringComparison.Ordinal),
                "invalid campaign-data prepare arguments");
            _ = Prepare(args[1], args[3]);
            ProtocolOutput.WriteLine("PAL_PREPARE_CAMPAIGN_DATA:" + OutputFile);
            loggingHost.FlushAndDispose();
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            ProtocolOutput.WriteError("Campaign data native import failed: " + error.Message);
            EditorToolLog.ToolFailed(logger, nameof(PrepareCampaignData), error.Message);
            loggingHost.FlushAndDispose();
            GetTree().Quit(1);
        }
    }

    public static string Prepare(string inputDirectory, string outputDirectory)
    {
        string input = Normalize(inputDirectory), output = Normalize(outputDirectory);
        string? temporary = null;
        var createdDirectories = new List<string>();
        try
        {
            ValidatePaths(input, output);
            string assets = Normalize(ProjectSettings.GlobalizePath("res://Assets"));
            string relative = Path.GetRelativePath(assets, output);
            Require(!Path.IsPathRooted(relative) && relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).All(part => part != ".."),
                "campaign data native output must remain inside project Assets");
            output = Normalize(Path.Combine(assets, relative));
            string outputUri = "res://Assets" + (relative == "." ? "" : "/" + relative.Replace('\\', '/'));
            CheckOutput(output, null);

            string source = Path.Combine(input, InputFile);
            using FileStream lease = PreparationPathSafety.OpenStableRead(source);
            Require(lease.Length > 0 && lease.Length <= MaximumInputBytes,
                "campaign-data.json must contain 1..33554432 bytes");
            string hash = PreparationPathSafety.Sha256(lease);
            byte[] bytes = new byte[checked((int)lease.Length)];
            lease.ReadExactly(bytes);
            lease.Position = 0;

            string json;
            try
            {
                int bom = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
                json = new UTF8Encoding(false, true).GetString(bytes, bom, bytes.Length - bom);
            }
            catch (DecoderFallbackException error)
            {
                throw new InvalidDataException("campaign-data.json must be valid UTF-8", error);
            }

            PalCampaignData native = ParseCampaignData(json, hash);
            Recheck(input, output, source, lease, hash, null);
            CreateOwnedDirectory(output, createdDirectories);
            Recheck(input, output, source, lease, hash, null);

            string destination = Path.Combine(output, OutputFile);
            temporary = Path.Combine(output, ".campaign-data-" + Guid.NewGuid().ToString("N") + ".tmp.res");
            string temporaryUri = outputUri + "/" + Path.GetFileName(temporary);
            Require(ResourceSaver.Save(native, temporaryUri, ResourceSaver.SaverFlags.Compress) == Error.Ok, "could not save native campaign data");
            Recheck(input, output, source, lease, hash, temporary);

            PalCampaignData readback = ResourceLoader.Load<PalCampaignData>(temporaryUri, "", ResourceLoader.CacheMode.IgnoreDeep)
                ?? throw new InvalidDataException("native campaign data readback returned null");
            VerifyReadback(native, readback);
            Recheck(input, output, source, lease, hash, temporary);

            File.Move(temporary, destination, false);
            temporary = null;
            return outputUri + "/" + OutputFile;
        }
        catch
        {
            if (temporary is not null)
                try
                {
                    PreparationPathSafety.CheckNoReparse(temporary, allowMissing: true);
                    File.Delete(temporary);
                }
                catch { }
            for (int i = createdDirectories.Count - 1; i >= 0; i--)
                try
                {
                    PreparationPathSafety.CheckNoReparse(createdDirectories[i], allowMissing: true);
                    Directory.Delete(createdDirectories[i], false);
                }
                catch { }
            throw;
        }
    }

    public static PalCampaignData ParseCampaignData(string json, string sourceSha256)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException error) { throw new InvalidDataException("campaign-data.json is not valid JSON: " + error.Message, error); }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            Require(root.ValueKind == JsonValueKind.Object, "campaign-data.json root must be an object");
            int formatVersion = RequiredInt(root, "formatVersion");
            string profile = RequiredString(root, "profile");
            string objectVariant = RequiredString(root, "objectVariant");
            Require(formatVersion == 1 && profile == "faithful-campaign", "unsupported campaign-data.json formatVersion or profile");
            Require(objectVariant is "win95" or "dos", "campaign-data.json objectVariant must be 'win95' or 'dos'");
            int expectedObjectWords = objectVariant == "win95" ? 7 : 6;

            var sourceFiles = new List<string>();
            var sourceHashes = new List<string>();
            foreach (JsonElement src in RequiredArray(root, "sources").EnumerateArray())
            {
                sourceFiles.Add(RequiredString(src, "file"));
                sourceHashes.Add(RequiredString(src, "sha256"));
            }

            var roles = new Godot.Collections.Array<PalCampaignRole>();
            JsonElement rolesEl = RequiredArray(root, "roles");
            Require(rolesEl.GetArrayLength() == 6, "campaign-data.json roles must contain exactly 6 entries (0..5)");
            int expectedRoleId = 0;
            foreach (JsonElement r in rolesEl.EnumerateArray())
            {
                int roleId = RequiredInt(r, "roleId");
                Require(roleId == expectedRoleId, $"roles[{expectedRoleId}].roleId mismatch");
                int[] equipment = RequiredIntArray(r, "equipment", 6);
                int[] elemRes = RequiredIntArray(r, "elementalResistance", 5);
                int[] magics = RequiredIntArray(r, "magics", 32);

                var lumLevels = new List<int>();
                var lumIds = new List<int>();
                foreach (JsonElement lum in RequiredArray(r, "levelUpMagics").EnumerateArray())
                {
                    lumLevels.Add(RequiredInt(lum, "level"));
                    lumIds.Add(RequiredInt(lum, "magicId"));
                }

                roles.Add(new PalCampaignRole
                {
                    RoleId = roleId,
                    Avatar = RequiredInt(r, "avatar"),
                    BattleSprite = RequiredInt(r, "battleSprite"),
                    SpriteNum = RequiredInt(r, "spriteNum"),
                    NameWord = RequiredInt(r, "nameWord"),
                    AttackAll = RequiredInt(r, "attackAll"),
                    Level = RequiredInt(r, "level"),
                    MaxHp = RequiredInt(r, "maxHp"),
                    MaxMp = RequiredInt(r, "maxMp"),
                    Hp = RequiredInt(r, "hp"),
                    Mp = RequiredInt(r, "mp"),
                    Equipment = equipment,
                    AttackStrength = RequiredInt(r, "attackStrength"),
                    MagicStrength = RequiredInt(r, "magicStrength"),
                    Defense = RequiredInt(r, "defense"),
                    Dexterity = RequiredInt(r, "dexterity"),
                    FleeRate = RequiredInt(r, "fleeRate"),
                    PoisonResistance = RequiredInt(r, "poisonResistance"),
                    ElementalResistance = elemRes,
                    CoveredBy = RequiredInt(r, "coveredBy"),
                    Magics = magics,
                    WalkFrames = RequiredInt(r, "walkFrames"),
                    CooperativeMagic = RequiredInt(r, "cooperativeMagic"),
                    DeathSound = RequiredInt(r, "deathSound"),
                    AttackSound = RequiredInt(r, "attackSound"),
                    WeaponSound = RequiredInt(r, "weaponSound"),
                    CriticalSound = RequiredInt(r, "criticalSound"),
                    MagicSound = RequiredInt(r, "magicSound"),
                    CoverSound = RequiredInt(r, "coverSound"),
                    DyingSound = RequiredInt(r, "dyingSound"),
                    LevelUpMagicLevels = lumLevels.ToArray(),
                    LevelUpMagicIds = lumIds.ToArray(),
                });
                expectedRoleId++;
            }

            int[] levelUpExp = RequiredIntArray(root, "levelUpExp", 100);

            var stores = new Godot.Collections.Array<PalCampaignStore>();
            foreach (JsonElement s in RequiredArray(root, "stores").EnumerateArray())
            {
                stores.Add(new PalCampaignStore
                {
                    StoreId = RequiredInt(s, "storeId"),
                    Items = RequiredIntArray(s, "items", 9),
                });
            }
            Require(stores.Count > 0, "campaign-data.json stores must contain at least store 0");

            var enemies = new Godot.Collections.Array<PalCampaignEnemy>();
            foreach (JsonElement e in RequiredArray(root, "enemies").EnumerateArray())
            {
                enemies.Add(new PalCampaignEnemy
                {
                    EnemyId = RequiredInt(e, "enemyId"),
                    IdleFrames = RequiredInt(e, "idleFrames"),
                    MagicFrames = RequiredInt(e, "magicFrames"),
                    AttackFrames = RequiredInt(e, "attackFrames"),
                    IdleAnimSpeed = RequiredInt(e, "idleAnimSpeed"),
                    ActWaitFrames = RequiredInt(e, "actWaitFrames"),
                    YPosOffset = RequiredInt(e, "yPosOffset"),
                    AttackSound = RequiredInt(e, "attackSound"),
                    ActionSound = RequiredInt(e, "actionSound"),
                    MagicSound = RequiredInt(e, "magicSound"),
                    DeathSound = RequiredInt(e, "deathSound"),
                    CallSound = RequiredInt(e, "callSound"),
                    Health = RequiredInt(e, "health"),
                    Exp = RequiredInt(e, "exp"),
                    Cash = RequiredInt(e, "cash"),
                    Level = RequiredInt(e, "level"),
                    MagicId = RequiredInt(e, "magicId"),
                    MagicRate = RequiredInt(e, "magicRate"),
                    AttackEquivItemId = RequiredInt(e, "attackEquivItemId"),
                    AttackEquivItemRate = RequiredInt(e, "attackEquivItemRate"),
                    StealItemId = RequiredInt(e, "stealItemId"),
                    StealItemCount = RequiredInt(e, "stealItemCount"),
                    AttackStrength = RequiredInt(e, "attackStrength"),
                    MagicStrength = RequiredInt(e, "magicStrength"),
                    Defense = RequiredInt(e, "defense"),
                    Dexterity = RequiredInt(e, "dexterity"),
                    FleeRate = RequiredInt(e, "fleeRate"),
                    PoisonResistance = RequiredInt(e, "poisonResistance"),
                    ElementalResistance = RequiredIntArray(e, "elementalResistance", 5),
                    PhysicalResistance = RequiredInt(e, "physicalResistance"),
                    DualMove = RequiredInt(e, "dualMove"),
                    CollectValue = RequiredInt(e, "collectValue"),
                });
            }
            Require(enemies.Count > 0, "campaign-data.json enemies must not be empty");

            var enemyTeams = new Godot.Collections.Array<PalCampaignEnemyTeam>();
            foreach (JsonElement t in RequiredArray(root, "enemyTeams").EnumerateArray())
            {
                enemyTeams.Add(new PalCampaignEnemyTeam
                {
                    TeamId = RequiredInt(t, "teamId"),
                    Enemies = RequiredIntArray(t, "enemies", 5),
                });
            }
            Require(enemyTeams.Count > 0, "campaign-data.json enemyTeams must not be empty");

            var magicsList = new Godot.Collections.Array<PalCampaignMagic>();
            foreach (JsonElement m in RequiredArray(root, "magics").EnumerateArray())
            {
                magicsList.Add(new PalCampaignMagic
                {
                    MagicId = RequiredInt(m, "magicId"),
                    Effect = RequiredInt(m, "effect"),
                    Type = RequiredInt(m, "type"),
                    XOffset = RequiredInt(m, "xOffset"),
                    YOffset = RequiredInt(m, "yOffset"),
                    SummonEffect = RequiredInt(m, "summonEffect"),
                    LayerOffset = RequiredInt(m, "layerOffset"),
                    Speed = RequiredInt(m, "speed"),
                    KeepEffect = RequiredInt(m, "keepEffect"),
                    FireDelay = RequiredInt(m, "fireDelay"),
                    EffectTimes = RequiredInt(m, "effectTimes"),
                    Shake = RequiredInt(m, "shake"),
                    Wave = RequiredInt(m, "wave"),
                    Unknown = RequiredInt(m, "unknown"),
                    CostMp = RequiredInt(m, "costMp"),
                    BaseDamage = RequiredInt(m, "baseDamage"),
                    Elemental = RequiredInt(m, "elemental"),
                    Sound = RequiredInt(m, "sound"),
                });
            }
            Require(magicsList.Count > 0, "campaign-data.json magics must not be empty");

            var battleFields = new Godot.Collections.Array<PalCampaignBattleField>();
            foreach (JsonElement bf in RequiredArray(root, "battleFields").EnumerateArray())
            {
                battleFields.Add(new PalCampaignBattleField
                {
                    BattleFieldId = RequiredInt(bf, "battleFieldId"),
                    ScreenWave = RequiredInt(bf, "screenWave"),
                    MagicEffect = RequiredIntArray(bf, "magicEffect", 5),
                });
            }
            Require(battleFields.Count > 0, "campaign-data.json battleFields must not be empty");

            JsonElement beiEl = RequiredArray(root, "battleEffectIndex");
            Require(beiEl.GetArrayLength() == 10, "campaign-data.json battleEffectIndex must have 10 entries");
            int[] preMagic = new int[10];
            int[] attackIdx = new int[10];
            int bi = 0;
            foreach (JsonElement row in beiEl.EnumerateArray())
            {
                preMagic[bi] = RequiredInt(row, "preMagicEffectIndex");
                attackIdx[bi] = RequiredInt(row, "attackEffectIndex");
                bi++;
            }

            JsonElement posEl = RequiredArray(root, "enemyPositions");
            Require(posEl.GetArrayLength() == 25, "campaign-data.json enemyPositions must have 25 entries");
            int[] posX = new int[25];
            int[] posY = new int[25];
            int pi = 0;
            foreach (JsonElement cell in posEl.EnumerateArray())
            {
                posX[pi] = RequiredInt(cell, "x");
                posY[pi] = RequiredInt(cell, "y");
                pi++;
            }

            var objects = new Godot.Collections.Array<PalCampaignObject>();
            foreach (JsonElement obj in RequiredArray(root, "objects").EnumerateArray())
            {
                objects.Add(new PalCampaignObject
                {
                    ObjectId = RequiredInt(obj, "objectId"),
                    View = RequiredString(obj, "view"),
                    RawWords = RequiredIntArray(obj, "rawWords", expectedObjectWords),
                });
            }
            Require(objects.Count > 0, "campaign-data.json objects must not be empty");

            Require(root.TryGetProperty("words", out JsonElement wordsEl) && wordsEl.ValueKind == JsonValueKind.Object,
                "campaign-data.json missing words object");
            var wordsZhHans = new Godot.Collections.Dictionary<int, string>();
            foreach (JsonElement w in RequiredArray(wordsEl, "zhHans").EnumerateArray())
                wordsZhHans[RequiredInt(w, "id")] = RequiredString(w, "text");

            var wordsEn = new Godot.Collections.Dictionary<int, string>();
            foreach (JsonElement w in RequiredArray(wordsEl, "en").EnumerateArray())
                wordsEn[RequiredInt(w, "id")] = RequiredString(w, "text");

            var wordsDat = new Godot.Collections.Dictionary<int, string>();
            var wordsDatRawHex = new Godot.Collections.Dictionary<int, string>();
            foreach (JsonElement w in RequiredArray(wordsEl, "wordDat").EnumerateArray())
            {
                int id = RequiredInt(w, "id");
                wordsDat[id] = RequiredString(w, "text");
                wordsDatRawHex[id] = RequiredString(w, "rawHex");
            }

            var campaign = new PalCampaignData
            {
                FormatVersion = formatVersion,
                Profile = profile,
                ObjectVariant = objectVariant,
                SourceSha256 = sourceSha256,
                SourceFiles = sourceFiles.ToArray(),
                SourceHashes = sourceHashes.ToArray(),
                Roles = roles,
                LevelUpExp = levelUpExp,
                Stores = stores,
                Enemies = enemies,
                EnemyTeams = enemyTeams,
                Magics = magicsList,
                BattleFields = battleFields,
                BattleEffectPreMagicIndices = preMagic,
                BattleEffectAttackIndices = attackIdx,
                EnemyPosX = posX,
                EnemyPosY = posY,
                Objects = objects,
                WordsZhHans = wordsZhHans,
                WordsEn = wordsEn,
                WordsDat = wordsDat,
                WordsDatRawHex = wordsDatRawHex,
            };
            campaign.ValidateEnemyTeamObjectReferences();
            return campaign;
        }
    }

    private static void VerifyReadback(PalCampaignData expected, PalCampaignData actual)
    {
        Require(actual.FormatVersion == expected.FormatVersion
            && actual.Profile == expected.Profile
            && actual.ObjectVariant == expected.ObjectVariant
            && actual.SourceSha256 == expected.SourceSha256
            && actual.Roles.Count == expected.Roles.Count
            && actual.LevelUpExp.SequenceEqual(expected.LevelUpExp)
            && actual.Stores.Count == expected.Stores.Count
            && actual.Enemies.Count == expected.Enemies.Count
            && actual.EnemyTeams.Count == expected.EnemyTeams.Count
            && actual.Magics.Count == expected.Magics.Count
            && actual.BattleFields.Count == expected.BattleFields.Count
            && actual.BattleEffectPreMagicIndices.SequenceEqual(expected.BattleEffectPreMagicIndices)
            && actual.BattleEffectAttackIndices.SequenceEqual(expected.BattleEffectAttackIndices)
            && actual.EnemyPosX.SequenceEqual(expected.EnemyPosX)
            && actual.EnemyPosY.SequenceEqual(expected.EnemyPosY)
            && actual.Objects.Count == expected.Objects.Count
            && actual.WordsZhHans.Count == expected.WordsZhHans.Count
            && actual.WordsEn.Count == expected.WordsEn.Count
            && actual.WordsDat.Count == expected.WordsDat.Count,
            "native campaign data readback mismatch");
    }

    private static int RequiredInt(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out JsonElement prop) || prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out int value))
            throw new InvalidDataException($"missing or non-integer field '{name}'");
        return value;
    }

    private static string RequiredString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out JsonElement prop) || prop.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"missing or non-string field '{name}'");
        return prop.GetString()!;
    }

    private static JsonElement RequiredArray(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out JsonElement prop) || prop.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"missing or non-array field '{name}'");
        return prop;
    }

    private static int[] RequiredIntArray(JsonElement obj, string name, int expectedLength)
    {
        JsonElement arr = RequiredArray(obj, name);
        Require(arr.GetArrayLength() == expectedLength, $"field '{name}' must have {expectedLength} elements");
        int[] result = new int[expectedLength];
        int i = 0;
        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int value))
                throw new InvalidDataException($"field '{name}[{i}]' must be an integer");
            result[i++] = value;
        }
        return result;
    }

    private static void Recheck(string input, string output, string source, FileStream lease, string hash, string? temporary)
    {
        ValidatePaths(input, output);
        Require(PreparationPathSafety.MatchesStableRead(source, lease, hash), "campaign-data.json source changed during preparation");
        CheckOutput(output, temporary);
    }

    private static void ValidatePaths(string input, string output)
    {
        Require(IsInside(output, ProjectSettings.GlobalizePath("res://Assets")), "campaign data native output must be under project Assets");
        Require(!IsInside(input, output) && !IsInside(output, input), "campaign data input and output must not overlap in either direction");
        Require(!IsInside(input, ProjectSettings.GlobalizePath("res://")), "campaign data input must be outside src/Pal.Game");
        PreparationPathSafety.CheckNoReparse(input, allowMissing: true);
        Require(Directory.Exists(input), "campaign data input must be an existing directory");
        PreparationPathSafety.CheckTreeNoReparse(input);
        string[] entries = Directory.EnumerateFileSystemEntries(input).ToArray();
        Require(entries.Length == 1 && Path.GetFileName(entries[0]) == InputFile && File.Exists(entries[0]),
            "campaign data input must contain exactly campaign-data.json and no other entries");
        PreparationPathSafety.CheckNoReparse(output, allowMissing: true);
        Require(!File.Exists(output), "campaign data native output is an existing file");
    }

    private static void CheckOutput(string output, string? temporary)
    {
        if (!Directory.Exists(output)) return;
        PreparationPathSafety.CheckTreeNoReparse(output);
        Require(Directory.EnumerateFileSystemEntries(output).All(path => temporary is not null && path == temporary && File.Exists(path)),
            "campaign data native output must be new or empty; no overwrite or unexpected entries are supported");
    }

    private static void CreateOwnedDirectory(string path, List<string> created)
    {
        var missing = new Stack<string>();
        string? current = path;
        while (current is not null && !Directory.Exists(current))
        {
            missing.Push(current);
            current = Path.GetDirectoryName(current);
        }
        while (missing.Count > 0)
        {
            current = missing.Pop();
            PreparationPathSafety.CheckNoReparse(current, allowMissing: true);
            if (Directory.Exists(current)) continue;
            Directory.CreateDirectory(current);
            created.Add(current);
        }
    }

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsInside(string child, string parent)
    {
        child = Normalize(child); parent = Normalize(parent);
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string prefix = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
        return child.Equals(parent, comparison) || child.StartsWith(prefix, comparison);
    }

    private static void Require(bool condition, string diagnostic)
    {
        if (!condition) throw new InvalidDataException(diagnostic);
    }
}
