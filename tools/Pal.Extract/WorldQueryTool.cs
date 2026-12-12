using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json.Nodes;
using Pal.Core.Exploration;
using CoreSceneObject = Pal.Core.Exploration.SceneObject;
using CoreSceneSprite = Pal.Core.Exploration.SceneSprite;

namespace Pal.Extract;

/// <summary>
/// Pure-.NET read-only world/script/map/corpus inspector (no Godot process, no disk writes).
/// Powers `./pal.ps1 inspect` so E2E scenario authoring and triage never contend on the engine lock.
/// </summary>
public static class WorldQueryTool
{
    private const int MaxChunkBytes = 64 * 1024 * 1024;
    private const int ObjectRecordBytes = 14; // 7 WORDs in WIN95 SSS.MKF chunk 2
    private const int EnemyRecordBytes = 70;
    private const int EnemyTeamRecordBytes = 10;
    private const int MagicRecordBytes = 32;
    private const int LevelUpMagicRowBytes = 20; // 5 roles x (level, magicObjId)
    private const int PlayerRolesBytes = 900; // 450 WORDs

    private static readonly string[] InterestingTagOps =
    [
        "changeScene", "enterScene", "startBattle", "showBuyMenu",
        "setParty", "addItem", "removeItem", "addMagic", "setState", "setStateRange"
    ];

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args.Contains("--help", StringComparer.Ordinal))
        {
            PrintUsage(stdout);
            return 0;
        }

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            string token = args[i];
            if (token is "--include-dialog" or "--interact" or "--corpus-audit")
            {
                flags.Add(token);
                continue;
            }
            if (!token.StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
            {
                stderr.WriteLine($"Invalid argument '{token}'.");
                PrintUsage(stderr);
                return 1;
            }
            options[token] = args[++i];
        }

        if (!options.TryGetValue("--input", out string? inputDir) || string.IsNullOrWhiteSpace(inputDir))
        {
            stderr.WriteLine("Missing required --input <raw-mkf-dir>.");
            return 1;
        }

        bool hasAction = options.ContainsKey("--scene")
            || options.ContainsKey("--scene-graph")
            || options.ContainsKey("--script")
            || options.ContainsKey("--walk-check")
            || options.ContainsKey("--team")
            || options.ContainsKey("--magic")
            || flags.Contains("--corpus-audit");

        if (!hasAction)
        {
            stderr.WriteLine("Specify at least one query: --scene, --scene-graph, --script, --walk-check, --team, --magic, or --corpus-audit.");
            return 1;
        }

        bool needData = options.ContainsKey("--team") || options.ContainsKey("--magic") || flags.Contains("--corpus-audit");
        bool needMap = options.ContainsKey("--walk-check");
        var required = new List<string> { "SSS.MKF" };
        if (needData) required.Add("DATA.MKF");
        if (needMap) required.Add("MAP.MKF");

        var archives = MkfArchive.OpenRequired(inputDir, required.ToArray(), 65536);
        try
        {
            var byName = archives.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
            var sss = byName["SSS.MKF"];
            byte[] eventObjects = sss.ReadChunk(0, MaxChunkBytes);
            byte[] scenes = sss.ReadChunk(1, MaxChunkBytes);
            byte[] objects = sss.ReadChunk(2, MaxChunkBytes);
            byte[] script = sss.ReadChunk(4, MaxChunkBytes);

            if (options.TryGetValue("--scene", out string? sceneText))
            {
                int sceneId = ParsePositiveInt("--scene", sceneText);
                DumpScene(sceneId, scenes, eventObjects, script, stdout);
            }

            if (options.TryGetValue("--scene-graph", out string? rangeText))
            {
                var (fromScene, toScene) = ParseRange("--scene-graph", rangeText);
                DumpSceneGraph(fromScene, toScene, scenes, eventObjects, script, stdout);
            }

            if (options.TryGetValue("--script", out string? scriptText))
            {
                int entry = ParsePositiveInt("--script", scriptText);
                int count = options.TryGetValue("--count", out string? countText) ? ParsePositiveInt("--count", countText) : 40;
                DumpScript(entry, count, flags.Contains("--include-dialog"), script, stdout);
            }

            if (options.TryGetValue("--walk-check", out string? walkSceneText))
            {
                int sceneId = ParsePositiveInt("--walk-check", walkSceneText);
                if (!options.TryGetValue("--from", out string? fromText) || !options.TryGetValue("--to", out string? toText))
                    throw new InvalidDataException("--walk-check requires --from \"x,y\" and --to \"x,y\".");
                var from = ParsePoint("--from", fromText);
                var to = ParsePoint("--to", toText);
                RunWalkCheck(sceneId, from, to, flags.Contains("--interact"), scenes, eventObjects, byName["MAP.MKF"], stdout);
            }

            if (options.TryGetValue("--team", out string? teamText))
            {
                int teamId = ParseNonNegativeInt("--team", teamText);
                DumpTeam(teamId, objects, byName["DATA.MKF"], stdout);
            }

            if (options.TryGetValue("--magic", out string? magicText))
            {
                int magicObjId = ParsePositiveInt("--magic", magicText);
                DumpMagic(magicObjId, objects, script, byName["DATA.MKF"], stdout);
            }

            if (flags.Contains("--corpus-audit"))
            {
                bool passed = RunCorpusAudit(objects, script, byName["DATA.MKF"], stdout);
                if (!passed) return 1;
            }

            return 0;
        }
        finally
        {
            foreach (var archive in archives) archive.Dispose();
        }
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine(
            "Usage: Pal.Extract query-world --input <raw-mkf-dir> " +
            "[--scene <id>] [--scene-graph <from..to>] [--script <entry> [--count N] [--include-dialog]] " +
            "[--walk-check <sceneId> --from x,y --to x,y [--interact]] [--team <id>] [--magic <objId>] [--corpus-audit]");
    }

    private static void DumpScene(int sceneId, byte[] scenes, byte[] eventObjects, byte[] script, TextWriter stdout)
    {
        var (mapNum, onEnter, onTeleport, startObj, endObj) = ReadSceneSlice(sceneId, scenes, eventObjects);
        stdout.WriteLine($"=== Scene {sceneId} (map={mapNum}, onEnter={onEnter}, onTel={onTeleport}, objs=[{startObj + 1}..{endObj}], count={endObj - startObj}) ===");
        if (onEnter > 0)
        {
            var tags = ScanScriptTags(onEnter, script, 60);
            stdout.WriteLine($"  onEnter({onEnter}): {(tags.Count > 0 ? string.Join(", ", tags) : "(no major tags)")}");
        }
        for (int oid = startObj + 1; oid <= endObj; oid++)
        {
            var o = ReadEventObject(eventObjects, oid);
            if (o.TriggerEntry == 0 && o.State == 0 && o.SpriteNumber == 0 && o.AutoEntry == 0) continue;
            var tags = o.TriggerEntry > 0 ? ScanScriptTags(o.TriggerEntry, script, 60) : [];
            string tagSuffix = tags.Count > 0 ? " | " + string.Join(", ", tags.Take(6)) : "";
            stdout.WriteLine($"  Obj {oid}: ({o.X},{o.Y}) state={o.State} mode={o.TriggerMode} spr={o.SpriteNumber} trig={o.TriggerEntry} auto={o.AutoEntry}{tagSuffix}");
        }
    }

    private static void DumpSceneGraph(int fromScene, int toScene, byte[] scenes, byte[] eventObjects, byte[] script, TextWriter stdout)
    {
        int totalScenes = scenes.Length / 8;
        for (int sid = Math.Max(1, fromScene); sid <= Math.Min(totalScenes, toScene); sid++)
        {
            var (mapNum, onEnter, _, startObj, endObj) = ReadSceneSlice(sid, scenes, eventObjects);
            var scenesTo = new SortedSet<string>(StringComparer.Ordinal);
            var battles = new List<string>();
            var shops = new List<string>();
            var partyChanges = new List<string>();

            void Collect(string prefix, int entry)
            {
                if (entry <= 0) return;
                foreach (string tag in ScanScriptTags(entry, script, 120))
                {
                    if (tag.StartsWith("changeScene", StringComparison.Ordinal)) scenesTo.Add(tag);
                    else if (tag.StartsWith("startBattle", StringComparison.Ordinal)) battles.Add($"{prefix}:{tag}");
                    else if (tag.StartsWith("showBuyMenu", StringComparison.Ordinal)) shops.Add($"{prefix}:{tag}");
                    else if (tag.StartsWith("setParty", StringComparison.Ordinal)) partyChanges.Add($"{prefix}:{tag}");
                }
            }

            Collect("onEnter", onEnter);
            for (int oid = startObj + 1; oid <= endObj; oid++)
            {
                var o = ReadEventObject(eventObjects, oid);
                if (o.TriggerEntry == 0 || o.TriggerEntry >= 41000) continue;
                Collect($"Obj{oid}", o.TriggerEntry);
            }

            stdout.WriteLine(
                $"Scene {sid,3} (map={mapNum,3}, objs={endObj - startObj,3}): " +
                $"to=[{string.Join(", ", scenesTo)}] | battles=[{string.Join(", ", battles)}] | " +
                $"shops=[{string.Join(", ", shops)}] | party=[{string.Join(", ", partyChanges)}]");
        }
    }

    private static void DumpScript(int startEntry, int count, bool includeDialog, byte[] script, TextWriter stdout)
    {
        int total = script.Length / 8;
        if (startEntry >= total) throw new InvalidDataException($"Script entry {startEntry} is outside SSS.MKF chunk 4 ({total} instructions).");
        int end = Math.Min(total, startEntry + count);
        stdout.WriteLine($"=== Script {startEntry}..{end - 1} ===");
        for (int i = startEntry; i < end; i++)
        {
            var cmd = DecodeAt(script, i, total);
            string op = cmd["op"]?.GetValue<string>() ?? "";
            if (!includeDialog && (op is "showDialog" or "setDialog")) continue;
            stdout.WriteLine($"  {i}: {op} {cmd.ToJsonString()}");
        }
    }

    private static void RunWalkCheck(
        int sceneId,
        (int X, int Y) from,
        (int X, int Y) to,
        bool checkInteract,
        byte[] scenes,
        byte[] eventObjects,
        MkfArchive mapArchive,
        TextWriter stdout)
    {
        var (mapNum, _, _, startObj, endObj) = ReadSceneSlice(sceneId, scenes, eventObjects);
        byte[] rawMap = Yj2Decoder.Decode(mapArchive.ReadChunk(mapNum, 8 * 1024 * 1024), 65536);
        if (rawMap.Length != 65536)
            throw new InvalidDataException($"MAP.MKF chunk {mapNum} decoded to {rawMap.Length} bytes (expected 65536).");

        var cells = new uint[16384];
        for (int i = 0; i < cells.Length; i++)
            cells[i] = BinaryPrimitives.ReadUInt32LittleEndian(rawMap.AsSpan(i * 4));

        var sceneObjects = new List<CoreSceneObject>(endObj - startObj);
        for (int oid = startObj + 1; oid <= endObj; oid++)
            sceneObjects.Add(ReadEventObject(eventObjects, oid));

        var rules = new StaticSceneRules(new SceneMap(mapNum, cells), sceneObjects);
        bool fromBlk = rules.IsBlocked(from.X, from.Y);
        bool toBlk = rules.IsBlocked(to.X, to.Y);
        stdout.WriteLine($"=== WalkCheck Scene {sceneId} (Map {mapNum}): ({from.X},{from.Y})[blk={fromBlk}] -> ({to.X},{to.Y})[blk={toBlk}] ===");

        // Isometric 16x8 BFS using Pal.Core StaticSceneRules.IsBlocked
        var queue = new Queue<(int X, int Y)>();
        var parent = new Dictionary<(int X, int Y), (int X, int Y)> { [from] = from };
        queue.Enqueue(from);
        (int Dx, int Dy)[] dirs = [(-16, 8), (-16, -8), (16, -8), (16, 8)];
        bool found = false;
        var reached = from;

        while (queue.Count > 0 && parent.Count < 16384)
        {
            var cur = queue.Dequeue();
            if (Math.Abs(cur.X - to.X) <= 16 && Math.Abs(cur.Y - to.Y) <= 8)
            {
                found = true;
                reached = cur;
                break;
            }
            foreach (var (dx, dy) in dirs)
            {
                (int X, int Y) nxt = (cur.X + dx, cur.Y + dy);
                if (parent.ContainsKey(nxt) || rules.IsBlocked(nxt.X, nxt.Y)) continue;
                parent[nxt] = cur;
                queue.Enqueue(nxt);
            }
        }

        stdout.WriteLine($"  reachable={found} visited={parent.Count} reached=({reached.X},{reached.Y})");
        if (found)
        {
            var path = new List<(int X, int Y)>();
            var cur = reached;
            while (cur != from) { path.Add(cur); cur = parent[cur]; }
            path.Add(from);
            path.Reverse();
            for (int i = 0; i < path.Count; i++)
            {
                if (i % 8 == 0 || i == path.Count - 1)
                    stdout.WriteLine($"  step {i}: ({path[i].X},{path[i].Y})");
            }
        }

        if (checkInteract)
        {
            var dummySprite = new CoreSceneSprite(1, [new SceneFrame(0, 16, 24)]);
            string[] dirNames = ["0:SW", "1:NW", "2:NE", "3:SE"];
            var hits = new List<string>();
            for (int sy = to.Y - 48; sy <= to.Y + 48; sy += 8)
            {
                for (int sx = to.X - 48; sx <= to.X + 48; sx += 16)
                {
                    if (rules.IsBlocked(sx, sy)) continue;
                    for (int dir = 0; dir < 4; dir++)
                    {
                        var match = rules.FindSearchTarget(new StaticLeader((short)sx, (short)sy, dir, 0, 0, 3, dummySprite));
                        if (match is null) continue;
                        var obj = sceneObjects.First(o => o.Id == match.ObjectId);
                        if (Math.Abs(obj.X - to.X) <= 16 && Math.Abs(obj.Y - to.Y) <= 16)
                            hits.Add($"stand=({sx},{sy}) dir={dirNames[dir]} -> Obj {match.ObjectId} (sample={match.SampleIndex})");
                    }
                }
            }
            stdout.WriteLine($"  interactHits ({hits.Count}):");
            foreach (string hit in hits.Take(12)) stdout.WriteLine($"    {hit}");
        }
    }

    private static void DumpTeam(int teamId, byte[] objects, MkfArchive dataArchive, TextWriter stdout)
    {
        byte[] teams = dataArchive.ReadChunk(DataTables.EnemyTeam.Chunk, MaxChunkBytes);
        byte[] enemies = dataArchive.ReadChunk(DataTables.Enemy.Chunk, MaxChunkBytes);
        int teamCount = teams.Length / EnemyTeamRecordBytes;
        if (teamId >= teamCount) throw new InvalidDataException($"Team {teamId} out of range (count={teamCount}).");
        int offset = teamId * EnemyTeamRecordBytes;
        var ids = Enumerable.Range(0, 5).Select(i => ReadU16(teams, offset + i * 2)).ToArray();
        stdout.WriteLine($"=== Team {teamId} (objectIds=[{string.Join(", ", ids)}]) ===");
        foreach (ushort oid in ids)
        {
            if (oid is 0 or 0xFFFF) continue;
            if (oid * ObjectRecordBytes + ObjectRecordBytes > objects.Length)
            {
                stdout.WriteLine($"  obj={oid} (out of range)");
                continue;
            }
            ushort enemyId = ReadU16(objects, oid * ObjectRecordBytes);
            int eo = enemyId * EnemyRecordBytes;
            if (eo + EnemyRecordBytes > enemies.Length)
            {
                stdout.WriteLine($"  obj={oid} enemyId={enemyId} (out of range)");
                continue;
            }
            ushort hp = ReadU16(enemies, eo + 11 * 2);
            ushort exp = ReadU16(enemies, eo + 12 * 2);
            ushort cash = ReadU16(enemies, eo + 13 * 2);
            ushort lv = ReadU16(enemies, eo + 14 * 2);
            ushort atk = ReadU16(enemies, eo + 21 * 2);
            ushort def = ReadU16(enemies, eo + 23 * 2);
            ushort physRes = ReadU16(enemies, eo + 32 * 2);
            ushort dual = ReadU16(enemies, eo + 33 * 2);
            stdout.WriteLine($"  obj={oid} enemyId={enemyId} hp={hp} lv={lv} atk={atk} def={def} exp={exp} cash={cash} dual={dual} physRes={physRes}");
        }
    }

    private static void DumpMagic(int magicObjId, byte[] objects, byte[] script, MkfArchive dataArchive, TextWriter stdout)
    {
        if (magicObjId * ObjectRecordBytes + ObjectRecordBytes > objects.Length)
            throw new InvalidDataException($"Object {magicObjId} out of range.");
        int oo = magicObjId * ObjectRecordBytes;
        ushort magicId = ReadU16(objects, oo);
        ushort succScript = ReadU16(objects, oo + 4);
        ushort useScript = ReadU16(objects, oo + 10);
        ushort flags = ReadU16(objects, oo + 12);

        byte[] magics = dataArchive.ReadChunk(DataTables.Magic.Chunk, MaxChunkBytes);
        int mo = magicId * MagicRecordBytes;
        if (mo + MagicRecordBytes > magics.Length)
            throw new InvalidDataException($"Magic {magicId} (from object {magicObjId}) out of range.");

        ushort type = ReadU16(magics, mo + 2);
        ushort costMp = ReadU16(magics, mo + 12 * 2);
        ushort rawDmg = ReadU16(magics, mo + 13 * 2);
        short signedDmg = unchecked((short)rawDmg);
        ushort elem = ReadU16(magics, mo + 14 * 2);
        stdout.WriteLine($"=== Magic Obj {magicObjId} (magicId={magicId}, type={type}, costMp={costMp}, baseDamage={rawDmg} [signed={signedDmg}], elem={elem}, succ={succScript}, use={useScript}, flags=0x{flags:X4}) ===");

        // Report learners from InitialRoles and LevelUpMagic
        byte[] roles = dataArchive.ReadChunk(DataTables.PlayerRoles.Chunk, MaxChunkBytes);
        byte[] lum = dataArchive.ReadChunk(DataTables.LevelUpMagic.Chunk, MaxChunkBytes);
        var learners = new List<string>();
        if (roles.Length >= PlayerRolesBytes)
        {
            for (int r = 0; r < 6; r++)
            {
                for (int slot = 0; slot < 32; slot++)
                {
                    if (ReadU16(roles, (192 + slot * 6 + r) * 2) == magicObjId)
                        learners.Add($"role{r}:initial[{slot}]");
                }
                if (ReadU16(roles, (390 + r) * 2) == magicObjId)
                    learners.Add($"role{r}:coop");
            }
        }
        int rows = lum.Length / LevelUpMagicRowBytes;
        for (int row = 0; row < rows; row++)
        {
            for (int r = 0; r < 5; r++)
            {
                ushort lv = ReadU16(lum, row * LevelUpMagicRowBytes + r * 4);
                ushort mid = ReadU16(lum, row * LevelUpMagicRowBytes + r * 4 + 2);
                if (mid == magicObjId) learners.Add($"role{r}:lv{lv}");
            }
        }
        stdout.WriteLine($"  learners=[{string.Join(", ", learners)}]");
        if (succScript > 0) DumpScript(succScript, 6, includeDialog: false, script, stdout);
    }

    private static bool RunCorpusAudit(byte[] objects, byte[] script, MkfArchive dataArchive, TextWriter stdout)
    {
        int totalInstructions = script.Length / 8;
        var dupSetParty = new List<string>();
        var reversedStateRange = new List<string>();

        for (int i = 0; i < totalInstructions; i++)
        {
            int off = i * 8;
            ushort opcode = ReadU16(script, off);
            ushort p1 = ReadU16(script, off + 2);
            ushort p2 = ReadU16(script, off + 4);
            ushort p3 = ReadU16(script, off + 6);

            if (opcode == 0x0075)
            {
                int[] nonZero = new[] { (int)p1, p2, p3 }.Where(r => r != 0).ToArray();
                if (nonZero.Length != nonZero.Distinct().Count())
                    dupSetParty.Add($"L{i:X4}({i})=[{p1},{p2},{p3}]");
            }
            else if (opcode == 0x009A && p2 < p1)
            {
                reversedStateRange.Add($"L{i:X4}({i})=[{p1}..{p2}]");
            }
        }

        byte[] roles = dataArchive.ReadChunk(DataTables.PlayerRoles.Chunk, MaxChunkBytes);
        byte[] lum = dataArchive.ReadChunk(DataTables.LevelUpMagic.Chunk, MaxChunkBytes);
        byte[] magics = dataArchive.ReadChunk(DataTables.Magic.Chunk, MaxChunkBytes);
        int objCount = objects.Length / ObjectRecordBytes;
        int magicCount = magics.Length / MagicRecordBytes;

        var referencedMagicObjects = new SortedSet<int>();
        if (roles.Length >= PlayerRolesBytes)
        {
            for (int r = 0; r < 6; r++)
            {
                for (int slot = 0; slot < 32; slot++)
                {
                    ushort id = ReadU16(roles, (192 + slot * 6 + r) * 2);
                    if (id != 0) referencedMagicObjects.Add(id);
                }
                ushort coop = ReadU16(roles, (390 + r) * 2);
                if (coop != 0) referencedMagicObjects.Add(coop);
            }
        }
        int lumRows = lum.Length / LevelUpMagicRowBytes;
        for (int row = 0; row < lumRows; row++)
        {
            for (int r = 0; r < 5; r++)
            {
                ushort id = ReadU16(lum, row * LevelUpMagicRowBytes + r * 4 + 2);
                if (id != 0) referencedMagicObjects.Add(id);
            }
        }

        var invalidMagicBindings = new List<string>();
        foreach (int oid in referencedMagicObjects)
        {
            if (oid >= objCount)
            {
                invalidMagicBindings.Add($"obj={oid} (out of object table {objCount})");
                continue;
            }
            ushort magicId = ReadU16(objects, oid * ObjectRecordBytes);
            if (magicId >= magicCount)
                invalidMagicBindings.Add($"obj={oid} -> magicId={magicId} (out of magic table {magicCount})");
        }

        stdout.WriteLine($"=== Corpus Audit (instructions={totalInstructions}, roleMagicObjects={referencedMagicObjects.Count}) ===");
        stdout.WriteLine($"  setParty duplicate-role entries ({dupSetParty.Count}): [{string.Join(", ", dupSetParty)}]");
        stdout.WriteLine($"  setStateRange reversed entries ({reversedStateRange.Count}): [{string.Join(", ", reversedStateRange)}]");
        stdout.WriteLine($"  invalid role/level-up magic bindings ({invalidMagicBindings.Count}): [{string.Join(", ", invalidMagicBindings)}]");
        return invalidMagicBindings.Count == 0;
    }

    private static (ushort MapNum, ushort OnEnter, ushort OnTeleport, int StartObj, int EndObj) ReadSceneSlice(
        int sceneId, byte[] scenes, byte[] eventObjects)
    {
        int sceneCount = scenes.Length / 8;
        if (sceneId < 1 || sceneId > sceneCount)
            throw new InvalidDataException($"Scene {sceneId} out of range (1..{sceneCount}).");
        int off = (sceneId - 1) * 8;
        ushort mapNum = ReadU16(scenes, off);
        ushort onEnter = ReadU16(scenes, off + 2);
        ushort onTel = ReadU16(scenes, off + 4);
        int startObj = ReadU16(scenes, off + 6);
        int totalObjs = eventObjects.Length / 32;
        int endObj = sceneId < sceneCount ? ReadU16(scenes, sceneId * 8 + 6) : totalObjs;
        endObj = Math.Clamp(endObj, startObj, totalObjs);
        return (mapNum, onEnter, onTel, startObj, endObj);
    }

    private static CoreSceneObject ReadEventObject(byte[] eventObjects, int oneBasedId)
    {
        int off = (oneBasedId - 1) * 32;
        return new CoreSceneObject(
            Id: (ushort)oneBasedId,
            X: ReadU16(eventObjects, off + 2),
            Y: ReadU16(eventObjects, off + 4),
            State: ReadI16(eventObjects, off + 12),
            VanishTime: ReadI16(eventObjects, off),
            Layer: ReadI16(eventObjects, off + 6),
            SpriteNumber: ReadU16(eventObjects, off + 16),
            SpriteFrames: ReadU16(eventObjects, off + 18),
            Direction: ReadU16(eventObjects, off + 20),
            CurrentFrame: ReadU16(eventObjects, off + 22))
        {
            TriggerEntry = ReadU16(eventObjects, off + 8),
            AutoEntry = ReadU16(eventObjects, off + 10),
            TriggerMode = ReadU16(eventObjects, off + 14)
        };
    }

    private static List<string> ScanScriptTags(int startEntry, byte[] script, int maxSteps)
    {
        int total = script.Length / 8;
        var tags = new List<string>();
        var visited = new HashSet<int>();
        int idx = startEntry;
        for (int step = 0; step < maxSteps && idx > 0 && idx < total && visited.Add(idx); step++)
        {
            var cmd = DecodeAt(script, idx, total);
            string op = cmd["op"]?.GetValue<string>() ?? "";
            if (InterestingTagOps.Contains(op, StringComparer.Ordinal))
            {
                var ops = cmd["source"]?["operands"]?.ToJsonString() ?? "[]";
                tags.Add($"{op}{ops}");
            }
            if (op is "end" or "return" or "halt") break;
            string? next = cmd["next"]?.GetValue<string>();
            if (string.IsNullOrEmpty(next)) break;
            idx = next.StartsWith('L') && int.TryParse(next[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int parsed)
                ? parsed
                : idx + 1;
        }
        return tags;
    }

    private static JsonObject DecodeAt(byte[] script, int index, int total)
    {
        int off = index * 8;
        return OpcodeRegistry.DecodeCommand(index, total,
            ReadU16(script, off), ReadU16(script, off + 2), ReadU16(script, off + 4), ReadU16(script, off + 6));
    }

    private static ushort ReadU16(byte[] data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
    private static short ReadI16(byte[] data, int offset) => BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset, 2));

    private static int ParsePositiveInt(string name, string text)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) || v <= 0)
            throw new InvalidDataException($"{name} expects a positive integer (got '{text}').");
        return v;
    }

    private static int ParseNonNegativeInt(string name, string text)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) || v < 0)
            throw new InvalidDataException($"{name} expects a non-negative integer (got '{text}').");
        return v;
    }

    private static (int From, int To) ParseRange(string name, string text)
    {
        string[] parts = text.Split("..", StringSplitOptions.TrimEntries);
        if (parts.Length == 1)
        {
            int single = ParsePositiveInt(name, parts[0]);
            return (single, single);
        }
        if (parts.Length != 2) throw new InvalidDataException($"{name} expects '<from>..<to>' (got '{text}').");
        int a = ParsePositiveInt(name, parts[0]);
        int b = ParsePositiveInt(name, parts[1]);
        if (b < a) throw new InvalidDataException($"{name} range end must be >= start (got '{text}').");
        return (a, b);
    }

    private static (int X, int Y) ParsePoint(string name, string text)
    {
        string[] parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y))
            throw new InvalidDataException($"{name} expects 'x,y' (got '{text}').");
        return (x, y);
    }
}
