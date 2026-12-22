using System.CommandLine;
using Pal.Build.Cli;
using Pal.Build.Packaging;

namespace Pal.Build.Commands;

public sealed class PackageCommandModule : IPalCommandModule
{
    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var versionOption = new Option<string?>("--version")
        {
            Description = "Package version tag (default: v0.0.0-dev.<git short sha>).",
        };
        var godotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path (overrides GODOT_BIN / PAL_TEST_GODOT).",
        };
        var templatesDirOption = new Option<string?>("--templates-dir")
        {
            Description = "Explicit Godot export templates directory (4.7.2.stable.mono).",
        };
        var prepareAssetsOption = new Option<bool>("--prepare-assets")
        {
            Description = "Optionally auto-prepare offline native assets before packaging (shell mode only).",
        };
        var embedAssetsOption = new Option<bool>("--embed-assets")
        {
            Description = "Build a private local-only Win64 package with 12-domain modern assets embedded (requires `make assets-stage`; DO NOT DISTRIBUTE).",
        };
        var timeoutSecondsOption = new Option<int>("--timeout-seconds")
        {
            Description = "Timeout in seconds for Godot/dotnet subprocesses (30..7200, default: 600).",
            DefaultValueFactory = _ => 600,
        };

        var win64Command = new Command("win64", "Build, audit, and smoke-test Windows x64 pure-engine shell or local embedded package.");
        win64Command.Options.Add(versionOption);
        win64Command.Options.Add(godotPathOption);
        win64Command.Options.Add(templatesDirOption);
        win64Command.Options.Add(prepareAssetsOption);
        win64Command.Options.Add(embedAssetsOption);
        win64Command.Options.Add(timeoutSecondsOption);

        win64Command.SetAction((parseResult, ct) =>
        {
            var version = parseResult.GetValue(versionOption);
            var godotPath = parseResult.GetValue(godotPathOption);
            var templatesDir = parseResult.GetValue(templatesDirOption);
            var prepareAssets = parseResult.GetValue(prepareAssetsOption);
            var embedAssets = parseResult.GetValue(embedAssetsOption);
            var timeoutSeconds = parseResult.GetValue(timeoutSecondsOption);

            return executor.ExecuteAsync(
                parseResult,
                "package win64",
                (ctx, token) => Win64Packager.PackageAsync(
                    new Win64PackageOptions(
                        RepoRoot: ctx.RepoRoot,
                        OutDir: ctx.ArtifactsDir,
                        Version: version,
                        GodotPath: godotPath,
                        TemplatesDir: templatesDir,
                        PrepareAssets: prepareAssets,
                        TimeoutSeconds: timeoutSeconds,
                        EmbedAssets: embedAssets),
                    token,
                    ctx.Io),
                ct,
                defaultOutRelativePath: Win64Packager.DefaultOutRelativePath);
        });

        var androidVersionOption = new Option<string?>("--version")
        {
            Description = "Package version tag / Android versionName (default: v0.0.0-dev.<git short sha>).",
        };
        var androidVersionCodeOption = new Option<int?>("--version-code")
        {
            Description = "Explicit Android versionCode positive integer (default: UTC monotonic positive integer).",
        };
        var androidSigningOption = new Option<string>("--signing")
        {
            Description = "Android signing & Godot build mode: debug (default, --export-debug) or release (--export-release, fail-closed).",
            DefaultValueFactory = _ => "debug",
        };
        var androidEmbedAssetsOption = new Option<bool>("--embed-assets")
        {
            Description = "Build a private local-only Android APK with 12-domain modern assets embedded (requires `make assets-stage`; DO NOT DISTRIBUTE).",
        };
        var androidGodotPathOption = new Option<string?>("--godot-path")
        {
            Description = "Explicit Godot executable path (overrides GODOT_BIN / PAL_TEST_GODOT).",
        };
        var androidJdkHomeOption = new Option<string?>("--jdk-home")
        {
            Description = "Explicit JDK 17 home directory (overrides JAVA_HOME).",
        };
        var androidSdkOption = new Option<string?>("--android-sdk")
        {
            Description = "Explicit Android SDK root directory (overrides ANDROID_HOME / ANDROID_SDK_ROOT).",
        };
        var androidTemplatesDirOption = new Option<string?>("--templates-dir")
        {
            Description = "Explicit Godot export templates directory (4.7.2.stable.mono).",
        };
        var androidTimeoutSecondsOption = new Option<int>("--timeout-seconds")
        {
            Description = "Timeout in seconds for Godot/Gradle/dotnet subprocesses (30..7200, default: 900).",
            DefaultValueFactory = _ => 900,
        };

        var androidCommand = new Command("android", "Build and audit Android arm64-v8a pure-engine shell or local embedded APK.");
        androidCommand.Options.Add(androidVersionOption);
        androidCommand.Options.Add(androidVersionCodeOption);
        androidCommand.Options.Add(androidSigningOption);
        androidCommand.Options.Add(androidEmbedAssetsOption);
        androidCommand.Options.Add(androidGodotPathOption);
        androidCommand.Options.Add(androidJdkHomeOption);
        androidCommand.Options.Add(androidSdkOption);
        androidCommand.Options.Add(androidTemplatesDirOption);
        androidCommand.Options.Add(androidTimeoutSecondsOption);

        androidCommand.SetAction((parseResult, ct) =>
        {
            var version = parseResult.GetValue(androidVersionOption);
            var versionCode = parseResult.GetValue(androidVersionCodeOption);
            var signing = parseResult.GetValue(androidSigningOption);
            var embedAssets = parseResult.GetValue(androidEmbedAssetsOption);
            var godotPath = parseResult.GetValue(androidGodotPathOption);
            var jdkHome = parseResult.GetValue(androidJdkHomeOption);
            var androidSdk = parseResult.GetValue(androidSdkOption);
            var templatesDir = parseResult.GetValue(androidTemplatesDirOption);
            var timeoutSeconds = parseResult.GetValue(androidTimeoutSecondsOption);

            return executor.ExecuteAsync(
                parseResult,
                "package android",
                (ctx, token) => AndroidPackager.PackageAsync(
                    new AndroidPackageOptions(
                        RepoRoot: ctx.RepoRoot,
                        OutDir: ctx.ArtifactsDir,
                        Version: version,
                        VersionCode: versionCode,
                        Signing: signing,
                        EmbedAssets: embedAssets,
                        GodotPath: godotPath,
                        JdkHome: jdkHome,
                        AndroidSdkRoot: androidSdk,
                        TemplatesDir: templatesDir,
                        TimeoutSeconds: timeoutSeconds),
                    token,
                    ctx.Io),
                ct,
                defaultOutRelativePath: AndroidPackager.DefaultOutRelativePath);
        });

        var packageCommand = new Command("package", "Build and verify offline release packages.");
        packageCommand.Subcommands.Add(win64Command);
        packageCommand.Subcommands.Add(androidCommand);
        rootCommand.Subcommands.Add(packageCommand);
    }
}
