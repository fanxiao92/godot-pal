using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Godot;
using Pal.Core;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using Pal.Core.Events;

namespace Pal.Game.Editor;

// Explicit offline package binding. Main never invokes this converter.
public partial class PrepareStoryPackage : Node
{
    private const int MaximumFileBytes = 16 * 1024 * 1024;
    private const long MaximumPackageBytes = 64 * 1024 * 1024;
    public override void _Ready()
    {
        try
        {
            string[] args = OS.GetCmdlineUserArgs();
            Require(args.Length == 4 && args[0] == "--story-input" && args[2] == "--story-output", "invalid story-package prepare arguments");
            var result = Prepare(args[1], args[3]);
            GD.Print("PAL_PREPARE_STORY_PACKAGE:" + result.StoryUri + ";" + result.VisualUri);
            GetTree().Quit(0);
        }
        catch (Exception error) { GD.PrintErr("Story package native import failed: " + error.Message); GetTree().Quit(1); }
    }

    public static (string StoryUri, string VisualUri) Prepare(string inputDirectory, string outputDirectory)
    {
        string input = Normalize(inputDirectory), output = Normalize(outputDirectory);
        string assets = Normalize(ProjectSettings.GlobalizePath("res://Assets"));
        Require(Inside(output, assets), "story output must be under project Assets");
        string relative = Path.GetRelativePath(assets, output);
        // Do not use LocalizePath: its project-prefix comparison is case-sensitive on Windows.
        output = Normalize(Path.Combine(assets, relative));
        string uri = "res://Assets" + (relative == "." ? "" : "/" + relative.Replace('\\', '/'));
        NativeExplorationProfile.ValidateUri(uri);
        var leases = new Dictionary<string, (FileStream Stream, string Hash)>(PathComparer);
        var ownedFiles = new Dictionary<string, string>(PathComparer);
        var ownedDirectories = new List<string>();
        var allowedFiles = new HashSet<string>(PathComparer);
        var allowedDirectories = new HashSet<string>(PathComparer);
        try
        {
            ValidatePaths(); CheckOutput();
            string[] inputs = Directory.EnumerateFiles(input, "*", SearchOption.AllDirectories).Take(1027).ToArray();
            Require(inputs.Length is >= 3 and <= 1026, "story input requires metadata, index and at most 1024 event files");
            long total = 0;
            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string path in inputs)
            {
                var lease = Lease(path);
                Require(lease.Length is > 0 and <= MaximumFileBytes, "story input file must contain 1..16777216 bytes: " + path);
                total += lease.Length;
                Require(total <= MaximumPackageBytes, "story input exceeds 67108864 bytes");
                byte[] bytes = new byte[checked((int)lease.Length)]; lease.ReadExactly(bytes); lease.Position = 0;
                try { texts.Add(Path.GetRelativePath(input, path).Replace('\\', '/'), new UTF8Encoding(false, true).GetString(bytes)); }
                catch (DecoderFallbackException error) { throw new InvalidDataException(path + ": invalid UTF-8", error); }
            }
            Require(texts.ContainsKey("story-package.json") && texts.ContainsKey("events/index.json"), "story input requires story-package.json and events/index.json");
            using var metadata = JsonDocument.Parse(texts["story-package.json"]);
            PalStoryProfile story;
            PalBattleVisualProfile visual;
            try { (story, visual) = ReadMetadata(metadata.RootElement); }
            catch (InvalidDataException error)
            { throw new InvalidDataException(Path.Combine(input, "story-package.json") + ": " + error.Message, error); }
            using var index = JsonDocument.Parse(texts["events/index.json"]);
            var eventTexts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in index.RootElement.GetProperty("files").EnumerateArray())
            {
                string? id = file.GetString();
                Require(id is not null && Regex.IsMatch(id, @"^[A-Za-z_][A-Za-z0-9_-]*\z", RegexOptions.CultureInvariant), "invalid event file identifier");
                Require(texts.TryGetValue("events/" + id + ".json", out string? text), "missing complete event file: " + id);
                Require(eventTexts.TryAdd(id!, text!), "duplicate event file identifier");
            }
            Require(eventTexts.Count is > 0 and <= 1024 && texts.Count == eventTexts.Count + 2, "story input must contain exactly metadata and complete events");
            _ = TriggerEventCollection.Parse(texts["events/index.json"], eventTexts);
            story.EventsIndex = uri + "/Events/index.json";
            string[] storySeeds = new[] { story.StaticResources + "/Scenes/Scene.tscn", story.StaticProfile, story.BattleContentUri,
                story.DialogueDirectory + "/Font.tres", story.DialogueDirectory + "/Language.zh-Hans.tres", story.DialogueDirectory + "/Language.en.tres",
                story.DialogueDirectory + "/Prompt-00.tres", story.DialogueDirectory + "/Prompt-01.tres", story.DialogueDirectory + "/Prompt-02.tres" }.Concat(story.Portraits.Values).Concat(story.ItemBitmaps.Values).ToArray();
            string[] visualSeeds = visual.Players.SelectMany(player => new[] { player.PlayerSpriteUri }
                    .Concat(player.AttackEffectSpriteUri != "" ? new[] { player.AttackEffectSpriteUri } : Array.Empty<string>()))
                .Concat(new[] { visual.PaletteUri })
                .Concat(visual.NumberSpriteUri != "" ? new[] { visual.NumberSpriteUri } : Array.Empty<string>())
                .Concat(visual.EffectSpriteUri != "" ? new[] { visual.EffectSpriteUri } : Array.Empty<string>())
                .Concat(visual.FireEffectSpriteUris.Values)
                .Concat(visual.SummonSpriteUris.Values)
                .Concat(visual.Teams.SelectMany(t => new[] { t.BackgroundUri }.Concat(t.EnemySlots.Select(slot => slot.EnemySpriteUri).Where(uri => uri != "")))).ToArray();
            foreach (string root in new[] { story.StaticResources, story.DialogueDirectory })
            {
                string path = DataPath(root, directory: true);
                Require(!Inside(output, path) && !Inside(path, output), "story output and prepared dependency directories must not overlap");
            }
            foreach (string seed in storySeeds.Concat(visualSeeds)) _ = DataPath(seed, directory: false);
            var storyGraph = NativeContentDependencies.ContentDependencies(storySeeds);
            var visualGraph = NativeContentDependencies.ContentDependencies(visualSeeds);
            foreach (string resource in storyGraph.Concat(visualGraph).Distinct(StringComparer.Ordinal))
            {
                string path = DataPath(resource, directory: false);
                Require(!Inside(path, output) && !Inside(output, path), "story output and prepared dependencies must not overlap");
                Lease(path);
            }
            foreach (string resource in storyGraph) story.ResourceSha256.Add(resource, leases[Normalize(ProjectSettings.GlobalizePath(resource))].Hash);
            foreach (string resource in visualGraph) visual.ResourceSha256.Add(resource, leases[Normalize(ProjectSettings.GlobalizePath(resource))].Hash);
            Recheck();
            CreateDirectory(output);
            string stage = Path.Combine(output, ".story-package-" + Guid.NewGuid().ToString("N"));
            Require(!Directory.Exists(stage) && !File.Exists(stage), "story staging collision");
            CreateDirectory(stage); CreateDirectory(Path.Combine(stage, "Events"));
            foreach (string name in eventTexts.Keys.Select(x => x + ".json").Prepend("index.json"))
            {
                string source = Path.Combine(input, "events", name), target = Path.Combine(stage, "Events", name);
                var lease = leases[Normalize(source)];
                using (var stream = new FileStream(target, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None))
                { lease.Stream.Position = 0; lease.Stream.CopyTo(stream); lease.Stream.Position = 0; }
                RecordFile(target, lease.Hash);
                story.ResourceSha256.Add(uri + "/Events/" + name, lease.Hash);
            }
            Recheck();
            string events = Path.Combine(output, "Events");
            Directory.Move(Path.Combine(stage, "Events"), events); // no overwrite; not a multi-file transaction
            allowedDirectories.Remove(Path.Combine(stage, "Events")); allowedDirectories.Add(events);
            ownedDirectories.Remove(Path.Combine(stage, "Events")); ownedDirectories.Add(events);
            foreach (string old in ownedFiles.Keys.Where(p => Inside(p, Path.Combine(stage, "Events"))).ToArray())
            {
                string target = Path.Combine(events, Path.GetFileName(old));
                string hash = ownedFiles[old]; ownedFiles.Remove(old); allowedFiles.Remove(old); RecordFile(target, hash);
            }
            string storyTemporary = Path.Combine(stage, "Story.tres"), visualTemporary = Path.Combine(stage, "Visual.tres");
            Save(story, storyTemporary); Save(visual, visualTemporary);
            Recheck();
            string stageUri = uri + "/" + Path.GetFileName(stage);
            var checkedStory = NativeStoryProfile.Load(stageUri + "/Story.tres");
            _ = NativeBattleVisualProfile.Load(stageUri + "/Visual.tres", checkedStory);
            Recheck();
            Publish(visualTemporary, Path.Combine(output, "Visual.tres"));
            Recheck();
            // Story is the completion entry. No success marker is emitted until final validation succeeds.
            Publish(storyTemporary, Path.Combine(output, "Story.tres"));
            Recheck();
            var finalStory = NativeStoryProfile.Load(uri + "/Story.tres");
            _ = NativeBattleVisualProfile.Load(uri + "/Visual.tres", finalStory);
            Recheck();
            Directory.Delete(stage, false); allowedDirectories.Remove(stage); ownedDirectories.Remove(stage);
            return (uri + "/Story.tres", uri + "/Visual.tres");

            FileStream Lease(string path)
            {
                path = Normalize(path);
                if (leases.TryGetValue(path, out var existing)) return existing.Stream;
                FileStream stream = PreparationPathSafety.OpenStableRead(path);
                try { leases.Add(path, (stream, PreparationPathSafety.Sha256(stream))); return stream; }
                catch { stream.Dispose(); throw; }
            }
            void ValidatePaths()
            {
                Require(!Inside(input, output) && !Inside(output, input), "story input/output must not overlap in either direction");
                Require(!Inside(input, ProjectSettings.GlobalizePath("res://")), "story input must be outside src/Pal.Game");
                PreparationPathSafety.CheckNoReparse(input, allowMissing: true);
                Require(Directory.Exists(input), "story input must be an existing directory");
                PreparationPathSafety.CheckTreeNoReparse(input);
                Require(Directory.EnumerateDirectories(input, "*", SearchOption.AllDirectories).All(p => Normalize(p) == Normalize(Path.Combine(input, "events"))),
                    "story input permits only the events directory");
                PreparationPathSafety.CheckNoReparse(output, allowMissing: true);
                Require(!File.Exists(output), "story output is an existing file");
            }
            void CheckOutput()
            {
                if (!Directory.Exists(output)) return;
                PreparationPathSafety.CheckTreeNoReparse(output);
                Require(Directory.EnumerateFileSystemEntries(output, "*", SearchOption.AllDirectories)
                    .All(p => allowedFiles.Contains(p) || allowedDirectories.Contains(p)), "story output must be new or empty; unexpected entries are never overwritten");
            }
            void Recheck()
            {
                ValidatePaths(); CheckOutput();
                foreach (var file in ownedFiles)
                {
                    using var current = PreparationPathSafety.OpenStableRead(file.Key);
                    Require(PreparationPathSafety.Sha256(current) == file.Value, "owned story output changed during preparation");
                }
                Require(Directory.EnumerateFiles(input, "*", SearchOption.AllDirectories).Select(Normalize).ToHashSet(PathComparer).SetEquals(inputs.Select(Normalize)), "story input file set changed");
                foreach (var pair in leases) Require(PreparationPathSafety.MatchesStableRead(pair.Key, pair.Value.Stream, pair.Value.Hash), "story source changed during preparation: " + pair.Key);
                Require(NativeContentDependencies.ContentDependencies(storySeeds).SetEquals(storyGraph)
                    && NativeContentDependencies.ContentDependencies(visualSeeds).SetEquals(visualGraph), "native dependency graph changed");
            }
            void CreateDirectory(string path)
            {
                var missing = new Stack<string>();
                for (string? p = path; p is not null && !Directory.Exists(p); p = Path.GetDirectoryName(p)) missing.Push(p);
                while (missing.TryPop(out string? p))
                {
                    PreparationPathSafety.CheckNoReparse(p, allowMissing: true);
                    if (Directory.Exists(p)) continue;
                    Directory.CreateDirectory(p); ownedDirectories.Add(p);
                    if (p != output && Inside(p, output)) allowedDirectories.Add(p);
                }
            }
            void RecordFile(string path, string hash) { ownedFiles.Add(path, hash); allowedFiles.Add(path); }
            void Save(Resource resource, string path)
            {
                Recheck(); Require(!File.Exists(path), "story temporary collision");
                string resourceUri = uri + "/" + Path.GetRelativePath(output, path).Replace('\\', '/');
                Require(ResourceSaver.Save(resource, resourceUri) == Error.Ok, "could not save typed story resource");
                using var file = PreparationPathSafety.OpenStableRead(path); RecordFile(path, PreparationPathSafety.Sha256(file));
            }
            void Publish(string source, string target)
            {
                Recheck(); File.Move(source, target, false);
                string hash = ownedFiles[source]; ownedFiles.Remove(source); allowedFiles.Remove(source); RecordFile(target, hash);
            }
        }
        catch
        {
            foreach (var lease in leases.Values) lease.Stream.Dispose(); leases.Clear();
            // Never recursively delete output or staging. Changed/replaced files and third-party entries survive.
            foreach (var file in ownedFiles)
                try
                {
                    PreparationPathSafety.CheckNoReparse(file.Key, allowMissing: true);
                    using (var current = PreparationPathSafety.OpenStableRead(file.Key))
                        if (PreparationPathSafety.Sha256(current) != file.Value) continue;
                    File.Delete(file.Key);
                }
                catch { }
            for (int i = ownedDirectories.Count - 1; i >= 0; i--)
                try { PreparationPathSafety.CheckNoReparse(ownedDirectories[i], allowMissing: true); Directory.Delete(ownedDirectories[i], false); } catch { }
            throw;
        }
        finally { foreach (var lease in leases.Values) lease.Stream.Dispose(); }
    }

    private static (PalStoryProfile Story, PalBattleVisualProfile Visual) ReadMetadata(JsonElement root)
    {
        PropertiesWithOptional(root, new[] { "itemBitmaps", "battleProjection" }, "formatVersion", "sourceIdentity", "staticResources", "staticProfile", "bundleSha256", "entryFileId", "entryId", "ownerId", "entryAddress", "battleContentUri", "dialogueDirectory", "portraits", "visual");
        Require(Int(root, "formatVersion") == 1, "story package formatVersion must be 1");
        var story = new PalStoryProfile { FormatVersion = 1, SourceIdentity = Text(root, "sourceIdentity"), StaticResources = Text(root, "staticResources"),
            StaticProfile = Text(root, "staticProfile"), BundleSha256 = Text(root, "bundleSha256"), EntryFileId = Text(root, "entryFileId"), EntryId = Text(root, "entryId"),
            OwnerId = Int(root, "ownerId"), EntryAddress = Int(root, "entryAddress"), BattleContentUri = Text(root, "battleContentUri"), DialogueDirectory = Text(root, "dialogueDirectory") };
        Require(root.GetProperty("portraits").ValueKind == JsonValueKind.Array, "portraits must be an array");
        // #235: optional projection receipt expectation. The nested object is closed to exactly
        // receiptSha256/receiptByteLength; a half declaration or malformed identity is rejected
        // here, never silently treated as an unprojected legacy story. The receipt bytes stay
        // offline: the strict story load compares this pair with the checked native source.
        if (root.TryGetProperty("battleProjection", out JsonElement battleProjectionElement))
        {
            try
            {
                Properties(battleProjectionElement, "receiptSha256", "receiptByteLength");
                string receiptSha256 = Text(battleProjectionElement, "receiptSha256");
                Require(receiptSha256.Length == 64 && receiptSha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'),
                    "battleProjection.receiptSha256 must be 64 lowercase hexadecimal characters");
                var lengthElement = battleProjectionElement.GetProperty("receiptByteLength");
                long receiptByteLength = 0;
                Require(lengthElement.ValueKind == JsonValueKind.Number && lengthElement.TryGetInt64(out receiptByteLength) && receiptByteLength > 0,
                    "battleProjection.receiptByteLength must be a positive Int64");
                story.BattleProjectionReceiptSha256 = receiptSha256;
                story.BattleProjectionReceiptByteLength = receiptByteLength;
            }
            catch (InvalidDataException error)
            { throw new InvalidDataException("battleProjection: " + error.Message, error); }
        }
        foreach (var portrait in root.GetProperty("portraits").EnumerateArray())
        {
            Properties(portrait, "id", "uri"); int id = Int(portrait, "id");
            Require(id is > 0 and <= ushort.MaxValue && !story.Portraits.ContainsKey(id), "invalid or duplicate portrait ID");
            story.Portraits.Add(id, Text(portrait, "uri"));
        }
        // #218: the optional BALL item-bitmap bindings (object WORD -> prepared sprite URI).
        // NativeStoryProfile requires them to cover exactly the use-menu bindings with a
        // nonzero bitmap word, so stories without an item context simply omit the key.
        if (root.TryGetProperty("itemBitmaps", out JsonElement itemBitmapsElement))
        {
            Require(itemBitmapsElement.ValueKind == JsonValueKind.Array, "itemBitmaps must be an array");
            foreach (var bitmap in itemBitmapsElement.EnumerateArray())
            {
                Properties(bitmap, "objectId", "uri"); int id = Int(bitmap, "objectId");
                Require(id is > 0 and <= ushort.MaxValue && !story.ItemBitmaps.ContainsKey(id),
                    "invalid or duplicate item bitmap object ID");
                story.ItemBitmaps.Add(id, Text(bitmap, "uri"));
            }
        }
        var v = root.GetProperty("visual");
        PropertiesWithOptional(v,
            new[] { "numberSpriteUri", "effectSpriteUri", "fireEffects", "summonSprites", "magicVisuals" },
            "players", "paletteUri", "teams");
        var visual = new PalBattleVisualProfile { FormatVersion = 2, SourceIdentity = story.SourceIdentity,
            PaletteUri = Text(v, "paletteUri") };
        if (v.TryGetProperty("numberSpriteUri", out _)) visual.NumberSpriteUri = Text(v, "numberSpriteUri");
        if (v.TryGetProperty("effectSpriteUri", out _)) visual.EffectSpriteUri = Text(v, "effectSpriteUri");
        if (v.TryGetProperty("fireEffects", out JsonElement fireEffectsElement))
        {
            Require(fireEffectsElement.ValueKind == JsonValueKind.Array, "visual.fireEffects must be an array");
            foreach (var entry in fireEffectsElement.EnumerateArray())
            {
                Properties(entry, "effectId", "uri");
                int effectId = Word(entry, "effectId");
                Require(!visual.FireEffectSpriteUris.ContainsKey(effectId), "duplicate visual.fireEffects effectId: " + effectId);
                visual.FireEffectSpriteUris.Add(effectId, Text(entry, "uri"));
            }
        }
        if (v.TryGetProperty("summonSprites", out JsonElement summonSpritesElement))
        {
            Require(summonSpritesElement.ValueKind == JsonValueKind.Array, "visual.summonSprites must be an array");
            foreach (var entry in summonSpritesElement.EnumerateArray())
            {
                Properties(entry, "chunkIndex", "uri");
                int chunkIndex = Word(entry, "chunkIndex", 10);
                Require(!visual.SummonSpriteUris.ContainsKey(chunkIndex), "duplicate visual.summonSprites chunkIndex: " + chunkIndex);
                visual.SummonSpriteUris.Add(chunkIndex, Text(entry, "uri"));
            }
        }
        if (v.TryGetProperty("magicVisuals", out JsonElement magicVisualsElement))
        {
            Require(magicVisualsElement.ValueKind == JsonValueKind.Array, "visual.magicVisuals must be an array");
            var visuals = new List<PalBattleMagicVisual>();
            var seenIds = new HashSet<int>();
            foreach (var entry in magicVisualsElement.EnumerateArray())
            {
                PropertiesWithOptional(entry, new[] { "followUpEffectObjectId" },
                    "magicObjectId", "magicNumber", "type", "effect", "xOffset", "yOffset", "layerOffset",
                    "summonEffect", "speed", "keepEffect", "fireDelay", "effectTimes", "shake", "wave", "soundId");
                int objId = Word(entry, "magicObjectId");
                Require(seenIds.Add(objId), "duplicate visual.magicVisuals magicObjectId: " + objId);
                visuals.Add(new PalBattleMagicVisual
                {
                    MagicObjectId = objId,
                    MagicNumber = Word(entry, "magicNumber"),
                    MagicType = Word(entry, "type"),
                    Effect = Word(entry, "effect"),
                    XOffset = Short(entry, "xOffset"),
                    YOffset = Short(entry, "yOffset"),
                    LayerOffset = Short(entry, "layerOffset"),
                    SummonEffect = Word(entry, "summonEffect"),
                    Speed = Short(entry, "speed"),
                    KeepEffect = Word(entry, "keepEffect"),
                    FireDelay = Word(entry, "fireDelay"),
                    EffectTimes = Short(entry, "effectTimes"),
                    Shake = Word(entry, "shake"),
                    Wave = Word(entry, "wave"),
                    SoundId = Short(entry, "soundId"),
                    FollowUpEffectObjectId = entry.TryGetProperty("followUpEffectObjectId", out _)
                        ? Word(entry, "followUpEffectObjectId") : -1,
                });
            }
            visual.MagicVisuals = visuals.ToArray();
        }
        // Typed per-role bindings in party order; the legacy scalar player declaration is
        // rejected here (missing/unknown field), never folded or reinterpreted at runtime.
        var playersElement = v.GetProperty("players");
        Require(playersElement.ValueKind == JsonValueKind.Array && playersElement.GetArrayLength() is >= 1 and <= 3,
            "players requires one to three per-role bindings (party order)");
        visual.Players = playersElement.EnumerateArray().Select((player, playerOrdinal) =>
        {
            try
            {
                PropertiesWithOptional(player, new[] { "attackEffectSpriteUri", "attackEffectIndex", "preMagicEffectIndex" }, "roleId", "playerSpriteUri", "playerPosition");
                var binding = new PalBattleVisualPlayer { RoleId = Word(player, "roleId"),
                    PlayerSpriteUri = Text(player, "playerSpriteUri"), PlayerPosition = Position(player, "playerPosition") };
                if (player.TryGetProperty("attackEffectSpriteUri", out _)) binding.AttackEffectSpriteUri = Text(player, "attackEffectSpriteUri");
                if (player.TryGetProperty("attackEffectIndex", out _)) binding.AttackEffectIndex = Word(player, "attackEffectIndex");
                if (player.TryGetProperty("preMagicEffectIndex", out _)) binding.PreMagicEffectIndex = Word(player, "preMagicEffectIndex");
                Require((binding.AttackEffectSpriteUri != "") == player.TryGetProperty("attackEffectIndex", out _),
                    "attack effect fields must be paired");
                return binding;
            }
            catch (InvalidDataException error)
            { throw new InvalidDataException("players[" + playerOrdinal + "]: " + error.Message, error); }
        }).ToArray();
        Require(v.GetProperty("teams").ValueKind == JsonValueKind.Array, "teams must be an array");
        visual.Teams = v.GetProperty("teams").EnumerateArray().Select((t, teamOrdinal) =>
        {
            try
            {
                Properties(t, "teamId", "backgroundUri", "enemies");
                var enemies = t.GetProperty("enemies");
                Require(enemies.ValueKind == JsonValueKind.Array && enemies.GetArrayLength() is >= 1 and <= 5,
                    "enemies requires one to five enemy slots");
                return new PalBattleVisualTeam
                {
                    TeamId = Int(t, "teamId"), BackgroundUri = Text(t, "backgroundUri"),
                    EnemySlots = enemies.EnumerateArray().Select((enemy, slotOrdinal) =>
                    {
                        try
                        {
                            // #141: per-slot presentation is an all-or-none group. An empty entry
                            // declares only targetId/enemyPosition and binds the numeric empty
                            // runtime slot at strict load; a loaded slot still requires all six.
                            PropertiesWithOptional(enemy,
                                new[] { "enemySpriteUri", "idleFrames", "idleAnimSpeed", "magicFrames", "attackFrames", "actWaitFrames" },
                                "targetId", "enemyPosition");
                            bool presentation = enemy.TryGetProperty("enemySpriteUri", out _);
                            Require(presentation == enemy.TryGetProperty("idleFrames", out _)
                                && presentation == enemy.TryGetProperty("idleAnimSpeed", out _)
                                && presentation == enemy.TryGetProperty("magicFrames", out _)
                                && presentation == enemy.TryGetProperty("attackFrames", out _)
                                && presentation == enemy.TryGetProperty("actWaitFrames", out _),
                                "enemy presentation fields must be declared together");
                            var binding = new PalBattleVisualEnemySlot
                            {
                                TargetId = Int(enemy, "targetId"), EnemyPosition = Position(enemy, "enemyPosition")
                            };
                            if (presentation)
                            {
                                binding.EnemySpriteUri = Text(enemy, "enemySpriteUri");
                                binding.IdleFrames = Word(enemy, "idleFrames", 1);
                                binding.IdleAnimSpeed = Word(enemy, "idleAnimSpeed");
                                binding.MagicFrames = Word(enemy, "magicFrames");
                                binding.AttackFrames = Word(enemy, "attackFrames");
                                binding.ActWaitFrames = Word(enemy, "actWaitFrames");
                            }
                            return binding;
                        }
                        catch (InvalidDataException error)
                        { throw new InvalidDataException("enemies[" + slotOrdinal + "]: " + error.Message, error); }
                    }).ToArray()
                };
            }
            catch (InvalidDataException error)
            { throw new InvalidDataException("visual.teams[" + teamOrdinal + "]: " + error.Message, error); }
        }).ToArray();
        return (story, visual);
    }
    private static void Properties(JsonElement value, params string[] expected) => PropertiesWithOptional(value, Array.Empty<string>(), expected);
    private static void PropertiesWithOptional(JsonElement value, string[] optional, params string[] expected)
    {
        Require(value.ValueKind == JsonValueKind.Object, "metadata must contain objects");
        var actual = value.EnumerateObject().Select(p => p.Name).ToArray();
        Require(actual.Distinct(StringComparer.Ordinal).Count() == actual.Length
            && expected.All(actual.Contains) && actual.All(name => expected.Contains(name) || optional.Contains(name)),
            "metadata has missing, duplicate or unknown fields; missing: " + string.Join(",", expected.Except(actual))
            + "; unknown: " + string.Join(",", actual.Except(expected.Concat(optional)))
            + "; duplicate: " + string.Join(",", actual.GroupBy(name => name, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key)));
    }
    private static string Text(JsonElement value, string key)
    {
        JsonElement field = value.GetProperty(key);
        Require(field.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(field.GetString()), key + " requires a nonempty string");
        return field.GetString()!;
    }
    private static int Int(JsonElement value, string key)
    {
        var field = value.GetProperty(key);
        Require(field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out _), key + " requires an integer type");
        return field.GetInt32();
    }
    private static int Word(JsonElement value, string key, int minimum = 0)
    {
        int number = Int(value, key);
        Require(number >= minimum && number <= ushort.MaxValue, key + " requires WORD in " + minimum + "..65535");
        return number;
    }
    private static int Short(JsonElement value, string key)
    {
        int number = Int(value, key);
        Require(number >= short.MinValue && number <= short.MaxValue, key + " requires SHORT in -32768..32767");
        return number;
    }
    private static Vector2I Position(JsonElement value, string key)
    {
        var field = value.GetProperty(key);
        Require(field.ValueKind == JsonValueKind.Array && field.GetArrayLength() == 2, key + " requires two SHORT coordinates");
        Require(field[0].ValueKind == JsonValueKind.Number, key + " requires SHORT x");
        Require(field[0].TryGetInt32(out int x) && x is >= short.MinValue and <= short.MaxValue, key + " requires SHORT x");
        Require(field[1].ValueKind == JsonValueKind.Number, key + " requires SHORT y");
        Require(field[1].TryGetInt32(out int y) && y is >= short.MinValue and <= short.MaxValue, key + " requires SHORT y");
        return new(x, y);
    }
    private static string DataPath(string uri, bool directory)
    {
        NativeExplorationProfile.ValidateUri(uri);
        string path = Normalize(ProjectSettings.GlobalizePath(uri));
        Require(Inside(path, ProjectSettings.GlobalizePath("res://")), "native dependency must remain inside project");
        PreparationPathSafety.CheckNoReparse(path);
        Require(directory ? Directory.Exists(path) : File.Exists(path), "missing prepared native dependency: " + uri);
        return path;
    }
    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static bool Inside(string child, string parent)
    {
        child = Normalize(child); parent = Normalize(parent);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return child.Equals(parent, comparison) || child.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar, comparison);
    }
    private static void Require(bool condition, string diagnostic) { if (!condition) throw new InvalidDataException(diagnostic); }
}
