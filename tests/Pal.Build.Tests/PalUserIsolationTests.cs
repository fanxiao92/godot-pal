using Pal.Build.Core;
using Xunit;

namespace Pal.Build.Tests;

[Collection("PalEnvSerial")]
public sealed class PalUserIsolationTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly Dictionary<string, string?> _savedEnv = new(StringComparer.Ordinal);

    public PalUserIsolationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"pal-iso-test-{Guid.NewGuid():N}");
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
        catch
        {
            // Best effort cleanup.
        }
    }

    [Fact]
    public void SelfContainedMode_DetectsScAndDotScMarkersAndFailsClosed()
    {
        var scDir1 = Path.Combine(_tempRoot, "godot-sc-1");
        var scDir2 = Path.Combine(_tempRoot, "godot-sc-2");
        var cleanDir = Path.Combine(_tempRoot, "godot-clean");
        Directory.CreateDirectory(scDir1);
        Directory.CreateDirectory(scDir2);
        Directory.CreateDirectory(cleanDir);

        var exe1 = Path.Combine(scDir1, "godot.exe");
        var exe2 = Path.Combine(scDir2, "godot.exe");
        var cleanExe = Path.Combine(cleanDir, "godot.exe");
        File.WriteAllText(exe1, "fake");
        File.WriteAllText(exe2, "fake");
        File.WriteAllText(cleanExe, "fake");
        File.WriteAllText(Path.Combine(scDir1, "_sc_"), string.Empty);
        File.WriteAllText(Path.Combine(scDir2, "._sc_"), string.Empty);

        Assert.False(PalUserIsolation.TestGodotSelfContainedMode(cleanExe));
        PalUserIsolation.AssertNotGodotSelfContainedMode(cleanExe);

        Assert.True(PalUserIsolation.TestGodotSelfContainedMode(exe1));
        var ex1 = Assert.Throws<InvalidOperationException>(() => PalUserIsolation.AssertNotGodotSelfContainedMode(exe1));
        Assert.Contains("self-contained", ex1.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("user://", ex1.Message, StringComparison.Ordinal);

        Assert.True(PalUserIsolation.TestGodotSelfContainedMode(exe2));
        var ex2 = Assert.Throws<InvalidOperationException>(() => PalUserIsolation.AssertNotGodotSelfContainedMode(exe2));
        Assert.Contains("self-contained", ex2.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("user://", ex2.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GetIsolatedUserEnv_PinsHostPathsBeforeRedirectingUserHomeDirs()
    {
        var repoRoot = Path.Combine(_tempRoot, "wt-a");
        var hostLocalAppData = Path.Combine(_tempRoot, "host-local");
        var hostRawDir = Path.Combine(_tempRoot, "host-raw");
        var fakeGodot = Path.Combine(_tempRoot, "godot-bin", "godot.exe");
        Directory.CreateDirectory(repoRoot);
        Directory.CreateDirectory(hostLocalAppData);
        Directory.CreateDirectory(hostRawDir);
        Directory.CreateDirectory(Path.GetDirectoryName(fakeGodot)!);
        File.WriteAllText(fakeGodot, "fake");

        SetEnv("PAL_CACHE_DIR", null);
        SetEnv("LOCALAPPDATA", hostLocalAppData);
        SetEnv("PAL_RAW_DATA_DIR", hostRawDir);
        SetEnv("GODOT_BIN", null);
        SetEnv("PAL_TEST_GODOT", null);

        var envMap = PalUserIsolation.GetIsolatedUserEnv(repoRoot, godotExe: fakeGodot);

        var expectedBase = Path.GetFullPath(Path.Combine(repoRoot, ".artifacts", "pal", "user-home"));
        Assert.Equal(Path.Combine(expectedBase, "appdata"), envMap["APPDATA"]);
        Assert.Equal(Path.Combine(expectedBase, "localappdata"), envMap["LOCALAPPDATA"]);
        Assert.Equal(Path.Combine(expectedBase, "xdg-data"), envMap["XDG_DATA_HOME"]);
        Assert.Equal(Path.Combine(expectedBase, "xdg-config"), envMap["XDG_CONFIG_HOME"]);
        Assert.Equal(Path.Combine(expectedBase, "xdg-cache"), envMap["XDG_CACHE_HOME"]);

        Assert.True(Directory.Exists(envMap["APPDATA"]));
        Assert.True(Directory.Exists(envMap["LOCALAPPDATA"]));
        Assert.True(Directory.Exists(envMap["XDG_DATA_HOME"]));
        Assert.True(Directory.Exists(envMap["XDG_CONFIG_HOME"]));
        Assert.True(Directory.Exists(envMap["XDG_CACHE_HOME"]));

        // Pinned before redirect
        Assert.Equal(Path.GetFullPath(hostRawDir), envMap["PAL_RAW_DATA_DIR"]);
        Assert.Equal(Path.GetFullPath(fakeGodot), envMap["GODOT_BIN"]);
        Assert.Equal(Path.GetFullPath(fakeGodot), envMap["PAL_TEST_GODOT"]);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(Path.GetFullPath(Path.Combine(hostLocalAppData, "godot-pal-cache")), envMap["PAL_CACHE_DIR"]);
        }
        else
        {
            Assert.Contains("godot-pal-cache", envMap["PAL_CACHE_DIR"], StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task GetIsolatedUserEnv_LinksHostExportTemplatesDirectory()
    {
        var repoRoot = Path.Combine(_tempRoot, "wt link");
        var hostTemplates = Path.Combine(_tempRoot, "host templates", "4.7.2.stable.mono");
        Directory.CreateDirectory(repoRoot);
        Directory.CreateDirectory(hostTemplates);
        File.WriteAllText(Path.Combine(hostTemplates, "version.txt"), "4.7.2.stable.mono\n");

        var envMap = await PalUserIsolation.GetIsolatedUserEnvWithTemplatesAsync(
            repoRoot, null, hostTemplates, CancellationToken.None);

        var expectedLink = OperatingSystem.IsWindows()
            ? Path.Combine(envMap["APPDATA"], "Godot", "export_templates", "4.7.2.stable.mono")
            : Path.Combine(envMap["XDG_DATA_HOME"], "godot", "export_templates", "4.7.2.stable.mono");

        Assert.True(Directory.Exists(expectedLink), $"Expected linked templates directory at {expectedLink}");
        Assert.Equal("4.7.2.stable.mono", File.ReadAllText(Path.Combine(expectedLink, "version.txt")).Trim());

        // Re-running is idempotent and updates link cleanly
        var envMap2 = await PalUserIsolation.GetIsolatedUserEnvWithTemplatesAsync(
            repoRoot, null, hostTemplates, CancellationToken.None);
        Assert.Equal(envMap["APPDATA"], envMap2["APPDATA"]);
        Assert.Equal("4.7.2.stable.mono", File.ReadAllText(Path.Combine(expectedLink, "version.txt")).Trim());
    }

    [Fact]
    public async Task SetDirectoryLinkAsync_RespectsCancellationAndReplacesOnlyTheLink()
    {
        var original = Directory.CreateDirectory(Path.Combine(_tempRoot, "original")).FullName;
        var replacement = Directory.CreateDirectory(Path.Combine(_tempRoot, "replacement")).FullName;
        var link = Path.Combine(_tempRoot, "link");
        File.WriteAllText(Path.Combine(original, "keep"), "unchanged");
        File.WriteAllText(Path.Combine(replacement, "new"), "replacement");
        await PalUserIsolation.SetDirectoryLinkAsync(link, original, CancellationToken.None);

        var canceled = new CancellationToken(canceled: true);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PalUserIsolation.SetDirectoryLinkAsync(link, replacement, canceled));
        Assert.Equal(canceled, error.CancellationToken);
        Assert.Equal("unchanged", File.ReadAllText(Path.Combine(link, "keep")));

        await PalUserIsolation.SetDirectoryLinkAsync(link, replacement, CancellationToken.None);
        Assert.Equal("replacement", File.ReadAllText(Path.Combine(link, "new")));
        await PalUserIsolation.SetDirectoryLinkAsync(original, replacement, CancellationToken.None);
        Assert.Null(new DirectoryInfo(original).LinkTarget);
        Assert.Equal("unchanged", File.ReadAllText(Path.Combine(original, "keep")));
    }

    [Fact]
    public void ScopedUserIsolation_AppliesAndRestoresEnvironmentVariables()
    {
        var repoRoot = Path.Combine(_tempRoot, "wt-scope");
        Directory.CreateDirectory(repoRoot);

        var originalAppData = Environment.GetEnvironmentVariable("APPDATA");
        SetEnv("APPDATA", Path.Combine(_tempRoot, "orig-appdata"));
        var beforeScope = Environment.GetEnvironmentVariable("APPDATA");

        using (var scope = PalUserIsolation.EnterScope(repoRoot))
        {
            Assert.Equal(scope.EnvironmentMap["APPDATA"], Environment.GetEnvironmentVariable("APPDATA"));
            Assert.NotEqual(beforeScope, Environment.GetEnvironmentVariable("APPDATA"));
        }

        Assert.Equal(beforeScope, Environment.GetEnvironmentVariable("APPDATA"));
        _ = originalAppData;
    }
}
