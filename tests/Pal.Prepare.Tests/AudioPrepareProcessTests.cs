using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Pal.Prepare.Tests;

// Process contracts for offline PrepareAudio (M9-5 #310): argv/marker/exit/rejection
// through the real Godot editor scene and PowerShell wrapper using 100% synthetic WAV fixtures.
[Collection("SharedGameProject")]
public sealed class AudioPrepareProcessTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pal-audio-process-" + Guid.NewGuid().ToString("N"));
    private readonly string repo;
    private readonly string output;
    private string Input => Path.Combine(root, "audio");
    private string Project => Path.Combine(repo, "src", "Pal.Game");
    private static string Godot => Environment.GetEnvironmentVariable("PAL_TEST_GODOT") ?? throw new InvalidOperationException("Set PAL_TEST_GODOT.");
    private const string Marker = "PAL_PREPARE_AUDIO:";

    public AudioPrepareProcessTests()
    {
        repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "GodotPal.sln"))) repo = Directory.GetParent(repo)!.FullName;
        output = Path.Combine(Project, "Assets", "PrepareTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Input);
    }

    [Fact]
    public async Task Editor_publishes_native_audio_manifest_and_binary_res_without_overwrite()
    {
        WriteSyntheticAudioPackage();
        string[] before = Snapshot(Input);

        var result = await Editor("--audio-input", Input, "--audio-output", output);
        Assert.True(result.ExitCode == 0, result.Text);
        Assert.Contains(Marker + "bgm=2;sfx=2;", result.Text);
        Assert.Equal(new[] { "Bgm", "PalAudioManifest.res", "Sfx" }, TopLevel(output));
        Assert.Equal(new[]
        {
            "Bgm/bgm_0005.res",
            "Bgm/bgm_0009.res",
            "PalAudioManifest.res",
            "Sfx/sfx_0045.res",
            "Sfx/sfx_0078.res",
        }, Files(output));
        foreach (string relative in Files(output))
            Assert.True(File.ReadAllBytes(Path.Combine(output, relative)).AsSpan().StartsWith("RSCC"u8), relative);
        Assert.Equal(before, Snapshot(Input));

        string[] published = Snapshot(output);
        var collision = await Editor("--audio-input", Input, "--audio-output", output);
        Assert.Equal(1, collision.ExitCode);
        Assert.Contains("new or empty", collision.Text);
        Assert.DoesNotContain(Marker, collision.Text);
        Assert.Equal(published, Snapshot(output));
        Assert.Equal(before, Snapshot(Input));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Editor_validates_each_rix_signature_even_when_the_digest_matches(bool corruptSecond)
    {
        Directory.CreateDirectory(Path.Combine(Input, "bgm"));
        // One silent instrument, one tick, end. Only the second signature varies.
        byte[] first = new byte[84];
        first[0] = 0xAA;
        first[1] = 0x55;
        first[8] = 16;
        first[12] = 80;
        first[80] = 1;
        first[83] = 0x80;
        byte[] second = [.. first];
        if (corruptSecond) second[0] = 0;

        object WriteTrack(int id, byte[] bytes)
        {
            string rixPath = $"bgm/bgm_{id:D4}.rix";
            File.WriteAllBytes(Path.Combine(Input, rixPath), bytes);
            string digest = Sha256Hex(bytes);
            return new { id, rixPath, format = "rix", sampleRate = 22050, sourceArchive = "mus.mkf",
                sourceSha256 = digest, rixSha256 = digest };
        }

        File.WriteAllText(Path.Combine(Input, "audio-manifest.json"), JsonSerializer.Serialize(new
        {
            formatVersion = 2, command = "export-audio",
            bgm = new[] { WriteTrack(5, first), WriteTrack(9, second) }
        }));
        var result = await Editor("--audio-input", Input, "--audio-output", output);
        if (!corruptSecond)
        {
            Assert.True(result.ExitCode == 0, result.Text);
            Assert.Contains(Marker + "bgm=2;sfx=0;", result.Text);
            Assert.Equal(new[] { "Bgm/bgm_0005.res", "Bgm/bgm_0009.res", "PalAudioManifest.res" }, Files(output));
            return;
        }

        Assert.Equal(1, result.ExitCode);
        Assert.DoesNotContain(Marker, result.Text);
        Assert.False(Directory.Exists(output));
        Assert.Contains("Invalid RIX magic signature", result.Text);
        Assert.Contains("mus.mkf: chunk 9: Invalid RIX magic signature", result.Text);
    }

    [Fact]
    public async Task Editor_rejects_corrupted_wav_sha256_and_cleans_up_partial_output()
    {
        WriteSyntheticAudioPackage(corruptBgmSha: true);

        var result = await Editor("--audio-input", Input, "--audio-output", output);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Audio native import failed:", result.Text);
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
            "missing" => ["--audio-input", Input],
            "extra" => ["--audio-input", Input, "--audio-output", output, "--extra", "value"],
            "reordered" => ["--audio-output", output, "--audio-input", Input],
            _ => ["--unknown", Input, "--audio-output", output]
        };

        var result = await Editor(args);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Audio native import failed: invalid audio prepare arguments", result.Text);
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

    [Theory]
    [InlineData("missing-input")]
    [InlineData("nonempty-output")]
    [InlineData("outside-assets")]
    public async Task Wrapper_preflights_paths_before_starting_unavailable_tool_and_preserves_input(string kind)
    {
        WriteSyntheticAudioPackage();
        string selectedOutput = output;
        switch (kind)
        {
            case "nonempty-output": Directory.CreateDirectory(Path.Combine(output, "keep")); break;
            case "outside-assets": selectedOutput = Path.Combine(root, "outside"); break;
        }
        string[] before = Snapshot(Input);
        if (kind == "missing-input") Directory.Delete(Input, true);
        string unavailable = Path.Combine(root, "must-not-start.exe");

        var result = await Wrapper("--input", Input, "--output", selectedOutput, "--godot-path", unavailable);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Prepare-Audio failed:", result.Text);
        Assert.DoesNotContain(unavailable, result.Text);
        Assert.DoesNotContain(Marker, result.Text);
        if (kind == "missing-input") Assert.False(Directory.Exists(Input));
        else Assert.Equal(before, Snapshot(Input));
        if (kind == "nonempty-output") Assert.True(Directory.Exists(Path.Combine(output, "keep")));
        else Assert.False(Directory.Exists(selectedOutput));
    }

    [Fact]
    public async Task Normal_wrapper_publishes_native_audio_and_never_overwrites()
    {
        WriteSyntheticAudioPackage();
        string[] before = Snapshot(Input);

        var prepared = await Wrapper("--input", Input, "--output", output, "--godot-path", Godot);
        Assert.True(prepared.ExitCode == 0, prepared.Text);
        Assert.Contains(Marker + "bgm=2;sfx=2;", prepared.Text);
        Assert.Contains("Prepared native Godot audio resources.", prepared.Text);
        Assert.Equal(new[] { "Bgm", "PalAudioManifest.res", "Sfx" }, TopLevel(output));
        string[] published = Snapshot(output);
        Assert.Equal(before, Snapshot(Input));

        var collision = await Wrapper("--input", Input, "--output", output, "--godot-path", Godot);
        Assert.Equal(1, collision.ExitCode);
        Assert.Contains("new or empty", collision.Text);
        Assert.DoesNotContain(Marker, collision.Text);
        Assert.Equal(published, Snapshot(output));
        Assert.Equal(before, Snapshot(Input));
    }

    private void WriteSyntheticAudioPackage(bool corruptBgmSha = false)
    {
        Directory.CreateDirectory(Path.Combine(Input, "bgm"));
        Directory.CreateDirectory(Path.Combine(Input, "sfx"));

        byte[] bgm5Wav = EncodeSyntheticMono16BitWav(sampleRate: 22050, sampleCount: 4410, frequencyHz: 440.0);
        byte[] bgm9Wav = EncodeSyntheticMono16BitWav(sampleRate: 22050, sampleCount: 2205, frequencyHz: 660.0);
        byte[] sfx45Wav = EncodeSyntheticMono16BitWav(sampleRate: 22050, sampleCount: 1102, frequencyHz: 880.0);
        byte[] sfx78Wav = EncodeSyntheticMono16BitWav(sampleRate: 11025, sampleCount: 551, frequencyHz: 1100.0);

        File.WriteAllBytes(Path.Combine(Input, "bgm", "bgm_0005.wav"), bgm5Wav);
        File.WriteAllBytes(Path.Combine(Input, "bgm", "bgm_0009.wav"), bgm9Wav);
        File.WriteAllBytes(Path.Combine(Input, "sfx", "sfx_0045.wav"), sfx45Wav);
        File.WriteAllBytes(Path.Combine(Input, "sfx", "sfx_0078.wav"), sfx78Wav);

        string bgm5Sha = corruptBgmSha ? new string('0', 64) : Sha256Hex(bgm5Wav);

        File.WriteAllText(Path.Combine(Input, "audio-manifest.json"), JsonSerializer.Serialize(new
        {
            formatVersion = 1,
            command = "export-audio",
            selection = new
            {
                bgm = "explicit",
                bgmIds = new[] { 5, 9 },
                sfx = "explicit",
                sfxIds = new[] { 45, 78 }
            },
            sources = new
            {
                musMkf = new { archive = "mus.mkf", byteLength = 1024, sha256 = new string('a', 64), chunkCount = 10 },
                soundsMkf = new { archive = "sounds.mkf", byteLength = 2048, sha256 = new string('b', 64), chunkCount = 100 }
            },
            bgm = new object[]
            {
                new
                {
                    id = 5,
                    wavPath = "bgm/bgm_0005.wav",
                    format = "pcm_s16le",
                    sampleRate = 22050,
                    channels = 1,
                    bitsPerSample = 16,
                    sampleCount = 4410,
                    durationSeconds = 0.2,
                    loop = new { mode = "forward", renderPasses = 2, beginSample = 2205, endSample = 4410, ticksPerPass = 7, tickRateHz = 70 },
                    rhythmMode = false,
                    instrumentCount = 1,
                    sourceArchive = "mus.mkf",
                    sourceChunkBytes = 64,
                    sourceSha256 = new string('1', 64),
                    wavSha256 = bgm5Sha
                },
                new
                {
                    id = 9,
                    wavPath = "bgm/bgm_0009.wav",
                    format = "pcm_s16le",
                    sampleRate = 22050,
                    channels = 1,
                    bitsPerSample = 16,
                    sampleCount = 2205,
                    durationSeconds = 0.1,
                    loop = new { mode = "forward", renderPasses = 2, beginSample = 1102, endSample = 2205, ticksPerPass = 4, tickRateHz = 70 },
                    rhythmMode = false,
                    instrumentCount = 1,
                    sourceArchive = "mus.mkf",
                    sourceChunkBytes = 48,
                    sourceSha256 = new string('2', 64),
                    wavSha256 = Sha256Hex(bgm9Wav)
                }
            },
            emptyBgmIds = new[] { 0 },
            sfx = new object[]
            {
                new
                {
                    id = 45,
                    wavPath = "sfx/sfx_0045.wav",
                    format = "pcm_s16le",
                    sampleRate = 22050,
                    channels = 1,
                    bitsPerSample = 16,
                    sourceBitsPerSample = 16,
                    normalizedFrom8BitUnsigned = false,
                    sampleCount = 1102,
                    durationSeconds = 0.05,
                    loop = new { mode = "none", beginSample = 0, endSample = 0 },
                    sourceArchive = "sounds.mkf",
                    sourceChunkBytes = 2248,
                    sourceSha256 = new string('3', 64),
                    wavSha256 = Sha256Hex(sfx45Wav)
                },
                new
                {
                    id = 78,
                    wavPath = "sfx/sfx_0078.wav",
                    format = "pcm_s16le",
                    sampleRate = 11025,
                    channels = 1,
                    bitsPerSample = 16,
                    sourceBitsPerSample = 8,
                    normalizedFrom8BitUnsigned = true,
                    sampleCount = 551,
                    durationSeconds = 0.05,
                    loop = new { mode = "none", beginSample = 0, endSample = 0 },
                    sourceArchive = "sounds.mkf",
                    sourceChunkBytes = 595,
                    sourceSha256 = new string('4', 64),
                    wavSha256 = Sha256Hex(sfx78Wav)
                }
            },
            emptySfxIds = new[] { 1, 2 },
            summary = new
            {
                bgmExported = 2,
                bgmEmpty = 1,
                sfxExported = 2,
                sfxEmpty = 2,
                sfxUpgradedFrom8Bit = 1
            }
        }));
    }

    private static byte[] EncodeSyntheticMono16BitWav(int sampleRate, int sampleCount, double frequencyHz)
    {
        int dataBytes = sampleCount * 2;
        byte[] wav = new byte[44 + dataBytes];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + dataBytes);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(wav, 8);
        Encoding.ASCII.GetBytes("fmt ").CopyTo(wav, 12);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20, 2), 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22, 2), 1); // Mono
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32, 2), 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34, 2), 16);
        Encoding.ASCII.GetBytes("data").CopyTo(wav, 36);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), dataBytes);
        for (int i = 0; i < sampleCount; i++)
        {
            short sample = (short)Math.Round(Math.Sin(2.0 * Math.PI * frequencyHz * i / sampleRate) * 12000.0);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + i * 2, 2), sample);
        }
        return wav;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private Task<PrepareProcessRunner.Result> Editor(params string[] args) => PrepareProcessRunner.Run(Godot,
        ["--headless", "--audio-driver", "Dummy", "--path", Project, "res://Editor/PrepareAudio.tscn", "--", .. args]);

    private Task<PrepareProcessRunner.Result> Wrapper(params string[] args) => PrepareProcessRunner.RunPalCli(
        ["assets", "prepare", "--domain", "audio", "--repo-root", repo, .. args]);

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
