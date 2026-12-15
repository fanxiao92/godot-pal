using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Microsoft.Extensions.Logging;
using Pal.Core.Logging;
using Pal.Game.Logging;
using Pal.Tests.Fixtures;
using Serilog;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Smoke")]
public class GameLoggingTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [TestCase]
    public void GodotLogEventSinkRoutesLevelsToPlainTextPrintWarningAndError()
    {
        var prints = new List<string>();
        var warnings = new List<string>();
        var errors = new List<string>();

        var sink = new GodotLogEventSink(
            print: prints.Add,
            pushWarning: warnings.Add,
            pushError: errors.Add);

        using var serilogLogger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .WriteTo.Sink(sink)
            .CreateLogger();

        serilogLogger.Verbose("trace-entry");
        serilogLogger.Debug("debug-entry");
        serilogLogger.Information("info-entry");
        serilogLogger.Warning("warn-entry");
        serilogLogger.Error("error-entry");
        serilogLogger.Fatal("fatal-entry");

        AssertThat(prints.Count).IsEqual(3);
        AssertThat(prints[0].Contains("trace-entry", StringComparison.Ordinal)).IsTrue();
        AssertThat(prints[1].Contains("debug-entry", StringComparison.Ordinal)).IsTrue();
        AssertThat(prints[2].Contains("info-entry", StringComparison.Ordinal)).IsTrue();

        AssertThat(warnings.Count).IsEqual(1);
        AssertThat(warnings[0].Contains("warn-entry", StringComparison.Ordinal)).IsTrue();

        AssertThat(errors.Count).IsEqual(2);
        AssertThat(errors[0].Contains("error-entry", StringComparison.Ordinal)).IsTrue();
        AssertThat(errors[1].Contains("fatal-entry", StringComparison.Ordinal)).IsTrue();

        foreach (string line in prints.Concat(warnings).Concat(errors))
        {
            AssertThat(line.Contains("\x1b[", StringComparison.Ordinal)).IsFalse();
            AssertThat(line.Contains("[color=", StringComparison.Ordinal)).IsFalse();
        }
    }

    [TestCase]
    public void GodotLogEventSinkRedactsEmbeddedHostPathsInMessagesAndExceptions()
    {
        var prints = new List<string>();
        var warnings = new List<string>();
        var errors = new List<string>();
        var redactor = new LogPathRedactor(
            worktreeRoot: @"F:\Repos\godot-pal",
            externalAssetsRoot: @"D:\Private\PalAssets",
            homeRoot: @"C:\Users\alice",
            caseInsensitive: true);

        var sink = new GodotLogEventSink(
            print: prints.Add,
            pushWarning: warnings.Add,
            pushError: errors.Add,
            pathRedactor: redactor);

        using var serilogLogger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Sink(sink)
            .CreateLogger();

        serilogLogger.Information(
            "Loaded {Pack} from {Worktree} with {Virtual}",
            @"D:\Private\PalAssets\pal-assets.pck",
            @"F:\Repos\godot-pal\src\Pal.Game",
            "res://Assets/Pal/World/manifest.tres");

        serilogLogger.Error(
            new IOException(@"Cannot access C:\Users\alice\AppData\Roaming\Godot\settings.json"),
            "Failed reading {Config}",
            @"C:\Users\alice\AppData\Roaming\Godot\settings.json");

        AssertThat(prints.Count).IsEqual(1);
        AssertThat(prints[0].Contains("<external-assets>/pal-assets.pck", StringComparison.Ordinal)).IsTrue();
        AssertThat(prints[0].Contains("<worktree>/src/Pal.Game", StringComparison.Ordinal)).IsTrue();
        AssertThat(prints[0].Contains("res://Assets/Pal/World/manifest.tres", StringComparison.Ordinal)).IsTrue();
        AssertThat(prints[0].Contains(@"D:\Private\PalAssets", StringComparison.OrdinalIgnoreCase)).IsFalse();
        AssertThat(prints[0].Contains(@"F:\Repos\godot-pal", StringComparison.OrdinalIgnoreCase)).IsFalse();

        AssertThat(errors.Count).IsEqual(1);
        AssertThat(errors[0].Contains("<home>/AppData/Roaming/Godot/settings.json", StringComparison.Ordinal)).IsTrue();
        AssertThat(errors[0].Contains(@"C:\Users\alice", StringComparison.OrdinalIgnoreCase)).IsFalse();
    }

    [TestCase]
    public void GameLoggingHostMissingConfigUsesBuiltInInformationDefaultsWithoutFileSink()
    {
        string tempUserDir = Path.Combine(Path.GetTempPath(), "pal-game-log-missing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempUserDir);
        try
        {
            var prints = new List<string>();
            var warnings = new List<string>();
            var errors = new List<string>();
            var sink = new GodotLogEventSink(prints.Add, warnings.Add, errors.Add);

            using (var host = GameLoggingHost.Create(tempUserDir, sink: sink))
            {
                AssertThat(host.ConfigLoadFailed).IsFalse();
                var logger = host.LoggerFactory.CreateLogger("Pal.Game.Tests.Sample");
                logger.LogDebug("hidden-debug-line");
                logger.LogInformation("visible-info-line");
                logger.LogWarning("visible-warn-line");
                logger.LogError("visible-error-line");
            }

            AssertThat(prints.Any(l => l.Contains("hidden-debug-line", StringComparison.Ordinal))).IsFalse();
            AssertThat(prints.Any(l => l.Contains("visible-info-line", StringComparison.Ordinal))).IsTrue();
            AssertThat(warnings.Any(l => l.Contains("visible-warn-line", StringComparison.Ordinal))).IsTrue();
            AssertThat(errors.Any(l => l.Contains("visible-error-line", StringComparison.Ordinal))).IsTrue();
            AssertThat(Directory.GetFiles(tempUserDir, "*", SearchOption.AllDirectories).Length).IsEqual(0);
        }
        finally
        {
            if (Directory.Exists(tempUserDir))
            {
                Directory.Delete(tempUserDir, recursive: true);
            }
        }
    }

    [TestCase]
    public void GameLoggingHostMalformedConfigLogsRedactedWarningAndFallsBack()
    {
        string tempUserDir = Path.Combine(Path.GetTempPath(), "pal-game-log-malformed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempUserDir);
        try
        {
            string configPath = Path.Combine(tempUserDir, GameLoggingHost.ConfigFileName);
            File.WriteAllText(configPath, "{ invalid json !!!", Utf8NoBom);

            var prints = new List<string>();
            var warnings = new List<string>();
            var errors = new List<string>();
            var redactor = new LogPathRedactor(homeRoot: tempUserDir, caseInsensitive: OperatingSystem.IsWindows());
            var sink = new GodotLogEventSink(prints.Add, warnings.Add, errors.Add, pathRedactor: redactor);

            using (var host = GameLoggingHost.Create(tempUserDir, configPath, pathRedactor: redactor, sink: sink))
            {
                AssertThat(host.ConfigLoadFailed).IsTrue();
                var logger = host.LoggerFactory.CreateLogger("Pal.Game.Tests.Fallback");
                logger.LogInformation("fallback-still-works");
            }

            AssertThat(warnings.Count).IsEqual(1);
            AssertThat(warnings[0].Contains("<home>/appsettings.logger.json", StringComparison.Ordinal)).IsTrue();
            AssertThat(warnings[0].Contains(tempUserDir, StringComparison.OrdinalIgnoreCase)).IsFalse();
            AssertThat(prints.Any(l => l.Contains("fallback-still-works", StringComparison.Ordinal))).IsTrue();
            AssertThat(errors.Count).IsEqual(0);
        }
        finally
        {
            if (Directory.Exists(tempUserDir))
            {
                Directory.Delete(tempUserDir, recursive: true);
            }
        }
    }

    [TestCase]
    public void GameLoggingHostValidConfigResolvesRelativeFileSinkPathUnderUserDirectory()
    {
        string tempUserDir = Path.Combine(Path.GetTempPath(), "pal-game-log-valid-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempUserDir);
        try
        {
            string configPath = Path.Combine(tempUserDir, GameLoggingHost.ConfigFileName);
            const string configJson = """
                {
                  "Serilog": {
                    "MinimumLevel": {
                      "Default": "Debug"
                    },
                    "WriteTo": [
                      {
                        "Name": "File",
                        "Args": {
                          "path": "logs/custom-game.log",
                          "shared": true
                        }
                      }
                    ]
                  }
                }
                """;
            File.WriteAllText(configPath, configJson, Utf8NoBom);

            var prints = new List<string>();
            var warnings = new List<string>();
            var errors = new List<string>();
            var sink = new GodotLogEventSink(prints.Add, warnings.Add, errors.Add);

            using (var host = GameLoggingHost.Create(tempUserDir, configPath, sink: sink))
            {
                AssertThat(host.ConfigLoadFailed).IsFalse();
                var logger = host.LoggerFactory.CreateLogger("Pal.Game.Tests.FileOptIn");
                logger.LogDebug("debug-file-entry");
            }

            string expectedLogFile = Path.Combine(tempUserDir, "logs", "custom-game.log");
            AssertThat(File.Exists(expectedLogFile)).IsTrue();
            string fileText = File.ReadAllText(expectedLogFile, Encoding.UTF8);
            AssertThat(fileText.Contains("debug-file-entry", StringComparison.Ordinal)).IsTrue();
            AssertThat(prints.Any(l => l.Contains("debug-file-entry", StringComparison.Ordinal))).IsTrue();
            AssertThat(warnings.Count).IsEqual(0);
            AssertThat(errors.Count).IsEqual(0);
        }
        finally
        {
            if (Directory.Exists(tempUserDir))
            {
                Directory.Delete(tempUserDir, recursive: true);
            }
        }
    }

    [TestCase(Timeout = 30000)]
    public async Task MainInjectedLoggerFactoryCapturesMainAndCoreStructuredLogs()
    {
        const string minimalCmds = """[{"label":"L0000","op":"end","mode":"keep","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}]""";
        using var fixture = new MultiSceneWorldHostTests.SyntheticNativeWorldFixture(0, 0, 0, 0, 0, 0, 0, 0, minimalCmds);
        string runId = Guid.NewGuid().ToString("N");
        string saveRoot = "user://game-logging-saves-" + runId;
        string settingsDir = "user://game-logging-settings-" + runId;
        string settingsPath = settingsDir + "/settings.json";

        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            settingsPath: settingsPath,
            battleSeed: 1);

        using var fakeLoggerFactory = new FakeLoggerFactory();
        var main = new Main();
        main.Configure(selection, fakeLoggerFactory);

        var tree = (SceneTree)Engine.GetMainLoop();
        tree.Root.AddChild(main);
        try
        {
            for (int i = 0; i < 60 && main.Dynamic is null && main.Failure is null; i++)
            {
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }

            AssertThat(main.Failure).IsNull();
            AssertThat(main.Dynamic).IsNotNull();

            _ = main.ToggleFullscreen();

            var events = fakeLoggerFactory.Events;
            AssertThat(events.Any(e =>
                e.Category == typeof(Main).FullName
                && e.EventId.Name == "FullscreenToggled"
                && e.Level == LogLevel.Information)).IsTrue();
            AssertThat(events.Any(e =>
                e.Category.StartsWith("Pal.Core.", StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            tree.Root.RemoveChild(main);
            main.Free();
            string absSave = ProjectSettings.GlobalizePath(saveRoot);
            if (Directory.Exists(absSave)) Directory.Delete(absSave, recursive: true);
            string absSettings = ProjectSettings.GlobalizePath(settingsDir);
            if (Directory.Exists(absSettings)) Directory.Delete(absSettings, recursive: true);
        }
    }
}
