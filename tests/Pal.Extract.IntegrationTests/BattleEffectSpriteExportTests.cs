using System.Buffers.Binary;
using System.Text.Json;
using Pal.Extract;
using Xunit;

namespace Pal.Extract.IntegrationTests;

public sealed class BattleEffectSpriteExportTests
{
    private static byte[] BuildUncompressedSprite(int frameCount)
    {
        int tableWords = frameCount + 1;
        int headerBytes = tableWords * 2;
        const int frameBytes = 6;
        byte[] buffer = new byte[headerBytes + frameCount * frameBytes];
        for (int i = 0; i < frameCount; i++)
        {
            int byteOffset = headerBytes + i * frameBytes;
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(i * 2), (ushort)(byteOffset / 2));
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(byteOffset), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(byteOffset + 2), 1);
            buffer[byteOffset + 4] = 1;
            buffer[byteOffset + 5] = (byte)((i % 250) + 1);
        }
        return buffer;
    }

    private static byte[] BuildMkf(byte[][] chunks)
    {
        int tableBytes = (chunks.Length + 1) * 4;
        byte[] mkf = new byte[tableBytes + chunks.Sum(c => c.Length)];
        int offset = tableBytes;
        for (int i = 0; i < chunks.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(mkf.AsSpan(i * 4), offset);
            chunks[i].CopyTo(mkf, offset);
            offset += chunks[i].Length;
        }
        BinaryPrimitives.WriteInt32LittleEndian(mkf.AsSpan(chunks.Length * 4), offset);
        return mkf;
    }

    [Fact]
    public void Export_effect_archive_extracts_only_data_mkf_chunk_10()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"pal-effect-test-{Guid.NewGuid():N}");
        string inputDir = Path.Combine(tempRoot, "in");
        string outputDir = Path.Combine(tempRoot, "out");
        try
        {
            Directory.CreateDirectory(inputDir);
            var chunks = new byte[12][];
            for (int i = 0; i < chunks.Length; i++)
                chunks[i] = [0xDE, 0xAD, 0xBE, 0xEF];
            chunks[10] = BuildUncompressedSprite(25);
            File.WriteAllBytes(Path.Combine(inputDir, "data.mkf"), BuildMkf(chunks));

            byte[] patChunk = new byte[1536];
            for (int i = 0; i < 256; i++)
            {
                patChunk[i * 3] = (byte)(i & 0x3F);
                patChunk[i * 3 + 1] = (byte)((i >> 1) & 0x3F);
                patChunk[i * 3 + 2] = (byte)((i >> 2) & 0x3F);
            }
            File.WriteAllBytes(Path.Combine(inputDir, "pat.mkf"), BuildMkf([patChunk]));

            BattleImageExporter.Export(inputDir, outputDir, "effect");

            Assert.True(File.Exists(Path.Combine(outputDir, "index.json")));
            Assert.True(File.Exists(Path.Combine(outputDir, "sprites", "10.json")));
            Assert.True(File.Exists(Path.Combine(outputDir, "sprites", "10", "0.png")));
            Assert.True(File.Exists(Path.Combine(outputDir, "sprites", "10", "15.png")));
            Assert.True(File.Exists(Path.Combine(outputDir, "sprites", "10", "24.png")));
            Assert.False(File.Exists(Path.Combine(outputDir, "sprites", "0.json")));

            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(outputDir, "index.json")));
            Assert.Equal("effect", doc.RootElement.GetProperty("parameters").GetProperty("archive").GetString());
            Assert.Equal(1, doc.RootElement.GetProperty("totals").GetProperty("chunks").GetInt32());
            Assert.Equal(25, doc.RootElement.GetProperty("totals").GetProperty("frames").GetInt32());
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }
}
