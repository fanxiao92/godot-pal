using System.Text;

namespace Pal.Build.Tests.Fixtures;

public sealed class FakeRepoFixture : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly FixtureDirectory? _linkedFixture;

    public FakeRepoFixture(bool createMinimalRepo = true) : this(createMinimalRepo, null) { }

    internal static FakeRepoFixture CreateWithLinks()
    {
        var directory = new FixtureDirectory();
        try
        {
            return new FakeRepoFixture(true, directory);
        }
        catch
        {
            directory.Dispose();
            throw;
        }
    }

    private FakeRepoFixture(bool createMinimalRepo, FixtureDirectory? linkedFixture)
    {
        _linkedFixture = linkedFixture;
        RootDir = linkedFixture?.Root ?? Path.Combine(Path.GetTempPath(), $"pal-cli-test-{Guid.NewGuid():N}");
        RepoDir = Path.Combine(RootDir, "repo");
        BinDir = Path.Combine(RootDir, "bin");
        CallsLogPath = Path.Combine(RootDir, "calls.log");

        Directory.CreateDirectory(RepoDir);
        Directory.CreateDirectory(BinDir);

        if (createMinimalRepo)
        {
            WriteFile(Path.Combine(RepoDir, "GodotPal.sln"), "Microsoft Visual Studio Solution File, Format Version 12.00\n");
            Directory.CreateDirectory(Path.Combine(RepoDir, "tests", "Pal.Game.Tests"));
            WriteFile(Path.Combine(RepoDir, "tests", "Pal.Game.Tests", "Pal.Game.Tests.csproj"), "<Project />\n");

            var realRepoRoot = PalCliProcessRunner.FindRepositoryRoot();
            var realLintTargets = Path.Combine(realRepoRoot, "tools", "Pal.Build", "Lint.targets");
            if (File.Exists(realLintTargets))
            {
                var destLintTargets = Path.Combine(RepoDir, "tools", "Pal.Build", "Lint.targets");
                Directory.CreateDirectory(Path.GetDirectoryName(destLintTargets)!);
                File.Copy(realLintTargets, destLintTargets, overwrite: true);
            }
        }
    }

    public string RootDir { get; }

    public string RepoDir { get; }

    public string BinDir { get; }

    public string CallsLogPath { get; }

    public string CreateArtifactDir(string name = "out")
    {
        var dir = Path.Combine(RootDir, "artifacts", name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public Dictionary<string, string?> CreateIsolatedEnv(
        bool disableEnvLocal = true,
        bool prependFakeBinToPath = true,
        IReadOnlyDictionary<string, string?>? extra = null)
    {
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["PAL_RAW_DATA_DIR"] = null,
            ["PAL_REFERENCE_RUNNER_DIR"] = null,
            ["PAL_CACHE_DIR"] = null,
            ["PAL_ASSETS_PACK_DIR"] = null,
            ["PAL_NO_ENV_LOCAL"] = disableEnvLocal ? "1" : null,
            ["PAL_TEST_CALLS_LOG"] = CallsLogPath,
        };

        if (prependFakeBinToPath)
        {
            var currentPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            env["PATH"] = BinDir + Path.PathSeparator + currentPath;
        }

        if (extra is not null)
        {
            foreach (var (k, v) in extra)
            {
                env[k] = v;
            }
        }

        return env;
    }

    public void WriteFakeDotnet(int exitCode = 0, string[]? dumpEnvVars = null)
    {
        var winLines = new List<string>
        {
            "@echo off",
            "setlocal",
            ">> \"%PAL_TEST_CALLS_LOG%\" echo dotnet %*",
        };
        if (dumpEnvVars is not null)
        {
            foreach (var name in dumpEnvVars)
            {
                winLines.Add($">> \"%PAL_TEST_CALLS_LOG%\" echo ENV:{name}=%{name}%");
            }
        }
        winLines.Add($"exit /b {exitCode}");

        var unixLines = new List<string>
        {
            "#!/bin/sh",
            "printf 'dotnet %s\\n' \"$*\" >> \"$PAL_TEST_CALLS_LOG\"",
        };
        if (dumpEnvVars is not null)
        {
            foreach (var name in dumpEnvVars)
            {
                unixLines.Add($"printf 'ENV:{name}=%s\\n' \"${{{name}:-}}\" >> \"$PAL_TEST_CALLS_LOG\"");
            }
        }
        unixLines.Add($"exit {exitCode}");

        WriteFakeExecutable("dotnet", string.Join("\r\n", winLines) + "\r\n", string.Join("\n", unixLines) + "\n");
    }

    public void WriteFakeExecutable(string name, string windowsCmdContent, string unixShellContent)
    {
        if (OperatingSystem.IsWindows())
        {
            WriteFile(Path.Combine(BinDir, $"{name}.cmd"), windowsCmdContent);
        }
        else
        {
            WriteUnixShellScript(Path.Combine(BinDir, name), unixShellContent);
        }
    }

    public static void WriteUnixShellScript(string path, string content)
    {
        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal);
        WriteFile(path, normalized);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    public IReadOnlyList<string> ReadCalls()
    {
        if (!File.Exists(CallsLogPath))
        {
            return Array.Empty<string>();
        }

        return File.ReadAllLines(CallsLogPath, Utf8NoBom);
    }

    public static FakeRepoFixture CreateFakeLedgerRepo(string fakeLedgerContent = "# Fake Ledger")
    {
        var fixture = new FakeRepoFixture(createMinimalRepo: true);
        WriteFile(
            Path.Combine(fixture.RepoDir, "tools", "Pal.Extract", "Pal.Extract.csproj"),
            "<Project />\n");

        var winScript = string.Join(
            "\r\n",
            "@echo off",
            "setlocal enabledelayedexpansion",
            "set OUT_FILE=",
            ":loop",
            "if \"%~1\"==\"\" goto done",
            "if \"%~1\"==\"--output\" (",
            "  set OUT_FILE=%~2",
            "  shift",
            "  shift",
            "  goto loop",
            ")",
            "shift",
            "goto loop",
            ":done",
            "if not \"%OUT_FILE%\"==\"\" (",
            $"  > \"%OUT_FILE%\" echo {fakeLedgerContent}",
            ")",
            "exit /b 0") + "\r\n";

        var unixScript = string.Join(
            "\n",
            "#!/bin/sh",
            "OUT_FILE=\"\"",
            "while [ $# -gt 0 ]; do",
            "  if [ \"$1\" = \"--output\" ]; then",
            "    OUT_FILE=\"$2\"",
            "    shift 2",
            "    continue",
            "  fi",
            "  shift",
            "done",
            "if [ -n \"$OUT_FILE\" ]; then",
            $"  printf '{fakeLedgerContent}\\n' > \"$OUT_FILE\"",
            "fi",
            "exit 0") + "\n";

        fixture.WriteFakeExecutable("dotnet", winScript, unixScript);
        return fixture;
    }

    public static void WriteFile(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(path, content, Utf8NoBom);
    }

    internal void CreateDirectoryLink(string link, string target)
    {
        if (_linkedFixture is null) throw new InvalidOperationException("Use CreateWithLinks for link tests.");
        _linkedFixture.CreateDirectoryLink(link, target);
    }

    public void Dispose()
    {
        if (_linkedFixture is not null)
        {
            _linkedFixture.Dispose();
            return;
        }

        try
        {
            if (Directory.Exists(RootDir))
            {
                Directory.Delete(RootDir, recursive: true);
            }
        }
        catch
        {
            // Best effort temp cleanup.
        }
    }
}
