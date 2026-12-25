using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ZstdSharp;

namespace Pal.Extract.Tests;

// Independent Godot 4 wire fixtures shared by reader, closure and staging tests.
internal static class GodotBinaryFixture
{
    public static byte[] CompressedResource() => WrapRscc(
        BuildRsrcBytes("Resource", null, [], [], [("", "Resource", [])], includeRsrcMagic: false),
        compressionMode: 2, blockSize: 64);

    public static byte[] PackManifest(string kind, string signature, bool compressed = true, string? root = null)
    {
        const string type = "PalAssetPackManifest";
        var fields = new List<(string, byte[])>
        {
            ("script", VariantObject(3, 0)),
            ("PackKind", VariantString(kind)),
            ("PrepareSignature", VariantString(signature)),
        };
        if (root is not null) fields.Add(("AssetRoot", VariantString(root)));
        byte[] data = BuildRsrcBytes("Resource", type, ["script", "PackKind", "PrepareSignature", "AssetRoot"],
            [Script(type)], [("", "Resource", fields.ToArray())], includeRsrcMagic: !compressed);
        return compressed ? WrapRscc(data, 2, 4096) : data;
    }

    public static byte[] Dialogue(string language = "zh-Hans")
    {
        byte[] rsrcBody = BuildRsrcBytes(
            includeRsrcMagic: false,
            rootType: "Resource",
            scriptClass: "PalDialogueLanguage",
            stringTable: ["FormatVersion", "Language", "Messages", "Words", "StartMessageId", "EndMessageId", "script", "Entries", "Text", "Kind"],
            extResources: [Script("PalDialogueMessageRange"), Script("PalDialogueMessageEntry"), Script("PalDialogueLanguage")],
            internalResources:
            [
                ("local://text", "Resource", [("script", VariantObject(3, 1)), ("Text", VariantString("对话"))]),
                ("local://clear", "Resource", [("script", VariantObject(3, 1)), ("Kind", VariantInt32(1))]),
                ("local://1", "Resource",
                [
                    ("script", VariantObject(3, 0)),
                    ("Entries", VariantArray(VariantInternalObject(0), VariantInternalObject(1))),
                    ("EndMessageId", VariantInt32(2)),
                ]),
                ("local://2", "Resource",
                [
                    ("script", VariantObject(3, 0)),
                    ("Entries", VariantArray(VariantInternalObject(0))),
                    ("StartMessageId", VariantInt32(10)),
                    ("EndMessageId", VariantInt32(12)),
                ]),
                ("", "Resource",
                [
                    ("script", VariantObject(3, 2)),
                    ("FormatVersion", VariantInt32(1)),
                    ("Language", VariantString(language)),
                    ("Messages", VariantArray(VariantInternalObject(2), VariantInternalObject(3))),
                    ("Words", VariantDictionary(
                        (VariantInt32(1), VariantString("李逍遥")),
                        (VariantInt32(2), VariantString("赵灵儿")))),
                ]),
            ]);

        return WrapRscc(rsrcBody, compressionMode: 2, blockSize: 4096);
    }

    public static byte[] Campaign()
    {
        byte[] rsrcBody = BuildRsrcBytes(
            includeRsrcMagic: false,
            rootType: "Resource",
            scriptClass: "PalCampaignData",
            stringTable: ["Stores", "StoreId", "Items", "script", "FormatVersion"],
            extResources: [Script("PalCampaignStore"), Script("PalCampaignData")],
            internalResources:
            [
                // Sub-resource 0: StoreId omitted by Godot because it equals default 0
                ("local://1", "Resource",
                [
                    ("script", VariantObject(3, 0)),
                    ("Items", VariantPackedInt32Array(101, 102)),
                ]),
                // Sub-resource 1: explicit StoreId = 5
                ("local://2", "Resource",
                [
                    ("script", VariantObject(3, 0)),
                    ("StoreId", VariantInt32(5)),
                    ("Items", VariantPackedInt32Array(201, 202, 203)),
                ]),
                // Main resource (index 2)
                ("", "Resource",
                [
                    ("script", VariantObject(3, 1)),
                    ("FormatVersion", VariantInt32(1)),
                    ("Stores", VariantArray(VariantInternalObject(0), VariantInternalObject(1))),
                ]),
            ]);

        return WrapRscc(rsrcBody, compressionMode: 2, blockSize: 4096);
    }

    public static (string Type, string Path, long Uid) Script(string name) =>
        ("Script", $"res://Scripts/Resources/{name}.cs", 123L);

    public static byte[] WrapRscc(byte[] uncompressedPayload, uint compressionMode, uint blockSize)
    {
        uint total = checked((uint)uncompressedPayload.Length);
        uint blockCount = (total / blockSize) + 1;
        var blocks = new List<byte[]>((int)blockCount);

        for (uint i = 0; i < blockCount; i++)
        {
            int offset = checked((int)(i * blockSize));
            int len = Math.Min((int)blockSize, Math.Max(0, uncompressedPayload.Length - offset));
            ReadOnlySpan<byte> slice = uncompressedPayload.AsSpan(offset, len);
            if (len == 0)
            {
                blocks.Add([]);
                continue;
            }

            if (compressionMode == 2)
            {
                using var compressor = new Compressor();
                blocks.Add(compressor.Wrap(slice).ToArray());
            }
            else if (compressionMode == 1)
            {
                using var zms = new MemoryStream();
                using (var z = new ZLibStream(zms, CompressionLevel.Optimal, leaveOpen: true))
                {
                    z.Write(slice);
                }
                blocks.Add(zms.ToArray());
            }
            else
            {
                throw new ArgumentOutOfRangeException(nameof(compressionMode));
            }
        }

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        bw.Write("RSCC"u8);
        bw.Write(compressionMode);
        bw.Write(blockSize);
        bw.Write(total);
        foreach (byte[] block in blocks) bw.Write(checked((uint)block.Length));
        foreach (byte[] block in blocks) bw.Write(block);
        bw.Write("RSCC"u8);
        return ms.ToArray();
    }

    public static byte[] BuildRsrcBytes(
        string rootType,
        string? scriptClass,
        string[] stringTable,
        (string Type, string Path, long Uid)[] extResources,
        (string Path, string ResType, (string Name, byte[] EncodedVariant)[] Properties)[] internalResources,
        uint formatVersion = 6,
        uint bigEndian = 0,
        bool includeRsrcMagic = true)
    {
        var stringIndex = new Dictionary<string, uint>(StringComparer.Ordinal);
        for (int i = 0; i < stringTable.Length; i++) stringIndex[stringTable[i]] = (uint)i;

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        if (includeRsrcMagic)
        {
            bw.Write("RSRC"u8);
        }

        bw.Write(bigEndian);
        bw.Write(0u); // use_real64 = false
        bw.Write(4u); // ver_major
        bw.Write(7u); // ver_minor
        bw.Write(formatVersion);
        WriteUnicodeString(bw, rootType);
        bw.Write(0UL); // importmd_ofs

        uint flags = 2u; // FORMAT_FLAG_UIDS
        if (!string.IsNullOrEmpty(scriptClass)) flags |= 8u; // FORMAT_FLAG_HAS_SCRIPT_CLASS
        bw.Write(flags);
        bw.Write(999L); // uid
        if (!string.IsNullOrEmpty(scriptClass)) WriteUnicodeString(bw, scriptClass);
        for (int i = 0; i < 11; i++) bw.Write(0u); // RESERVED_FIELDS

        bw.Write(checked((uint)stringTable.Length));
        foreach (string s in stringTable) WriteUnicodeString(bw, s);

        bw.Write(checked((uint)extResources.Length));
        foreach (var ext in extResources)
        {
            WriteUnicodeString(bw, ext.Type);
            WriteUnicodeString(bw, ext.Path);
            bw.Write(ext.Uid);
        }

        bw.Write(checked((uint)internalResources.Length));
        long[] offsetPositions = new long[internalResources.Length];
        for (int i = 0; i < internalResources.Length; i++)
        {
            WriteUnicodeString(bw, internalResources[i].Path);
            offsetPositions[i] = ms.Position;
            bw.Write(0UL); // placeholder
        }

        for (int i = 0; i < internalResources.Length; i++)
        {
            long bodyOffset = ms.Position;
            ms.Position = offsetPositions[i];
            bw.Write(checked((ulong)bodyOffset));
            ms.Position = bodyOffset;

            WriteUnicodeString(bw, internalResources[i].ResType);
            bw.Write(checked((uint)internalResources[i].Properties.Length));
            foreach (var (name, encodedVariant) in internalResources[i].Properties)
            {
                bw.Write(stringIndex[name]);
                bw.Write(encodedVariant);
            }
        }

        bw.Write("RSRC"u8);
        return ms.ToArray();
    }

    private static void WriteUnicodeString(BinaryWriter bw, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        bw.Write(checked((uint)(utf8.Length + 1)));
        bw.Write(utf8);
        bw.Write((byte)0);
    }

    public static byte[] VariantInt32(int value)
    {
        byte[] buf = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 3u);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4, 4), value);
        return buf;
    }

    public static byte[] VariantString(string value)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        bw.Write(5u);
        WriteUnicodeString(bw, value);
        return ms.ToArray();
    }

    public static byte[] VariantInternalObject(uint index) => VariantObject(2, index);

    public static byte[] VariantObject(uint kind, uint index)
    {
        byte[] buf = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 24u); // VARIANT_OBJECT
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), kind);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), index);
        return buf;
    }

    public static byte[] VariantArray(params byte[][] elements)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        bw.Write(30u); // VARIANT_ARRAY
        bw.Write(checked((uint)elements.Length));
        foreach (byte[] el in elements) bw.Write(el);
        return ms.ToArray();
    }

    public static byte[] VariantDictionary(params (byte[] Key, byte[] Value)[] entries)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        bw.Write(26u); // VARIANT_DICTIONARY
        bw.Write(checked((uint)entries.Length));
        foreach (var (k, v) in entries)
        {
            bw.Write(k);
            bw.Write(v);
        }
        return ms.ToArray();
    }

    public static byte[] VariantPackedInt32Array(params int[] values)
    {
        byte[] buf = new byte[8 + values.Length * 4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 32u); // VARIANT_PACKED_INT32_ARRAY
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), checked((uint)values.Length));
        for (int i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(8 + i * 4, 4), values[i]);
        return buf;
    }
}
