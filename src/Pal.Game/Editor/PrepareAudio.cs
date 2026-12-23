using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Godot;
using Microsoft.Extensions.Logging;
using Pal.Core.Audio;
using Pal.Extract;
using Pal.Game.Logging;
using Pal.Game.Profiles;
using Pal.Game.Resources;

namespace Pal.Game.Editor;

/// <summary>Result returned by offline <see cref="PrepareAudio.Prepare"/>.</summary>
public sealed record PrepareAudioResult(string ManifestUri, int BgmCount, int SfxCount, string BundleSha256);

/// <summary>Explicit offline audio preparation (M9-5 #310): consumes one Pal.Extract export-audio
/// package (audio-manifest.json + 16-bit mono WAV PCM) and publishes binary AudioStreamWav (.res)
/// tracks plus an independent PalAudioManifest.tres. Never referenced by Main or runtime scripts.</summary>
public partial class PrepareAudio : Node
{
    public const string Marker = "PAL_PREPARE_AUDIO:";
    private const long MaximumPackageBytes = 4L * 1024 * 1024 * 1024; // 4 GiB (full 86 BGM + 363+ SFX PCM)

    public override void _Ready()
    {
        using var loggingHost = GameLoggingHost.CreateForGodot();
        var logger = loggingHost.LoggerFactory.CreateLogger<PrepareAudio>();
        try
        {
            string[] args = OS.GetCmdlineUserArgs();
            Require(args.Length == 4 && args[0] == "--audio-input" && args[2] == "--audio-output",
                "invalid audio prepare arguments");
            var result = Prepare(args[1], args[3]);
            ProtocolOutput.WriteLine($"{Marker}bgm={result.BgmCount};sfx={result.SfxCount};manifest={result.ManifestUri}");
            loggingHost.FlushAndDispose();
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            ProtocolOutput.WriteError("Audio native import failed: " + error.Message);
            EditorToolLog.ToolFailed(logger, nameof(PrepareAudio), error.Message);
            loggingHost.FlushAndDispose();
            GetTree().Quit(1);
        }
    }

    public static PrepareAudioResult Prepare(string inputDirectory, string outputDirectory)
    {
        string input = Normalize(inputDirectory), output = Normalize(outputDirectory);
        var createdDirectories = new List<string>();
        var publishedFiles = new List<string>();
        try
        {
            string assets = Normalize(ProjectSettings.GlobalizePath("res://Assets"));
            ValidatePaths(input, output, assets);
            string relative = Path.GetRelativePath(assets, output);
            output = Normalize(Path.Combine(assets, relative));
            string outputUri = "res://Assets/" + relative.Replace('\\', '/');
            NativeContentDependencies.ValidateUri(outputUri);
            CheckOutput(output);

            AudioPackage package = ReadPackage(input);
            Dictionary<string, string> inputState = SnapshotInput(input);

            CreateOwnedDirectory(output, createdDirectories);
            string bgmDir = Path.Combine(output, "Bgm");
            string sfxDir = Path.Combine(output, "Sfx");

            var manifest = new PalAudioManifest
            {
                FormatVersion = 2,
                BundleSha256 = package.ManifestSha256,
                EmptyBgmIds = package.EmptyBgmIds,
                EmptySfxIds = package.EmptySfxIds,
            };

            foreach (var source in package.ArchiveSources)
            {
                manifest.ArchiveSources.Add(new Godot.Collections.Dictionary
                {
                    ["archive"] = source.Archive,
                    ["byteLength"] = source.ByteLength,
                    ["sha256"] = source.Sha256,
                    ["chunkCount"] = source.ChunkCount,
                });
            }

            if (package.BgmEntries.Count > 0)
                CreateOwnedDirectory(bgmDir, createdDirectories);

            foreach (var entry in package.BgmEntries)
            {
                string fileName = $"bgm_{entry.Id:D4}.res";
                string streamUri = $"{outputUri}/Bgm/{fileName}";
                string diskPath = Path.Combine(bgmDir, fileName);

                bool isRix = string.Equals(entry.Format, "rix", StringComparison.Ordinal);
                if (isRix)
                {
                    var track = new PalRixTrack
                    {
                        TrackId = entry.Id,
                        SampleRate = entry.SampleRate,
                        RixBytes = entry.PayloadBytes,
                        SourceArchive = entry.SourceArchive,
                        SourceSha256 = entry.SourceSha256,
                    };
                    Require(ResourceSaver.Save(track, streamUri, ResourceSaver.SaverFlags.Compress) == Error.Ok,
                        "could not save native BGM PalRixTrack: " + streamUri);
                }
                else
                {
                    var stream = BuildAudioStreamWav(entry);
                    Require(ResourceSaver.Save(stream, streamUri, ResourceSaver.SaverFlags.Compress) == Error.Ok,
                        "could not save native BGM AudioStreamWav: " + streamUri);
                }
                publishedFiles.Add(diskPath);

                manifest.BgmTracks.Add(new PalAudioTrackRecord
                {
                    TrackId = entry.Id,
                    StreamUri = streamUri,
                    SampleRate = entry.SampleRate,
                    SampleCount = entry.SampleCount,
                    LoopEnabled = entry.LoopForward,
                    LoopBeginSample = entry.LoopBeginSample,
                    LoopEndSample = entry.LoopEndSample,
                    SourceArchive = entry.SourceArchive,
                    SourceSha256 = entry.SourceSha256,
                    WavSha256 = entry.PayloadSha256,
                    Format = isRix ? "rix" : "wav",
                });
                manifest.BgmStreamUris[entry.Id] = streamUri;
            }

            if (package.SfxEntries.Count > 0)
                CreateOwnedDirectory(sfxDir, createdDirectories);

            var expectedSfxQoa = new Dictionary<int, byte[]>(package.SfxEntries.Count);
            foreach (var entry in package.SfxEntries)
            {
                string fileName = $"sfx_{entry.Id:D4}.res";
                string streamUri = $"{outputUri}/Sfx/{fileName}";
                string diskPath = Path.Combine(sfxDir, fileName);

                Require(entry.SampleCount > 0, $"SFX {entry.Id}: QOA requires at least one sample");
                byte[] qoaBytes = QoaEncoder.EncodeMono16Pcm(entry.PayloadBytes, entry.SampleRate);
                expectedSfxQoa[entry.Id] = qoaBytes;

                var stream = BuildQoaAudioStreamWav(entry, qoaBytes);
                Require(ResourceSaver.Save(stream, streamUri, ResourceSaver.SaverFlags.Compress) == Error.Ok,
                    "could not save native SFX AudioStreamWav: " + streamUri);
                publishedFiles.Add(diskPath);

                manifest.SfxTracks.Add(new PalAudioTrackRecord
                {
                    TrackId = entry.Id,
                    StreamUri = streamUri,
                    SampleRate = entry.SampleRate,
                    SampleCount = entry.SampleCount,
                    LoopEnabled = entry.LoopForward,
                    LoopBeginSample = entry.LoopBeginSample,
                    LoopEndSample = entry.LoopEndSample,
                    SourceArchive = entry.SourceArchive,
                    SourceSha256 = entry.SourceSha256,
                    WavSha256 = entry.PayloadSha256,
                    Format = "qoa",
                });
                manifest.SfxStreamUris[entry.Id] = streamUri;
            }

            string manifestUri = $"{outputUri}/PalAudioManifest.tres";
            string manifestDiskPath = Path.Combine(output, "PalAudioManifest.tres");
            Require(ResourceSaver.Save(manifest, manifestUri) == Error.Ok, "could not save PalAudioManifest.tres: " + manifestUri);
            publishedFiles.Add(manifestDiskPath);

            RequireOutputPublished(output, publishedFiles);

            // Checked readback through the production loader before reporting success.
            var verified = NativeAudioManifest.Load(manifestUri);
            Require(verified.BgmTracksById.Count == package.BgmEntries.Count, "BGM readback count mismatch");
            Require(verified.SfxTracksById.Count == package.SfxEntries.Count, "SFX readback count mismatch");
            foreach (var entry in package.BgmEntries)
            {
                if (string.Equals(entry.Format, "rix", StringComparison.Ordinal))
                {
                    var loadedRix = verified.LoadBgmRixTrack(entry.Id);
                    Require(loadedRix is not null && loadedRix.RixBytes.SequenceEqual(entry.PayloadBytes),
                        $"BGM {entry.Id} RIX readback mismatch");
                }
                else
                {
                    var loaded = verified.LoadBgmStream(entry.Id);
                    Require(loaded is not null && loaded.Data.SequenceEqual(entry.PayloadBytes),
                        $"BGM {entry.Id} PCM readback mismatch");
                }
            }
            foreach (var entry in package.SfxEntries)
            {
                var loaded = verified.LoadSfxStream(entry.Id);
                Require(loaded is not null
                    && loaded.Format == AudioStreamWav.FormatEnum.Qoa
                    && loaded.Data.SequenceEqual(expectedSfxQoa[entry.Id]),
                    $"SFX {entry.Id} QOA readback mismatch");
            }

            RequireInputUnchanged(input, inputState);
            RequireOutputPublished(output, publishedFiles);

            return new PrepareAudioResult(manifestUri, package.BgmEntries.Count, package.SfxEntries.Count, package.ManifestSha256);
        }
        catch
        {
            foreach (string file in publishedFiles)
            {
                try
                {
                    PreparationPathSafety.CheckNoReparse(file, allowMissing: true);
                    if (File.Exists(file)) File.Delete(file);
                }
                catch { }
            }
            for (int i = createdDirectories.Count - 1; i >= 0; i--)
            {
                try
                {
                    PreparationPathSafety.CheckNoReparse(createdDirectories[i], allowMissing: true);
                    if (Directory.Exists(createdDirectories[i])) Directory.Delete(createdDirectories[i], false);
                }
                catch { }
            }
            throw;
        }
    }

    private static AudioStreamWav BuildAudioStreamWav(AudioTrackInput entry) => new()
    {
        Format = AudioStreamWav.FormatEnum.Format16Bits,
        Stereo = false,
        MixRate = entry.SampleRate,
        Data = entry.PayloadBytes,
        LoopMode = entry.LoopForward ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled,
        LoopBegin = entry.LoopForward ? entry.LoopBeginSample : 0,
        LoopEnd = entry.LoopForward ? entry.LoopEndSample : 0,
    };

    private static AudioStreamWav BuildQoaAudioStreamWav(AudioTrackInput entry, byte[] qoaBytes) => new()
    {
        Format = AudioStreamWav.FormatEnum.Qoa,
        Stereo = false,
        MixRate = entry.SampleRate,
        Data = qoaBytes,
        LoopMode = entry.LoopForward ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled,
        LoopBegin = entry.LoopForward ? entry.LoopBeginSample : 0,
        LoopEnd = entry.LoopForward ? entry.LoopEndSample : 0,
    };

    private sealed record ArchiveSourceInput(string Archive, long ByteLength, string Sha256, int ChunkCount);
    private sealed record AudioTrackInput(
        int Id,
        string Format,
        string PayloadPath,
        int SampleRate,
        int SampleCount,
        bool LoopForward,
        int LoopBeginSample,
        int LoopEndSample,
        string SourceArchive,
        string SourceSha256,
        string PayloadSha256,
        byte[] PayloadBytes);
    private sealed record AudioPackage(
        string ManifestSha256,
        List<ArchiveSourceInput> ArchiveSources,
        List<AudioTrackInput> BgmEntries,
        List<AudioTrackInput> SfxEntries,
        int[] EmptyBgmIds,
        int[] EmptySfxIds);

    private static AudioPackage ReadPackage(string input)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(input, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            files.Add(Relative(input, path), path);

        long totalBytes = 0;
        byte[] ReadFile(string relative)
        {
            if (!files.TryGetValue(relative, out string? full))
                throw new InvalidDataException(relative + " is missing from the audio package");
            using FileStream lease = PreparationPathSafety.OpenStableRead(full);
            Require(lease.Length <= MaximumPackageBytes, relative + " exceeds the audio package size limit");
            totalBytes += lease.Length;
            Require(totalBytes <= MaximumPackageBytes, "audio package exceeds the 4 GiB preparation limit");
            byte[] bytes = new byte[checked((int)lease.Length)];
            lease.ReadExactly(bytes);
            return bytes;
        }

        byte[] manifestBytes = ReadFile("audio-manifest.json");
        string manifestSha = Sha256Hex(manifestBytes);
        using var doc = ParseJson(manifestBytes, "audio-manifest.json");
        JsonElement root = doc.RootElement;
        Require(root.ValueKind == JsonValueKind.Object, "audio-manifest.json root must be a JSON object");

        int formatVersion = GetRequiredInt(root, "formatVersion", "audio-manifest.json", 1, 2);
        Require(formatVersion is 1 or 2, "audio-manifest.json formatVersion must be 1 or 2");
        string command = GetRequiredString(root, "command", "audio-manifest.json");
        Require(string.Equals(command, "export-audio", StringComparison.Ordinal), "audio-manifest.json command must be export-audio");

        var archiveSources = new List<ArchiveSourceInput>();
        if (root.TryGetProperty("sources", out JsonElement sourcesEl) && sourcesEl.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty prop in sourcesEl.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                string archive = GetRequiredString(prop.Value, "archive", $"sources.{prop.Name}");
                long byteLength = GetRequiredLong(prop.Value, "byteLength", $"sources.{prop.Name}", 0, long.MaxValue);
                string sha = GetRequiredHex64(prop.Value, "sha256", $"sources.{prop.Name}");
                int chunkCount = GetRequiredInt(prop.Value, "chunkCount", $"sources.{prop.Name}", 0, int.MaxValue);
                archiveSources.Add(new ArchiveSourceInput(archive, byteLength, sha, chunkCount));
            }
        }

        var bgmEntries = ReadTrackArray(root, "bgm", ReadFile, isBgm: true);
        var sfxEntries = ReadTrackArray(root, "sfx", ReadFile, isBgm: false);
        Require(bgmEntries.Count > 0 || sfxEntries.Count > 0, "audio-manifest.json must declare at least one BGM or SFX track");

        int[] emptyBgmIds = ReadIntArray(root, "emptyBgmIds");
        int[] emptySfxIds = ReadIntArray(root, "emptySfxIds");

        return new AudioPackage(manifestSha, archiveSources, bgmEntries, sfxEntries, emptyBgmIds, emptySfxIds);
    }

    private static List<AudioTrackInput> ReadTrackArray(
        JsonElement root,
        string propertyName,
        Func<string, byte[]> readFile,
        bool isBgm)
    {
        var result = new List<AudioTrackInput>();
        if (!root.TryGetProperty(propertyName, out JsonElement arrayEl))
            return result;

        Require(arrayEl.ValueKind == JsonValueKind.Array, $"audio-manifest.json.{propertyName} must be an array");
        var seenIds = new HashSet<int>();
        int ordinal = 0;
        foreach (JsonElement item in arrayEl.EnumerateArray())
        {
            string ctx = $"audio-manifest.json.{propertyName}[{ordinal++}]";
            Require(item.ValueKind == JsonValueKind.Object, ctx + " must be an object");

            int id = GetRequiredInt(item, "id", ctx, 0, ushort.MaxValue);
            Require(seenIds.Add(id), $"{ctx}: duplicate id {id}");

            string format = GetRequiredString(item, "format", ctx);
            if (string.Equals(format, "rix", StringComparison.Ordinal))
            {
                Require(isBgm, $"{ctx}: format 'rix' is only supported for BGM tracks");
                string rixPath = GetRequiredString(item, "rixPath", ctx);
                Require(!rixPath.StartsWith('/') && !rixPath.Contains("..", StringComparison.Ordinal) && !rixPath.Contains('\\'),
                    $"{ctx}: invalid relative rixPath '{rixPath}'");
                int sampleRate = GetRequiredInt(item, "sampleRate", ctx, 1, 192000);
                string sourceArchive = GetRequiredString(item, "sourceArchive", ctx);
                string sourceSha256 = GetRequiredHex64(item, "sourceSha256", ctx);
                string rixSha256 = GetRequiredHex64(item, "rixSha256", ctx);

                byte[] rixBytes = readFile(rixPath);
                string actualSha = Sha256Hex(rixBytes);
                Require(string.Equals(actualSha, rixSha256, StringComparison.Ordinal),
                    $"{ctx}: rixSha256 mismatch for '{rixPath}'");
                try
                {
                    RixSequencer.Validate(rixBytes);
                }
                catch (InvalidDataException error)
                {
                    // Never echo an arbitrary sourceArchive from the input manifest.
                    string archive = string.Equals(sourceArchive, "mus.mkf", StringComparison.OrdinalIgnoreCase) ? "mus.mkf" : "BGM";
                    throw new InvalidDataException($"{ctx}: {archive}: chunk {id}: {error.Message}", error);
                }

                result.Add(new AudioTrackInput(
                    id, "rix", rixPath, sampleRate, 0, true, 0, 0,
                    sourceArchive, sourceSha256, rixSha256, rixBytes));
                continue;
            }

            Require(string.Equals(format, "pcm_s16le", StringComparison.Ordinal), $"{ctx}: format must be 'pcm_s16le' or 'rix'");
            string wavPath = GetRequiredString(item, "wavPath", ctx);
            Require(!wavPath.StartsWith('/') && !wavPath.Contains("..", StringComparison.Ordinal) && !wavPath.Contains('\\'),
                $"{ctx}: invalid relative wavPath '{wavPath}'");

            int wavSampleRate = GetRequiredInt(item, "sampleRate", ctx, 1, 192000);
            int channels = GetRequiredInt(item, "channels", ctx, 1, 1);
            int bitsPerSample = GetRequiredInt(item, "bitsPerSample", ctx, 16, 16);
            int sampleCount = GetRequiredInt(item, "sampleCount", ctx, 0, int.MaxValue / 2);

            bool loopForward = false;
            int loopBegin = 0, loopEnd = 0;
            if (item.TryGetProperty("loop", out JsonElement loopEl) && loopEl.ValueKind == JsonValueKind.Object)
            {
                string mode = GetRequiredString(loopEl, "mode", ctx + ".loop");
                Require(mode is "forward" or "none", $"{ctx}.loop.mode must be 'forward' or 'none'");
                loopForward = mode == "forward";
                loopBegin = GetRequiredInt(loopEl, "beginSample", ctx + ".loop", 0, sampleCount);
                loopEnd = GetRequiredInt(loopEl, "endSample", ctx + ".loop", loopBegin, sampleCount);
            }

            string wavSourceArchive = GetRequiredString(item, "sourceArchive", ctx);
            string wavSourceSha256 = GetRequiredHex64(item, "sourceSha256", ctx);
            string wavSha256 = GetRequiredHex64(item, "wavSha256", ctx);

            byte[] wavBytes = readFile(wavPath);
            string actualWavSha = Sha256Hex(wavBytes);
            Require(string.Equals(actualWavSha, wavSha256, StringComparison.Ordinal),
                $"{ctx}: wavSha256 mismatch for '{wavPath}'");

            byte[] pcmBytes = DecodeAndVerifyMono16Wav(wavBytes, wavSampleRate, sampleCount, wavPath);
            _ = channels;
            _ = bitsPerSample;

            result.Add(new AudioTrackInput(
                id, "pcm_s16le", wavPath, wavSampleRate, sampleCount, loopForward, loopBegin, loopEnd,
                wavSourceArchive, wavSourceSha256, wavSha256, pcmBytes));
        }

        return result;
    }

    private static byte[] DecodeAndVerifyMono16Wav(byte[] wavBytes, int expectedSampleRate, int expectedSampleCount, string wavPath)
    {
        Require(wavBytes.Length >= 44, $"{wavPath}: WAV file too short ({wavBytes.Length} bytes)");
        Require(Encoding.ASCII.GetString(wavBytes, 0, 4) == "RIFF" && Encoding.ASCII.GetString(wavBytes, 8, 4) == "WAVE",
            $"{wavPath}: invalid RIFF/WAVE header");

        bool foundFmt = false;
        byte[]? pcmData = null;
        int offset = 12;
        while (offset + 8 <= wavBytes.Length)
        {
            string chunkId = Encoding.ASCII.GetString(wavBytes, offset, 4);
            int chunkSize = BinaryPrimitives.ReadInt32LittleEndian(wavBytes.AsSpan(offset + 4, 4));
            offset += 8;
            Require(chunkSize >= 0 && offset + chunkSize <= wavBytes.Length, $"{wavPath}: truncated WAV chunk '{chunkId}'");

            if (chunkId == "fmt ")
            {
                Require(chunkSize >= 16, $"{wavPath}: fmt chunk too short");
                short audioFormat = BinaryPrimitives.ReadInt16LittleEndian(wavBytes.AsSpan(offset, 2));
                short channels = BinaryPrimitives.ReadInt16LittleEndian(wavBytes.AsSpan(offset + 2, 2));
                int sampleRate = BinaryPrimitives.ReadInt32LittleEndian(wavBytes.AsSpan(offset + 4, 4));
                short bitsPerSample = BinaryPrimitives.ReadInt16LittleEndian(wavBytes.AsSpan(offset + 14, 2));

                Require(audioFormat == 1, $"{wavPath}: WAV format must be PCM (1), got {audioFormat}");
                Require(channels == 1, $"{wavPath}: WAV channels must be mono (1), got {channels}");
                Require(bitsPerSample == 16, $"{wavPath}: WAV bitsPerSample must be 16, got {bitsPerSample}");
                Require(sampleRate == expectedSampleRate, $"{wavPath}: WAV sampleRate ({sampleRate}) does not match manifest ({expectedSampleRate})");
                foundFmt = true;
            }
            else if (chunkId == "data")
            {
                pcmData = new byte[chunkSize];
                Buffer.BlockCopy(wavBytes, offset, pcmData, 0, chunkSize);
            }

            offset += chunkSize;
            if ((chunkSize & 1) != 0 && offset < wavBytes.Length)
                offset++;
        }

        Require(foundFmt, $"{wavPath}: missing WAV fmt chunk");
        Require(pcmData is not null, $"{wavPath}: missing WAV data chunk");
        Require(pcmData.Length == expectedSampleCount * 2,
            $"{wavPath}: WAV data byte length ({pcmData.Length}) does not match sampleCount * 2 ({expectedSampleCount * 2})");
        return pcmData;
    }

    private static int[] ReadIntArray(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement el) || el.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<int>();
        foreach (JsonElement item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int val))
                list.Add(val);
        }
        return list.ToArray();
    }

    private static JsonDocument ParseJson(byte[] bytes, string label)
    {
        try
        {
            string text = new UTF8Encoding(false, true).GetString(bytes);
            return JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
        }
        catch (Exception e) { throw new InvalidDataException($"{label}: invalid UTF-8 JSON ({e.Message})"); }
    }

    private static int GetRequiredInt(JsonElement obj, string name, string ctx, int min, int max)
    {
        int val = 0;
        Require(obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out val),
            $"{ctx}.{name} must be an integer");
        Require(val >= min && val <= max, $"{ctx}.{name} ({val}) out of range [{min}..{max}]");
        return val;
    }

    private static long GetRequiredLong(JsonElement obj, string name, string ctx, long min, long max)
    {
        long val = 0;
        Require(obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out val),
            $"{ctx}.{name} must be an integer");
        Require(val >= min && val <= max, $"{ctx}.{name} ({val}) out of range [{min}..{max}]");
        return val;
    }

    private static string GetRequiredString(JsonElement obj, string name, string ctx)
    {
        Require(obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String,
            $"{ctx}.{name} must be a string");
        return el.GetString()!;
    }

    private static string GetRequiredHex64(JsonElement obj, string name, string ctx)
    {
        string value = GetRequiredString(obj, name, ctx);
        Require(value.Length == 64 && value.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')),
            $"{ctx}.{name} must be 64 lowercase hex characters");
        return value;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void ValidatePaths(string input, string output, string assets)
    {
        string project = Normalize(ProjectSettings.GlobalizePath("res://"));
        Require(IsInside(output, assets) && !SamePath(output, assets), "native audio output must be a subdirectory under project Assets");
        Require(!IsInside(input, project), "audio package input must be outside src/Pal.Game");
        Require(!IsInside(output, input) && !IsInside(input, output), "audio package input and output must not overlap");
        PreparationPathSafety.CheckNoReparse(input, allowMissing: false);
        PreparationPathSafety.CheckTreeNoReparse(input);
        PreparationPathSafety.CheckNoReparse(output, allowMissing: true);
        Require(Directory.Exists(input), "audio package input directory does not exist");
    }

    private static void CheckOutput(string output)
    {
        Require(!File.Exists(output), "audio output path is an existing file");
        if (Directory.Exists(output))
        {
            Require(!Directory.EnumerateFileSystemEntries(output).Any(),
                "audio output directory must be new or empty; no overwrite is supported");
        }
    }

    private static void CreateOwnedDirectory(string directory, List<string> createdDirectories)
    {
        if (Directory.Exists(directory)) return;
        Directory.CreateDirectory(directory);
        createdDirectories.Add(directory);
    }

    private static Dictionary<string, string> SnapshotInput(string input)
    {
        var snap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(input, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            snap[Relative(input, path)] = Sha256Hex(File.ReadAllBytes(path));
        return snap;
    }

    private static void RequireInputUnchanged(string input, Dictionary<string, string> before)
    {
        var after = SnapshotInput(input);
        Require(before.Count == after.Count && before.All(kv => after.TryGetValue(kv.Key, out string? v) && v == kv.Value),
            "audio package input changed during preparation");
    }

    private static void RequireOutputPublished(string output, List<string> publishedFiles)
    {
        PreparationPathSafety.CheckTreeNoReparse(output);
        foreach (string file in publishedFiles)
            Require(File.Exists(file), "expected published audio file is missing: " + file);
    }

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    private static bool SamePath(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool IsInside(string child, string parent)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return child.Equals(parent, cmp) || child.StartsWith(parent + Path.DirectorySeparatorChar, cmp);
    }

    private static void Require([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
