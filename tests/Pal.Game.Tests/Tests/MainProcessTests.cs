using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Logging;
using Pal.Game.Tests.Synthetic;
using Pal.Tests.Fixtures;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Process")]
public class MainProcessTests
{
    [TestCase(Timeout = 25000)]
    public async Task CanonicalAssetPackStartsCleanlyInChildProcess()
    {
        string outDir = Path.Combine(Path.GetTempPath(), "pal-main-proc-pck-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir);
        try
        {
            _ = SyntheticCampaignFixture.Create().BuildPckPair(outDir, "synthetic:main-process-test");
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

    [TestCase(Timeout = 10000)]
    public async Task ProcessOutputCaptureRetainsBothPartialStreamsAndParentExitWhileChildHoldsPipes()
    {
        await using var control = new ProcessFixtureControl();
        var start = new ProcessStartInfo(PalBuildProcessFixture.Dotnet)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { PalBuildProcessFixture.AssemblyPath, "process-fixture", "--mode", "InheritedParent" }
        };
        foreach (var pair in control.EnvironmentOverrides) start.Environment[pair.Key] = pair.Value;
        var diagnostics = new ProcessOutputCapture.Diagnostics();
        var capture = ProcessOutputCapture.RunAsync(start, TimeSpan.FromSeconds(3), diagnostics);
        try
        {
            await capture.WaitAsync(TimeSpan.FromSeconds(5.5));
            throw new InvalidOperationException("A parent exit alone cannot complete output capture.");
        }
        catch (TimeoutException error)
        {
            AssertThat(capture.IsFaulted && error.Data["ExitCode"] is 0).IsTrue();
            AssertThat(diagnostics.ProcessId > 0 && diagnostics.ExitCode == 0).IsTrue();
            string partial = diagnostics.PartialOutput();
            AssertThat(partial).Contains("child stdout");
            AssertThat(partial).Contains("child stderr");
        }
        finally { control.Release(); }
        await control.ConfirmAsync();
    }

    internal static async Task<ProcessResult> RunMain(params string[] arguments)
    {
        using var staged = GameProjectMount.StageFixturesForGameChild(arguments);
        var result = await Run(["--headless", "--path", GameProjectMount.GameProjectRoot, "--quit-after", "4", "--", .. arguments]);
        var redactor = ChildLogRedactor(arguments);
        // Single-line prints avoid the adapter rc5 multiline-output serialization defect.
        GD.Print($"Child Godot exit={result.ExitCode}");
        foreach (string line in redactor.RedactText(result.Text).Split('\n')) GD.Print("Child: " + line.TrimEnd('\r'));
        return result;
    }

    private static LogPathRedactor ChildLogRedactor(string[] arguments, string? environmentRoot = null)
    {
        int index = Array.IndexOf(arguments, "--assets-pck-dir");
        string? external = index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : environmentRoot;
        return LogPathRedactor.CreateFromEnvironment(GameProjectMount.RepositoryRoot, external);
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
        // Only the capture runs off-context; Godot diagnostics and fixture disposal stay on the caller's thread.
        var diagnostics = new ProcessOutputCapture.Diagnostics();
        var capture = ProcessOutputCapture.RunAsync(info, TimeSpan.FromSeconds(15), diagnostics, killTreeOnTimeout: true);
        if (diagnostics.ProcessId is int pid) GD.Print($"Owned child Godot pid={pid}");
        try
        {
            var result = await capture;
            return new ProcessResult(result.ExitCode, result.Stdout + "\n" + result.Stderr);
        }
        catch (Exception error) when (diagnostics.ProcessId.HasValue)
        {
            string status = $"owned pid={diagnostics.ProcessId}, exit={diagnostics.ExitCode?.ToString() ?? "unconfirmed"}";
            GD.Print($"Failed child Godot: {status}");
            info.Environment.TryGetValue(Pal.Core.ExternalAssetPackPolicy.EnvDirVariable, out var environmentRoot);
            var redactor = ChildLogRedactor(arguments, environmentRoot);
            foreach (string line in redactor.RedactText(diagnostics.PartialOutput()).Split('\n'))
                GD.Print("Failed child: " + line.TrimEnd('\r'));
            if (error is TimeoutException)
                throw new TimeoutException($"Godot runtime test exceeded 15s; {status}", error);
            throw;
        }
    }

    internal sealed record ProcessResult(int ExitCode, string Text);
}
