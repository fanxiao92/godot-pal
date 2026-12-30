using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Pal.Build.Core;

namespace Pal.Build.Arch;

internal sealed class HygieneViolationException(string code, string detail) : InvalidOperationException($"[hygiene:{code}] {detail}")
{
    public string Code { get; } = code;
}

public static class RepoHygieneChecker
{
    private static readonly Regex FenceStartRegex = new(@"^(`{3,}|~{3,})", RegexOptions.Compiled);
    private static readonly Regex HeadingLineRegex = new(@"^\s{0,3}#{1,6}\s+(.+?)\s*$", RegexOptions.Compiled);
    private static readonly Regex TrailingHashesRegex = new(@"\s+#+\s*$", RegexOptions.Compiled);
    private static readonly Regex InlineLinkTextRegex = new(@"\[([^\]]+)\]\([^)]+\)", RegexOptions.Compiled);
    private static readonly Regex AnchorTagRegex = new(@"<a\s+(?:id|name)=""([^""]+)""", RegexOptions.Compiled);
    private static readonly Regex MarkdownLinkRegex = new(@"\[[^\]]+\]\(([^)\s]+)\)", RegexOptions.Compiled);
    private static readonly Regex ExternalSchemeRegex = new(@"^(https?:|mailto:|file:|conversation:)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AgentsPointerRegex = new(@"`((?:docs/[^`\s]+\.md|CODING_STANDARDS\.md|ARCHITECTURE\.md|GLOSSARY\.md))`", RegexOptions.Compiled);
    private static readonly Regex PrivatePathRegex = new(
        @"(?:[A-Za-z]:[/\\]Users[/\\](?!explicit-user\b|Public\b|<)[A-Za-z0-9._-]+|(?<![A-Za-z0-9_:])/(?:Users|home)/(?!runner\b|ubuntu\b|user\b|<)[A-Za-z0-9._-]+/)",
        RegexOptions.Compiled);

    private static readonly Regex ArchiveDocExemptRegex = new(@"^docs/archive/.+/.+\.md$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex GeneratedDocRegex = new(@"^docs/generated/.+\.md$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex PsScriptRootRefRegex = new(@"Join-Path\s+\$PSScriptRoot\s+'([^'\$\*]+?\.(?:ps1|psm1))'", RegexOptions.Compiled);
    private static readonly Regex PsScriptsRefRegex = new(@"'(scripts/[^'\$\*]+?\.(?:ps1|psm1))'", RegexOptions.Compiled);
    private static readonly Regex ProcessPrivacyRegex = new(@"\b(?:Win32_Process|wmic)\b|(?<!\bSystem)\.\s*CommandLine\b|\.\s*ParentProcessId\b", RegexOptions.Compiled);

    private static readonly Regex SymlinkCreateRegex = new(@"CreateSymbolicLink", RegexOptions.Compiled);
    private static readonly Regex DirectoryDeleteRegex = new(@"Directory\.Delete\s*\(", RegexOptions.Compiled);
    private static readonly Regex IsWindowsGuardRegex = new(@"OperatingSystem\.IsWindows\s*\(", RegexOptions.Compiled);
    private static readonly HashSet<string> BuildOutputDirs = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".godot" };
    private static readonly HashSet<string> LiteralScanExcludedDirs = new(BuildOutputDirs, StringComparer.OrdinalIgnoreCase) { ".artifacts", "TestResults" };

    private static readonly Regex ForbiddenTrackedAsset1 = new(@"^data/raw/(?!README\.md$|\.gitkeep$).+", RegexOptions.Compiled);
    private static readonly Regex ForbiddenTrackedAsset2 = new(@"^data/extracted/", RegexOptions.Compiled);
    private static readonly Regex ForbiddenTrackedAsset3 = new(@"^src/Pal\.Game/Assets/", RegexOptions.Compiled);
    private static readonly Regex ForbiddenTrackedAsset4 = new(@"\.(?:mkf|slf|rpg|avi|ogv|pck|dmp)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ForbiddenTrackedAsset5 = new(@"(?:^|/)(?:m\.msg|word\.dat)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ForbiddenTrackedAsset6 = new(@"^[^/]+\.(?:png|jpg|jpeg)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex TrackedSourcePrivateScanExt = new(@"\.(?:cs|ps1|psm1|psd1|json|cfg|yml|yaml|ts|mjs|csproj|sln)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex BomCheckExt = new(@"\.(cs|ps1|psm1|ts|mjs|json|md)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ReferenceSdlpalRegex = new(@"reference[/\\]sdlpal", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex WorkflowOracleOrRefRegex = new(
        @"Compare-ReferenceOracle(?:\.ps1)?|\bmake\s+oracle\b|Pal\.Cli[^\r\n]*\boracle\b|PAL_REFERENCE_RUNNER_DIR|reference[/\\]sdlpal",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex GameProjTestSdkRegex = new(@"gdUnit4|Microsoft\.NET\.Test\.Sdk|\bxunit\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex CloudAiSdkRegex = new(@"PackageReference\s+Include=""(?:OpenAI|Anthropic|Azure\.AI|Google\.GenAI)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex TscnObserverScriptRegex = new(@"\[ext_resource\s+type=""Script""\s+path=""res://(Tests/[^""]+\.cs)""\s+id=""1""\]", RegexOptions.Compiled);
    private static readonly Regex EnsureMountedRegex = new(@"GameProjectMount\.EnsureMounted\s*\(", RegexOptions.Compiled);
    private static readonly Regex TestSuiteAttrRegex = new(@"\[TestSuite\b", RegexOptions.Compiled);
    private static readonly Regex TestCategoryAttrRegex = new(@"\[TestCategory\s*\(", RegexOptions.Compiled);
    private static readonly Regex DrivePathRegex = new(@"(?<![A-Za-z0-9_])[A-Za-z]:[/\\]", RegexOptions.Compiled);
    private static readonly Regex TreatNoTestsAsErrorRegex = new(@"<TreatNoTestsAsError>\s*true\s*</TreatNoTestsAsError>", RegexOptions.Compiled);
    private static readonly Regex FailSkipsRegex = new(@"<FailSkips>\s*true\s*</FailSkips>", RegexOptions.Compiled);

    private static readonly Regex E2eActionRegex = new(@"^(\s*)-\s+action:\s*([A-Za-z0-9_]+)\s*$", RegexOptions.Compiled);
    private static readonly Regex E2eBattleGoalRegex = new(@"^\s*battleGoal:\s*""?([A-Za-z0-9_-]+)""?\s*(?:#.*)?$", RegexOptions.Compiled);
    private static readonly Regex E2eWonConditionRegex = new(@"^\s*condition:\s*.*\b(?:worldBattle|battle)\.lastOutcome\s*==\s*Won\b", RegexOptions.Compiled);
    private static readonly Regex E2eBattleActiveConditionRegex = new(@"^\s*condition:\s*.*\b(?:worldBattle|battle)\.active\b", RegexOptions.Compiled);
    private static readonly Regex E2eAutoBattleRegex = new(@"^\s*autoBattleOnEncounter:\s*true\b", RegexOptions.Compiled);
    private static readonly Regex MakefileShellFuncRegex = new(@"\$[\(\{]shell\b", RegexOptions.Compiled);
    private static readonly Regex MakefileShellOperatorRegex = new(@"&&|\|\||[;|><`]|\$\$\(", RegexOptions.Compiled);
    private static readonly Regex ReadmeNoAgentRegex = new(
        @"(?:AGENTS\.md|CODING_STANDARDS\.md|CLAUDE\.md|\.agents/|docs/agents/|SKILL\.md|\bwayfinder\b)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AdrFileNameRegex = new(@"^(\d{4})-.+\.md$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AdrDateRegex = new(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.Compiled);
    private static readonly Regex AdrSupersededByRegex = new(@"^ADR-(\d{4})$", RegexOptions.Compiled);
    private static readonly Regex MakeTargetRefRegex = new(@"`make\s+([A-Za-z0-9<][A-Za-z0-9_<>.-]*)(?:\s[^`]*)?`", RegexOptions.Compiled);
    private static readonly Regex MakefileTargetDefRegex = new(@"^([A-Za-z0-9][A-Za-z0-9_.-]*)\s*:(?!=)", RegexOptions.Compiled);
    private static readonly Regex MakefilePhonyRegex = new(@"^\.PHONY\s*:\s*(.+)$", RegexOptions.Compiled);
    private const int AgentsSoftMaxLines = 80;
    private const long AgentsSoftMaxBytes = 6 * 1024;
    private const int ArchPatrolPlaybookMaxLines = 60;
    private const long ArchPatrolPlaybookMaxBytes = 4 * 1024;
    private const int ArchPatrolCalibrationMaxEntries = 25;

    private static readonly string[] ArchPatrolPlaybookFiles =
    [
        "docs/agents/arch-patrol/scout/playbook.md",
        "docs/agents/arch-patrol/refactorer/playbook.md",
    ];

    private static readonly string[] ArchPatrolCalibrationSetFiles =
    [
        "docs/agents/arch-patrol/scout/false-positives.md",
        "docs/agents/arch-patrol/scout/true-positives.md",
        "docs/agents/arch-patrol/refactorer/false-positives.md",
        "docs/agents/arch-patrol/refactorer/true-positives.md",
    ];

    // Root-level entries are allowlisted on the Git boundary (tracked + non-ignored untracked):
    // one-off helper scripts accidentally left or committed at the repository root must fail here,
    // while .gitignore-ignored local directories/files (e.g. worktrees or local tools) are permitted.
    private static readonly HashSet<string> AllowedRootFiles = new(StringComparer.Ordinal)
    {
        ".editorconfig",
        ".env.local",
        ".gitattributes",
        ".gitignore",
        "AGENTS.md",
        "ARCHITECTURE.md",
        "CODING_STANDARDS.md",
        "GLOSSARY.md",
        "GodotPal.sln",
        "Makefile",
        "NuGet.Config",
        "README.md",
        "global.json",
    };

    private static readonly HashSet<string> AllowedRootDirectories = new(StringComparer.Ordinal)
    {
        ".agents",
        ".artifacts",
        ".claude",
        ".github",
        ".packages",
        "addons",
        "data",
        "docs",
        "reference",
        "src",
        "tabledata",
        "tests",
        "tools",
    };

    private static readonly string[] RetiredScripts =
    [
        "Test-M0.ps1",
        "Test-Unit.ps1",
        "Test-Range.ps1",
        "GameTestBatches.ps1",
        "Prepare-BattleContext.ps1",
        "Prepare-BattleData.ps1",
        "Prepare-GameScene.ps1",
        "Prepare-StoryPackage.ps1",
    ];

    private static readonly string[] RetiredDirectories =
    [
        "samples",
        "src/Pal.Game/Samples",
        "src/Pal.Core/Legacy",
        "tests/Pal.Game.Tests/Tests/Fixtures",
    ];

    private const string RetiredAssetRootLiteral = "res://Assets/" + "Pal";

    private static readonly string[] RetiredLiterals =
    [
        "Assets/" + "T3Real",
        "IncludeLegacy" + "Slices",
        "MountNative" + "Imports",
        "--story-" + "profile",
        "--dynamic-" + "profile",
        "--world-" + "manifest",
        RetiredAssetRootLiteral,
    ];

    private static readonly Regex RetiredLiteralRegex = new(
        string.Join('|', RetiredLiterals.Select(Regex.Escape)),
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex TestStagingDirectory = new(
        @"\Atests/(?:pal-fixture|repo-hygiene)-[0-9a-f]{32}(?:/|\z)",
        RegexOptions.Compiled | (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase | RegexOptions.CultureInvariant : RegexOptions.None));

    internal static bool IsTestStagingDirectory(string relativePath) => TestStagingDirectory.IsMatch(relativePath);

    private static readonly HashSet<string> ExcludedMdScanDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".godot",
        ".packages",
        ".artifacts",
        ".claude",
        "bin",
        "obj",
        "node_modules",
        "TestResults",
    };

    private static readonly HashSet<string> SdlpalBuildExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".o", ".obj", ".a", ".lib", ".dll", ".exe", ".so", ".dylib",
    };

    private static readonly HashSet<string> LiteralScanExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".ps1", ".psm1", ".psd1", ".yaml", ".yml", ".json", ".gd", ".tscn", ".tres", ".cfg", ".csproj", ".md",
    };

    private static async Task VerifyLfsAsync(string root, CancellationToken cancellationToken, Action<string, int>? processExited)
    {
        async Task<CapturedProcessResult> Git(string phase, params string[] args)
        {
            var result = await ProcessRunner.RunCaptureAsync("git", args, root, cancellationToken).ConfigureAwait(false);
            processExited?.Invoke(phase, result.ExitCode);
            return result;
        }

        // fsck --pointers reads a commit. When staging changes (including repairs),
        // check the proposed index instead of rejecting files from the old HEAD.
        var staged = await Git("git-diff-index", "diff", "--cached", "--quiet").ConfigureAwait(false);
        if (staged.ExitCode == 0)
        {
            var head = await ProcessRunner.RunCaptureAsync("git", ["rev-parse", "--verify", "--quiet", "HEAD"], root, cancellationToken)
                .ConfigureAwait(false);
            if (head.ExitCode == 0)
            {
                var fsck = await Git("git-lfs-fsck", "-c", "lfs.fetchexclude=reference/**", "lfs", "fsck", "--pointers", "--dry-run", "HEAD")
                    .ConfigureAwait(false);
                if (fsck.ExitCode != 0)
                {
                    throw new CheckProcessException("git-lfs-fsck", fsck.ExitCode,
                        $"[hygiene:lfs-storage] git lfs fsck failed: {fsck.StdOut}{fsck.StdErr}");
                }
            }
        }
        else if (staged.ExitCode == 1)
        {
            await CheckGrepAsync("git-grep-index", "lfs-storage", "Expected LFS pointers in the index",
                "grep", "--cached", "-L", "-e", @"^version https://git-lfs\.github\.com/spec/v1$", "--",
                ":(attr:filter=lfs)src", ":(attr:filter=lfs)tests", ":(attr:filter=lfs)tools").ConfigureAwait(false);
        }
        else
        {
            throw new CheckProcessException("git-diff-index", staged.ExitCode, $"git diff --cached failed with exit {staged.ExitCode}.");
        }

        // The build needs the actual files, while the index intentionally retains pointers.
        await CheckGrepAsync("git-grep-checkout", "lfs-checkout", "Unresolved Git LFS pointers in the working tree",
            "grep", "-l", "-e", "^version https://git-lfs", "--", "src", "tests", "tools").ConfigureAwait(false);

        async Task CheckGrepAsync(string phase, string code, string message, params string[] args)
        {
            var result = await Git(phase, args).ConfigureAwait(false);
            if (result.ExitCode == 0)
            {
                throw new HygieneViolationException(code, $"{message}: {result.StdOut.Trim()}");
            }

            if (result.ExitCode != 1)
            {
                throw new CheckProcessException(phase, result.ExitCode, $"git grep failed with exit {result.ExitCode}.");
            }
        }
    }

    public static async Task VerifyAsync(
        string repositoryRoot,
        bool allDocs = false,
        TextWriter? output = null,
        CancellationToken cancellationToken = default,
        Action<string, int>? processExited = null)
    {
        try
        {
            await VerifyCoreAsync(repositoryRoot, allDocs, output ?? TextWriter.Null, cancellationToken, processExited).ConfigureAwait(false);
        }
        catch (LinkedPathException ex)
        {
            throw new InvalidOperationException(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException("[hygiene:scan] Cannot safely inspect repository files.");
        }
    }

    private static async Task VerifyCoreAsync(
        string repositoryRoot,
        bool allDocs,
        TextWriter writer,
        CancellationToken cancellationToken,
        Action<string, int>? processExited)
    {
        var root = Path.GetFullPath(repositoryRoot);
        var failures = new List<string>();
        var headingSlugCache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        // 0. Git-boundary repository root entries allowlist (requires a valid Git repository).
        var (isValidGitRepo, _) = await CheckGitRootEntriesAsync(root, failures, cancellationToken).ConfigureAwait(false);

        // 1. No stray .uid files inside .gdignore-isolated directories under Godot projects.
        CheckGdignoreStrayUids(root, failures);

        // 2 & 3 & 7 & 8 & 11. Relative Markdown links, #anchor fragments, private paths, orphan doc reachability, tracked-asset isolation, reference/sdlpal read-only, UTF-8 no BOM.
        // Use the index to authorize the single documentation exception before resolving any links.
        var allowRawReadme = await CheckGitTrackedAndReferenceIsolationAsync(root, isValidGitRepo, failures, cancellationToken, processExited).ConfigureAwait(false);
        var docFiles = CollectMarkdownFiles(root, allDocs, allowRawReadme, out var reachabilityPool);
        var adjacency = CheckMarkdownLinksAndPrivatePaths(root, docFiles, allowRawReadme, headingSlugCache, failures);
        if (allDocs)
        {
            CheckOrphanDocs(root, reachabilityPool, adjacency, failures);
        }

        // 4. Literal script references, retired legacy scripts, and process privacy.
        var psFiles = CheckScriptsAndProcessPrivacy(root, failures);

        // 5. Cross-platform symlink cleanup guard.
        CheckUnsafeSymlinkDeletes(root, failures);

        // 6. Godot C# script .cs.uid pairing guard.
        CheckGodotCsUidPairing(root, failures);

        // 9 & 10. Project purity, standalone observer mount, [TestSuite] category, export_presets.cfg, *.runsettings.
        CheckProjectAndConfigInvariants(root, failures);

        // 12. E2E YAML battleGoal & walk_to deadlock contract guard.
        CheckE2eYamlContracts(root, failures);

        // 13. Retired legacy directories and retired M15 contract literals.
        CheckRetiredDirsAndLiterals(root, failures);

        // 14. Zero shell dialect in root Makefile recipes.
        CheckMakefilePortable(root, failures);

        // 15. Root README.md zero Agent Context intrusion.
        CheckReadmeNoAgent(root, failures);

        // 16. ADR frontmatter contract and docs/adr/README.md two-way alignment.
        var retiredAdrPaths = CheckAdrContracts(root, failures);

        // 17. Active docs backtick `make <target>` references match root Makefile targets.
        CheckMakeTargetReferences(root, docFiles, retiredAdrPaths, failures);

        // 18. Arch Patrol calibration hard budgets (prevent unbounded playbook/calibration bloat).
        CheckArchPatrolCalibrationBudgets(root, failures);

        // 19. Non-blocking soft WARN when AGENTS.md exceeds budget threshold.
        CheckAgentsBudgetWarning(root, writer);

        if (failures.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
        }

        writer.WriteLine($"PASS repo-hygiene: checked root entries, {docFiles.Count} markdown files, {psFiles.Count} script files, Godot .cs.uid pairs, and all .gdignore/asset/privacy/config guards.");
    }

    private static async Task<(CapturedProcessResult? Result, string? Error)> TryRunGitAsync(
        string root,
        IReadOnlyList<string> args,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await ProcessRunner.RunCaptureAsync("git", args, root, cancellationToken).ConfigureAwait(false);
            return (result, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, ex.Message);
        }
    }

    private static async Task<CapturedProcessResult?> TryRunRequiredGitAsync(
        string root,
        IReadOnlyList<string> args,
        string failureTag,
        string queryDescription,
        List<string> failures,
        CancellationToken cancellationToken)
    {
        var (result, error) = await TryRunGitAsync(root, args, cancellationToken).ConfigureAwait(false);
        if (result is null || result.ExitCode != 0)
        {
            var detail = result is null
                ? error
                : (string.IsNullOrWhiteSpace(result.StdErr) ? result.StdOut.Trim() : result.StdErr.Trim());
            var exitDesc = result is null ? "start-error" : $"exit {result.ExitCode}";
            failures.Add($"[{failureTag}] Git query failed ({queryDescription} {exitDesc}): {detail}");
            return null;
        }

        return result;
    }

    private static async Task<(bool IsValidGitRepo, IReadOnlyList<string> TrackedFiles)> CheckGitRootEntriesAsync(
        string root,
        List<string> failures,
        CancellationToken cancellationToken)
    {
        var gitMarker = Path.Combine(root, ".git");
        if (!Directory.Exists(gitMarker) && !File.Exists(gitMarker))
        {
            failures.Add("[hygiene:root-entries] Target directory is not a Git repository root (missing .git directory or worktree pointer file).");
            return (false, Array.Empty<string>());
        }

        var revParse = await TryRunRequiredGitAsync(
            root,
            ["-C", root, "rev-parse", "--is-inside-work-tree"],
            "hygiene:root-entries",
            "git rev-parse --is-inside-work-tree",
            failures,
            cancellationToken).ConfigureAwait(false);
        if (revParse is null)
        {
            return (false, Array.Empty<string>());
        }

        if (!string.Equals(revParse.StdOut.Trim(), "true", StringComparison.OrdinalIgnoreCase))
        {
            var detail = string.IsNullOrWhiteSpace(revParse.StdErr) ? revParse.StdOut.Trim() : revParse.StdErr.Trim();
            failures.Add($"[hygiene:root-entries] Target directory is not a valid Git work tree (git rev-parse --is-inside-work-tree returned '{detail}').");
            return (false, Array.Empty<string>());
        }

        var trackedRes = await TryRunRequiredGitAsync(
            root,
            ["-C", root, "ls-files", "-z"],
            "hygiene:root-entries",
            "git ls-files -z",
            failures,
            cancellationToken).ConfigureAwait(false);
        if (trackedRes is null)
        {
            return (false, Array.Empty<string>());
        }

        var untrackedRes = await TryRunRequiredGitAsync(
            root,
            ["-C", root, "ls-files", "--others", "--exclude-standard", "--directory", "--no-empty-directory", "-z"],
            "hygiene:root-entries",
            "git ls-files --others --exclude-standard",
            failures,
            cancellationToken).ConfigureAwait(false);
        if (untrackedRes is null)
        {
            return (false, Array.Empty<string>());
        }

        var trackedFiles = ParseNullDelimitedGitEntries(trackedRes.StdOut);
        var untrackedEntries = ParseNullDelimitedGitEntries(untrackedRes.StdOut);

        var observedRootFiles = new HashSet<string>(StringComparer.Ordinal);
        var observedRootDirs = new HashSet<string>(StringComparer.Ordinal);

        CollectTopLevelGitEntries(trackedFiles, observedRootFiles, observedRootDirs);
        CollectTopLevelGitEntries(untrackedEntries, observedRootFiles, observedRootDirs);

        foreach (var dirName in observedRootDirs.OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!AllowedRootDirectories.Contains(dirName))
            {
                failures.Add(
                    $"[hygiene:root-entries] Unexpected root directory: {dirName}; allowed: {string.Join(", ", AllowedRootDirectories.OrderBy(x => x, StringComparer.Ordinal))}");
            }
        }

        foreach (var fileName in observedRootFiles.OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!AllowedRootFiles.Contains(fileName))
            {
                failures.Add(
                    $"[hygiene:root-entries] Unexpected root file: {fileName}; one-off helper scripts do not belong at the repository root (allowed: {string.Join(", ", AllowedRootFiles.OrderBy(x => x, StringComparer.Ordinal))})");
            }
        }

        return (true, trackedFiles);
    }

    private static List<string> ParseNullDelimitedGitEntries(string nullDelimitedOutput)
    {
        var entries = new List<string>();
        var lastNull = nullDelimitedOutput.LastIndexOf('\0');
        if (lastNull < 0)
        {
            return entries;
        }

        foreach (var rawEntry in nullDelimitedOutput[..lastNull].Split('\0'))
        {
            if (!string.IsNullOrEmpty(rawEntry))
            {
                entries.Add(rawEntry.Replace('\\', '/'));
            }
        }

        return entries;
    }

    private static void CollectTopLevelGitEntries(
        IEnumerable<string> normalizedEntries,
        HashSet<string> rootFiles,
        HashSet<string> rootDirs)
    {
        foreach (var normalized in normalizedEntries)
        {
            var slashIdx = normalized.IndexOf('/');
            if (slashIdx >= 0)
            {
                var dirName = normalized[..slashIdx];
                if (!string.IsNullOrEmpty(dirName) && !string.Equals(dirName, ".git", StringComparison.Ordinal))
                {
                    rootDirs.Add(dirName);
                }
            }
            else if (!string.Equals(normalized, ".git", StringComparison.Ordinal))
            {
                rootFiles.Add(normalized);
            }
        }
    }

    private static void CheckGdignoreStrayUids(string root, List<string> failures)
    {
        foreach (var godotDir in new[] { "src/Pal.Game", "tests/Pal.Game.Tests" })
        {
            var projectRoot = Path.Combine(root, godotDir.Replace('/', Path.DirectorySeparatorChar));
            if (!IsScanDirectory(root, projectRoot))
            {
                continue;
            }

            foreach (var ignoreFile in EnumerateFilesPruned(
                root, projectRoot,
                f => string.Equals(Path.GetFileName(f), ".gdignore", StringComparison.OrdinalIgnoreCase),
                BuildOutputDirs))
            {
                var isolated = Path.GetDirectoryName(ignoreFile)!;
                foreach (var uid in EnumerateFilesPruned(
                    root, isolated,
                    f => f.EndsWith(".uid", StringComparison.OrdinalIgnoreCase),
                    BuildOutputDirs))
                {
                    var rel = RepoRootResolver.ConvertToRepoRelativePath(root, uid);
                    failures.Add($"[hygiene:stray-uid] Stray .uid inside .gdignore directory: {rel}");
                }
            }
        }
    }

    private static string DiagnosticPath(string relative)
        => relative.Length <= 140 && !relative.Any(char.IsControl) && !PrivatePathRegex.IsMatch(relative) ? relative : "<redacted>";

    private const string RawReadme = "data/raw/README.md";

    private static bool IsAssetPath(string relative) =>
        relative.Equals("data", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("data/", StringComparison.OrdinalIgnoreCase) ||
        relative.Equals("src/Pal.Game/Assets", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("src/Pal.Game/Assets/", StringComparison.OrdinalIgnoreCase);

    // Never probe a descendant before its parent. Exists alone conflates missing and broken links.
    internal static FileAttributes? ScanAttributes(string root, string path, bool allowRawReadme = false)
    {
        var relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException("[hygiene:linked-path] Scan path leaves the repository.");
        var normalized = relative.Replace(Path.DirectorySeparatorChar, '/');
        if ((IsAssetPath(normalized) && !(allowRawReadme && normalized == RawReadme)) ||
            TestStagingDirectory.IsMatch(normalized) ||
            (OperatingSystem.IsWindows() && normalized != "." && normalized.Split('/').Any(p => p.EndsWith('.') || p.EndsWith(' ') || p.Contains(':'))))
            throw new IOException("[hygiene:scan] Protected path.");
        var current = root;
        var attributes = ReadAttributes(current);
        if (relative == ".") return attributes;
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar))
        {
            if ((attributes & FileAttributes.Directory) != FileAttributes.Directory) return null;
            current = Path.Combine(current, segment);
            attributes = ReadAttributes(current);
        }
        return attributes;
    }

    private static FileAttributes? ReadAttributes(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            RejectLink(attributes);
            return attributes;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            if (new FileInfo(path).LinkTarget is not null) RejectLink(FileAttributes.ReparsePoint);
            return null;
        }
    }

    private static void RejectLink(FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new LinkedPathException();
    }

    private sealed class LinkedPathException : IOException
    {
        public LinkedPathException() : base("[hygiene:linked-path] Protected repository paths must not cross reparse points.") { }
    }

    private static bool IsScanDirectory(string root, string path) =>
        (ScanAttributes(root, path) & FileAttributes.Directory) == FileAttributes.Directory;

    internal static bool IsScanFile(string root, string path) =>
        (ScanAttributes(root, path) & FileAttributes.Directory) == 0;

    internal static IEnumerable<string> EnumerateFilesPruned(
        string root, string rootDir, Func<string, bool> filePredicate,
        HashSet<string>? excludedDirNames = null, bool markdownScan = false)
    {
        var stack = new Stack<string>();
        stack.Push(rootDir);
        while (stack.TryPop(out var directory))
        {
            if (!IsScanDirectory(root, directory)) throw new IOException("[hygiene:scan] Missing scan directory.");
            var isRepoRoot = string.Equals(directory, root, StringComparison.Ordinal);
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo)
                {
                    var relative = Path.GetRelativePath(root, entry.FullName).Replace(Path.DirectorySeparatorChar, '/');
                    if (excludedDirNames?.Contains(entry.Name) == true || relative == "src/Pal.Game/Assets" ||
                        (markdownScan && relative == "data") || TestStagingDirectory.IsMatch(relative)) continue;
                    RejectLink(entry.Attributes);
                    if (markdownScan && isRepoRoot && !AllowedRootDirectories.Contains(entry.Name)) continue;
                    if (!markdownScan || relative != "reference/sdlpal") stack.Push(entry.FullName);
                }
                else
                {
                    RejectLink(entry.Attributes);
                    if (markdownScan && isRepoRoot && !AllowedRootFiles.Contains(entry.Name)) continue;
                    if (filePredicate(entry.FullName)) yield return entry.FullName;
                }
            }
        }
    }

    private static IEnumerable<string> TopFiles(string root, string directory, string pattern)
    {
        foreach (var file in Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly))
        {
            if (!IsScanFile(root, file)) throw new IOException();
            yield return file;
        }
    }

    private static List<string> CollectMarkdownFiles(string root, bool allDocs, bool allowRawReadme, out HashSet<string> reachabilityPool)
    {
        var docFiles = new List<string>();
        var docSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pool = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        reachabilityPool = pool;

        void AddDoc(string fullPath, bool inReachabilityPool)
        {
            var full = Path.GetFullPath(fullPath);
            if (docSet.Add(full))
            {
                docFiles.Add(full);
            }

            if (inReachabilityPool)
            {
                pool.Add(full);
            }
        }

        foreach (var top in new[] { "AGENTS.md", "ARCHITECTURE.md", "CODING_STANDARDS.md", "GLOSSARY.md", "README.md", "docs/README.md" })
        {
            var p = Path.Combine(root, top.Replace('/', Path.DirectorySeparatorChar));
            if (IsScanFile(root, p))
            {
                AddDoc(p, inReachabilityPool: true);
            }
        }

        if (allDocs)
        {
            var rawReadme = Path.Combine(root, RawReadme);
            if (allowRawReadme && (ScanAttributes(root, rawReadme, allowRawReadme) & FileAttributes.Directory) == 0)
                AddDoc(rawReadme, inReachabilityPool: false);

            var docsRoot = Path.Combine(root, "docs");
            if (IsScanDirectory(root, docsRoot))
            {
                foreach (var f in EnumerateFilesPruned(root, docsRoot, f => f.EndsWith(".md", StringComparison.OrdinalIgnoreCase)))
                {
                    AddDoc(f, inReachabilityPool: true);
                }
            }

            foreach (var file in EnumerateFilesPruned(root, root, f => f.EndsWith(".md", StringComparison.OrdinalIgnoreCase),
                         ExcludedMdScanDirs, markdownScan: true))
            {
                AddDoc(file, inReachabilityPool: false);
            }
        }
        else
        {
            foreach (var sub in new[] { "docs/agents", "docs/adr", "docs/testing", "docs/design" })
            {
                var subDir = Path.Combine(root, sub.Replace('/', Path.DirectorySeparatorChar));
                if (IsScanDirectory(root, subDir))
                {
                    foreach (var f in TopFiles(root, subDir, "*.md"))
                    {
                        AddDoc(f, inReachabilityPool: true);
                    }
                }
            }
        }

        return docFiles;
    }

    private static Dictionary<string, HashSet<string>> CheckMarkdownLinksAndPrivatePaths(
        string root,
        List<string> docFiles,
        bool allowRawReadme,
        Dictionary<string, HashSet<string>> headingSlugCache,
        List<string> failures)
    {
        var adjacency = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var doc in docFiles)
        {
            var dir = Path.GetDirectoryName(doc)!;
            var relDoc = RepoRootResolver.ConvertToRepoRelativePath(root, doc);
            var rawText = File.ReadAllText(doc, Encoding.UTF8);

            // Stop before link diagnostics can echo the same private target.
            if (PrivatePathRegex.IsMatch(rawText))
                throw new HygieneViolationException("private-path", $"{DiagnosticPath(relDoc)} contains a machine-specific user path.");

            if (!ArchiveDocExemptRegex.IsMatch(relDoc) &&
                rawText.Contains(RetiredAssetRootLiteral, StringComparison.OrdinalIgnoreCase))
            {
                failures.Add($"[hygiene:retired-literal] {relDoc} references retired virtual asset root literal '{RetiredAssetRootLiteral}'");
            }

            var text = StripFencedCodeBlocks(rawText);
            var edges = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            adjacency[doc] = edges;

            foreach (Match m in MarkdownLinkRegex.Matches(text))
            {
                var rawTarget = m.Groups[1].Value;
                if (ExternalSchemeRegex.IsMatch(rawTarget))
                {
                    continue;
                }

                var hashIdx = rawTarget.IndexOf('#');
                var filePart = hashIdx >= 0 ? rawTarget[..hashIdx] : rawTarget;
                var anchorPart = hashIdx >= 0 ? rawTarget[(hashIdx + 1)..] : string.Empty;

                string resolved;
                bool isFile = true;
                if (string.IsNullOrEmpty(filePart))
                {
                    resolved = doc;
                }
                else
                {
                    resolved = Path.GetFullPath(Path.Combine(dir, filePart));
                    var attributes = ScanAttributes(root, resolved, allowRawReadme);
                    if (attributes is null)
                    {
                        failures.Add($"[hygiene:broken-link] {relDoc} -> {rawTarget}");
                        continue;
                    }

                    isFile = (attributes & FileAttributes.Directory) == 0;
                    if (isFile && resolved.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                    {
                        edges.Add(resolved);
                    }
                }

                if (!string.IsNullOrEmpty(anchorPart) &&
                    isFile && resolved.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                {
                    var decodedAnchor = Uri.UnescapeDataString(anchorPart).ToLowerInvariant();
                    var slugs = GetMarkdownHeadingSlugs(resolved, headingSlugCache);
                    if (!slugs.Contains(decodedAnchor))
                    {
                        failures.Add($"[hygiene:broken-anchor] {relDoc} -> {rawTarget} (anchor '#{anchorPart}' not found)");
                    }
                }
            }

            if (string.Equals(relDoc, "AGENTS.md", StringComparison.OrdinalIgnoreCase))
            {
                foreach (Match bm in AgentsPointerRegex.Matches(text))
                {
                    var targetPath = bm.Groups[1].Value;
                    var resolvedBacktick = Path.GetFullPath(Path.Combine(dir, targetPath));
                    if (ScanAttributes(root, resolvedBacktick, allowRawReadme) is null)
                    {
                        failures.Add($"[hygiene:broken-pointer] {relDoc} references missing file '{targetPath}'");
                    }
                }
            }
        }

        return adjacency;
    }

    private static void CheckOrphanDocs(
        string root,
        HashSet<string> reachabilityPool,
        Dictionary<string, HashSet<string>> adjacency,
        List<string> failures)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();

        foreach (var entryRel in new[] { "AGENTS.md", "README.md", "ARCHITECTURE.md", "docs/README.md" })
        {
            var entryFull = Path.GetFullPath(Path.Combine(root, entryRel.Replace('/', Path.DirectorySeparatorChar)));
            if (IsScanFile(root, entryFull) && visited.Add(entryFull))
            {
                queue.Enqueue(entryFull);
            }
        }

        while (queue.Count > 0)
        {
            var curr = queue.Dequeue();
            if (adjacency.TryGetValue(curr, out var neighbors))
            {
                foreach (var next in neighbors)
                {
                    if (visited.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }
        }

        foreach (var doc in reachabilityPool)
        {
            if (visited.Contains(doc))
            {
                continue;
            }

            var rel = RepoRootResolver.ConvertToRepoRelativePath(root, doc);
            if (ArchiveDocExemptRegex.IsMatch(rel))
            {
                continue;
            }

            if (GeneratedDocRegex.IsMatch(rel) && !string.Equals(rel, "docs/generated/capabilities-ledger.md", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            failures.Add($"[hygiene:orphan-doc] Unreachable active markdown document: {rel} (link it from AGENTS.md, README.md, ARCHITECTURE.md, or docs/README.md)");
        }
    }

    private static List<string> CheckScriptsAndProcessPrivacy(string root, List<string> failures)
    {
        var psFiles = new List<string>();
        var palFile = Path.Combine(root, "pal.ps1");
        if (IsScanFile(root, palFile))
        {
            psFiles.Add(palFile);
        }

        var scriptsDir = Path.Combine(root, "scripts");
        if (IsScanDirectory(root, scriptsDir))
        {
            foreach (var retired in RetiredScripts)
            {
                if (IsScanFile(root, Path.Combine(scriptsDir, retired)))
                {
                    failures.Add($"[hygiene:retired-script] Retired script must not reappear in scripts/: {retired}");
                }
            }

            foreach (var f in EnumerateFilesPruned(root, scriptsDir, _ => true))
            {
                var ext = Path.GetExtension(f);
                if (string.Equals(ext, ".ps1", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ext, ".psm1", StringComparison.OrdinalIgnoreCase))
                {
                    psFiles.Add(f);
                }
            }
        }

        foreach (var psFile in psFiles)
        {
            var psDir = Path.GetDirectoryName(psFile)!;
            var relPs = RepoRootResolver.ConvertToRepoRelativePath(root, psFile);
            var lines = File.ReadAllLines(psFile, Encoding.UTF8);

            foreach (var line in lines)
            {
                if (line.TrimStart().StartsWith('#'))
                {
                    continue;
                }

                foreach (Match m in PsScriptRootRefRegex.Matches(line))
                {
                    var target = m.Groups[1].Value;
                    var resolved = Path.GetFullPath(Path.Combine(psDir, target));
                    if (!IsScanFile(root, resolved))
                    {
                        failures.Add($"[hygiene:missing-script-ref] {relPs} -> $PSScriptRoot/{target}");
                    }
                }

                foreach (Match m in PsScriptsRefRegex.Matches(line))
                {
                    var target = m.Groups[1].Value;
                    var resolved = Path.GetFullPath(Path.Combine(root, target));
                    if (!IsScanFile(root, resolved))
                    {
                        failures.Add($"[hygiene:missing-script-ref] {relPs} -> {target}");
                    }
                }

                if (ProcessPrivacyRegex.IsMatch(line))
                {
                    failures.Add($"[hygiene:process-privacy] {relPs} inspects external process CommandLine/ParentProcessId/Win32_Process; Godot checks may inspect PID/Name only.");
                }
            }
        }

        // Also enforce process privacy in Pal.Build C# sources.
        var cliDir = Path.Combine(root, "tools", "Pal.Build");
        if (IsScanDirectory(root, cliDir))
        {
            foreach (var cs in EnumerateFilesPruned(root, cliDir, f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase), BuildOutputDirs))
            {
                var relCs = RepoRootResolver.ConvertToRepoRelativePath(root, cs);
                if (string.Equals(relCs, "tools/Pal.Build/Arch/RepoHygieneChecker.cs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (var line in File.ReadAllLines(cs, Encoding.UTF8))
                {
                    if (line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (ProcessPrivacyRegex.IsMatch(line))
                    {
                        failures.Add($"[hygiene:process-privacy] {relCs} inspects external process CommandLine/ParentProcessId/Win32_Process; Godot checks may inspect PID/Name only.");
                        break;
                    }
                }
            }
        }

        return psFiles;
    }

    private static void CheckUnsafeSymlinkDeletes(string root, List<string> failures)
    {
        var testsDir = Path.Combine(root, "tests");
        if (!IsScanDirectory(root, testsDir))
        {
            return;
        }

        foreach (var cs in EnumerateFilesPruned(root, testsDir, f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase), BuildOutputDirs))
        {
            if (string.Equals(Path.GetFileName(cs), "GameProjectMount.cs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relCs = RepoRootResolver.ConvertToRepoRelativePath(root, cs);
            if (string.Equals(relCs, "tests/Pal.Build.Tests/RepoHygieneTests.cs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var content = File.ReadAllText(cs, Encoding.UTF8);
            if (SymlinkCreateRegex.IsMatch(content) &&
                DirectoryDeleteRegex.IsMatch(content) &&
                !IsWindowsGuardRegex.IsMatch(content))
            {
                failures.Add($"[hygiene:unsafe-symlink-delete] {relCs} creates a symbolic link and calls Directory.Delete without OperatingSystem.IsWindows() guard; use GameProjectMount.DeleteDirectoryLink instead.");
            }
        }
    }

    private static void CheckGodotCsUidPairing(string root, List<string> failures)
    {
        var godotUidExcludedDirs = new HashSet<string>(BuildOutputDirs, StringComparer.OrdinalIgnoreCase)
        {
            "gdunit4_testadapter_v5",
        };
        var smokeProjectExcludedDirs = new HashSet<string>(godotUidExcludedDirs, StringComparer.OrdinalIgnoreCase)
        {
            "addons",
        };

        foreach (var (godotDir, excludedDirs) in new[]
        {
            ("src/Pal.Game", godotUidExcludedDirs),
            ("tests/Pal.Game.Tests", godotUidExcludedDirs),
            ("addons/pal_gameplay_gas", godotUidExcludedDirs),
            ("tests/Pal.Gameplay.GAS.GodotTests", smokeProjectExcludedDirs),
        })
        {
            var projectRoot = Path.Combine(root, godotDir.Replace('/', Path.DirectorySeparatorChar));
            if (!IsScanDirectory(root, projectRoot))
            {
                continue;
            }

            var ignoredDirs = EnumerateFilesPruned(
                    root, projectRoot,
                    f => string.Equals(Path.GetFileName(f), ".gdignore", StringComparison.OrdinalIgnoreCase),
                    excludedDirs)
                .Select(f => Path.GetDirectoryName(f)!.TrimEnd('\\', '/') + Path.DirectorySeparatorChar)
                .ToList();

            foreach (var cs in EnumerateFilesPruned(
                root, projectRoot,
                f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase),
                excludedDirs))
            {
                if (ignoredDirs.Any(ign => cs.StartsWith(ign, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (!IsScanFile(root, cs + ".uid"))
                {
                    var rel = RepoRootResolver.ConvertToRepoRelativePath(root, cs);
                    failures.Add($"[hygiene:missing-cs-uid] Missing paired .cs.uid for Godot script: {rel} (run make godot-import to generate)");
                }
            }
        }
    }

    private static async Task<bool> CheckGitTrackedAndReferenceIsolationAsync(
        string root,
        bool isValidGitRepo,
        List<string> failures,
        CancellationToken cancellationToken,
        Action<string, int>? processExited)
    {
        var sdlpalDir = Path.Combine(root, "reference", "sdlpal");
        if (IsScanDirectory(root, sdlpalDir))
        {
            foreach (var artifact in EnumerateFilesPruned(root, sdlpalDir, _ => true))
            {
                var ext = Path.GetExtension(artifact);
                var name = Path.GetFileName(artifact);
                if (SdlpalBuildExts.Contains(ext) || string.Equals(name, "CMakeCache.txt", StringComparison.OrdinalIgnoreCase))
                {
                    var relArt = RepoRootResolver.ConvertToRepoRelativePath(root, artifact);
                    failures.Add($"[hygiene:reference-readonly] Build artifact found inside read-only reference/sdlpal: {relArt}");
                }
            }
        }

        var gitAttributes = ScanAttributes(root, Path.Combine(root, ".git"));
        bool allowRawReadme = gitAttributes is null;
        if (isValidGitRepo && !allowRawReadme)
        {
            await VerifyLfsAsync(root, cancellationToken, processExited).ConfigureAwait(false);
            var index = await ProcessRunner.RunCaptureAsync("git", ["-C", root, "ls-files", "--stage", "-z"], root, cancellationToken).ConfigureAwait(false);
            processExited?.Invoke("git-ls-files", index.ExitCode);
            if (index.ExitCode != 0)
                throw new CheckProcessException("git-ls-files", index.ExitCode, "Cannot verify tracked files.");
            if (index.StdErr.Length != 0) throw new IOException();
            // ProcessRunner adds one line ending. NUL records preserve Unicode and spaces without Git quoting.
            var records = index.StdOut.TrimEnd('\r', '\n');
            if (records.Length != 0 && !records.EndsWith('\0')) throw new IOException();
            foreach (var record in records.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var tab = record.IndexOf('\t');
                if (tab < 9 || !record[..tab].EndsWith(" 0", StringComparison.Ordinal)) throw new IOException();
                if (record[..7] is not ("100644 " or "100755 ")) throw new LinkedPathException();
                var trk = record[(tab + 1)..];
                if (trk.Length == 0 || trk.Any(char.IsControl) || trk.Contains('\uFFFD')) throw new IOException();
                if (ForbiddenTrackedAsset1.IsMatch(trk) || ForbiddenTrackedAsset2.IsMatch(trk) ||
                    ForbiddenTrackedAsset3.IsMatch(trk) || ForbiddenTrackedAsset4.IsMatch(trk) ||
                    ForbiddenTrackedAsset5.IsMatch(trk) || ForbiddenTrackedAsset6.IsMatch(trk))
                {
                    failures.Add($"[hygiene:forbidden-tracked-asset] Forbidden copyright/derived/screenshot asset tracked in Git: {DiagnosticPath(trk)}");
                    continue;
                }

                if (IsAssetPath(trk) && trk != RawReadme) continue;
                if (trk == RawReadme) allowRawReadme = true;
                var fullTrk = Path.Combine(root, trk.Replace('/', Path.DirectorySeparatorChar));
                if ((ScanAttributes(root, fullTrk, allowRawReadme) & FileAttributes.Directory) != 0)
                    throw new InvalidOperationException("[hygiene:missing-tracked] Expected a regular tracked file.");
                if (trk.StartsWith("reference/sdlpal/", StringComparison.OrdinalIgnoreCase)) continue;

                if (!trk.StartsWith("tests/", StringComparison.OrdinalIgnoreCase) && TrackedSourcePrivateScanExt.IsMatch(trk) &&
                    PrivatePathRegex.IsMatch(File.ReadAllText(fullTrk, Encoding.UTF8)))
                    throw new HygieneViolationException("private-path", $"{DiagnosticPath(trk)} contains a machine-specific user path.");

                if (BomCheckExt.IsMatch(trk) && File.ReadAllBytes(fullTrk) is [0xEF, 0xBB, 0xBF, ..])
                    failures.Add($"[hygiene:utf8-no-bom] UTF-8 BOM is forbidden on tracked text file: {DiagnosticPath(trk)}");
            }

            _ = ScanAttributes(root, sdlpalDir);
            var status = await ProcessRunner.RunCaptureAsync("git",
                ["-C", root, "--no-optional-locks", "status", "--porcelain", "--ignored", "--", "reference/sdlpal"],
                root, cancellationToken).ConfigureAwait(false);
            processExited?.Invoke("git-status-reference", status.ExitCode);
            if (status.ExitCode != 0)
                throw new CheckProcessException("git-status-reference", status.ExitCode, "Cannot verify reference status.");
            if (status.StdErr.Length != 0) throw new IOException();
            if (status.StdOut.Length != 0)
                failures.Add("[hygiene:reference-readonly] reference/sdlpal must remain strictly unmodified and clean.");
        }

        foreach (var scanDir in new[] { "src", ".github/workflows" })
        {
            var absScan = Path.Combine(root, scanDir.Replace('/', Path.DirectorySeparatorChar));
            if (!IsScanDirectory(root, absScan))
            {
                continue;
            }

            foreach (var f in EnumerateFilesPruned(root, absScan, _ => true, BuildOutputDirs))
            {
                var ext = Path.GetExtension(f);
                if (!ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".yml", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".yaml", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var relF = RepoRootResolver.ConvertToRepoRelativePath(root, f);
                var txt = File.ReadAllText(f, Encoding.UTF8);
                if (ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase) && ReferenceSdlpalRegex.IsMatch(txt))
                {
                    failures.Add($"[hygiene:reference-readonly] Project {relF} must never reference reference/sdlpal");
                }

                if (string.Equals(scanDir, ".github/workflows", StringComparison.Ordinal) && WorkflowOracleOrRefRegex.IsMatch(txt))
                {
                    failures.Add($"[hygiene:reference-readonly] Workflow {relF} must never invoke Reference Oracle (make oracle / Pal.Build oracle / Compare-ReferenceOracle), PAL_REFERENCE_RUNNER_DIR, or reference/sdlpal");
                }
            }
        }

        return allowRawReadme;
    }

    private static void CheckProjectAndConfigInvariants(string root, List<string> failures)
    {
        var gameProjFile = Path.Combine(root, "src", "Pal.Game", "Pal.Game.csproj");
        if (IsScanFile(root, gameProjFile))
        {
            var gpText = File.ReadAllText(gameProjFile, Encoding.UTF8);
            if (GameProjTestSdkRegex.IsMatch(gpText))
            {
                failures.Add("[hygiene:project-purity] src/Pal.Game/Pal.Game.csproj must not reference test SDKs or GdUnit4/xUnit");
            }
        }

        var gameTestsRoot = Path.Combine(root, "tests", "Pal.Game.Tests");
        if (IsScanDirectory(root, gameTestsRoot))
        {
            var gtProj = Path.Combine(gameTestsRoot, "Pal.Game.Tests.csproj");
            if (IsScanFile(root, gtProj))
            {
                var gtText = File.ReadAllText(gtProj, Encoding.UTF8);
                if (CloudAiSdkRegex.IsMatch(gtText))
                {
                    failures.Add("[hygiene:project-purity] tests/Pal.Game.Tests/Pal.Game.Tests.csproj must not couple cloud AI SDK packages");
                }
            }

            foreach (var tscn in EnumerateFilesPruned(root, gameTestsRoot, f => f.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase), BuildOutputDirs))
            {
                var tscnText = File.ReadAllText(tscn, Encoding.UTF8);
                var match = TscnObserverScriptRegex.Match(tscnText);
                if (match.Success)
                {
                    var scriptRel = match.Groups[1].Value;
                    var scriptFull = Path.Combine(gameTestsRoot, scriptRel.Replace('/', Path.DirectorySeparatorChar));
                    if (!IsScanFile(root, scriptFull) || !EnsureMountedRegex.IsMatch(File.ReadAllText(scriptFull, Encoding.UTF8)))
                    {
                        var relTscn = RepoRootResolver.ConvertToRepoRelativePath(root, tscn);
                        failures.Add($"[hygiene:observer-mount] Standalone observer scene {relTscn} ({scriptRel}) must call GameProjectMount.EnsureMounted()");
                    }
                }
            }

            var suitesDir = Path.Combine(gameTestsRoot, "Tests");
            if (IsScanDirectory(root, suitesDir))
            {
                foreach (var suiteCs in EnumerateFilesPruned(root, suitesDir, f => f.EndsWith("Tests.cs", StringComparison.OrdinalIgnoreCase), BuildOutputDirs))
                {
                    var sTxt = File.ReadAllText(suiteCs, Encoding.UTF8);
                    if (TestSuiteAttrRegex.IsMatch(sTxt) && !TestCategoryAttrRegex.IsMatch(sTxt))
                    {
                        var relSuite = RepoRootResolver.ConvertToRepoRelativePath(root, suiteCs);
                        failures.Add($"[hygiene:game-test-category] [TestSuite] file {relSuite} must declare an explicit [TestCategory(...)]");
                    }
                }
            }
        }

        var exportCfg = Path.Combine(root, "src", "Pal.Game", "export_presets.cfg");
        if (IsScanFile(root, exportCfg))
        {
            var cfgTxt = File.ReadAllText(exportCfg, Encoding.UTF8);
            var cfgLines = cfgTxt.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var hasBasicInvariants =
                cfgTxt.Contains("export_path=\"\"", StringComparison.Ordinal) &&
                cfgTxt.Contains("binary_format/embed_pck=false", StringComparison.Ordinal) &&
                cfgTxt.Contains("codesign/enable=false", StringComparison.Ordinal) &&
                cfgTxt.Contains("exclude_filter=\"Assets/*, Editor/*, Samples/*, gdunit4_testadapter_v5/*\"", StringComparison.Ordinal) &&
                !DrivePathRegex.IsMatch(cfgTxt);

            var hasBadPresetHeader = cfgLines.Any(line =>
                (line.StartsWith("export_path=", StringComparison.Ordinal) && !string.Equals(line.Trim(), "export_path=\"\"", StringComparison.Ordinal)) ||
                (line.StartsWith("exclude_filter=", StringComparison.Ordinal) && !string.Equals(line.Trim(), "exclude_filter=\"Assets/*, Editor/*, Samples/*, gdunit4_testadapter_v5/*\"", StringComparison.Ordinal)));

            var hasAndroidPreset = cfgTxt.Contains("name=\"Android\"", StringComparison.Ordinal) &&
                                   cfgTxt.Contains("platform=\"Android\"", StringComparison.Ordinal);
            var androidValid = !hasAndroidPreset || (
                cfgTxt.Contains("package/unique_name=\"io.github.fanxiao92.godotpal\"", StringComparison.Ordinal) &&
                cfgTxt.Contains("architectures/armeabi-v7a=false", StringComparison.Ordinal) &&
                cfgTxt.Contains("architectures/arm64-v8a=true", StringComparison.Ordinal) &&
                cfgTxt.Contains("architectures/x86=false", StringComparison.Ordinal) &&
                cfgTxt.Contains("architectures/x86_64=false", StringComparison.Ordinal) &&
                cfgTxt.Contains("gradle_build/use_gradle_build=true", StringComparison.Ordinal) &&
                cfgTxt.Contains("gradle_build/min_sdk=\"29\"", StringComparison.Ordinal) &&
                cfgTxt.Contains("gradle_build/target_sdk=\"36\"", StringComparison.Ordinal) &&
                cfgTxt.Contains("screen/orientation=4", StringComparison.Ordinal) &&
                cfgTxt.Contains("screen/immersive_mode=true", StringComparison.Ordinal) &&
                cfgTxt.Contains("texture_format/s3tc_bptc=false", StringComparison.Ordinal) &&
                cfgTxt.Contains("texture_format/etc2_astc=true", StringComparison.Ordinal) &&
                cfgTxt.Contains("keystore/debug=\"\"", StringComparison.Ordinal) &&
                cfgTxt.Contains("keystore/debug_user=\"\"", StringComparison.Ordinal) &&
                cfgTxt.Contains("keystore/debug_password=\"\"", StringComparison.Ordinal) &&
                cfgTxt.Contains("keystore/release=\"\"", StringComparison.Ordinal) &&
                cfgTxt.Contains("keystore/release_user=\"\"", StringComparison.Ordinal) &&
                cfgTxt.Contains("keystore/release_password=\"\"", StringComparison.Ordinal) &&
                cfgTxt.Contains("permissions/custom_permissions=PackedStringArray()", StringComparison.Ordinal) &&
                !cfgLines.Any(line => line.StartsWith("permissions/", StringComparison.Ordinal) && line.TrimEnd().EndsWith("=true", StringComparison.Ordinal)));

            if (!hasBasicInvariants || hasBadPresetHeader || !androidValid)
            {
                failures.Add("[hygiene:export-presets] src/Pal.Game/export_presets.cfg violated shell-only export preset, Android security/platform contract, or zero-local-path invariant");
            }
        }

        foreach (var rsRel in new[] { "tests/unit.runsettings", "tests/Pal.Game.Tests/game.runsettings", "tests/Pal.Game.Tests/e2e-gpu.runsettings", "tests/Pal.Gameplay.GAS.GodotTests/gas-godot.runsettings" })
        {
            var rsFull = Path.Combine(root, rsRel.Replace('/', Path.DirectorySeparatorChar));
            if (!IsScanFile(root, rsFull))
            {
                continue;
            }

            var rsTxt = File.ReadAllText(rsFull, Encoding.UTF8);
            if (!TreatNoTestsAsErrorRegex.IsMatch(rsTxt))
            {
                failures.Add($"[hygiene:runsettings-strict] {rsRel} must keep <TreatNoTestsAsError>true</TreatNoTestsAsError>");
            }

            if (string.Equals(rsRel, "tests/unit.runsettings", StringComparison.Ordinal) && !FailSkipsRegex.IsMatch(rsTxt))
            {
                failures.Add($"[hygiene:runsettings-strict] {rsRel} must keep <FailSkips>true</FailSkips>");
            }
        }
    }

    private static void CheckE2eYamlContracts(string root, List<string> failures)
    {
        var e2eScenariosDir = Path.Combine(root, "tests", "Pal.Game.Tests", "E2E", "Scenarios");
        if (!IsScanDirectory(root, e2eScenariosDir))
        {
            return;
        }

        foreach (var yaml in TopFiles(root, e2eScenariosDir, "*.yaml"))
        {
            var relYaml = RepoRootResolver.ConvertToRepoRelativePath(root, yaml);
            var rawBytes = File.ReadAllBytes(yaml);
            if (Array.IndexOf(rawBytes, (byte)'\r') >= 0)
            {
                failures.Add($"[hygiene:e2e-yaml-crlf] {relYaml} contains CRLF line endings; normalize to LF per .editorconfig.");
            }

            var lines = File.ReadAllLines(yaml, Encoding.UTF8);

            string? stepAction = null;
            var stepLine = 0;
            var stepIndent = -1;
            string? stepBattleGoal = null;
            var stepHasWonCondition = false;
            var stepHasBattleActiveCondition = false;
            var stepAutoBattle = false;

            void FlushStep()
            {
                if (stepAction is null)
                {
                    return;
                }

                if (stepAction.Equals("solver_battle", StringComparison.OrdinalIgnoreCase))
                {
                    failures.Add($"[hygiene:e2e-yaml-schema] {relYaml}:{stepLine} unknown action 'solver_battle'; use 'world_battle_rounds'.");
                }

                if ((stepAction.Equals("world_battle_rounds", StringComparison.OrdinalIgnoreCase) ||
                     stepAction.Equals("battle_attack_rounds", StringComparison.OrdinalIgnoreCase)) &&
                    stepHasWonCondition &&
                    !string.Equals(stepBattleGoal, "win", StringComparison.OrdinalIgnoreCase))
                {
                    var goalText = string.IsNullOrWhiteSpace(stepBattleGoal) ? "<default>" : stepBattleGoal;
                    failures.Add($"[hygiene:e2e-battle-goal] {relYaml}:{stepLine} '{stepAction}' requires lastOutcome == Won without 'battleGoal: win' (got '{goalText}').");
                }

                if (stepAction.Equals("walk_to", StringComparison.OrdinalIgnoreCase) &&
                    stepAutoBattle &&
                    string.IsNullOrWhiteSpace(stepBattleGoal))
                {
                    failures.Add($"[hygiene:e2e-battle-goal] {relYaml}:{stepLine} 'walk_to' sets 'autoBattleOnEncounter: true' without an explicit 'battleGoal' (e.g. 'win-or-escape').");
                }

                if (stepAction.Equals("walk_to", StringComparison.OrdinalIgnoreCase) &&
                    stepAutoBattle &&
                    stepHasBattleActiveCondition)
                {
                    failures.Add($"[hygiene:e2e-walk-battle-deadlock] {relYaml}:{stepLine} 'walk_to' sets 'autoBattleOnEncounter: true' with 'worldBattle.active'/'battle.active' in condition (skips auto-battle solver and deadlocks).");
                }
            }

            for (var li = 0; li < lines.Length; li++)
            {
                var raw = lines[li];
                if (string.IsNullOrWhiteSpace(raw) || raw.TrimStart().StartsWith('#'))
                {
                    continue;
                }

                if (Regex.IsMatch(raw, @"\bparty\.memberCount\b"))
                {
                    failures.Add($"[hygiene:e2e-yaml-schema] {relYaml}:{li + 1} uses 'party.memberCount'; use 'party.count'.");
                }

                var actionMatch = E2eActionRegex.Match(raw);
                if (actionMatch.Success)
                {
                    FlushStep();
                    stepIndent = actionMatch.Groups[1].Value.Length;
                    stepAction = actionMatch.Groups[2].Value;
                    stepLine = li + 1;
                    stepBattleGoal = null;
                    stepHasWonCondition = false;
                    stepHasBattleActiveCondition = false;
                    stepAutoBattle = false;
                    continue;
                }

                if (stepAction is not null)
                {
                    var currIndent = 0;
                    while (currIndent < raw.Length && char.IsWhiteSpace(raw[currIndent]))
                    {
                        currIndent++;
                    }

                    if (currIndent <= stepIndent)
                    {
                        FlushStep();
                        stepAction = null;
                        continue;
                    }

                    var goalMatch = E2eBattleGoalRegex.Match(raw);
                    if (goalMatch.Success)
                    {
                        stepBattleGoal = goalMatch.Groups[1].Value;
                    }
                    else if (E2eWonConditionRegex.IsMatch(raw))
                    {
                        stepHasWonCondition = true;
                    }
                    else if (E2eBattleActiveConditionRegex.IsMatch(raw))
                    {
                        stepHasBattleActiveCondition = true;
                    }
                    else if (E2eAutoBattleRegex.IsMatch(raw))
                    {
                        stepAutoBattle = true;
                    }
                }
            }

            FlushStep();
        }
    }

    private static void CheckRetiredDirsAndLiterals(string root, List<string> failures)
    {
        foreach (var retiredDir in RetiredDirectories)
        {
            var retiredFull = Path.Combine(root, retiredDir.Replace('/', Path.DirectorySeparatorChar));
            if (ScanAttributes(root, retiredFull) is not null)
            {
                failures.Add($"[hygiene:retired-dir] Retired directory must not reappear: {retiredDir}");
            }
        }

        foreach (var scanRootRel in new[] { "src", "tests", "tools", ".agents/skills" })
        {
            var scanRootAbs = Path.Combine(root, scanRootRel.Replace('/', Path.DirectorySeparatorChar));
            if (!IsScanDirectory(root, scanRootAbs))
            {
                continue;
            }

            foreach (var file in EnumerateFilesPruned(root, scanRootAbs, f => LiteralScanExts.Contains(Path.GetExtension(f)), LiteralScanExcludedDirs))
            {
                var relative = RepoRootResolver.ConvertToRepoRelativePath(root, file);
                if (relative.Equals("tools/Pal.Build/Arch/RepoHygieneChecker.cs", StringComparison.OrdinalIgnoreCase) ||
                    relative.Equals("tests/Pal.Build.Tests/RepoHygieneTests.cs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var match = RetiredLiteralRegex.Match(File.ReadAllText(file, Encoding.UTF8));
                if (match.Success)
                {
                    failures.Add($"[hygiene:retired-literal] {DiagnosticPath(relative)} references retired contract literal '{match.Value}'");
                }
            }
        }
    }

    private static void CheckMakefilePortable(string root, List<string> failures)
    {
        var makefilePath = Path.Combine(root, "Makefile");
        if (!IsScanFile(root, makefilePath))
        {
            return;
        }

        var lines = File.ReadAllLines(makefilePath, Encoding.UTF8);
        for (var i = 0; i < lines.Length; i++)
        {
            var raw = lines[i];
            var lineNo = i + 1;
            var trimmedStart = raw.TrimStart();
            if (trimmedStart.StartsWith('#'))
            {
                continue;
            }

            if (MakefileShellFuncRegex.IsMatch(raw))
            {
                failures.Add($"[hygiene:makefile-portable] Makefile:{lineNo} uses forbidden $(shell ...) function.");
                continue;
            }

            if (!raw.StartsWith('\t'))
            {
                continue;
            }

            var recipe = raw.TrimStart('\t').TrimStart('@', '-', '+').TrimStart();
            if (string.IsNullOrEmpty(recipe) || recipe.StartsWith('#'))
            {
                continue;
            }

            if (recipe.StartsWith("$(info", StringComparison.Ordinal) ||
                recipe.StartsWith("$(error", StringComparison.Ordinal) ||
                recipe.StartsWith("$(warning", StringComparison.Ordinal))
            {
                continue;
            }

            var isDotnet =
                recipe.StartsWith("$(DOTNET)", StringComparison.Ordinal) ||
                recipe.Equals("dotnet", StringComparison.Ordinal) ||
                recipe.StartsWith("dotnet ", StringComparison.Ordinal);

            if (!isDotnet)
            {
                failures.Add($"[hygiene:makefile-portable] Makefile:{lineNo} recipe must invoke $(DOTNET)/dotnet or GNU Make $(info)/$(error) without shell commands: {recipe}");
                continue;
            }

            var opMatch = MakefileShellOperatorRegex.Match(recipe);
            if (opMatch.Success)
            {
                failures.Add($"[hygiene:makefile-portable] Makefile:{lineNo} recipe contains non-portable shell operator '{opMatch.Value}': {recipe}");
            }
        }
    }

    private static void CheckReadmeNoAgent(string root, List<string> failures)
    {
        var readmePath = Path.Combine(root, "README.md");
        if (!IsScanFile(root, readmePath))
        {
            return;
        }

        var rawText = File.ReadAllText(readmePath, Encoding.UTF8);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in ReadmeNoAgentRegex.Matches(rawText))
        {
            if (seen.Add(match.Value))
            {
                failures.Add($"[hygiene:readme-no-agent] README.md must stay human-only and must not reference Agent Context identifier '{match.Value}'");
            }
        }
    }

    private static HashSet<string> CheckAdrContracts(string root, List<string> failures)
    {
        var retiredAdrPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var adrDir = Path.Combine(root, "docs", "adr");
        if (!IsScanDirectory(root, adrDir))
        {
            return retiredAdrPaths;
        }

        var adrFiles = TopFiles(root, adrDir, "*.md")
            .Select(Path.GetFullPath)
            .Where(f => AdrFileNameRegex.IsMatch(Path.GetFileName(f)))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (adrFiles.Count == 0)
        {
            return retiredAdrPaths;
        }

        var adrByNumber = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var adrFile in adrFiles)
        {
            var fileName = Path.GetFileName(adrFile);
            var num = AdrFileNameRegex.Match(fileName).Groups[1].Value;
            adrByNumber[num] = fileName;
        }

        var adrStatusByFileName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var adrFile in adrFiles)
        {
            var fileName = Path.GetFileName(adrFile);
            var rel = RepoRootResolver.ConvertToRepoRelativePath(root, adrFile);
            var ownNum = AdrFileNameRegex.Match(fileName).Groups[1].Value;
            var lines = File.ReadAllLines(adrFile, Encoding.UTF8);

            if (!TryParseYamlFrontmatter(lines, out var fields))
            {
                failures.Add($"[hygiene:adr-contract] {rel} is missing valid YAML frontmatter ('---' ... '---').");
                continue;
            }

            if (!fields.TryGetValue("status", out var status) ||
                (!string.Equals(status, "Accepted", StringComparison.Ordinal) &&
                 !string.Equals(status, "Superseded", StringComparison.Ordinal) &&
                 !string.Equals(status, "Deprecated", StringComparison.Ordinal)))
            {
                failures.Add($"[hygiene:adr-contract] {rel} has invalid or missing frontmatter 'status' (expected Accepted|Superseded|Deprecated).");
            }
            else
            {
                adrStatusByFileName[fileName] = status;
                if (string.Equals(status, "Superseded", StringComparison.Ordinal) ||
                    string.Equals(status, "Deprecated", StringComparison.Ordinal))
                {
                    retiredAdrPaths.Add(adrFile);
                }
            }

            if (!fields.TryGetValue("date", out var dateVal) ||
                !AdrDateRegex.IsMatch(dateVal) ||
                !DateOnly.TryParseExact(dateVal, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                failures.Add($"[hygiene:adr-contract] {rel} has invalid or missing frontmatter 'date' (expected YYYY-MM-DD).");
            }

            if (string.Equals(status, "Superseded", StringComparison.Ordinal))
            {
                if (!fields.TryGetValue("superseded_by", out var supersededBy) ||
                    !AdrSupersededByRegex.IsMatch(supersededBy))
                {
                    failures.Add($"[hygiene:adr-contract] {rel} is Superseded and must specify 'superseded_by: ADR-NNNN'.");
                }
                else
                {
                    var targetNum = AdrSupersededByRegex.Match(supersededBy).Groups[1].Value;
                    if (string.Equals(targetNum, ownNum, StringComparison.Ordinal) || !adrByNumber.ContainsKey(targetNum))
                    {
                        failures.Add($"[hygiene:adr-contract] {rel} specifies 'superseded_by: {supersededBy}' which does not point to another existing ADR.");
                    }
                }
            }

            if (string.Equals(status, "Deprecated", StringComparison.Ordinal))
            {
                if (!fields.TryGetValue("deprecated_reason", out var reason) || string.IsNullOrWhiteSpace(reason))
                {
                    failures.Add($"[hygiene:adr-contract] {rel} is Deprecated and must specify a non-empty 'deprecated_reason'.");
                }
            }
        }

        var indexPath = Path.Combine(adrDir, "README.md");
        if (!IsScanFile(root, indexPath))
        {
            failures.Add("[hygiene:adr-contract] docs/adr/README.md index is required when ADR files exist.");
            return retiredAdrPaths;
        }

        var indexedActive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var indexedHistorical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var indexLines = GetUnfencedLines(File.ReadAllLines(indexPath, Encoding.UTF8));
        var currentSection = "none";

        foreach (var line in indexLines)
        {
            var hm = HeadingLineRegex.Match(line);
            if (hm.Success)
            {
                var heading = hm.Groups[1].Value;
                if (heading.Contains("Accepted", StringComparison.OrdinalIgnoreCase) || heading.Contains("活跃", StringComparison.Ordinal))
                {
                    currentSection = "active";
                }
                else if (heading.Contains("Superseded", StringComparison.OrdinalIgnoreCase) ||
                         heading.Contains("Deprecated", StringComparison.OrdinalIgnoreCase) ||
                         heading.Contains("历史", StringComparison.Ordinal))
                {
                    currentSection = "historical";
                }
                else
                {
                    currentSection = "none";
                }

                continue;
            }

            if (currentSection == "none")
            {
                continue;
            }

            foreach (Match lm in MarkdownLinkRegex.Matches(line))
            {
                var rawTarget = lm.Groups[1].Value;
                if (ExternalSchemeRegex.IsMatch(rawTarget))
                {
                    continue;
                }

                var hashIdx = rawTarget.IndexOf('#');
                var filePart = hashIdx >= 0 ? rawTarget[..hashIdx] : rawTarget;
                if (filePart.StartsWith("./", StringComparison.Ordinal))
                {
                    filePart = filePart[2..];
                }

                if (filePart.Contains('/') || !AdrFileNameRegex.IsMatch(filePart))
                {
                    continue;
                }

                if (currentSection == "active")
                {
                    indexedActive.Add(filePart);
                }
                else
                {
                    indexedHistorical.Add(filePart);
                }
            }
        }

        foreach (var both in indexedActive.Intersect(indexedHistorical, StringComparer.OrdinalIgnoreCase))
        {
            failures.Add($"[hygiene:adr-contract] docs/adr/README.md lists {both} in both Active and Historical sections.");
        }

        foreach (var activeEntry in indexedActive)
        {
            if (!adrStatusByFileName.TryGetValue(activeEntry, out var st) ||
                !string.Equals(st, "Accepted", StringComparison.Ordinal))
            {
                failures.Add($"[hygiene:adr-contract] docs/adr/README.md Active section references {activeEntry} which is missing or not Accepted.");
            }
        }

        foreach (var histEntry in indexedHistorical)
        {
            if (!adrStatusByFileName.TryGetValue(histEntry, out var st) ||
                (!string.Equals(st, "Superseded", StringComparison.Ordinal) &&
                 !string.Equals(st, "Deprecated", StringComparison.Ordinal)))
            {
                failures.Add($"[hygiene:adr-contract] docs/adr/README.md Historical section references {histEntry} which is missing or not Superseded/Deprecated.");
            }
        }

        foreach (var (fileName, status) in adrStatusByFileName)
        {
            if (string.Equals(status, "Accepted", StringComparison.Ordinal))
            {
                if (!indexedActive.Contains(fileName))
                {
                    failures.Add($"[hygiene:adr-contract] docs/adr/{fileName} (Accepted) is missing from docs/adr/README.md Active section.");
                }
            }
            else if (!indexedHistorical.Contains(fileName))
            {
                failures.Add($"[hygiene:adr-contract] docs/adr/{fileName} ({status}) is missing from docs/adr/README.md Historical section.");
            }
        }

        return retiredAdrPaths;
    }

    private static bool TryParseYamlFrontmatter(string[] lines, out Dictionary<string, string> fields)
    {
        fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (lines.Length < 3 || !string.Equals(lines[0].Trim(), "---", StringComparison.Ordinal))
        {
            return false;
        }

        var closingIndex = -1;
        for (var i = 1; i < lines.Length; i++)
        {
            if (string.Equals(lines[i].Trim(), "---", StringComparison.Ordinal))
            {
                closingIndex = i;
                break;
            }
        }

        if (closingIndex < 0)
        {
            return false;
        }

        for (var i = 1; i < closingIndex; i++)
        {
            var trimmed = lines[i].Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
            {
                continue;
            }

            var colon = trimmed.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var key = trimmed[..colon].Trim();
            var val = trimmed[(colon + 1)..].Trim();
            if (val.Length >= 2 &&
                ((val[0] == '"' && val[^1] == '"') || (val[0] == '\'' && val[^1] == '\'')))
            {
                val = val[1..^1].Trim();
            }

            fields[key] = val;
        }

        return true;
    }

    private static void CheckMakeTargetReferences(
        string root,
        List<string> docFiles,
        HashSet<string> retiredAdrPaths,
        List<string> failures)
    {
        var makefilePath = Path.Combine(root, "Makefile");
        if (!IsScanFile(root, makefilePath))
        {
            return;
        }

        var validTargets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in File.ReadAllLines(makefilePath, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith('\t') || raw.TrimStart().StartsWith('#'))
            {
                continue;
            }

            var phonyMatch = MakefilePhonyRegex.Match(raw);
            if (phonyMatch.Success)
            {
                foreach (var token in phonyMatch.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    validTargets.Add(token.Trim());
                }

                continue;
            }

            var targetMatch = MakefileTargetDefRegex.Match(raw);
            if (targetMatch.Success)
            {
                validTargets.Add(targetMatch.Groups[1].Value);
            }
        }

        if (validTargets.Count == 0)
        {
            return;
        }

        foreach (var doc in docFiles)
        {
            var relDoc = RepoRootResolver.ConvertToRepoRelativePath(root, doc);
            if (ArchiveDocExemptRegex.IsMatch(relDoc) ||
                GeneratedDocRegex.IsMatch(relDoc) ||
                retiredAdrPaths.Contains(doc))
            {
                continue;
            }

            var unfenced = StripFencedCodeBlocks(File.ReadAllText(doc, Encoding.UTF8));
            var reported = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in MakeTargetRefRegex.Matches(unfenced))
            {
                var target = m.Groups[1].Value;
                if (target.Contains('<') || target.Contains('>'))
                {
                    continue;
                }

                if (!validTargets.Contains(target) && reported.Add(target))
                {
                    failures.Add($"[hygiene:make-target-ref] {relDoc} references unknown Makefile target 'make {target}'");
                }
            }
        }
    }

    private static void CheckArchPatrolCalibrationBudgets(string root, List<string> failures)
    {
        var patrolRoot = Path.Combine(root, "docs", "agents", "arch-patrol");
        if (!IsScanDirectory(root, patrolRoot))
        {
            return;
        }

        foreach (var relPath in ArchPatrolPlaybookFiles)
        {
            var fullPath = Path.Combine(root, relPath.Replace('/', Path.DirectorySeparatorChar));
            if (!IsScanFile(root, fullPath))
            {
                failures.Add($"[hygiene:arch-patrol-budget] Missing required Arch Patrol playbook: {relPath}");
                continue;
            }

            var lineCount = File.ReadAllLines(fullPath, Encoding.UTF8).Length;
            var byteCount = new FileInfo(fullPath).Length;
            if (lineCount > ArchPatrolPlaybookMaxLines || byteCount > ArchPatrolPlaybookMaxBytes)
            {
                failures.Add(
                    $"[hygiene:arch-patrol-budget] {relPath} is {lineCount} lines / {byteCount} bytes " +
                    $"(hard limit: {ArchPatrolPlaybookMaxLines} lines / {ArchPatrolPlaybookMaxBytes} bytes); " +
                    "graduate mature rules into executable gates/docs or prune stale entries.");
            }
        }

        foreach (var relPath in ArchPatrolCalibrationSetFiles)
        {
            var fullPath = Path.Combine(root, relPath.Replace('/', Path.DirectorySeparatorChar));
            if (!IsScanFile(root, fullPath))
            {
                failures.Add($"[hygiene:arch-patrol-budget] Missing required Arch Patrol calibration set: {relPath}");
                continue;
            }

            var lines = File.ReadAllLines(fullPath, Encoding.UTF8);
            var entryCount = GetUnfencedLines(lines)
                .Count(line => line.TrimStart().StartsWith("### ", StringComparison.Ordinal));
            if (entryCount > ArchPatrolCalibrationMaxEntries)
            {
                failures.Add(
                    $"[hygiene:arch-patrol-budget] {relPath} has {entryCount} entries " +
                    $"(hard limit: {ArchPatrolCalibrationMaxEntries}); consolidate, graduate, or prune oldest entries.");
            }
        }
    }

    private static void CheckAgentsBudgetWarning(string root, TextWriter writer)
    {
        var agentsPath = Path.Combine(root, "AGENTS.md");
        if (!IsScanFile(root, agentsPath))
        {
            return;
        }

        var lineCount = File.ReadAllLines(agentsPath, Encoding.UTF8).Length;
        var byteCount = new FileInfo(agentsPath).Length;
        if (lineCount > AgentsSoftMaxLines || byteCount > AgentsSoftMaxBytes)
        {
            writer.WriteLine($"WARN [hygiene:agents-budget] AGENTS.md is {lineCount} lines / {byteCount} bytes (soft threshold: {AgentsSoftMaxLines} lines / {AgentsSoftMaxBytes} bytes); consider running context-audit.");
        }
    }

    private static string ConvertToGitHubHeadingSlug(string headingText)
    {
        var s = headingText.Trim();
        s = TrailingHashesRegex.Replace(s, string.Empty);
        s = InlineLinkTextRegex.Replace(s, "$1");
        s = s.Replace("`", string.Empty, StringComparison.Ordinal)
             .Replace("*", string.Empty, StringComparison.Ordinal)
             .Replace("_", string.Empty, StringComparison.Ordinal)
             .Replace("~", string.Empty, StringComparison.Ordinal);
        s = s.ToLowerInvariant();

        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch == ' ')
            {
                sb.Append('-');
            }
            else if (ch == '-' || ch == '_' || char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private static List<string> GetUnfencedLines(string[] lines)
    {
        var output = new List<string>(lines.Length);
        var inFence = false;
        var fenceChar = '\0';

        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            var match = FenceStartRegex.Match(trimmed);
            if (match.Success)
            {
                var fc = match.Groups[1].Value[0];
                if (!inFence)
                {
                    inFence = true;
                    fenceChar = fc;
                }
                else if (fc == fenceChar)
                {
                    inFence = false;
                    fenceChar = '\0';
                }

                output.Add(string.Empty);
                continue;
            }

            output.Add(inFence ? string.Empty : line);
        }

        return output;
    }

    private static HashSet<string> GetMarkdownHeadingSlugs(string filePath, Dictionary<string, HashSet<string>> cache)
    {
        var key = Path.GetFullPath(filePath);
        if (cache.TryGetValue(key, out var existing))
        {
            return existing;
        }

        var slugs = new HashSet<string>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var lines = File.ReadAllLines(key, Encoding.UTF8);

        foreach (var line in GetUnfencedLines(lines))
        {
            var hm = HeadingLineRegex.Match(line);
            if (hm.Success)
            {
                var baseSlug = ConvertToGitHubHeadingSlug(hm.Groups[1].Value);
                if (!string.IsNullOrEmpty(baseSlug))
                {
                    if (counts.TryGetValue(baseSlug, out var n))
                    {
                        counts[baseSlug] = n + 1;
                        slugs.Add($"{baseSlug}-{n}");
                    }
                    else
                    {
                        counts[baseSlug] = 1;
                        slugs.Add(baseSlug);
                    }
                }
            }

            foreach (Match am in AnchorTagRegex.Matches(line))
            {
                slugs.Add(am.Groups[1].Value.ToLowerInvariant());
            }
        }

        cache[key] = slugs;
        return slugs;
    }

    private static string StripFencedCodeBlocks(string text)
    {
        var lines = Regex.Split(text, "\r?\n");
        return string.Join('\n', GetUnfencedLines(lines));
    }
}
