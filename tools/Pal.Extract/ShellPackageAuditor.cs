using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Pal.Extract;

public sealed record GdpcEntry(string Path, ulong Offset, ulong Size, uint Flags);

public sealed record GdpcManifest(
    uint FormatVersion,
    uint Major,
    uint Minor,
    uint Patch,
    uint PackFlags,
    IReadOnlyList<GdpcEntry> Entries,
    ulong FileBase = 0);

public sealed record ShellPackageAuditResult(
    bool Passed,
    long PckByteLength,
    GdpcManifest? PckManifest,
    IReadOnlyList<string> ZipEntries,
    IReadOnlyList<string> Violations);

/// <summary>Pure .NET GDPC and ZipFile zero-copyright auditor for Windows x64 shell exports (M11-4 #360).</summary>
public static class ShellPackageAuditor
{
    public const long MaxShellPckBytes = 10L * 1024L * 1024L;
    private const int GdpcReservedHeaderBytes = 16 * 4;
    private const int GdpcMinHeaderBytes = 4 + 4 * 5 + 8 + GdpcReservedHeaderBytes;
    private const int GdpcEntryMetadataBytes = 8 + 8 + 16 + 4;
    private const uint GdpcPackFlagEncryptedDir = 1u;

    public static readonly string[] RequiredRelativeFiles =
    [
        "Pal.Game.exe",
        "Pal.Game.console.exe",
        "Pal.Game.pck",
        "README-ASSETS.txt",
        "data_Pal.Game_windows_x86_64/Pal.Game.dll",
        "data_Pal.Game_windows_x86_64/Pal.Core.dll",
        "data_Pal.Game_windows_x86_64/GodotSharp.dll",
    ];

    private static readonly string[] ForbiddenDirectorySegments = ["Assets", "Samples", "Editor"];
    private static readonly string[] ForbiddenExtensions = [".mkf", ".slf", ".ogg", ".wav", ".ogv"];
    private static readonly string[] ForbiddenExactFileNames = ["m.msg", "word.dat"];

    public static GdpcManifest ReadGdpc(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek)
            throw new InvalidDataException("GDPC stream must be seekable.");

        stream.Seek(0, SeekOrigin.Begin);
        using var br = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        if (stream.Length < GdpcMinHeaderBytes)
            throw new InvalidDataException($"GDPC stream is too short ({stream.Length} bytes).");

        byte[] magicBytes = ReadExact(br, 4, "GDPC magic");
        string magic = Encoding.ASCII.GetString(magicBytes);
        if (!string.Equals(magic, "GDPC", StringComparison.Ordinal))
            throw new InvalidDataException($"Invalid GDPC magic header: expected 'GDPC', got '{magic}'.");

        uint formatVersion = br.ReadUInt32();
        if (formatVersion is not (2u or 3u or 4u))
            throw new InvalidDataException($"Unsupported GDPC format version: {formatVersion} (expected 2, 3, or 4).");

        uint major = br.ReadUInt32();
        uint minor = br.ReadUInt32();
        uint patch = br.ReadUInt32();
        uint packFlags = br.ReadUInt32();
        if ((packFlags & GdpcPackFlagEncryptedDir) != 0u)
            throw new InvalidDataException("GDPC pack directory is encrypted and cannot be audited.");

        ulong fileBase = br.ReadUInt64(); // file_base
        if (fileBase > (ulong)stream.Length)
            throw new InvalidDataException($"GDPC file_base {fileBase} exceeds stream length {stream.Length}.");
        long dirOffset = -1;
        if (formatVersion >= 3u)
        {
            ulong rawDirOffset = br.ReadUInt64();
            if (rawDirOffset > (ulong)stream.Length)
                throw new InvalidDataException($"GDPC directory offset {rawDirOffset} exceeds stream length {stream.Length}.");
            dirOffset = checked((long)rawDirOffset);
        }

        // reserved[16] (64 bytes)
        _ = ReadExact(br, GdpcReservedHeaderBytes, "GDPC reserved header");

        if (formatVersion >= 3u)
            stream.Seek(dirOffset, SeekOrigin.Begin);

        if (stream.Position + 4 > stream.Length)
            throw new InvalidDataException("GDPC stream ended before file count.");

        uint fileCount = br.ReadUInt32();
        if (fileCount > 1_000_000u)
            throw new InvalidDataException($"GDPC file count {fileCount} exceeds sanity limit.");

        var entries = new List<GdpcEntry>(checked((int)Math.Min(fileCount, 4096u)));
        for (uint i = 0; i < fileCount; i++)
        {
            if (stream.Position + 4 > stream.Length)
                throw new InvalidDataException($"GDPC stream truncated at entry {i} path length.");

            uint pathLen = br.ReadUInt32();
            if (pathLen == 0u || pathLen > 65536u || stream.Position + pathLen + GdpcEntryMetadataBytes > stream.Length)
                throw new InvalidDataException($"GDPC entry {i} has invalid path length {pathLen}.");

            byte[] pathBytes = ReadExact(br, checked((int)pathLen), $"GDPC entry {i} path");
            string rawPath = Encoding.UTF8.GetString(pathBytes).TrimEnd('\0').Replace('\\', '/');
            string normalizedPath = rawPath.StartsWith("res://", StringComparison.Ordinal)
                ? rawPath
                : "res://" + rawPath.TrimStart('/');

            ulong offset = br.ReadUInt64();
            ulong size = br.ReadUInt64();
            _ = ReadExact(br, 16, $"GDPC entry {i} md5");
            uint flags = br.ReadUInt32();

            entries.Add(new GdpcEntry(normalizedPath, offset, size, flags));
        }

        entries.Sort(static (a, b) => string.CompareOrdinal(a.Path, b.Path));
        return new GdpcManifest(formatVersion, major, minor, patch, packFlags, entries, fileBase);
    }

    public static byte[] ReadGdpcEntryBytes(Stream stream, GdpcManifest manifest, GdpcEntry entry, ulong maxBytes = 64UL * 1024UL * 1024UL)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(entry);
        if ((entry.Flags & 1u) != 0u)
            throw new InvalidDataException($"GDPC entry '{entry.Path}' is encrypted and cannot be read.");
        if (entry.Size > maxBytes)
            throw new InvalidDataException($"GDPC entry '{entry.Path}' size {entry.Size} exceeds audit limit {maxBytes}.");
        ulong fileLen = (ulong)stream.Length;
        if (entry.Offset > fileLen - manifest.FileBase)
            throw new InvalidDataException($"GDPC entry '{entry.Path}' offset is out of range.");
        ulong absOffset = manifest.FileBase + entry.Offset;
        if (entry.Size > fileLen - absOffset)
            throw new InvalidDataException($"GDPC entry '{entry.Path}' bounds exceed stream length.");

        stream.Seek(checked((long)absOffset), SeekOrigin.Begin);
        int len = checked((int)entry.Size);
        byte[] buffer = new byte[len];
        int readTotal = 0;
        while (readTotal < len)
        {
            int n = stream.Read(buffer, readTotal, len - readTotal);
            if (n <= 0)
                throw new InvalidDataException($"Unexpected EOF while reading GDPC entry '{entry.Path}'.");
            readTotal += n;
        }
        return buffer;
    }

    public static string? MatchForbiddenPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        string normalized = path.Replace('\\', '/');
        if (normalized.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
            normalized = normalized["res://".Length..];

        bool isDirectoryOnly = normalized.EndsWith('/');
        string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return null;

        int dirSegmentLimit = isDirectoryOnly ? segments.Length : segments.Length - 1;
        for (int i = 0; i < dirSegmentLimit; i++)
        {
            foreach (string forbiddenDir in ForbiddenDirectorySegments)
            {
                if (string.Equals(segments[i], forbiddenDir, StringComparison.OrdinalIgnoreCase))
                    return $"forbidden directory '{forbiddenDir}/'";
            }
        }

        if (!isDirectoryOnly)
        {
            string fileName = segments[^1];
            foreach (string forbiddenExact in ForbiddenExactFileNames)
            {
                if (string.Equals(fileName, forbiddenExact, StringComparison.OrdinalIgnoreCase))
                    return $"forbidden file '{forbiddenExact}'";
            }

            foreach (string forbiddenExt in ForbiddenExtensions)
            {
                if (fileName.EndsWith(forbiddenExt, StringComparison.OrdinalIgnoreCase))
                    return $"forbidden extension '*{forbiddenExt}'";
            }
        }

        return null;
    }

    public static ShellPackageAuditResult Audit(
        IReadOnlyList<string> exportRelativeFiles,
        Stream pckStream,
        long pckByteLength,
        Stream zipStream,
        string expectedTopLevelDir)
    {
        ArgumentNullException.ThrowIfNull(exportRelativeFiles);
        ArgumentNullException.ThrowIfNull(pckStream);
        ArgumentNullException.ThrowIfNull(zipStream);
        if (string.IsNullOrWhiteSpace(expectedTopLevelDir))
            throw new ArgumentException("Expected top-level directory cannot be empty.", nameof(expectedTopLevelDir));

        var violations = new List<string>();
        string topPrefix = expectedTopLevelDir.Trim().Trim('/') + "/";

        // 1. Export directory checks
        var normalizedExportSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string rawRel in exportRelativeFiles)
        {
            string rel = rawRel.Replace('\\', '/').TrimStart('/');
            normalizedExportSet.Add(rel);
            string? forbidden = MatchForbiddenPath(rel);
            if (forbidden is not null)
                violations.Add($"Export directory contains {forbidden}: '{rel}'");
        }

        foreach (string required in RequiredRelativeFiles)
        {
            if (!normalizedExportSet.Contains(required))
                violations.Add($"Export directory is missing required file: '{required}'");
        }

        // 2. Pal.Game.pck size + GDPC directory audit
        if (pckByteLength <= 0)
        {
            violations.Add($"Shell Pal.Game.pck must be non-empty (got {pckByteLength} bytes).");
        }
        else if (pckByteLength >= MaxShellPckBytes)
        {
            violations.Add(
                $"Shell Pal.Game.pck size {pckByteLength} bytes exceeds the < 10 MB ({MaxShellPckBytes} bytes) limit.");
        }

        GdpcManifest? pckManifest = null;
        try
        {
            pckManifest = ReadGdpc(pckStream);
            foreach (GdpcEntry entry in pckManifest.Entries)
            {
                string? forbidden = MatchForbiddenPath(entry.Path);
                if (forbidden is not null)
                    violations.Add($"Pal.Game.pck contains {forbidden}: '{entry.Path}'");
            }
        }
        catch (InvalidDataException ex)
        {
            violations.Add($"Failed to parse Pal.Game.pck GDPC directory: {ex.Message}");
        }

        // 3. ZipArchive structure, required files, and zero-copyright audit
        var zipEntries = new List<string>();
        var zipRelativeFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            zipStream.Seek(0, SeekOrigin.Begin);
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.Entries.Count == 0)
            {
                violations.Add("Portable zip archive is empty.");
            }
            else
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string fullName = entry.FullName.Replace('\\', '/');
                    zipEntries.Add(fullName);

                    if (fullName.StartsWith('/') || fullName.Split('/').Contains("..", StringComparer.Ordinal))
                    {
                        violations.Add($"Zip entry has unsafe path: '{fullName}'");
                        continue;
                    }

                    if (!fullName.StartsWith(topPrefix, StringComparison.Ordinal))
                    {
                        violations.Add($"Zip entry is outside required single top-level directory '{topPrefix}': '{fullName}'");
                    }
                    else if (!fullName.EndsWith('/'))
                    {
                        string relInZip = fullName[topPrefix.Length..];
                        zipRelativeFiles.Add(relInZip);
                        if (string.Equals(relInZip, "Pal.Game.pck", StringComparison.OrdinalIgnoreCase))
                        {
                            if (entry.Length >= MaxShellPckBytes)
                            {
                                violations.Add(
                                    $"Zip archive Pal.Game.pck size {entry.Length} bytes exceeds the < 10 MB ({MaxShellPckBytes} bytes) limit.");
                            }
                            if (pckByteLength > 0 && entry.Length != pckByteLength)
                            {
                                violations.Add(
                                    $"Zip archive Pal.Game.pck size ({entry.Length} bytes) does not match audited export Pal.Game.pck size ({pckByteLength} bytes).");
                            }
                        }
                    }

                    string? forbidden = MatchForbiddenPath(fullName);
                    if (forbidden is not null)
                        violations.Add($"Zip archive contains {forbidden}: '{fullName}'");
                }

                foreach (string required in RequiredRelativeFiles)
                {
                    if (!zipRelativeFiles.Contains(required))
                        violations.Add($"Zip archive is missing required file: '{topPrefix}{required}'");
                }
            }
        }
        catch (InvalidDataException ex)
        {
            violations.Add($"Failed to read portable zip archive: {ex.Message}");
        }

        zipEntries.Sort(StringComparer.Ordinal);
        return new ShellPackageAuditResult(
            Passed: violations.Count == 0,
            PckByteLength: pckByteLength,
            PckManifest: pckManifest,
            ZipEntries: zipEntries,
            Violations: violations);
    }

    public static string FormatPckManifest(ShellPackageAuditResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var sb = new StringBuilder();
        sb.AppendLine("# godot-pal Windows x64 shell package PCK manifest (redacted)");
        sb.AppendLine($"Status: {(result.Passed ? "PASSED" : "FAILED")}");
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"PckSizeBytes: {result.PckByteLength}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"MaxAllowedBytes: {MaxShellPckBytes}"));
        if (result.PckManifest is not null)
        {
            GdpcManifest m = result.PckManifest;
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"GdpcFormatVersion: {m.FormatVersion}"));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"GodotVersion: {m.Major}.{m.Minor}.{m.Patch}"));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"EntryCount: {m.Entries.Count}"));
            sb.AppendLine("---");
            foreach (GdpcEntry entry in m.Entries)
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{entry.Size,10}  {entry.Path}"));
        }
        else
        {
            sb.AppendLine("GdpcFormatVersion: unavailable");
            sb.AppendLine("EntryCount: 0");
        }
        return sb.ToString();
    }

    public static ShellPackageAuditResult AuditFiles(
        string exportDir,
        string zipPath,
        string expectedTopLevelDir,
        string? manifestOutPath = null)
    {
        if (string.IsNullOrWhiteSpace(exportDir) || !Directory.Exists(exportDir))
            throw new InvalidDataException($"Export directory does not exist: '{exportDir}'.");
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            throw new InvalidDataException($"Zip file does not exist: '{zipPath}'.");

        string fullExportDir = Path.GetFullPath(exportDir);
        string[] exportRelativeFiles = Directory.EnumerateFiles(fullExportDir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(fullExportDir, f).Replace('\\', '/'))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

        string pckPath = Path.Combine(fullExportDir, "Pal.Game.pck");
        if (!File.Exists(pckPath))
            throw new InvalidDataException("Export directory is missing required file 'Pal.Game.pck'.");

        ShellPackageAuditResult result;
        using (var pckStream = File.OpenRead(pckPath))
        using (var zipStream = File.OpenRead(zipPath))
        {
            result = Audit(exportRelativeFiles, pckStream, pckStream.Length, zipStream, expectedTopLevelDir);
        }

        if (!string.IsNullOrWhiteSpace(manifestOutPath))
        {
            string fullManifest = Path.GetFullPath(manifestOutPath);
            string? parent = Path.GetDirectoryName(fullManifest);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            File.WriteAllText(fullManifest, FormatPckManifest(result), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        return result;
    }

    private static byte[] ReadExact(BinaryReader br, int count, string label)
    {
        byte[] bytes = br.ReadBytes(count);
        if (bytes.Length != count)
            throw new InvalidDataException($"Unexpected end of stream while reading {label} (expected {count} bytes, got {bytes.Length}).");
        return bytes;
    }
}
