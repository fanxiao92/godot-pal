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
    public async Task FormalWorldManifestStartsCleanlyInChildProcess()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var result = await RunMain(
            "--world-manifest", fixture.WorldManifestUri,
            "--dialogue-directory", fixture.DialogueDirectoryUri,
            "--audio-manifest", fixture.AudioManifestUri,
            "--cutscene-manifest", fixture.CutsceneManifestUri,
            "--campaign-data", fixture.CampaignDataUri,
            "--battle-ui-sprites", fixture.UiSpritesDirectoryUri,
            "--battle-effect-sprites", fixture.EffectSpritesDirectoryUri,
            "--battle-fire-sprites", fixture.FireSpritesDirectoryUri,
            "--battle-fighter-sprites", fixture.FighterSpritesDirectoryUri,
            "--battle-enemy-sprites", fixture.EnemySpritesDirectoryUri,
            "--item-bitmaps", fixture.ItemBitmapsDirectoryUri);
        AssertThat(result.ExitCode).IsEqual(0);
        AssertThat(result.Text.Contains("PAL_WORLD_MANIFEST_LOADED:", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("PAL_GAME_READY:Core ready", StringComparison.Ordinal)).IsTrue();
        AssertThat(result.Text.Contains("ERROR:", StringComparison.Ordinal)).IsFalse();
    }

    [TestCase(Timeout = 20000)]
    public async Task MissingWorldManifestFailsClosedWithExitCodeOne()
    {
        string missing = "res://Assets/RuntimeTests/Missing-" + Guid.NewGuid().ToString("N") + "/WorldManifest.tres";
        var result = await RunMain("--world-manifest", missing);
        AssertThat(result.ExitCode).IsEqual(1);
        AssertThat(result.Text.Contains(missing, StringComparison.Ordinal)).IsTrue();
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
