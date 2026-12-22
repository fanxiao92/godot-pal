using System.CommandLine;
using Pal.Build.Cli;
using Pal.Build.Core;

namespace Pal.Build.Commands;

public sealed class AndroidCommandModule : IPalCommandModule
{
    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var jdkHomeOption = new Option<string?>("--jdk-home")
        {
            Description = "Explicit JDK 17 home directory (overrides JAVA_HOME / .env.local / default paths).",
        };
        var androidSdkOption = new Option<string?>("--android-sdk")
        {
            Description = "Explicit Android SDK root directory (overrides ANDROID_HOME / ANDROID_SDK_ROOT / .env.local / default paths).",
        };
        var templatesDirOption = new Option<string?>("--templates-dir")
        {
            Description = $"Explicit Godot export templates directory ({AndroidToolchain.PinnedTemplateVersionDirName}).",
        };

        var doctorCommand = new Command(
            "doctor",
            "Read-only check for lightweight Android CLI toolchain (JDK 17, Android SDK 36, Build Tools 36.1.0, Platform Tools, Godot Android templates).");
        doctorCommand.Options.Add(jdkHomeOption);
        doctorCommand.Options.Add(androidSdkOption);
        doctorCommand.Options.Add(templatesDirOption);

        doctorCommand.SetAction((parseResult, ct) =>
        {
            var jdkHome = parseResult.GetValue(jdkHomeOption);
            var androidSdk = parseResult.GetValue(androidSdkOption);
            var templatesDir = parseResult.GetValue(templatesDirOption);

            return executor.ExecuteAsync(
                parseResult,
                "android doctor",
                async (ctx, token) =>
                {
                    var report = await AndroidToolchain.ProbeAsync(
                        new AndroidToolchainProbeOptions(
                            JdkHome: jdkHome,
                            AndroidSdkRoot: androidSdk,
                            TemplatesDir: templatesDir,
                            WorkingDirectory: ctx.RepoRoot),
                        ctx.Io.PathRedactor,
                        token).ConfigureAwait(false);

                    ctx.Counts.Total = report.Checks.Count;
                    ctx.Counts.Passed = report.Checks.Count(c => c.Status == AndroidCheckStatus.Passed);
                    ctx.Counts.Failed = report.Checks.Count(c => c.Status == AndroidCheckStatus.Failed);

                    AndroidToolchain.WriteDoctorReport(report, ctx.Io.StdOut);

                    if (!report.IsReady)
                    {
                        ctx.FailureStatusOverride = "failed";
                        throw new InvalidOperationException(AndroidToolchain.FormatFailureSummary(report));
                    }
                },
                ct);
        });

        var androidCommand = new Command("android", "Android toolchain diagnostics and helpers.");
        androidCommand.Subcommands.Add(doctorCommand);
        rootCommand.Subcommands.Add(androidCommand);
    }
}
