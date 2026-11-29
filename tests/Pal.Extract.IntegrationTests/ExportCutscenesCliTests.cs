using System.Text.Json.Nodes;
using Xunit;

namespace Pal.Extract.Tests;

public sealed class ExportCutscenesCliTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"pal-cutscenes-cli-{Guid.NewGuid():N}");
    private readonly string input;
    private readonly string output;

    public ExportCutscenesCliTests()
    {
        input = Path.Combine(root, "input");
        output = Path.Combine(root, "output");
        Directory.CreateDirectory(input);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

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

    private static byte[] CompressFbpScreen(byte baseIndex)
    {
        var encoder = new Yj2TestData(320 * 200);
        for (int y = 0; y < 200; y++)
        {
            encoder.Literal((byte)(y + baseIndex));
            encoder.Match(67, 1).Match(67, 1).Match(67, 1).Match(67, 1).Match(51, 1);
        }
        return encoder.End();
    }

    // Minimal valid 1-frame MGO sprite (2x1: opaque index 11, transparent 1).
    private static byte[] CompressSingleFrameMgo(byte pixelIndex)
    {
        byte[] rawSprite = [2, 0, 6, 0, 2, 0, 1, 0, 1, pixelIndex, 0x81, 0];
        return CompressYj2Literals(rawSprite);
    }

    [Fact]
    public async Task Export_cutscenes_exports_rng_raw_bytecodes_fbp_indexed_bitmaps_and_mgo_sprites_with_manifest()
    {
        byte[] frame0 = [0x06, 0x10, 0x20, 0x00];
        byte[] frame1 = [0x02, 0x06, 0x30, 0x40, 0x13];
        byte[] rngMovie0 = BuildMkfBytes(CompressYj2Literals(frame0), CompressYj2Literals(frame1));
        MkfFixture.Write(input, "rng.mkf", rngMovie0, []);

        MkfFixture.Write(input, "fbp.mkf", CompressFbpScreen(5), [], CompressFbpScreen(20));

        // Build synthetic mgo.mkf with 636 chunks so default IDs 0x47 (71), 0x49 (73), 571, 572, 0x27b (635) exist.
        byte[][] mgoChunks = new byte[636][];
        for (int i = 0; i < mgoChunks.Length; i++) mgoChunks[i] = [];
        mgoChunks[0x47] = CompressSingleFrameMgo(71);
        mgoChunks[0x49] = CompressSingleFrameMgo(73);
        mgoChunks[571] = CompressSingleFrameMgo(11);
        mgoChunks[572] = CompressSingleFrameMgo(12);
        mgoChunks[0x27b] = CompressSingleFrameMgo(35);
        MkfFixture.Write(input, "mgo.mkf", mgoChunks);

        var result = await CliProcess.Run(
            root,
            "export-cutscenes",
            "--input", input,
            "--output", output,
            "--rng-ids", "all",
            "--fbp-ids", "all",
            "--mgo-ids", "default");

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);

        string manifestPath = Path.Combine(output, "cutscene-manifest.json");
        Assert.True(File.Exists(manifestPath));
        JsonObject manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        Assert.Equal(1, manifest["formatVersion"]!.GetValue<int>());
        Assert.Equal("export-cutscenes", manifest["command"]!.GetValue<string>());

        JsonObject summary = manifest["summary"]!.AsObject();
        Assert.Equal(1, summary["rngExported"]!.GetValue<int>());
        Assert.Equal(1, summary["rngEmpty"]!.GetValue<int>());
        Assert.Equal(2, summary["totalRngFrames"]!.GetValue<int>());
        Assert.Equal(2, summary["fbpExported"]!.GetValue<int>());
        Assert.Equal(1, summary["fbpEmpty"]!.GetValue<int>());
        Assert.Equal(5, summary["mgoExported"]!.GetValue<int>());
        Assert.Equal(0, summary["mgoEmpty"]!.GetValue<int>());

        // Verify RNG binary holds compact raw differential bytecodes (NOT RGBA expansion).
        byte[] rngBin = File.ReadAllBytes(Path.Combine(output, "rng", "rng_0000.bin"));
        Assert.True(rngBin.Length < 100);
        ExtractedRngMovie unpacked = RngMovieExtractor.DeserializeMovie(rngBin);
        Assert.Equal(2, unpacked.Frames.Count);
        Assert.Equal(frame0, unpacked.Frames[0]);
        Assert.Equal(frame1, unpacked.Frames[1]);

        // Verify FBP raw 64,000-byte 8-bit indexed bitmap.
        byte[] fbp0 = File.ReadAllBytes(Path.Combine(output, "fbp", "fbp_0000.bin"));
        Assert.Equal(64000, fbp0.Length);
        Assert.Equal(5, fbp0[0]);
        Assert.Equal(6, fbp0[320]);

        // Verify all 5 required MGO sprites (0x47, 0x49, 571, 572, 0x27b).
        int[] exportedMgoIds = manifest["mgoSprites"]!.AsArray().Select(n => n!["id"]!.GetValue<int>()).ToArray();
        Assert.Equal([71, 73, 571, 572, 635], exportedMgoIds);
        JsonObject sprite71 = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "sprites", "mgo_0071.json")))!.AsObject();
        Assert.Equal(1, sprite71["frameCount"]!.GetValue<int>());
        byte[] indices71 = Convert.FromBase64String(sprite71["frames"]![0]!["indicesBase64"]!.GetValue<string>());
        Assert.Equal(71, indices71[0]);
    }

    [Fact]
    public async Task Export_cutscenes_with_none_skips_unselected_archives()
    {
        byte[] frame0 = [0x06, 0x01, 0x02, 0x00];
        MkfFixture.Write(input, "rng.mkf", BuildMkfBytes(CompressYj2Literals(frame0)));

        var result = await CliProcess.Run(
            root,
            "export-cutscenes",
            "--input", input,
            "--output", output,
            "--rng-ids", "0",
            "--fbp-ids", "none",
            "--mgo-ids", "none");

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
        Assert.True(File.Exists(Path.Combine(output, "rng", "rng_0000.bin")));
        Assert.False(Directory.Exists(Path.Combine(output, "fbp")));
        Assert.False(Directory.Exists(Path.Combine(output, "sprites")));
    }

    [Fact]
    public async Task Export_cutscenes_rejects_all_none_selection()
    {
        var result = await CliProcess.Run(
            root,
            "export-cutscenes",
            "--input", input,
            "--output", output,
            "--rng-ids", "none",
            "--fbp-ids", "none",
            "--mgo-ids", "none");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Unsupported arguments for export-cutscenes", result.Stderr);
    }
}
