using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ZstdSharp;

namespace Pal.Extract;

public sealed record GodotExternalResource(string Type, string Path, long? Uid);

public sealed record GodotObjectReference(
    GodotObjectRefKind Kind,
    int Index,
    string? ExternalType = null,
    string? ExternalPath = null);

public enum GodotObjectRefKind
{
    Empty = 0,
    ExternalResource = 1,
    InternalResource = 2,
    ExternalResourceIndex = 3,
}

public sealed record GodotVariantValue(uint TypeId, object? Value)
{
    public bool TryGetString(out string value)
    {
        if (Value is string s)
        {
            value = s;
            return true;
        }

        value = string.Empty;
        return false;
    }

    public bool TryGetInt32(out int value)
    {
        if (Value is int i)
        {
            value = i;
            return true;
        }

        if (Value is long l && l >= int.MinValue && l <= int.MaxValue)
        {
            value = (int)l;
            return true;
        }

        value = 0;
        return false;
    }

    public bool TryGetInt64(out long value)
    {
        if (Value is long l)
        {
            value = l;
            return true;
        }

        if (Value is int i)
        {
            value = i;
            return true;
        }

        value = 0;
        return false;
    }

    public bool TryGetArray(out IReadOnlyList<GodotVariantValue> items)
    {
        if (Value is IReadOnlyList<GodotVariantValue> list)
        {
            items = list;
            return true;
        }

        items = [];
        return false;
    }

    public bool TryGetDictionary(out IReadOnlyList<KeyValuePair<GodotVariantValue, GodotVariantValue>> entries)
    {
        if (Value is IReadOnlyList<KeyValuePair<GodotVariantValue, GodotVariantValue>> list)
        {
            entries = list;
            return true;
        }

        entries = [];
        return false;
    }

    public bool TryGetPackedInt32Array(out int[] values)
    {
        if (Value is int[] arr)
        {
            values = arr;
            return true;
        }

        values = [];
        return false;
    }

    public bool TryGetObjectReference(out GodotObjectReference reference)
    {
        if (Value is GodotObjectReference objRef)
        {
            reference = objRef;
            return true;
        }

        reference = new GodotObjectReference(GodotObjectRefKind.Empty, -1);
        return false;
    }
}

public sealed record GodotInternalResource(
    string Path,
    string Type,
    IReadOnlyDictionary<string, GodotVariantValue> Properties)
{
    public bool TryGetString(string name, out string value)
    {
        if (Properties.TryGetValue(name, out GodotVariantValue? variant) && variant.TryGetString(out value))
        {
            return true;
        }

        value = string.Empty;
        return false;
    }

    public bool TryGetInt32(string name, out int value)
    {
        if (Properties.TryGetValue(name, out GodotVariantValue? variant) && variant.TryGetInt32(out value))
        {
            return true;
        }

        value = 0;
        return false;
    }
}

public sealed record GodotBinaryResource(
    uint FormatVersion,
    uint EngineVersionMajor,
    uint EngineVersionMinor,
    string ResourceType,
    string? ScriptClass,
    IReadOnlyList<GodotExternalResource> ExternalResources,
    IReadOnlyList<GodotInternalResource> InternalResources)
{
    public GodotInternalResource MainResource => InternalResources[^1];
}

/// <summary>
/// Fail-closed pure .NET reader for Godot 4 binary resources (<c>RSCC</c> Zstd/Deflate block-compressed
/// and uncompressed <c>RSRC</c> containers). Shared by offline tooling (<c>Pal.Extract</c> and <c>Pal.Build</c>, #711).
/// </summary>
public static partial class GodotBinaryResourceReader
{
    internal const int MaxUncompressedBytes = 128 * 1024 * 1024;
    private const uint MaxBlockCount = 1_048_576;
    private const uint MaxBlockSize = 64 * 1024 * 1024;
    private const uint MaxStringTableEntries = 1_048_576;
    private const uint MaxResourceCount = 1_048_576;
    private const uint MaxVariantNodes = 1_048_576;
    private const uint MaxCollectionLength = 16_777_216;
    private const int MaxRecursionDepth = 32;

    private const uint MinSupportedFormatVersion = 4;
    private const uint MaxSupportedFormatVersion = 6;
    private const int ReservedHeaderFieldCount = 11;

    private const uint CompressionModeDeflate = 1;
    private const uint CompressionModeZstd = 2;

    private const uint FormatFlagNamedSceneIds = 1;
    private const uint FormatFlagUids = 2;
    private const uint FormatFlagRealTIsDouble = 4;
    private const uint FormatFlagHasScriptClass = 8;
    private const uint SupportedFormatFlags = FormatFlagNamedSceneIds | FormatFlagUids | FormatFlagRealTIsDouble | FormatFlagHasScriptClass;

    private const uint VariantNil = 1;
    private const uint VariantBool = 2;
    private const uint VariantInt = 3;
    private const uint VariantFloat = 4;
    private const uint VariantString = 5;
    private const uint VariantVector2 = 10;
    private const uint VariantRect2 = 11;
    private const uint VariantVector3 = 12;
    private const uint VariantPlane = 13;
    private const uint VariantQuaternion = 14;
    private const uint VariantAabb = 15;
    private const uint VariantBasis = 16;
    private const uint VariantTransform3D = 17;
    private const uint VariantTransform2D = 18;
    private const uint VariantColor = 20;
    private const uint VariantNodePath = 22;
    private const uint VariantRid = 23;
    private const uint VariantObject = 24;
    private const uint VariantDictionary = 26;
    private const uint VariantArray = 30;
    private const uint VariantPackedByteArray = 31;
    private const uint VariantPackedInt32Array = 32;
    private const uint VariantPackedFloat32Array = 33;
    private const uint VariantPackedStringArray = 34;
    private const uint VariantPackedVector2Array = 35;
    private const uint VariantPackedVector3Array = 36;
    private const uint VariantPackedColorArray = 37;
    private const uint VariantInt64 = 40;
    private const uint VariantDouble = 41;
    private const uint VariantCallable = 42;
    private const uint VariantSignal = 43;
    private const uint VariantStringName = 44;
    private const uint VariantVector2I = 45;
    private const uint VariantRect2I = 46;
    private const uint VariantVector3I = 47;
    private const uint VariantPackedInt64Array = 48;
    private const uint VariantPackedFloat64Array = 49;
    private const uint VariantVector4 = 50;
    private const uint VariantVector4I = 51;
    private const uint VariantProjection = 52;
    private const uint VariantPackedVector4Array = 53;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static GodotBinaryResource Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (stream.CanSeek && stream.Length - stream.Position > MaxUncompressedBytes)
        {
            throw new InvalidDataException($"Godot resource exceeds {MaxUncompressedBytes} input bytes.");
        }

        using var ms = new MemoryStream();
        byte[] block = new byte[64 * 1024];
        while (true)
        {
            int remaining = MaxUncompressedBytes - (int)ms.Length;
            int read = stream.Read(block, 0, Math.Min(remaining + 1, block.Length));
            if (read == 0) return Read(ms.GetBuffer().AsSpan(0, (int)ms.Length));
            if (read > remaining) throw new InvalidDataException($"Godot resource exceeds {MaxUncompressedBytes} input bytes.");
            ms.Write(block, 0, read);
        }
    }

    public static GodotBinaryResource Read(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxUncompressedBytes)
        {
            throw new InvalidDataException($"Godot resource exceeds {MaxUncompressedBytes} input bytes.");
        }

        if (data.Length < 4)
        {
            throw new InvalidDataException($"Godot binary resource is truncated: expected at least 4 magic bytes, got {data.Length}.");
        }

        if (data[..4].SequenceEqual("RSCC"u8))
        {
            byte[] uncompressed = DecompressRscc(data, ReadRsccEnvelope(data), reuseBlock: false);
            return ParseRsrc(uncompressed, headerOffset: 0);
        }

        if (data[..4].SequenceEqual("RSRC"u8))
        {
            return ParseRsrc(data, headerOffset: 4);
        }

        throw new InvalidDataException(
            $"Unsupported Godot binary resource magic '0x{data[0]:X2}{data[1]:X2}{data[2]:X2}{data[3]:X2}' (expected 'RSCC' or 'RSRC').");
    }

    /// <summary>Checks one bounded RSCC envelope at the current position without decompressing its blocks.</summary>
    public static void ValidateRsccEnvelope(Stream stream, ulong size) =>
        ValidateRscc(stream, size, validateBlocks: false);

    /// <summary>Checks bounded RSCC frames without projecting the decompressed resource.</summary>
    public static void ValidateRsccBlocks(Stream stream, ulong size) =>
        ValidateRscc(stream, size, validateBlocks: true);

    private static void ValidateRscc(Stream stream, ulong size, bool validateBlocks)
    {
        if (size > MaxUncompressedBytes)
            throw new InvalidDataException("RSCC input exceeds the resource size limit.");
        byte[] data = new byte[(int)size];
        stream.ReadExactly(data);
        ValidateRscc(data, validateBlocks);
    }

    // Typed projections already decompress every block in Read. Other closure probes
    // validate the same frames without retaining the entire decompressed resource.
    internal static void ValidateRscc(ReadOnlySpan<byte> data, bool validateBlocks)
    {
        if (data.Length > MaxUncompressedBytes || !data.StartsWith("RSCC"u8))
            throw new InvalidDataException("Expected a bounded compressed Godot resource (RSCC).");
        var envelope = ReadRsccEnvelope(data);
        if (envelope.UncompressedLength == 0)
            throw new InvalidDataException("Empty RSCC payload.");
        if (validateBlocks)
            DecompressRscc(data, envelope, reuseBlock: true);
    }

    private readonly record struct RsccEnvelope(
        uint Mode, uint BlockSize, uint UncompressedLength, uint[] Sizes, int PayloadOffset);

    private static RsccEnvelope ReadRsccEnvelope(ReadOnlySpan<byte> data)
    {
        var reader = new SpanReader(data, position: 4);
        uint compressionMode = reader.ReadUInt32("RSCC compression mode");
        if (compressionMode is not (CompressionModeDeflate or CompressionModeZstd))
        {
            throw new InvalidDataException($"Unsupported RSCC compression mode {compressionMode} (supported: 1=Deflate, 2=Zstd).");
        }

        uint blockSize = reader.ReadUInt32("RSCC block size");
        if (blockSize == 0 || blockSize > MaxBlockSize)
        {
            throw new InvalidDataException($"Invalid RSCC block size {blockSize} (must be in 1..{MaxBlockSize}).");
        }

        uint totalUncompressed = reader.ReadUInt32("RSCC uncompressed length");
        if (totalUncompressed > MaxUncompressedBytes)
        {
            throw new InvalidDataException($"RSCC uncompressed length {totalUncompressed} exceeds maximum allowed {MaxUncompressedBytes} bytes.");
        }

        // Godot FileAccessCompressed::open_after_magic computes block count as (read_total / block_size) + 1.
        uint blockCount = (totalUncompressed / blockSize) + 1;
        if (blockCount > MaxBlockCount)
        {
            throw new InvalidDataException(
                $"Invalid RSCC block count {blockCount} for uncompressed length {totalUncompressed} and block size {blockSize}.");
        }

        reader.RequireElements(blockCount, sizeof(uint), "RSCC block table");
        uint[] compressedSizes = new uint[blockCount];
        long payloadLength = 0;
        for (uint i = 0; i < blockCount; i++)
        {
            uint size = reader.ReadUInt32("RSCC compressed block size");
            if (size == 0 && i * blockSize < totalUncompressed)
                throw new InvalidDataException($"RSCC block {i} has zero compressed bytes.");
            compressedSizes[i] = size;
            payloadLength += size;
        }

        if (payloadLength != data.Length - reader.Position - 4 || !data[^4..].SequenceEqual("RSCC"u8))
            throw new InvalidDataException("RSCC block sizes or end-of-file trailer are invalid.");

        return new RsccEnvelope(compressionMode, blockSize, totalUncompressed, compressedSizes, reader.Position);
    }

    private static byte[] DecompressRscc(ReadOnlySpan<byte> data, RsccEnvelope envelope, bool reuseBlock)
    {
        var (compressionMode, blockSize, totalUncompressed, compressedSizes, payloadOffset) = envelope;
        var reader = new SpanReader(data, payloadOffset);
        byte[] output = new byte[reuseBlock ? Math.Min(blockSize, totalUncompressed) : totalUncompressed];
        int outputOffset = 0;
        Decompressor? zstdDecompressor = compressionMode == CompressionModeZstd ? new Decompressor() : null;
        try
        {
            for (uint i = 0; i < compressedSizes.Length; i++)
            {
                uint csize = compressedSizes[i];
                ReadOnlySpan<byte> compressedBlock = reader.ReadBytes((int)csize, $"RSCC block {i} payload");
                int remaining = (int)totalUncompressed - outputOffset;
                int expectedOut = Math.Min((int)blockSize, remaining);

                if (expectedOut == 0 && csize == 0) continue;

                Span<byte> dest = output.AsSpan(reuseBlock ? 0 : outputOffset, expectedOut);
                if (compressionMode == CompressionModeZstd)
                {
                    int written;
                    try
                    {
                        written = zstdDecompressor!.Unwrap(compressedBlock, dest);
                    }
                    catch (Exception ex) when (ex is not InvalidDataException)
                    {
                        throw new InvalidDataException($"RSCC Zstd decompression failed at block {i}: {ex.Message}", ex);
                    }

                    if (written != expectedOut)
                    {
                        throw new InvalidDataException($"RSCC Zstd block {i} produced {written} bytes, expected {expectedOut}.");
                    }
                }
                else
                {
                    DecompressZlibBlock(compressedBlock, dest, i);
                }

                outputOffset += expectedOut;
            }
        }
        finally
        {
            zstdDecompressor?.Dispose();
        }

        if (outputOffset != totalUncompressed)
        {
            throw new InvalidDataException($"RSCC decompressed {outputOffset} bytes, expected {totalUncompressed}.");
        }

        return output;
    }

    // ZLibStream tolerates EOF before the checksum and can read past a finished frame. Feed the
    // last byte separately: only a complete, unpadded frame consumes it without requesting more.
    private sealed class ZlibFrameStream(byte[] frame) : MemoryStream(frame, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0) return 0;
            int remaining = (int)(Length - Position);
            if (remaining == 0) throw new InvalidDataException("Incomplete zlib frame.");
            return base.Read(buffer, offset, Math.Min(count, Math.Max(1, remaining - 1)));
        }
    }

    private static void DecompressZlibBlock(ReadOnlySpan<byte> compressedBlock, Span<byte> destination, uint blockIndex)
    {
        try
        {
            using var inputMs = new ZlibFrameStream(compressedBlock.ToArray());
            using var zlib = new ZLibStream(inputMs, CompressionMode.Decompress);
            int totalRead = 0;
            while (totalRead < destination.Length)
            {
                int read = zlib.Read(destination[totalRead..]);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
            }

            if (totalRead != destination.Length)
            {
                throw new InvalidDataException($"RSCC Deflate block {blockIndex} produced {totalRead} bytes, expected {destination.Length}.");
            }

            // Ensure no unexpected trailing uncompressed bytes remain in the block.
            Span<byte> probe = stackalloc byte[1];
            if (zlib.Read(probe) != 0)
            {
                throw new InvalidDataException($"RSCC Deflate block {blockIndex} produced more than expected {destination.Length} bytes.");
            }
            if (inputMs.Position != inputMs.Length)
                throw new InvalidDataException("Unexpected trailing bytes in zlib frame.");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw new InvalidDataException($"RSCC Deflate decompression failed at block {blockIndex}: {ex.Message}", ex);
        }
    }

    private static GodotBinaryResource ParseRsrc(ReadOnlySpan<byte> buffer, int headerOffset)
    {
        if (buffer.Length < headerOffset + 4 || !buffer[^4..].SequenceEqual("RSRC"u8))
            throw new InvalidDataException("RSRC resource is missing required trailing 'RSRC' end-of-file marker.");

        // Offsets are absolute within the original stream; only the EOF marker is outside the data.
        buffer = buffer[..^4];
        var reader = new SpanReader(buffer, headerOffset);

        uint bigEndian = reader.ReadUInt32("RSRC big_endian flag");
        if (bigEndian != 0)
        {
            throw new InvalidDataException("Big-endian Godot RSRC binary resources are not supported.");
        }

        uint useReal64Flag = reader.ReadUInt32("RSRC use_real64 flag");
        if (useReal64Flag > 1)
            throw new InvalidDataException("Invalid RSRC use_real64 boolean.");
        uint verMajor = reader.ReadUInt32("RSRC engine major version");
        uint verMinor = reader.ReadUInt32("RSRC engine minor version");
        if (verMajor != 4)
            throw new InvalidDataException($"Unsupported Godot engine version {verMajor}.{verMinor}; expected Godot 4.");
        uint formatVersion = reader.ReadUInt32("RSRC format version");
        if (formatVersion < MinSupportedFormatVersion || formatVersion > MaxSupportedFormatVersion)
        {
            throw new InvalidDataException(
                $"Unsupported Godot RSRC format version {formatVersion} (supported: {MinSupportedFormatVersion}..{MaxSupportedFormatVersion}).");
        }

        string rootType = reader.ReadUnicodeString("RSRC root type");
        // Godot 4 ResourceSaver leaves the legacy import offset zero. The last body ends at EOF.
        if (reader.ReadUInt64("RSRC importmd_ofs") != 0)
            throw new InvalidDataException("RSRC import metadata is not supported.");
        uint flags = reader.ReadUInt32("RSRC format flags");
        if ((flags & ~SupportedFormatFlags) != 0)
            throw new InvalidDataException("Unsupported RSRC format flags.");
        bool useReal64 = useReal64Flag != 0 || (flags & FormatFlagRealTIsDouble) != 0;
        bool hasUids = (flags & FormatFlagUids) != 0;
        bool hasScriptClass = (flags & FormatFlagHasScriptClass) != 0;

        _ = reader.ReadInt64("RSRC resource uid");
        string? scriptClass = hasScriptClass ? reader.ReadUnicodeString("RSRC script class") : null;

        for (int i = 0; i < ReservedHeaderFieldCount; i++)
        {
            if (reader.ReadUInt32("RSRC reserved header field") != 0)
                throw new InvalidDataException("Unsupported nonzero RSRC reserved header field.");
        }

        uint stringTableCount = reader.ReadUInt32("RSRC string table count");
        if (stringTableCount > MaxStringTableEntries)
        {
            throw new InvalidDataException($"RSRC string table count {stringTableCount} exceeds maximum {MaxStringTableEntries}.");
        }

        reader.RequireElements(stringTableCount, 4, "RSRC string table");
        string[] stringTable = new string[stringTableCount];
        for (uint i = 0; i < stringTableCount; i++)
        {
            stringTable[i] = reader.ReadUnicodeString($"RSRC string table entry {i}");
        }

        uint extCount = reader.ReadUInt32("RSRC external resource count");
        if (extCount > MaxResourceCount)
        {
            throw new InvalidDataException($"RSRC external resource count {extCount} exceeds maximum {MaxResourceCount}.");
        }

        reader.RequireElements(extCount, hasUids ? 16 : 8, "RSRC external resources");
        var externalResources = new List<GodotExternalResource>((int)extCount);
        for (uint i = 0; i < extCount; i++)
        {
            string extType = reader.ReadUnicodeString($"RSRC external resource {i} type");
            string extPath = reader.ReadUnicodeString($"RSRC external resource {i} path");
            long? extUid = hasUids ? reader.ReadInt64($"RSRC external resource {i} uid") : null;
            externalResources.Add(new GodotExternalResource(extType, extPath, extUid));
        }

        uint intCount = reader.ReadUInt32("RSRC internal resource count");
        if (intCount == 0 || intCount > MaxResourceCount)
        {
            throw new InvalidDataException($"Invalid RSRC internal resource count {intCount} (must be in 1..{MaxResourceCount}).");
        }

        reader.RequireElements(intCount, 12, "RSRC internal resource headers");
        var intHeaders = new (string Path, int Offset)[intCount];
        for (uint i = 0; i < intCount; i++)
        {
            string intPath = reader.ReadUnicodeString($"RSRC internal resource {i} path");
            ulong intOffset = reader.ReadUInt64($"RSRC internal resource {i} offset");
            if (intOffset >= (ulong)buffer.Length)
            {
                throw new InvalidDataException(
                    $"RSRC internal resource {i} offset {intOffset} is out of bounds for buffer length {buffer.Length}.");
            }

            intHeaders[i] = (intPath, (int)intOffset);
        }

        if (intHeaders[0].Offset != reader.Position)
            throw new InvalidDataException("RSRC first internal resource offset does not follow the resource table.");

        var context = new VariantContext(stringTable, useReal64, intCount, extCount);
        var internalResources = new List<GodotInternalResource>((int)intCount);
        for (int i = 0; i < intHeaders.Length; i++)
        {
            int start = intHeaders[i].Offset;
            int end = i + 1 < intHeaders.Length ? intHeaders[i + 1].Offset : buffer.Length;
            if (start >= end)
                throw new InvalidDataException($"Invalid RSRC internal resource {i} interval [{start}, {end}).");

            var body = new SpanReader(buffer[..end], start);
            string resType = body.ReadUnicodeString($"RSRC internal resource {i} type");
            uint propCount = body.ReadCount(8, $"RSRC internal resource {i} properties", variants: context);
            var props = new Dictionary<string, GodotVariantValue>(StringComparer.Ordinal);
            for (uint p = 0; p < propCount; p++)
            {
                string propName = ReadMappedString(ref body, stringTable, $"internal resource {i} property {p} name");
                if (!props.TryAdd(propName, ReadVariant(ref body, context, depth: 0)))
                    throw new InvalidDataException($"Duplicate property in RSRC internal resource {i} at index {p}.");
            }

            if (body.Position != end)
                throw new InvalidDataException($"RSRC internal resource {i} has {end - body.Position} unexpected trailing bytes.");
            internalResources.Add(new GodotInternalResource(intHeaders[i].Path, resType, props));
        }

        return new GodotBinaryResource(
            formatVersion,
            verMajor,
            verMinor,
            rootType,
            scriptClass,
            externalResources,
            internalResources);
    }

    private static string ReadMappedString(ref SpanReader reader, string[] stringTable, string context)
    {
        uint id = reader.ReadUInt32(context);
        if ((id & 0x8000_0000u) != 0)
        {
            uint len = id & 0x7FFF_FFFFu;
            if (len > int.MaxValue)
            {
                throw new InvalidDataException($"Inline string length {len} in {context} is out of range.");
            }

            ReadOnlySpan<byte> bytes = reader.ReadBytes((int)len, context);
            return DecodeUtf8TrimNull(bytes, context);
        }

        if (id >= (uint)stringTable.Length)
        {
            throw new InvalidDataException($"String table index {id} in {context} is out of range (table size {stringTable.Length}).");
        }

        return stringTable[id];
    }

    private sealed record VariantContext(string[] StringTable, bool UseReal64, uint InternalCount, uint ExternalCount)
    {
        private uint _remainingNodes = MaxVariantNodes;

        // Reserve siblings together before allocating a container. Packed elements are not Variant nodes.
        public void ReserveNodes(uint count, uint nodesPerEntry)
        {
            if (count > _remainingNodes / nodesPerEntry)
                throw new InvalidDataException($"RSRC Variant node budget exceeded (maximum {MaxVariantNodes}).");
            _remainingNodes -= count * nodesPerEntry;
        }
    }

    private static GodotVariantValue ReadVariant(ref SpanReader reader, VariantContext context, int depth)
    {
        if (depth > MaxRecursionDepth)
        {
            throw new InvalidDataException($"Godot RSRC variant nesting depth exceeded maximum {MaxRecursionDepth}.");
        }

        uint typeId = reader.ReadUInt32("RSRC variant type");
        int realBytes = context.UseReal64 ? 8 : 4;

        switch (typeId)
        {
            case VariantNil:
                return new GodotVariantValue(typeId, null);

            case VariantBool:
                return new GodotVariantValue(typeId, reader.ReadUInt32("VARIANT_BOOL") != 0);

            case VariantInt:
                return new GodotVariantValue(typeId, reader.ReadInt32("VARIANT_INT"));

            case VariantFloat:
                return new GodotVariantValue(typeId, reader.ReadFloat32("VARIANT_FLOAT"));

            case VariantString:
                return new GodotVariantValue(typeId, reader.ReadUnicodeString("VARIANT_STRING"));

            case VariantVector2:
                reader.Skip(2 * realBytes, "VARIANT_VECTOR2");
                return new GodotVariantValue(typeId, null);

            case VariantRect2:
                reader.Skip(4 * realBytes, "VARIANT_RECT2");
                return new GodotVariantValue(typeId, null);

            case VariantVector3:
                reader.Skip(3 * realBytes, "VARIANT_VECTOR3");
                return new GodotVariantValue(typeId, null);

            case VariantPlane:
                reader.Skip(4 * realBytes, "VARIANT_PLANE");
                return new GodotVariantValue(typeId, null);

            case VariantQuaternion:
                reader.Skip(4 * realBytes, "VARIANT_QUATERNION");
                return new GodotVariantValue(typeId, null);

            case VariantAabb:
                reader.Skip(6 * realBytes, "VARIANT_AABB");
                return new GodotVariantValue(typeId, null);

            case VariantBasis:
                reader.Skip(9 * realBytes, "VARIANT_BASIS");
                return new GodotVariantValue(typeId, null);

            case VariantTransform3D:
                reader.Skip(12 * realBytes, "VARIANT_TRANSFORM3D");
                return new GodotVariantValue(typeId, null);

            case VariantTransform2D:
                reader.Skip(6 * realBytes, "VARIANT_TRANSFORM2D");
                return new GodotVariantValue(typeId, null);

            case VariantColor:
                reader.Skip(4 * 4, "VARIANT_COLOR");
                return new GodotVariantValue(typeId, null);

            case VariantNodePath:
                SkipNodePath(ref reader, context.StringTable);
                return new GodotVariantValue(typeId, null);

            case VariantRid:
                _ = reader.ReadUInt32("VARIANT_RID");
                return new GodotVariantValue(typeId, null);

            case VariantObject:
                return new GodotVariantValue(typeId, ReadObjectReference(ref reader, context));

            case VariantDictionary:
            {
                uint count = reader.ReadCount(8, "VARIANT_DICTIONARY", sharedFlag: true, variants: context, nodesPerEntry: 2);
                var entries = new List<KeyValuePair<GodotVariantValue, GodotVariantValue>>();
                for (uint i = 0; i < count; i++)
                {
                    GodotVariantValue key = ReadVariant(ref reader, context, depth + 1);
                    GodotVariantValue val = ReadVariant(ref reader, context, depth + 1);
                    entries.Add(new KeyValuePair<GodotVariantValue, GodotVariantValue>(key, val));
                }

                return new GodotVariantValue(typeId, entries);
            }

            case VariantArray:
            {
                uint count = reader.ReadCount(4, "VARIANT_ARRAY", sharedFlag: true, variants: context);
                var items = new List<GodotVariantValue>();
                for (uint i = 0; i < count; i++)
                {
                    items.Add(ReadVariant(ref reader, context, depth + 1));
                }

                return new GodotVariantValue(typeId, items);
            }

            case VariantPackedByteArray:
            {
                uint len = reader.ReadUInt32("VARIANT_PACKED_BYTE_ARRAY length");
                if (len > MaxUncompressedBytes)
                {
                    throw new InvalidDataException($"VARIANT_PACKED_BYTE_ARRAY length {len} exceeds maximum {MaxUncompressedBytes}.");
                }

                byte[] bytes = reader.ReadBytes((int)len, "VARIANT_PACKED_BYTE_ARRAY data").ToArray();
                int pad = (int)((4 - (len % 4)) % 4);
                if (pad > 0)
                {
                    reader.Skip(pad, "VARIANT_PACKED_BYTE_ARRAY padding");
                }

                return new GodotVariantValue(typeId, bytes);
            }

            case VariantPackedInt32Array:
            {
                uint len = reader.ReadCount(4, "VARIANT_PACKED_INT32_ARRAY");

                int[] values = new int[len];
                for (uint i = 0; i < len; i++)
                {
                    values[i] = reader.ReadInt32("VARIANT_PACKED_INT32_ARRAY element");
                }

                return new GodotVariantValue(typeId, values);
            }

            case VariantPackedFloat32Array:
            {
                reader.SkipPacked(4, "VARIANT_PACKED_FLOAT32_ARRAY");
                return new GodotVariantValue(typeId, null);
            }

            case VariantPackedStringArray:
            {
                uint len = reader.ReadCount(4, "VARIANT_PACKED_STRING_ARRAY");

                string[] values = new string[len];
                for (uint i = 0; i < len; i++)
                {
                    values[i] = reader.ReadUnicodeString("VARIANT_PACKED_STRING_ARRAY element");
                }

                return new GodotVariantValue(typeId, values);
            }

            case VariantPackedVector2Array:
            {
                reader.SkipPacked(2 * realBytes, "VARIANT_PACKED_VECTOR2_ARRAY");
                return new GodotVariantValue(typeId, null);
            }

            case VariantPackedVector3Array:
            {
                reader.SkipPacked(3 * realBytes, "VARIANT_PACKED_VECTOR3_ARRAY");
                return new GodotVariantValue(typeId, null);
            }

            case VariantPackedColorArray:
            {
                reader.SkipPacked(16, "VARIANT_PACKED_COLOR_ARRAY");
                return new GodotVariantValue(typeId, null);
            }

            case VariantInt64:
                return new GodotVariantValue(typeId, reader.ReadInt64("VARIANT_INT64"));

            case VariantDouble:
                return new GodotVariantValue(typeId, reader.ReadFloat64("VARIANT_DOUBLE"));

            case VariantCallable:
            case VariantSignal:
                return new GodotVariantValue(typeId, null);

            case VariantStringName:
                return new GodotVariantValue(typeId, ReadMappedString(ref reader, context.StringTable, "VARIANT_STRING_NAME"));

            case VariantVector2I:
                reader.Skip(2 * 4, "VARIANT_VECTOR2I");
                return new GodotVariantValue(typeId, null);

            case VariantRect2I:
                reader.Skip(4 * 4, "VARIANT_RECT2I");
                return new GodotVariantValue(typeId, null);

            case VariantVector3I:
                reader.Skip(3 * 4, "VARIANT_VECTOR3I");
                return new GodotVariantValue(typeId, null);

            case VariantPackedInt64Array:
            {
                uint len = reader.ReadCount(8, "VARIANT_PACKED_INT64_ARRAY");

                long[] values = new long[len];
                for (uint i = 0; i < len; i++)
                {
                    values[i] = reader.ReadInt64("VARIANT_PACKED_INT64_ARRAY element");
                }

                return new GodotVariantValue(typeId, values);
            }

            case VariantPackedFloat64Array:
            {
                reader.SkipPacked(8, "VARIANT_PACKED_FLOAT64_ARRAY");
                return new GodotVariantValue(typeId, null);
            }

            case VariantVector4:
                reader.Skip(4 * realBytes, "VARIANT_VECTOR4");
                return new GodotVariantValue(typeId, null);

            case VariantVector4I:
                reader.Skip(4 * 4, "VARIANT_VECTOR4I");
                return new GodotVariantValue(typeId, null);

            case VariantProjection:
                reader.Skip(16 * realBytes, "VARIANT_PROJECTION");
                return new GodotVariantValue(typeId, null);

            case VariantPackedVector4Array:
            {
                reader.SkipPacked(4 * realBytes, "VARIANT_PACKED_VECTOR4_ARRAY");
                return new GodotVariantValue(typeId, null);
            }

            default:
                throw new InvalidDataException($"Unsupported Godot RSRC variant type ID {typeId}.");
        }
    }

    private static GodotObjectReference ReadObjectReference(ref SpanReader reader, VariantContext context)
    {
        uint objType = reader.ReadUInt32("VARIANT_OBJECT kind");
        switch (objType)
        {
            case (uint)GodotObjectRefKind.Empty:
                return new GodotObjectReference(GodotObjectRefKind.Empty, -1);

            case (uint)GodotObjectRefKind.ExternalResource:
            {
                string extType = reader.ReadUnicodeString("OBJECT_EXTERNAL_RESOURCE type");
                string extPath = reader.ReadUnicodeString("OBJECT_EXTERNAL_RESOURCE path");
                return new GodotObjectReference(GodotObjectRefKind.ExternalResource, -1, extType, extPath);
            }

            case (uint)GodotObjectRefKind.InternalResource:
            case (uint)GodotObjectRefKind.ExternalResourceIndex:
            {
                bool local = objType == (uint)GodotObjectRefKind.InternalResource;
                uint count = local ? context.InternalCount : context.ExternalCount;
                string table = local ? "internal" : "external";
                uint index = reader.ReadUInt32($"RSRC {table} resource index");
                if (index >= count)
                    throw new InvalidDataException($"RSRC {table} resource index {index} out of range (table size {count}).");
                return new GodotObjectReference((GodotObjectRefKind)objType, (int)index);
            }

            default:
                throw new InvalidDataException($"Unsupported Godot RSRC object reference kind {objType}.");
        }
    }

    private static void SkipNodePath(ref SpanReader reader, string[] stringTable)
    {
        ushort nameCount = reader.ReadUInt16("VARIANT_NODE_PATH name_count");
        ushort rawSubnameCount = reader.ReadUInt16("VARIANT_NODE_PATH subname_count");
        bool newFormat = (rawSubnameCount & 0x8000) != 0;
        int subnameCount = rawSubnameCount & 0x7FFF;
        uint flags = reader.ReadUInt32("VARIANT_NODE_PATH flags");

        for (int i = 0; i < nameCount; i++)
        {
            _ = ReadMappedString(ref reader, stringTable, "VARIANT_NODE_PATH name");
        }

        for (int i = 0; i < subnameCount; i++)
        {
            _ = ReadMappedString(ref reader, stringTable, "VARIANT_NODE_PATH subname");
        }

        if (!newFormat && (flags & 2u) != 0)
        {
            _ = reader.ReadUnicodeString("VARIANT_NODE_PATH legacy property");
        }
    }

    private static string DecodeUtf8TrimNull(ReadOnlySpan<byte> bytes, string context)
    {
        // The length may include one terminator, never a run of padding bytes.
        if (!bytes.IsEmpty && bytes[^1] == 0) bytes = bytes[..^1];
        if (bytes.Contains((byte)0))
            throw new InvalidDataException($"Unexpected NUL in {context}.");

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException($"Invalid UTF-8 string in {context}.");
        }
    }

    private ref struct SpanReader
    {
        private readonly ReadOnlySpan<byte> _data;
        public int Position;

        public SpanReader(ReadOnlySpan<byte> data, int position)
        {
            _data = data;
            Position = position;
        }

        public ReadOnlySpan<byte> ReadBytes(int count, string context)
        {
            if (count < 0 || Position < 0 || count > _data.Length - Position)
            {
                throw new InvalidDataException(
                    $"Godot binary resource truncated while reading {context} (need {count} bytes at offset {Position}, length {_data.Length}).");
            }

            ReadOnlySpan<byte> slice = _data.Slice(Position, count);
            Position += count;
            return slice;
        }

        public void RequireElements(uint count, int minimumBytes, string context)
        {
            int remaining = _data.Length - Position;
            if (count > remaining / minimumBytes)
                throw new InvalidDataException($"{context} count {count} cannot fit in {remaining} remaining bytes.");
        }

        public uint ReadCount(int minimumBytes, string context, bool sharedFlag = false,
            VariantContext? variants = null, uint nodesPerEntry = 1)
        {
            uint count = ReadUInt32(context);
            if (sharedFlag) count &= 0x7FFF_FFFFu;
            if (count > MaxCollectionLength)
                throw new InvalidDataException($"{context} count {count} exceeds maximum {MaxCollectionLength}.");
            variants?.ReserveNodes(count, nodesPerEntry);
            RequireElements(count, minimumBytes, context);
            return count;
        }

        public void SkipPacked(int width, string context)
        {
            int count = (int)ReadCount(width, context);
            Skip(count * width, context);
        }

        public void Skip(int count, string context)
        {
            _ = ReadBytes(count, context);
        }

        public ushort ReadUInt16(string context) => BinaryPrimitives.ReadUInt16LittleEndian(ReadBytes(2, context));

        public uint ReadUInt32(string context) => BinaryPrimitives.ReadUInt32LittleEndian(ReadBytes(4, context));

        public int ReadInt32(string context) => BinaryPrimitives.ReadInt32LittleEndian(ReadBytes(4, context));

        public ulong ReadUInt64(string context) => BinaryPrimitives.ReadUInt64LittleEndian(ReadBytes(8, context));

        public long ReadInt64(string context) => BinaryPrimitives.ReadInt64LittleEndian(ReadBytes(8, context));

        public float ReadFloat32(string context) => BinaryPrimitives.ReadSingleLittleEndian(ReadBytes(4, context));

        public double ReadFloat64(string context) => BinaryPrimitives.ReadDoubleLittleEndian(ReadBytes(8, context));

        public string ReadUnicodeString(string context)
        {
            uint len = ReadUInt32(context);
            if (len > MaxUncompressedBytes)
            {
                throw new InvalidDataException($"Unicode string length {len} in {context} exceeds maximum {MaxUncompressedBytes}.");
            }

            if (len == 0)
            {
                return string.Empty;
            }

            ReadOnlySpan<byte> bytes = ReadBytes((int)len, context);
            return DecodeUtf8TrimNull(bytes, context);
        }
    }
}
