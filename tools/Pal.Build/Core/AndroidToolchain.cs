using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Pal.Core.Logging;

namespace Pal.Build.Core;

public enum AndroidCheckStatus
{
    Passed,
    Failed,
}

public sealed record AndroidToolchainProbeOptions(
    string? JdkHome = null,
    string? AndroidSdkRoot = null,
    string? TemplatesDir = null,
    string? WorkingDirectory = null);

public sealed record AndroidToolchainCheckItem(
    string Id,
    string Name,
    AndroidCheckStatus Status,
    string Source,
    string? RedactedPath,
    string Detail,
    string? Remediation = null);

public sealed record AndroidToolchainReport(
    bool IsReady,
    string? JdkHome,
    string? JdkVersion,
    string? JdkSource,
    string? AndroidSdkRoot,
    string? AndroidSdkSource,
    string? AdbPath,
    string? TemplatesDir,
    string? TemplatesSource,
    IReadOnlyList<AndroidToolchainCheckItem> Checks)
{
    public IReadOnlyList<AndroidToolchainCheckItem> Failures =>
        Checks.Where(c => c.Status == AndroidCheckStatus.Failed).ToList();
}

public static partial class AndroidToolchain
{
    public const int RequiredJdkMajorVersion = 17;
    public const string RequiredAndroidPlatform = "android-36";
    public const string RequiredBuildToolsVersion = "36.1.0";
    public const string PinnedTemplateVersionDirName = GodotToolchain.PinnedTemplateVersionDirName;

    public static readonly IReadOnlyList<string> RequiredAndroidTemplateFiles =
    [
        "version.txt",
        "android_source.zip",
        "android_debug.apk",
        "android_release.apk",
    ];

    private const string JdkRemediation =
        "Install lightweight JDK 17 (e.g. Eclipse Temurin 17 via winget/apt/brew) or Android Studio JBR, then set JAVA_HOME in environment or .env.local (or pass --jdk-home <dir>).";

    private const string SdkRemediation =
        "Install Android Command-Line Tools and run: sdkmanager \"platforms;android-36\" \"build-tools;36.1.0\" \"platform-tools\", then set ANDROID_HOME in environment or .env.local (or pass --android-sdk <dir>).";

    private const string TemplatesRemediation =
        "Run `make godot-install-templates` to install pinned Godot 4.7.2.stable.mono export templates, or set GODOT_TEMPLATES_DIR in environment / .env.local (or pass --templates-dir <dir>).";

    public static async Task<AndroidToolchainReport> ProbeAsync(
        AndroidToolchainProbeOptions options,
        LogPathRedactor? pathRedactor = null,
        CancellationToken cancellationToken = default)
    {
        var redactor = pathRedactor ?? LogPathRedactor.CreateFromEnvironment();
        var workingDirectory = string.IsNullOrWhiteSpace(options.WorkingDirectory)
            ? Environment.CurrentDirectory
            : options.WorkingDirectory;

        var checks = new List<AndroidToolchainCheckItem>(6);

        var (jdkCheck, jdkHome, jdkVersion, jdkSource) = await ProbeJdkAsync(
            options.JdkHome,
            workingDirectory,
            redactor,
            cancellationToken).ConfigureAwait(false);
        checks.Add(jdkCheck);

        var (sdkChecks, sdkRoot, sdkSource, adbPath) = ProbeAndroidSdk(
            options.AndroidSdkRoot,
            redactor);
        checks.AddRange(sdkChecks);

        var (templatesCheck, templatesDir, templatesSource) = ProbeGodotAndroidTemplates(
            options.TemplatesDir,
            redactor);
        checks.Add(templatesCheck);

        var isReady = checks.All(c => c.Status == AndroidCheckStatus.Passed);
        return new AndroidToolchainReport(
            IsReady: isReady,
            JdkHome: jdkHome,
            JdkVersion: jdkVersion,
            JdkSource: jdkSource,
            AndroidSdkRoot: sdkRoot,
            AndroidSdkSource: sdkSource,
            AdbPath: adbPath,
            TemplatesDir: templatesDir,
            TemplatesSource: templatesSource,
            Checks: checks);
    }

    public static async Task<AndroidToolchainReport> EnsureReadyAsync(
        AndroidToolchainProbeOptions options,
        LogPathRedactor? pathRedactor = null,
        CancellationToken cancellationToken = default)
    {
        var report = await ProbeAsync(options, pathRedactor, cancellationToken).ConfigureAwait(false);
        if (!report.IsReady)
        {
            throw new InvalidOperationException(FormatFailureSummary(report));
        }

        return report;
    }

    public static void WriteDoctorReport(AndroidToolchainReport report, TextWriter output)
    {
        output.WriteLine($"Android Toolchain Doctor (JDK {RequiredJdkMajorVersion} / {RequiredAndroidPlatform} / build-tools {RequiredBuildToolsVersion} / Godot {PinnedTemplateVersionDirName})");
        foreach (var check in report.Checks)
        {
            var tag = check.Status == AndroidCheckStatus.Passed ? "PASS" : "FAIL";
            var pathSegment = string.IsNullOrWhiteSpace(check.RedactedPath) ? "<not found>" : check.RedactedPath;
            output.WriteLine($"  [{tag}] {check.Name} ({check.Source}): {check.Detail} | path={pathSegment}");
        }

        if (report.IsReady)
        {
            output.WriteLine("Result: READY (all required Android toolchain artifacts verified).");
            return;
        }

        output.WriteLine("Result: NOT READY (missing or incompatible Android toolchain artifacts).");
        output.WriteLine("Lightweight CLI Setup Guidance (no automatic downloads performed):");
        var emittedGuidance = new HashSet<string>(StringComparer.Ordinal);
        foreach (var failure in report.Failures)
        {
            if (!string.IsNullOrWhiteSpace(failure.Remediation) && emittedGuidance.Add(failure.Remediation))
            {
                output.WriteLine($"  - {failure.Remediation}");
            }
        }
    }

    public static string FormatFailureSummary(AndroidToolchainReport report)
    {
        var parts = report.Failures.Select(f => $"{f.Id}: {f.Detail}");
        return $"Android toolchain check failed ({report.Failures.Count} issue(s)): {string.Join("; ", parts)}";
    }

    private static async Task<(AndroidToolchainCheckItem Check, string? JdkHome, string? JdkVersion, string? JdkSource)> ProbeJdkAsync(
        string? explicitJdkHome,
        string workingDirectory,
        LogPathRedactor redactor,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(explicitJdkHome))
        {
            return await ValidateSingleJdkCandidateAsync(
                explicitJdkHome,
                "cli:--jdk-home",
                workingDirectory,
                redactor,
                cancellationToken).ConfigureAwait(false);
        }

        var envJavaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(envJavaHome))
        {
            return await ValidateSingleJdkCandidateAsync(
                envJavaHome,
                "env:JAVA_HOME",
                workingDirectory,
                redactor,
                cancellationToken).ConfigureAwait(false);
        }

        (AndroidToolchainCheckItem Check, string? JdkHome, string? JdkVersion, string? JdkSource)? firstMismatch = null;
        foreach (var (candidateDir, source) in EnumerateDefaultJdkCandidates())
        {
            if (!Directory.Exists(candidateDir))
            {
                continue;
            }

            var evaluated = await ValidateSingleJdkCandidateAsync(
                candidateDir,
                source,
                workingDirectory,
                redactor,
                cancellationToken).ConfigureAwait(false);

            if (evaluated.Check.Status == AndroidCheckStatus.Passed)
            {
                return evaluated;
            }

            firstMismatch ??= evaluated;
        }

        if (firstMismatch is not null)
        {
            return firstMismatch.Value;
        }

        var missingCheck = new AndroidToolchainCheckItem(
            Id: "jdk",
            Name: $"JDK {RequiredJdkMajorVersion}",
            Status: AndroidCheckStatus.Failed,
            Source: "default",
            RedactedPath: null,
            Detail: $"JDK {RequiredJdkMajorVersion} not found via --jdk-home, JAVA_HOME, Android Studio JBR, or default directories.",
            Remediation: JdkRemediation);
        return (missingCheck, null, null, null);
    }

    private static async Task<(AndroidToolchainCheckItem Check, string? JdkHome, string? JdkVersion, string? JdkSource)> ValidateSingleJdkCandidateAsync(
        string rawJdkHome,
        string source,
        string workingDirectory,
        LogPathRedactor redactor,
        CancellationToken cancellationToken)
    {
        var fullJdkHome = Path.GetFullPath(rawJdkHome);
        var redactedHome = redactor.Redact(fullJdkHome);

        if (!Directory.Exists(fullJdkHome))
        {
            return (
                new AndroidToolchainCheckItem(
                    Id: "jdk",
                    Name: $"JDK {RequiredJdkMajorVersion}",
                    Status: AndroidCheckStatus.Failed,
                    Source: source,
                    RedactedPath: redactedHome,
                    Detail: "JDK directory does not exist.",
                    Remediation: JdkRemediation),
                null,
                null,
                source);
        }

        var binDir = Path.Combine(fullJdkHome, "bin");
        var javaExe = FindExecutableInDir(binDir, "java");
        if (javaExe is null)
        {
            return (
                new AndroidToolchainCheckItem(
                    Id: "jdk",
                    Name: $"JDK {RequiredJdkMajorVersion}",
                    Status: AndroidCheckStatus.Failed,
                    Source: source,
                    RedactedPath: redactedHome,
                    Detail: "Missing bin/java executable in JDK home.",
                    Remediation: JdkRemediation),
                null,
                null,
                source);
        }

        var javacExe = FindExecutableInDir(binDir, "javac");
        if (javacExe is null)
        {
            return (
                new AndroidToolchainCheckItem(
                    Id: "jdk",
                    Name: $"JDK {RequiredJdkMajorVersion}",
                    Status: AndroidCheckStatus.Failed,
                    Source: source,
                    RedactedPath: redactedHome,
                    Detail: "Missing bin/javac executable (full JDK 17 is required, not JRE-only).",
                    Remediation: JdkRemediation),
                null,
                null,
                source);
        }

        CapturedProcessResult versionResult;
        try
        {
            versionResult = await ProcessRunner.RunCaptureAsync(
                javaExe,
                ["-version"],
                workingDirectory,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return (
                new AndroidToolchainCheckItem(
                    Id: "jdk",
                    Name: $"JDK {RequiredJdkMajorVersion}",
                    Status: AndroidCheckStatus.Failed,
                    Source: source,
                    RedactedPath: redactedHome,
                    Detail: $"Failed to execute java -version ({redactor.RedactText(ex.Message)}).",
                    Remediation: JdkRemediation),
                null,
                null,
                source);
        }

        var combinedOutput = string.Join('\n', new[] { versionResult.StdErr, versionResult.StdOut }.Where(s => !string.IsNullOrWhiteSpace(s))).Trim();
        if (versionResult.ExitCode != 0)
        {
            return (
                new AndroidToolchainCheckItem(
                    Id: "jdk",
                    Name: $"JDK {RequiredJdkMajorVersion}",
                    Status: AndroidCheckStatus.Failed,
                    Source: source,
                    RedactedPath: redactedHome,
                    Detail: $"java -version exited with code {versionResult.ExitCode}.",
                    Remediation: JdkRemediation),
                null,
                null,
                source);
        }

        if (!TryParseJavaVersion(combinedOutput, out var majorVersion, out var rawVersion))
        {
            return (
                new AndroidToolchainCheckItem(
                    Id: "jdk",
                    Name: $"JDK {RequiredJdkMajorVersion}",
                    Status: AndroidCheckStatus.Failed,
                    Source: source,
                    RedactedPath: redactedHome,
                    Detail: "Unable to parse JDK version from `java -version` output.",
                    Remediation: JdkRemediation),
                null,
                null,
                source);
        }

        if (majorVersion != RequiredJdkMajorVersion)
        {
            return (
                new AndroidToolchainCheckItem(
                    Id: "jdk",
                    Name: $"JDK {RequiredJdkMajorVersion}",
                    Status: AndroidCheckStatus.Failed,
                    Source: source,
                    RedactedPath: redactedHome,
                    Detail: $"JDK version mismatch: expected major {RequiredJdkMajorVersion}, got {rawVersion} (major {majorVersion}).",
                    Remediation: JdkRemediation),
                fullJdkHome,
                rawVersion,
                source);
        }

        return (
            new AndroidToolchainCheckItem(
                Id: "jdk",
                Name: $"JDK {RequiredJdkMajorVersion}",
                Status: AndroidCheckStatus.Passed,
                Source: source,
                RedactedPath: redactedHome,
                Detail: $"version {rawVersion}"),
            fullJdkHome,
            rawVersion,
            source);
    }

    private static (List<AndroidToolchainCheckItem> Checks, string? SdkRoot, string? SdkSource, string? AdbPath) ProbeAndroidSdk(
        string? explicitSdkRoot,
        LogPathRedactor redactor)
    {
        string? resolvedRoot = null;
        string source;

        if (!string.IsNullOrWhiteSpace(explicitSdkRoot))
        {
            resolvedRoot = Path.GetFullPath(explicitSdkRoot);
            source = "cli:--android-sdk";
        }
        else if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANDROID_HOME")))
        {
            resolvedRoot = Path.GetFullPath(Environment.GetEnvironmentVariable("ANDROID_HOME")!);
            source = "env:ANDROID_HOME";
        }
        else if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")))
        {
            resolvedRoot = Path.GetFullPath(Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")!);
            source = "env:ANDROID_SDK_ROOT";
        }
        else
        {
            source = "default";
            foreach (var (candidateDir, candidateSource) in EnumerateDefaultAndroidSdkCandidates())
            {
                if (Directory.Exists(candidateDir))
                {
                    resolvedRoot = Path.GetFullPath(candidateDir);
                    source = candidateSource;
                    break;
                }
            }
        }

        var checks = new List<AndroidToolchainCheckItem>(4);
        if (string.IsNullOrWhiteSpace(resolvedRoot) || !Directory.Exists(resolvedRoot))
        {
            var redactedMissing = string.IsNullOrWhiteSpace(resolvedRoot) ? null : redactor.Redact(resolvedRoot);
            var sdkDetail = string.IsNullOrWhiteSpace(resolvedRoot)
                ? "Android SDK directory not found via --android-sdk, ANDROID_HOME, ANDROID_SDK_ROOT, or default directories."
                : "Android SDK directory does not exist.";
            checks.Add(new AndroidToolchainCheckItem(
                Id: "android-sdk",
                Name: "Android SDK",
                Status: AndroidCheckStatus.Failed,
                Source: source,
                RedactedPath: redactedMissing,
                Detail: sdkDetail,
                Remediation: SdkRemediation));
            checks.Add(new AndroidToolchainCheckItem(
                Id: "android-platform",
                Name: $"Android Platform ({RequiredAndroidPlatform})",
                Status: AndroidCheckStatus.Failed,
                Source: source,
                RedactedPath: null,
                Detail: $"Skipped because Android SDK root is missing (requires platforms/{RequiredAndroidPlatform}/android.jar).",
                Remediation: SdkRemediation));
            checks.Add(new AndroidToolchainCheckItem(
                Id: "android-build-tools",
                Name: $"Android Build Tools ({RequiredBuildToolsVersion})",
                Status: AndroidCheckStatus.Failed,
                Source: source,
                RedactedPath: null,
                Detail: $"Skipped because Android SDK root is missing (requires build-tools/{RequiredBuildToolsVersion}).",
                Remediation: SdkRemediation));
            checks.Add(new AndroidToolchainCheckItem(
                Id: "android-platform-tools",
                Name: "Android Platform Tools (platform-tools/adb)",
                Status: AndroidCheckStatus.Failed,
                Source: source,
                RedactedPath: null,
                Detail: "Skipped because Android SDK root is missing (requires platform-tools/adb).",
                Remediation: SdkRemediation));
            return (checks, null, source, null);
        }

        var redactedSdk = redactor.Redact(resolvedRoot);
        checks.Add(new AndroidToolchainCheckItem(
            Id: "android-sdk",
            Name: "Android SDK",
            Status: AndroidCheckStatus.Passed,
            Source: source,
            RedactedPath: redactedSdk,
            Detail: "SDK root located"));

        var platformJar = Path.Combine(resolvedRoot, "platforms", RequiredAndroidPlatform, "android.jar");
        var platformDir = Path.Combine(resolvedRoot, "platforms", RequiredAndroidPlatform);
        if (File.Exists(platformJar))
        {
            checks.Add(new AndroidToolchainCheckItem(
                Id: "android-platform",
                Name: $"Android Platform ({RequiredAndroidPlatform})",
                Status: AndroidCheckStatus.Passed,
                Source: source,
                RedactedPath: redactor.Redact(platformDir),
                Detail: "android.jar verified"));
        }
        else
        {
            checks.Add(new AndroidToolchainCheckItem(
                Id: "android-platform",
                Name: $"Android Platform ({RequiredAndroidPlatform})",
                Status: AndroidCheckStatus.Failed,
                Source: source,
                RedactedPath: redactor.Redact(platformDir),
                Detail: $"Missing platforms/{RequiredAndroidPlatform}/android.jar.",
                Remediation: SdkRemediation));
        }

        var buildToolsDir = Path.Combine(resolvedRoot, "build-tools", RequiredBuildToolsVersion);
        var missingBuildTools = new List<string>();
        foreach (var tool in new[] { "aapt2", "zipalign", "apksigner" })
        {
            if (FindExecutableInDir(buildToolsDir, tool) is null)
            {
                missingBuildTools.Add(tool);
            }
        }

        if (missingBuildTools.Count == 0)
        {
            checks.Add(new AndroidToolchainCheckItem(
                Id: "android-build-tools",
                Name: $"Android Build Tools ({RequiredBuildToolsVersion})",
                Status: AndroidCheckStatus.Passed,
                Source: source,
                RedactedPath: redactor.Redact(buildToolsDir),
                Detail: "aapt2, zipalign, apksigner verified"));
        }
        else
        {
            checks.Add(new AndroidToolchainCheckItem(
                Id: "android-build-tools",
                Name: $"Android Build Tools ({RequiredBuildToolsVersion})",
                Status: AndroidCheckStatus.Failed,
                Source: source,
                RedactedPath: redactor.Redact(buildToolsDir),
                Detail: $"Missing build-tools/{RequiredBuildToolsVersion} artifact(s): {string.Join(", ", missingBuildTools)}.",
                Remediation: SdkRemediation));
        }

        var platformToolsDir = Path.Combine(resolvedRoot, "platform-tools");
        var adbPath = FindExecutableInDir(platformToolsDir, "adb");
        if (adbPath is not null)
        {
            checks.Add(new AndroidToolchainCheckItem(
                Id: "android-platform-tools",
                Name: "Android Platform Tools (platform-tools/adb)",
                Status: AndroidCheckStatus.Passed,
                Source: source,
                RedactedPath: redactor.Redact(adbPath),
                Detail: "adb verified"));
        }
        else
        {
            checks.Add(new AndroidToolchainCheckItem(
                Id: "android-platform-tools",
                Name: "Android Platform Tools (platform-tools/adb)",
                Status: AndroidCheckStatus.Failed,
                Source: source,
                RedactedPath: redactor.Redact(platformToolsDir),
                Detail: "Missing platform-tools/adb executable.",
                Remediation: SdkRemediation));
        }

        return (checks, resolvedRoot, source, adbPath);
    }

    private static (AndroidToolchainCheckItem Check, string? TemplatesDir, string? TemplatesSource) ProbeGodotAndroidTemplates(
        string? explicitTemplatesDir,
        LogPathRedactor redactor)
    {
        string? resolvedDir = null;
        string source;

        if (!string.IsNullOrWhiteSpace(explicitTemplatesDir))
        {
            resolvedDir = Path.GetFullPath(explicitTemplatesDir);
            source = "cli:--templates-dir";
        }
        else if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GODOT_TEMPLATES_DIR")))
        {
            resolvedDir = Path.GetFullPath(Environment.GetEnvironmentVariable("GODOT_TEMPLATES_DIR")!);
            source = "env:GODOT_TEMPLATES_DIR";
        }
        else
        {
            source = "default:godot-templates";
            try
            {
                resolvedDir = ResolveDefaultGodotTemplatesDirectory();
            }
            catch (InvalidOperationException)
            {
                resolvedDir = null;
            }
        }

        if (string.IsNullOrWhiteSpace(resolvedDir) || !Directory.Exists(resolvedDir))
        {
            var redacted = string.IsNullOrWhiteSpace(resolvedDir) ? null : redactor.Redact(resolvedDir);
            return (
                new AndroidToolchainCheckItem(
                    Id: "godot-android-templates",
                    Name: $"Godot Android Export Templates ({PinnedTemplateVersionDirName})",
                    Status: AndroidCheckStatus.Failed,
                    Source: source,
                    RedactedPath: redacted,
                    Detail: $"Godot export templates directory for {PinnedTemplateVersionDirName} does not exist.",
                    Remediation: TemplatesRemediation),
                null,
                source);
        }

        var redactedDir = redactor.Redact(resolvedDir);
        var missingFiles = RequiredAndroidTemplateFiles
            .Where(file => !File.Exists(Path.Combine(resolvedDir, file)))
            .ToList();

        if (missingFiles.Count > 0)
        {
            return (
                new AndroidToolchainCheckItem(
                    Id: "godot-android-templates",
                    Name: $"Godot Android Export Templates ({PinnedTemplateVersionDirName})",
                    Status: AndroidCheckStatus.Failed,
                    Source: source,
                    RedactedPath: redactedDir,
                    Detail: $"Missing Android export template artifact(s): {string.Join(", ", missingFiles)}.",
                    Remediation: TemplatesRemediation),
                resolvedDir,
                source);
        }

        var versionText = File.ReadAllText(Path.Combine(resolvedDir, "version.txt"), Encoding.UTF8).Trim();
        if (!string.Equals(versionText, PinnedTemplateVersionDirName, StringComparison.Ordinal))
        {
            return (
                new AndroidToolchainCheckItem(
                    Id: "godot-android-templates",
                    Name: $"Godot Android Export Templates ({PinnedTemplateVersionDirName})",
                    Status: AndroidCheckStatus.Failed,
                    Source: source,
                    RedactedPath: redactedDir,
                    Detail: $"Export templates version mismatch: expected '{PinnedTemplateVersionDirName}', got '{versionText}'.",
                    Remediation: TemplatesRemediation),
                resolvedDir,
                source);
        }

        return (
            new AndroidToolchainCheckItem(
                Id: "godot-android-templates",
                Name: $"Godot Android Export Templates ({PinnedTemplateVersionDirName})",
                Status: AndroidCheckStatus.Passed,
                Source: source,
                RedactedPath: redactedDir,
                Detail: "version.txt, android_source.zip, android_debug.apk, android_release.apk verified"),
            resolvedDir,
            source);
    }

    private static IEnumerable<(string Dir, string Source)> EnumerateDefaultJdkCandidates()
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var results = new List<(string Dir, string Source)>();

        void AddCandidate(string? dir, string source)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                return;
            }

            var full = Path.GetFullPath(dir);
            if (seen.Add(full))
            {
                results.Add((full, source));
            }
        }

        void AddGlobCandidates(string? parentDir, string pattern, string source)
        {
            if (string.IsNullOrWhiteSpace(parentDir) || !Directory.Exists(parentDir))
            {
                return;
            }

            foreach (var match in Directory.EnumerateDirectories(parentDir, pattern).OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase))
            {
                AddCandidate(match, source);
            }
        }

        var home = ResolveUserHomeDirectory();

        // 1. Android Studio JBR default paths (auto-detected when installed).
        if (OperatingSystem.IsWindows())
        {
            var programFiles = GetEnvOrFallback("ProgramFiles", () => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            var localAppData = GetEnvOrFallback("LOCALAPPDATA", () => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

            if (!string.IsNullOrWhiteSpace(programFiles))
            {
                AddCandidate(Path.Combine(programFiles, "Android", "Android Studio", "jbr"), "default:android-studio-jbr");
            }

            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                AddCandidate(Path.Combine(localAppData, "Programs", "Android Studio", "jbr"), "default:android-studio-jbr");
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            AddCandidate("/Applications/Android Studio.app/Contents/jbr/Contents/Home", "default:android-studio-jbr");
            if (!string.IsNullOrWhiteSpace(home))
            {
                AddCandidate(Path.Combine(home, "Applications", "Android Studio.app", "Contents", "jbr", "Contents", "Home"), "default:android-studio-jbr");
            }
        }
        else
        {
            AddCandidate("/opt/android-studio/jbr", "default:android-studio-jbr");
            if (!string.IsNullOrWhiteSpace(home))
            {
                AddCandidate(Path.Combine(home, "android-studio", "jbr"), "default:android-studio-jbr");
            }
        }

        // 2. Active `java` on PATH -> resolve parent of `bin` as JDK home.
        var javaOnPath = ProcessRunner.ResolveExecutableOnPath("java");
        if (!string.Equals(javaOnPath, "java", StringComparison.Ordinal) && File.Exists(javaOnPath))
        {
            var binDir = Path.GetDirectoryName(Path.GetFullPath(javaOnPath));
            var parentDir = string.IsNullOrWhiteSpace(binDir) ? null : Path.GetDirectoryName(binDir);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                AddCandidate(parentDir, "default:path");
            }
        }

        // 3. Common platform lightweight JDK 17 installation roots.
        if (OperatingSystem.IsWindows())
        {
            var programFiles = GetEnvOrFallback("ProgramFiles", () => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            var localAppData = GetEnvOrFallback("LOCALAPPDATA", () => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                AddGlobCandidates(Path.Combine(localAppData, "Programs", "Eclipse Adoptium"), "jdk-17*", "default:jdk");
            }

            if (!string.IsNullOrWhiteSpace(programFiles))
            {
                AddGlobCandidates(Path.Combine(programFiles, "Eclipse Adoptium"), "jdk-17*", "default:jdk");
                AddGlobCandidates(Path.Combine(programFiles, "Microsoft"), "jdk-17*", "default:jdk");
                AddGlobCandidates(Path.Combine(programFiles, "Java"), "jdk-17*", "default:jdk");
            }

            if (!string.IsNullOrWhiteSpace(home))
            {
                AddGlobCandidates(Path.Combine(home, ".jdks"), "*17*", "default:jdk");
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            foreach (var jvmRoot in new[] { "/Library/Java/JavaVirtualMachines", string.IsNullOrWhiteSpace(home) ? null : Path.Combine(home, "Library", "Java", "JavaVirtualMachines") })
            {
                if (!string.IsNullOrWhiteSpace(jvmRoot) && Directory.Exists(jvmRoot))
                {
                    foreach (var match in Directory.EnumerateDirectories(jvmRoot, "*17*").OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase))
                    {
                        AddCandidate(Path.Combine(match, "Contents", "Home"), "default:jdk");
                    }
                }
            }
        }
        else
        {
            AddCandidate("/usr/lib/jvm/temurin-17-jdk-amd64", "default:jdk");
            AddCandidate("/usr/lib/jvm/java-17-openjdk-amd64", "default:jdk");
            AddCandidate("/usr/lib/jvm/java-17-openjdk", "default:jdk");
            AddGlobCandidates("/usr/lib/jvm", "*17*", "default:jdk");
            if (!string.IsNullOrWhiteSpace(home))
            {
                AddGlobCandidates(Path.Combine(home, ".jdks"), "*17*", "default:jdk");
            }
        }

        return results;
    }

    private static IEnumerable<(string Dir, string Source)> EnumerateDefaultAndroidSdkCandidates()
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var results = new List<(string Dir, string Source)>();

        void AddCandidate(string? dir, string source)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                return;
            }

            var full = Path.GetFullPath(dir);
            if (seen.Add(full))
            {
                results.Add((full, source));
            }
        }

        var home = ResolveUserHomeDirectory();

        if (OperatingSystem.IsWindows())
        {
            var localAppData = GetEnvOrFallback("LOCALAPPDATA", () => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                AddCandidate(Path.Combine(localAppData, "Android", "Sdk"), "default:android-studio-sdk");
            }

            if (!string.IsNullOrWhiteSpace(home))
            {
                AddCandidate(Path.Combine(home, "Android", "Sdk"), "default:android-sdk");
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            if (!string.IsNullOrWhiteSpace(home))
            {
                AddCandidate(Path.Combine(home, "Library", "Android", "sdk"), "default:android-studio-sdk");
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(home))
            {
                AddCandidate(Path.Combine(home, "Android", "Sdk"), "default:android-studio-sdk");
            }

            AddCandidate("/usr/local/lib/android/sdk", "default:android-sdk");
            AddCandidate("/opt/android-sdk", "default:android-sdk");
        }

        return results;
    }

    private static string ResolveDefaultGodotTemplatesDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetEnvironmentVariable("APPDATA");
            if (!string.IsNullOrWhiteSpace(appData))
            {
                return Path.GetFullPath(Path.Combine(appData, "Godot", "export_templates", PinnedTemplateVersionDirName));
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            var xdgData = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (string.IsNullOrWhiteSpace(xdgData))
            {
                var home = ResolveUserHomeDirectory();
                if (!string.IsNullOrWhiteSpace(home))
                {
                    xdgData = Path.Combine(home, ".local", "share");
                }
            }

            if (!string.IsNullOrWhiteSpace(xdgData))
            {
                return Path.GetFullPath(Path.Combine(xdgData, "godot", "export_templates", PinnedTemplateVersionDirName));
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            var home = ResolveUserHomeDirectory();
            if (!string.IsNullOrWhiteSpace(home))
            {
                return Path.GetFullPath(Path.Combine(home, "Library", "Application Support", "Godot", "export_templates", PinnedTemplateVersionDirName));
            }
        }

        return PalUserIsolation.ResolveGodotExportTemplateDirectory();
    }

    private static string? ResolveUserHomeDirectory()
    {
        var envHome = OperatingSystem.IsWindows()
            ? Environment.GetEnvironmentVariable("USERPROFILE")
            : Environment.GetEnvironmentVariable("HOME");
        if (!string.IsNullOrWhiteSpace(envHome))
        {
            return envHome;
        }

        var fallback = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(fallback) ? null : fallback;
    }

    private static string? GetEnvOrFallback(string envVar, Func<string> fallback)
    {
        var value = Environment.GetEnvironmentVariable(envVar);
        if (!string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        var resolved = fallback();
        return string.IsNullOrWhiteSpace(resolved) ? null : resolved;
    }

    private static string? FindExecutableInDir(string dir, string baseName)
    {
        if (!Directory.Exists(dir))
        {
            return null;
        }

        string[] candidateNames = OperatingSystem.IsWindows()
            ? [$"{baseName}.exe", $"{baseName}.cmd", $"{baseName}.bat"]
            : [baseName];

        foreach (var name in candidateNames)
        {
            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    internal static bool TryParseJavaVersion(string output, out int majorVersion, out string rawVersion)
    {
        majorVersion = 0;
        rawVersion = string.Empty;

        if (string.IsNullOrWhiteSpace(output))
        {
            return false;
        }

        var match = JavaVersionRegex().Match(output);
        if (!match.Success)
        {
            return false;
        }

        var majorStr = match.Groups["major"].Value;
        rawVersion = match.Groups["full"].Value;
        return int.TryParse(majorStr, NumberStyles.None, CultureInfo.InvariantCulture, out majorVersion);
    }

    [GeneratedRegex(@"version\s+""(?<full>(?:1\.)?(?<major>\d+)[^""]*)""", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex JavaVersionRegex();
}
