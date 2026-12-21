using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Process")]
public class MainProcessTests
{
    [TestCase(Timeout = 25000)]
    public async Task CanonicalAssetPackStartsCleanlyInChildProcess()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        string outDir = Path.Combine(Path.GetTempPath(), "pal-main-proc-pck-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir);
        try
        {
            _ = fixture.BuildPckPair(outDir, "synthetic:main-process-test");
            var result = await RunMain("--assets-pck-dir", outDir);
            AssertThat(result.ExitCode).IsEqual(0);
            AssertThat(result.Text.Contains("PAL_WORLD_MANIFEST_LOADED:", StringComparison.Ordinal)).IsTrue();
            AssertThat(result.Text.Contains("PAL_GAME_READY:Core ready", StringComparison.Ordinal)).IsTrue();
            AssertThat(result.Text.Contains("ERROR:", StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            if (Directory.Exists(outDir)) Directory.Delete(outDir, recursive: true);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task MissingAssetPackDirFailsClosedWithExitCodeOne()
    {
        string missing = Path.Combine(Path.GetTempPath(), "pal-missing-pck-" + Guid.NewGuid().ToString("N"));
        var result = await RunMain("--assets-pck-dir", missing);
        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text.Contains("mode=pck-mount", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("<external-assets>", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("pal-missing-pck-", StringComparison.Ordinal)).IsFalse();
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(4095, Timeout = 20000)]
    [TestCase(4096, Timeout = 20000)]
    [TestCase(5000, Timeout = 20000)]
    public async Task LongMissingDirectoryIsRedactedWithoutLosingTheRepairHint(int length)
    {
        string prefix = Path.Combine(GameProjectMount.TestProjectRoot, "private-pck-");
        string missing = prefix.PadRight(length, 'x');
        var result = await RunMain("--assets-pck-dir", missing);
        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text).Contains("<external-assets>");
        AssertThat(result.Text).Contains("Generate them locally with `make assets-pack`.");
        AssertThat(result.Text.Contains("private-pck-", StringComparison.Ordinal)).IsFalse();
        AssertThat(result.Text.Contains("PAL_GAME_READY", StringComparison.Ordinal)).IsFalse();
    }

    internal static async Task<ProcessResult> RunMain(params string[] arguments)
    {
        using var staged = GameProjectMount.StageFixturesForGameChild(arguments);
        var result = await Run(["--headless", "--path", GameProjectMount.GameProjectRoot, "--quit-after", "4", "--", .. arguments]);
        Log(result);
        return result;
    }

    private static void Log(ProcessResult result)
    {
        // Single-line prints avoid the adapter rc5 multiline-output serialization defect.
        GD.Print($"Child Godot exit={result.ExitCode}");
        foreach (string line in result.Text.Split('\n')) GD.Print("Child: " + line.TrimEnd('\r'));
    }

    internal static async Task<ProcessResult> Run(string[] arguments, System.Collections.Generic.IReadOnlyDictionary<string, string?>? environment = null)
    {
        var info = new ProcessStartInfo(OS.GetExecutablePath())
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        info.Environment.Remove(Pal.Core.ExternalAssetPackPolicy.EnvDirVariable);
        if (environment is not null)
            foreach (var pair in environment)
                if (pair.Value is null) info.Environment.Remove(pair.Key);
                else info.Environment[pair.Key] = pair.Value;
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Godot did not start");
        GD.Print($"Owned child Godot pid={process.Id}");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            process.Kill(true); await process.WaitForExitAsync().ConfigureAwait(false);
            string partial = await stdout + "\n" + await stderr;
            foreach (string line in partial.Split('\n')) GD.Print("Timed-out child: " + line.TrimEnd('\r'));
            throw new TimeoutException($"Godot runtime test exceeded 15s; owned pid={process.Id}, exit={process.ExitCode}; process tree killed");
        }
        var result = new ProcessResult(process.ExitCode, await stdout + "\n" + await stderr);
        return result;
    }

    internal sealed record ProcessResult(int ExitCode, string Text);
}
