using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using Godot;
using Pal.Core.Audio;
using Pal.Core.Collections;
using Pal.Game.Resources;

namespace Pal.Game.Profiles;

/// <summary>Checked runtime loader for native PalAudioManifest.tres and binary AudioStreamWav (.res) tracks.
/// Strictly obeys the 3-stage unidirectional pipeline (zero MKF, zero offline JSON, CacheMode.IgnoreDeep)
/// and bounds cached BGM/SFX streams with LRU eviction so evicted tracks reload cleanly on demand.</summary>
public sealed class NativeAudioManifest
{
    public const int DefaultMaxCachedBgmTracks = 6;
    public const int DefaultMaxCachedSfxTracks = 64;
    public const long DefaultMaxCachedSfxBytes = 16 * 1024 * 1024;

    private enum TrackKind { Bgm, Sfx }

    private static string TrackLabel(TrackKind kind) => kind == TrackKind.Sfx ? "SFX" : "BGM";

    private readonly BoundedLruCache<int, Resource> loadedBgmStreams;
    private readonly BoundedLruCache<int, AudioStreamWav> loadedSfxStreams;

    public string ManifestUri { get; }
    public PalAudioManifest Manifest { get; }
    public IReadOnlyDictionary<int, PalAudioTrackRecord> BgmTracksById { get; }
    public IReadOnlyDictionary<int, PalAudioTrackRecord> SfxTracksById { get; }

    public int MaxCachedBgmTracks
    {
        get => loadedBgmStreams.MaxEntries;
        set => loadedBgmStreams.MaxEntries = value;
    }

    public int MaxCachedSfxTracks
    {
        get => loadedSfxStreams.MaxEntries;
        set => loadedSfxStreams.MaxEntries = value;
    }

    public long MaxCachedSfxBytes
    {
        get => loadedSfxStreams.MaxBytes!.Value;
        set => loadedSfxStreams.MaxBytes = value;
    }

    public int CachedBgmCount => loadedBgmStreams.Count;
    public int CachedSfxCount => loadedSfxStreams.Count;
    public long CachedSfxBytes => loadedSfxStreams.TotalBytes;
    public int BgmEvictionCount => loadedBgmStreams.EvictionCount;
    public int SfxEvictionCount => loadedSfxStreams.EvictionCount;

    private NativeAudioManifest(
        string manifestUri,
        PalAudioManifest manifest,
        Dictionary<int, PalAudioTrackRecord> bgmTracksById,
        Dictionary<int, PalAudioTrackRecord> sfxTracksById,
        int maxCachedBgmTracks,
        int maxCachedSfxTracks,
        long maxCachedSfxBytes)
    {
        ManifestUri = manifestUri;
        Manifest = manifest;
        BgmTracksById = bgmTracksById;
        SfxTracksById = sfxTracksById;
        loadedBgmStreams = new BoundedLruCache<int, Resource>(maxCachedBgmTracks);
        loadedSfxStreams = new BoundedLruCache<int, AudioStreamWav>(maxCachedSfxTracks, maxCachedSfxBytes);
    }

    public static NativeAudioManifest Load(string manifestUri) =>
        Load(manifestUri, DefaultMaxCachedBgmTracks, DefaultMaxCachedSfxTracks, DefaultMaxCachedSfxBytes);

    public static NativeAudioManifest Load(
        string manifestUri,
        int maxCachedBgmTracks,
        int maxCachedSfxTracks = DefaultMaxCachedSfxTracks,
        long maxCachedSfxBytes = DefaultMaxCachedSfxBytes)
    {
        NativeContentDependencies.ValidateUri(manifestUri);
        Require(ResourceLoader.Exists(manifestUri), manifestUri + ": native audio manifest missing; prepare audio resources explicitly");
        var manifest = ResourceLoader.Load(manifestUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PalAudioManifest;
        Require(manifest is not null, manifestUri + ": expected PalAudioManifest");
        Require(manifest.FormatVersion == 2, manifestUri + ": FormatVersion must be 2");
        Require(IsSha256(manifest.BundleSha256), manifestUri + ": BundleSha256 must be 64 lowercase hex characters");
        Require(manifest.BgmTracks is not null && manifest.SfxTracks is not null, manifestUri + ": BgmTracks and SfxTracks are required");
        Require(manifest.BgmStreamUris is not null && manifest.SfxStreamUris is not null, manifestUri + ": BgmStreamUris and SfxStreamUris are required");
        Require(manifest.BgmTracks.Count > 0 || manifest.SfxTracks.Count > 0, manifestUri + ": manifest must contain at least one BGM or SFX track");

        var bgmById = ValidateTrackCollection(manifest.BgmTracks, manifest.BgmStreamUris, manifestUri, TrackKind.Bgm);
        var sfxById = ValidateTrackCollection(manifest.SfxTracks, manifest.SfxStreamUris, manifestUri, TrackKind.Sfx);

        return new NativeAudioManifest(
            manifestUri,
            manifest,
            bgmById,
            sfxById,
            maxCachedBgmTracks,
            maxCachedSfxTracks,
            maxCachedSfxBytes);
    }

    public bool HasBgm(int musicId) => BgmTracksById.ContainsKey(musicId);

    public bool HasSfx(int soundId) => SfxTracksById.ContainsKey(soundId);

    public static bool IsRixTrack(PalAudioTrackRecord record) =>
        string.Equals(record.Format, "rix", StringComparison.Ordinal);

    public AudioStreamWav? LoadBgmStream(int musicId)
    {
        if (!BgmTracksById.TryGetValue(musicId, out var record) || IsRixTrack(record))
            return null;

        if (loadedBgmStreams.TryGet(musicId, out var cached))
            return cached as AudioStreamWav;

        var stream = LoadAndVerifyStream(record, TrackKind.Bgm);
        loadedBgmStreams.Set(musicId, stream, stream.Data?.Length ?? 0);
        return stream;
    }

    public PalRixTrack? LoadBgmRixTrack(int musicId)
    {
        if (!BgmTracksById.TryGetValue(musicId, out var record) || !IsRixTrack(record))
            return null;

        if (loadedBgmStreams.TryGet(musicId, out var cached))
            return cached as PalRixTrack;

        var track = LoadAndVerifyRixTrack(record);
        loadedBgmStreams.Set(musicId, track, track.RixBytes?.Length ?? 0);
        return track;
    }

    public AudioStreamWav? LoadSfxStream(int soundId)
    {
        if (!SfxTracksById.TryGetValue(soundId, out var record))
            return null;

        if (loadedSfxStreams.TryGet(soundId, out var cached))
            return cached;

        var stream = LoadAndVerifyStream(record, TrackKind.Sfx);
        loadedSfxStreams.Set(soundId, stream, stream.Data?.Length ?? 0);
        return stream;
    }

    public void ClearTransientCache()
    {
        loadedBgmStreams.Clear();
        loadedSfxStreams.Clear();
    }

    private static PalRixTrack LoadAndVerifyRixTrack(PalAudioTrackRecord record)
    {
        Require(ResourceLoader.Exists(record.StreamUri), $"{record.StreamUri}: missing native BGM PalRixTrack resource");
        var track = ResourceLoader.Load(record.StreamUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PalRixTrack;
        Require(track is not null, $"{record.StreamUri}: expected PalRixTrack");
        Require(track.TrackId == record.TrackId, $"{record.StreamUri}: TrackId mismatch ({track.TrackId} != {record.TrackId})");
        Require(track.SampleRate == record.SampleRate, $"{record.StreamUri}: SampleRate mismatch ({track.SampleRate} != {record.SampleRate})");
        Require(track.RixBytes is { Length: > 0 }, $"{record.StreamUri}: RixBytes must be non-empty");
        RixSequencer.Validate(track.RixBytes);
        return track;
    }

    private static AudioStreamWav LoadAndVerifyStream(PalAudioTrackRecord record, TrackKind trackKind)
    {
        Require(ResourceLoader.Exists(record.StreamUri), $"{record.StreamUri}: missing native {TrackLabel(trackKind)} AudioStreamWav resource");
        var stream = ResourceLoader.Load(record.StreamUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as AudioStreamWav;
        Require(stream is not null, $"{record.StreamUri}: expected AudioStreamWav");
        Require(!stream.Stereo, $"{record.StreamUri}: AudioStreamWav must be mono");
        Require(stream.MixRate == record.SampleRate, $"{record.StreamUri}: MixRate mismatch ({stream.MixRate} != {record.SampleRate})");

        if (trackKind == TrackKind.Sfx)
        {
            Require(stream.Format == AudioStreamWav.FormatEnum.Qoa, $"{record.StreamUri}: AudioStreamWav must use QOA format");
            QoaContainer.ValidateMonoContainer(stream.Data, record.SampleRate, record.SampleCount);
        }
        else
        {
            Require(stream.Format == AudioStreamWav.FormatEnum.Format16Bits, $"{record.StreamUri}: AudioStreamWav must be 16-bit PCM");
            Require(stream.Data is not null && stream.Data.Length == record.SampleCount * 2,
                $"{record.StreamUri}: PCM payload byte length mismatch ({stream.Data?.Length ?? 0} != {record.SampleCount * 2})");
        }

        if (record.LoopEnabled)
        {
            Require(stream.LoopMode == AudioStreamWav.LoopModeEnum.Forward, $"{record.StreamUri}: expected Forward loop mode");
            Require(stream.LoopBegin == record.LoopBeginSample && stream.LoopEnd == record.LoopEndSample,
                $"{record.StreamUri}: loop bounds mismatch ({stream.LoopBegin}..{stream.LoopEnd} != {record.LoopBeginSample}..{record.LoopEndSample})");
        }
        else
        {
            Require(stream.LoopMode == AudioStreamWav.LoopModeEnum.Disabled, $"{record.StreamUri}: expected Disabled loop mode");
        }
        return stream;
    }

    private static Dictionary<int, PalAudioTrackRecord> ValidateTrackCollection(
        Godot.Collections.Array<PalAudioTrackRecord> tracks,
        Godot.Collections.Dictionary<int, string> uriMap,
        string manifestUri,
        TrackKind trackKind)
    {
        string kind = TrackLabel(trackKind);
        var byId = new Dictionary<int, PalAudioTrackRecord>(tracks.Count);
        foreach (var record in tracks)
        {
            Require(record is not null, $"{manifestUri}: null {kind} track record");
            Require(record.TrackId >= 0, $"{manifestUri}: {kind} TrackId must be non-negative");
            Require(!byId.ContainsKey(record.TrackId), $"{manifestUri}: duplicate {kind} TrackId {record.TrackId}");
            Require(!string.IsNullOrWhiteSpace(record.StreamUri) && record.StreamUri.EndsWith(".res", StringComparison.Ordinal),
                $"{manifestUri}: {kind} track {record.TrackId} StreamUri must be a native .res resource");
            NativeContentDependencies.ValidateUri(record.StreamUri);
            Require(record.SampleRate > 0, $"{manifestUri}: {kind} track {record.TrackId} SampleRate must be positive");
            Require(record.SampleCount >= 0, $"{manifestUri}: {kind} track {record.TrackId} SampleCount must be non-negative");
            if (trackKind == TrackKind.Sfx)
            {
                Require(record.Format == "qoa", $"{manifestUri}: {kind} track {record.TrackId} must use QOA format");
                Require(record.SampleCount > 0, $"{manifestUri}: {kind} track {record.TrackId} must have samples");
            }
            Require(record.LoopBeginSample >= 0 && record.LoopEndSample >= record.LoopBeginSample && record.LoopEndSample <= record.SampleCount,
                $"{manifestUri}: {kind} track {record.TrackId} has invalid loop bounds ({record.LoopBeginSample}..{record.LoopEndSample} / {record.SampleCount})");
            Require(uriMap.TryGetValue(record.TrackId, out string? mappedUri) && string.Equals(mappedUri, record.StreamUri, StringComparison.Ordinal),
                $"{manifestUri}: {kind} track {record.TrackId} StreamUri does not match URI map");
            byId[record.TrackId] = record;
        }
        Require(uriMap.Count == byId.Count, $"{manifestUri}: {kind} URI map count ({uriMap.Count}) does not match track count ({byId.Count})");
        return byId;
    }

    private static bool IsSha256(string? value)
    {
        if (value is null || value.Length != 64) return false;
        foreach (char c in value)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                return false;
        }
        return true;
    }

    private static void Require([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
