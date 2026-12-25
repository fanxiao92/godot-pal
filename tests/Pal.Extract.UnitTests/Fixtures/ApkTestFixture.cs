using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Pal.Extract.Tests;

/// <summary>Pure in-memory synthetic APK builder supporting v1 JAR signatures, v2/v3 APK Signing Blocks, and nested GDPC .pck entries.</summary>
internal static class ApkTestFixture
{
    public const uint ApkSigSchemeV2Id = 0x7109871au;
    public const uint ApkSigSchemeV3Id = 0xf05368c0u;

    public static readonly string[] CleanShellEntries =
    [
        "AndroidManifest.xml",
        "classes.dex",
        "resources.arsc",
        "lib/arm64-v8a/libgodot_android.so",
        "assets/project.binary",
        "assets/Scenes/Main.tscn",
        "assets/Scripts/GameStartup.cs",
        "assets/.godot/exported/133200997/export-abc-Main.scn",
        "assets/data_Pal.Game_android_arm64/Pal.Game.dll",
        "assets/data_Pal.Game_android_arm64/Pal.Core.dll",
        "assets/data_Pal.Game_android_arm64/GodotSharp.dll",
    ];

    public static readonly string[] CleanEmbeddedCoreAssetEntries =
    [
        "assets/Assets/Dialogue/Dialogue/Font.res",
        "assets/Assets/Dialogue/Dialogue/Language.zh-Hans.res",
        "assets/Assets/Dialogue/Dialogue/Prompt-00.res",
        "assets/Assets/Dialogue/Dialogue/Prompt-01.res",
        "assets/Assets/Dialogue/Dialogue/Prompt-02.res",
        "assets/Assets/World/WorldManifest.res",
        "assets/Assets/Audio/PalAudioManifest.res",
        "assets/Assets/Cutscenes/PalCutsceneManifest.res",
        "assets/Assets/CampaignData/PalCampaignData.res",
        "assets/Assets/UiSprite/Sprites/9.res",
        "assets/Assets/EffectSprite/Sprites/10.res",
        "assets/Assets/FireEffects/Sprites/0.res",
        "assets/Assets/FighterSprites/Sprites/0.res",
        "assets/Assets/EnemySprites/Sprites/0.res",
        "assets/Assets/ItemBitmaps/Sprites/0.res",
    ];

    public static MemoryStream BuildApkStream(
        IReadOnlyList<string> entries,
        IReadOnlyDictionary<string, byte[]>? customPayloads = null,
        bool includeV1Signature = false,
        uint[]? signingBlockSchemeIds = null)
    {
        var rawZipStream = new MemoryStream();
        using (var archive = new ZipArchive(rawZipStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string entryName in entries)
            {
                var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression);
                using var s = entry.Open();
                if (customPayloads is not null && customPayloads.TryGetValue(entryName, out byte[]? payload))
                {
                    s.Write(payload);
                }
                else
                {
                    s.WriteByte(0x42);
                }
            }

            if (includeV1Signature)
            {
                WriteSmallEntry(archive, "META-INF/MANIFEST.MF", "Manifest-Version: 1.0\n");
                WriteSmallEntry(archive, "META-INF/CERT.SF", "Signature-Version: 1.0\n");
                WriteSmallEntry(archive, "META-INF/CERT.RSA", "FAKE-PKCS7-SIGNATURE");
            }
        }

        byte[] zipBytes = rawZipStream.ToArray();
        if (signingBlockSchemeIds is { Length: > 0 })
        {
            zipBytes = InjectApkSigningBlock(zipBytes, signingBlockSchemeIds);
        }

        return new MemoryStream(zipBytes, writable: false);
    }

    public static byte[] InjectApkSigningBlock(byte[] zipBytes, IReadOnlyList<uint> schemeIds)
    {
        int eocdOffset = FindEocdOffset(zipBytes);
        if (eocdOffset < 0)
            throw new InvalidOperationException("Synthetic ZIP is missing EOCD record.");

        uint centralDirOffset = BinaryPrimitives.ReadUInt32LittleEndian(zipBytes.AsSpan(eocdOffset + 16, 4));

        using var pairsMs = new MemoryStream();
        using (var bw = new BinaryWriter(pairsMs, Encoding.UTF8, leaveOpen: true))
        {
            foreach (uint schemeId in schemeIds)
            {
                byte[] dummyValue = [0x01, 0x02, 0x03, 0x04];
                bw.Write((ulong)(4 + dummyValue.Length));
                bw.Write(schemeId);
                bw.Write(dummyValue);
            }
        }

        byte[] pairsBytes = pairsMs.ToArray();
        ulong sizeOfBlock = (ulong)(pairsBytes.Length + 8 + 16);

        using var blockMs = new MemoryStream();
        using (var bw = new BinaryWriter(blockMs, Encoding.UTF8, leaveOpen: true))
        {
            bw.Write(sizeOfBlock);
            bw.Write(pairsBytes);
            bw.Write(sizeOfBlock);
            bw.Write(Encoding.ASCII.GetBytes("APK Sig Block 42"));
        }

        byte[] blockBytes = blockMs.ToArray();
        byte[] output = new byte[zipBytes.Length + blockBytes.Length];
        Buffer.BlockCopy(zipBytes, 0, output, 0, (int)centralDirOffset);
        Buffer.BlockCopy(blockBytes, 0, output, (int)centralDirOffset, blockBytes.Length);
        Buffer.BlockCopy(zipBytes, (int)centralDirOffset, output, (int)centralDirOffset + blockBytes.Length, zipBytes.Length - (int)centralDirOffset);

        int newEocdOffset = eocdOffset + blockBytes.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(
            output.AsSpan(newEocdOffset + 16, 4),
            centralDirOffset + (uint)blockBytes.Length);

        return output;
    }

    private static int FindEocdOffset(byte[] zipBytes)
    {
        int minOffset = Math.Max(0, zipBytes.Length - 22 - 65535);
        for (int i = zipBytes.Length - 22; i >= minOffset; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(zipBytes.AsSpan(i, 4)) == 0x06054b50u)
            {
                ushort commentLen = BinaryPrimitives.ReadUInt16LittleEndian(zipBytes.AsSpan(i + 20, 2));
                if (i + 22 + commentLen == zipBytes.Length)
                    return i;
            }
        }
        return -1;
    }

    private static void WriteSmallEntry(ZipArchive archive, string name, string text)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        using var s = entry.Open();
        s.Write(Encoding.UTF8.GetBytes(text));
    }
}
