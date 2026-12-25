using Microsoft.Extensions.Logging;
using Pal.Build.Core;
using Pal.Build.Tests.Fixtures;
using Pal.Core.Logging;
using Xunit;

namespace Pal.Build.Tests;

public sealed class CliLoggingHostTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "pal-cli-logging-tests-" + Guid.NewGuid().ToString("N"));

    public CliLoggingHostTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MissingConfig_UsesSilentInformationDefaults_WithoutAnsi()
    {
        var missingConfig = Path.Combine(_tempRoot, "appsettings.logger.json");
        var stderr = new StringWriter();
        var redactor = new LogPathRedactor(worktreeRoot: _tempRoot, caseInsensitive: OperatingSystem.IsWindows());

        using var host = CliLoggingHost.Create(
            stderr: stderr,
            configPath: missingConfig,
            pathRedactor: redactor,
            useStderrWriterSink: true);

        Assert.False(host.ConfigLoadFailed);
        Assert.Equal(string.Empty, stderr.ToString());

        var logger = host.LoggerFactory.CreateLogger<CliLoggingHostTests>();
        logger.LogDebug("debug-should-be-suppressed");
        logger.LogInformation("info-milestone {Step}", "unit-check");

        var output = stderr.ToString();
        Assert.DoesNotContain("debug-should-be-suppressed", output, StringComparison.Ordinal);
        Assert.Contains("info-milestone unit-check", output, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidConfigOverride_EnablesDebugLevel()
    {
        var configPath = Path.Combine(_tempRoot, "appsettings.logger.json");
        File.WriteAllText(configPath, """
            {
              "Serilog": {
                "MinimumLevel": "Debug"
              }
            }
            """);

        var stderr = new StringWriter();
        using var host = CliLoggingHost.Create(
            stderr: stderr,
            configPath: configPath,
            useStderrWriterSink: true);

        Assert.False(host.ConfigLoadFailed);
        var logger = host.LoggerFactory.CreateLogger<CliLoggingHostTests>();
        logger.LogDebug("debug-override-visible");

        Assert.Contains("debug-override-visible", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ValidConfigOverride_SupportsOptInFileSink()
    {
        var logFile = Path.Combine(_tempRoot, "opt-in.log");
        var configPath = Path.Combine(_tempRoot, "appsettings.logger.json");
        var escapedLogFile = logFile.Replace("\\", "\\\\");
        File.WriteAllText(configPath, $$"""
            {
              "Serilog": {
                "MinimumLevel": "Information",
                "WriteTo": [
                  {
                    "Name": "File",
                    "Args": {
                      "path": "{{escapedLogFile}}"
                    }
                  }
                ]
              }
            }
            """);

        var stderr = new StringWriter();
        using (var host = CliLoggingHost.Create(
            stderr: stderr,
            configPath: configPath,
            useStderrWriterSink: true))
        {
            Assert.False(host.ConfigLoadFailed);
            var logger = host.LoggerFactory.CreateLogger<CliLoggingHostTests>();
            logger.LogInformation("file-sink-message {Value}", 42);
        }

        Assert.True(File.Exists(logFile), "Opt-in Serilog.Sinks.File should write when configured.");
        var fileContent = File.ReadAllText(logFile);
        Assert.Contains("file-sink-message 42", fileContent, StringComparison.Ordinal);
    }

    [Fact]
    public void MalformedConfig_EmitsRedactedStderrWarning_AndFallsBackToDefaults()
    {
        var configPath = Path.Combine(_tempRoot, "appsettings.logger.json");
        File.WriteAllText(configPath, "{ invalid json !!!");

        var stderr = new StringWriter();
        var redactor = new LogPathRedactor(worktreeRoot: _tempRoot, caseInsensitive: OperatingSystem.IsWindows());

        using var host = CliLoggingHost.Create(
            stderr: stderr,
            configPath: configPath,
            pathRedactor: redactor,
            useStderrWriterSink: true);

        Assert.True(host.ConfigLoadFailed);
        var warningOutput = stderr.ToString();
        Assert.Contains("Warning", warningOutput, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<worktree>/appsettings.logger.json", warningOutput, StringComparison.Ordinal);
        Assert.DoesNotContain(_tempRoot, warningOutput, StringComparison.OrdinalIgnoreCase);

        var logger = host.LoggerFactory.CreateLogger<CliLoggingHostTests>();
        logger.LogInformation("fallback-still-works");
        Assert.Contains("fallback-still-works", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SubprocessCli_RoutesStructuredLogsStrictlyToStderr_KeepingStdoutClean()
    {
        var readyDir = Path.Combine(_tempRoot, "templates-ready", GodotToolchain.PinnedTemplateVersionDirName);
        Directory.CreateDirectory(readyDir);
        File.WriteAllText(Path.Combine(readyDir, "version.txt"), GodotToolchain.PinnedTemplateVersionDirName + "\n");
        File.WriteAllText(Path.Combine(readyDir, "windows_release_x86_64.exe"), "stub");
        File.WriteAllText(Path.Combine(readyDir, "windows_debug_x86_64.exe"), "stub");
        File.WriteAllText(Path.Combine(readyDir, "windows_release_x86_64_console.exe"), "stub");
        File.WriteAllText(Path.Combine(readyDir, "windows_debug_x86_64_console.exe"), "stub");

        var repoRoot = RepoRootResolver.Resolve(null);
        var outDir = Path.Combine(_tempRoot, "install-templates-artifacts");

        var result = await PalCliProcessRunner.RunCliAsync(
            ["godot", "install-templates", "--destination", readyDir, "--repo-root", repoRoot, "--out", outDir, "--json"],
            workingDirectory: repoRoot);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(Path.GetFullPath(readyDir), result.StdOut, StringComparison.Ordinal);
        Assert.Contains("PAL_SUMMARY_JSON=", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("INF]", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("already installed and complete", result.StdOut, StringComparison.Ordinal);

        Assert.Contains("INF]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("Godot export templates already installed and complete", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[", result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public void PathRedactor_RedactsHostRoots_AndPreservesGodotUris()
    {
        var redactor = new LogPathRedactor(
            worktreeRoot: @"C:\Users\dev\repos\godot-pal",
            externalAssetsRoot: @"D:\Private\Pal95",
            homeRoot: @"C:\Users\dev",
            caseInsensitive: true);

        Assert.Equal("<worktree>/tools/Pal.Build/Program.cs", redactor.Redact(@"C:\Users\dev\repos\godot-pal\tools\Pal.Build\Program.cs"));
        Assert.Equal("<external-assets>/DATA.MKF", redactor.Redact(@"D:\Private\Pal95\DATA.MKF"));
        Assert.Equal("<home>/AppData/Local/Godot", redactor.Redact(@"C:\Users\dev\AppData\Local\Godot"));
        Assert.Equal("user://appsettings.logger.json", redactor.Redact("user://appsettings.logger.json"));
        Assert.Equal("res://Assets/World/Map-1.tres", redactor.Redact("res://Assets/World/Map-1.tres"));
    }

    [Fact]
    public void StructuredLogOutput_RedactsEmbeddedHostPaths_AndPreservesGodotUris()
    {
        var missingConfig = Path.Combine(_tempRoot, "appsettings.logger.json");
        var stderr = new StringWriter();
        var redactor = new LogPathRedactor(
            worktreeRoot: @"C:\Users\dev\repos\godot-pal",
            externalAssetsRoot: @"D:\Private\Pal95",
            homeRoot: @"C:\Users\dev",
            caseInsensitive: true);

        using var host = CliLoggingHost.Create(
            stderr: stderr,
            configPath: missingConfig,
            pathRedactor: redactor,
            useStderrWriterSink: true);

        var logger = host.LoggerFactory.CreateLogger<CliLoggingHostTests>();
        logger.LogInformation(
            "Args=--repo {Repo} --pack {Pack} --home {Home} --uri {Uri}",
            @"C:\Users\dev\repos\godot-pal\tools\Pal.Build",
            @"D:\Private\Pal95\pal-assets.pck",
            @"C:\Users\dev\AppData\Local\Godot",
            "user://appsettings.logger.json");

        var output = stderr.ToString();
        Assert.Contains("<worktree>/tools/Pal.Build", output, StringComparison.Ordinal);
        Assert.Contains("<external-assets>/pal-assets.pck", output, StringComparison.Ordinal);
        Assert.Contains("<home>/AppData/Local/Godot", output, StringComparison.Ordinal);
        Assert.Contains("user://appsettings.logger.json", output, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\Users\dev", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"D:\Private\Pal95", output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryDiscoverWorktreeRoot_FindsGitWorktreeMarkerFile()
    {
        var fakeWorktree = Path.Combine(_tempRoot, "fake-wt");
        var nestedDir = Path.Combine(fakeWorktree, "src", "Pal.Core");
        Directory.CreateDirectory(nestedDir);
        File.WriteAllText(Path.Combine(fakeWorktree, ".git"), "gitdir: /fake/worktree\n");

        var discovered = LogPathRedactor.TryDiscoverWorktreeRoot(nestedDir);
        Assert.Equal(Path.GetFullPath(fakeWorktree), discovered);
    }
}
