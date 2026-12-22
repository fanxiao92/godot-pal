using System;
using System.IO;
using Godot;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pal.Core;
using Pal.Core.Logging;
using Pal.Game.Cutscene;
using Pal.Game.Logging;

namespace Pal.Game;

/// <summary>The shipped process policy; Main itself never reads argv or quits its host.
/// On desktop (Win64), accepts ONLY <c>--assets-pck-dir &lt;dir&gt;</c> on the CLI; any other argument fails closed.
/// On Android, ignores CLI arguments and environment variables and resolves external packs strictly
/// to app-private external storage <c>packs</c>.
/// Supports both pure-engine shell builds and natively embedded asset builds (ADR-0017).</summary>
public partial class GameStartup : Main
{
    private readonly Exception? argumentError;
    private readonly string? cliAssetsPackDir;
    private GameLoggingHost? startupLoggingHost;
    private ILogger<GameStartup> startupLogger = NullLogger<GameStartup>.Instance;

    public GameStartup()
    {
        // Pure selection while still outside the tree; resource loading belongs to Main._Ready.
        try
        {
            if (!OS.HasFeature("android"))
            {
                string[] rawArguments = OS.GetCmdlineUserArgs();
                ExternalAssetPackCliResult packCli = ExternalAssetPackPolicy.ExtractCliOption(rawArguments);
                if (packCli.RemainingArguments.Length > 0)
                {
                    throw new InvalidDataException(
                        "Unsupported launch arguments. " +
                        $"Only {ExternalAssetPackPolicy.CliDirFlag} <dir> is accepted.");
                }
                cliAssetsPackDir = packCli.AssetsPackDir;
            }
            Configure(GameSceneConfiguration.Default);
        }
        catch (Exception error) { argumentError = error; }
    }

    public override void _Ready()
    {
        startupLoggingHost = GameLoggingHost.CreateForGodot();
        startupLogger = startupLoggingHost.LoggerFactory.CreateLogger<GameStartup>();
        SetLoggerFactory(startupLoggingHost.LoggerFactory);

        Failed += ExitOnFailure;
        QuitRequested += ExitOnQuitRequested;
        GetWindow().MinSize = new Vector2I(320, 200);
        if (argumentError is not null)
        {
            Fail(StartupDiagnostics.Format("launch", GameSceneConfiguration.DefaultAssetRootUri, argumentError.Message));
            return;
        }

        bool isAndroid = OS.HasFeature("android");
        string? envAssetsPackDir = isAndroid
            ? null
            : System.Environment.GetEnvironmentVariable(ExternalAssetPackPolicy.EnvDirVariable);
        bool isTemplate = OS.HasFeature("template");
        string? executableDir = !isAndroid && isTemplate ? OS.GetExecutablePath().GetBaseDir() : null;
        string? worktreePackDir = !isAndroid && !isTemplate ? ExternalAssetPackMounter.ResolveDefaultWorktreeLocalPackDir() : null;
        string? androidExternalPacksDir = isAndroid ? ExternalAssetPackMounter.ResolveDefaultAndroidExternalPacksDir() : null;

        try
        {
            ExternalAssetPackMounter.Mount(
                cliAssetsPackDir,
                envAssetsPackDir,
                isTemplate,
                executableDir,
                worktreePackDir,
                isAndroid,
                androidExternalPacksDir);
        }
        catch (Exception error)
        {
            // Failed also feeds the protocol and desktop alert, not just the logging sink.
            string? effectiveExternalRoot = isAndroid
                ? androidExternalPacksDir
                : cliAssetsPackDir ?? (string.IsNullOrEmpty(envAssetsPackDir)
                    ? executableDir ?? worktreePackDir : envAssetsPackDir.Trim());
            var redactor = LogPathRedactor.CreateFromEnvironment(externalAssetsRoot: effectiveExternalRoot);
            Fail(StartupDiagnostics.Format("pck-mount", GameSceneConfiguration.DefaultAssetRootUri, redactor.RedactText(error.Message)));
            return;
        }

        base._Ready();
    }

    private void ExitOnQuitRequested()
    {
        GameStartupLog.QuitRequested(startupLogger);
        FlushAndDisposeStartupLogging();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GetTree().Quit(0);
    }

    private void ExitOnFailure(string message)
    {
        ProtocolOutput.WriteError(message);
        GameStartupLog.StartupFailed(startupLogger, message);
        if (ExternalAssetPackPolicy.ShouldShowFailureAlert(
            OS.HasFeature("template"),
            PalCutsceneVideoHelper.IsHeadless()))
        {
            OS.Alert(message, ExternalAssetPackPolicy.AlertTitle);
        }
        FlushAndDisposeStartupLogging();
        // The failing child has already freed its scene node (Main._Ready's map.Free()); the
        // loaded scene's Godot.Collections.Array wrappers are now unreachable. If their
        // finalizers only run at process exit (GC.RunFinalizers), godotsharp_array_destroy
        // fires after native teardown and the child dies with 0xC0000005 instead of exit 1
        // (load/timing-sensitive). Drain finalizers here, while the engine is still alive.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GetTree().Quit(1);
    }

    private void FlushAndDisposeStartupLogging()
    {
        startupLoggingHost?.FlushAndDispose();
        startupLoggingHost = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            FlushAndDisposeStartupLogging();
        }
        base.Dispose(disposing);
    }

    public override void _ExitTree()
    {
        Failed -= ExitOnFailure;
        QuitRequested -= ExitOnQuitRequested;
        base._ExitTree();
    }
}
