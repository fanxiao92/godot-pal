using System.Buffers.Binary;
using Pal.Extract;
using Xunit;

namespace Pal.Extract.IntegrationTests;

public sealed class WorldQueryToolTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "pal-world-query-tests-" + Guid.NewGuid().ToString("N"));

    public WorldQueryToolTests()
    {
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, recursive: true);
    }

    [Fact]
    public void Query_scene_scene_graph_script_and_corpus_audit_work_on_synthetic_mkf()
    {
        WriteSyntheticArchives(tempDir, invalidLevelUpMagic: false);

        using var sceneOut = new StringWriter();
        using var sceneErr = new StringWriter();
        int sceneExit = WorldQueryTool.Run(["--input", tempDir, "--scene", "1", "--scene-graph", "1..1", "--script", "1", "--count", "4"], sceneOut, sceneErr);
        Assert.Equal(0, sceneExit);
        string sceneText = sceneOut.ToString();
        Assert.Contains("=== Scene 1 (map=3,", sceneText);
        Assert.Contains("Obj 1: (160,112)", sceneText);
        Assert.Contains("startBattle", sceneText);
        Assert.Contains("Scene   1 (map=  3", sceneText);
        Assert.Contains("=== Script 1..4 ===", sceneText);

        using var auditOut = new StringWriter();
        using var auditErr = new StringWriter();
        int auditExit = WorldQueryTool.Run(["--input", tempDir, "--corpus-audit"], auditOut, auditErr);
        Assert.Equal(0, auditExit);
        string auditText = auditOut.ToString();
        Assert.Contains("setParty duplicate-role entries (1): [L0002(2)=[5,6,5]]", auditText);
        Assert.Contains("setStateRange reversed entries (1): [L0003(3)=[10..5]]", auditText);
        Assert.Contains("invalid role/level-up magic bindings (0): []", auditText);
    }

    [Fact]
    public void Corpus_audit_fails_closed_when_level_up_magic_points_outside_magic_table()
    {
        WriteSyntheticArchives(tempDir, invalidLevelUpMagic: true);

        using var auditOut = new StringWriter();
        using var auditErr = new StringWriter();
        int auditExit = WorldQueryTool.Run(["--input", tempDir, "--corpus-audit"], auditOut, auditErr);
        Assert.Equal(1, auditExit);
        Assert.Contains("invalid role/level-up magic bindings (1)", auditOut.ToString());
    }

    private static void WriteSyntheticArchives(string dir, bool invalidLevelUpMagic)
    {
        // SSS.MKF: chunk 0 = EventObject (1 record = 32B), chunk 1 = Scene (1 record = 8B),
        // chunk 2 = Object (4 records = 56B), chunk 3 = empty, chunk 4 = Script (5 instructions = 40B)
        byte[] eventObjs = new byte[32];
        BinaryPrimitives.WriteUInt16LittleEndian(eventObjs.AsSpan(2, 2), 160);  // X
        BinaryPrimitives.WriteUInt16LittleEndian(eventObjs.AsSpan(4, 2), 112);  // Y
        BinaryPrimitives.WriteUInt16LittleEndian(eventObjs.AsSpan(8, 2), 1);    // TriggerScript = 1
        BinaryPrimitives.WriteInt16LittleEndian(eventObjs.AsSpan(12, 2), 1);    // State = 1
        BinaryPrimitives.WriteUInt16LittleEndian(eventObjs.AsSpan(14, 2), 1);   // TriggerMode = 1

        byte[] scenes = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(scenes.AsSpan(0, 2), 3);       // mapNum = 3
        BinaryPrimitives.WriteUInt16LittleEndian(scenes.AsSpan(6, 2), 0);       // eventObjectIndex = 0

        byte[] objects = new byte[4 * 14];
        // Object 2 -> MagicId = 0 (valid); Object 3 -> MagicId = 99 (out of range)
        BinaryPrimitives.WriteUInt16LittleEndian(objects.AsSpan(2 * 14, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(objects.AsSpan(3 * 14, 2), 99);

        byte[] script = new byte[5 * 8];
        // 0: end
        // 1: startBattle (0x0007) team=12
        WriteInst(script, 1, 0x0007, 12, 0, 0);
        // 2: setParty (0x0075) [5, 6, 5] (duplicate role)
        WriteInst(script, 2, 0x0075, 5, 6, 5);
        // 3: setStateRange (0x009A) [10, 5, 0] (reversed range)
        WriteInst(script, 3, 0x009A, 10, 5, 0);
        // 4: end (0x0000)
        WriteInst(script, 4, 0x0000, 0, 0, 0);

        File.WriteAllBytes(Path.Combine(dir, "SSS.MKF"), BuildMkf([eventObjs, scenes, objects, [], script]));

        // DATA.MKF: chunks 0..6 (Store, Enemy, EnemyTeam, PlayerRoles, Magic, BattleField, LevelUpMagic)
        byte[] playerRoles = new byte[900];
        // Role 0 initial magic slot 0 = object 2
        BinaryPrimitives.WriteUInt16LittleEndian(playerRoles.AsSpan(192 * 2, 2), 2);
        byte[] magics = new byte[32]; // 1 magic record (MagicId 0)
        byte[] levelUpMagics = new byte[20];
        BinaryPrimitives.WriteUInt16LittleEndian(levelUpMagics.AsSpan(0, 2), 5); // role 0 lv 5
        BinaryPrimitives.WriteUInt16LittleEndian(levelUpMagics.AsSpan(2, 2), (ushort)(invalidLevelUpMagic ? 3 : 2));

        File.WriteAllBytes(Path.Combine(dir, "DATA.MKF"), BuildMkf([[], [], [], playerRoles, magics, [], levelUpMagics]));
    }

    private static void WriteInst(byte[] buf, int index, ushort op, ushort p1, ushort p2, ushort p3)
    {
        int off = index * 8;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off, 2), op);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off + 2, 2), p1);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off + 4, 2), p2);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off + 6, 2), p3);
    }

    private static byte[] BuildMkf(byte[][] chunks)
    {
        int tableBytes = (chunks.Length + 1) * 4;
        int totalBytes = tableBytes + chunks.Sum(c => c.Length);
        byte[] mkf = new byte[totalBytes];
        int offset = tableBytes;
        for (int i = 0; i < chunks.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(mkf.AsSpan(i * 4, 4), offset);
            chunks[i].CopyTo(mkf, offset);
            offset += chunks[i].Length;
        }
        BinaryPrimitives.WriteInt32LittleEndian(mkf.AsSpan(chunks.Length * 4, 4), offset);
        return mkf;
    }
}
