using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Pal.Prepare.Tests;

// Process contracts for offline PrepareCutscenes & Prepare-CutsceneVideos (M9-9 #314):
// argv/marker/exit/rejection through the real Godot editor scene and PowerShell wrappers
// using 100% synthetic PRNG v1, 64 KB FBP, and MGO sprite fixtures.
[Collection("SharedGameProject")]
public sealed class CutscenePrepareProcessTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pal-cutscene-process-" + Guid.NewGuid().ToString("N"));
    private readonly string repo;
    private readonly string output;
    private string Input => Path.Combine(root, "cutscenes");
    private string Project => Path.Combine(repo, "src", "Pal.Game");
    private static string Godot => Environment.GetEnvironmentVariable("PAL_TEST_GODOT") ?? throw new InvalidOperationException("Set PAL_TEST_GODOT.");
    private const string Marker = "PAL_PREPARE_CUTSCENES:";

    public CutscenePrepareProcessTests()
    {
        repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "GodotPal.sln"))) repo = Directory.GetParent(repo)!.FullName;
        output = Path.Combine(Project, "Assets", "PrepareTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Input);
    }

    [Fact]
    public async Task Editor_publishes_native_cutscene_manifest_and_binary_res_without_overwrite()
    {
        WriteSyntheticCutscenePackage();
        string[] before = Snapshot(Input);

        var result = await Editor("--cutscene-input", Input, "--cutscene-output", output);
        Assert.True(result.ExitCode == 0, result.Text);
        Assert.Contains(Marker + "rng=1;fbp=2;mgo=2;", result.Text);
        Assert.Equal(new[] { "Fbp", "PalCutsceneManifest.res", "Rng", "Sprites" }, TopLevel(output));
        Assert.Equal(new[]
        {
            "Fbp/fbp_0002.res",
            "Fbp/fbp_0003.res",
            "PalCutsceneManifest.res",
            "Rng/rng_0006.res",
            "Sprites/mgo_0071.res",
            "Sprites/mgo_0073.res",
        }, Files(output));
        foreach (string relative in Files(output))
            Assert.True(File.ReadAllBytes(Path.Combine(output, relative)).AsSpan().StartsWith("RSCC"u8), relative);
        Assert.Equal(before, Snapshot(Input));

        string[] published = Snapshot(output);
        var collision = await Editor("--cutscene-input", Input, "--cutscene-output", output);
        Assert.Equal(1, collision.ExitCode);
        Assert.Contains("new or empty", collision.Text);
        Assert.DoesNotContain(Marker, collision.Text);
        Assert.Equal(published, Snapshot(output));
        Assert.Equal(before, Snapshot(Input));
    }

    [Fact]
    public async Task Editor_rejects_corrupted_rng_sha256_and_cleans_up_partial_output()
    {
        WriteSyntheticCutscenePackage(corruptRngSha: true);

        var result = await Editor("--cutscene-input", Input, "--cutscene-output", output);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Cutscene native import failed:", result.Text);
        Assert.DoesNotContain(Marker, result.Text);
        Assert.False(Directory.Exists(output));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("reordered")]
    [InlineData("unknown")]
    public async Task Editor_rejects_invalid_argv_with_exit_one_and_no_success_marker(string kind)
    {
        string[] args = kind switch
        {
            "missing" => ["--cutscene-input", Input],
            "extra" => ["--cutscene-input", Input, "--cutscene-output", output, "--extra", "value"],
            "reordered" => ["--cutscene-output", output, "--cutscene-input", Input],
            _ => ["--unknown", Input, "--cutscene-output", output]
        };

        var result = await Editor(args);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Cutscene native import failed: invalid cutscene prepare arguments", result.Text);
        Assert.DoesNotContain(Marker, result.Text);
        Assert.False(Directory.Exists(output));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("timeout")]
    public async Task Wrapper_rejects_invalid_arguments_with_exit_two_before_tool_resolution(string kind)
    {
        string[] args = kind switch
        {
            "missing" => ["--input", Input],
            "duplicate" => ["--input", Input, "--input", Input, "--output", output],
            "unknown" => ["--input", Input, "--output", output, "--unknown", "value"],
            _ => ["--input", Input, "--output", output, "--timeout-seconds", "601"]
        };

        var result = await Wrapper(args);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("argument error:", result.Text);
        Assert.DoesNotContain(Marker, result.Text);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public async Task Normal_wrapper_publishes_native_cutscenes_and_never_overwrites()
    {
        WriteSyntheticCutscenePackage();
        string[] before = Snapshot(Input);

        var prepared = await Wrapper("--input", Input, "--output", output, "--godot-path", Godot);
        Assert.True(prepared.ExitCode == 0, prepared.Text);
        Assert.Contains(Marker + "rng=1;fbp=2;mgo=2;", prepared.Text);
        Assert.Contains("Prepared native Godot cutscene resources.", prepared.Text);
        Assert.Equal(new[] { "Fbp", "PalCutsceneManifest.res", "Rng", "Sprites" }, TopLevel(output));
        string[] published = Snapshot(output);
        Assert.Equal(before, Snapshot(Input));

        var collision = await Wrapper("--input", Input, "--output", output, "--godot-path", Godot);
        Assert.Equal(1, collision.ExitCode);
        Assert.Contains("new or empty", collision.Text);
        Assert.DoesNotContain(Marker, collision.Text);
        Assert.Equal(published, Snapshot(output));
        Assert.Equal(before, Snapshot(Input));
    }

    [Fact]
    public async Task Conditional_video_helper_skips_when_avi_absent_and_fails_closed_when_avi_present_without_ffmpeg()
    {
        string missingFfmpeg = Path.Combine(root, "nonexistent-ffmpeg.exe");
        string emptyAviDir = Path.Combine(root, "empty-avi");
        Directory.CreateDirectory(emptyAviDir);
        string videoOut = Path.Combine(output, "Videos");

        var noAvi = await VideoWrapper("--input", emptyAviDir, "--output", videoOut, "--ffmpeg-path", missingFfmpeg);
        Assert.True(noAvi.ExitCode == 0, noAvi.Text);
        Assert.Contains("PAL_PREPARE_CUTSCENE_VIDEOS:transcoded=0;skipped=true;reason=no-avi-files", noAvi.Text);

        var missingDir = await VideoWrapper("--input", Path.Combine(root, "no-such-dir"), "--output", videoOut, "--ffmpeg-path", missingFfmpeg);
        Assert.True(missingDir.ExitCode == 0, missingDir.Text);
        Assert.Contains("PAL_PREPARE_CUTSCENE_VIDEOS:transcoded=0;skipped=true;reason=avi-input-missing", missingDir.Text);

        string aviDir = Path.Combine(root, "has-avi");
        Directory.CreateDirectory(aviDir);
        File.WriteAllBytes(Path.Combine(aviDir, "1.avi"), [0, 1, 2, 3]);
        var missingFfmpegFail = await VideoWrapper("--input", aviDir, "--output", videoOut, "--ffmpeg-path", missingFfmpeg);
        Assert.True(missingFfmpegFail.ExitCode != 0, $"Expected fail-closed when 1.avi exists and ffmpeg is missing; output={missingFfmpegFail.Text}");
        Assert.Contains("ffmpeg", missingFfmpegFail.Text, StringComparison.OrdinalIgnoreCase);
    }

    private void WriteSyntheticCutscenePackage(bool corruptRngSha = false)
    {
        Directory.CreateDirectory(Path.Combine(Input, "rng"));
        Directory.CreateDirectory(Path.Combine(Input, "fbp"));
        Directory.CreateDirectory(Path.Combine(Input, "sprites"));

        // Synthetic PRNG v1 binary with 2 differential frames:
        // Frame 0: 0x06 (copy 1 pair: 12, 34), 0x00 (end)
        // Frame 1: 0x02 (skip 2), 0x0D (repeat 2 pairs: 56, 78), 0x13 (end)
        byte[] frame0 = [0x06, 12, 34, 0x00];
        byte[] frame1 = [0x02, 0x0D, 56, 78, 0x13];
        byte[] prng6 = SerializePrngV1(frame0, frame1);
        File.WriteAllBytes(Path.Combine(Input, "rng", "rng_0006.bin"), prng6);

        byte[] fbp2 = new byte[64000];
        Array.Fill(fbp2, (byte)21);
        byte[] fbp3 = new byte[64000];
        Array.Fill(fbp3, (byte)33);
        File.WriteAllBytes(Path.Combine(Input, "fbp", "fbp_0002.bin"), fbp2);
        File.WriteAllBytes(Path.Combine(Input, "fbp", "fbp_0003.bin"), fbp3);

        byte[] mgo71Json = WriteSyntheticMgoSpriteJson(Path.Combine(Input, "sprites", "mgo_0071.json"), 71, 4, 4, 47);
        byte[] mgo73Json = WriteSyntheticMgoSpriteJson(Path.Combine(Input, "sprites", "mgo_0073.json"), 73, 4, 4, 49);

        string rng6Sha = corruptRngSha ? new string('0', 64) : Sha256Hex(prng6);

        File.WriteAllText(Path.Combine(Input, "cutscene-manifest.json"), JsonSerializer.Serialize(new
        {
            formatVersion = 1,
            command = "export-cutscenes",
            selection = new
            {
                rng = "explicit",
                rngIds = new[] { 6 },
                fbp = "explicit",
                fbpIds = new[] { 2, 3 },
                mgo = "explicit",
                mgoIds = new[] { 71, 73 }
            },
            sources = new
            {
                rngMkf = new { archive = "rng.mkf", byteLength = 512, sha256 = new string('a', 64), chunkCount = 12 },
                fbpMkf = new { archive = "fbp.mkf", byteLength = 1024, sha256 = new string('b', 64), chunkCount = 80 },
                mgoMkf = new { archive = "mgo.mkf", byteLength = 2048, sha256 = new string('c', 64), chunkCount = 640 }
            },
            rngMovies = new object[]
            {
                new
                {
                    id = 6,
                    binaryPath = "rng/rng_0006.bin",
                    format = "prng-v1",
                    width = 320,
                    height = 200,
                    frameCount = 2,
                    totalBytecodeBytes = frame0.Length + frame1.Length,
                    binaryByteLength = prng6.Length,
                    sourceArchive = "rng.mkf",
                    sourceChunkBytes = 64,
                    sourceSha256 = new string('1', 64),
                    binarySha256 = rng6Sha
                }
            },
            emptyRngIds = new[] { 0 },
            fbpImages = new object[]
            {
                new
                {
                    id = 2,
                    indicesPath = "fbp/fbp_0002.bin",
                    format = "indexed-8bit-raw",
                    width = 320,
                    height = 200,
                    byteLength = 64000,
                    sourceArchive = "fbp.mkf",
                    sourceChunkBytes = 1000,
                    sourceSha256 = new string('2', 64),
                    indicesSha256 = Sha256Hex(fbp2)
                },
                new
                {
                    id = 3,
                    indicesPath = "fbp/fbp_0003.bin",
                    format = "indexed-8bit-raw",
                    width = 320,
                    height = 200,
                    byteLength = 64000,
                    sourceArchive = "fbp.mkf",
                    sourceChunkBytes = 1000,
                    sourceSha256 = new string('3', 64),
                    indicesSha256 = Sha256Hex(fbp3)
                }
            },
            emptyFbpIds = Array.Empty<int>(),
            mgoSprites = new object[]
            {
                new
                {
                    id = 71,
                    spritePath = "sprites/mgo_0071.json",
                    frameCount = 1,
                    sourceArchive = "mgo.mkf",
                    sourceChunkBytes = 64,
                    sourceSha256 = new string('4', 64),
                    spriteSha256 = Sha256Hex(mgo71Json)
                },
                new
                {
                    id = 73,
                    spritePath = "sprites/mgo_0073.json",
                    frameCount = 1,
                    sourceArchive = "mgo.mkf",
                    sourceChunkBytes = 64,
                    sourceSha256 = new string('5', 64),
                    spriteSha256 = Sha256Hex(mgo73Json)
                }
            },
            emptyMgoIds = Array.Empty<int>()
        }));
    }

    private static byte[] SerializePrngV1(params byte[][] frames)
    {
        int totalPayload = frames.Sum(f => f.Length);
        byte[] output = new byte[12 + frames.Length * 4 + totalPayload];
        Encoding.ASCII.GetBytes("PRNG").CopyTo(output, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(4, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(6, 2), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8, 4), (uint)frames.Length);
        int dataPos = 12 + frames.Length * 4;
        for (int i = 0; i < frames.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12 + i * 4, 4), (uint)frames[i].Length);
            frames[i].CopyTo(output, dataPos);
            dataPos += frames[i].Length;
        }
        return output;
    }

    private static byte[] WriteSyntheticMgoSpriteJson(string path, int id, int width, int height, byte colorIndex)
    {
        byte[] indices = new byte[width * height];
        byte[] alpha = new byte[width * height];
        Array.Fill(indices, colorIndex);
        Array.Fill(alpha, (byte)255);
        string json = JsonSerializer.Serialize(new
        {
            formatVersion = 1,
            id,
            sourceArchive = "mgo.mkf",
            encoding = "Windows YJ2",
            frameCount = 1,
            frames = new object[]
            {
                new
                {
                    frameIndex = 0,
                    width,
                    height,
                    indicesBase64 = Convert.ToBase64String(indices),
                    alphaBase64 = Convert.ToBase64String(alpha)
                }
            }
        });
        File.WriteAllText(path, json);
        return File.ReadAllBytes(path);
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private Task<PrepareProcessRunner.Result> Editor(params string[] args) => PrepareProcessRunner.Run(Godot,
        ["--headless", "--audio-driver", "Dummy", "--path", Project, "res://Editor/PrepareCutscenes.tscn", "--", .. args]);

    private Task<PrepareProcessRunner.Result> Wrapper(params string[] args) => PrepareProcessRunner.RunPalCli(
        ["assets", "prepare", "--domain", "cutscenes", "--repo-root", repo, .. args]);

    private Task<PrepareProcessRunner.Result> VideoWrapper(params string[] args) => PrepareProcessRunner.RunPalCli(
        ["assets", "prepare", "--domain", "cutscene-videos", "--repo-root", repo, .. args]);

    private static string[] TopLevel(string directory) => Directory.GetFileSystemEntries(directory)
        .Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    private static string[] Files(string directory) => Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();

    private static string[] Snapshot(string directory) => Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/') + ":" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)))).ToArray();

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
        if (Directory.Exists(output)) Directory.Delete(output, true);
        PrepareProcessRunner.PruneEmptyPrepareParents(Project);
    }
}
