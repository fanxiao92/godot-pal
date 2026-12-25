using System.Text;
using System.Text.Json;
using Pal.Build.Core;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

[CollectionDefinition("PalEnvSerial", DisableParallelization = true)]
public sealed class PalEnvSerialCollection;

[Collection("PalEnvSerial")]
public sealed class PalLockManagerTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly Dictionary<string, string?> _savedEnv = new(StringComparer.Ordinal);

    public PalLockManagerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"pal-lock-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    private void SetEnv(string name, string? value)
    {
        if (!_savedEnv.ContainsKey(name))
        {
            _savedEnv[name] = Environment.GetEnvironmentVariable(name);
        }

        Environment.SetEnvironmentVariable(name, value);
    }

    public void Dispose()
    {
        foreach (var (k, v) in _savedEnv)
        {
            Environment.SetEnvironmentVariable(k, v);
        }

        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort temp cleanup.
        }
    }

    [Fact]
    public void EngineLock_CrossProcessContention_FailsClosedWithSidecarDiagnostics()
    {
        var lockPath = Path.Combine(_tempRoot, "engine.lock");
        SetEnv("PAL_ENGINE_LOCK_PATH", lockPath);
        SetEnv("PAL_WORKTREE_LOCK_HELD_PATH", null);
        SetEnv("PAL_WORKTREE_LOCK_TOKEN", null);

        using var holder = CrossProcessLockHolder.Start(
            lockPath,
            ownerLabel: "other-worktree-op",
            worktreeKey: "0123456789abcdef");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            PalLockManager.AcquireEngineLock(_tempRoot, "test-engine"));

        Assert.Contains("Worktree engine serial lock is already held", ex.Message, StringComparison.Ordinal);
        Assert.Contains($"pid={holder.Pid}", ex.Message, StringComparison.Ordinal);
        Assert.Contains("owner=other-worktree-op", ex.Message, StringComparison.Ordinal);
        Assert.Contains("worktreeKey=0123456789abcdef", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EngineLock_SameProcessReentryAndSidecarLifecycle_WorksAndRejectsDifferentPath()
    {
        var lockPathA = Path.Combine(_tempRoot, "engine-a.lock");
        var lockPathB = Path.Combine(_tempRoot, "engine-b.lock");
        SetEnv("PAL_ENGINE_LOCK_PATH", lockPathA);
        SetEnv("PAL_WORKTREE_LOCK_HELD_PATH", null);
        SetEnv("PAL_WORKTREE_LOCK_TOKEN", null);

        using (var outer = PalLockManager.AcquireEngineLock(_tempRoot, "outer-op"))
        {
            var sidecarPath = lockPathA + ".owner.json";
            Assert.True(File.Exists(sidecarPath));
            var bytes = File.ReadAllBytes(sidecarPath);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "Sidecar must be UTF-8 without BOM.");

            var rawText = Encoding.UTF8.GetString(bytes);
            Assert.Single(rawText.TrimEnd('\r', '\n').Split('\n'));
            using var doc = JsonDocument.Parse(rawText);
            Assert.Equal(Environment.ProcessId, doc.RootElement.GetProperty("pid").GetInt32());
            Assert.Equal("outer-op", doc.RootElement.GetProperty("owner").GetString());
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("token").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("worktreeKey").GetString()));

            // Nested re-entry on same path succeeds
            using (var inner = PalLockManager.AcquireEngineLock(_tempRoot, "inner-op"))
            {
                Assert.True(File.Exists(sidecarPath));
            }

            // Still held after inner dispose
            Assert.True(File.Exists(sidecarPath));

            // Different path in same process must fail-closed
            SetEnv("PAL_ENGINE_LOCK_PATH", lockPathB);
            var diffEx = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireEngineLock(_tempRoot, "different-path"));
            Assert.Contains("different lock path", diffEx.Message, StringComparison.OrdinalIgnoreCase);

            SetEnv("PAL_ENGINE_LOCK_PATH", lockPathA);
        }

        Assert.False(File.Exists(lockPathA + ".owner.json"));
        Assert.Null(Environment.GetEnvironmentVariable("PAL_WORKTREE_LOCK_HELD_PATH"));
        Assert.Null(Environment.GetEnvironmentVariable("PAL_WORKTREE_LOCK_TOKEN"));
    }

    [Fact]
    public void EngineLock_InheritedTokenReentry_SucceedsForValidTokenAndRejectsForgedToken()
    {
        var lockPath = Path.Combine(_tempRoot, "engine-inherit.lock");
        SetEnv("PAL_ENGINE_LOCK_PATH", lockPath);

        using var holder = CrossProcessLockHolder.Start(lockPath, ownerLabel: "parent-pal", worktreeKey: "abcdef0123456789");

        // Forged token must fail-closed
        SetEnv("PAL_WORKTREE_LOCK_HELD_PATH", lockPath);
        SetEnv("PAL_WORKTREE_LOCK_TOKEN", "forged-token-0000");
        var forgedEx = Assert.Throws<InvalidOperationException>(() =>
            PalLockManager.AcquireEngineLock(_tempRoot, "child-pal"));
        Assert.Contains("already held", forgedEx.Message, StringComparison.OrdinalIgnoreCase);

        // Matching token succeeds and does NOT delete parent's sidecar on dispose
        SetEnv("PAL_WORKTREE_LOCK_TOKEN", holder.Token);
        using (var inherited = PalLockManager.AcquireEngineLock(_tempRoot, "child-pal"))
        {
            Assert.True(File.Exists(lockPath + ".owner.json"));
        }

        Assert.True(File.Exists(lockPath + ".owner.json"));
    }

    [Fact]
    public void EngineLock_DistinctWorktrees_DoNotBlockEachOther()
    {
        var wt1 = Path.Combine(_tempRoot, "wt-1");
        var wt2 = Path.Combine(_tempRoot, "wt-2");
        Directory.CreateDirectory(wt1);
        Directory.CreateDirectory(wt2);

        SetEnv("PAL_ENGINE_LOCK_PATH", null);
        SetEnv("PAL_WORKTREE_LOCK_HELD_PATH", null);
        SetEnv("PAL_WORKTREE_LOCK_TOKEN", null);

        var path1 = PalLockManager.GetEngineLockPath(wt1);
        var path2 = PalLockManager.GetEngineLockPath(wt2);
        Assert.NotEqual(path1, path2);

        using var holder1 = CrossProcessLockHolder.Start(path1, ownerLabel: "wt1-owner");
        using var lease2 = PalLockManager.AcquireEngineLock(wt2, "wt2-owner");
        Assert.True(File.Exists(path2 + ".owner.json"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-2")]
    [InlineData("1025")]
    [InlineData("abc")]
    public void GpuConcurrencyLimit_InvalidValues_FailClosed(string rawValue)
    {
        SetEnv("PAL_GPU_CONCURRENCY_LIMIT", rawValue);

        var ex = Assert.Throws<InvalidOperationException>(() => PalLockManager.GetGpuConcurrencyLimit());
        Assert.Contains("PAL_GPU_CONCURRENCY_LIMIT", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GpuSlotLock_SlotPoolContentionAndFallbackSlot_WorksCrossProcess()
    {
        var slotDir = Path.Combine(_tempRoot, "gpu-slots");
        var oraclePath = Path.Combine(_tempRoot, "oracle.lock");
        SetEnv("PAL_GPU_SLOT_LOCK_DIR", slotDir);
        SetEnv("PAL_ORACLE_LOCK_PATH", oraclePath);
        SetEnv("PAL_GPU_CONCURRENCY_LIMIT", "2");
        SetEnv("PAL_GPU_SLOT_LOCK_HELD_PATH", null);
        SetEnv("PAL_GPU_SLOT_LOCK_TOKEN", null);

        var slot0Path = PalLockManager.GetGpuSlotLockPath(0);
        var slot1Path = PalLockManager.GetGpuSlotLockPath(1);

        using var holder0 = CrossProcessLockHolder.Start(slot0Path, ownerLabel: "e2e-wt1", slot: 0, worktree: "wt-1");

        // Slot 0 occupied -> acquires slot 1
        using (var lease1 = PalLockManager.AcquireGpuSlotLock(_tempRoot, "e2e-wt2"))
        {
            Assert.True(File.Exists(slot1Path + ".owner.json"));
            using var doc = JsonDocument.Parse(File.ReadAllText(slot1Path + ".owner.json"));
            Assert.Equal(1, doc.RootElement.GetProperty("slot").GetInt32());
        }

        // Now occupy both slots cross-process -> 3rd acquire fails closed listing both slots
        using var holder1 = CrossProcessLockHolder.Start(slot1Path, ownerLabel: "e2e-wt2", slot: 1, worktree: "wt-2");
        var ex = Assert.Throws<InvalidOperationException>(() =>
            PalLockManager.AcquireGpuSlotLock(_tempRoot, "e2e-wt3"));

        Assert.Contains("All GPU concurrency slots are occupied (2/2, PAL_GPU_CONCURRENCY_LIMIT=2)", ex.Message, StringComparison.Ordinal);
        Assert.Contains("slot 0:", ex.Message, StringComparison.Ordinal);
        Assert.Contains("slot 1:", ex.Message, StringComparison.Ordinal);
        Assert.Contains($"pid={holder0.Pid}", ex.Message, StringComparison.Ordinal);
        Assert.Contains($"pid={holder1.Pid}", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GpuSlotLock_CoordLockTimeout_FailsClosedWithCoordinatorPath()
    {
        var slotDir = Path.Combine(_tempRoot, "gpu-coord-timeout");
        var oraclePath = Path.Combine(_tempRoot, "oracle.lock");
        SetEnv("PAL_GPU_SLOT_LOCK_DIR", slotDir);
        SetEnv("PAL_ORACLE_LOCK_PATH", oraclePath);
        SetEnv("PAL_GPU_CONCURRENCY_LIMIT", "2");
        SetEnv("PAL_GPU_SLOT_LOCK_HELD_PATH", null);
        SetEnv("PAL_GPU_SLOT_LOCK_TOKEN", null);

        var coordPath = Path.Combine(slotDir, "godot-pal-gpu-pool.coord.lock");
        using var coordHolder = CrossProcessLockHolder.Start(coordPath, writeSidecar: false);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            PalLockManager.AcquireGpuSlotLock(_tempRoot, "e2e-timeout", coordTimeout: TimeSpan.FromMilliseconds(120)));

        Assert.Contains("Timed out waiting for GPU/Oracle lock pool coordinator", ex.Message, StringComparison.Ordinal);
        Assert.Contains(coordPath, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReferenceOracleAndGpuSlot_AreMutuallyExclusiveCrossProcess()
    {
        var slotDir = Path.Combine(_tempRoot, "gpu-oracle-mutex");
        var oraclePath = Path.Combine(_tempRoot, "oracle-mutex.lock");
        SetEnv("PAL_GPU_SLOT_LOCK_DIR", slotDir);
        SetEnv("PAL_ORACLE_LOCK_PATH", oraclePath);
        SetEnv("PAL_GPU_CONCURRENCY_LIMIT", "2");
        SetEnv("PAL_GPU_SLOT_LOCK_HELD_PATH", null);
        SetEnv("PAL_GPU_SLOT_LOCK_TOKEN", null);
        SetEnv("PAL_ORACLE_LOCK_HELD_PATH", null);
        SetEnv("PAL_ORACLE_LOCK_TOKEN", null);

        // 1. Oracle held cross-process -> GPU slot fails closed
        using (var oracleHolder = CrossProcessLockHolder.Start(oraclePath, ownerLabel: "oracle-runner", worktree: "wt-oracle"))
        {
            var gpuEx = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireGpuSlotLock(_tempRoot, "e2e-blocked"));
            Assert.Contains("Reference Oracle exclusive mutex is currently held", gpuEx.Message, StringComparison.Ordinal);
            Assert.Contains($"pid={oracleHolder.Pid}", gpuEx.Message, StringComparison.Ordinal);

            // Second Oracle also fails closed
            var oracleEx = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireReferenceOracleLock(_tempRoot, "oracle-2"));
            Assert.Contains("Global Reference Oracle exclusive mutex is already held", oracleEx.Message, StringComparison.Ordinal);
            Assert.Contains($"pid={oracleHolder.Pid}", oracleEx.Message, StringComparison.Ordinal);
        }

        // 2. GPU slot held cross-process -> Oracle fails closed
        var slot0Path = PalLockManager.GetGpuSlotLockPath(0);
        using (var gpuHolder = CrossProcessLockHolder.Start(slot0Path, ownerLabel: "e2e-active", slot: 0, worktree: "wt-e2e"))
        {
            var oracleEx = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireReferenceOracleLock(_tempRoot, "oracle-blocked"));
            Assert.Contains("real GPU E2E slot(s) currently active", oracleEx.Message, StringComparison.Ordinal);
            Assert.Contains($"pid={gpuHolder.Pid}", oracleEx.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void GoldenWriteAndCacheWriteLocks_CrossProcessContention_FailClosedWithHolderInfo()
    {
        var goldenPath = Path.Combine(_tempRoot, "golden.lock");
        var cachePath = Path.Combine(_tempRoot, "cache.lock");
        SetEnv("PAL_GOLDEN_WRITE_LOCK_PATH", goldenPath);
        SetEnv("PAL_CACHE_WRITE_LOCK_PATH", cachePath);
        SetEnv("PAL_GOLDEN_WRITE_LOCK_HELD_PATH", null);
        SetEnv("PAL_GOLDEN_WRITE_LOCK_TOKEN", null);
        SetEnv("PAL_CACHE_WRITE_LOCK_HELD_PATH", null);
        SetEnv("PAL_CACHE_WRITE_LOCK_TOKEN", null);

        using (var goldenHolder = CrossProcessLockHolder.Start(goldenPath, ownerLabel: "golden-updater", worktree: "wt-g"))
        {
            var ex = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireGoldenWriteLock(_tempRoot, "golden-2"));
            Assert.Contains("Global golden frame write lock is already held", ex.Message, StringComparison.Ordinal);
            Assert.Contains($"pid={goldenHolder.Pid}", ex.Message, StringComparison.Ordinal);
            Assert.Contains("owner=golden-updater", ex.Message, StringComparison.Ordinal);
        }

        using (var cacheHolder = CrossProcessLockHolder.Start(cachePath, ownerLabel: "cache-writer"))
        {
            var ex = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireCacheWriteLock("cache-2"));
            Assert.Contains("Global shared cache write lock is already held", ex.Message, StringComparison.Ordinal);
            Assert.Contains($"pid={cacheHolder.Pid}", ex.Message, StringComparison.Ordinal);
            Assert.Contains("owner=cache-writer", ex.Message, StringComparison.Ordinal);
        }
    }
}
