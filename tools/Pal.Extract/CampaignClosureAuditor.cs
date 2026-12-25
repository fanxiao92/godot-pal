using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pal.Core;

namespace Pal.Extract;

public sealed record ArchiveRegistrationStatus(
    string FileName,
    string Kind,
    bool Required,
    bool Present,
    string Status,
    int? ChunkCount = null,
    int? NonEmptyChunkCount = null,
    string? Reason = null);

public sealed record FixedChunkAuditEntry(
    int Index,
    string Role,
    string Policy,
    bool Present,
    bool IsEmpty,
    string Status,
    string? ExemptReason = null);

public sealed record FixedArchiveAuditReport(
    string Archive,
    int ExpectedChunkCount,
    int ActualChunkCount,
    bool Passed,
    IReadOnlyList<int> UndeclaredNonEmptyChunks,
    IReadOnlyList<FixedChunkAuditEntry> Chunks);

public sealed record IndexPoolArchiveStats(
    string Archive,
    int TotalChunks,
    int NonEmptyChunks,
    int ReferencedNonEmptyCount,
    int UnreferencedNonEmptyCount);

public sealed record ClosureCategoryReport(
    string Category,
    int RequiredCount,
    int FoundCount,
    int MissingCount,
    IReadOnlyList<int> MissingIds);

public sealed record CampaignClosureAvailability(
    Func<int, bool> HasMap,
    Func<int, bool> HasSprite,
    Func<int, bool> HasPalette,
    Func<int, bool> HasPortrait,
    Func<int, bool> HasDialogueMessage,
    Func<int, bool> HasAudioBgm,
    Func<int, bool> HasAudioSfx,
    Func<int, bool> HasCutsceneRng,
    Func<int, bool> HasCutsceneFbp,
    Func<int, bool> HasCutsceneMgo,
    Func<int, bool> HasBattleEnemySprite,
    Func<int, bool> HasBattleFighterSprite,
    Func<int, bool> HasBattleFireEffect,
    Func<int, bool> HasBattleEffectSprite,
    Func<int, bool> HasItemIcon,
    Func<int, bool> HasStore,
    Func<int, bool>? HasUiSprite = null,
    Func<int, bool>? HasDialogPromptSprite = null)
{
    internal Func<string, bool>? HasNativeResource { get; init; }
}

public sealed record CampaignClosureReport(
    int FormatVersion,
    int SceneCount,
    int ScriptInstructionCount,
    bool Passed,
    int TotalRequired,
    int TotalFound,
    int TotalMissing,
    IReadOnlyList<ClosureCategoryReport> Categories,
    IReadOnlyList<ArchiveRegistrationStatus> ArchiveRegistry,
    IReadOnlyList<FixedArchiveAuditReport> FixedArchives,
    IReadOnlyList<IndexPoolArchiveStats> IndexPoolStats,
    IReadOnlyList<string> StructuralViolations);

/// <summary>
/// Layer A offline static full-closure auditor (formatVersion 2) driven by <see cref="Win95AssetBaseline"/>.
/// Dual-granularity hybrid declaration model:
/// 1. Raw archive registry: validates all 15 98 WIN95 MKF archives, core companions, and DOS exemptions;
///    fails closed on missing required archive, unregistered .mkf/.slf archive, or corrupt MKF structure.
/// 2. Fixed-structure archives (DATA 15, SSS 5, PAT 9, RNG 12): per-chunk Audited/Exempt verification;
///    fails closed on any undeclared non-empty chunk or missing audited chunk.
/// 3. Large index-pool archives: 100% preparation closure on (explicit script/table refs ∪ engine-hardcoded baseline),
///    checking compressed .res native resources, with sanitized unreferencedNonEmptyCount statistics.
/// Emits zero copyrighted text, zero raw bytes, and zero private paths.
/// </summary>
public static partial class CampaignClosureAuditor
{
    public const int FormatVersion = 2;
    private const int MaximumChunkBytes = 64 * 1024 * 1024;
    private const int ScriptRecordBytes = 8;
    private const int MaxPlayerRoles = 6;

    // Script opcodes referencing external campaign assets (verified against OpcodeRegistry.cs).
    private const ushort OpcodeStartBattle = 0x0007;
    private const ushort OpcodeShowBuyMenu = 0x0026;
    private const ushort OpcodeChangeBattleSprite = 0x0031;
    private const ushort OpcodeTransformCollectedEnemies = 0x0034;
    private const ushort OpcodeSetPlayingRng = 0x0036;
    private const ushort OpcodeSetDialogUpper = 0x003C;
    private const ushort OpcodeSetDialogLower = 0x003D;
    private const ushort OpcodeSetMusic = 0x0043;
    private const ushort OpcodeSetBattleMusic = 0x0045;
    private const ushort OpcodePlaySound = 0x0047;
    private const ushort OpcodeSetBattlefield = 0x004A;
    private const ushort OpcodeShowFbp = 0x0076;
    private const ushort OpcodePlayCdMusic = 0x00A3;
    private const ushort OpcodeScrollFbp = 0x00A4;
    private const ushort OpcodeShowFbpWithEffectSprite = 0x00A5;
    private const ushort OpcodeShowDialog = 0xFFFF;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static CampaignClosureReport Audit(
        string rawDirectory,
        string preparedDirectory,
        string? templatesDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(preparedDirectory) || !Directory.Exists(preparedDirectory))
            throw new InvalidDataException("Prepared output directory does not exist.");

        return AuditCore(
            rawDirectory,
            templatesDirectory,
            violations => CreatePreparedAvailability(preparedDirectory, violations));
    }

    public static CampaignClosureReport AuditPacks(
        string rawDirectory,
        string packsDirectory,
        string? templatesDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(packsDirectory) || !Directory.Exists(packsDirectory))
            throw new InvalidDataException("External asset packs directory does not exist.");

        return AuditCore(
            rawDirectory,
            templatesDirectory,
            structuralViolations => CreatePacksAvailability(packsDirectory, structuralViolations));
    }

    private static CampaignClosureReport AuditCore(
        string rawDirectory,
        string? templatesDirectory,
        Func<List<string>, CampaignClosureAvailability> createAvailability)
    {
        if (string.IsNullOrWhiteSpace(rawDirectory) || !Directory.Exists(rawDirectory))
            throw new InvalidDataException("Raw data directory does not exist.");
        if (templatesDirectory is not null && (string.IsNullOrWhiteSpace(templatesDirectory) || !Directory.Exists(templatesDirectory)))
            throw new InvalidDataException("Templates directory does not exist.");

        PathLinkGuard.RejectReparsePoints(rawDirectory, "Raw data directory links/reparse points are not supported.");

        var openedArchives = new Dictionary<string, MkfArchive>(StringComparer.OrdinalIgnoreCase);
        var archiveRegistry = new List<ArchiveRegistrationStatus>();
        var structuralViolations = new List<string>();
        try
        {
            string[] rawFiles = Directory.GetFiles(rawDirectory, "*", SearchOption.TopDirectoryOnly)
                .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var rawFilesByName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in rawFiles)
            {
                string fileName = Path.GetFileName(file);
                if (!rawFilesByName.TryGetValue(fileName, out List<string>? list))
                {
                    list = [];
                    rawFilesByName[fileName] = list;
                }
                list.Add(file);
            }

            // 1. Validate every registered WIN95 MKF archive, core companion, and DOS-exempt file
            foreach (RawArchiveRegistration reg in Win95AssetBaseline.RegisteredRawArchives)
            {
                bool hasMatches = rawFilesByName.TryGetValue(reg.FileName, out List<string>? matches) && matches.Count > 0;
                if (hasMatches && matches!.Count > 1)
                {
                    string reason = $"{reg.FileName}: ambiguous case-insensitive file names.";
                    archiveRegistry.Add(new ArchiveRegistrationStatus(reg.FileName, reg.Kind.ToString(), reg.Required, true, "Corrupt", Reason: reason));
                    structuralViolations.Add(reason);
                    continue;
                }

                if (reg.Kind is RawArchiveKind.FixedStructureMkf or RawArchiveKind.IndexPoolMkf)
                {
                    if (!hasMatches)
                    {
                        string reason = $"{reg.FileName}: required 98 WIN95 MKF archive is missing.";
                        archiveRegistry.Add(new ArchiveRegistrationStatus(reg.FileName, reg.Kind.ToString(), reg.Required, false, "Missing", Reason: reason));
                        structuralViolations.Add(reason);
                        continue;
                    }
                    try
                    {
                        MkfArchive opened = MkfArchive.OpenRequired(rawDirectory, [reg.FileName], 65536)[0];
                        openedArchives[reg.FileName] = opened;
                        int nonEmpty = opened.Chunks.Count(c => c.ByteLength > 0);
                        archiveRegistry.Add(new ArchiveRegistrationStatus(
                            reg.FileName, reg.Kind.ToString(), reg.Required, true, "Ok",
                            ChunkCount: opened.Chunks.Count, NonEmptyChunkCount: nonEmpty));
                    }
                    catch (InvalidDataException ex)
                    {
                        string reason = SanitizeDiagnostic(ex.Message);
                        archiveRegistry.Add(new ArchiveRegistrationStatus(reg.FileName, reg.Kind.ToString(), reg.Required, true, "Corrupt", Reason: reason));
                        structuralViolations.Add($"{reg.FileName}: structural error ({reason}).");
                    }
                }
                else if (reg.Kind == RawArchiveKind.CompanionFile)
                {
                    if (!hasMatches)
                    {
                        if (reg.Required)
                        {
                            string reason = $"{reg.FileName}: required 98 WIN95 companion file is missing.";
                            archiveRegistry.Add(new ArchiveRegistrationStatus(reg.FileName, reg.Kind.ToString(), true, false, "Missing", Reason: reason));
                            structuralViolations.Add(reason);
                        }
                        else
                        {
                            archiveRegistry.Add(new ArchiveRegistrationStatus(reg.FileName, reg.Kind.ToString(), false, false, "OptionalAbsent"));
                        }
                    }
                    else
                    {
                        long len = new FileInfo(matches![0]).Length;
                        if (len <= 0 && reg.Required)
                        {
                            string reason = $"{reg.FileName}: required companion file is empty.";
                            archiveRegistry.Add(new ArchiveRegistrationStatus(reg.FileName, reg.Kind.ToString(), true, true, "Corrupt", Reason: reason));
                            structuralViolations.Add(reason);
                        }
                        else
                        {
                            archiveRegistry.Add(new ArchiveRegistrationStatus(reg.FileName, reg.Kind.ToString(), reg.Required, true, "Ok"));
                        }
                    }
                }
                else if (reg.Kind == RawArchiveKind.DosExempt)
                {
                    archiveRegistry.Add(new ArchiveRegistrationStatus(
                        reg.FileName, reg.Kind.ToString(), false, hasMatches,
                        hasMatches ? "Exempt" : "OptionalAbsent",
                        Reason: reg.ExemptReason));
                }
            }

            // 2. Fail-closed on any unregistered .mkf or .slf archive in raw directory
            foreach (string file in rawFiles)
            {
                string fileName = Path.GetFileName(file);
                string ext = Path.GetExtension(fileName);
                if (!ext.Equals(".mkf", StringComparison.OrdinalIgnoreCase)
                    && !ext.Equals(".slf", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (Win95AssetBaseline.TryGetRawArchive(fileName) is null)
                {
                    string normalized = fileName.ToLowerInvariant();
                    string reason = $"{normalized}: unregistered archive is not declared in Win95AssetBaseline.";
                    archiveRegistry.Add(new ArchiveRegistrationStatus(normalized, "Unregistered", false, true, "Unregistered", Reason: reason));
                    structuralViolations.Add(reason);
                }
            }

            // 3. Fixed-structure archive per-chunk audit (DATA 15, SSS 5, PAT 9, RNG 12)
            List<FixedArchiveAuditReport> fixedArchives = AuditFixedArchives(openedArchives, structuralViolations);

            // If SSS.MKF or DATA.MKF could not be opened, return structured fail-closed report
            if (!openedArchives.TryGetValue("sss.mkf", out MkfArchive? sssArchive)
                || !openedArchives.TryGetValue("data.mkf", out MkfArchive? dataArchive)
                || sssArchive.Chunks.Count < 5
                || dataArchive.Chunks.Count < 15)
            {
                return new CampaignClosureReport(
                    FormatVersion,
                    SceneCount: 0,
                    ScriptInstructionCount: 0,
                    Passed: false,
                    TotalRequired: 0,
                    TotalFound: 0,
                    TotalMissing: 0,
                    Categories: [],
                    ArchiveRegistry: archiveRegistry,
                    FixedArchives: fixedArchives,
                    IndexPoolStats: [],
                    StructuralViolations: structuralViolations);
            }

            byte[] eventObjectsRaw = sssArchive.ReadChunk(0, MaximumChunkBytes);
            byte[] scenesRaw = sssArchive.ReadChunk(1, MaximumChunkBytes);
            byte[] objectsRaw = sssArchive.ReadChunk(ObjectUnionTable.Chunk, MaximumChunkBytes);
            byte[] scriptRaw = sssArchive.ReadChunk(ObjectUnionTable.ScriptEvidenceChunk, MaximumChunkBytes);

            byte[] storeRaw = dataArchive.ReadChunk(DataTables.Store.Chunk, MaximumChunkBytes);
            byte[] enemyRaw = dataArchive.ReadChunk(DataTables.Enemy.Chunk, MaximumChunkBytes);
            byte[] enemyTeamRaw = dataArchive.ReadChunk(DataTables.EnemyTeam.Chunk, MaximumChunkBytes);
            byte[] playerRolesRaw = dataArchive.ReadChunk(DataTables.PlayerRoles.Chunk, MaximumChunkBytes);
            byte[] magicRaw = dataArchive.ReadChunk(DataTables.Magic.Chunk, MaximumChunkBytes);
            byte[] battleFieldRaw = dataArchive.ReadChunk(DataTables.BattleField.Chunk, MaximumChunkBytes);

            bool hasDataUiSprite = dataArchive.Chunks.Count > Win95AssetBaseline.DataUiSpriteChunk
                && dataArchive.Chunks[Win95AssetBaseline.DataUiSpriteChunk].ByteLength > 0;
            bool hasDataEffectSprite = dataArchive.Chunks.Count > Win95AssetBaseline.DataBattleEffectSpriteChunk
                && dataArchive.Chunks[Win95AssetBaseline.DataBattleEffectSpriteChunk].ByteLength > 0;
            bool hasDataDialogPrompt = dataArchive.Chunks.Count > Win95AssetBaseline.DataDialogPromptSpriteChunk
                && dataArchive.Chunks[Win95AssetBaseline.DataDialogPromptSpriteChunk].ByteLength > 0;

            CampaignClosureAvailability availability = createAvailability(structuralViolations);
            // An empty DATA chunk removes its ID check, not the corresponding startup requirement.
            if (!hasDataUiSprite && !availability.HasUiSprite!(Win95AssetBaseline.DataUiSpriteChunk))
                structuralViolations.Add(MissingStartupResource("UiSprite/Sprites/9.res"));
            if (!hasDataEffectSprite && !availability.HasBattleEffectSprite(Win95AssetBaseline.DataBattleEffectSpriteChunk))
                structuralViolations.Add(MissingStartupResource("EffectSprite/Sprites/10.res"));
            bool promptsPresent = true;
            foreach (string relative in PromptFrames)
            {
                if (availability.HasNativeResource!(relative)) continue;
                structuralViolations.Add(MissingStartupResource(relative));
                promptsPresent = false;
            }
            // All frames are mandatory for startup, but DATA #12 is still only one counted ID.
            availability = availability with { HasDialogPromptSprite = _ => promptsPresent };

            return AuditFromChunksCore(
                eventObjectsRaw,
                scenesRaw,
                objectsRaw,
                scriptRaw,
                storeRaw,
                enemyRaw,
                enemyTeamRaw,
                playerRolesRaw,
                magicRaw,
                battleFieldRaw,
                hasDataUiSprite,
                hasDataEffectSprite,
                hasDataDialogPrompt,
                availability,
                isArchiveChunkPresentAndEmpty: (archiveName, chunkId) =>
                    openedArchives.TryGetValue(archiveName, out MkfArchive? archive)
                    && chunkId >= 0 && chunkId < archive.Chunks.Count && archive.Chunks[chunkId].ByteLength == 0,
                isArchiveChunkNonEmpty: (archiveName, chunkId) =>
                    IsArchiveChunkNonEmpty(openedArchives, archiveName, chunkId, defaultWhenAbsent: false),
                getArchiveChunkLengths: archiveName =>
                    openedArchives.TryGetValue(archiveName, out MkfArchive? archive)
                        ? archive.Chunks.Select(c => c.ByteLength).ToArray()
                        : null,
                templatesDirectory: templatesDirectory,
                archiveRegistry: archiveRegistry,
                fixedArchives: fixedArchives,
                structuralViolations: structuralViolations);
        }
        finally
        {
            foreach (var archive in openedArchives.Values) archive.Dispose();
        }
    }

    public static FixedArchiveAuditReport EvaluateFixedArchive(
        FixedArchiveDeclaration declaration,
        IReadOnlyList<uint> actualChunkByteLengths)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(actualChunkByteLengths);

        var chunks = new List<FixedChunkAuditEntry>(Math.Max(declaration.ExpectedChunkCount, actualChunkByteLengths.Count));
        var undeclaredNonEmpty = new List<int>();
        bool passed = true;

        foreach (FixedArchiveChunkDeclaration decl in declaration.Chunks)
        {
            bool present = decl.ChunkIndex < actualChunkByteLengths.Count;
            bool isEmpty = !present || actualChunkByteLengths[decl.ChunkIndex] == 0;
            string status;
            if (decl.Policy == FixedChunkAuditPolicy.Exempt)
            {
                status = "Exempt";
            }
            else if (!present)
            {
                status = "Missing";
                passed = false;
            }
            else
            {
                status = "Ok";
            }

            chunks.Add(new FixedChunkAuditEntry(
                decl.ChunkIndex,
                decl.Role,
                decl.Policy.ToString(),
                present,
                isEmpty,
                status,
                decl.ExemptReason));
        }

        for (int idx = declaration.ExpectedChunkCount; idx < actualChunkByteLengths.Count; idx++)
        {
            bool isEmpty = actualChunkByteLengths[idx] == 0;
            if (!isEmpty)
            {
                undeclaredNonEmpty.Add(idx);
                passed = false;
                chunks.Add(new FixedChunkAuditEntry(
                    idx,
                    "Undeclared",
                    "Undeclared",
                    Present: true,
                    IsEmpty: false,
                    Status: "UndeclaredNonEmpty"));
            }
        }

        return new FixedArchiveAuditReport(
            declaration.ArchiveName,
            declaration.ExpectedChunkCount,
            actualChunkByteLengths.Count,
            passed,
            undeclaredNonEmpty,
            chunks);
    }

    private static void RejectPreparedDirectoryLinks(string preparedDirectory)
    {
        try
        {
            PathLinkGuard.RejectReparsePoints(Path.GetFullPath(preparedDirectory), "Prepared directory links are not supported.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException("Cannot inspect prepared directory attributes.");
        }
    }

    // The formal input is the entire staging tree, not just the resources referenced by this campaign.
    public static string? FindPreparedRemap(string preparedDirectory)
    {
        RejectPreparedDirectoryLinks(preparedDirectory);
        string? file = ExternalAssetPackPolicy.FindPreparedRemap(preparedDirectory, directory =>
            new DirectoryInfo(directory).EnumerateFileSystemInfos().Select(entry => (entry.FullName, entry.Name, entry.Attributes)));
        return file is null ? null : Path.GetRelativePath(preparedDirectory, file).Replace(Path.DirectorySeparatorChar, '/');
    }

    public static CampaignClosureAvailability CreatePreparedAvailability(string preparedDirectory) =>
        CreatePreparedAvailability(preparedDirectory, structuralViolations: null);

    public static CampaignClosureAvailability CreatePreparedAvailability(
        string preparedDirectory,
        List<string>? structuralViolations)
    {
        if (string.IsNullOrWhiteSpace(preparedDirectory) || !Directory.Exists(preparedDirectory))
            throw new InvalidDataException("Prepared output directory does not exist.");

        preparedDirectory = Path.GetFullPath(preparedDirectory);
        if (structuralViolations is null)
            RejectPreparedDirectoryLinks(preparedDirectory);
        else if (FindPreparedRemap(preparedDirectory) is { } remap)
            structuralViolations.Add(ExternalAssetPackPolicy.RemapViolation(remap));

        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            MatchCasing = MatchCasing.CaseSensitive,
            IgnoreInaccessible = false,
        };
        // Index only requested leaf directories. File.Exists would accept aliases on Windows.
        var directories = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        HashSet<string> FilesIn(string directory)
        {
            if (directories.TryGetValue(directory, out var cached)) return cached;
            var files = IndexDirectory(directory);
            directories.Add(directory, files);
            return files;
        }

        HashSet<string> IndexDirectory(string directory)
        {
            var files = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                var current = new DirectoryInfo(preparedDirectory);
                foreach (string component in directory.Split('/'))
                {
                    RejectPreparedDirectoryLinks(current.FullName);
                    var next = current.EnumerateDirectories(component, options).FirstOrDefault(d => d.Name == component);
                    if (next is null) return files;
                    current = next;
                }
                RejectPreparedDirectoryLinks(current.FullName);
                foreach (var file in current.EnumerateFiles("*.res", options))
                {
                    // Partial queries ignore unrelated siblings; never index an ambiguous name.
                    if (structuralViolations is not null) ExternalAssetPackPolicy.RequirePreparedEntryName(file.Name);
                    else if (!ExternalAssetPackPolicy.IsPreparedEntryName(file.Name)) continue;
                    files.Add($"{directory}/{file.Name}");
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new InvalidDataException("Cannot enumerate prepared resources.");
            }
            return files;
        }

        bool Exists(string relative) => FilesIn(relative[..relative.LastIndexOf('/')]).Contains(relative);
        byte[] ReadAsset(string relative)
        {
            string path = Path.Combine(preparedDirectory, relative);
            try
            {
                PathLinkGuard.RejectReparsePoints(path, "Prepared resource links are not supported.");
                using var file = File.OpenRead(path);
                long length = file.Length;
                if (length > GodotBinaryResourceReader.MaxUncompressedBytes)
                    throw new InvalidDataException($"{relative} exceeds the binary resource size limit.");
                byte[] data = new byte[(int)length];
                file.ReadExactly(data);
                return data;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new InvalidDataException("Cannot read prepared resource.");
            }
        }

        return CreateNativeAvailability(Exists, ReadAsset, FilesIn, structuralViolations);
    }

    public static CampaignClosureAvailability CreatePacksAvailability(
        string packsDirectory,
        List<string>? structuralViolations = null)
    {
        const string prefix = ExternalAssetPackPolicy.CanonicalAssetRootUri + "/";
        var violations = structuralViolations ?? [];
        var entries = new Dictionary<string, (string Pack, GdpcManifest Manifest, GdpcEntry Entry)>(StringComparer.Ordinal);
        var duplicates = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (string.IsNullOrWhiteSpace(packsDirectory) || !Directory.Exists(packsDirectory))
                throw new InvalidDataException("External asset packs directory does not exist.");

            string root = Path.GetFullPath(packsDirectory);
            string assetsPckPath = Path.Combine(root, ExternalAssetPackPolicy.AssetsPackFileName);
            string audioPckPath = Path.Combine(root, ExternalAssetPackPolicy.AudioPackFileName);
            if (!File.Exists(assetsPckPath))
                throw new InvalidDataException($"Missing required external asset pack '{ExternalAssetPackPolicy.AssetsPackFileName}'.");
            if (!File.Exists(audioPckPath))
                throw new InvalidDataException($"Missing required external asset pack '{ExternalAssetPackPolicy.AudioPackFileName}'.");

            IndexPack(audioPckPath, ExternalAssetPackPolicy.AudioPackKind);
            IndexPack(assetsPckPath, ExternalAssetPackPolicy.AssetsPackKind);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw PackReadFailure();
        }
        return CreateNativeAvailability(entries.ContainsKey, ReadAsset, FilesIn, structuralViolations);

        static InvalidDataException PackReadFailure() =>
            new($"Cannot read external asset pack.{ExternalAssetPackPolicy.RebuildHint}");

        static InvalidDataException DuplicateKey(string pack) =>
            new($"{Path.GetFileName(pack)}: duplicate native resource key.{ExternalAssetPackPolicy.RebuildHint}");

        void IndexPack(string path, string kind)
        {
            using var stream = File.OpenRead(path);
            var manifest = ShellPackageAuditor.ReadGdpc(stream, out var nonCanonicalEntries);
            ValidatePackEntriesAndManifest(stream, manifest, nonCanonicalEntries, Path.GetFileName(path), kind, violations);
            foreach (var entry in manifest.Entries)
            {
                if (nonCanonicalEntries.Contains(entry) || !entry.Path.StartsWith(prefix, StringComparison.Ordinal)
                    || !entry.Path.EndsWith(".res", StringComparison.Ordinal)) continue;
                string relative = entry.Path[prefix.Length..];
                if (relative.StartsWith("Audio/", StringComparison.Ordinal) != (kind == ExternalAssetPackPolicy.AudioPackKind)) continue;
                if (entries.TryAdd(relative, (path, manifest, entry))) continue;
                if (structuralViolations is not null) throw DuplicateKey(path);
                duplicates.Add(relative);
            }
        }

        IEnumerable<string> FilesIn(string directory)
        {
            string start = directory + "/";
            return entries.Keys.Where(relative => relative.StartsWith(start, StringComparison.Ordinal)
                && relative.LastIndexOf('/') == directory.Length);
        }

        byte[] ReadAsset(string relative)
        {
            // Queries outlive indexing. Reopen only the owning pack and seek directly to the indexed entry.
            var (pack, manifest, entry) = entries[relative];
            if (duplicates.Contains(relative)) throw DuplicateKey(pack);
            if (entry.Flags != 0) throw new InvalidDataException("Unsupported GDPC resource flags.");
            try
            {
                using var stream = File.OpenRead(pack);
                return ShellPackageAuditor.ReadGdpcEntryBytes(stream, manifest, entry, GodotBinaryResourceReader.MaxUncompressedBytes);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw PackReadFailure();
            }
        }
    }

    private static readonly string[] PromptFrames =
        ["Dialogue/Dialogue/Prompt-00.res", "Dialogue/Dialogue/Prompt-01.res", "Dialogue/Dialogue/Prompt-02.res"];

    private static string MissingStartupResource(string relative) =>
        $"Missing required RSCC resource '{relative}'.{ExternalAssetPackPolicy.RebuildHint}";

    private static IReadOnlyList<string> WithOneRebuildHint(IReadOnlyList<string> violations)
    {
        const string hint = ExternalAssetPackPolicy.RebuildHint;
        bool seen = false;
        return violations.Select(message =>
        {
            if (!message.EndsWith(hint, StringComparison.Ordinal)) return message;
            if (seen) return message[..^hint.Length];
            seen = true;
            return message;
        }).ToArray();
    }

    private static CampaignClosureAvailability CreateNativeAvailability(
        Func<string, bool> exists, Func<string, byte[]> readAsset, Func<string, IEnumerable<string>> filesIn,
        List<string>? structuralViolations)
    {
        const string language = "Dialogue/Dialogue/Language.zh-Hans.res";
        const string campaign = "CampaignData/PalCampaignData.res";
        void ReadCompressed(string relative, Action<byte[]>? project = null)
        {
            try
            {
                byte[] bytes = readAsset(relative);
                GodotBinaryResourceReader.ValidateRscc(bytes, validateBlocks: project is null);
                project?.Invoke(bytes);
            }
            catch (InvalidDataException ex)
            {
                string hint = ex.Message.Contains(ExternalAssetPackPolicy.PrepareCommandHint, StringComparison.Ordinal)
                    ? "" : ExternalAssetPackPolicy.RebuildHint;
                throw new InvalidDataException($"Invalid RSCC resource '{relative}': {ex.Message}{hint}");
            }
        }

        // Keep only the validation result (including failures), never a decompressed asset.
        var probes = new Dictionary<string, Lazy<bool>>(StringComparer.Ordinal);
        bool HasResource(string relative)
        {
            if (!exists(relative)) return false;
            if (!probes.TryGetValue(relative, out var probe))
            {
                probe = new Lazy<bool>(() => { ReadCompressed(relative); return true; });
                probes.Add(relative, probe);
            }
            return probe.Value;
        }

        // Any one direct compressed child is sufficient; unrelated files cannot veto it.
        string? CheckSpriteDirectory(string directory)
        {
            string? invalid = null;
            foreach (string relative in filesIn(directory))
            {
                try
                {
                    if (HasResource(relative)) return null;
                }
                catch (InvalidDataException)
                {
                    invalid ??= ExternalAssetPackPolicy.DiagnosticResourcePath(relative);
                }
            }
            return invalid is null ? MissingStartupResource($"{directory}/*.res")
                : $"{directory}/*.res: no usable RSCC; checked '{invalid}'.{ExternalAssetPackPolicy.RebuildHint}";
        }

        // A partial projection may still answer individual ID queries. A formal audit also
        // needs the runtime entry points, independently of the referenced ID counts.
        if (structuralViolations is not null)
        {
            const string prefix = ExternalAssetPackPolicy.CanonicalAssetRootUri + "/";
            var required = ExternalAssetPackPolicy.EmbeddedCoreAssetMarkerUris.Select(uri => uri[prefix.Length..])
                .Append("World/GlobalEventObjects.res").Append("World/EventArchive.res")
                .Append("Dialogue/Dialogue/Font.res").Append(language);
            foreach (string relative in required)
            {
                if (relative is language or campaign ? exists(relative) : HasResource(relative)) continue;
                structuralViolations.Add($"Missing required domain resource '{relative}'. Rebuild both " +
                    $"{ExternalAssetPackPolicy.AssetsPackFileName} and {ExternalAssetPackPolicy.AudioPackFileName}.{ExternalAssetPackPolicy.RebuildHint}");
            }
            foreach (string directory in new[] { "FireEffects/Sprites", "FighterSprites/Sprites", "EnemySprites/Sprites", "ItemBitmaps/Sprites" })
            {
                if (CheckSpriteDirectory(directory) is { } violation)
                    structuralViolations.Add(violation);
            }
        }

        var messages = new Lazy<(int Start, int End)[]>(() =>
        {
            (int, int)[] ranges = [];
            if (exists(language)) ReadCompressed(language, bytes =>
            {
                var dialogue = GodotBinaryResourceReader.ReadDialogueLanguage(bytes);
                if (dialogue.Language != "zh-Hans")
                    throw new InvalidDataException("Language.zh-Hans.res must contain zh-Hans dialogue.");
                ranges = dialogue.MessageRanges.Select(range => (range.StartMessageId, range.EndMessageId)).ToArray();
            });
            return ranges;
        });
        var availableStores = new Lazy<HashSet<int>>(() =>
        {
            HashSet<int> ids = [];
            if (exists(campaign)) ReadCompressed(campaign, bytes =>
            {
                foreach (var store in GodotBinaryResourceReader.ReadCampaignStores(bytes))
                    ids.Add(store.StoreId);
            });
            return ids;
        });
        if (structuralViolations is not null)
        {
            _ = messages.Value;
            _ = availableStores.Value;
        }

        return new CampaignClosureAvailability(
            HasMap: id => HasResource($"World/Maps/Map-{id}.res"),
            HasSprite: id => HasResource($"World/Sprites/Sprite-{id}.res"),
            HasPalette: id => HasResource($"World/Palettes/Palette-{id}.res"),
            HasPortrait: id => HasResource($"Dialogue/Dialogue/Portrait-{id:D3}.res"),
            HasDialogueMessage: id => messages.Value.Any(range => id >= range.Start && id <= range.End),
            HasAudioBgm: id => HasResource($"Audio/Bgm/bgm_{id:D4}.res"),
            HasAudioSfx: id => HasResource($"Audio/Sfx/sfx_{id:D4}.res"),
            HasCutsceneRng: id => HasResource($"Cutscenes/Rng/rng_{id:D4}.res"),
            HasCutsceneFbp: id => HasResource($"Cutscenes/Fbp/fbp_{id:D4}.res"),
            HasCutsceneMgo: id => HasResource($"Cutscenes/Sprites/mgo_{id:D4}.res"),
            HasBattleEnemySprite: id => HasResource($"EnemySprites/Sprites/{id}.res"),
            HasBattleFighterSprite: id => HasResource($"FighterSprites/Sprites/{id}.res"),
            HasBattleFireEffect: id => HasResource($"FireEffects/Sprites/{id}.res"),
            HasBattleEffectSprite: id => HasResource($"EffectSprite/Sprites/{id}.res"),
            HasItemIcon: id => HasResource($"ItemBitmaps/Sprites/{id}.res"),
            HasStore: id => availableStores.Value.Contains(id),
            HasUiSprite: id => HasResource($"UiSprite/Sprites/{id}.res"),
            HasDialogPromptSprite: _ => PromptFrames.All(HasResource))
        {
            HasNativeResource = HasResource,
        };
    }

    private static void ValidatePackEntriesAndManifest(
        Stream packStream,
        GdpcManifest manifest,
        IReadOnlySet<GdpcEntry> nonCanonicalEntries,
        string packFileName,
        string expectedPackKind,
        List<string> violations)
    {
        foreach (GdpcEntry entry in manifest.Entries)
        {
            bool nonCanonical = nonCanonicalEntries.Contains(entry);
            if (ExternalAssetPackPolicy.BasePackEntryViolation(packFileName, entry.Path, nonCanonical) is { } violation)
                violations.Add(violation);
            if (entry.Path.EndsWith(".import", StringComparison.OrdinalIgnoreCase)
                || entry.Path.StartsWith("res://.godot/", StringComparison.OrdinalIgnoreCase))
            {
                string display = ExternalAssetPackPolicy.DiagnosticResourcePath(entry.Path, nonCanonical);
                violations.Add($"{packFileName}: forbidden Godot import artifact '{display}'.");
            }
        }

        string manifestUri = ExternalAssetPackPolicy.GetManifestUri(packFileName);
        GdpcEntry? manifestEntry = manifest.Entries.FirstOrDefault(
            e => !nonCanonicalEntries.Contains(e) && string.Equals(e.Path, manifestUri, StringComparison.Ordinal));
        if (manifestEntry is null)
        {
            violations.Add($"{packFileName}: missing native manifest '{manifestUri}'.{ExternalAssetPackPolicy.RebuildHint}");
            return;
        }

        string manifestText = StrictUtf8.GetString(ShellPackageAuditor.ReadGdpcEntryBytes(packStream, manifest, manifestEntry));
        Match kindMatch = PackKindRegex().Match(manifestText);
        string actualKind = kindMatch.Success ? kindMatch.Groups[1].Value : string.Empty;
        if (!string.Equals(actualKind, expectedPackKind, StringComparison.OrdinalIgnoreCase))
            violations.Add($"{packFileName}: manifest PackKind '{actualKind}' does not match expected '{expectedPackKind}'.");

        Match sigMatch = PrepareSignatureRegex().Match(manifestText);
        if (!sigMatch.Success || string.IsNullOrWhiteSpace(sigMatch.Groups[1].Value))
            violations.Add($"{packFileName}: manifest PrepareSignature is missing or empty.");
    }

    public static CampaignClosureReport AuditFromChunks(
        byte[] eventObjectsRaw,
        byte[] scenesRaw,
        byte[] objectsRaw,
        byte[] scriptRaw,
        byte[] storeRaw,
        byte[] enemyRaw,
        byte[] enemyTeamRaw,
        byte[] playerRolesRaw,
        byte[] magicRaw,
        byte[] battleFieldRaw,
        bool hasDataEffectSprite,
        CampaignClosureAvailability availability,
        Func<string, int, bool>? isArchiveChunkPresentAndEmpty = null,
        Func<string, int, bool>? isArchiveChunkNonEmpty = null,
        string? templatesDirectory = null)
    {
        return AuditFromChunksCore(
            eventObjectsRaw,
            scenesRaw,
            objectsRaw,
            scriptRaw,
            storeRaw,
            enemyRaw,
            enemyTeamRaw,
            playerRolesRaw,
            magicRaw,
            battleFieldRaw,
            hasDataUiSprite: availability.HasUiSprite is not null,
            hasDataEffectSprite: hasDataEffectSprite,
            hasDataDialogPrompt: availability.HasDialogPromptSprite is not null,
            availability: availability,
            isArchiveChunkPresentAndEmpty: isArchiveChunkPresentAndEmpty,
            isArchiveChunkNonEmpty: isArchiveChunkNonEmpty,
            getArchiveChunkLengths: null,
            templatesDirectory: templatesDirectory,
            archiveRegistry: [],
            fixedArchives: [],
            structuralViolations: []);
    }

    private static CampaignClosureReport AuditFromChunksCore(
        byte[] eventObjectsRaw,
        byte[] scenesRaw,
        byte[] objectsRaw,
        byte[] scriptRaw,
        byte[] storeRaw,
        byte[] enemyRaw,
        byte[] enemyTeamRaw,
        byte[] playerRolesRaw,
        byte[] magicRaw,
        byte[] battleFieldRaw,
        bool hasDataUiSprite,
        bool hasDataEffectSprite,
        bool hasDataDialogPrompt,
        CampaignClosureAvailability availability,
        Func<string, int, bool>? isArchiveChunkPresentAndEmpty,
        Func<string, int, bool>? isArchiveChunkNonEmpty,
        Func<string, IReadOnlyList<uint>?>? getArchiveChunkLengths,
        string? templatesDirectory,
        IReadOnlyList<ArchiveRegistrationStatus> archiveRegistry,
        IReadOnlyList<FixedArchiveAuditReport> fixedArchives,
        List<string> structuralViolations)
    {
        ArgumentNullException.ThrowIfNull(availability);
        isArchiveChunkPresentAndEmpty ??= (_, _) => false;
        bool hasChunkProbe = isArchiveChunkNonEmpty is not null;
        isArchiveChunkNonEmpty ??= (_, _) => true;

        if (eventObjectsRaw.Length % 32 != 0)
            throw new InvalidDataException("sss.mkf: chunk 0: truncated 32-byte EVENTOBJECT record.");
        if (scenesRaw.Length % 8 != 0)
            throw new InvalidDataException("sss.mkf: chunk 1: truncated 8-byte SCENE record.");
        int totalSceneCount = scenesRaw.Length / 8 - 1;
        if (totalSceneCount < 1)
            throw new InvalidDataException("sss.mkf: chunk 1: requires at least one scene plus its ending boundary record.");
        if (scriptRaw.Length % ScriptRecordBytes != 0)
            throw new InvalidDataException("sss.mkf: chunk 4: truncated 8-byte script record.");
        if (playerRolesRaw.Length != 900)
            throw new InvalidDataException("data.mkf: chunk 3: PLAYERROLES requires exactly 900 bytes.");

        int totalEventObjects = eventObjectsRaw.Length / 32;
        int scriptInstructionCount = scriptRaw.Length / ScriptRecordBytes;
        bool hasEnding = WorldBundleExporter.HasEndingScript(scriptRaw);

        // 1. Maps & Sprites across ALL scenes
        var requiredMaps = new SortedSet<int>();
        var requiredSprites = new SortedSet<int>();
        for (int sceneId = 1; sceneId <= totalSceneCount; sceneId++)
        {
            int offset = (sceneId - 1) * 8;
            int mapId = Word(scenesRaw, offset);
            int start = Word(scenesRaw, offset + 6);
            int end = Word(scenesRaw, offset + 14);
            if (start > end || end > totalEventObjects)
                throw new InvalidDataException($"sss.mkf: chunk 1: scene {sceneId} object range out of bounds.");
            if (mapId > 0) requiredMaps.Add(mapId);
            for (int objIdx = start; objIdx < end; objIdx++)
            {
                int spriteNum = Word(eventObjectsRaw, objIdx * 32 + 16);
                if (spriteNum > 0) requiredSprites.Add(spriteNum);
            }
        }

        foreach (int mapId in WorldBundleExporter.CollectDynamicMapIds(scriptRaw, selectedSceneIds: null))
            requiredMaps.Add(mapId);

        for (int roleId = 0; roleId < MaxPlayerRoles; roleId++)
        {
            int spriteNum = RoleWord(playerRolesRaw, 2, roleId);
            if (spriteNum > 0) requiredSprites.Add(spriteNum);
        }
        foreach (int spriteId in WorldBundleExporter.CollectFollowerSpriteIds(scriptRaw))
            requiredSprites.Add(spriteId);
        foreach (int spriteId in WorldBundleExporter.CollectPlayerOverrideSpriteIds(scriptRaw))
            requiredSprites.Add(spriteId);

        // 2. Palettes (default 0 + script 0x008B + engine-hardcoded intro PAT 1/3 + ending PAT 0/4/5/8)
        var requiredPalettes = new SortedSet<int> { 0 };
        foreach (int pid in WorldBundleExporter.CollectScriptPaletteIds(scriptRaw))
            requiredPalettes.Add(pid);
        foreach (int pid in Win95AssetBaseline.IntroPaletteIds)
            if (hasEnding || isArchiveChunkNonEmpty("pat.mkf", pid))
                requiredPalettes.Add(pid);
        if (hasEnding)
        {
            foreach (int pid in Win95AssetBaseline.EndingPaletteIds)
                if (hasEnding || isArchiveChunkNonEmpty("pat.mkf", pid))
                    requiredPalettes.Add(pid);
        }

        // 3. Scan all script instructions for portraits, messages, audio, cutscenes, battles, stores
        var requiredPortraits = new SortedSet<int>();
        var requiredMessages = new SortedSet<int>();
        var requiredBgm = new SortedSet<int>();
        var requiredSfx = new SortedSet<int>();
        var requiredRng = new SortedSet<int>();
        var requiredFbp = new SortedSet<int>();
        var requiredMgo = new SortedSet<int>();
        var requiredEnemyTeams = new SortedSet<int>();
        var requiredFighterSprites = new SortedSet<int>();
        var requiredStores = new SortedSet<int>();

        for (int i = 0; i < scriptInstructionCount; i++)
        {
            int pos = i * ScriptRecordBytes;
            ushort op = Word(scriptRaw, pos);
            ushort p0 = Word(scriptRaw, pos + 2);
            ushort p1 = Word(scriptRaw, pos + 4);

            switch (op)
            {
                case OpcodeStartBattle:
                    requiredEnemyTeams.Add(p0);
                    break;
                case OpcodeShowBuyMenu:
                    requiredStores.Add(p0);
                    break;
                case OpcodeTransformCollectedEnemies:
                    requiredStores.Add(0);
                    break;
                case OpcodeChangeBattleSprite:
                    requiredFighterSprites.Add(p0);
                    break;
                case OpcodeSetPlayingRng:
                    requiredRng.Add(p0);
                    break;
                case OpcodeSetDialogUpper:
                case OpcodeSetDialogLower:
                    if (p0 > 0) requiredPortraits.Add(p0);
                    break;
                case OpcodeSetMusic:
                case OpcodeSetBattleMusic:
                    if (p0 > 0) requiredBgm.Add(p0);
                    break;
                case OpcodePlayCdMusic:
                    if (p1 > 0) requiredBgm.Add(p1);
                    break;
                case OpcodePlaySound:
                    if (p0 > 0) requiredSfx.Add(p0);
                    break;
                case OpcodeSetBattlefield:
                case OpcodeShowFbp:
                case OpcodeScrollFbp:
                case OpcodeShowFbpWithEffectSprite:
                    if (p0 != 0xFFFF) requiredFbp.Add(p0);
                    break;
                case OpcodeShowDialog:
                    if (p0 > 0) requiredMessages.Add(p0);
                    break;
            }
        }

        // 4. Role avatars, battle sprites, and role SFX from DATA.MKF chunk 3
        JsonObject playerRolesDoc = DataTableSchema.DecodeTable(DataTables.PlayerRoles, playerRolesRaw);
        JsonObject roleBaseline = StrictJson.RequiredArray(playerRolesDoc, "records")[0]!.AsObject();
        string[] roleSoundFields = ["deathSound", "attackSound", "weaponSound", "criticalSound", "magicSound", "coverSound", "dyingSound"];
        for (int roleId = 0; roleId < MaxPlayerRoles; roleId++)
        {
            int avatar = (int)StrictJson.Word(roleBaseline["avatar"]![roleId]);
            // Only role avatars may skip empty chunks. Never remove an explicit 003C/003D reference.
            if (avatar > 0 && !isArchiveChunkPresentAndEmpty("rgm.mkf", avatar)) requiredPortraits.Add(avatar);

            int battleSprite = (int)StrictJson.Word(roleBaseline["battleSprite"]![roleId]);
            requiredFighterSprites.Add(battleSprite);

            foreach (string sf in roleSoundFields)
            {
                int snd = (int)StrictJson.Word(roleBaseline[sf]![roleId]);
                if (snd > 0) requiredSfx.Add(snd);
            }
        }

        // 5. Enemies, EnemyTeams, Magics, BattleFields, Objects
        JsonObject enemyDoc = DataTableSchema.DecodeTable(DataTables.Enemy, enemyRaw);
        JsonArray enemyRows = StrictJson.RequiredArray(enemyDoc, "records");
        string[] enemySoundFields = ["attackSound", "actionSound", "magicSound", "deathSound", "callSound"];
        foreach (JsonNode? rowNode in enemyRows)
        {
            JsonObject row = rowNode!.AsObject();
            foreach (string sf in enemySoundFields)
            {
                int snd = StrictJson.Int(row, sf);
                if (snd > 0) requiredSfx.Add(snd);
            }
        }

        JsonObject enemyTeamDoc = DataTableSchema.DecodeTable(DataTables.EnemyTeam, enemyTeamRaw);
        JsonArray teamRows = StrictJson.RequiredArray(enemyTeamDoc, "records");

        ObjectViewEvidence viewEvidence = ObjectUnionTable.ReadViewEvidence(
            storeRaw, enemyRaw, enemyTeamRaw, playerRolesRaw, scriptRaw);
        JsonObject objectDoc = ObjectUnionTable.DecodeTable(objectsRaw, viewEvidence);
        JsonArray objectRows = StrictJson.RequiredArray(objectDoc, "records");
        ObjectUnionVariant objectVariant = ObjectUnionTable.DetectVariant(objectsRaw.Length);
        int wordsPerObject = (int)objectVariant;

        var requiredEnemySprites = new SortedSet<int>();
        var requiredItemIcons = new SortedSet<int>();
        var validItemObjectIds = new HashSet<int>();
        var validMagicObjectIds = new HashSet<int>();
        for (int objId = 0; objId < objectRows.Count; objId++)
        {
            string view = StrictJson.String(objectRows[objId]!.AsObject(), "view");
            int word0 = Word(objectsRaw, objId * wordsPerObject * 2);
            if (view == "enemy" && word0 < enemyRows.Count)
                requiredEnemySprites.Add(word0);
            else if (view == "item")
            {
                validItemObjectIds.Add(objId);
                if (word0 > 0) requiredItemIcons.Add(word0);
            }
            else if (view == "magic")
            {
                validMagicObjectIds.Add(objId);
            }
        }
        foreach (int teamId in requiredEnemyTeams)
        {
            if (teamId < 0 || teamId >= teamRows.Count) continue;
            foreach (JsonNode? slotNode in teamRows[teamId]!["enemies"]!.AsArray())
            {
                int enemyObjId = slotNode!.GetValue<int>();
                if (enemyObjId <= 0 || enemyObjId == 0xFFFF || enemyObjId >= objectRows.Count) continue;
                int enemyId = Word(objectsRaw, enemyObjId * wordsPerObject * 2);
                if (enemyId < enemyRows.Count)
                    requiredEnemySprites.Add(enemyId);
            }
        }

        var requiredFireEffects = new SortedSet<int>();
        JsonObject magicDoc = DataTableSchema.DecodeTable(DataTables.Magic, magicRaw);
        foreach (JsonNode? rowNode in StrictJson.RequiredArray(magicDoc, "records"))
        {
            JsonObject row = rowNode!.AsObject();
            int type = StrictJson.Int(row, "type");
            int effect = StrictJson.Int(row, "effect");
            int sound = StrictJson.Int(row, "sound");
            if (sound > 0) requiredSfx.Add(sound);
            if (type == 9)
            {
                int summonEffect = StrictJson.Int(row, "summonEffect");
                requiredFighterSprites.Add(summonEffect + 10);
            }
            // fight.c:2640-2646 reads FIRE 0 too, but the default probe is not evidence of a nonempty chunk.
            else if ((effect > 0 && effect != 0xFFFF)
                || (effect == 0 && hasChunkProbe && isArchiveChunkNonEmpty("fire.mkf", 0)))
            {
                requiredFireEffects.Add(effect);
            }
        }

        JsonObject battleFieldDoc = DataTableSchema.DecodeTable(DataTables.BattleField, battleFieldRaw);
        int battleFieldCount = StrictJson.RequiredArray(battleFieldDoc, "records").Count;
        for (int bf = 0; bf < battleFieldCount; bf++)
            requiredFbp.Add(bf);

        // Engine-hardcoded global assets from Win95AssetBaseline (single static source of truth)
        foreach (int id in Win95AssetBaseline.HardcodedBgmIds)
            if (isArchiveChunkNonEmpty("mus.mkf", id))
                requiredBgm.Add(id);
        foreach (int id in Win95AssetBaseline.HardcodedSfxIds)
            if (isArchiveChunkNonEmpty("sounds.mkf", id))
                requiredSfx.Add(id);
        foreach (int id in Win95AssetBaseline.HardcodedRngIds)
            if (isArchiveChunkNonEmpty("rng.mkf", id))
                requiredRng.Add(id);
        foreach (int id in Win95AssetBaseline.HardcodedFbpIds)
            if (isArchiveChunkNonEmpty("fbp.mkf", id))
                requiredFbp.Add(id);
        foreach (int id in Win95AssetBaseline.HardcodedMgoIds)
            if (isArchiveChunkNonEmpty("mgo.mkf", id))
                requiredMgo.Add(id);

        // Filter archive-backed references so legitimate 0-byte raw chunks are not flagged missing.
        requiredMaps.RemoveWhere(id => isArchiveChunkPresentAndEmpty("map.mkf", id));
        requiredSprites.RemoveWhere(id => isArchiveChunkPresentAndEmpty("mgo.mkf", id));
        requiredPalettes.RemoveWhere(id => isArchiveChunkPresentAndEmpty("pat.mkf", id));
        requiredBgm.RemoveWhere(id => isArchiveChunkPresentAndEmpty("mus.mkf", id));
        requiredSfx.RemoveWhere(id => isArchiveChunkPresentAndEmpty("sounds.mkf", id));
        requiredRng.RemoveWhere(id => isArchiveChunkPresentAndEmpty("rng.mkf", id));
        requiredFbp.RemoveWhere(id => isArchiveChunkPresentAndEmpty("fbp.mkf", id));
        requiredMgo.RemoveWhere(id => isArchiveChunkPresentAndEmpty("mgo.mkf", id));
        requiredEnemySprites.RemoveWhere(id => isArchiveChunkPresentAndEmpty("abc.mkf", id));
        requiredFighterSprites.RemoveWhere(id => isArchiveChunkPresentAndEmpty("f.mkf", id));
        requiredFireEffects.RemoveWhere(id => isArchiveChunkPresentAndEmpty("fire.mkf", id));
        requiredItemIcons.RemoveWhere(id => isArchiveChunkPresentAndEmpty("ball.mkf", id));

        // These are companion files, not additional archive IDs. Only the full --scenes all
        // preparation has a native resource index and exact PAT chunk lengths.
        if (getArchiveChunkLengths is not null && availability.HasNativeResource is { } hasResource)
        {
            void Require(string relative)
            {
                if (!hasResource(relative)) structuralViolations.Add(MissingStartupResource(relative));
            }
            for (int scene = 1; scene <= totalSceneCount; scene++) Require($"World/Scenes/Scene-{scene}.res");
            foreach (int id in requiredMaps) Require($"World/Tiles/Tiles-{id}.res");
            if (getArchiveChunkLengths("pat.mkf") is { } lengths)
            {
                // All-scenes exports include non-empty ending palettes even without a quit opcode.
                foreach (int id in requiredPalettes.Union(Win95AssetBaseline.EndingPaletteIds))
                {
                    if (id >= lengths.Count || lengths[id] == 0) continue;
                    if (!requiredPalettes.Contains(id)) Require($"World/Palettes/Palette-{id}.res");
                    if (lengths[id] == 1536) Require($"World/Palettes/Palette-{id}-night.res");
                }
            }
        }

        var requiredUiSprite = new SortedSet<int>();
        if (hasDataUiSprite)
            requiredUiSprite.Add(Win95AssetBaseline.DataUiSpriteChunk);

        var requiredEffectSprite = new SortedSet<int>();
        if (hasDataEffectSprite)
            requiredEffectSprite.Add(Win95AssetBaseline.DataBattleEffectSpriteChunk);

        var requiredDialogPrompt = new SortedSet<int>();
        if (hasDataDialogPrompt)
            requiredDialogPrompt.Add(Win95AssetBaseline.DataDialogPromptSpriteChunk);

        var categories = new List<ClosureCategoryReport>
        {
            CheckIds("maps", requiredMaps, availability.HasMap),
            CheckIds("sprites", requiredSprites, availability.HasSprite),
            CheckIds("palettes", requiredPalettes, availability.HasPalette),
            CheckIds("portraits", requiredPortraits, availability.HasPortrait),
            CheckIds("dialogueMessages", requiredMessages, availability.HasDialogueMessage),
            CheckIds("audioBgm", requiredBgm, availability.HasAudioBgm),
            CheckIds("audioSfx", requiredSfx, availability.HasAudioSfx),
            CheckIds("cutsceneRng", requiredRng, availability.HasCutsceneRng),
            CheckIds("cutsceneFbp", requiredFbp, availability.HasCutsceneFbp),
            CheckIds("cutsceneMgo", requiredMgo, availability.HasCutsceneMgo),
            CheckIds("battleEnemySprites", requiredEnemySprites, availability.HasBattleEnemySprite),
            CheckIds("battleFighterSprites", requiredFighterSprites, availability.HasBattleFighterSprite),
            CheckIds("battleFireEffects", requiredFireEffects, availability.HasBattleFireEffect),
            CheckIds("battleEffectSprite", requiredEffectSprite, availability.HasBattleEffectSprite),
        };
        if (availability.HasUiSprite is not null)
            categories.Add(CheckIds("uiSprite", requiredUiSprite, availability.HasUiSprite));
        if (availability.HasDialogPromptSprite is not null)
            categories.Add(CheckIds("dialogPromptSprite", requiredDialogPrompt, availability.HasDialogPromptSprite));
        categories.Add(CheckIds("itemIcons", requiredItemIcons, availability.HasItemIcon));
        categories.Add(CheckIds("stores", requiredStores, availability.HasStore));

        if (!string.IsNullOrWhiteSpace(templatesDirectory))
        {
            AppendTemplateClosureCategories(
                categories,
                templatesDirectory,
                totalSceneCount,
                validMagicObjectIds,
                validItemObjectIds);
        }

        // Compute sanitized unreferencedNonEmptyCount statistics for all 11 large index-pool MKFs
        var allReferencedMgo = new HashSet<int>(requiredSprites);
        allReferencedMgo.UnionWith(requiredMgo);
        var poolRefMap = new Dictionary<string, IReadOnlySet<int>>(StringComparer.OrdinalIgnoreCase)
        {
            ["map.mkf"] = requiredMaps,
            ["gop.mkf"] = requiredMaps,
            ["mgo.mkf"] = allReferencedMgo,
            ["abc.mkf"] = requiredEnemySprites,
            ["f.mkf"] = requiredFighterSprites,
            ["fire.mkf"] = requiredFireEffects,
            ["ball.mkf"] = requiredItemIcons,
            ["fbp.mkf"] = requiredFbp,
            ["rgm.mkf"] = requiredPortraits,
            ["mus.mkf"] = requiredBgm,
            ["sounds.mkf"] = requiredSfx,
        };
        var indexPoolStats = new List<IndexPoolArchiveStats>();
        if (getArchiveChunkLengths is not null)
        {
            foreach (RawArchiveRegistration poolReg in Win95AssetBaseline.RegisteredRawArchives.Where(a => a.Kind == RawArchiveKind.IndexPoolMkf))
            {
                IReadOnlyList<uint>? lengths = getArchiveChunkLengths(poolReg.FileName);
                if (lengths is null) continue;
                IReadOnlySet<int> refs = poolRefMap[poolReg.FileName];
                int nonEmpty = 0;
                int referencedNonEmpty = 0;
                for (int idx = 0; idx < lengths.Count; idx++)
                {
                    if (lengths[idx] == 0) continue;
                    nonEmpty++;
                    if (refs.Contains(idx)) referencedNonEmpty++;
                }
                indexPoolStats.Add(new IndexPoolArchiveStats(
                    poolReg.FileName,
                    lengths.Count,
                    nonEmpty,
                    referencedNonEmpty,
                    nonEmpty - referencedNonEmpty));
            }
        }

        int totalRequired = categories.Sum(c => c.RequiredCount);
        int totalFound = categories.Sum(c => c.FoundCount);
        int totalMissing = categories.Sum(c => c.MissingCount);

        bool registryOk = archiveRegistry.All(a => a.Status is "Ok" or "Exempt" or "OptionalAbsent");
        bool fixedOk = fixedArchives.All(f => f.Passed);
        bool passed = totalMissing == 0 && structuralViolations.Count == 0 && registryOk && fixedOk;

        return new CampaignClosureReport(
            FormatVersion,
            totalSceneCount,
            scriptInstructionCount,
            passed,
            totalRequired,
            totalFound,
            totalMissing,
            categories,
            archiveRegistry,
            fixedArchives,
            indexPoolStats,
            WithOneRebuildHint(structuralViolations));
    }

    public static JsonObject ToJson(CampaignClosureReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var categoriesArray = new JsonArray();
        foreach (var cat in report.Categories)
        {
            categoriesArray.Add(new JsonObject
            {
                ["category"] = cat.Category,
                ["required"] = cat.RequiredCount,
                ["found"] = cat.FoundCount,
                ["missing"] = cat.MissingCount,
                ["missingIds"] = new JsonArray(cat.MissingIds.Select(id => JsonValue.Create(id)).ToArray()),
            });
        }

        var registryArray = new JsonArray();
        foreach (var reg in report.ArchiveRegistry)
        {
            var obj = new JsonObject
            {
                ["fileName"] = reg.FileName,
                ["kind"] = reg.Kind,
                ["required"] = reg.Required,
                ["present"] = reg.Present,
                ["status"] = reg.Status,
            };
            if (reg.ChunkCount.HasValue) obj["chunkCount"] = reg.ChunkCount.Value;
            if (reg.NonEmptyChunkCount.HasValue) obj["nonEmptyChunkCount"] = reg.NonEmptyChunkCount.Value;
            if (reg.Reason is not null) obj["reason"] = reg.Reason;
            registryArray.Add(obj);
        }

        var fixedArray = new JsonArray();
        foreach (var f in report.FixedArchives)
        {
            var chunksArray = new JsonArray();
            foreach (var ch in f.Chunks)
            {
                var cObj = new JsonObject
                {
                    ["index"] = ch.Index,
                    ["role"] = ch.Role,
                    ["policy"] = ch.Policy,
                    ["present"] = ch.Present,
                    ["isEmpty"] = ch.IsEmpty,
                    ["status"] = ch.Status,
                };
                if (ch.ExemptReason is not null) cObj["exemptReason"] = ch.ExemptReason;
                chunksArray.Add(cObj);
            }
            fixedArray.Add(new JsonObject
            {
                ["archive"] = f.Archive,
                ["expectedChunkCount"] = f.ExpectedChunkCount,
                ["actualChunkCount"] = f.ActualChunkCount,
                ["passed"] = f.Passed,
                ["undeclaredNonEmptyChunks"] = new JsonArray(f.UndeclaredNonEmptyChunks.Select(id => JsonValue.Create(id)).ToArray()),
                ["chunks"] = chunksArray,
            });
        }

        var poolStatsArray = new JsonArray();
        foreach (var ps in report.IndexPoolStats)
        {
            poolStatsArray.Add(new JsonObject
            {
                ["archive"] = ps.Archive,
                ["totalChunks"] = ps.TotalChunks,
                ["nonEmptyChunks"] = ps.NonEmptyChunks,
                ["referencedNonEmptyCount"] = ps.ReferencedNonEmptyCount,
                ["unreferencedNonEmptyCount"] = ps.UnreferencedNonEmptyCount,
            });
        }

        return new JsonObject
        {
            ["formatVersion"] = report.FormatVersion,
            ["command"] = "audit-campaign-closure",
            ["sceneCount"] = report.SceneCount,
            ["scriptInstructionCount"] = report.ScriptInstructionCount,
            ["passed"] = report.Passed,
            ["totalRequired"] = report.TotalRequired,
            ["totalFound"] = report.TotalFound,
            ["totalMissing"] = report.TotalMissing,
            ["structuralViolationCount"] = report.StructuralViolations.Count,
            ["structuralViolations"] = new JsonArray(report.StructuralViolations.Select(v => JsonValue.Create(v)).ToArray()),
            ["archiveRegistry"] = registryArray,
            ["fixedArchives"] = fixedArray,
            ["indexPoolStats"] = poolStatsArray,
            ["categories"] = categoriesArray,
        };
    }

    public static string FormatSummary(CampaignClosureReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var sb = new StringBuilder();
        sb.AppendLine(FormattableString.Invariant(
            $"Campaign Closure Audit (v{report.FormatVersion}): {(report.Passed ? "PASS" : "FAIL")} (scenes={report.SceneCount}, scripts={report.ScriptInstructionCount}, required={report.TotalRequired}, found={report.TotalFound}, missing={report.TotalMissing}, violations={report.StructuralViolations.Count})"));
        foreach (string violation in report.StructuralViolations)
            sb.AppendLine($"  ! VIOLATION: {violation}");
        foreach (var cat in report.Categories)
        {
            string status = cat.MissingCount == 0 ? "OK" : "MISSING";
            string sample = cat.MissingIds.Count > 0
                ? $" [{string.Join(", ", cat.MissingIds.Take(10))}{(cat.MissingIds.Count > 10 ? ", ..." : "")}]"
                : "";
            sb.AppendLine(FormattableString.Invariant(
                $"  - {cat.Category,-20} {status,-7} found={cat.FoundCount}/{cat.RequiredCount} missing={cat.MissingCount}{sample}"));
        }
        if (report.TotalMissing > 0 && !report.StructuralViolations.Any(v => v.Contains(ExternalAssetPackPolicy.PrepareCommandHint, StringComparison.Ordinal)))
            sb.AppendLine($"  Run `{ExternalAssetPackPolicy.PrepareCommandHint}` to rebuild missing assets.");
        if (report.IndexPoolStats.Count > 0)
        {
            sb.AppendLine("  Index-pool sanitized stats:");
            foreach (var ps in report.IndexPoolStats)
            {
                sb.AppendLine(FormattableString.Invariant(
                    $"    * {ps.Archive,-12} nonEmpty={ps.NonEmptyChunks}/{ps.TotalChunks} referenced={ps.ReferencedNonEmptyCount} unreferencedNonEmptyCount={ps.UnreferencedNonEmptyCount}"));
            }
        }
        return sb.ToString();
    }

    public static void WriteReportJson(CampaignClosureReport report, string outputFilePath)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (string.IsNullOrWhiteSpace(outputFilePath))
            throw new InvalidDataException("Output report path must not be empty.");
        string full = Path.GetFullPath(outputFilePath);
        PathLinkGuard.RejectReparsePoints(full, "Output report path links/reparse points are not supported.");
        string? parent = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        string json = ToJson(report).ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        File.WriteAllText(full, json, StrictUtf8);
    }

    private static List<FixedArchiveAuditReport> AuditFixedArchives(
        Dictionary<string, MkfArchive> openedArchives,
        List<string> structuralViolations)
    {
        var results = new List<FixedArchiveAuditReport>(Win95AssetBaseline.FixedArchives.Count);
        foreach (FixedArchiveDeclaration decl in Win95AssetBaseline.FixedArchives)
        {
            if (!openedArchives.TryGetValue(decl.ArchiveName, out MkfArchive? arch))
            {
                results.Add(new FixedArchiveAuditReport(
                    decl.ArchiveName,
                    decl.ExpectedChunkCount,
                    ActualChunkCount: 0,
                    Passed: false,
                    UndeclaredNonEmptyChunks: [],
                    Chunks: []));
                continue;
            }

            uint[] lengths = arch.Chunks.Select(c => c.ByteLength).ToArray();
            FixedArchiveAuditReport fixedReport = EvaluateFixedArchive(decl, lengths);
            results.Add(fixedReport);

            foreach (int extraIdx in fixedReport.UndeclaredNonEmptyChunks)
                structuralViolations.Add($"{decl.ArchiveName}: undeclared non-empty chunk {extraIdx} (expected {decl.ExpectedChunkCount} chunks).");
            foreach (FixedChunkAuditEntry missingChunk in fixedReport.Chunks.Where(c => c.Status == "Missing"))
                structuralViolations.Add($"{decl.ArchiveName}: missing audited fixed chunk {missingChunk.Index} ({missingChunk.Role}).");
        }
        return results;
    }

    private static string SanitizeDiagnostic(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "invalid archive structure";
        // Strip any drive-letter or absolute path fragments defensively
        return PathFragmentRegex().Replace(message, "<redacted>");
    }

    private static void AppendTemplateClosureCategories(
        List<ClosureCategoryReport> categories,
        string templatesDirectory,
        int totalSceneCount,
        HashSet<int> validMagicObjectIds,
        HashSet<int> validItemObjectIds)
    {
        string[] files = Directory.GetFiles(templatesDirectory, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (files.Length == 0)
            throw new InvalidDataException("No *.json PlayerSaveV2 templates found in templates directory.");

        var templateScenes = new SortedSet<int>();
        var templateMagics = new SortedSet<int>();
        var templateItems = new SortedSet<int>();

        foreach (string file in files)
        {
            JsonObject doc = JsonNode.Parse(File.ReadAllText(file, StrictUtf8))?.AsObject()
                ?? throw new InvalidDataException($"{Path.GetFileName(file)}: expected JSON object.");

            if (doc["world"] is JsonObject world && world["sceneId"] is JsonValue sceneVal && sceneVal.TryGetValue<int>(out int sid))
                templateScenes.Add(sid);

            if (doc["roles"] is JsonArray roles)
            {
                foreach (JsonNode? roleNode in roles)
                {
                    if (roleNode is not JsonObject roleObj) continue;
                    if (roleObj["magics"] is JsonArray magics)
                    {
                        foreach (JsonNode? m in magics)
                            if (m is JsonValue mv && mv.TryGetValue<int>(out int mid) && mid > 0)
                                templateMagics.Add(mid);
                    }
                    if (roleObj["equipment"] is JsonArray equip)
                    {
                        foreach (JsonNode? e in equip)
                            if (e is JsonValue ev && ev.TryGetValue<int>(out int eid) && eid > 0)
                                templateItems.Add(eid);
                    }
                }
            }

            if (doc["inventory"] is JsonArray inventory)
            {
                foreach (JsonNode? invNode in inventory)
                {
                    if (invNode is not JsonObject invObj) continue;
                    if (invObj["itemId"] is JsonValue iv && iv.TryGetValue<int>(out int iid) && iid > 0)
                        templateItems.Add(iid);
                }
            }
        }

        categories.Add(CheckIds("templateScenes", templateScenes, id => id >= 1 && id <= totalSceneCount));
        categories.Add(CheckIds("templateMagics", templateMagics, validMagicObjectIds.Contains));
        categories.Add(CheckIds("templateItems", templateItems, validItemObjectIds.Contains));
    }

    private static ClosureCategoryReport CheckIds(string category, SortedSet<int> required, Func<int, bool> exists)
    {
        var missing = new List<int>();
        int found = 0;
        foreach (int id in required)
        {
            if (exists(id)) found++;
            else missing.Add(id);
        }
        return new ClosureCategoryReport(category, required.Count, found, missing.Count, missing);
    }

    private static bool IsArchiveChunkNonEmpty(
        Dictionary<string, MkfArchive> archives,
        string archiveName,
        int chunkId,
        bool defaultWhenAbsent)
    {
        if (!archives.TryGetValue(archiveName, out MkfArchive? archive))
            return defaultWhenAbsent;
        return chunkId >= 0 && chunkId < archive.Chunks.Count && archive.Chunks[chunkId].ByteLength > 0;
    }

    private static int RoleWord(byte[] playerRolesRaw, int row, int roleId) =>
        Word(playerRolesRaw, (row * MaxPlayerRoles + roleId) * 2);

    private static ushort Word(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset));

    [GeneratedRegex(@"[A-Za-z]:[\\/][^\s""']+")]
    private static partial Regex PathFragmentRegex();

    [GeneratedRegex(@"^\s*PackKind\s*=\s*""([^""]*)""\s*$", RegexOptions.Multiline)]
    private static partial Regex PackKindRegex();

    [GeneratedRegex(@"^\s*PrepareSignature\s*=\s*""([^""]*)""\s*$", RegexOptions.Multiline)]
    private static partial Regex PrepareSignatureRegex();
}
