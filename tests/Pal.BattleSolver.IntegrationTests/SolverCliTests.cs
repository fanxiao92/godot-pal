using System.Diagnostics;
using System.Text.Json;
using Pal.Core.Battle;
using Xunit;

namespace Pal.BattleSolver.Tests;

public sealed class SolverCliTests
{
    [Theory]
    [InlineData("missing")]
    [InlineData("missing-value")]
    [InlineData("next-flag")]
    [InlineData("goal")]
    [InlineData("node")]
    [InlineData("round")]
    [InlineData("overflow")]
    [InlineData("unknown")]
    [InlineData("json")]
    [InlineData("version")]
    [InlineData("data")]
    [InlineData("read")]
    [InlineData("write")]
    public async Task Invalid_cli_arguments_and_files_return_a_sanitized_invalid_input_report(string invalid)
    {
        using var fixture = new InputFiles();
        string[] arguments = invalid switch
        {
            "missing" => [], "missing-value" => ["--input"], "next-flag" => ["--input", "--goal", "win"],
            "goal" => ["--input", fixture.SetupPath, "--goal", "unknown"],
            "node" => ["--input", fixture.SetupPath, "--node-limit", "0"],
            "round" => ["--input", fixture.SetupPath, "--round-limit", "-1"],
            "overflow" => ["--input", fixture.SetupPath, "--beam-width", "99999999999999999999999"],
            "unknown" => ["--input", fixture.SetupPath, "--unrecognized", "1"],
            "read" => ["--input", Path.Combine(fixture.Root, "不存在 setup.json")],
            "write" => ["--input", fixture.SetupPath, "--out", fixture.Root],
            "data" => ["--input", fixture.SetupPath, "--data", fixture.SetupPath],
            _ => ["--input", fixture.SetupPath]
        };
        if (invalid == "json") File.WriteAllText(fixture.SetupPath, "{bad JSON");
        if (invalid == "version")
        {
            var setup = BattleSetupJson.Deserialize(File.ReadAllText(fixture.SetupPath));
            File.WriteAllText(fixture.SetupPath, BattleSetupJson.Serialize(setup with { DataVersion = fixture.Root }));
        }
        var process = await Run(fixture.Root, arguments);
        Assert.Equal(1, process.ExitCode);
        using var document = JsonDocument.Parse(process.Stdout);
        Assert.Equal("invalid_input", document.RootElement.GetProperty("conclusion").GetString());
        Assert.Contains("--", process.Stderr);
        Assert.DoesNotContain(fixture.Root, process.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fixture.Root, process.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(2, "found")]
    [InlineData(0, "not_found_within_scope")]
    public async Task Public_cli_solves_a_setup_and_writes_the_same_path_free_report(int rounds, string conclusion)
    {
        using var fixture = new InputFiles();
        string output = Path.Combine(fixture.Root, "报告 result.json");
        var process = await Run(fixture.Root, "--input", fixture.SetupPath, "--round-limit", rounds.ToString(), "--out", output);
        Assert.True(process.ExitCode == 0, "The public solver CLI must successfully solve a synthetic exported input.");
        Assert.Equal(process.Stdout.Trim(), File.ReadAllText(output).Trim());
        using var document = JsonDocument.Parse(process.Stdout);
        Assert.Equal(conclusion, document.RootElement.GetProperty("conclusion").GetString());
        Assert.DoesNotContain(fixture.Root, process.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:\\", process.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("无解", process.Stdout);
        if (conclusion == "found") Assert.True(document.RootElement.GetProperty("replay").GetProperty("passed").GetBoolean());
    }

    [Fact]
    public async Task Public_front_door_builds_the_solver_and_emits_the_same_json_report()
    {
        using var fixture = new InputFiles();
        string output = Path.Combine(fixture.Root, "前门 report.json");
        var process = await RunProcess(true, fixture.Root, "--input", fixture.SetupPath, "--out", output);
        Assert.Equal(0, process.ExitCode);
        using var document = JsonDocument.Parse(process.Stdout);
        Assert.Equal("found", document.RootElement.GetProperty("conclusion").GetString());
        Assert.True(document.RootElement.GetProperty("replay").GetProperty("passed").GetBoolean());
        Assert.Equal(process.Stdout.Trim(), File.ReadAllText(output).Trim());
        Assert.DoesNotContain(fixture.Root, process.Stdout, StringComparison.OrdinalIgnoreCase);
    }

    private static Task<(int ExitCode, string Stdout, string Stderr)> Run(string cwd, params string[] arguments) =>
        RunProcess(false, cwd, arguments);

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcess(bool frontDoor, string cwd, params string[] arguments)
    {
        string evidence = Path.Combine(ArtifactsDirectory(), "solver-cli-processes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(evidence);
        var start = new ProcessStartInfo(frontDoor ? "pwsh" : Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = cwd, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (frontDoor)
        {
            foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-File", Path.Combine(RepositoryDirectory(), "pal.ps1"), "solve-battle" })
                start.ArgumentList.Add(argument);
        }
        else start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "cli", "Pal.SolveBattle.dll"));
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        File.WriteAllText(Path.Combine(evidence, "command.json"), JsonSerializer.Serialize(new
        {
            executable = start.FileName, argv = start.ArgumentList.ToArray(), workingDirectory = cwd, timeoutSeconds = 15
        }));
        using var process = new Process { StartInfo = start };
        await using (var stdoutFile = File.Create(Path.Combine(evidence, "stdout.log")))
        await using (var stderrFile = File.Create(Path.Combine(evidence, "stderr.log")))
        {
            Task stdout = Task.CompletedTask, stderr = Task.CompletedTask;
            bool started = false;
            Exception? failure = null;
            try
            {
                if (!process.Start()) throw new InvalidOperationException("CLI did not start.");
                started = true;
                stdout = process.StandardOutput.BaseStream.CopyToAsync(stdoutFile);
                stderr = process.StandardError.BaseStream.CopyToAsync(stderrFile);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try { await process.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                    throw new TimeoutException("Solver CLI did not exit within 15 seconds.");
                }
                await Task.WhenAll(stdout, stderr);
            }
            catch (Exception error)
            {
                failure = error;
                throw;
            }
            finally
            {
                try
                {
                    if (started && !process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync();
                    }
                    await Task.WhenAll(stdout, stderr);
                }
                finally
                {
                    await stdoutFile.FlushAsync();
                    await stderrFile.FlushAsync();
                    File.WriteAllText(Path.Combine(evidence, "result.json"), JsonSerializer.Serialize(new
                    {
                        exitCode = started && process.HasExited ? (int?)process.ExitCode : null,
                        error = failure?.ToString()
                    }));
                }
            }
        }
        return (process.ExitCode, File.ReadAllText(Path.Combine(evidence, "stdout.log")),
            File.ReadAllText(Path.Combine(evidence, "stderr.log")));
    }

    private static string ArtifactsDirectory()
    {
        string? configured = Environment.GetEnvironmentVariable("PAL_ARTIFACTS_DIR");
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        return Path.Combine(RepositoryDirectory(), ".artifacts", "solver-cli-tests");
    }

    private static string RepositoryDirectory()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "pal.ps1")))
                return directory.FullName;
        throw new InvalidOperationException("Solver CLI process tests require the repository directory.");
    }

    private sealed class InputFiles : IDisposable
    {
        private readonly string fixturesRoot = Path.GetFullPath(Path.Combine(ArtifactsDirectory(), "solver-cli-fixtures"));
        internal string Root { get; }
        internal string SetupPath => Path.Combine(Root, "战斗 setup.json");
        internal InputFiles()
        {
            Root = Path.Combine(fixturesRoot, "求解器 process test " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            var (setup, data) = SolverBattleFixture.Create();
            File.WriteAllText(SetupPath, BattleSetupJson.Serialize(setup));
            File.WriteAllText(Path.Combine(Root, "data-" + data.DataVersion[7..] + ".json"), data.ExportJson());
        }
        public void Dispose()
        {
            string full = Path.GetFullPath(Root);
            if (!full.StartsWith(fixturesRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Fixture cleanup must remain inside its own artifacts directory.");
            Directory.Delete(full, recursive: true);
        }
    }
}
