using System.CommandLine;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pal.Build.Cli;
using Pal.Build.Core;

namespace Pal.Build.Commands;

public sealed partial class OracleCommandModule : IPalCommandModule
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
    };

    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var oracleCommand = new Command(
            "oracle",
            "Out-of-repo Reference Oracle comparison, save sync, and L4 review contract tools.");

        RegisterStatus(oracleCommand, executor);
        RegisterSyncSave(oracleCommand, executor);
        RegisterComposeReview(oracleCommand, executor);
        RegisterValidateReview(oracleCommand, executor);
        RegisterRenderReview(oracleCommand, executor);

        rootCommand.Subcommands.Add(oracleCommand);
    }

    private static void RegisterStatus(Command oracleCommand, PalCommandExecutor executor)
    {
        var outDirOption = CreateOutDirOption();
        var cmd = new Command("status", "Verify out-of-repo Reference Oracle configuration and binary presence.");
        cmd.Options.Add(outDirOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var outDir = parseResult.GetValue(outDirOption);
            return executor.ExecuteAsync(
                parseResult,
                "oracle status",
                (ctx, _) =>
                {
                    RunOracleAction(ctx.RepoRoot, "status", outDir, rpgSourcePath: null, targetRpgName: "1.rpg", bundleManifest: null, ctx.Io.StdOut);
                    return Task.CompletedTask;
                },
                ct);
        });

        oracleCommand.Subcommands.Add(cmd);
    }

    private static void RegisterSyncSave(Command oracleCommand, PalCommandExecutor executor)
    {
        var outDirOption = CreateOutDirOption();
        var rpgSourceOption = new Option<string?>("--rpg-source")
        {
            Description = "Path to source .RPG save anchor file.",
        };
        var targetRpgNameOption = new Option<string>("--target-rpg-name")
        {
            Description = "Target RPG save slot filename matching ^[1-5]\\.rpg$ (default: 1.rpg).",
            DefaultValueFactory = _ => "1.rpg",
        };

        var cmd = new Command("sync-save", "Copy an .RPG save anchor into the out-of-repo Reference Oracle directory.");
        cmd.Options.Add(outDirOption);
        cmd.Options.Add(rpgSourceOption);
        cmd.Options.Add(targetRpgNameOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var outDir = parseResult.GetValue(outDirOption);
            var rpgSource = parseResult.GetValue(rpgSourceOption);
            var targetRpgName = parseResult.GetValue(targetRpgNameOption) ?? "1.rpg";
            return executor.ExecuteAsync(
                parseResult,
                "oracle sync-save",
                (ctx, _) =>
                {
                    RunOracleAction(ctx.RepoRoot, "sync-save", outDir, rpgSource, targetRpgName, bundleManifest: null, ctx.Io.StdOut);
                    return Task.CompletedTask;
                },
                ct);
        });

        oracleCommand.Subcommands.Add(cmd);
    }

    private static void RegisterComposeReview(Command oracleCommand, PalCommandExecutor executor)
    {
        var outDirOption = CreateOutDirOption();
        var bundleManifestOption = new Option<string?>("--bundle-manifest")
        {
            Description = "Path to checkpoint-manifest.json.",
        };

        var cmd = new Command("compose-review", "Generate l4-review-template.json (schemaVersion=1) from checkpoint-manifest.json.");
        cmd.Options.Add(outDirOption);
        cmd.Options.Add(bundleManifestOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var outDir = parseResult.GetValue(outDirOption);
            var bundleManifest = parseResult.GetValue(bundleManifestOption);
            return executor.ExecuteAsync(
                parseResult,
                "oracle compose-review",
                (ctx, _) =>
                {
                    RunOracleAction(ctx.RepoRoot, "compose-review", outDir, rpgSourcePath: null, targetRpgName: "1.rpg", bundleManifest, ctx.Io.StdOut);
                    return Task.CompletedTask;
                },
                ct);
        });

        oracleCommand.Subcommands.Add(cmd);
    }

    private static void RegisterValidateReview(Command oracleCommand, PalCommandExecutor executor)
    {
        var reportOption = new Option<string>("--report")
        {
            Description = "Path to L4 review JSON report to validate.",
            Required = true,
        };

        var cmd = new Command("validate-review", "Validate an L4 visual review JSON report against L4ReviewContract.");
        cmd.Options.Add(reportOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var reportPath = parseResult.GetValue(reportOption)!;
            return executor.ExecuteAsync(
                parseResult,
                "oracle validate-review",
                (ctx, _) =>
                {
                    if (!File.Exists(reportPath))
                    {
                        throw new FileNotFoundException($"L4 review report not found: {reportPath}", reportPath);
                    }

                    using var doc = JsonDocument.Parse(File.ReadAllText(reportPath, Encoding.UTF8));
                    var check = L4ReviewContract.Validate(doc.RootElement);
                    if (!check.Valid)
                    {
                        throw new InvalidOperationException($"Invalid L4 review report: {string.Join("; ", check.Errors)}");
                    }

                    ctx.Io.StdOut.WriteLine(
                        $"L4 review report valid: P0={check.Counts.P0}, P1={check.Counts.P1}, " +
                        $"P2={check.Counts.P2}, Exempt={check.Counts.Exempt}, p0P1Zeroed={check.Counts.P0P1Zeroed}");
                    return Task.CompletedTask;
                },
                ct);
        });

        oracleCommand.Subcommands.Add(cmd);
    }

    private static void RegisterRenderReview(Command oracleCommand, PalCommandExecutor executor)
    {
        var reportOption = new Option<string>("--report")
        {
            Description = "Path to L4 review JSON report to validate and render as sanitized Markdown.",
            Required = true,
        };
        var markdownOutOption = new Option<string?>("--markdown-out")
        {
            Description = "Optional file path to write rendered Markdown (defaults to stdout).",
        };

        var cmd = new Command("render-review", "Validate an L4 review JSON report and render sanitized Markdown.");
        cmd.Options.Add(reportOption);
        cmd.Options.Add(markdownOutOption);

        cmd.SetAction((parseResult, ct) =>
        {
            var reportPath = parseResult.GetValue(reportOption)!;
            var markdownOut = parseResult.GetValue(markdownOutOption);
            return executor.ExecuteAsync(
                parseResult,
                "oracle render-review",
                (ctx, _) =>
                {
                    if (!File.Exists(reportPath))
                    {
                        throw new FileNotFoundException($"L4 review report not found: {reportPath}", reportPath);
                    }

                    using var doc = JsonDocument.Parse(File.ReadAllText(reportPath, Encoding.UTF8));
                    var markdown = L4ReviewContract.FormatMarkdown(doc.RootElement);
                    if (!string.IsNullOrWhiteSpace(markdownOut))
                    {
                        var fullOut = Path.GetFullPath(markdownOut);
                        var parent = Path.GetDirectoryName(fullOut);
                        if (!string.IsNullOrWhiteSpace(parent))
                        {
                            Directory.CreateDirectory(parent);
                        }

                        File.WriteAllText(fullOut, markdown, Utf8NoBom);
                    }
                    else
                    {
                        ctx.Io.StdOut.Write(markdown);
                    }

                    return Task.CompletedTask;
                },
                ct);
        });

        oracleCommand.Subcommands.Add(cmd);
    }

    private static Option<string?> CreateOutDirOption()
    {
        return new Option<string?>("--out-dir")
        {
            Description = "Output directory under gitignored .artifacts/ (default: .artifacts/oracle-review).",
        };
    }

    private static void RunOracleAction(
        string repoRoot,
        string action,
        string? outDir,
        string? rpgSourcePath,
        string targetRpgName,
        string? bundleManifest,
        TextWriter stdout)
    {
        var fullRepoRoot = Path.GetFullPath(repoRoot);
        var artifactsRoot = Path.Combine(fullRepoRoot, ".artifacts");
        var resolvedOut = !string.IsNullOrWhiteSpace(outDir)
            ? (Path.IsPathRooted(outDir) ? Path.GetFullPath(outDir) : Path.GetFullPath(Path.Combine(fullRepoRoot, outDir)))
            : Path.Combine(artifactsRoot, "oracle-review");

        if (!IsPathInside(resolvedOut, artifactsRoot))
        {
            throw new InvalidOperationException("oracle --out-dir must reside under gitignored .artifacts/.");
        }

        var oracleDir = AssertValidOutOfRepoOracleDir(fullRepoRoot);

        switch (action)
        {
            case "sync-save":
                if (string.IsNullOrWhiteSpace(rpgSourcePath) || !File.Exists(rpgSourcePath))
                {
                    throw new InvalidOperationException("sync-save requires an existing --rpg-source (.RPG save anchor).");
                }

                if (!TargetRpgNameRegex().IsMatch(targetRpgName))
                {
                    throw new InvalidOperationException($"TargetRpgName must match ^[1-5]\\.rpg$, got '{targetRpgName}'.");
                }

                break;

            case "compose-review":
                if (string.IsNullOrWhiteSpace(bundleManifest) || !File.Exists(bundleManifest))
                {
                    throw new InvalidOperationException("compose-review requires an existing --bundle-manifest (checkpoint-manifest.json).");
                }

                break;
        }

        var ownerLabel = $"reference-oracle-{action}";
        using var engineLock = PalLockManager.AcquireEngineLock(fullRepoRoot, ownerLabel);
        using var oracleLock = PalLockManager.AcquireReferenceOracleLock(fullRepoRoot, ownerLabel);

        switch (action)
        {
            case "status":
            {
                var hasExe = Directory
                    .EnumerateFiles(oracleDir, "*", SearchOption.TopDirectoryOnly)
                    .Any(f => Path.GetFileName(f).Contains("sdlpal", StringComparison.OrdinalIgnoreCase));
                var hasExeText = hasExe ? "true" : "false";
                stdout.WriteLine($"Reference Oracle ready: configured=true; outsideRepo=true; runnerBinaryDetected={hasExeText} (private path omitted)");
                break;
            }

            case "sync-save":
            {
                var destPath = Path.Combine(oracleDir, targetRpgName);
                File.Copy(rpgSourcePath!, destPath, overwrite: true);
                stdout.WriteLine($"Reference Oracle save anchor synced to slot '{targetRpgName}' (private path omitted).");
                break;
            }

            case "compose-review":
            {
                Directory.CreateDirectory(resolvedOut);
                using var bundleDoc = JsonDocument.Parse(File.ReadAllText(bundleManifest!, Encoding.UTF8));
                var bundle = bundleDoc.RootElement;

                var anchors = new List<Dictionary<string, object?>>();
                if (TryGetPropertyCaseInsensitive(bundle, "Checkpoints", out var checkpointsProp) &&
                    checkpointsProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var cp in checkpointsProp.EnumerateArray())
                    {
                        anchors.Add(new Dictionary<string, object?>
                        {
                            ["anchorId"] = GetStringCaseInsensitive(cp, "CheckpointId"),
                            ["segment"] = GetStringCaseInsensitive(cp, "SegmentName"),
                            ["frameName"] = GetStringCaseInsensitive(cp, "FrameName"),
                            ["godotFramePath"] = GetStringCaseInsensitive(cp, "ScreenshotPath"),
                            ["visual"] = "pending",
                            ["state"] = "pending",
                            ["audio"] = "pending",
                            ["verdict"] = "pending",
                        });
                    }
                }

                var relManifest = Path.GetRelativePath(fullRepoRoot, Path.GetFullPath(bundleManifest!)).Replace('\\', '/');
                var commitSha = GetStringCaseInsensitive(bundle, "CommitSha");

                var template = new Dictionary<string, object?>
                {
                    ["schemaVersion"] = 1,
                    ["bundleManifest"] = relManifest,
                    ["commitSha"] = commitSha,
                    ["reviewedAtUtc"] = DateTime.UtcNow.ToString("O"),
                    ["anchorsChecked"] = anchors,
                    ["findings"] = Array.Empty<object>(),
                    ["summary"] = new Dictionary<string, object?>
                    {
                        ["p0Count"] = 0,
                        ["p1Count"] = 0,
                        ["p2Count"] = 0,
                        ["exemptCount"] = 0,
                        ["p0P1Zeroed"] = true,
                    },
                };

                var outFile = Path.Combine(resolvedOut, "l4-review-template.json");
                File.WriteAllText(outFile, JsonSerializer.Serialize(template, PrettyJsonOptions) + "\n", Utf8NoBom);
                stdout.WriteLine($"L4 review template written to .artifacts ({anchors.Count} checkpoint(s)).");
                break;
            }
        }
    }

    private static string AssertValidOutOfRepoOracleDir(string repoRoot)
    {
        var oracleDir = Environment.GetEnvironmentVariable("PAL_REFERENCE_RUNNER_DIR");
        if (string.IsNullOrWhiteSpace(oracleDir))
        {
            throw new InvalidOperationException(
                "PAL_REFERENCE_RUNNER_DIR is not set. Configure an out-of-repo Reference Oracle directory before running local Oracle comparison.");
        }

        var fullOracle = Path.GetFullPath(oracleDir);
        if (IsPathInside(fullOracle, repoRoot))
        {
            throw new InvalidOperationException(
                "PAL_REFERENCE_RUNNER_DIR must reside strictly OUTSIDE the repository root (reference/sdlpal/ is read-only and never executed).");
        }

        if (!Directory.Exists(fullOracle))
        {
            throw new InvalidOperationException(
                "PAL_REFERENCE_RUNNER_DIR directory does not exist (private path omitted).");
        }

        return fullOracle;
    }

    private static bool IsPathInside(string child, string parent)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var c = Path.TrimEndingDirectorySeparator(Path.GetFullPath(child));
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        return c.Equals(p, cmp) || c.StartsWith(p + Path.DirectorySeparatorChar, cmp);
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            if (obj.TryGetProperty(name, out value))
            {
                return true;
            }

            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static string GetStringCaseInsensitive(JsonElement obj, string name)
    {
        if (TryGetPropertyCaseInsensitive(obj, name, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    [GeneratedRegex(@"^[1-5]\.rpg$", RegexOptions.CultureInvariant)]
    private static partial Regex TargetRpgNameRegex();
}
