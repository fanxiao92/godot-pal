using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Pal.Core;
using Pal.Core.Logging;

namespace Pal.Extract;

public enum ApkAuditMode
{
    Shell,
    Embedded,
}

public sealed record ApkEntrySummary(string Path, long UncompressedBytes);

public sealed record ApkNestedPckAudit(
    string EntryPath,
    long ByteLength,
    GdpcManifest? Manifest);

public sealed record ApkPackageAuditResult(
    bool Passed,
    ApkAuditMode Mode,
    long ApkByteLength,
    long ShellAssetsByteLength,
    long MaxShellAssetsBytes,
    IReadOnlyList<string> SigningSchemes,
    IReadOnlyList<ApkEntrySummary> ApkEntries,
    IReadOnlyList<ApkNestedPckAudit> NestedPcks,
    IReadOnlyList<string> Violations);

/// <summary>Pure .NET Android APK zero-copyright (shell) and completeness (embedded) auditor using ZipArchive (zero external tools).</summary>
public static class ApkPackageAuditor
{
    public const long DefaultMaxShellAssetsBytes = ShellPackageAuditor.MaxShellPckBytes;
    private const long MaxNestedPckAuditBytes = 128L * 1024L * 1024L;

    private const uint ZipEocdSignature = 0x06054b50u;
    private const int ZipEocdMinLength = 22;
    private const int ZipMaxCommentLength = 65535;
    private const uint ApkSigSchemeV2Id = 0x7109871au;
    private const uint ApkSigSchemeV3Id = 0xf05368c0u;
    private const uint ApkSigSchemeV31Id = 0x1b93ad61u;
    private static readonly byte[] ApkSigBlockMagic = "APK Sig Block 42"u8.ToArray();

    public static readonly string[] RequiredManagedAssemblies =
    [
        "Pal.Game.dll",
        "Pal.Core.dll",
        "GodotSharp.dll",
    ];

    public const string RequiredArm64EngineLib = "lib/arm64-v8a/libgodot_android.so";

    public static readonly string[] RequiredEmbeddedAssetFiles =
    [
        "Dialogue/Dialogue/Font.tres",
        "World/WorldManifest.tres",
        "Audio/PalAudioManifest.tres",
        "Cutscenes/PalCutsceneManifest.tres",
        "CampaignData/PalCampaignData.tres",
        "UiSprite/Sprites/9.res",
        "EffectSprite/Sprites/10.res",
    ];

    public static readonly string[] RequiredEmbeddedAssetDirectories =
    [
        "FireEffects/Sprites/",
        "FighterSprites/Sprites/",
        "EnemySprites/Sprites/",
        "ItemBitmaps/Sprites/",
    ];

    private static readonly string[] EmbeddedForbiddenDirectorySegments = ["Samples", "Editor"];
    private static readonly string[] EmbeddedForbiddenRawExtensions = [".mkf", ".slf", ".msg", ".avi", ".pat", ".wor"];
    private static readonly string[] EmbeddedForbiddenRawExactFileNames = ["m.msg", "word.dat"];

    private static readonly string[] RuntimeAssemblyExtensions =
    [
        ".dll",
        ".pdb",
        ".so",
        ".deps.json",
        ".runtimeconfig.json",
    ];

    public static bool TryParseMode(string? value, out ApkAuditMode mode)
    {
        if (string.Equals(value, "shell", StringComparison.OrdinalIgnoreCase))
        {
            mode = ApkAuditMode.Shell;
            return true;
        }

        if (string.Equals(value, "embedded", StringComparison.OrdinalIgnoreCase))
        {
            mode = ApkAuditMode.Embedded;
            return true;
        }

        mode = default;
        return false;
    }

    public static ApkPackageAuditResult Audit(
        Stream apkStream,
        ApkAuditMode mode,
        long maxShellAssetsBytes = DefaultMaxShellAssetsBytes)
    {
        ArgumentNullException.ThrowIfNull(apkStream);
        if (!apkStream.CanSeek)
            throw new InvalidDataException("APK stream must be seekable.");
        if (maxShellAssetsBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxShellAssetsBytes), "Max shell assets size must be positive.");

        long apkByteLength = apkStream.Length;
        var violations = new List<string>();
        var entries = new List<ApkEntrySummary>();
        var nestedPcks = new List<ApkNestedPckAudit>();
        var signingSchemes = new List<string>();
        long shellAssetsByteLength = 0;

        if (apkByteLength <= 0)
        {
            violations.Add("APK archive is empty (0 bytes).");
            return new ApkPackageAuditResult(
                Passed: false,
                Mode: mode,
                ApkByteLength: apkByteLength,
                ShellAssetsByteLength: 0,
                MaxShellAssetsBytes: maxShellAssetsBytes,
                SigningSchemes: signingSchemes,
                ApkEntries: entries,
                NestedPcks: nestedPcks,
                Violations: violations);
        }

        var filePathSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var virtualAssetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool hasManifest = false;
        bool hasClassesDex = false;
        bool hasArm64EngineLib = false;
        var foundAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasV1Sf = false;
        bool hasV1SigBlock = false;

        try
        {
            apkStream.Seek(0, SeekOrigin.Begin);
            using var archive = new ZipArchive(apkStream, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.Entries.Count == 0)
            {
                violations.Add("APK archive contains no entries.");
            }
            else
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string fullName = entry.FullName.Replace('\\', '/');
                    entries.Add(new ApkEntrySummary(fullName, entry.Length));

                    if (fullName.StartsWith('/') || fullName.Split('/').Contains("..", StringComparer.Ordinal))
                    {
                        violations.Add($"APK entry has unsafe path: '{fullName}'");
                        continue;
                    }

                    bool isDir = fullName.EndsWith('/');
                    if (!isDir)
                        filePathSet.Add(fullName);

                    // Required structure tracking
                    if (!isDir && string.Equals(fullName, "AndroidManifest.xml", StringComparison.Ordinal))
                        hasManifest = true;

                    if (!isDir && IsRootClassesDex(fullName))
                        hasClassesDex = true;

                    if (!isDir && string.Equals(fullName, RequiredArm64EngineLib, StringComparison.Ordinal))
                        hasArm64EngineLib = true;

                    if (!isDir && fullName.StartsWith("assets/", StringComparison.Ordinal))
                    {
                        string fileName = Path.GetFileName(fullName);
                        foreach (string asm in RequiredManagedAssemblies)
                        {
                            if (string.Equals(fileName, asm, StringComparison.OrdinalIgnoreCase))
                                foundAssemblies.Add(asm);
                        }
                    }

                    // v1 JAR signature tracking
                    if (!isDir && fullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase))
                    {
                        string metaFile = fullName["META-INF/".Length..];
                        if (!metaFile.Contains('/'))
                        {
                            if (metaFile.EndsWith(".SF", StringComparison.OrdinalIgnoreCase) && entry.Length > 0)
                                hasV1Sf = true;
                            else if ((metaFile.EndsWith(".RSA", StringComparison.OrdinalIgnoreCase)
                                || metaFile.EndsWith(".DSA", StringComparison.OrdinalIgnoreCase)
                                || metaFile.EndsWith(".EC", StringComparison.OrdinalIgnoreCase))
                                && entry.Length > 0)
                                hasV1SigBlock = true;
                        }
                    }

                    // Mode-specific entry checks
                    string auditPath = StripApkAssetsContainerPrefix(fullName);
                    if (!isDir && fullName.StartsWith("assets/", StringComparison.Ordinal))
                        virtualAssetPaths.Add(auditPath);

                    bool isPck = !isDir && fullName.EndsWith(".pck", StringComparison.OrdinalIgnoreCase);

                    if (mode == ApkAuditMode.Shell)
                    {
                        if (!isDir && (IsCountedShellAssetEntry(fullName) || isPck))
                            shellAssetsByteLength += entry.Length;

                        string? forbidden = ShellPackageAuditor.MatchForbiddenPath(auditPath);
                        if (forbidden is not null)
                            violations.Add($"APK contains {forbidden}: '{fullName}'");
                    }
                    else
                    {
                        string? forbidden = MatchEmbeddedForbiddenPath(auditPath);
                        if (forbidden is not null)
                            violations.Add($"Embedded APK contains {forbidden}: '{fullName}'");
                    }

                    if (isPck)
                    {
                        AuditNestedPck(entry, fullName, mode, nestedPcks, virtualAssetPaths, violations);
                    }
                }
            }
        }
        catch (InvalidDataException ex)
        {
            violations.Add($"Failed to read APK zip archive: {ex.Message}");
        }

        // Detect signing schemes (v1 JAR + v2/v3/v3.1 APK Signing Block)
        if (hasV1Sf && hasV1SigBlock)
            signingSchemes.Add("v1");

        foreach (string blockScheme in DetectApkSigningBlockSchemes(apkStream))
        {
            if (!signingSchemes.Contains(blockScheme, StringComparer.Ordinal))
                signingSchemes.Add(blockScheme);
        }

        // Required APK structure checks (both modes)
        if (!hasManifest)
            violations.Add("APK is missing required file: 'AndroidManifest.xml'.");
        if (!hasClassesDex)
            violations.Add("APK is missing required Dalvik bytecode: 'classes.dex' (or 'classes*.dex').");
        if (!hasArm64EngineLib)
            violations.Add($"APK is missing required arm64 engine native library: '{RequiredArm64EngineLib}'.");
        foreach (string asm in RequiredManagedAssemblies)
        {
            if (!foundAssemblies.Contains(asm))
                violations.Add($"APK is missing required managed assembly under 'assets/': '{asm}'.");
        }
        if (signingSchemes.Count == 0)
            violations.Add("APK is missing a valid signature (expected APK Signature Scheme v2/v3 signing block or v1 META-INF/*.SF + *.RSA/DSA/EC).");

        if (mode == ApkAuditMode.Shell)
        {
            if (shellAssetsByteLength >= maxShellAssetsBytes)
            {
                violations.Add(
                    $"Shell APK assets payload size {shellAssetsByteLength} bytes exceeds the < {maxShellAssetsBytes} bytes limit.");
            }
        }
        else
        {
            ValidateEmbeddedCoreAssets(virtualAssetPaths, violations);
        }

        entries.Sort(static (a, b) => string.CompareOrdinal(a.Path, b.Path));
        nestedPcks.Sort(static (a, b) => string.CompareOrdinal(a.EntryPath, b.EntryPath));

        return new ApkPackageAuditResult(
            Passed: violations.Count == 0,
            Mode: mode,
            ApkByteLength: apkByteLength,
            ShellAssetsByteLength: shellAssetsByteLength,
            MaxShellAssetsBytes: maxShellAssetsBytes,
            SigningSchemes: signingSchemes,
            ApkEntries: entries,
            NestedPcks: nestedPcks,
            Violations: violations);
    }

    public static string FormatManifest(ApkPackageAuditResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        string modeLabel = result.Mode == ApkAuditMode.Shell ? "shell" : "embedded";
        string signingLabel = result.SigningSchemes.Count == 0 ? "none" : string.Join(", ", result.SigningSchemes);

        var sb = new StringBuilder();
        sb.AppendLine("# godot-pal Android APK audit manifest (redacted)");
        sb.AppendLine($"Mode: {modeLabel}");
        sb.AppendLine($"Status: {(result.Passed ? "PASSED" : "FAILED")}");
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"ApkSizeBytes: {result.ApkByteLength}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"ShellAssetsBytes: {result.ShellAssetsByteLength}"));
        sb.AppendLine(result.Mode == ApkAuditMode.Shell
            ? string.Create(CultureInfo.InvariantCulture, $"MaxShellAssetsBytes: {result.MaxShellAssetsBytes}")
            : "MaxShellAssetsBytes: unbounded");
        sb.AppendLine($"SigningSchemes: {signingLabel}");
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"EntryCount: {result.ApkEntries.Count}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"NestedPckCount: {result.NestedPcks.Count}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Violations: {result.Violations.Count}"));
        sb.AppendLine("---");
        foreach (ApkEntrySummary entry in result.ApkEntries)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{entry.UncompressedBytes,10}  {entry.Path}"));
        }

        foreach (ApkNestedPckAudit nested in result.NestedPcks)
        {
            sb.AppendLine($"--- nested-pck: {nested.EntryPath} ({nested.ByteLength.ToString(CultureInfo.InvariantCulture)} bytes) ---");
            if (nested.Manifest is not null)
            {
                foreach (GdpcEntry ge in nested.Manifest.Entries)
                    sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{ge.Size,10}  {ge.Path}"));
            }
            else
            {
                sb.AppendLine("(unreadable GDPC manifest)");
            }
        }

        return sb.ToString();
    }

    public static ApkPackageAuditResult AuditFile(
        string apkPath,
        ApkAuditMode mode,
        string? manifestOutPath = null,
        long maxShellAssetsBytes = DefaultMaxShellAssetsBytes)
    {
        var redactor = LogPathRedactor.CreateFromEnvironment();
        if (string.IsNullOrWhiteSpace(apkPath) || !File.Exists(apkPath))
        {
            string redacted = string.IsNullOrWhiteSpace(apkPath) ? "<empty>" : redactor.Redact(apkPath);
            throw new InvalidDataException($"APK file does not exist: '{redacted}'.");
        }

        ApkPackageAuditResult result;
        using (var fs = File.OpenRead(apkPath))
        {
            result = Audit(fs, mode, maxShellAssetsBytes);
        }

        if (!string.IsNullOrWhiteSpace(manifestOutPath))
        {
            string fullManifest = Path.GetFullPath(manifestOutPath);
            string? parent = Path.GetDirectoryName(fullManifest);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            File.WriteAllText(fullManifest, FormatManifest(result), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        return result;
    }

    private static void AuditNestedPck(
        ZipArchiveEntry entry,
        string fullName,
        ApkAuditMode mode,
        List<ApkNestedPckAudit> nestedPcks,
        HashSet<string> virtualAssetPaths,
        List<string> violations)
    {
        string fileName = Path.GetFileName(fullName);
        if (mode == ApkAuditMode.Shell && IsExternalAssetPackFileName(fileName))
        {
            violations.Add($"Shell APK contains forbidden external asset pack: '{fullName}'");
        }

        if (entry.Length > MaxNestedPckAuditBytes)
        {
            nestedPcks.Add(new ApkNestedPckAudit(fullName, entry.Length, null));
            violations.Add($"Nested .pck '{fullName}' size {entry.Length} bytes exceeds audit read limit ({MaxNestedPckAuditBytes} bytes).");
            return;
        }

        try
        {
            using var entryStream = entry.Open();
            using var ms = new MemoryStream(checked((int)Math.Min(entry.Length, MaxNestedPckAuditBytes)));
            entryStream.CopyTo(ms);
            ms.Position = 0;

            GdpcManifest manifest = ShellPackageAuditor.ReadGdpc(ms);
            nestedPcks.Add(new ApkNestedPckAudit(fullName, ms.Length, manifest));

            foreach (GdpcEntry ge in manifest.Entries)
            {
                string virtualPath = ge.Path.StartsWith("res://", StringComparison.OrdinalIgnoreCase)
                    ? ge.Path["res://".Length..]
                    : ge.Path.TrimStart('/');
                virtualAssetPaths.Add(virtualPath);

                string? forbidden = mode == ApkAuditMode.Shell
                    ? ShellPackageAuditor.MatchForbiddenPath(ge.Path)
                    : MatchEmbeddedForbiddenPath(ge.Path);
                if (forbidden is not null)
                    violations.Add($"Nested .pck '{fullName}' contains {forbidden}: '{ge.Path}'");
            }
        }
        catch (InvalidDataException ex)
        {
            nestedPcks.Add(new ApkNestedPckAudit(fullName, entry.Length, null));
            violations.Add($"Failed to parse nested .pck '{fullName}' GDPC directory: {ex.Message}");
        }
    }

    private static void ValidateEmbeddedCoreAssets(
        HashSet<string> virtualAssetPaths,
        List<string> violations)
    {
        foreach (string requiredFile in RequiredEmbeddedAssetFiles)
        {
            string expectedPath = "Assets/" + requiredFile;
            string expectedRemapPath = expectedPath + ".remap";
            if (!virtualAssetPaths.Contains(expectedPath) && !virtualAssetPaths.Contains(expectedRemapPath))
            {
                violations.Add($"Embedded APK is missing required core modern asset: 'assets/{expectedPath}'");
            }
        }

        foreach (string requiredDir in RequiredEmbeddedAssetDirectories)
        {
            string expectedPrefix = "Assets/" + requiredDir;
            bool hasAny = virtualAssetPaths.Any(p =>
                p.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase)
                && p.Length > expectedPrefix.Length);
            if (!hasAny)
            {
                violations.Add($"Embedded APK is missing required core modern asset domain files under: 'assets/{expectedPrefix}'");
            }
        }
    }

    private static string? MatchEmbeddedForbiddenPath(string path)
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
            foreach (string forbiddenDir in EmbeddedForbiddenDirectorySegments)
            {
                if (string.Equals(segments[i], forbiddenDir, StringComparison.OrdinalIgnoreCase))
                    return $"forbidden directory '{forbiddenDir}/'";
            }
        }

        if (!isDirectoryOnly)
        {
            string fileName = segments[^1];
            foreach (string forbiddenExact in EmbeddedForbiddenRawExactFileNames)
            {
                if (string.Equals(fileName, forbiddenExact, StringComparison.OrdinalIgnoreCase))
                    return $"forbidden raw archive '{forbiddenExact}'";
            }

            foreach (string forbiddenExt in EmbeddedForbiddenRawExtensions)
            {
                if (fileName.EndsWith(forbiddenExt, StringComparison.OrdinalIgnoreCase))
                    return $"forbidden raw archive extension '*{forbiddenExt}'";
            }
        }

        return null;
    }

    private static string StripApkAssetsContainerPrefix(string fullName)
    {
        return fullName.StartsWith("assets/", StringComparison.Ordinal)
            ? fullName["assets/".Length..]
            : fullName;
    }

    private static bool IsCountedShellAssetEntry(string fullName)
    {
        if (!fullName.StartsWith("assets/", StringComparison.Ordinal))
            return false;

        foreach (string ext in RuntimeAssemblyExtensions)
        {
            if (fullName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    private static bool IsRootClassesDex(string fullName)
    {
        if (fullName.Contains('/'))
            return false;
        if (!fullName.StartsWith("classes", StringComparison.OrdinalIgnoreCase)
            || !fullName.EndsWith(".dex", StringComparison.OrdinalIgnoreCase))
            return false;

        string middle = fullName["classes".Length..^".dex".Length];
        return middle.Length == 0 || middle.All(char.IsAsciiDigit);
    }

    private static bool IsExternalAssetPackFileName(string fileName)
    {
        return string.Equals(fileName, ExternalAssetPackPolicy.AssetsPackFileName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, ExternalAssetPackPolicy.AudioPackFileName, StringComparison.OrdinalIgnoreCase)
            || ExternalAssetPackPolicy.IsPatchPackFileName(fileName);
    }

    private static IReadOnlyList<string> DetectApkSigningBlockSchemes(Stream apkStream)
    {
        var schemes = new List<string>();
        long fileLen = apkStream.Length;
        if (fileLen < ZipEocdMinLength + 32)
            return schemes;

        long eocdOffset = FindZipEocdOffset(apkStream, fileLen);
        if (eocdOffset < 0)
            return schemes;

        Span<byte> cdOffsetBuf = stackalloc byte[4];
        apkStream.Seek(eocdOffset + 16, SeekOrigin.Begin);
        if (!ReadExactSpan(apkStream, cdOffsetBuf))
            return schemes;

        long centralDirOffset = BinaryPrimitives.ReadUInt32LittleEndian(cdOffsetBuf);
        if (centralDirOffset < 32 || centralDirOffset > eocdOffset)
            return schemes;

        // Read trailing 24 bytes before Central Directory: [uint64 sizeOfBlock][16-byte magic]
        Span<byte> footer = stackalloc byte[24];
        apkStream.Seek(centralDirOffset - 24, SeekOrigin.Begin);
        if (!ReadExactSpan(apkStream, footer))
            return schemes;

        if (!footer[8..].SequenceEqual(ApkSigBlockMagic))
            return schemes;

        ulong sizeOfBlock = BinaryPrimitives.ReadUInt64LittleEndian(footer[..8]);
        if (sizeOfBlock < 24UL || sizeOfBlock > (ulong)centralDirOffset - 8UL)
            return schemes;

        long blockStart = centralDirOffset - checked((long)sizeOfBlock) - 8;
        if (blockStart < 0)
            return schemes;

        Span<byte> leadingSizeBuf = stackalloc byte[8];
        apkStream.Seek(blockStart, SeekOrigin.Begin);
        if (!ReadExactSpan(apkStream, leadingSizeBuf))
            return schemes;

        ulong leadingSize = BinaryPrimitives.ReadUInt64LittleEndian(leadingSizeBuf);
        if (leadingSize != sizeOfBlock)
            return schemes;

        long pairsEnd = centralDirOffset - 24;
        long cursor = blockStart + 8;
        Span<byte> pairHeader = stackalloc byte[12];
        while (cursor + 12 <= pairsEnd)
        {
            apkStream.Seek(cursor, SeekOrigin.Begin);
            if (!ReadExactSpan(apkStream, pairHeader))
                break;

            ulong pairLen = BinaryPrimitives.ReadUInt64LittleEndian(pairHeader[..8]);
            if (pairLen < 4UL || pairLen > (ulong)(pairsEnd - cursor - 8))
                break;

            uint id = BinaryPrimitives.ReadUInt32LittleEndian(pairHeader[8..12]);
            string? scheme = id switch
            {
                ApkSigSchemeV2Id => "v2",
                ApkSigSchemeV3Id => "v3",
                ApkSigSchemeV31Id => "v3.1",
                _ => null,
            };

            if (scheme is not null && !schemes.Contains(scheme, StringComparer.Ordinal))
                schemes.Add(scheme);

            cursor += 8 + checked((long)pairLen);
        }

        return schemes;
    }

    private static long FindZipEocdOffset(Stream stream, long fileLen)
    {
        int searchLen = (int)Math.Min(fileLen, ZipEocdMinLength + ZipMaxCommentLength);
        long searchStart = fileLen - searchLen;
        byte[] tail = new byte[searchLen];
        stream.Seek(searchStart, SeekOrigin.Begin);
        if (!ReadExactSpan(stream, tail))
            return -1;

        for (int i = searchLen - ZipEocdMinLength; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i, 4)) == ZipEocdSignature)
            {
                ushort commentLen = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20, 2));
                if (i + ZipEocdMinLength + commentLen == searchLen)
                    return searchStart + i;
            }
        }

        return -1;
    }

    private static bool ReadExactSpan(Stream stream, Span<byte> destination)
    {
        int total = 0;
        while (total < destination.Length)
        {
            int n = stream.Read(destination[total..]);
            if (n <= 0)
                return false;
            total += n;
        }
        return true;
    }
}
