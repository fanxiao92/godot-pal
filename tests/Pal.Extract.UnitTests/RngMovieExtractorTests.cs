using Pal.Extract;
using Xunit;

namespace Pal.Extract.Tests;

public sealed class RngMovieExtractorTests
{
    private static byte[] BuildMkfBytes(params byte[][] chunks)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        int offset = (chunks.Length + 1) * 4;
        writer.Write(offset);
        foreach (byte[] chunk in chunks)
        {
            offset += chunk.Length;
            writer.Write(offset);
        }
        foreach (byte[] chunk in chunks)
            writer.Write(chunk);
        return stream.ToArray();
    }

    private static byte[] CompressYj2Literals(params byte[] payload)
    {
        var encoder = new Yj2TestData(payload.Length);
        foreach (byte b in payload)
            encoder.Literal(b);
        return encoder.End();
    }

    [Fact]
    public void UnpackMovie_unpacks_nested_mkf_and_yj2_into_raw_differential_frame_bytecodes()
    {
        byte[] frame0 = [0x06, 0x11, 0x22, 0x00]; // literal 2 pixels + end
        byte[] frame1 = [0x02, 0x0D, 0x33, 0x44, 0x13]; // skip 2 + RLE 2x(0x33,0x44) + end
        byte[] innerMkf = BuildMkfBytes(
            CompressYj2Literals(frame0),
            [], // empty sub-chunk stays empty byte array
            CompressYj2Literals(frame1));

        ExtractedRngMovie movie = RngMovieExtractor.UnpackMovie(innerMkf);

        Assert.Equal(3, movie.Frames.Count);
        Assert.Equal(frame0, movie.Frames[0]);
        Assert.Empty(movie.Frames[1]);
        Assert.Equal(frame1, movie.Frames[2]);
        Assert.Equal(frame0.Length + frame1.Length, movie.TotalBytecodeBytes);
    }

    [Fact]
    public void SerializeMovie_and_DeserializeMovie_roundtrip_exact_raw_bytecodes()
    {
        byte[][] frames =
        [
            [0x06, 0x01, 0x02, 0x00],
            [],
            [0x03, 0x04, 0x0B, 0x00, 0xAA, 0xBB, 0x13]
        ];
        var movie = new ExtractedRngMovie(frames);

        byte[] binary = RngMovieExtractor.SerializeMovie(movie);
        Assert.Equal([(byte)'P', (byte)'R', (byte)'N', (byte)'G'], binary[..4]);

        ExtractedRngMovie roundtripped = RngMovieExtractor.DeserializeMovie(binary);
        Assert.Equal(frames.Length, roundtripped.Frames.Count);
        for (int i = 0; i < frames.Length; i++)
            Assert.Equal(frames[i], roundtripped.Frames[i]);
    }

    [Fact]
    public void UnpackMovie_rejects_dos_yj1_subchunk_and_malformed_inner_mkf()
    {
        byte[] yj1Inner = BuildMkfBytes([(byte)'Y', (byte)'J', (byte)'_', (byte)'1', 0, 0, 0, 0]);
        var yj1Ex = Assert.Throws<InvalidDataException>(() => RngMovieExtractor.UnpackMovie(yj1Inner));
        Assert.Contains("YJ1", yj1Ex.Message);

        Assert.Throws<InvalidDataException>(() => RngMovieExtractor.UnpackMovie([1, 2]));
        Assert.Throws<InvalidDataException>(() => RngMovieExtractor.UnpackMovie([5, 0, 0, 0, 0, 0, 0, 0])); // unaligned
    }

    [Fact]
    public void CutsceneExporter_TryParseSelection_parses_all_none_default_and_explicit_lists()
    {
        Assert.True(CutsceneExporter.TryParseSelection("all", allowDefault: false, out CutsceneIdSelection all));
        Assert.Equal(CutsceneSelectionMode.All, all.Mode);

        Assert.True(CutsceneExporter.TryParseSelection("none", allowDefault: false, out CutsceneIdSelection none));
        Assert.Equal(CutsceneSelectionMode.None, none.Mode);

        Assert.True(CutsceneExporter.TryParseSelection("default", allowDefault: true, out CutsceneIdSelection def));
        Assert.Equal(CutsceneSelectionMode.Default, def.Mode);

        Assert.False(CutsceneExporter.TryParseSelection("default", allowDefault: false, out _));

        Assert.True(CutsceneExporter.TryParseSelection("71,73,571,572,635", allowDefault: true, out CutsceneIdSelection explicitIds));
        Assert.Equal(CutsceneSelectionMode.Explicit, explicitIds.Mode);
        Assert.Equal([71, 73, 571, 572, 635], explicitIds.ExplicitIds);

        Assert.False(CutsceneExporter.TryParseSelection("", allowDefault: true, out _));
        Assert.False(CutsceneExporter.TryParseSelection("1,1", allowDefault: true, out _));
        Assert.False(CutsceneExporter.TryParseSelection("-1", allowDefault: true, out _));
    }
}
