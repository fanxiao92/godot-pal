using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Pal.Build.Core;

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

    internal static Dictionary<string, string?> CreateGitEnvironment(string repoDir) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            // Git may use the fixture's own .git, but must not discover a checkout above it.
            ["GIT_CEILING_DIRECTORIES"] = Directory.GetParent(repoDir)!.FullName,
            ["GIT_DIR"] = null,
            ["GIT_WORK_TREE"] = null,
            ["GIT_COMMON_DIR"] = null,
            ["GIT_INDEX_FILE"] = null,
            ["GIT_OBJECT_DIRECTORY"] = null,
            ["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = null,
            ["GIT_SHALLOW_FILE"] = null,
            ["GIT_NAMESPACE"] = null,
        };

    public Dictionary<string, string?> CreateIsolatedEnv(
        bool disableEnvLocal = true,
        bool prependFakeBinToPath = true,
        IReadOnlyDictionary<string, string?>? extra = null)
    {
        var env = CreateGitEnvironment(RepoDir);
        env["PAL_RAW_DATA_DIR"] = null;
        env["PAL_REFERENCE_RUNNER_DIR"] = null;
        env["PAL_CACHE_DIR"] = null;
        env["PAL_ASSETS_PACK_DIR"] = null;
        env["PAL_NO_ENV_LOCAL"] = disableEnvLocal ? "1" : null;
        env["PAL_TEST_CALLS_LOG"] = CallsLogPath;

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

    public Dictionary<string, string?> CreateMainJobEnv(string job, string commit)
    {
        const string repository = "fixture/project";
        const string main = "refs/heads/main";
        var payload = Path.Combine(RootDir, "push.json");
        WriteFile(payload, JsonSerializer.Serialize(new { @ref = main, deleted = false, after = commit, repository = new { full_name = repository } }));
        return CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["GITHUB_ACTIONS"] = "true", ["GITHUB_EVENT_NAME"] = "push", ["GITHUB_EVENT_PATH"] = payload,
            ["GITHUB_REPOSITORY"] = repository, ["GITHUB_WORKSPACE"] = RepoDir, ["GITHUB_JOB"] = job,
            ["GITHUB_WORKFLOW_REF"] = $"{repository}/.github/workflows/ci.yml@{main}", ["GITHUB_REF"] = main,
            ["GITHUB_SHA"] = commit, ["GITHUB_WORKFLOW_SHA"] = commit, ["GITHUB_RUN_ID"] = "123", ["GITHUB_RUN_ATTEMPT"] = "2",
            ["GITHUB_OUTPUT"] = Path.Combine(RootDir, "job.outputs"), ["GITHUB_STEP_SUMMARY"] = Path.Combine(RootDir, "job.md"),
        });
    }

    public async Task InitGitRepoAndCommitAsync()
    {
        await RunGitAsync("init");
        await RunGitAsync("config", "user.email", "test@example.com");
        await RunGitAsync("config", "user.name", "Test User");
        await RunGitAsync("add", ".");
        await RunGitAsync("commit", "-m", "initial");

        async Task RunGitAsync(params string[] args)
        {
            var result = await PalCliProcessRunner.RunProcessAsync("git", args, RepoDir);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException($"Fixture git {args[0]} failed (exit {result.ExitCode}).");
            }
        }
    }

    public void WriteFakeDotnet(int exitCode = 0, string[]? dumpEnvVars = null, bool evaluateProjects = false)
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
        if (evaluateProjects)
        {
            winLines.Add("if not \"%~1\"==\"msbuild\" goto finish");
            winLines.Add("type \"%~dp0%~nx2.items.json\"");
            winLines.Add("exit /b %errorlevel%");
            winLines.Add(":finish");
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
        if (evaluateProjects)
            unixLines.Add("if [ \"$1\" = msbuild ]; then exec cat \"${0%/*}/${2##*/}.items.json\"; fi");
        unixLines.Add($"exit {exitCode}");

        WriteFakeExecutable("dotnet", string.Join("\r\n", winLines) + "\r\n", string.Join("\n", unixLines) + "\n");
    }

    // A null exit code hands control to the existing pipe/lease fixture after emitting both diagnostics.
    internal string WriteDiagnosticTool(string name, Dictionary<string, string?> env, string stdout, string stderr, int? exitCode)
    {
        env["PAL_TEST_STDOUT"] = stdout;
        env["PAL_TEST_STDERR"] = stderr;
        env["PAL_TEST_HOST"] = PalCliProcessRunner.GetRealDotnetPath();
        env["PAL_TEST_CLI"] = PalCliProcessRunner.CliDllPath;
        // Bypass the fake dotnet in the first PATH entry. Keep the shell as the direct child on both platforms.
        var winEnd = exitCode.HasValue ? $"exit /b {exitCode}" : "\"%PAL_TEST_HOST%\" \"%PAL_TEST_CLI%\" process-fixture --mode Live";
        var unixEnd = exitCode.HasValue ? $"exit {exitCode}" : "PATH=\"${PATH#*:}\" \"$PAL_TEST_HOST\" \"$PAL_TEST_CLI\" process-fixture --mode Live\nexit $?";
        var win = $"""
            @echo off
            if "%~1"=="--version" (
              echo {GodotToolchain.PinnedGodotVersion}
              exit /b 0
            )
            if "%~1"=="status" >> "%PAL_TEST_CALLS_LOG%" echo %*
            if "%~1"=="rev-parse" >> "%PAL_TEST_CALLS_LOG%" echo %*
            echo %PAL_TEST_STDOUT%
            >&2 echo %PAL_TEST_STDERR%
            {winEnd}
            """;
        var unix = $$"""
            #!/bin/sh
            if [ "$1" = --version ]; then echo {{GodotToolchain.PinnedGodotVersion}}; exit 0; fi
            if [ "$1" = status ] || [ "$1" = rev-parse ]; then printf '%s\n' "$*" >> "$PAL_TEST_CALLS_LOG"; fi
            printf '%s\n' "$PAL_TEST_STDOUT"
            printf '%s\n' "$PAL_TEST_STDERR" >&2
            {{unixEnd}}
            """;
        WriteFakeExecutable(name, win.Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n", unix + "\n");
        return Path.Combine(BinDir, OperatingSystem.IsWindows() ? name + ".cmd" : name);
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

    // Solution, Compile Include and map entries are checkout data, not permissions to read or write outside the fixture.
    internal static string CheckedInput(string root, string directory, string input, string extension)
    {
        var relative = input.Replace('\\', '/');
        if (Path.IsPathRooted(relative) || relative.IndexOfAny([':', '*', '?', '$', ';']) >= 0 ||
            !relative.EndsWith(extension, StringComparison.Ordinal) || relative.Split('/').Any(p => p.Equals(".git", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Invalid synthetic repository input.");
        var full = Path.GetFullPath(relative, directory);
        var parts = Path.GetRelativePath(root, full).Split(Path.DirectorySeparatorChar);
        if (parts.Length < 2 || parts[0] is not ("src" or "tools" or "tests"))
            throw new InvalidDataException("Synthetic input escapes the repository.");
        var current = root;
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            if (new FileInfo(current).LinkTarget != null) throw new InvalidDataException("Linked synthetic input.");
        }
        return full;
    }

    public async Task<string> InitializeVerificationRepositoryAsync()
    {
        var repo = PalCliProcessRunner.FindRepositoryRoot();
        // Keep the real graph and rule names. Only stage project metadata, synthetic inputs and evaluated item lists.
        var solution = File.ReadAllText(Path.Combine(repo, "GodotPal.sln"));
        WriteFile(Path.Combine(RepoDir, "GodotPal.sln"), solution);
        WriteFile(Path.Combine(RepoDir, ".editorconfig"), File.ReadAllText(Path.Combine(repo, ".editorconfig")));
        foreach (var symbols in new[] { "BannedSymbols.PureDotNet.txt", "BannedSymbols.TableData.txt", "BannedSymbols.Cli.txt", "BannedSymbols.Game.txt" })
        {
            var relSymbols = $"tools/Pal.Analyzers/{symbols}";
            WriteFile(Path.Combine(RepoDir, relSymbols.Replace('/', Path.DirectorySeparatorChar)), File.ReadAllText(Path.Combine(repo, relSymbols.Replace('/', Path.DirectorySeparatorChar))));
        }
        foreach (var line in solution.Split('\n').Where(line => line.StartsWith("Project(") && line.Contains(".csproj\"")))
        {
            var relative = line.Split('"')[5].Replace('\\', '/');
            var project = CheckedInput(RepoDir, RepoDir, relative, ".csproj");
            WriteFile(project, File.ReadAllText(CheckedInput(repo, repo, relative, ".csproj")));
            var xml = XDocument.Load(project);
            string[] Includes(string name) => xml.Descendants(name)
                .Where(n => n.Ancestors().All(a => a.Name.LocalName != "Target"))
                .Attributes("Include").Select(a => a.Value).Distinct().ToArray();
            var links = Includes("Compile");
            foreach (var link in links)
                WriteFile(CheckedInput(RepoDir, Path.GetDirectoryName(project)!, link, ".cs"), "class Fixture {}\n");
            var items = new
            {
                ProjectReference = Includes("ProjectReference").Select(path => new { Identity = path }),
                Compile = links.Select(path => new { Identity = path }),
            };
            WriteFile(Path.Combine(BinDir, Path.GetFileName(project) + ".items.json"), JsonSerializer.Serialize(new { Items = items }));
        }
        foreach (var project in new[] { "Pal.Core", "Pal.Gameplay.GAS", "Pal.Gameplay.Inventory", "Pal.Gameplay.TableData", "Pal.Extract", "Pal.BattleSolver" })
            WriteFile(Path.Combine(RepoDir, $"tests/{project}.UnitTests/Sample.cs"), "class Sample {}\n");
        WriteFile(Path.Combine(RepoDir, "tests/Pal.Rpg.Tests/Sample.cs"), "class Sample {}\n");
        var gasGodotSample = Path.Combine(RepoDir, "tests/Pal.Gameplay.GAS.GodotTests/Tests/SampleTests.cs");
        WriteFile(gasGodotSample, "namespace Pal.Gameplay.GAS.GodotTests;\npublic sealed class SampleTests {}\n");
        WriteFile(gasGodotSample + ".uid", "uid://gas-godot-sample\n");
        WriteFile(Path.Combine(RepoDir, "tests/Pal.Gameplay.GAS.GodotTests/gas-godot.runsettings"),
            File.ReadAllText(Path.Combine(repo, "tests/Pal.Gameplay.GAS.GodotTests/gas-godot.runsettings")));
        var map = File.ReadAllText(Path.Combine(repo, "tests/affected-map.json"));
        WriteFile(Path.Combine(RepoDir, "tests/affected-map.json"), map);
        using var doc = JsonDocument.Parse(map);
        var rules = doc.RootElement.GetProperty("rules").EnumerateArray();
        var inputs = rules.SelectMany(rule => rule.GetProperty("paths").EnumerateArray().Concat(
            rule.TryGetProperty("sharedInputs", out var shared) ? shared.EnumerateArray() : Enumerable.Empty<JsonElement>()));
        foreach (var input in inputs.Select(x => x.GetString()!).Distinct())
        {
            if (input.IndexOfAny(['*', '?']) >= 0 || !input.EndsWith(".cs") && !input.EndsWith(".tscn")) continue;
            var path = CheckedInput(RepoDir, RepoDir, input, Path.GetExtension(input));
            if (File.Exists(path)) continue;
            var suite = input.StartsWith("tests/Pal.Game.Tests/Tests/");
            WriteFile(path, suite ? $"namespace Pal.Game.Tests;\n[TestSuite][TestCategory(\"Smoke\")] public class {Path.GetFileNameWithoutExtension(path)} {{}}\n" : "\n");
            if (input.EndsWith(".cs") && (suite || input.StartsWith("src/Pal.Game/"))) WriteFile(path + ".uid", "uid://fixture\n");
        }
        // Supply the other public suite names without copying test bodies or deriving fixtures from the catalog under test.
        const string suites = "tests/Pal.Game.Tests/Tests";
        foreach (var area in new[] { "", "Mobile" })
        {
            var names = Directory.EnumerateFiles(Path.Combine(repo, suites, area), "*Tests.cs", SearchOption.TopDirectoryOnly)
                .Where(file => !File.Exists(Path.Combine(RepoDir, suites, area, Path.GetFileName(file))))
                .Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal);
            var scope = area.Length == 0 ? "Pal.Game.Tests" : "Pal.Game.Tests." + area;
            var path = Path.Combine(RepoDir, suites, area, "SyntheticSuites.cs");
            WriteFile(path, $"namespace {scope};\n" + string.Concat(names.Select(name =>
                $"[TestSuite][TestCategory(\"Smoke\")] public class {name} {{}}\n")));
            WriteFile(path + ".uid", "uid://synthetic" + area + "\n");
        }
        var tags = doc.RootElement.GetProperty("gameCategories").EnumerateArray().Select(c => $"[TestCategory(\"{c.GetString()}\")]");
        var tagged = Path.Combine(RepoDir, "tests/Pal.Game.Tests/Tests/RegisteredTests.cs");
        WriteFile(tagged, "namespace Pal.Game.Tests;\n[TestSuite]\n" + string.Join("\n", tags) + "\npublic class RegisteredTests {}\n");
        WriteFile(tagged + ".uid", "uid://registered\n");
        const string preset = "src/Pal.Game/export_presets.cfg";
        WriteFile(Path.Combine(RepoDir, preset), File.ReadAllText(Path.Combine(repo, preset)));
        WriteFakeExecutable("dotnet",
            "@echo off\r\nif not \"%~1\"==\"msbuild\" exit /b 1\r\ntype \"%~dp0%~nx2.items.json\"\r\n",
            "#!/bin/sh\n[ \"$1\" = msbuild ] || exit 1\ncat \"${0%/*}/${2##*/}.items.json\"\n");
        WriteFile(Path.Combine(RepoDir, "docs/README.md"), "[capabilities](generated/capabilities-ledger.md) [assets](generated/asset-consumption-ledger.md)\n");
        foreach (var ledger in new[] { "capabilities", "asset-consumption" })
            WriteFile(Path.Combine(RepoDir, $"docs/generated/{ledger}-ledger.md"), "# Ledger\n");
        WriteFile(Path.Combine(RepoDir, "tools/Luban/Luban.dll"), "fake-luban\n");
        WriteFile(Path.Combine(RepoDir, "tabledata/luban.conf"), "{}\n");
        WriteFile(Path.Combine(RepoDir, "tabledata/assets/cues/placeholder_hit.tres"), "[gd_resource type=\"Resource\" format=3]\n");
        WriteFile(Path.Combine(RepoDir, "tabledata/output/json/l10n_tbtext.json"), "[]\n");
        WriteFile(Path.Combine(RepoDir, "src/Pal.Gameplay.TableData/Generated/Tables.cs"), "\n");
        WriteFile(Path.Combine(RepoDir, "src/Pal.Gameplay.GAS/GrantSource.cs"), "\n");
        WriteFile(Path.Combine(RepoDir, "src/Pal.Gameplay.Inventory/ItemId.cs"), "\n");
        WriteFile(Path.Combine(RepoDir, "src/Pal.Rpg/Battle/TurnScheduling/TurnActionScheduler.cs"), "\n");

        async Task<string> GitAsync(params string[] args)
        {
            var result = await PalCliProcessRunner.RunProcessAsync("git", args, RepoDir);
            if (result.ExitCode != 0) throw new InvalidOperationException(result.StdErr);
            return result.StdOut.Trim();
        }
        await GitAsync("init", "-b", "main");
        await GitAsync("add", ".");
        await GitAsync("-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "-m", "base");
        return await GitAsync("rev-parse", "HEAD");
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

    internal Task CreateDirectoryLinkAsync(string link, string target)
    {
        if (_linkedFixture is null) throw new InvalidOperationException("Use CreateWithLinks for link tests.");
        return _linkedFixture.CreateDirectoryLinkAsync(link, target);
    }

    public void Dispose()
    {
        if (_linkedFixture is not null)
        {
            _linkedFixture.Dispose();
            return;
        }

        TestCleanupHelper.TryDeleteDirectory(RootDir);
    }
}
