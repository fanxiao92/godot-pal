using System.Buffers.Binary;
using System.Text;
using Pal.Extract;
using Xunit;
using static Pal.Extract.Tests.GodotBinaryFixture;

namespace Pal.Extract.UnitTests;

public sealed class GodotBinaryResourceReaderTests
{
    [Fact]
    public void ReadPackManifest_UncompressedRsrc_ExtractsPackKindSignatureAndAssetRoot()
    {
        byte[] rsrc = BuildRsrcBytes(
            rootType: "Resource",
            scriptClass: "PalAssetPackManifest",
            stringTable: ["script", "PackKind", "PrepareSignature", "AssetRoot"],
            extResources: [("Script", "res://Scripts/Resources/PalAssetPackManifest.cs", 12345L)],
            internalResources:
            [
                ("", "Resource",
                [
                    ("script", VariantObject(3, 0)),
                    ("PackKind", VariantString("assets")),
                    ("PrepareSignature", VariantString("raw:sha256-0123456789abcdef")),
                    ("AssetRoot", VariantString("res://Assets")),
                ]),
            ]);

        GodotPackManifestData manifest = GodotBinaryResourceReader.ReadPackManifest(rsrc);

        Assert.Equal("assets", manifest.PackKind);
        Assert.Equal("raw:sha256-0123456789abcdef", manifest.PrepareSignature);
        Assert.Equal("res://Assets", manifest.AssetRoot);
    }

    [Fact]
    public void ReadPackManifest_RsccZstdMultiBlock_DecompressesAndExtractsFields()
    {
        string longSig = "raw:sha256-" + new string('a', 64) + "-sig";
        byte[] rsrcBody = BuildRsrcBytes(
            includeRsrcMagic: false,
            rootType: "Resource",
            scriptClass: "PalAssetPackManifest",
            stringTable: ["script", "PackKind", "PrepareSignature"],
            extResources: [Script("PalAssetPackManifest")],
            internalResources:
            [
                ("", "Resource",
                [
                    ("script", VariantObject(3, 0)),
                    ("PackKind", VariantString("audio")),
                    ("PrepareSignature", VariantString(longSig)),
                ]),
            ]);

        // Use a small block size (64 bytes) to exercise multi-block RSCC Zstd reassembly.
        byte[] rscc = WrapRscc(rsrcBody, compressionMode: 2, blockSize: 64);

        GodotPackManifestData manifest = GodotBinaryResourceReader.ReadPackManifest(rscc);

        Assert.Equal("audio", manifest.PackKind);
        Assert.Equal(longSig, manifest.PrepareSignature);
        Assert.Null(manifest.AssetRoot);
    }

    [Fact]
    public void ReadPackManifest_RsccDeflate_DecompressesAndExtractsFields()
    {
        byte[] rsrcBody = BuildRsrcBytes(
            includeRsrcMagic: false,
            rootType: "Resource",
            scriptClass: "PalAssetPackManifest",
            stringTable: ["script", "PackKind", "PrepareSignature"],
            extResources: [Script("PalAssetPackManifest")],
            internalResources:
            [
                ("", "Resource",
                [
                    ("script", VariantObject(3, 0)),
                    ("PackKind", VariantString("patch")),
                    ("PrepareSignature", VariantString("raw:sha256-fedcba9876543210")),
                ]),
            ]);

        byte[] rscc = WrapRscc(rsrcBody, compressionMode: 1, blockSize: 128);

        GodotPackManifestData manifest = GodotBinaryResourceReader.ReadPackManifest(rscc);

        Assert.Equal("patch", manifest.PackKind);
        Assert.Equal("raw:sha256-fedcba9876543210", manifest.PrepareSignature);
    }

    [Fact]
    public void ReadDialogueLanguage_RsccZstd_ReadsMessagesWithDefaultZeroStartAndWordsDictionary()
    {
        byte[] rscc = Dialogue();

        GodotDialogueLanguageData dialogue = GodotBinaryResourceReader.ReadDialogueLanguage(rscc);

        Assert.Equal(1, dialogue.FormatVersion);
        Assert.Equal("zh-Hans", dialogue.Language);
        Assert.Equal(2, dialogue.MessageRanges.Count);
        Assert.Equal("对话", dialogue.MessageRanges[0].Entries[0].Text);
        Assert.True(dialogue.MessageRanges[0].Entries[1].IsClear);
        Assert.Equal(0, dialogue.MessageRanges[0].StartMessageId);
        Assert.Equal(2, dialogue.MessageRanges[0].EndMessageId);
        Assert.Equal(10, dialogue.MessageRanges[1].StartMessageId);
        Assert.Equal(12, dialogue.MessageRanges[1].EndMessageId);
        Assert.Equal("李逍遥", dialogue.Words[1]);
        Assert.Equal("赵灵儿", dialogue.Words[2]);
    }

    [Fact]
    public void ReadCampaignStores_RsccZstd_PreservesDefaultZeroStoreIdAndItems()
    {
        byte[] rscc = Campaign();

        IReadOnlyList<GodotCampaignStoreData> stores = GodotBinaryResourceReader.ReadCampaignStores(rscc);

        Assert.Equal(2, stores.Count);
        Assert.Equal(0, stores[0].StoreId);
        Assert.Equal([101, 102], stores[0].Items);
        Assert.Equal(5, stores[1].StoreId);
        Assert.Equal([201, 202, 203], stores[1].Items);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0x52, 0x53 })]
    [InlineData(new byte[] { 0x54, 0x52, 0x45, 0x53, 0x00, 0x00, 0x00, 0x00 })] // "TRES"
    public void Read_EmptyShortOrUnknownMagic_FailsClosed(byte[] payload)
    {
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(payload));
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
    }

    [Fact]
    public void Read_RsccUnsupportedCompressionMode_FailsClosed()
    {
        byte[] rscc = BuildRawRsccHeader(compressionMode: 99, blockSize: 4096, uncompressedSize: 16, blockCount: 1);
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(rscc));
        Assert.Contains("compression mode", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Read_RsccZeroBlockSize_FailsClosed()
    {
        byte[] rscc = BuildRawRsccHeader(compressionMode: 2, blockSize: 0, uncompressedSize: 16, blockCount: 1);
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(rscc));
        Assert.Contains("block size", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(1, "Deflate")]
    [InlineData(2, "Zstd")]
    public void Read_RsccCorruptedFrameHeader_FailsClosed(int mode, string codec)
    {
        byte[] rsrcBody = BuildRsrcBytes(
            includeRsrcMagic: false,
            rootType: "Resource",
            scriptClass: null,
            stringTable: ["PackKind"],
            extResources: [],
            internalResources: [("", "Resource", [("PackKind", VariantString("assets"))])]);

        byte[] rscc = WrapRscc(rsrcBody, (uint)mode, blockSize: 64);
        Assert.Equal("Resource", GodotBinaryResourceReader.Read(rscc).ResourceType);
        int firstFrame = 16 + 4 * (rsrcBody.Length / 64 + 1);
        rscc[firstFrame] = 0; // Neither Zstd magic nor a legal zlib compression method.
        var error = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(rscc));
        Assert.Contains(codec, error.Message);
        Assert.Contains("block 0", error.Message);
    }

    [Theory]
    [InlineData(1, -1)]
    [InlineData(1, 1)]
    [InlineData(2, -1)]
    [InlineData(2, 1)]
    public void Read_RsccRejectsIncompleteOrPaddedFrameEvenWithMatchingBlockTable(int mode, int delta)
    {
        byte[] body = BuildRsrcBytes("Resource", null, [], [], [("", "Resource", [])], includeRsrcMagic: false);
        byte[] valid = WrapRscc(body, (uint)mode, 4096);
        Assert.Equal("Resource", GodotBinaryResourceReader.Read(valid).ResourceType);
        byte[] damaged = delta < 0 ? [.. valid[..^5], .. "RSCC"u8] : [.. valid[..^4], 0, .. "RSCC"u8];
        BinaryPrimitives.WriteInt32LittleEndian(damaged.AsSpan(16), damaged.Length - 24);
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(damaged));
    }

    [Fact]
    public void Read_RsccTruncated_FailsClosed()
    {
        byte[] rsrcBody = BuildRsrcBytes(
            includeRsrcMagic: false,
            rootType: "Resource",
            scriptClass: null,
            stringTable: ["PackKind"],
            extResources: [],
            internalResources: [("", "Resource", [("PackKind", VariantString("assets"))])]);

        byte[] rscc = WrapRscc(rsrcBody, compressionMode: 2, blockSize: 64);
        byte[] truncated = rscc[..(rscc.Length / 2)];

        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(truncated));
    }

    [Fact]
    public void Read_RsrcUnsupportedFormatVersion_FailsClosed()
    {
        byte[] rsrc = BuildRsrcBytes(
            rootType: "Resource",
            scriptClass: null,
            stringTable: [],
            extResources: [],
            internalResources: [("", "Resource", [])],
            formatVersion: 99);

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(rsrc));
        Assert.Contains("format version", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Read_RsrcBigEndian_FailsClosed()
    {
        byte[] rsrc = BuildRsrcBytes(
            rootType: "Resource",
            scriptClass: null,
            stringTable: [],
            extResources: [],
            internalResources: [("", "Resource", [])],
            bigEndian: 1);

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(rsrc));
        Assert.Contains("big-endian", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Read_RsrcUnsupportedVariantType_FailsClosed()
    {
        byte[] rsrc = BuildRsrcBytes(
            rootType: "Resource",
            scriptClass: null,
            stringTable: ["BadProp"],
            extResources: [],
            internalResources: [("", "Resource", [("BadProp", [0xFF, 0x00, 0x00, 0x00])])]);

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(rsrc));
        Assert.Contains("variant type", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("PalAssetPackManifest", false)]
    [InlineData("PalAssetPackManifest", true)]
    [InlineData("PalDialogueLanguage", false)]
    [InlineData("PalDialogueLanguage", true)]
    [InlineData("PalCampaignData", false)]
    [InlineData("PalCampaignData", true)]
    public void TypedReaders_MatchingHeaderCannotReplaceMainScript(string expected, bool renamed)
    {
        (string, byte[])[] extra = renamed ? [("Script", VariantObject(3, 0))] : [];
        byte[] data = BuildRsrcBytes("Resource", expected, ["Script", "PackKind", "PrepareSignature", "FormatVersion"], [Script(expected)],
            [("", "Resource", [.. extra, ("PackKind", VariantString("assets")), ("PrepareSignature", VariantString("sig")), ("FormatVersion", VariantInt32(1))])]);
        Assert.Equal(expected, GodotBinaryResourceReader.Read(data).ScriptClass);
        var error = Assert.Throws<InvalidDataException>(() =>
        {
            switch (expected)
            {
                case "PalAssetPackManifest": GodotBinaryResourceReader.ReadPackManifest(data); break;
                case "PalDialogueLanguage": GodotBinaryResourceReader.ReadDialogueLanguage(data); break;
                case "PalCampaignData": GodotBinaryResourceReader.ReadCampaignStores(data); break;
            }
        });
        Assert.Contains("script", error.Message);
    }

    private static byte[] StoreCampaign(byte[] profile, byte[]? items)
    {
        (string, byte[])[] fields = items is null ? [] : [("Items", items)];
        return BuildRsrcBytes("Resource", null, ["script", "FormatVersion", "Profile", "Stores", "Items"],
            [Script("PalCampaignData"), Script("PalCampaignStore")],
            [("local://store", "Resource", [("script", VariantObject(3, 1)), .. fields]),
             ("", "Resource", [("script", VariantObject(3, 0)), ("FormatVersion", VariantInt32(1)),
                ("Profile", profile), ("Stores", VariantArray(VariantInternalObject(0)))])]);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(8, 0)]
    [InlineData(10, 0)]
    [InlineData(9, -1)]
    [InlineData(9, 65536)]
    public void ReadCampaignStores_ProfileContract_RequiresExactlyNineWords(int count, int item)
    {
        byte[]? items = count < 0 ? null : VariantPackedInt32Array(Enumerable.Repeat(item, count).ToArray());
        byte[] data = StoreCampaign(VariantString("faithful-campaign"), items);
        Assert.Contains("Items", Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadCampaignStores(data)).Message);
    }

    [Theory]
    [InlineData("synthetic-test")]
    [InlineData("")]
    public void ReadCampaignStores_RejectsExcessProfileTerminators(string profile)
    {
        // VariantString appends the one valid terminator itself.
        byte[] data = StoreCampaign(VariantString(profile + '\0'), VariantPackedInt32Array(1, 0));
        var error = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadCampaignStores(data));
        Assert.Contains("NUL", error.Message);
        Assert.Contains("VARIANT_STRING", error.Message);
        Assert.DoesNotContain("synthetic-test", error.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Read_Utf8RejectsEmbeddedNullInStringsAndInlineNames(bool inline)
    {
        byte[] encoded = VariantString("PrivateMarker\0suffix");
        if (inline)
        {
            encoded[0] = 44; // VARIANT_STRING_NAME with the inline length flag.
            encoded[7] |= 0x80;
        }
        var error = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(SingleProperty(encoded)));
        Assert.Contains("NUL", error.Message);
        Assert.DoesNotContain("PrivateMarker", error.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("synthetic-test")]
    [InlineData("未终止")]
    public void Read_Utf8PreservesLengthDelimitedStringsWithoutTerminator(string value)
    {
        byte[] encoded = VariantString(value)[..^1];
        BinaryPrimitives.WriteInt32LittleEndian(encoded.AsSpan(4), encoded.Length - 8);
        Assert.Equal(value, GodotBinaryResourceReader.Read(SingleProperty(encoded)).MainResource.Properties["value"].Value);
    }

    [Theory]
    [InlineData("faithful-campaigx")]
    [InlineData("Faithful-campaign")]
    [InlineData("SYNTHETIC-TEST")]
    [InlineData(" ")]
    public void ReadCampaignStores_UnknownProfileNeverFallsBackToSynthetic(string profile)
    {
        foreach (var items in new[] { new int[9], new[] { 1, 0 } })
        {
            var data = StoreCampaign(VariantString(profile), VariantPackedInt32Array(items));
            var error = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadCampaignStores(data));
            Assert.Contains("Profile", error.Message);
            if (!string.IsNullOrWhiteSpace(profile)) Assert.DoesNotContain(profile, error.Message);
        }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("reversed")]
    public void ReadCampaignStores_FaithfulRequiresAlchemyStoreFirst(string shape)
    {
        (string, byte[])[] stores = shape switch
        {
            "missing" => [],
            "empty" => [("Stores", VariantArray())],
            _ => [("Stores", VariantArray(VariantInternalObject(1), VariantInternalObject(0)))],
        };
        var items = VariantPackedInt32Array(new int[9]);
        var data = BuildRsrcBytes("Resource", null, ["script", "FormatVersion", "Profile", "Stores", "StoreId", "Items"],
            [Script("PalCampaignData"), Script("PalCampaignStore")],
            [("local://zero", "Resource", [("script", VariantObject(3, 1)), ("Items", items)]),
             ("local://one", "Resource", [("script", VariantObject(3, 1)), ("StoreId", VariantInt32(1)), ("Items", items)]),
             ("", "Resource", [("script", VariantObject(3, 0)), ("FormatVersion", VariantInt32(1)),
                 ("Profile", VariantString("faithful-campaign")), .. stores])]);
        Assert.Contains("Stores", Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadCampaignStores(data)).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("synthetic-test")]
    public void ReadCampaignStores_DefaultAndSyntheticProfilesPreserveShortArrays(string profile)
    {
        var store = Assert.Single(GodotBinaryResourceReader.ReadCampaignStores(
            StoreCampaign(VariantString(profile), VariantPackedInt32Array(0, 65535))));
        Assert.Equal(0, store.StoreId);
        Assert.Equal([0, 65535], store.Items);
    }

    [Fact]
    public void ReadCampaignStores_ProfileContract_RejectsMistypedProfile()
    {
        byte[] data = StoreCampaign(VariantInt32(1), VariantPackedInt32Array(1));
        Assert.Contains("Profile", Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadCampaignStores(data)).Message);
    }

    [Fact]
    public void ReadCampaignStores_ProfileContract_PreservesZeroAndSyntheticDefaults()
    {
        int[] items = [0, 1, 2, 3, 4, 5, 6, ushort.MaxValue, 0];
        var data = StoreCampaign(VariantString("faithful-campaign"), VariantPackedInt32Array(items));
        var store = Assert.Single(GodotBinaryResourceReader.ReadCampaignStores(data));
        Assert.Equal(0, store.StoreId);
        Assert.Equal(items, store.Items);
        var synthetic = VariantString("synthetic-test");
        Assert.Empty(Assert.Single(GodotBinaryResourceReader.ReadCampaignStores(StoreCampaign(synthetic, null))).Items);
        var shortStore = StoreCampaign(synthetic, VariantPackedInt32Array(1, 0));
        Assert.Equal([1, 0], Assert.Single(GodotBinaryResourceReader.ReadCampaignStores(shortStore)).Items);
    }

    [Fact]
    public void ReadCampaignStores_RequiresAtMostNineWordsWithoutTruncatingOrPadding()
    {
        byte[] Campaign(params (string, byte[])[] items) => BuildRsrcBytes("Resource", null,
            ["script", "FormatVersion", "Stores", "Items"], [Script("PalCampaignData"), Script("PalCampaignStore")],
            [("local://store", "Resource", [("script", VariantObject(3, 1)), .. items]),
             ("", "Resource", [("script", VariantObject(3, 0)), ("FormatVersion", VariantInt32(1)), ("Stores", VariantArray(VariantInternalObject(0)))])]);
        Assert.Empty(Assert.Single(GodotBinaryResourceReader.ReadCampaignStores(Campaign())).Items);
        int[] nine = [0, 1, 2, 3, 4, 5, 6, 7, ushort.MaxValue];
        var valid = Campaign(("Items", VariantPackedInt32Array(nine)));
        Assert.Equal(nine, Assert.Single(GodotBinaryResourceReader.ReadCampaignStores(valid)).Items);
        var oversized = Campaign(("Items", VariantPackedInt32Array([.. nine, 8])));
        Assert.Contains("Items", Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadCampaignStores(oversized)).Message);
    }

    [Fact]
    public void TypedReaders_RejectWrongMainClassEvenWithMatchingProperties()
    {
        byte[] manifest = BuildRsrcBytes("Resource", "PalAssetPackManifest", ["script", "PackKind", "PrepareSignature"], [Script("PalAssetPackManifest")],
            [("", "Resource", [("script", VariantObject(3, 0)), ("PackKind", VariantString("assets")), ("PrepareSignature", VariantString("sig"))])]);
        Assert.Equal("assets", GodotBinaryResourceReader.ReadPackManifest(manifest).PackKind);
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadDialogueLanguage(manifest));
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadCampaignStores(manifest));
    }

    [Theory]
    [InlineData("other", "PalAssetPackManifest", "Resource")]
    [InlineData("PalAssetPackManifest", "other", "Resource")]
    [InlineData("PalAssetPackManifest", "PalAssetPackManifest", "Image")]
    public void ReadPackManifest_RejectsContradictoryIdentity(string header, string script, string type)
    {
        byte[] data = BuildRsrcBytes("Resource", header, ["PackKind", "PrepareSignature", "script"], [Script(script)],
            [("", type, [("script", VariantObject(3, 0)), ("PackKind", VariantString("assets")), ("PrepareSignature", VariantString("sig"))])]);
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadPackManifest(data));
    }

    [Theory]
    [InlineData("import-in-body", false)]
    [InlineData("import-past-end", true)]
    [InlineData("unknown-flag", false)]
    [InlineData("high-flag", true)]
    [InlineData("real64", false)]
    [InlineData("endian", true)]
    [InlineData("reserved", false)]
    public void ReadPackManifest_HeaderContract_RejectsOnlyHeaderDamage(string damage, bool compressed)
    {
        byte[] body = BuildRsrcBytes("Resource", "PalAssetPackManifest", ["script", "PackKind", "PrepareSignature"],
            [Script("PalAssetPackManifest")], [("", "Resource", [("script", VariantObject(3, 0)),
                ("PackKind", VariantString("assets")), ("PrepareSignature", VariantString("sig"))])], includeRsrcMagic: !compressed);
        byte[] Sample() => compressed ? WrapRscc(body, 2, 4096) : body;
        int header = compressed ? 0 : 4;
        int import = body.AsSpan().IndexOf("Resource\0"u8) + "Resource\0"u8.Length;
        int flags = import + sizeof(ulong);
        body[flags] |= 1 | 4; // Named scene IDs and double-precision real_t, alongside UIDs and script class.
        Assert.Equal("assets", GodotBinaryResourceReader.ReadPackManifest(Sample()).PackKind);
        switch (damage)
        {
            case "import-in-body": BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(import), (ulong)body.Length - 8); break;
            case "import-past-end": BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(import), ulong.MaxValue); break;
            case "unknown-flag": body[flags] |= 16; break;
            case "high-flag": body[flags + 3] |= 128; break;
            case "real64": body[header + 4] = 2; break;
            case "endian": body[header] = 2; break;
            case "reserved": body[body.AsSpan().IndexOf("PalAssetPackManifest\0"u8) + "PalAssetPackManifest\0"u8.Length] = 1; break;
        }
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadPackManifest(Sample()));
    }

    private static byte[] ManifestWithKind(byte[] kind) =>
        BuildRsrcBytes("Resource", "PalAssetPackManifest", ["script", "PackKind", "PrepareSignature"], [Script("PalAssetPackManifest")],
            [("", "Resource", [("script", VariantObject(3, 0)), ("PackKind", kind), ("PrepareSignature", VariantString("sig"))])]);

    [Theory]
    [InlineData("AsSeTs")]
    [InlineData("aUdIo")]
    [InlineData("PatCH")]
    public void ReadPackManifest_PreservesKnownKindSpelling(string kind)
    {
        var manifest = GodotBinaryResourceReader.ReadPackManifest(ManifestWithKind(VariantString(kind)));
        Assert.Equal(kind, manifest.PackKind);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData(" assets")]
    [InlineData("audio ")]
    [InlineData("\t")]
    [InlineData("")]
    [InlineData(null)]
    public void ReadPackManifest_RejectsInvalidKind(string? kind)
    {
        byte[] data = ManifestWithKind(kind is null ? VariantInt32(1) : VariantString(kind));
        Assert.Contains("PackKind", Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadPackManifest(data)).Message);
    }

    [Fact]
    public void ReadPackManifest_RejectsMistypedOptionalRoot()
    {
        byte[] data = BuildRsrcBytes("Resource", "PalAssetPackManifest", ["script", "PackKind", "PrepareSignature", "AssetRoot"], [Script("PalAssetPackManifest")],
            [("", "Resource", [("script", VariantObject(3, 0)), ("PackKind", VariantString("assets")), ("PrepareSignature", VariantString("sig")), ("AssetRoot", VariantInt32(5))])]);
        Assert.Contains("AssetRoot", Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadPackManifest(data)).Message);
    }

    [Theory]
    [InlineData("FormatVersion")]
    [InlineData("Language")]
    [InlineData("StartMessageId")]
    [InlineData("EndMessageId")]
    [InlineData("Words")]
    [InlineData("Messages")]
    [InlineData("Entries")]
    [InlineData("Kind")]
    [InlineData("Text")]
    public void ReadDialogueLanguage_RejectsBadFieldsInsteadOfDefaulting(string field)
    {
        byte[] Value(string name, byte[] valid) => name == field ? name switch
        {
            "Language" or "Text" => VariantInt32(5),
            "Words" => VariantDictionary((VariantInt32(65536), VariantString("bad"))),
            "Messages" => VariantArray(VariantInternalObject(0)),
            "Entries" => VariantArray(VariantInternalObject(2)),
            "Kind" => VariantInt32(2),
            _ => VariantString("1"),
        } : valid;
        byte[] data = BuildRsrcBytes("Resource", "PalDialogueLanguage",
            ["script", "FormatVersion", "Language", "Messages", "Words", "StartMessageId", "EndMessageId", "Entries", "Kind", "Text"],
            [Script("PalDialogueMessageRange"), Script("PalDialogueMessageEntry"), Script("PalDialogueLanguage")],
            [
                ("local://text", "Resource", [("script", VariantObject(3, 1)), ("Kind", Value("Kind", VariantInt32(0))), ("Text", Value("Text", VariantString("ok")))]),
                ("local://range", "Resource", [("script", VariantObject(3, 0)), ("Entries", Value("Entries", VariantArray(VariantInternalObject(0)))),
                    ("StartMessageId", Value("StartMessageId", VariantInt32(0))), ("EndMessageId", Value("EndMessageId", VariantInt32(1)))]),
                ("", "Resource", [("script", VariantObject(3, 2)), ("FormatVersion", Value("FormatVersion", VariantInt32(1))), ("Language", Value("Language", VariantString("zh-Hans"))),
                    ("Messages", Value("Messages", VariantArray(VariantInternalObject(1)))), ("Words", Value("Words", VariantDictionary()))]),
            ]);
        var error = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadDialogueLanguage(data));
        Assert.Contains(field, error.Message);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(-1, 0)]
    [InlineData(0, 65536)]
    public void ReadDialogueLanguage_RejectsNonWordOrReversedRange(int start, int end)
    {
        byte[] data = BuildRsrcBytes("Resource", "PalDialogueLanguage", ["script", "StartMessageId", "EndMessageId", "Messages", "Entries"],
            [Script("PalDialogueMessageRange"), Script("PalDialogueMessageEntry"), Script("PalDialogueLanguage")],
            [("local://text", "Resource", [("script", VariantObject(3, 1))]),
             ("local://range", "Resource", [("script", VariantObject(3, 0)), ("StartMessageId", VariantInt32(start)), ("EndMessageId", VariantInt32(end)), ("Entries", VariantArray(VariantInternalObject(0)))]),
             ("", "Resource", [("script", VariantObject(3, 2)), ("Messages", VariantArray(VariantInternalObject(1)))])]);
        Assert.Contains("WORD range", Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadDialogueLanguage(data)).Message);
    }

    [Fact]
    public void ReadDialogueLanguage_OmittedDefaultsAreValidButUnsupportedVersionAndLanguageAreNot()
    {
        byte[] Language(params (string, byte[])[] properties) => BuildRsrcBytes("Resource", null,
            ["script", "FormatVersion", "Language"], [Script("PalDialogueLanguage")], [("", "Resource", [("script", VariantObject(3, 0)), .. properties])]);
        var language = GodotBinaryResourceReader.ReadDialogueLanguage(Language());
        Assert.Equal(1, language.FormatVersion);
        Assert.Equal("zh-Hans", language.Language);
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadDialogueLanguage(Language(("FormatVersion", VariantInt32(99)))));
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadDialogueLanguage(Language(("Language", VariantString("unknown")))));
    }

    [Theory]
    [InlineData("wrong-type", "StoreId")]
    [InlineData("overflow", "StoreId")]
    [InlineData("negative", "StoreId")]
    [InlineData("too-large", "StoreId")]
    [InlineData("item", "Items")]
    [InlineData("self", "Stores")]
    [InlineData("other-script", "Stores")]
    [InlineData("external", "Stores")]
    [InlineData("version", "FormatVersion")]
    public void ReadCampaignStores_RejectsInvalidStoresAndReferences(string damage, string field)
    {
        byte[] id = damage switch
        {
            "wrong-type" => VariantString("5"),
            "overflow" => [40, 0, 0, 0, 0, 0, 0, 128, 0, 0, 0, 0],
            "negative" => VariantInt32(-1),
            "too-large" => VariantInt32(65536),
            _ => VariantInt32(5),
        };
        byte[] reference = damage == "external" ? VariantObject(3, 0) : VariantInternalObject(damage == "self" ? 1u : 0u);
        byte[] data = BuildRsrcBytes("Resource", "PalCampaignData", ["script", "Stores", "StoreId", "Items", "FormatVersion"],
            [Script(damage == "other-script" ? "PalCampaignRole" : "PalCampaignStore"), Script("PalCampaignData")],
            [("local://store", "Resource", [("script", VariantObject(3, 0)), ("StoreId", id), ("Items", VariantPackedInt32Array(damage == "item" ? -1 : 10))]),
             ("", "Resource", [("script", VariantObject(3, 1)), ("FormatVersion", VariantInt32(damage == "version" ? 2 : 1)), ("Stores", VariantArray(reference))])]);
        var error = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.ReadCampaignStores(data));
        Assert.Contains(field, error.Message);
    }

    [Fact]
    public void Read_TrailerCannotSupplyMissingFinalInt()
    {
        byte[] valid = SingleProperty(VariantInt32(42));
        Assert.Equal(42, GodotBinaryResourceReader.Read(valid).MainResource.Properties["value"].Value);
        byte[] truncated = [.. valid[..^8], .. "RSRC"u8];
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(truncated));
    }

    [Theory]
    [InlineData("table")]
    [InlineData("duplicate")]
    [InlineData("reverse")]
    [InlineData("overlap")]
    [InlineData("gap")]
    [InlineData("trailer")]
    public void Read_RequiresDisjointContiguousResourceBodies(string damage)
    {
        byte[] data = BuildRsrcBytes("Resource", null, ["value"], [],
            [("a", "Resource", [("value", VariantInt32(42))]), ("b", "Resource", [])]);
        Assert.Equal(2, GodotBinaryResourceReader.Read(data).InternalResources.Count);
        int first = data.AsSpan().IndexOf("a\0"u8) + 2;
        int second = data.AsSpan().IndexOf("b\0"u8) + 2;
        ulong a = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(first));
        ulong b = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(second));
        switch (damage)
        {
            case "table": BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(first), 4); break;
            case "duplicate": BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(second), a); break;
            case "reverse":
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(first), b);
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(second), a);
                break;
            case "overlap": data = [.. data[..((int)b - 4)], .. data[(int)b..]];
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(second), b - 4); break;
            case "gap": data = [.. data[..^4], 0, .. "RSRC"u8]; break;
            case "trailer": BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(second), (ulong)data.Length - 4); break;
        }
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(data));
    }

    [Theory]
    [InlineData(2, 1L)]
    [InlineData(2, 4294967295L)]
    [InlineData(3, 0L)]
    [InlineData(3, 4294967295L)]
    public void Read_RejectsInvalidNestedObjectIndex(int kind, long index)
    {
        byte[] data = SingleProperty(VariantArray(VariantObject((uint)kind, (uint)index)));
        var error = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(data));
        Assert.Contains(kind == 2 ? "internal" : "external", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(index.ToString(), error.Message);
    }

    [Fact]
    public void Read_RejectsOtherEngineGenerationsAndDuplicateProperties()
    {
        byte[] data = SingleProperty(VariantInt32(1));
        data[12] = 5;
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(data));
        byte[] duplicate = BuildRsrcBytes("Resource", null, ["value"], [],
            [("", "Resource", [("value", VariantInt32(1)), ("value", VariantInt32(2))])]);
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(duplicate));
    }

    [Theory]
    [InlineData(26)]
    [InlineData(30)]
    [InlineData(32)]
    [InlineData(34)]
    [InlineData(48)]
    public void Read_RejectsImpossibleCollectionCountBeforeReadingElements(int type)
    {
        byte[] encoded = VariantInt32(32768);
        encoded[0] = (byte)type;
        byte[] data = SingleProperty(encoded);
        var error = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(data));
        Assert.Contains("32768", error.Message);
        Assert.Contains("remaining", error.Message);
    }

    [Theory]
    [InlineData(30, 1)]
    [InlineData(26, 2)]
    public void Read_VariantBudgetSpansResourcesAndReservesChildrenBeforePayload(int type, int nodesPerEntry)
    {
        // Six nodes in the first resource (packed payloads are not Variants), two properties in the main.
        // Declare only the final count: at the limit the missing payload must be the first error.
        const int remaining = 1_048_576 - 8;
        byte[] Sample(int count)
        {
            byte[] header = VariantInt32(count);
            header[0] = (byte)type;
            return BuildRsrcBytes("Resource", null, ["first", "last"], [],
                [("local://child", "Resource", [("first", VariantArray(
                    VariantDictionary((VariantInt32(1), VariantInt32(2))), VariantPackedInt32Array(3, 4, 5),
                    [31, 0, 0, 0, 4, 0, 0, 0, 6, 7, 8, 9]))]),
                 ("", "Resource", [("first", VariantInt32(1)), ("last", header)])]);
        }

        int limit = remaining / nodesPerEntry;
        var over = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(Sample(limit + 1)));
        Assert.Contains("Variant node budget", over.Message);
        var exact = Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(Sample(limit)));
        Assert.Contains("remaining bytes", exact.Message);
    }

    [Fact]
    public void Read_OversizeStreamRejectedBeforeCopying()
    {
        using var stream = new OversizeStream(SingleProperty(VariantInt32(10)));
        Assert.Throws<InvalidDataException>(() => GodotBinaryResourceReader.Read(stream));
        Assert.Equal(0, stream.Position);
    }

    private sealed class OversizeStream(byte[] data) : MemoryStream(data)
    {
        public override long Length => int.MaxValue;
    }

    private static byte[] SingleProperty(byte[] encoded) =>
        BuildRsrcBytes("Resource", null, ["value"], [], [("", "Resource", [("value", encoded)])]);

    // --- Minimal synthetic Godot 4 binary resource builders for pure in-memory unit tests ---

    private static byte[] BuildRawRsccHeader(uint compressionMode, uint blockSize, uint uncompressedSize, uint blockCount)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        bw.Write("RSCC"u8);
        bw.Write(compressionMode);
        bw.Write(blockSize);
        bw.Write(uncompressedSize);
        for (uint i = 0; i < blockCount; i++) bw.Write(0u);
        return ms.ToArray();
    }
}
