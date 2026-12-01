using System.Buffers.Binary;
using System.Text.Json;

namespace Pal.Extract;

internal static class DialogueImageExporter
{
    private const int MaximumImageBytes = 16 * 1024 * 1024;

    internal static void Export(string input, string destination)
    {
        using var archives = new DisposableArchives(MkfArchive.OpenRequired(input, ["RGM.MKF", "DATA.MKF"], maximumChunks: 4096));
        MkfArchive rgm = archives.Items[0];
        MkfArchive data = archives.Items[1];
        byte[] promptChunk = data.ReadChunk(12, MaximumImageBytes);
        int frameCount = SpriteDecoder.GetFrameCount(promptChunk);
        if (frameCount < 2) throw new InvalidDataException("DATA.MKF chunk 12 must contain prompt frames 0, 1, and 2.");
        IndexedImage defaultPrompt = SpriteDecoder.DecodeFrame(promptChunk, 0);
        IndexedImage firstPrompt = SpriteDecoder.DecodeFrame(promptChunk, 1);
        IndexedImage secondPrompt = SpriteDecoder.DecodeFrame(promptChunk, 2);

        var decodedPortraits = new List<(int ChunkIndex, string Id, IndexedImage Image)>();
        foreach (MkfArchive.ChunkData chunk in rgm.Chunks)
        {
            byte[] raw = rgm.ReadChunk(chunk.Index, MaximumImageBytes);
            if (raw.Length == 0) continue;
            IndexedImage portrait = ExportSupport.DecodeResource(rgm.Name, chunk.Index, () => SpriteDecoder.DecodeRle(raw));
            decodedPortraits.Add((chunk.Index, $"portrait-{chunk.Index:D3}", portrait));
        }
        if (decodedPortraits.Count == 0)
            throw new InvalidDataException("RGM.MKF contains no non-empty portrait chunks.");

        string images = Path.Combine(destination, "images");
        Directory.CreateDirectory(images);
        var portraitRecords = new List<PortraitRecord>(decodedPortraits.Count);
        foreach ((int chunkIndex, string id, IndexedImage portrait) in decodedPortraits)
        {
            WriteImage(images, id, portrait);
            portraitRecords.Add(new PortraitRecord(rgm.Name, chunkIndex, id + ".pimg"));
        }
        PortraitRecord primaryPortrait = portraitRecords.FirstOrDefault(p => p.sourceChunk == 59) ?? portraitRecords[0];
        WriteImage(images, "prompt-00", defaultPrompt);
        WriteImage(images, "prompt-01", firstPrompt);
        WriteImage(images, "prompt-02", secondPrompt);
        WriteJson(Path.Combine(images, "index.json"), new
        {
            formatVersion = 1,
            palette = "current-scene-palette",
            sources = new[]
            {
                new { file = rgm.Name, byteLength = rgm.ByteLength, sha256 = rgm.Sha256 },
                new { file = data.Name, byteLength = data.ByteLength, sha256 = data.Sha256 }
            },
            portrait = primaryPortrait,
            portraits = portraitRecords,
            prompt = new { sourceArchive = data.Name, sourceChunk = 12, frames = new[] { 0, 1, 2 } }
        });
    }

    private sealed record PortraitRecord(string sourceArchive, int sourceChunk, string file);

    private static void WriteImage(string directory, string id, IndexedImage image)
    {
        string path = Path.Combine(directory, id + ".pimg");
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write("PALIMG1\0"u8);
        Span<byte> dimensions = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(dimensions, image.Width);
        BinaryPrimitives.WriteInt32LittleEndian(dimensions[4..], image.Height);
        stream.Write(dimensions);
        for (int i = 0; i < image.Pixels.Length; i++)
        {
            stream.WriteByte(image.Pixels[i]);
            stream.WriteByte(image.Alpha[i]);
        }
    }

    private static void WriteJson(string path, object document)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, document, new JsonSerializerOptions { WriteIndented = true });
    }

    private sealed class DisposableArchives(List<MkfArchive> items) : IDisposable
    {
        internal List<MkfArchive> Items { get; } = items;
        public void Dispose() { foreach (MkfArchive archive in Items) archive.Dispose(); }
    }
}
