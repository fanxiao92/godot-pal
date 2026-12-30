using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pal.Build.Core;

public enum PalLockKind
{
    Engine,
    CacheWrite,
    GpuSlot,
    GoldenWrite,
    ReferenceOracle,
}

public sealed class PalLockLease : IDisposable
{
    private readonly Action _releaseAction;
    private int _disposed;

    internal PalLockLease(PalLockKind kind, string lockPath, Action releaseAction)
    {
        Kind = kind;
        LockPath = lockPath;
        _releaseAction = releaseAction;
    }

    public PalLockKind Kind { get; }

    public string LockPath { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _releaseAction();
        }
    }
}

public static partial class PalLockManager
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly TimeSpan DefaultCoordTimeout = TimeSpan.FromSeconds(5);
    private static readonly object SyncRoot = new();

    private sealed class ManagedLockState
    {
        public required string Name { get; init; }
        public required string HeldPathEnvVar { get; init; }
        public required string TokenEnvVar { get; init; }
        public required string ContentionMessageTemplate { get; init; }

        public FileStream? Stream { get; set; }
        public string? PathHeld { get; set; }
        public int Depth { get; set; }
        public bool Inherited { get; set; }
        public string? PrevHeldPath { get; set; }
        public string? PrevToken { get; set; }
    }

    private sealed record ActiveGpuSlotHolder(int SlotIndex, string LockPath, string Info);

    private static readonly Dictionary<PalLockKind, ManagedLockState> Locks = CreateLockTable();
    private static readonly AsyncLocal<Dictionary<PalLockKind, ManagedLockState>?> ScopedLocks = new();

    private static Dictionary<PalLockKind, ManagedLockState> CurrentLocks => ScopedLocks.Value ?? Locks;

    internal static IDisposable PushScopedLocks()
    {
        var previous = ScopedLocks.Value;
        ScopedLocks.Value = CreateLockTable();
        return new ScopedLockRestore(previous);
    }

    private sealed class ScopedLockRestore(Dictionary<PalLockKind, ManagedLockState>? previous) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ScopedLocks.Value = previous;
        }
    }

    private static Dictionary<PalLockKind, ManagedLockState> CreateLockTable() => new()
    {
        [PalLockKind.Engine] = new ManagedLockState
        {
            Name = "Worktree engine serial lock",
            HeldPathEnvVar = "PAL_WORKTREE_LOCK_HELD_PATH",
            TokenEnvVar = "PAL_WORKTREE_LOCK_TOKEN",
            ContentionMessageTemplate = "Worktree engine serial lock is already held ({0}); same-worktree Godot, GdUnit, asset prepare, and packaging operations must run serially.",
        },
        [PalLockKind.CacheWrite] = new ManagedLockState
        {
            Name = "Global shared cache write lock",
            HeldPathEnvVar = "PAL_CACHE_WRITE_LOCK_HELD_PATH",
            TokenEnvVar = "PAL_CACHE_WRITE_LOCK_TOKEN",
            ContentionMessageTemplate = "Global shared cache write lock is already held ({0}); concurrent writes to shared local staging cache or shared external pack output are not allowed.",
        },
        [PalLockKind.GpuSlot] = new ManagedLockState
        {
            Name = "Global GPU concurrency slot lock",
            HeldPathEnvVar = "PAL_GPU_SLOT_LOCK_HELD_PATH",
            TokenEnvVar = "PAL_GPU_SLOT_LOCK_TOKEN",
            ContentionMessageTemplate = "Global GPU concurrency slot lock is already held ({0}).",
        },
        [PalLockKind.GoldenWrite] = new ManagedLockState
        {
            Name = "Global golden frame write lock",
            HeldPathEnvVar = "PAL_GOLDEN_WRITE_LOCK_HELD_PATH",
            TokenEnvVar = "PAL_GOLDEN_WRITE_LOCK_TOKEN",
            ContentionMessageTemplate = "Global golden frame write lock is already held ({0}); concurrent --update-golden runs across worktrees are not allowed.",
        },
        [PalLockKind.ReferenceOracle] = new ManagedLockState
        {
            Name = "Global Reference Oracle exclusive mutex",
            HeldPathEnvVar = "PAL_ORACLE_LOCK_HELD_PATH",
            TokenEnvVar = "PAL_ORACLE_LOCK_TOKEN",
            ContentionMessageTemplate = "Global Reference Oracle exclusive mutex is already held ({0}); concurrent Reference Oracle runs are not allowed.",
        },
    };

    public static string NormalizePathForComparison(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full;
    }

    public static string GetWorktreeLockKey(string repositoryRoot)
    {
        var normalized = NormalizePathForComparison(repositoryRoot);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    public static string GetWorktreeDisplayName(string repositoryRoot)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repositoryRoot));
        var leaf = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(leaf) ? "repo" : leaf;
    }

    public static string GetEngineLockPath(string repositoryRoot)
    {
        var envPath = PalEnvironment.Get("PAL_ENGINE_LOCK_PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            return Path.GetFullPath(envPath);
        }

        var digest = GetWorktreeLockKey(repositoryRoot);
        return Path.Combine(Path.GetTempPath(), $"godot-pal-worktree-{digest}.lock");
    }

    public static string GetSharedCacheWriteLockPath()
    {
        var envPath = PalEnvironment.Get("PAL_CACHE_WRITE_LOCK_PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            return Path.GetFullPath(envPath);
        }

        return Path.Combine(Path.GetTempPath(), "godot-pal-shared-cache-write.lock");
    }

    public static int GetGpuConcurrencyLimit()
    {
        var raw = PalEnvironment.Get("PAL_GPU_CONCURRENCY_LIMIT");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 2;
        }

        var trimmed = raw.Trim();
        if (!DigitsOnlyRegex().IsMatch(trimmed) ||
            !int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ||
            parsed < 1 ||
            parsed > 1024)
        {
            throw new InvalidOperationException($"Invalid PAL_GPU_CONCURRENCY_LIMIT='{raw}'; expected an integer between 1 and 1024.");
        }

        return parsed;
    }

    public static string GetGpuSlotLockDirectory()
    {
        var envDir = PalEnvironment.Get("PAL_GPU_SLOT_LOCK_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            return Path.GetFullPath(envDir);
        }

        return Path.GetTempPath();
    }

    public static string GetGpuSlotLockPath(int slotIndex)
    {
        if (slotIndex < 0 || slotIndex > 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(slotIndex), slotIndex, "Slot index must be between 0 and 1024.");
        }

        return Path.Combine(GetGpuSlotLockDirectory(), $"godot-pal-gpu-slot-{slotIndex}.lock");
    }

    public static string GetGpuPoolCoordLockPath()
    {
        return Path.Combine(GetGpuSlotLockDirectory(), "godot-pal-gpu-pool.coord.lock");
    }

    public static string GetGoldenWriteLockPath()
    {
        var envPath = PalEnvironment.Get("PAL_GOLDEN_WRITE_LOCK_PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            return Path.GetFullPath(envPath);
        }

        return Path.Combine(Path.GetTempPath(), "godot-pal-golden-write.lock");
    }

    public static string GetReferenceOracleLockPath()
    {
        var envPath = PalEnvironment.Get("PAL_ORACLE_LOCK_PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            return Path.GetFullPath(envPath);
        }

        return Path.Combine(Path.GetTempPath(), "godot-pal-reference-oracle.lock");
    }

    public static PalLockLease AcquireEngineLock(string repositoryRoot, string ownerLabel = "pal")
    {
        lock (SyncRoot)
        {
            var lockPath = GetEngineLockPath(repositoryRoot);
            var worktreeKey = GetWorktreeLockKey(repositoryRoot);
            var extra = new Dictionary<string, object?>
            {
                ["worktreeKey"] = worktreeKey,
            };
            EnterManagedFileLock(CurrentLocks[PalLockKind.Engine], lockPath, ownerLabel, extra);
            return new PalLockLease(PalLockKind.Engine, lockPath, () => ExitManagedFileLock(PalLockKind.Engine));
        }
    }

    public static PalLockLease AcquireCacheWriteLock(string ownerLabel = "pal-cache")
    {
        lock (SyncRoot)
        {
            var lockPath = GetSharedCacheWriteLockPath();
            EnterManagedFileLock(CurrentLocks[PalLockKind.CacheWrite], lockPath, ownerLabel, null);
            return new PalLockLease(PalLockKind.CacheWrite, lockPath, () => ExitManagedFileLock(PalLockKind.CacheWrite));
        }
    }

    public static PalLockLease AcquireGoldenWriteLock(string repositoryRoot, string ownerLabel = "pal-golden-write")
    {
        lock (SyncRoot)
        {
            var lockPath = GetGoldenWriteLockPath();
            var worktreeKey = GetWorktreeLockKey(repositoryRoot);
            var worktreeName = GetWorktreeDisplayName(repositoryRoot);
            var extra = new Dictionary<string, object?>
            {
                ["worktree"] = worktreeName,
                ["worktreeKey"] = worktreeKey,
            };
            EnterManagedFileLock(CurrentLocks[PalLockKind.GoldenWrite], lockPath, ownerLabel, extra);
            return new PalLockLease(PalLockKind.GoldenWrite, lockPath, () => ExitManagedFileLock(PalLockKind.GoldenWrite));
        }
    }

    public static PalLockLease AcquireGpuSlotLock(
        string repositoryRoot,
        string ownerLabel = "test-e2e",
        TimeSpan? coordTimeout = null)
    {
        lock (SyncRoot)
        {
            var limit = GetGpuConcurrencyLimit();
            var lockState = CurrentLocks[PalLockKind.GpuSlot];
            var lockDir = GetGpuSlotLockDirectory();

            if (lockState.Depth > 0 && !string.IsNullOrWhiteSpace(lockState.PathHeld))
            {
                var heldParent = Path.GetDirectoryName(lockState.PathHeld) ?? string.Empty;
                if (string.Equals(NormalizePathForComparison(heldParent), NormalizePathForComparison(lockDir), StringComparison.Ordinal))
                {
                    lockState.Depth++;
                    return new PalLockLease(PalLockKind.GpuSlot, lockState.PathHeld, () => ExitManagedFileLock(PalLockKind.GpuSlot));
                }

                throw new InvalidOperationException(
                    $"{lockState.Name} is already held in this process for '{lockState.PathHeld}'; nested acquisition in a different lock directory '{lockDir}' is not allowed.");
            }

            if (TryEnterInheritedFileLock(lockState, expectedLockPath: null, expectedDirectory: lockDir))
            {
                return new PalLockLease(PalLockKind.GpuSlot, lockState.PathHeld!, () => ExitManagedFileLock(PalLockKind.GpuSlot));
            }

            var oracleState = CurrentLocks[PalLockKind.ReferenceOracle];
            if (oracleState.Depth > 0 && !string.IsNullOrWhiteSpace(oracleState.PathHeld))
            {
                throw new InvalidOperationException(FormatGpuBlockedByOracleMessage(oracleState.PathHeld));
            }

            var worktreeKey = GetWorktreeLockKey(repositoryRoot);
            var worktreeName = GetWorktreeDisplayName(repositoryRoot);
            var acquiredPath = string.Empty;

            WithGpuPoolCoordLock(coordTimeout ?? DefaultCoordTimeout, () =>
            {
                Directory.CreateDirectory(lockDir);

                var oracleLockPath = GetReferenceOracleLockPath();
                if (File.Exists(oracleLockPath) && IsLockFileActivelyHeld(oracleLockPath))
                {
                    throw new InvalidOperationException(FormatGpuBlockedByOracleMessage(oracleLockPath));
                }

                var activeHolders = GetActiveGpuSlotHolders(limit);
                if (activeHolders.Count >= limit)
                {
                    var holdersText = FormatGpuSlotHoldersSummary(activeHolders);
                    throw new InvalidOperationException(
                        $"All GPU concurrency slots are occupied ({activeHolders.Count}/{limit}, PAL_GPU_CONCURRENCY_LIMIT={limit}). Current holders: {holdersText}");
                }

                for (var slotIdx = 0; slotIdx < limit; slotIdx++)
                {
                    var slotPath = GetGpuSlotLockPath(slotIdx);
                    FileStream? stream = null;
                    try
                    {
                        stream = new FileStream(slotPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    }
                    catch (IOException)
                    {
                        stream = null;
                    }

                    if (stream is not null)
                    {
                        try
                        {
                            CompleteManagedFileLockAcquire(
                                lockState,
                                stream,
                                slotPath,
                                ownerLabel,
                                new Dictionary<string, object?>
                                {
                                    ["slot"] = slotIdx,
                                    ["worktree"] = worktreeName,
                                    ["worktreeKey"] = worktreeKey,
                                });
                            acquiredPath = slotPath;
                        }
                        catch
                        {
                            try { stream.Dispose(); } catch (IOException) { }
                            throw;
                        }

                        return;
                    }
                }

                var fallbackHolders = GetActiveGpuSlotHolders(limit);
                var fallbackText = FormatGpuSlotHoldersSummary(fallbackHolders);
                throw new InvalidOperationException(
                    $"All GPU concurrency slots are occupied ({fallbackHolders.Count}/{limit}, PAL_GPU_CONCURRENCY_LIMIT={limit}). Current holders: {fallbackText}");
            });

            return new PalLockLease(PalLockKind.GpuSlot, acquiredPath, () => ExitManagedFileLock(PalLockKind.GpuSlot));
        }
    }

    public static PalLockLease AcquireReferenceOracleLock(
        string repositoryRoot,
        string ownerLabel = "reference-oracle",
        TimeSpan? coordTimeout = null)
    {
        lock (SyncRoot)
        {
            var lockState = CurrentLocks[PalLockKind.ReferenceOracle];
            var oracleLockPath = GetReferenceOracleLockPath();
            var normOraclePath = NormalizePathForComparison(oracleLockPath);

            if (lockState.Depth > 0 && !string.IsNullOrWhiteSpace(lockState.PathHeld))
            {
                if (string.Equals(NormalizePathForComparison(lockState.PathHeld), normOraclePath, StringComparison.Ordinal))
                {
                    lockState.Depth++;
                    return new PalLockLease(PalLockKind.ReferenceOracle, lockState.PathHeld, () => ExitManagedFileLock(PalLockKind.ReferenceOracle));
                }

                throw new InvalidOperationException(
                    $"{lockState.Name} is already held in this process for '{lockState.PathHeld}'; nested acquisition for a different lock path '{oracleLockPath}' is not allowed.");
            }

            if (TryEnterInheritedFileLock(lockState, expectedLockPath: oracleLockPath, expectedDirectory: null))
            {
                return new PalLockLease(PalLockKind.ReferenceOracle, lockState.PathHeld!, () => ExitManagedFileLock(PalLockKind.ReferenceOracle));
            }

            var gpuState = CurrentLocks[PalLockKind.GpuSlot];
            if (gpuState.Depth > 0 && !string.IsNullOrWhiteSpace(gpuState.PathHeld))
            {
                var gpuInfo = FormatLockHolderInfo(gpuState.PathHeld);
                throw new InvalidOperationException(
                    $"Cannot acquire Reference Oracle exclusive mutex: real GPU E2E slot is currently active ({gpuInfo}); Reference Oracle and real GPU E2E are mutually exclusive.");
            }

            var worktreeKey = GetWorktreeLockKey(repositoryRoot);
            var worktreeName = GetWorktreeDisplayName(repositoryRoot);

            WithGpuPoolCoordLock(coordTimeout ?? DefaultCoordTimeout, () =>
            {
                var activeGpu = GetActiveGpuSlotHolders(minSlotCount: 0);
                if (activeGpu.Count > 0)
                {
                    var holdersText = FormatGpuSlotHoldersSummary(activeGpu);
                    throw new InvalidOperationException(
                        $"Cannot acquire Reference Oracle exclusive mutex: {activeGpu.Count} real GPU E2E slot(s) currently active. Current holders: {holdersText}. Reference Oracle and real GPU E2E are mutually exclusive.");
                }

                var parent = Path.GetDirectoryName(oracleLockPath);
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                FileStream oracleStream;
                try
                {
                    oracleStream = new FileStream(oracleLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException)
                {
                    var holderInfo = FormatLockHolderInfo(oracleLockPath);
                    throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, lockState.ContentionMessageTemplate, holderInfo));
                }

                try
                {
                    CompleteManagedFileLockAcquire(
                        lockState,
                        oracleStream,
                        oracleLockPath,
                        ownerLabel,
                        new Dictionary<string, object?>
                        {
                            ["worktree"] = worktreeName,
                            ["worktreeKey"] = worktreeKey,
                        });
                }
                catch
                {
                    try { oracleStream.Dispose(); } catch (IOException) { }
                    throw;
                }
            });

            return new PalLockLease(PalLockKind.ReferenceOracle, oracleLockPath, () => ExitManagedFileLock(PalLockKind.ReferenceOracle));
        }
    }

    /// <summary>
    /// Diagnostic-only process check: strictly reads PID and ProcessName only; never inspects command lines.
    /// </summary>
    public static void AssertNoRunningGodotProcess()
    {
        var matches = new List<string>();
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.ProcessName.StartsWith("godot", StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add($"{proc.ProcessName}({proc.Id})");
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Process may have exited between enumeration and property read.
            }
            finally
            {
                proc.Dispose();
            }
        }

        if (matches.Count > 0)
        {
            throw new InvalidOperationException(
                $"Existing Godot process detected ({string.Join(", ", matches)}); stop and confirm ownership before starting Godot.");
        }
    }

    public static string FormatLockHolderInfo(string lockPath)
    {
        var ownerMetaPath = lockPath + ".owner.json";
        if (!File.Exists(ownerMetaPath))
        {
            return "another active process";
        }

        try
        {
            var rawJson = File.ReadAllText(ownerMetaPath, Encoding.UTF8);
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return "another active process";
            }

            var holderPid = TryGetJsonString(root, "pid") ?? "?";
            var holderOwner = TryGetJsonString(root, "owner") ?? "unknown";
            var holderSince = TryGetJsonString(root, "acquiredAtUtc") ?? "?";

            var parts = new List<string>();
            var slotVal = TryGetJsonString(root, "slot");
            if (slotVal is not null)
            {
                parts.Add($"slot={slotVal}");
            }

            parts.Add($"pid={holderPid}");
            parts.Add($"owner={holderOwner}");

            var worktreeVal = TryGetJsonString(root, "worktree");
            if (!string.IsNullOrWhiteSpace(worktreeVal))
            {
                parts.Add($"worktree={worktreeVal}");
            }

            var worktreeKeyVal = TryGetJsonString(root, "worktreeKey");
            if (worktreeKeyVal is not null)
            {
                parts.Add($"worktreeKey={worktreeKeyVal}");
            }

            parts.Add($"since={holderSince}");
            return string.Join(", ", parts);
        }
        catch
        {
            // Ignore unreadable sidecar metadata; never probe external process command lines.
            return "another active process";
        }
    }

    private static string? TryGetJsonString(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop))
        {
            return null;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString(),
            JsonValueKind.Number => prop.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    private static bool IsLockFileActivelyHeld(string lockPath)
    {
        try
        {
            using var probe = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private static bool TryEnterInheritedFileLock(
        ManagedLockState lockState,
        string? expectedLockPath,
        string? expectedDirectory)
    {
        var inheritedPath = PalEnvironment.Get(lockState.HeldPathEnvVar);
        var inheritedToken = PalEnvironment.Get(lockState.TokenEnvVar);
        if (string.IsNullOrWhiteSpace(inheritedPath) || string.IsNullOrWhiteSpace(inheritedToken))
        {
            return false;
        }

        var inheritedNorm = NormalizePathForComparison(inheritedPath);
        if (!string.IsNullOrWhiteSpace(expectedLockPath))
        {
            var expectedNorm = NormalizePathForComparison(expectedLockPath);
            if (!string.Equals(inheritedNorm, expectedNorm, StringComparison.Ordinal))
            {
                return false;
            }
        }
        else if (!string.IsNullOrWhiteSpace(expectedDirectory))
        {
            var parentDir = Path.GetDirectoryName(inheritedPath);
            if (string.IsNullOrWhiteSpace(parentDir))
            {
                return false;
            }

            if (!string.Equals(NormalizePathForComparison(parentDir), NormalizePathForComparison(expectedDirectory), StringComparison.Ordinal))
            {
                return false;
            }
        }

        var ownerMetaPath = inheritedPath + ".owner.json";
        if (!File.Exists(ownerMetaPath))
        {
            return false;
        }

        var tokenMatched = false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(ownerMetaPath, Encoding.UTF8));
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("token", out var tokenProp) &&
                tokenProp.ValueKind == JsonValueKind.String &&
                string.Equals(tokenProp.GetString(), inheritedToken, StringComparison.Ordinal))
            {
                tokenMatched = true;
            }
        }
        catch
        {
            tokenMatched = false;
        }

        if (tokenMatched && IsLockFileActivelyHeld(inheritedPath))
        {
            lockState.Stream = null;
            lockState.PathHeld = inheritedPath;
            lockState.Depth = 1;
            lockState.Inherited = true;
            return true;
        }

        return false;
    }

    private static void CompleteManagedFileLockAcquire(
        ManagedLockState lockState,
        FileStream stream,
        string lockPath,
        string ownerLabel,
        Dictionary<string, object?>? extraMeta)
    {
        var token = Guid.NewGuid().ToString("N");
        lockState.Stream = stream;
        lockState.PathHeld = lockPath;
        lockState.Depth = 1;
        lockState.Inherited = false;
        lockState.PrevHeldPath = PalEnvironment.Get(lockState.HeldPathEnvVar);
        lockState.PrevToken = PalEnvironment.Get(lockState.TokenEnvVar);

        PalEnvironment.Set(lockState.HeldPathEnvVar, lockPath);
        PalEnvironment.Set(lockState.TokenEnvVar, token);

        var ownerMetaPath = lockPath + ".owner.json";
        try
        {
            var meta = new Dictionary<string, object?>
            {
                ["pid"] = Environment.ProcessId,
                ["owner"] = ownerLabel,
            };
            if (extraMeta is not null)
            {
                foreach (var (k, v) in extraMeta)
                {
                    meta[k] = v;
                }
            }

            meta["acquiredAtUtc"] = DateTime.UtcNow.ToString("O");
            meta["token"] = token;

            var json = JsonSerializer.Serialize(meta) + "\n";
            File.WriteAllText(ownerMetaPath, json, Utf8NoBom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sidecar metadata is diagnostic-only; keep the OS file lock authoritative.
        }
    }

    private static void EnterManagedFileLock(
        ManagedLockState lockState,
        string lockPath,
        string ownerLabel,
        Dictionary<string, object?>? extraMeta)
    {
        var normLockPath = NormalizePathForComparison(lockPath);

        if (lockState.Depth > 0 && !string.IsNullOrWhiteSpace(lockState.PathHeld))
        {
            if (string.Equals(NormalizePathForComparison(lockState.PathHeld), normLockPath, StringComparison.Ordinal))
            {
                lockState.Depth++;
                return;
            }

            throw new InvalidOperationException(
                $"{lockState.Name} is already held in this process for '{lockState.PathHeld}'; nested acquisition for a different lock path '{lockPath}' is not allowed.");
        }

        var parent = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        if (TryEnterInheritedFileLock(lockState, expectedLockPath: lockPath, expectedDirectory: null))
        {
            return;
        }

        FileStream stream;
        try
        {
            stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            var holderInfo = FormatLockHolderInfo(lockPath);
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, lockState.ContentionMessageTemplate, holderInfo));
        }

        CompleteManagedFileLockAcquire(lockState, stream, lockPath, ownerLabel, extraMeta);
    }

    private static void ExitManagedFileLock(PalLockKind kind)
    {
        lock (SyncRoot)
        {
            var lockState = CurrentLocks[kind];
            if (lockState.Depth <= 0)
            {
                return;
            }

            lockState.Depth--;
            if (lockState.Depth > 0)
            {
                return;
            }

            var wasInherited = lockState.Inherited;
            var lockPath = lockState.PathHeld;
            var stream = lockState.Stream;
            var prevHeldPath = lockState.PrevHeldPath;
            var prevToken = lockState.PrevToken;

            lockState.Stream = null;
            lockState.PathHeld = null;
            lockState.Inherited = false;
            lockState.PrevHeldPath = null;
            lockState.PrevToken = null;

            if (wasInherited)
            {
                return;
            }

            PalEnvironment.Set(lockState.HeldPathEnvVar, prevHeldPath);
            PalEnvironment.Set(lockState.TokenEnvVar, prevToken);

            if (!string.IsNullOrWhiteSpace(lockPath))
            {
                var ownerMetaPath = lockPath + ".owner.json";
                try
                {
                    if (File.Exists(ownerMetaPath))
                    {
                        File.Delete(ownerMetaPath);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best effort cleanup.
                }
            }

            if (stream is not null)
            {
                try { stream.Dispose(); } catch (IOException) { }
            }
        }
    }

    private static void WithGpuPoolCoordLock(TimeSpan timeout, Action action)
    {
        var coordPath = GetGpuPoolCoordLockPath();
        var parent = Path.GetDirectoryName(coordPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var clock = Stopwatch.StartNew();
        // Even a zero budget permits one nonblocking open. Only FileShare.None grants ownership.
        do
        {
            FileStream coordStream;
            try
            {
                coordStream = new FileStream(coordPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                var elapsed = clock.Elapsed;
                if (elapsed >= timeout) break;
                var remaining = timeout - elapsed;

                // FileShare.None has no portable release notification. Back off only on contention;
                // never treat elapsed time as evidence that the other process released the lock.
                Thread.Sleep((int)Math.Min(20, Math.Ceiling(remaining.TotalMilliseconds)));
                continue;
            }

            try
            {
                if (timeout > TimeSpan.Zero && clock.Elapsed >= timeout) break;
                action();
                return;
            }
            finally
            {
                try { coordStream.Dispose(); } catch (IOException) { }
            }
        }
        while (clock.Elapsed < timeout);

        throw new InvalidOperationException($"Timed out waiting for GPU/Oracle lock pool coordinator ({coordPath}).");
    }

    private static List<ActiveGpuSlotHolder> GetActiveGpuSlotHolders(int minSlotCount)
    {
        var lockDir = GetGpuSlotLockDirectory();
        var slotPaths = new SortedDictionary<int, string>();
        for (var i = 0; i < minSlotCount; i++)
        {
            slotPaths[i] = GetGpuSlotLockPath(i);
        }

        if (Directory.Exists(lockDir))
        {
            foreach (var filePath in Directory.EnumerateFiles(lockDir, "godot-pal-gpu-slot-*.lock", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(filePath);
                var match = GpuSlotFileRegex().Match(fileName);
                if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var idx))
                {
                    slotPaths[idx] = filePath;
                }
            }
        }

        var active = new List<ActiveGpuSlotHolder>();
        foreach (var (slotIdx, path) in slotPaths)
        {
            if (!File.Exists(path))
            {
                continue;
            }

            if (IsLockFileActivelyHeld(path))
            {
                active.Add(new ActiveGpuSlotHolder(slotIdx, path, FormatLockHolderInfo(path)));
            }
        }

        return active;
    }

    private static string FormatGpuSlotHoldersSummary(IReadOnlyList<ActiveGpuSlotHolder> holders)
    {
        if (holders.Count == 0)
        {
            return "another active process";
        }

        return string.Join("; ", holders.Select(h => $"[slot {h.SlotIndex}: {h.Info}]"));
    }

    private static string FormatGpuBlockedByOracleMessage(string oracleLockPath)
    {
        var oracleInfo = FormatLockHolderInfo(oracleLockPath);
        return $"Cannot acquire GPU concurrency slot: Reference Oracle exclusive mutex is currently held ({oracleInfo}); real GPU E2E and Reference Oracle are mutually exclusive.";
    }

    [GeneratedRegex(@"^\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex DigitsOnlyRegex();

    [GeneratedRegex(@"^godot-pal-gpu-slot-(\d+)\.lock$", RegexOptions.CultureInvariant)]
    private static partial Regex GpuSlotFileRegex();
}
