using System;
using System.IO;
using Godot;
using Pal.Core;
using Pal.Game.Cutscene;

namespace Pal.Game;

/// <summary>The shipped process policy; Main itself never reads argv or quits its host.
/// Accepts ONLY <c>--assets-pck-dir &lt;dir&gt;</c> on the CLI; any other argument fails closed.
/// Unconditionally mounts canonical external <c>.pck</c> packs in all modes (ADR-0017).</summary>
public partial class GameStartup : Main
{
    private readonly Exception? argumentError;
    private readonly string? cliAssetsPackDir;

    public GameStartup()
    {
        // Pure selection while still outside the tree; resource loading belongs to Main._Ready.
        string[] rawArguments = OS.GetCmdlineUserArgs();
        try
        {
            ExternalAssetPackCliResult packCli = ExternalAssetPackPolicy.ExtractCliOption(rawArguments);
            if (packCli.RemainingArguments.Length > 0)
            {
                throw new InvalidDataException(
                    $"Unsupported launch arguments: {string.Join(" ", packCli.RemainingArguments)}. " +
                    $"Only {ExternalAssetPackPolicy.CliDirFlag} <dir> is accepted.");
            }
            cliAssetsPackDir = packCli.AssetsPackDir;
            Configure(GameSceneConfiguration.Default);
        }
        catch (Exception error) { argumentError = error; }
    }

    public override void _Ready()
    {
        Failed += ExitOnFailure;
        QuitRequested += ExitOnQuitRequested;
        GetWindow().MinSize = new Vector2I(320, 200);
        if (argumentError is not null)
        {
            Fail(StartupDiagnostics.Format("launch", GameSceneConfiguration.DefaultAssetRootUri, argumentError.Message));
            return;
        }

        string? envAssetsPackDir = System.Environment.GetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable);
        bool isTemplate = OS.HasFeature("template");
        string? executableDir = isTemplate ? OS.GetExecutablePath().GetBaseDir() : null;
        string? worktreePackDir = isTemplate ? null : ExternalAssetPackMounter.ResolveDefaultWorktreeLocalPackDir();

        try
        {
            ExternalAssetPackMounter.Mount(
                cliAssetsPackDir,
                envAssetsPackDir,
                isTemplate,
                executableDir,
                worktreePackDir);
        }
        catch (Exception error)
        {
            Fail(StartupDiagnostics.Format("pck-mount", GameSceneConfiguration.DefaultAssetRootUri, error.Message));
            return;
        }

        base._Ready();
    }

    private void ExitOnQuitRequested()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GetTree().Quit(0);
    }

    private void ExitOnFailure(string message)
    {
        GD.PrintErr(message);
        if (ExternalAssetPackPolicy.ShouldShowFailureAlert(
            OS.HasFeature("template"),
            PalCutsceneVideoHelper.IsHeadless()))
        {
            OS.Alert(message, ExternalAssetPackPolicy.AlertTitle);
        }
        // The failing child has already freed its scene node (Main._Ready's map.Free()); the
        // loaded scene's Godot.Collections.Array wrappers are now unreachable. If their
        // finalizers only run at process exit (GC.RunFinalizers), godotsharp_array_destroy
        // fires after native teardown and the child dies with 0xC0000005 instead of exit 1
        // (load/timing-sensitive). Drain finalizers here, while the engine is still alive.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GetTree().Quit(1);
    }

    public override void _ExitTree()
    {
        Failed -= ExitOnFailure;
        QuitRequested -= ExitOnQuitRequested;
        base._ExitTree();
    }
}
