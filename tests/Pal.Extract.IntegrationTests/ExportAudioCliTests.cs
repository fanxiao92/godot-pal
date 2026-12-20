using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using Pal.Core.Audio;
using Xunit;

namespace Pal.Extract.Tests;

public class ExportAudioCliTests
{
    [Fact]
    public async Task Export_audio_all_exports_rix_bgm_and_normalizes_8bit_and_16bit_sfx_with_manifest()
    {
        using var workspace = new TempWorkspace();
        WriteSyntheticAudioArchives(workspace.Input);

        var result = await CliProcess.Run(
            workspace.Root,
            "export-audio",
            "--input", workspace.Input,
            "--output", workspace.Output,
            "--bgm-ids", "all",
            "--sfx-ids", "all");

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);

        string manifestPath = Path.Combine(workspace.Output, "audio-manifest.json");
        Assert.True(File.Exists(manifestPath));
        JsonObject manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();

        Assert.Equal(2, manifest["formatVersion"]!.GetValue<int>());
        Assert.Equal("export-audio", manifest["command"]!.GetValue<string>());

        JsonObject summary = manifest["summary"]!.AsObject();
        Assert.Equal(2, summary["bgmExported"]!.GetValue<int>());
        Assert.Equal(1, summary["bgmEmpty"]!.GetValue<int>());
        Assert.Equal(2, summary["sfxExported"]!.GetValue<int>());
        Assert.Equal(1, summary["sfxEmpty"]!.GetValue<int>());
        Assert.Equal(1, summary["sfxUpgradedFrom8Bit"]!.GetValue<int>());

        // Verify empty chunk tracking.
        Assert.Equal([1], manifest["emptyBgmIds"]!.AsArray().Select(n => n!.GetValue<int>()).ToArray());
        Assert.Equal([1], manifest["emptySfxIds"]!.AsArray().Select(n => n!.GetValue<int>()).ToArray());

        // Verify BGM entries & raw validated RIX files (ADR-0011 runtime synthesis).
        JsonArray bgmArray = manifest["bgm"]!.AsArray();
        Assert.Equal(2, bgmArray.Count);
        JsonObject bgm0 = bgmArray[0]!.AsObject();
        Assert.Equal(0, bgm0["id"]!.GetValue<int>());
        Assert.Equal("rix", bgm0["format"]!.GetValue<string>());
        Assert.Equal("bgm/bgm_0000.rix", bgm0["rixPath"]!.GetValue<string>());
        Assert.Equal(22050, bgm0["sampleRate"]!.GetValue<int>());

        byte[] bgm0Rix = File.ReadAllBytes(Path.Combine(workspace.Output, "bgm", "bgm_0000.rix"));
        Assert.Equal(bgm0["byteLength"]!.GetValue<int>(), bgm0Rix.Length);
        var streamPlayer = new RixStreamPlayer(bgm0Rix, loop: false);
        short[] renderedSamples = new short[4096];
        streamPlayer.RenderSamples(renderedSamples);
        Assert.Contains(renderedSamples, s => Math.Abs((int)s) > 200);

        // Verify SFX 0 (upgraded from 8-bit unsigned) and SFX 2 (preserved 16-bit signed).
        JsonArray sfxArray = manifest["sfx"]!.AsArray();
        Assert.Equal(2, sfxArray.Count);

        JsonObject sfx0 = sfxArray[0]!.AsObject();
        Assert.Equal(0, sfx0["id"]!.GetValue<int>());
        Assert.Equal(11025, sfx0["sampleRate"]!.GetValue<int>());
        Assert.Equal(16, sfx0["bitsPerSample"]!.GetValue<int>());
        Assert.Equal(8, sfx0["sourceBitsPerSample"]!.GetValue<int>());
        Assert.True(sfx0["normalizedFrom8BitUnsigned"]!.GetValue<bool>());
        DecodedWavPcm sfx0Decoded = WavPcmCodec.DecodeAndNormalizeMono(
            File.ReadAllBytes(Path.Combine(workspace.Output, "sfx", "sfx_0000.wav")));
        Assert.Equal(16, sfx0Decoded.SourceBitsPerSample);
        Assert.Equal(new short[] { -32768, 0, 32512 }, sfx0Decoded.Samples);

        JsonObject sfx2 = sfxArray[1]!.AsObject();
        Assert.Equal(2, sfx2["id"]!.GetValue<int>());
        Assert.Equal(22050, sfx2["sampleRate"]!.GetValue<int>());
        Assert.Equal(16, sfx2["sourceBitsPerSample"]!.GetValue<int>());
        Assert.False(sfx2["normalizedFrom8BitUnsigned"]!.GetValue<bool>());
        DecodedWavPcm sfx2Decoded = WavPcmCodec.DecodeAndNormalizeMono(
            File.ReadAllBytes(Path.Combine(workspace.Output, "sfx", "sfx_0002.wav")));
        Assert.Equal(new short[] { -1000, 0, 1000 }, sfx2Decoded.Samples);
    }

    [Theory]
    [InlineData("stereo16", "sounds.mkf: chunk 1: Unsupported WAV channel count 2")]
    [InlineData("mono24", "sounds.mkf: chunk 1: Unsupported WAV bit depth 24")]
    [InlineData("rix", "mus.mkf: chunk 1: Invalid RIX magic signature: 0x00 0x55")]
    public async Task Export_audio_rejects_only_selected_invalid_chunks_without_publishing_the_good_prefix(
        string kind, string diagnostic)
    {
        using var workspace = new TempWorkspace();
        byte[] rix = BuildSyntheticRix(rhythmMode: false, note: 0x3C, ticks: 8);
        byte[] secondRix = [.. rix];
        if (kind == "rix") secondRix[0] = 0;
        byte[] mono = BuildWav16(22050, [-1000, 1000]);
        byte[] secondWav = kind switch
        {
            "stereo16" => BuildRawWav(1, 2, 22050, 16, [1, 0, 2, 0]),
            "mono24" => BuildRawWav(1, 1, 22050, 24, [1, 0, 0, 2, 0, 0]),
            _ => mono
        };
        MkfFixture.Write(workspace.Input, "MUS.MKF", rix, secondRix);
        MkfFixture.Write(workspace.Input, "Sounds.mkf", mono, secondWav);

        foreach (string selection in new[] { "all", "1" })
        {
            string output = Path.Combine(workspace.Root, selection);
            var rejected = await CliProcess.Run(workspace.Root, "export-audio",
                "--input", workspace.Input, "--output", output,
                "--bgm-ids", selection, "--sfx-ids", selection);
            Assert.Equal(1, rejected.ExitCode);
            Assert.Contains("Audio export failed: " + diagnostic, rejected.Stderr);
            Assert.False(Directory.Exists(output));
        }

        var accepted = await CliProcess.Run(workspace.Root, "export-audio",
            "--input", workspace.Input, "--output", workspace.Output,
            "--bgm-ids", "0", "--sfx-ids", "0");
        Assert.Equal(0, accepted.ExitCode);
        Assert.Empty(accepted.Stderr);
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(workspace.Output, "audio-manifest.json")))!;
        Assert.Equal(0, Assert.Single(manifest["bgm"]!.AsArray())!["id"]!.GetValue<int>());
        Assert.Equal(0, Assert.Single(manifest["sfx"]!.AsArray())!["id"]!.GetValue<int>());
        Assert.Equal(rix, File.ReadAllBytes(Path.Combine(workspace.Output, "bgm", "bgm_0000.rix")));
        Assert.Equal(mono, File.ReadAllBytes(Path.Combine(workspace.Output, "sfx", "sfx_0000.wav")));
        Assert.False(File.Exists(Path.Combine(workspace.Output, "bgm", "bgm_0001.rix")));
        Assert.False(File.Exists(Path.Combine(workspace.Output, "sfx", "sfx_0001.wav")));
    }

    [Fact]
    public async Task Export_audio_subset_exports_only_requested_bgm_and_sfx_ids()
    {
        using var workspace = new TempWorkspace();
        WriteSyntheticAudioArchives(workspace.Input);

        var result = await CliProcess.Run(
            workspace.Root,
            "export-audio",
            "--input", workspace.Input,
            "--output", workspace.Output,
            "--bgm-ids", "2",
            "--sfx-ids", "0");

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);

        JsonObject manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(workspace.Output, "audio-manifest.json")))!.AsObject();
        Assert.Equal([2], manifest["bgm"]!.AsArray().Select(n => n!["id"]!.GetValue<int>()).ToArray());
        Assert.Equal([0], manifest["sfx"]!.AsArray().Select(n => n!["id"]!.GetValue<int>()).ToArray());
        Assert.True(File.Exists(Path.Combine(workspace.Output, "bgm", "bgm_0002.rix")));
        Assert.False(File.Exists(Path.Combine(workspace.Output, "bgm", "bgm_0000.rix")));
        Assert.True(File.Exists(Path.Combine(workspace.Output, "sfx", "sfx_0000.wav")));
        Assert.False(File.Exists(Path.Combine(workspace.Output, "sfx", "sfx_0002.wav")));
    }

    [Fact]
    public async Task Export_audio_with_none_only_requires_selected_archive()
    {
        using var workspace = new TempWorkspace();
        // Only write Sounds.mkf, omit MUS.MKF.
        MkfFixture.Write(workspace.Input, "Sounds.mkf", BuildWav8(11025, [128, 200]));

        var result = await CliProcess.Run(
            workspace.Root,
            "export-audio",
            "--input", workspace.Input,
            "--output", workspace.Output,
            "--bgm-ids", "none",
            "--sfx-ids", "0");

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
        Assert.True(File.Exists(Path.Combine(workspace.Output, "sfx", "sfx_0000.wav")));
    }

    [Fact]
    public async Task Export_audio_returns_exit_code_1_for_out_of_range_id_or_missing_archive()
    {
        using var workspace = new TempWorkspace();
        WriteSyntheticAudioArchives(workspace.Input);

        var outOfRange = await CliProcess.Run(
            workspace.Root,
            "export-audio",
            "--input", workspace.Input,
            "--output", workspace.Output,
            "--bgm-ids", "99",
            "--sfx-ids", "0");

        Assert.Equal(1, outOfRange.ExitCode);
        Assert.Contains("Audio export failed:", outOfRange.Stderr);
        Assert.False(Directory.Exists(workspace.Output));
    }

    [Theory]
    [InlineData("--bgm-ids", "none", "--sfx-ids", "none")]
    [InlineData("--bgm-ids", "bad", "--sfx-ids", "all")]
    [InlineData("--bgm-ids", "0,0", "--sfx-ids", "all")]
    public async Task Export_audio_returns_exit_code_2_for_invalid_cli_arguments(params string[] extraArgs)
    {
        using var workspace = new TempWorkspace();
        WriteSyntheticAudioArchives(workspace.Input);

        string[] args = ["export-audio", "--input", workspace.Input, "--output", workspace.Output, .. extraArgs];
        var result = await CliProcess.Run(workspace.Root, args);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Unsupported arguments for export-audio.", result.Stderr);
    }

    private static void WriteSyntheticAudioArchives(string inputDir)
    {
        // MUS.MKF: chunk 0 = melodic RIX, chunk 1 = empty, chunk 2 = rhythm RIX.
        byte[] rix0 = BuildSyntheticRix(rhythmMode: false, note: 0x3C, ticks: 8);
        byte[] rix2 = BuildSyntheticRix(rhythmMode: true, note: 0x45, ticks: 6);
        MkfFixture.Write(inputDir, "MUS.MKF", rix0, [], rix2);

        // Sounds.mkf: chunk 0 = 8-bit unsigned 11025 Hz, chunk 1 = empty, chunk 2 = 16-bit signed 22050 Hz.
        byte[] sfx0 = BuildWav8(11025, [0, 128, 255]);
        byte[] sfx2 = BuildWav16(22050, [-1000, 0, 1000]);
        MkfFixture.Write(inputDir, "Sounds.mkf", sfx0, [], sfx2);
    }

    private static byte[] BuildSyntheticRix(bool rhythmMode, byte note, ushort ticks)
    {
        const ushort insOffset = 0x0014;
        const ushort patternOffset = insOffset + 64;
        ushort[] pattern =
        [
            0x9000,
            0xB07F,
            (ushort)(0xC000 | note),
            ticks,
            0x8000
        ];

        byte[] data = new byte[patternOffset + pattern.Length * 2];
        data[0] = 0xAA;
        data[1] = 0x55;
        data[2] = rhythmMode ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x08, 2), insOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x0C, 2), patternOffset);

        // Minimal additive sine instrument in slot 0.
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(insOffset + 12 * 2, 2), 1);  // Mod CON=1
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(insOffset + 14 * 2, 2), 1);  // Car MULT=1
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(insOffset + 16 * 2, 2), 15); // Car AR=15
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(insOffset + 18 * 2, 2), 1);  // Car EG=1
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(insOffset + 20 * 2, 2), 8);  // Car RR=8

        for (int i = 0; i < pattern.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(patternOffset + i * 2, 2), pattern[i]);

        return data;
    }

    private static byte[] BuildWav8(int sampleRate, byte[] samples) =>
        BuildRawWav(1, 1, sampleRate, 8, samples);

    private static byte[] BuildWav16(int sampleRate, short[] samples)
    {
        byte[] data = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 2, 2), samples[i]);
        return BuildRawWav(1, 1, sampleRate, 16, data);
    }

    private static byte[] BuildRawWav(ushort audioFormat, ushort channels, int sampleRate, ushort bitsPerSample, byte[] data)
    {
        ushort blockAlign = (ushort)(channels * (bitsPerSample / 8));
        int byteRate = sampleRate * blockAlign;
        byte[] wav = new byte[44 + data.Length];
        Encoding.ASCII.GetBytes("RIFF", wav.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + data.Length);
        Encoding.ASCII.GetBytes("WAVE", wav.AsSpan(8, 4));
        Encoding.ASCII.GetBytes("fmt ", wav.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(20, 2), audioFormat);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(22, 2), channels);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), byteRate);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(32, 2), blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(34, 2), bitsPerSample);
        Encoding.ASCII.GetBytes("data", wav.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), data.Length);
        data.CopyTo(wav.AsSpan(44));
        return wav;
    }

    private sealed class TempWorkspace : IDisposable
    {
        public string Root { get; }
        public string Input { get; }
        public string Output { get; }

        public TempWorkspace()
        {
            Root = Path.Combine(Path.GetTempPath(), $"pal-audio-test-{Guid.NewGuid():N}");
            Input = Path.Combine(Root, "input");
            Output = Path.Combine(Root, "output");
            Directory.CreateDirectory(Input);
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
    }
}
