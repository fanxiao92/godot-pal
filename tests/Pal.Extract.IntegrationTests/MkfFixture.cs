namespace Pal.Extract.Tests;

internal static class MkfFixture
{
    internal static (byte[] Bytes, string Error) InvalidArchive(string scenario) => scenario switch
    {
        "empty" => ([], "header"),
        "short-header" => ([1, 2, 3], "header"),
        "zero-table" => ([0, 0, 0, 0], "offset table"),
        "misaligned" => ([9, 0, 0, 0, 12, 0, 0, 0, 1, 2, 3, 4], "aligned"),
        "short-table" => ([16, 0, 0, 0, 12, 0, 0, 0, 1, 2, 3, 4], "offset table"),
        "decreasing" => ([12, 0, 0, 0, 8, 0, 0, 0, 16, 0, 0, 0, 1, 2, 3, 4], "chunk 0"),
        "past-end" => ([8, 0, 0, 0, 13, 0, 0, 0, 1, 2, 3, 4], "chunk 0"),
        "max-offset" => ([8, 0, 0, 0, 255, 255, 255, 255, 1, 2, 3, 4], "chunk 0"),
        "trailing-byte" => ([8, 0, 0, 0, 11, 0, 0, 0, 1, 2, 3, 4], "final offset"),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
    };

    internal static void Write(string input, string name, params byte[][] chunks)
    {
        using var writer = new BinaryWriter(File.Create(Path.Combine(input, name)));
        int offset = (chunks.Length + 1) * 4;
        writer.Write(offset);
        foreach (var chunk in chunks) { offset += chunk.Length; writer.Write(offset); }
        foreach (var chunk in chunks) writer.Write(chunk);
    }
}
