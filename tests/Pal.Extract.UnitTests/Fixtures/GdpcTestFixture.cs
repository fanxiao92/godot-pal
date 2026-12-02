using System.Text;

namespace Pal.Extract.Tests;

/// <summary>Pure in-memory synthetic GDPC writer shared by unit and CLI integration tests.</summary>
internal static class GdpcTestFixture
{
    public static MemoryStream BuildStream(
        uint formatVersion,
        IReadOnlyList<string> paths,
        uint packFlags = 0u,
        ulong entrySize = 64UL)
    {
        var ms = new MemoryStream();
        WriteToStream(ms, formatVersion, paths, packFlags, entrySize);
        ms.Position = 0;
        return ms;
    }

    public static void WriteToStream(
        Stream stream,
        uint formatVersion,
        IReadOnlyList<string> paths,
        uint packFlags = 0u,
        ulong entrySize = 64UL)
    {
        using var bw = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        bw.Write(Encoding.ASCII.GetBytes("GDPC"));
        bw.Write(formatVersion);
        bw.Write(4u); // major
        bw.Write(7u); // minor
        bw.Write(2u); // patch
        bw.Write(packFlags);
        bw.Write(0UL); // file_base
        long dirOffsetPos = 0;
        if (formatVersion >= 3u)
        {
            dirOffsetPos = stream.Position;
            bw.Write(0UL); // placeholder dir_offset
        }
        bw.Write(new byte[16 * 4]); // reserved[16]

        if (formatVersion >= 3u)
        {
            long dirOffset = stream.Position;
            stream.Position = dirOffsetPos;
            bw.Write((ulong)dirOffset);
            stream.Position = dirOffset;
        }

        bw.Write((uint)paths.Count);
        ulong runningOffset = 0;
        foreach (string path in paths)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(path);
            int paddedLen = (utf8.Length + 3) & ~3;
            bw.Write((uint)paddedLen);
            bw.Write(utf8);
            if (paddedLen > utf8.Length)
                bw.Write(new byte[paddedLen - utf8.Length]);
            bw.Write(runningOffset);
            bw.Write(entrySize);
            bw.Write(new byte[16]); // md5
            bw.Write(0u); // flags
            runningOffset += entrySize;
        }
    }
}
