using System.Text.Json;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class OracleCommandTests
{
    [Fact]
    public async Task OracleStatus_MissingOrInRepoOrMissingDirRunner_FailsClosed()
    {
        using var fixture = new FakeRepoFixture();
        var lockEnv = CreateIsolatedLockEnv(fixture);

        // 1. Unset PAL_REFERENCE_RUNNER_DIR
        var unsetRes = await PalCliProcessRunner.RunInProcessAsync(
            ["oracle", "status", "--repo-root", fixture.RepoDir, "--out", fixture.CreateArtifactDir("unset")],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: lockEnv);
        Assert.Equal(1, unsetRes.ExitCode);
        Assert.Contains("PAL_REFERENCE_RUNNER_DIR", unsetRes.StdErr, StringComparison.Ordinal);

        // 2. In-repo reference/sdlpal
        var inRepoDir = Path.Combine(fixture.RepoDir, "reference", "sdlpal");
        Directory.CreateDirectory(inRepoDir);
        var inRepoEnv = new Dictionary<string, string?>(lockEnv, StringComparer.OrdinalIgnoreCase)
        {
            ["PAL_REFERENCE_RUNNER_DIR"] = inRepoDir,
        };
        var inRepoRes = await PalCliProcessRunner.RunInProcessAsync(
            ["oracle", "status", "--repo-root", fixture.RepoDir, "--out", fixture.CreateArtifactDir("in-repo")],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: inRepoEnv);
        Assert.Equal(1, inRepoRes.ExitCode);
        Assert.Contains("strictly OUTSIDE", inRepoRes.StdErr, StringComparison.Ordinal);

        // 3. Non-existent out-of-repo directory (private path omitted)
        var missingDir = Path.Combine(fixture.RootDir, "does-not-exist-oracle");
        var missingEnv = new Dictionary<string, string?>(lockEnv, StringComparer.OrdinalIgnoreCase)
        {
            ["PAL_REFERENCE_RUNNER_DIR"] = missingDir,
        };
        var missingRes = await PalCliProcessRunner.RunInProcessAsync(
            ["oracle", "status", "--repo-root", fixture.RepoDir, "--out", fixture.CreateArtifactDir("missing")],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: missingEnv);
        Assert.Equal(1, missingRes.ExitCode);
        Assert.Contains("does not exist", missingRes.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain(missingDir, missingRes.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OracleStatus_ValidOutOfRepoDir_ReportsSanitizedStatus_AndDetectsSdlpalBinary()
    {
        using var fixture = new FakeRepoFixture();
        var oracleDir = Path.Combine(fixture.RootDir, "external-oracle");
        Directory.CreateDirectory(oracleDir);
        FakeRepoFixture.WriteFile(Path.Combine(oracleDir, "sdlpal.exe"), "stub");

        var env = CreateIsolatedLockEnv(fixture, oracleDir);
        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["oracle", "status", "--repo-root", fixture.RepoDir, "--out", fixture.CreateArtifactDir("status-ok")],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("configured=true", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("outsideRepo=true", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("runnerBinaryDetected=true", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain(oracleDir, result.StdOut, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OracleStatus_EnforcesEngineAndReferenceOracleAndGpuSlotLocks()
    {
        using var fixture = new FakeRepoFixture();
        var oracleDir = Path.Combine(fixture.RootDir, "external-oracle");
        Directory.CreateDirectory(oracleDir);

        var engineLockPath = Path.Combine(fixture.RootDir, "locks", "engine.lock");
        var oracleLockPath = Path.Combine(fixture.RootDir, "locks", "oracle.lock");
        var gpuLockDir = Path.Combine(fixture.RootDir, "locks", "gpu");
        var env = fixture.CreateIsolatedEnv(
            prependFakeBinToPath: false,
            extra: new Dictionary<string, string?>
            {
                ["PAL_REFERENCE_RUNNER_DIR"] = oracleDir,
                ["PAL_ENGINE_LOCK_PATH"] = engineLockPath,
                ["PAL_ORACLE_LOCK_PATH"] = oracleLockPath,
                ["PAL_GPU_SLOT_LOCK_DIR"] = gpuLockDir,
            });

        // 1. Worktree engine lock held -> blocked
        await new CrossProcessLockHolder(engineLockPath, ownerLabel: "busy-engine").RunAsync(async () =>
        {
            var blocked = await PalCliProcessRunner.RunInProcessAsync(
                ["oracle", "status", "--repo-root", fixture.RepoDir, "--out", fixture.CreateArtifactDir("lock-engine")],
                workingDirectory: fixture.RepoDir,
                environmentOverrides: env);
            Assert.Equal(1, blocked.ExitCode);
            Assert.Contains("Worktree engine serial lock is already held", blocked.StdErr, StringComparison.Ordinal);
        });

        // 2. Global Reference Oracle mutex held -> blocked
        await new CrossProcessLockHolder(oracleLockPath, ownerLabel: "busy-oracle").RunAsync(async () =>
        {
            var blocked = await PalCliProcessRunner.RunInProcessAsync(
                ["oracle", "status", "--repo-root", fixture.RepoDir, "--out", fixture.CreateArtifactDir("lock-oracle")],
                workingDirectory: fixture.RepoDir,
                environmentOverrides: env);
            Assert.Equal(1, blocked.ExitCode);
            Assert.Contains("Global Reference Oracle exclusive mutex is already held", blocked.StdErr, StringComparison.Ordinal);
        });

        // 3. Active GPU E2E slot -> blocked (mutually exclusive with Reference Oracle)
        var gpuSlot0 = Path.Combine(gpuLockDir, "godot-pal-gpu-slot-0.lock");
        await new CrossProcessLockHolder(gpuSlot0, ownerLabel: "busy-gpu", slot: 0).RunAsync(async () =>
        {
            var blocked = await PalCliProcessRunner.RunInProcessAsync(
                ["oracle", "status", "--repo-root", fixture.RepoDir, "--out", fixture.CreateArtifactDir("lock-gpu")],
                workingDirectory: fixture.RepoDir,
                environmentOverrides: env);
            Assert.Equal(1, blocked.ExitCode);
            Assert.Contains("real GPU E2E slot(s) currently active", blocked.StdErr, StringComparison.Ordinal);
        });

        // 4. After release -> succeeds
        var afterRelease = await PalCliProcessRunner.RunInProcessAsync(
            ["oracle", "status", "--repo-root", fixture.RepoDir, "--out", fixture.CreateArtifactDir("lock-clear")],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);
        Assert.Equal(0, afterRelease.ExitCode);
        Assert.Contains("outsideRepo=true", afterRelease.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OracleSyncSave_ValidatesSlotNameAndCopiesRpgFile()
    {
        using var fixture = new FakeRepoFixture();
        var oracleDir = Path.Combine(fixture.RootDir, "external-oracle");
        Directory.CreateDirectory(oracleDir);
        var rpgSource = Path.Combine(fixture.RootDir, "anchor.rpg");
        FakeRepoFixture.WriteFile(rpgSource, "RPG-SAVE-BYTES");
        var env = CreateIsolatedLockEnv(fixture, oracleDir);

        // Invalid target slot name -> fail-closed
        var badSlot = await PalCliProcessRunner.RunInProcessAsync(
            [
                "oracle", "sync-save",
                "--repo-root", fixture.RepoDir,
                "--rpg-source", rpgSource,
                "--target-rpg-name", "9.rpg",
                "--out", fixture.CreateArtifactDir("sync-bad"),
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);
        Assert.Equal(1, badSlot.ExitCode);
        Assert.Contains("^[1-5]\\.rpg$", badSlot.StdErr, StringComparison.Ordinal);

        // Valid slot -> copies file
        var okSync = await PalCliProcessRunner.RunInProcessAsync(
            [
                "oracle", "sync-save",
                "--repo-root", fixture.RepoDir,
                "--rpg-source", rpgSource,
                "--target-rpg-name", "2.rpg",
                "--out", fixture.CreateArtifactDir("sync-ok"),
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);
        Assert.Equal(0, okSync.ExitCode);
        Assert.Contains("2.rpg", okSync.StdOut, StringComparison.Ordinal);
        Assert.Equal("RPG-SAVE-BYTES", File.ReadAllText(Path.Combine(oracleDir, "2.rpg")));
    }

    [Fact]
    public async Task OracleComposeReview_GeneratesSchemaV1Template_AndRejectsOutDirOutsideArtifacts()
    {
        using var fixture = new FakeRepoFixture();
        var oracleDir = Path.Combine(fixture.RootDir, "external-oracle");
        Directory.CreateDirectory(oracleDir);
        var env = CreateIsolatedLockEnv(fixture, oracleDir);

        var manifestPath = Path.Combine(fixture.RepoDir, ".artifacts", "bundle", "checkpoint-manifest.json");
        FakeRepoFixture.WriteFile(manifestPath, """
            {
              "CommitSha": "abc1234",
              "Checkpoints": [
                {
                  "CheckpointId": "S0/01-inn",
                  "SegmentName": "S0",
                  "FrameName": "01-inn.png",
                  "ScreenshotPath": ".artifacts/bundle/01-inn.png"
                }
              ]
            }
            """);

        // Out-dir outside .artifacts -> fail-closed
        var badOutDir = await PalCliProcessRunner.RunInProcessAsync(
            [
                "oracle", "compose-review",
                "--repo-root", fixture.RepoDir,
                "--bundle-manifest", manifestPath,
                "--out-dir", Path.Combine(fixture.RepoDir, "docs"),
                "--out", fixture.CreateArtifactDir("compose-bad-out"),
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);
        Assert.Equal(1, badOutDir.ExitCode);
        Assert.Contains(".artifacts", badOutDir.StdErr, StringComparison.Ordinal);

        // Default out-dir (.artifacts/oracle-review) -> writes l4-review-template.json
        var okCompose = await PalCliProcessRunner.RunInProcessAsync(
            [
                "oracle", "compose-review",
                "--repo-root", fixture.RepoDir,
                "--bundle-manifest", manifestPath,
                "--out", fixture.CreateArtifactDir("compose-ok"),
            ],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);
        Assert.Equal(0, okCompose.ExitCode);

        var templatePath = Path.Combine(fixture.RepoDir, ".artifacts", "oracle-review", "l4-review-template.json");
        Assert.True(File.Exists(templatePath), $"Expected template at {templatePath}");

        using var doc = JsonDocument.Parse(File.ReadAllText(templatePath));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(".artifacts/bundle/checkpoint-manifest.json", root.GetProperty("bundleManifest").GetString());
        Assert.Equal("abc1234", root.GetProperty("commitSha").GetString());
        Assert.Equal(1, root.GetProperty("anchorsChecked").GetArrayLength());
        Assert.Equal("S0/01-inn", root.GetProperty("anchorsChecked")[0].GetProperty("anchorId").GetString());
        Assert.True(root.GetProperty("summary").GetProperty("p0P1Zeroed").GetBoolean());
    }

    [Fact]
    public async Task OracleReviewContract_ValidatesAndRendersSanitizedMarkdown_AndRejectsPrivatePathsOrInvalidSeverity()
    {
        using var fixture = new FakeRepoFixture();
        var env = fixture.CreateIsolatedEnv(prependFakeBinToPath: false);

        var validPath = Path.Combine(fixture.RootDir, "valid-l4.json");
        FakeRepoFixture.WriteFile(validPath, """
            {
              "schemaVersion": 1,
              "bundleManifest": ".artifacts/pal/run/diagnostic-bundle/checkpoint-manifest.json",
              "commitSha": "abc1234",
              "reviewedAtUtc": "2026-12-03T00:00:00Z",
              "anchorsChecked": [
                { "anchorId": "S0/01-inn", "segment": "S0", "visual": "pass", "state": "pass", "audio": "pass", "verdict": "pass" }
              ],
              "findings": [
                { "id": "F-01", "checkpointId": "S1/02-town", "severity": "P2", "oracleArbitrated": true, "summary": "1px shadow alignment variance" }
              ],
              "summary": { "p0Count": 0, "p1Count": 0, "p2Count": 1, "exemptCount": 0, "p0P1Zeroed": true }
            }
            """);

        var validateOk = await PalCliProcessRunner.RunInProcessAsync(
            ["oracle", "validate-review", "--repo-root", fixture.RepoDir, "--report", validPath, "--out", fixture.CreateArtifactDir("val-ok")],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);
        Assert.Equal(0, validateOk.ExitCode);

        var renderOk = await PalCliProcessRunner.RunInProcessAsync(
            ["oracle", "render-review", "--repo-root", fixture.RepoDir, "--report", validPath, "--out", fixture.CreateArtifactDir("ren-ok")],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);
        Assert.Equal(0, renderOk.ExitCode);
        Assert.Contains("P0=0, P1=0, P2=1, Exempt=0", renderOk.StdOut, StringComparison.Ordinal);
        Assert.Contains("**P0/P1 Zeroed**: YES", renderOk.StdOut, StringComparison.Ordinal);
        Assert.Contains("| S0/01-inn | S0 | pass | pass | pass | pass |", renderOk.StdOut, StringComparison.Ordinal);
        Assert.Contains("| F-01 | S1/02-town | P2 | true | 1px shadow alignment variance |", renderOk.StdOut, StringComparison.Ordinal);

        var badPath = Path.Combine(fixture.RootDir, "bad-l4.json");
        FakeRepoFixture.WriteFile(badPath, """
            {
              "schemaVersion": 1,
              "bundleManifest": "C:\\Users\\secret\\manifest.json",
              "commitSha": "abc1234",
              "reviewedAtUtc": "2026-12-03T00:00:00Z",
              "anchorsChecked": [],
              "findings": [
                { "id": "F-99", "checkpointId": "S0/x", "severity": "CRITICAL", "oracleArbitrated": false, "summary": "bad" }
              ],
              "summary": { "p0Count": 0, "p1Count": 0, "p2Count": 0, "exemptCount": 0, "p0P1Zeroed": true }
            }
            """);

        var validateBad = await PalCliProcessRunner.RunInProcessAsync(
            ["oracle", "validate-review", "--repo-root", fixture.RepoDir, "--report", badPath, "--out", fixture.CreateArtifactDir("val-bad")],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);
        Assert.Equal(1, validateBad.ExitCode);
        Assert.Contains("private absolute user paths", validateBad.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CRITICAL", validateBad.StdErr, StringComparison.Ordinal);
    }

    private static Dictionary<string, string?> CreateIsolatedLockEnv(FakeRepoFixture fixture, string? oracleDir = null)
    {
        return fixture.CreateIsolatedEnv(
            prependFakeBinToPath: false,
            extra: new Dictionary<string, string?>
            {
                ["PAL_REFERENCE_RUNNER_DIR"] = oracleDir,
                ["PAL_ENGINE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "locks", "engine.lock"),
                ["PAL_ORACLE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "locks", "oracle.lock"),
                ["PAL_GPU_SLOT_LOCK_DIR"] = Path.Combine(fixture.RootDir, "locks", "gpu"),
            });
    }
}
