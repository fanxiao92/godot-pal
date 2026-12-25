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

    public PalLockManagerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"pal-lock-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    // Never carry process-wide environment changes across a child-process await.
    private sealed class LockEnvironment : IDisposable
    {
        private readonly Dictionary<string, string?> _saved = new(StringComparer.Ordinal);

        public LockEnvironment(params (string Name, string? Value)[] variables)
        {
            foreach (var (name, value) in variables) Set(name, value);
        }

        public void Set(string name, string? value)
        {
            _saved.TryAdd(name, Environment.GetEnvironmentVariable(name));
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose()
        {
            foreach (var (name, value) in _saved) Environment.SetEnvironmentVariable(name, value);
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best effort temp cleanup.
        }
    }

    [Fact]
    public async Task EngineLock_CrossProcessContention_FailsClosedWithSidecarDiagnostics()
    {
        var lockPath = Path.Combine(_tempRoot, "engine.lock");
        LockEnvironment Configure() => new(
            ("PAL_ENGINE_LOCK_PATH", lockPath),
            ("PAL_WORKTREE_LOCK_HELD_PATH", null),
            ("PAL_WORKTREE_LOCK_TOKEN", null));

        var holder = new CrossProcessLockHolder(
            lockPath,
            ownerLabel: "other-worktree-op",
            worktreeKey: "0123456789abcdef");
        await holder.RunAsync(() =>
        {
            using var env = Configure();
            var ex = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireEngineLock(_tempRoot, "test-engine"));

            Assert.Contains("Worktree engine serial lock is already held", ex.Message, StringComparison.Ordinal);
            Assert.Contains($"pid={holder.Pid}", ex.Message, StringComparison.Ordinal);
            Assert.Contains("owner=other-worktree-op", ex.Message, StringComparison.Ordinal);
            Assert.Contains("worktreeKey=0123456789abcdef", ex.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void EngineLock_SameProcessReentryAndSidecarLifecycle_WorksAndRejectsDifferentPath()
    {
        var lockPathA = Path.Combine(_tempRoot, "engine-a.lock");
        var lockPathB = Path.Combine(_tempRoot, "engine-b.lock");
        using var env = new LockEnvironment(
            ("PAL_ENGINE_LOCK_PATH", lockPathA),
            ("PAL_WORKTREE_LOCK_HELD_PATH", null),
            ("PAL_WORKTREE_LOCK_TOKEN", null));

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
            env.Set("PAL_ENGINE_LOCK_PATH", lockPathB);
            var diffEx = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireEngineLock(_tempRoot, "different-path"));
            Assert.Contains("different lock path", diffEx.Message, StringComparison.OrdinalIgnoreCase);

            env.Set("PAL_ENGINE_LOCK_PATH", lockPathA);
        }

        Assert.False(File.Exists(lockPathA + ".owner.json"));
        Assert.Null(Environment.GetEnvironmentVariable("PAL_WORKTREE_LOCK_HELD_PATH"));
        Assert.Null(Environment.GetEnvironmentVariable("PAL_WORKTREE_LOCK_TOKEN"));
    }

    [Fact]
    public async Task EngineLock_InheritedTokenReentry_SucceedsForValidTokenAndRejectsForgedToken()
    {
        var lockPath = Path.Combine(_tempRoot, "engine-inherit.lock");
        LockEnvironment Configure() => new(
            ("PAL_ENGINE_LOCK_PATH", lockPath));

        var holder = new CrossProcessLockHolder(lockPath, ownerLabel: "parent-pal", worktreeKey: "abcdef0123456789");
        await holder.RunAsync(() =>
        {
            using var env = Configure();
            // Forged token must fail-closed
            env.Set("PAL_WORKTREE_LOCK_HELD_PATH", lockPath);
            env.Set("PAL_WORKTREE_LOCK_TOKEN", "forged-token-0000");
            var forgedEx = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireEngineLock(_tempRoot, "child-pal"));
            Assert.Contains("already held", forgedEx.Message, StringComparison.OrdinalIgnoreCase);

            // Matching token succeeds and does NOT delete parent's sidecar on dispose
            env.Set("PAL_WORKTREE_LOCK_TOKEN", holder.Token);
            using (var inherited = PalLockManager.AcquireEngineLock(_tempRoot, "child-pal"))
            {
                Assert.True(File.Exists(lockPath + ".owner.json"));
            }

            Assert.True(File.Exists(lockPath + ".owner.json"));
        });
    }

    [Fact]
    public async Task EngineLock_DistinctWorktrees_DoNotBlockEachOther()
    {
        var wt1 = Path.Combine(_tempRoot, "wt-1");
        var wt2 = Path.Combine(_tempRoot, "wt-2");
        Directory.CreateDirectory(wt1);
        Directory.CreateDirectory(wt2);

        LockEnvironment Configure() => new(
            ("PAL_ENGINE_LOCK_PATH", null),
            ("PAL_WORKTREE_LOCK_HELD_PATH", null),
            ("PAL_WORKTREE_LOCK_TOKEN", null));

        string path1, path2;
        using (Configure())
        {
            path1 = PalLockManager.GetEngineLockPath(wt1);
            path2 = PalLockManager.GetEngineLockPath(wt2);
        }
        Assert.NotEqual(path1, path2);

        await new CrossProcessLockHolder(path1, ownerLabel: "wt1-owner").RunAsync(() =>
        {
            using var env = Configure();
            using var lease2 = PalLockManager.AcquireEngineLock(wt2, "wt2-owner");
            Assert.True(File.Exists(path2 + ".owner.json"));
        });
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-2")]
    [InlineData("1025")]
    [InlineData("abc")]
    public void GpuConcurrencyLimit_InvalidValues_FailClosed(string rawValue)
    {
        using var env = new LockEnvironment(
            ("PAL_GPU_CONCURRENCY_LIMIT", rawValue));

        var ex = Assert.Throws<InvalidOperationException>(() => PalLockManager.GetGpuConcurrencyLimit());
        Assert.Contains("PAL_GPU_CONCURRENCY_LIMIT", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GpuSlotLock_SlotPoolContentionAndFallbackSlot_WorksCrossProcess()
    {
        var slotDir = Path.Combine(_tempRoot, "gpu-slots");
        var oraclePath = Path.Combine(_tempRoot, "oracle.lock");
        LockEnvironment Configure() => new(
            ("PAL_GPU_SLOT_LOCK_DIR", slotDir),
            ("PAL_ORACLE_LOCK_PATH", oraclePath),
            ("PAL_GPU_CONCURRENCY_LIMIT", "2"),
            ("PAL_GPU_SLOT_LOCK_HELD_PATH", null),
            ("PAL_GPU_SLOT_LOCK_TOKEN", null));

        string slot0Path, slot1Path;
        using (Configure())
        {
            slot0Path = PalLockManager.GetGpuSlotLockPath(0);
            slot1Path = PalLockManager.GetGpuSlotLockPath(1);
        }

        var holder0 = new CrossProcessLockHolder(slot0Path, ownerLabel: "e2e-wt1", slot: 0, worktree: "wt-1");
        await holder0.RunAsync(async () =>
        {
            // Slot 0 occupied -> acquires slot 1
            using (Configure())
            using (var lease1 = PalLockManager.AcquireGpuSlotLock(_tempRoot, "e2e-wt2"))
            {
                Assert.True(File.Exists(slot1Path + ".owner.json"));
                using var doc = JsonDocument.Parse(File.ReadAllText(slot1Path + ".owner.json"));
                Assert.Equal(1, doc.RootElement.GetProperty("slot").GetInt32());
            }

            // Now occupy both slots cross-process -> 3rd acquire fails closed listing both slots
            var holder1 = new CrossProcessLockHolder(slot1Path, ownerLabel: "e2e-wt2", slot: 1, worktree: "wt-2");
            await holder1.RunAsync(() =>
            {
                using var env = Configure();
                var ex = Assert.Throws<InvalidOperationException>(() =>
                    PalLockManager.AcquireGpuSlotLock(_tempRoot, "e2e-wt3"));

                Assert.Contains("All GPU concurrency slots are occupied (2/2, PAL_GPU_CONCURRENCY_LIMIT=2)", ex.Message, StringComparison.Ordinal);
                Assert.Contains("slot 0:", ex.Message, StringComparison.Ordinal);
                Assert.Contains("slot 1:", ex.Message, StringComparison.Ordinal);
                Assert.Contains($"pid={holder0.Pid}", ex.Message, StringComparison.Ordinal);
                Assert.Contains($"pid={holder1.Pid}", ex.Message, StringComparison.Ordinal);
            });
        });
    }

    [Fact]
    public async Task GpuSlotLock_CoordLockTimeout_FailsClosedWithCoordinatorPath()
    {
        var slotDir = Path.Combine(_tempRoot, "gpu-coord-timeout");
        var oraclePath = Path.Combine(_tempRoot, "oracle.lock");
        LockEnvironment Configure() => new(
            ("PAL_GPU_SLOT_LOCK_DIR", slotDir),
            ("PAL_ORACLE_LOCK_PATH", oraclePath),
            ("PAL_GPU_CONCURRENCY_LIMIT", "2"),
            ("PAL_GPU_SLOT_LOCK_HELD_PATH", null),
            ("PAL_GPU_SLOT_LOCK_TOKEN", null));

        var coordPath = Path.Combine(slotDir, "godot-pal-gpu-pool.coord.lock");
        await new CrossProcessLockHolder(coordPath, writeSidecar: false).RunAsync(() =>
        {
            using var env = Configure();
            var ex = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireGpuSlotLock(_tempRoot, "e2e-timeout", coordTimeout: TimeSpan.FromMilliseconds(120)));

            Assert.Contains("Timed out waiting for GPU/Oracle lock pool coordinator", ex.Message, StringComparison.Ordinal);
            Assert.Contains(coordPath, ex.Message, StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireGpuSlotLock(_tempRoot, "nonblocking", coordTimeout: TimeSpan.Zero));
            Assert.False(File.Exists(PalLockManager.GetGpuSlotLockPath(0) + ".owner.json"));
        });

        using (Configure())
        using (var lease = PalLockManager.AcquireGpuSlotLock(_tempRoot, "released", coordTimeout: TimeSpan.Zero))
        {
            Assert.True(File.Exists(PalLockManager.GetGpuSlotLockPath(0) + ".owner.json"));
        }
    }

    [Fact]
    public async Task ReferenceOracleAndGpuSlot_AreMutuallyExclusiveCrossProcess()
    {
        var slotDir = Path.Combine(_tempRoot, "gpu-oracle-mutex");
        var oraclePath = Path.Combine(_tempRoot, "oracle-mutex.lock");
        LockEnvironment Configure() => new(
            ("PAL_GPU_SLOT_LOCK_DIR", slotDir),
            ("PAL_ORACLE_LOCK_PATH", oraclePath),
            ("PAL_GPU_CONCURRENCY_LIMIT", "2"),
            ("PAL_GPU_SLOT_LOCK_HELD_PATH", null),
            ("PAL_GPU_SLOT_LOCK_TOKEN", null),
            ("PAL_ORACLE_LOCK_HELD_PATH", null),
            ("PAL_ORACLE_LOCK_TOKEN", null));

        // 1. Oracle held cross-process -> GPU slot fails closed
        var oracleHolder = new CrossProcessLockHolder(oraclePath, ownerLabel: "oracle-runner", worktree: "wt-oracle");
        await oracleHolder.RunAsync(() =>
        {
            using var env = Configure();
            var gpuEx = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireGpuSlotLock(_tempRoot, "e2e-blocked"));
            Assert.Contains("Reference Oracle exclusive mutex is currently held", gpuEx.Message, StringComparison.Ordinal);
            Assert.Contains($"pid={oracleHolder.Pid}", gpuEx.Message, StringComparison.Ordinal);

            // Second Oracle also fails closed
            var oracleEx = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireReferenceOracleLock(_tempRoot, "oracle-2"));
            Assert.Contains("Global Reference Oracle exclusive mutex is already held", oracleEx.Message, StringComparison.Ordinal);
            Assert.Contains($"pid={oracleHolder.Pid}", oracleEx.Message, StringComparison.Ordinal);
        });

        // 2. GPU slot held cross-process -> Oracle fails closed
        string slot0Path;
        using (Configure()) slot0Path = PalLockManager.GetGpuSlotLockPath(0);
        var gpuHolder = new CrossProcessLockHolder(slot0Path, ownerLabel: "e2e-active", slot: 0, worktree: "wt-e2e");
        await gpuHolder.RunAsync(() =>
        {
            using var env = Configure();
            var oracleEx = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireReferenceOracleLock(_tempRoot, "oracle-blocked"));
            Assert.Contains("real GPU E2E slot(s) currently active", oracleEx.Message, StringComparison.Ordinal);
            Assert.Contains($"pid={gpuHolder.Pid}", oracleEx.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task GoldenWriteAndCacheWriteLocks_CrossProcessContention_FailClosedWithHolderInfo()
    {
        var goldenPath = Path.Combine(_tempRoot, "golden.lock");
        var cachePath = Path.Combine(_tempRoot, "cache.lock");
        LockEnvironment Configure() => new(
            ("PAL_GOLDEN_WRITE_LOCK_PATH", goldenPath),
            ("PAL_CACHE_WRITE_LOCK_PATH", cachePath),
            ("PAL_GOLDEN_WRITE_LOCK_HELD_PATH", null),
            ("PAL_GOLDEN_WRITE_LOCK_TOKEN", null),
            ("PAL_CACHE_WRITE_LOCK_HELD_PATH", null),
            ("PAL_CACHE_WRITE_LOCK_TOKEN", null));

        var goldenHolder = new CrossProcessLockHolder(goldenPath, ownerLabel: "golden-updater", worktree: "wt-g");
        await goldenHolder.RunAsync(() =>
        {
            using var env = Configure();
            var ex = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireGoldenWriteLock(_tempRoot, "golden-2"));
            Assert.Contains("Global golden frame write lock is already held", ex.Message, StringComparison.Ordinal);
            Assert.Contains($"pid={goldenHolder.Pid}", ex.Message, StringComparison.Ordinal);
            Assert.Contains("owner=golden-updater", ex.Message, StringComparison.Ordinal);
        });

        var cacheHolder = new CrossProcessLockHolder(cachePath, ownerLabel: "cache-writer");
        await cacheHolder.RunAsync(() =>
        {
            using var env = Configure();
            var ex = Assert.Throws<InvalidOperationException>(() =>
                PalLockManager.AcquireCacheWriteLock("cache-2"));
            Assert.Contains("Global shared cache write lock is already held", ex.Message, StringComparison.Ordinal);
            Assert.Contains($"pid={cacheHolder.Pid}", ex.Message, StringComparison.Ordinal);
            Assert.Contains("owner=cache-writer", ex.Message, StringComparison.Ordinal);
        });
    }
}
