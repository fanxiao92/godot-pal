using System.Security.Cryptography;
using System.Text;
using Pal.Extract.Tests;

namespace Pal.Build.Tests.Fixtures;

internal static class SyntheticAssetPack
{
    internal sealed record Entry(string Path, byte[] Data, uint Flags = 0, ulong? Offset = null, ulong? Size = null);

    public static void Write(string directory, string name, string signature,
        Action<List<Entry>>? edit = null, string? kind = null)
    {
        kind ??= name.Split('-')[0];
        string manifest = $"[gd_resource type=\"Resource\" format=3]\n\n[resource]\nPackKind = \"{kind}\"\nPrepareSignature = \"{signature}\"\n";
        var entries = new List<Entry>
        {
            new($"res://Assets/Packs/pal-{name}.manifest.tres", Encoding.UTF8.GetBytes(manifest)),
        };
        string[] markers = name switch
        {
            "assets" => ["World/WorldManifest.res", "CampaignData/PalCampaignData.res", "Cutscenes/PalCutsceneManifest.res"],
            "audio" => ["Audio/PalAudioManifest.res"],
            _ => [],
        };
        foreach (string marker in markers)
            entries.Add(new("Assets/" + marker, GodotBinaryFixture.CompressedResource()));
        edit?.Invoke(entries);

        // GDPC v2: 96-byte header, count, then 40 fixed bytes plus padded path per entry.
        static int PathSize(string path) => (Encoding.UTF8.GetByteCount(path) + 3) & ~3;
        Directory.CreateDirectory(directory);
        using var writer = new BinaryWriter(File.Create(Path.Combine(directory, $"pal-{name}.pck")));
        writer.Write("GDPC"u8);
        writer.Write(2u);
        writer.Write(4u);
        writer.Write(7u);
        writer.Write(2u);
        writer.Write(0u);
        writer.Write((ulong)(100 + entries.Sum(e => 40 + PathSize(e.Path))));
        writer.Write(new byte[64]);
        writer.Write(entries.Count);
        ulong offset = 0;
        foreach (var entry in entries)
        {
            var path = new byte[PathSize(entry.Path)];
            Encoding.UTF8.GetBytes(entry.Path, path);
            writer.Write(path.Length);
            writer.Write(path);
            writer.Write(entry.Offset ?? offset);
            writer.Write(entry.Size ?? (ulong)entry.Data.Length);
            writer.Write(MD5.HashData(entry.Data));
            writer.Write(entry.Flags);
            offset += (ulong)entry.Data.Length;
        }
        foreach (var entry in entries) writer.Write(entry.Data);
    }
}
