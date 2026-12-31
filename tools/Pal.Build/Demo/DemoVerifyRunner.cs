using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Pal.Build.Cli;
using Pal.Build.Core;
using Pal.Build.Testing;

namespace Pal.Build.Demo;

public sealed record DemoVerifyScenarioSummary(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("passed")] bool Passed,
    [property: JsonPropertyName("detail")] string? Detail = null,
    [property: JsonPropertyName("durationMs")] double? DurationMs = null);

public sealed record DemoVerifySummaryPayload(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("total")] int Total,
    [property: JsonPropertyName("passed")] int Passed,
    [property: JsonPropertyName("failed")] int Failed,
    [property: JsonPropertyName("scenarios")] IReadOnlyList<DemoVerifyScenarioSummary>? Scenarios,
    [property: JsonPropertyName("error")] string? Error = null);

public static partial class DemoVerifyRunner
{
    public const string SummaryPrefix = "PAL_DEMO_VERIFY_SUMMARY=";
    public const string OkPrefix = "PAL_DEMO_VERIFY_OK:";
    public const string FailPrefix = "PAL_DEMO_VERIFY_FAIL:";
    public const int DefaultTimeoutSeconds = 120;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
    };
    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex AnsiEscapeRegex();

    [GeneratedRegex(@"(?m)^\s*(FATAL:|Unhandled exception\b)|Unhandled exception\.", RegexOptions.CultureInvariant)]
    private static partial Regex FatalDiagnosticRegex();

    public static async Task RunAsync(
        PalCommandContext ctx,
        string? godotPath,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        if (timeoutSeconds is < 1 or > 1800)
        {
            throw new InvalidOperationException($"--timeout-seconds must be between 1 and 1800 (got {timeoutSeconds}).");
        }

        var repoRoot = Path.GetFullPath(ctx.RepoRoot);
        var demoDir = Path.Combine(repoRoot, "samples", "Pal.Rpg.Demo");
        var demoCsproj = Path.Combine(demoDir, "Pal.Rpg.Demo.csproj");
        var demoProjectGodot = Path.Combine(demoDir, "project.godot");

        if (!File.Exists(demoCsproj) || !File.Exists(demoProjectGodot))
        {
            throw new FileNotFoundException("Pal.Rpg.Demo project files not found under samples/Pal.Rpg.Demo/.");
        }

        Directory.CreateDirectory(ctx.ArtifactsDir);
        var redactor = PalEnvironment.CreatePathRedactor(repoRoot);
        string Sanitize(string text) => redactor.RedactText(AnsiEscapeRegex().Replace(text, string.Empty));

        using var engineLock = PalLockManager.AcquireEngineLock(repoRoot, "demo-verify");

        var (godotExe, godotVersion) = await GodotToolchain.ResolveReadyGodotBinaryAsync(
            godotPath,
            repoRoot,
            cancellationToken).ConfigureAwait(false);
        var isolatedEnv = PalUserIsolation.GetIsolatedUserEnv(repoRoot, godotExe: godotExe);

        await BuildDemoProjectAsync(ctx, demoDir, demoCsproj, timeoutSeconds, Sanitize, cancellationToken).ConfigureAwait(false);
        await ExecuteHeadlessVerificationAsync(ctx, demoDir, godotExe, godotVersion, isolatedEnv, timeoutSeconds, Sanitize, cancellationToken).ConfigureAwait(false);
    }

    private static async Task BuildDemoProjectAsync(
        PalCommandContext ctx,
        string demoDir,
        string demoCsproj,
        int timeoutSeconds,
        Func<string, string> sanitize,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var buildTimeout = Math.Max(timeoutSeconds, 300);
        var buildResult = await ProcessRunner.RunCaptureWithTimeoutAsync(
            "dotnet",
            ["build", demoCsproj, "--disable-build-servers", "--nologo", "--verbosity", "quiet"],
            workingDirectory: demoDir,
            timeoutSeconds: buildTimeout,
            environmentOverrides: null,
            cancellationToken: cancellationToken,
            sanitizeDiagnostics: sanitize,
            killTreeOnTimeout: true).ConfigureAwait(false);
        sw.Stop();

        var sanitizedLog = sanitize(buildResult.StdOut + "\n" + buildResult.StdErr).Trim();
        File.WriteAllText(
            Path.Combine(ctx.ArtifactsDir, "demo-build.log"),
            sanitizedLog + "\n",
            Utf8NoBom);

        ctx.Steps.Add(new
        {
            name = "build-demo",
            status = buildResult.ExitCode == 0 ? "passed" : "failed",
            exitCode = buildResult.ExitCode,
            durationSec = sw.Elapsed.TotalSeconds,
        });

        if (buildResult.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Failed to build samples/Pal.Rpg.Demo/Pal.Rpg.Demo.csproj (exit {buildResult.ExitCode}).{(string.IsNullOrWhiteSpace(sanitizedLog) ? string.Empty : "\n" + sanitizedLog)}");
        }
    }

    private static async Task ExecuteHeadlessVerificationAsync(
        PalCommandContext ctx,
        string demoDir,
        string godotExe,
        string godotVersion,
        IReadOnlyDictionary<string, string> isolatedEnv,
        int timeoutSeconds,
        Func<string, string> sanitize,
        CancellationToken cancellationToken)
    {
        string[] godotArgs =
        [
            "--headless",
            "--audio-driver", "Dummy",
            "--path", demoDir,
            "--",
            "--verify-interaction",
        ];

        var envOverrides = isolatedEnv.ToDictionary(pair => pair.Key, pair => (string?)pair.Value, StringComparer.OrdinalIgnoreCase);

        var sw = Stopwatch.StartNew();
        CapturedProcessResult runResult;
        try
        {
            runResult = await ProcessRunner.RunCaptureWithTimeoutAsync(
                godotExe,
                godotArgs,
                workingDirectory: demoDir,
                timeoutSeconds: timeoutSeconds,
                environmentOverrides: envOverrides,
                cancellationToken: cancellationToken,
                sanitizeDiagnostics: sanitize,
                killTreeOnTimeout: true).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            sw.Stop();
            ctx.Steps.Add(new
            {
                name = "headless-demo-verify",
                status = "timeout",
                durationSec = sw.Elapsed.TotalSeconds,
            });
            File.WriteAllText(
                Path.Combine(ctx.ArtifactsDir, "demo-verify.log"),
                sanitize(ex.Message) + "\n",
                Utf8NoBom);
            throw new InvalidOperationException($"Pal.Rpg.Demo headless verification timed out after {timeoutSeconds}s (no retry).", ex);
        }
        sw.Stop();

        var sanitizedOut = sanitize(runResult.StdOut);
        var sanitizedErr = sanitize(runResult.StdErr);
        var combined = (sanitizedOut + "\n" + sanitizedErr).Trim();

        File.WriteAllText(
            Path.Combine(ctx.ArtifactsDir, "demo-verify.log"),
            combined + "\n",
            Utf8NoBom);

        var evaluation = EvaluateOutput(runResult.ExitCode, sanitizedOut, sanitizedErr);
        if (evaluation.Summary is not null)
        {
            ctx.Counts.Total = evaluation.Summary.Total;
            ctx.Counts.Passed = evaluation.Summary.Passed;
            ctx.Counts.Failed = evaluation.Summary.Failed;
            File.WriteAllText(
                Path.Combine(ctx.ArtifactsDir, "demo-verify-summary.json"),
                JsonSerializer.Serialize(evaluation.Summary, WriteJsonOptions) + "\n",
                Utf8NoBom);
        }

        ctx.Steps.Add(new
        {
            name = "headless-demo-verify",
            status = evaluation.IsPassed ? "passed" : (evaluation.IsScenarioFailure ? "failed" : "error"),
            exitCode = runResult.ExitCode,
            godotVersion,
            durationSec = sw.Elapsed.TotalSeconds,
        });

        if (!evaluation.IsPassed)
        {
            if (evaluation.IsScenarioFailure)
            {
                ctx.FailureStatusOverride = "failed";
            }

            throw new InvalidOperationException(evaluation.FailureMessage!);
        }

        var scenarioNames = string.Join(", ", evaluation.Summary!.Scenarios!.Select(s => s.Name));
        ctx.Io.StdOut.WriteLine(
            $"PASS demo-verify ({godotVersion}): {evaluation.Summary.Passed}/{evaluation.Summary.Total} scenarios passed [{scenarioNames}].");
    }

    private sealed record OutputEvaluation(
        bool IsPassed,
        bool IsScenarioFailure,
        DemoVerifySummaryPayload? Summary,
        string? FailureMessage);

    private static OutputEvaluation EvaluateOutput(int exitCode, string stdout, string stderr)
    {
        var stdoutLines = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var summaryLines = stdoutLines
            .Where(line => line.StartsWith(SummaryPrefix, StringComparison.Ordinal))
            .ToArray();

        DemoVerifySummaryPayload? summary = null;
        string? parseError = null;

        if (summaryLines.Length == 1)
        {
            var rawJson = summaryLines[0][SummaryPrefix.Length..].Trim();
            try
            {
                summary = JsonSerializer.Deserialize<DemoVerifySummaryPayload>(rawJson, ReadJsonOptions);
                if (summary is null)
                {
                    parseError = "Structured demo-verify summary JSON deserialized to null.";
                }
            }
            catch (JsonException ex)
            {
                parseError = $"Malformed structured demo-verify summary JSON: {ex.Message}";
            }
        }
        else if (summaryLines.Length > 1)
        {
            parseError = $"Expected exactly one '{SummaryPrefix}' line, found {summaryLines.Length}.";
        }

        var hasOkMarker = stdoutLines.Any(line => line.StartsWith(OkPrefix, StringComparison.Ordinal));
        var hasFailMarker = stdoutLines.Any(line => line.StartsWith(FailPrefix, StringComparison.Ordinal));
        var combined = stdout + "\n" + stderr;
        var anomalies = L1LogAnomalyScanner.FindAnomalies(combined);
        var hasFatalDiagnostic = anomalies.Count > 0 || FatalDiagnosticRegex().IsMatch(combined);

        if (summary is not null)
        {
            var scenarios = summary.Scenarios;
            var hasFailedScenario = !string.Equals(summary.Status, "passed", StringComparison.Ordinal)
                || summary.Failed > 0
                || (scenarios is not null && scenarios.Any(s => !s.Passed));

            if (hasFailedScenario)
            {
                var failedNames = scenarios is null
                    ? string.Empty
                    : string.Join(", ", scenarios.Where(s => !s.Passed).Select(s => $"{s.Name} ({s.Detail ?? "failed"})"));
                var detail = !string.IsNullOrWhiteSpace(failedNames)
                    ? failedNames
                    : summary.Error ?? $"status={summary.Status}, failed={summary.Failed}";
                return new OutputEvaluation(
                    IsPassed: false,
                    IsScenarioFailure: true,
                    Summary: summary,
                    FailureMessage: $"Pal.Rpg.Demo verification reported scenario failure (exit {exitCode}): {detail}");
            }

            if (summary.Total <= 0
                || scenarios is null
                || scenarios.Count != summary.Total
                || summary.Passed != summary.Total
                || summary.Failed != 0)
            {
                return new OutputEvaluation(
                    IsPassed: false,
                    IsScenarioFailure: false,
                    Summary: summary,
                    FailureMessage: $"Pal.Rpg.Demo verification summary counts are inconsistent (total={summary.Total}, passed={summary.Passed}, failed={summary.Failed}, scenarios={scenarios?.Count ?? 0}).");
            }
        }

        if (exitCode != 0)
        {
            return new OutputEvaluation(
                IsPassed: false,
                IsScenarioFailure: false,
                Summary: summary,
                FailureMessage: $"Pal.Rpg.Demo headless process exited with code {exitCode}.");
        }

        if (hasFatalDiagnostic)
        {
            return new OutputEvaluation(
                IsPassed: false,
                IsScenarioFailure: false,
                Summary: summary,
                FailureMessage: "Pal.Rpg.Demo headless output contained fatal engine/script diagnostics despite exit 0.");
        }

        if (parseError is not null)
        {
            return new OutputEvaluation(
                IsPassed: false,
                IsScenarioFailure: false,
                Summary: summary,
                FailureMessage: parseError);
        }

        if (summary is null)
        {
            return new OutputEvaluation(
                IsPassed: false,
                IsScenarioFailure: false,
                Summary: null,
                FailureMessage: $"Pal.Rpg.Demo headless process exited 0 without emitting '{SummaryPrefix}'.");
        }

        if (hasFailMarker || !hasOkMarker)
        {
            return new OutputEvaluation(
                IsPassed: false,
                IsScenarioFailure: false,
                Summary: summary,
                FailureMessage: $"Pal.Rpg.Demo headless process did not confirm '{OkPrefix}' cleanly (hasOk={hasOkMarker}, hasFail={hasFailMarker}).");
        }

        return new OutputEvaluation(
            IsPassed: true,
            IsScenarioFailure: false,
            Summary: summary,
            FailureMessage: null);
    }
}
