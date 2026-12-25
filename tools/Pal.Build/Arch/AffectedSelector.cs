using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using Pal.Build.Core;

namespace Pal.Build.Arch;

public static class AffectedSelector
{
    public const string DefaultMapPath = "tests/affected-map.json";

    private static readonly string[] FullTargets =
    [
        "core-unit",
        "gas-unit",
        "extract-unit",
        "extract-integration",
        "solver-unit",
        "solver-integration",
        "prepare",
        "game:*",
    ];

    private static readonly Regex SlnProjectRegex = new(
        @"Project\(""\{[^""]+\}""\)\s*=\s*""[^""]+"",\s*""([^""]+\.csproj)""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex TestCategoryAttrRegex = new(
        @"TestCategory\(""([^""]+)""\)",
        RegexOptions.Compiled);

    private static readonly Regex ObjOrBinRelRegex = new(
        @"(^|/)(obj|bin)/",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static AffectedMapConfig LoadMap(string repositoryRoot, string mapPath = DefaultMapPath)
    {
        var fullMapPath = ResolvePathUnderRoot(repositoryRoot, mapPath);
        if (!File.Exists(fullMapPath))
        {
            throw new FileNotFoundException($"Affected map not found: {fullMapPath}", fullMapPath);
        }

        var json = File.ReadAllText(fullMapPath, Encoding.UTF8);
        var map = JsonSerializer.Deserialize<AffectedMapConfig>(json, JsonOptions)
            ?? throw new InvalidOperationException($"Failed to deserialize affected map: {fullMapPath}");

        // Normalize TestProjects dictionary with case-insensitive keys.
        var normalizedProjects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in map.TestProjects)
        {
            normalizedProjects[k.Replace('\\', '/')] = v;
        }

        map.TestProjects = normalizedProjects;
        return map;
    }

    public static string ConvertGlobToRegex(string glob)
    {
        var norm = glob.Replace('\\', '/');
        if (norm.StartsWith("./", StringComparison.Ordinal))
        {
            norm = norm[2..];
        }

        var sb = new StringBuilder("^");
        var i = 0;
        while (i < norm.Length)
        {
            var c = norm[i];
            if (c == '*')
            {
                if (i + 1 < norm.Length && norm[i + 1] == '*')
                {
                    if (i + 2 < norm.Length && norm[i + 2] == '/')
                    {
                        sb.Append("(?:.*/)?");
                        i += 3;
                        continue;
                    }

                    sb.Append(".*");
                    i += 2;
                    continue;
                }

                sb.Append("[^/]*");
                i++;
                continue;
            }

            if (c == '?')
            {
                sb.Append("[^/]");
                i++;
                continue;
            }

            sb.Append(Regex.Escape(c.ToString()));
            i++;
        }

        sb.Append('$');
        return sb.ToString();
    }

    public static bool IsGlobMatch(string relativePath, string glob)
    {
        var normPath = relativePath.Replace('\\', '/');
        if (normPath.StartsWith("./", StringComparison.Ordinal))
        {
            normPath = normPath[2..];
        }

        var pattern = ConvertGlobToRegex(glob);
        var options = OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None;
        return Regex.IsMatch(normPath, pattern, options);
    }

    public static IReadOnlyList<string> GetSolutionProjects(string repositoryRoot)
    {
        var slnPath = Path.Combine(repositoryRoot, "GodotPal.sln");
        if (!RepoHygieneChecker.IsScanFile(repositoryRoot, slnPath))
            throw new FileNotFoundException("Solution file not found: GodotPal.sln");

        var content = File.ReadAllText(slnPath, Encoding.UTF8);
        var projects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in SlnProjectRegex.Matches(content))
        {
            var project = m.Groups[1].Value.Replace('\\', '/');
            if (projects.TryGetValue(project, out var existing) && existing != project)
                throw new IOException("Ambiguous solution project casing.");
            projects.Add(project);
        }

        return projects.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string CheckedProjectPath(string root, string project)
    {
        // Validate the original segments before Path.GetFullPath can collapse traversal.
        var parts = project.Split('/');
        if (parts[0] is not ("src" or "tools" or "tests") || project.Any(char.IsControl) ||
            parts.Any(p => p is "" or "." or ".." || p.Contains(':') || p.Contains('\\') || p.EndsWith('.') || p.EndsWith(' ')))
            throw new IOException("Expected a repository-relative project path without traversal.");

        var path = Path.Combine(root, project.Replace('/', Path.DirectorySeparatorChar));
        if (!RepoHygieneChecker.IsScanFile(root, path))
            throw new FileNotFoundException("Expected a regular repository project file.");
        return path;
    }

    public static StaticProjectGraph GetStaticProjectGraph(string repositoryRoot)
    {
        var projects = GetSolutionProjects(repositoryRoot);
        var forward = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var reverse = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in projects)
        {
            forward[p] = [];
            reverse[p] = [];
        }

        foreach (var p in projects)
        {
            var fullPath = CheckedProjectPath(repositoryRoot, p);

            var xml = ReadSafeXml(fullPath);
            var projDir = Path.GetDirectoryName(fullPath)!;
            var nodes = xml.SelectNodes("//ProjectReference");
            if (nodes is null)
            {
                continue;
            }

            foreach (XmlElement node in nodes)
            {
                var include = node.GetAttribute("Include");
                if (string.IsNullOrWhiteSpace(include))
                {
                    continue;
                }

                var refFull = Path.GetFullPath(Path.Combine(projDir, include));
                var refRel = RepoRootResolver.ConvertToRepoRelativePath(repositoryRoot, refFull);
                if (!forward[p].Contains(refRel, StringComparer.OrdinalIgnoreCase))
                {
                    forward[p].Add(refRel);
                }

                if (!reverse.TryGetValue(refRel, out var revList))
                {
                    revList = [];
                    reverse[refRel] = revList;
                }

                if (!revList.Contains(p, StringComparer.OrdinalIgnoreCase))
                {
                    revList.Add(p);
                }
            }
        }

        return new StaticProjectGraph(projects, forward, reverse);
    }

    public static IReadOnlyList<string> GetReverseClosure(StaticProjectGraph graph, string project)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();
        visited.Add(project);
        queue.Enqueue(project);

        while (queue.Count > 0)
        {
            var curr = queue.Dequeue();
            if (graph.Reverse.TryGetValue(curr, out var dependents))
            {
                foreach (var dep in dependents)
                {
                    if (visited.Add(dep))
                    {
                        queue.Enqueue(dep);
                    }
                }
            }
        }

        return visited.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IReadOnlyList<string> GetFileGameTestCategories(string repositoryRoot, string relativePath)
    {
        var full = Path.Combine(repositoryRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(full) || !string.Equals(Path.GetExtension(full), ".cs", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        var text = File.ReadAllText(full, Encoding.UTF8);
        var cats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in TestCategoryAttrRegex.Matches(text))
        {
            var val = m.Groups[1].Value;
            if (!string.Equals(val, "RealAssets", StringComparison.OrdinalIgnoreCase))
            {
                cats.Add(val);
            }
        }

        return cats.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IReadOnlyList<string> GetRepositoryGameCategories(string repositoryRoot)
    {
        var testsDir = Path.Combine(repositoryRoot, "tests", "Pal.Game.Tests", "Tests");
        var cats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(testsDir))
        {
            foreach (var file in Directory.EnumerateFiles(testsDir, "*.cs", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(file, Encoding.UTF8);
                foreach (Match m in TestCategoryAttrRegex.Matches(text))
                {
                    cats.Add(m.Groups[1].Value);
                }
            }
        }

        return cats.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static async Task<GitChangedFilesResult> GetChangedFilesFromGitAsync(
        string repositoryRoot,
        string? baseRef,
        CancellationToken cancellationToken = default)
    {
        string? resolvedBase = null;
        if (!string.IsNullOrWhiteSpace(baseRef))
        {
            var mb = await ProcessRunner.RunCaptureAsync("git", ["merge-base", baseRef, "HEAD"], repositoryRoot, cancellationToken).ConfigureAwait(false);
            if (mb.ExitCode == 0 && !string.IsNullOrWhiteSpace(mb.StdOut))
            {
                resolvedBase = mb.StdOut.Trim();
            }
            else
            {
                var rev = await ProcessRunner.RunCaptureAsync("git", ["rev-parse", "--verify", baseRef], repositoryRoot, cancellationToken).ConfigureAwait(false);
                if (rev.ExitCode != 0 || string.IsNullOrWhiteSpace(rev.StdOut))
                {
                    throw new InvalidOperationException($"Unable to resolve git base ref '{baseRef}'.");
                }

                resolvedBase = rev.StdOut.Trim();
            }
        }
        else
        {
            foreach (var candidate in new[] { "origin/main", "main" })
            {
                var mb = await ProcessRunner.RunCaptureAsync("git", ["merge-base", candidate, "HEAD"], repositoryRoot, cancellationToken).ConfigureAwait(false);
                if (mb.ExitCode == 0 && !string.IsNullOrWhiteSpace(mb.StdOut))
                {
                    resolvedBase = mb.StdOut.Trim();
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(resolvedBase))
            {
                var head = await ProcessRunner.RunCaptureAsync("git", ["rev-parse", "HEAD"], repositoryRoot, cancellationToken).ConfigureAwait(false);
                if (head.ExitCode != 0 || string.IsNullOrWhiteSpace(head.StdOut))
                {
                    throw new InvalidOperationException("Unable to resolve git HEAD for affected test selection.");
                }

                resolvedBase = head.StdOut.Trim();
            }
        }

        var files = new HashSet<string>(StringComparer.Ordinal);
        var diffRes = await ProcessRunner.RunCaptureAsync("git", ["diff", "--name-status", "-M", resolvedBase], repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (diffRes.ExitCode != 0)
        {
            throw new InvalidOperationException($"git diff --name-status failed (exit {diffRes.ExitCode}).");
        }

        foreach (var line in diffRes.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t');
            if (parts.Length >= 2)
            {
                var status = parts[0];
                if (status.StartsWith('R') || status.StartsWith('C'))
                {
                    if (parts.Length >= 3)
                    {
                        files.Add(parts[1].Replace('\\', '/'));
                        files.Add(parts[2].Replace('\\', '/'));
                    }
                }
                else
                {
                    files.Add(parts[1].Replace('\\', '/'));
                }
            }
        }

        var untrackedRes = await ProcessRunner.RunCaptureAsync("git", ["ls-files", "--others", "--exclude-standard"], repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (untrackedRes.ExitCode != 0)
        {
            throw new InvalidOperationException($"git ls-files --others failed (exit {untrackedRes.ExitCode}).");
        }

        foreach (var u in untrackedRes.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = u.Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                files.Add(trimmed.Replace('\\', '/'));
            }
        }

        return new GitChangedFilesResult(resolvedBase, files.OrderBy(f => f, StringComparer.Ordinal).ToList());
    }

    public static AffectedSelectionResult ResolveSelection(
        string repositoryRoot,
        IReadOnlyList<string> changedFiles,
        string mapPath = DefaultMapPath,
        bool forceAll = false)
    {
        var map = LoadMap(repositoryRoot, mapPath);
        var graph = GetStaticProjectGraph(repositoryRoot);
        var smokeCategory = string.IsNullOrWhiteSpace(map.SmokeGameCategory) ? "Smoke" : map.SmokeGameCategory;

        if (forceAll)
        {
            return new AffectedSelectionResult(
                map.Version,
                "full",
                "Explicit --all flag requested full test run.",
                changedFiles,
                [],
                [],
                FullTargets);
        }

        if (changedFiles.Count == 0)
        {
            return new AffectedSelectionResult(
                map.Version,
                "no-op",
                "No changed files detected.",
                [],
                [],
                [],
                []);
        }

        var decisions = new List<AffectedFileDecision>();
        var unmatched = new List<string>();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fallbackReasons = new List<string>();
        var directGameTarget = false;
        var coreTransitiveGame = false;

        foreach (var rawFile in changedFiles)
        {
            var file = rawFile.Replace('\\', '/');
            if (file.StartsWith("./", StringComparison.Ordinal))
            {
                file = file[2..];
            }

            if (string.IsNullOrWhiteSpace(file))
            {
                continue;
            }

            var matchedRules = new List<AffectedRuleConfig>();
            foreach (var rule in map.Rules)
            {
                if (rule.Paths.Any(glob => IsGlobMatch(file, glob)))
                {
                    matchedRules.Add(rule);
                }
            }

            if (matchedRules.Count == 0)
            {
                unmatched.Add(file);
                fallbackReasons.Add($"Unmatched path '{file}' triggers safe fallback to full.");
                decisions.Add(new AffectedFileDecision(
                    file,
                    [],
                    "full",
                    ["full"],
                    "unmatched path -> safe fallback to full"));
                continue;
            }

            var hasFull = false;
            var fileTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ruleNames = new List<string>();

            foreach (var r in matchedRules)
            {
                ruleNames.Add(r.Name);
                if (string.Equals(r.Action, "full", StringComparison.OrdinalIgnoreCase))
                {
                    hasFull = true;
                }

                if (!string.IsNullOrWhiteSpace(r.Project))
                {
                    var closure = GetReverseClosure(graph, r.Project);
                    foreach (var proj in closure)
                    {
                        if (map.TestProjects.TryGetValue(proj, out var targetStr))
                        {
                            if (string.Equals(targetStr, "game:*", StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(r.Project, "src/Pal.Core/Pal.Core.csproj", StringComparison.OrdinalIgnoreCase))
                            {
                                coreTransitiveGame = true;
                                fileTargets.Add($"game:{smokeCategory}");
                            }
                            else
                            {
                                fileTargets.Add(targetStr);
                            }
                        }
                    }
                }

                if (r.Targets is { Count: > 0 })
                {
                    foreach (var targetStr in r.Targets)
                    {
                        if (r.NarrowGameTestCategory && string.Equals(targetStr, "game:*", StringComparison.OrdinalIgnoreCase))
                        {
                            var cats = GetFileGameTestCategories(repositoryRoot, file);
                            if (cats.Count > 0)
                            {
                                foreach (var c in cats)
                                {
                                    fileTargets.Add($"game:{c}");
                                    directGameTarget = true;
                                }
                            }
                            else
                            {
                                fileTargets.Add("game:*");
                                directGameTarget = true;
                            }
                        }
                        else
                        {
                            fileTargets.Add(targetStr);
                            if (targetStr.StartsWith("game:", StringComparison.OrdinalIgnoreCase))
                            {
                                directGameTarget = true;
                            }
                        }
                    }
                }
            }

            if (hasFull)
            {
                fallbackReasons.Add($"File '{file}' matched full-fallback rule ({string.Join(", ", ruleNames)}).");
                decisions.Add(new AffectedFileDecision(
                    file,
                    ruleNames,
                    "full",
                    ["full"],
                    "matched mandatory full-fallback rule"));
            }
            else if (fileTargets.Count > 0)
            {
                foreach (var ft in fileTargets)
                {
                    targets.Add(ft);
                }

                decisions.Add(new AffectedFileDecision(
                    file,
                    ruleNames,
                    "targeted",
                    fileTargets.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
                    "matched target rules"));
            }
            else
            {
                decisions.Add(new AffectedFileDecision(
                    file,
                    ruleNames,
                    "none",
                    [],
                    "docs/reference only (no-op)"));
            }
        }

        if (fallbackReasons.Count > 0)
        {
            return new AffectedSelectionResult(
                map.Version,
                "full",
                string.Join(' ', fallbackReasons),
                changedFiles,
                decisions,
                unmatched,
                FullTargets);
        }

        if (targets.Count == 0)
        {
            return new AffectedSelectionResult(
                map.Version,
                "no-op",
                "Only documentation/reference files changed; no tests required.",
                changedFiles,
                decisions,
                [],
                []);
        }

        if (targets.Contains("game:*"))
        {
            targets.RemoveWhere(t => t.StartsWith("game:", StringComparison.OrdinalIgnoreCase) &&
                                     !string.Equals(t, "game:*", StringComparison.OrdinalIgnoreCase));
        }

        var orderedTargets = targets.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
        var reason = coreTransitiveGame && !directGameTarget
            ? $"Targeted incremental selection (Pal.Core transitive Game narrowed to game:{smokeCategory})."
            : "Targeted incremental selection.";

        return new AffectedSelectionResult(
            map.Version,
            "targeted",
            reason,
            changedFiles,
            decisions,
            [],
            orderedTargets);
    }

    public static async Task<AffectedMapCheckResult> CheckMapIntegrityAsync(
        string repositoryRoot,
        string mapPath = DefaultMapPath,
        CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        var fullMapPath = ResolvePathUnderRoot(repositoryRoot, mapPath);
        if (!File.Exists(fullMapPath))
        {
            return new AffectedMapCheckResult(false, [$"Missing affected map: {fullMapPath}"], 0, []);
        }

        var map = LoadMap(repositoryRoot, mapPath);
        var staticGraph = GetStaticProjectGraph(repositoryRoot);
        var repoRootFull = Path.GetFullPath(repositoryRoot);
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var repoPrefix = repoRootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        // 1) Compare static .csproj ProjectReference graph against live MSBuild evaluation, and verify external Compile links.
        foreach (var proj in staticGraph.Projects)
        {
            var projFull = Path.Combine(repositoryRoot, proj.Replace('/', Path.DirectorySeparatorChar));
            var projDir = Path.GetFullPath(Path.GetDirectoryName(projFull)!);
            var projPrefix = projDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

            var msbuildRes = await ProcessRunner.RunCaptureAsync(
                "dotnet",
                ["msbuild", projFull, "-nologo", "-getItem:ProjectReference", "-getItem:Compile"],
                repositoryRoot,
                cancellationToken).ConfigureAwait(false);

            var combinedRaw = msbuildRes.StdOut + (string.IsNullOrEmpty(msbuildRes.StdErr) ? string.Empty : "\n" + msbuildRes.StdErr);
            if (msbuildRes.ExitCode != 0)
            {
                errors.Add($"MSBuild evaluation failed for {proj}: {combinedRaw.Trim()}");
                continue;
            }

            var jsonStart = msbuildRes.StdOut.IndexOf('{');
            if (jsonStart < 0)
            {
                errors.Add($"MSBuild did not emit JSON for {proj}: {combinedRaw.Trim()}");
                continue;
            }

            using var doc = JsonDocument.Parse(msbuildRes.StdOut[jsonStart..]);
            var evalRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (doc.RootElement.TryGetProperty("Items", out var itemsElem))
            {
                if (itemsElem.TryGetProperty("ProjectReference", out var projRefsElem) && projRefsElem.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in projRefsElem.EnumerateArray())
                    {
                        var refPath = item.TryGetProperty("FullPath", out var fp) && !string.IsNullOrWhiteSpace(fp.GetString())
                            ? fp.GetString()!
                            : Path.Combine(projDir, item.GetProperty("Identity").GetString() ?? string.Empty);
                        var rel = RepoRootResolver.ConvertToRepoRelativePath(repositoryRoot, refPath);
                        evalRefs.Add(rel);
                    }
                }

                var staticRefs = new HashSet<string>(staticGraph.Forward[proj], StringComparer.OrdinalIgnoreCase);
                foreach (var er in evalRefs)
                {
                    if (!staticRefs.Contains(er))
                    {
                        errors.Add($"Graph drift in {proj}: MSBuild reports ProjectReference '{er}' missing from static parser.");
                    }
                }

                foreach (var sr in staticRefs)
                {
                    if (!evalRefs.Contains(sr))
                    {
                        errors.Add($"Graph drift in {proj}: static parser found ProjectReference '{sr}' absent from MSBuild evaluation.");
                    }
                }

                if (itemsElem.TryGetProperty("Compile", out var compileElem) && compileElem.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in compileElem.EnumerateArray())
                    {
                        var compilePath = item.TryGetProperty("FullPath", out var fp) && !string.IsNullOrWhiteSpace(fp.GetString())
                            ? Path.GetFullPath(fp.GetString()!)
                            : Path.GetFullPath(Path.Combine(projDir, item.GetProperty("Identity").GetString() ?? string.Empty));

                        var insideRepo = compilePath.StartsWith(repoPrefix, pathComparison);
                        var insideProj = compilePath.StartsWith(projPrefix, pathComparison);
                        if (insideRepo && !insideProj)
                        {
                            var relCompile = RepoRootResolver.ConvertToRepoRelativePath(repositoryRoot, compilePath);
                            if (ObjOrBinRelRegex.IsMatch(relCompile))
                            {
                                continue;
                            }

                            var sel = ResolveSelection(repositoryRoot, [relCompile], mapPath);
                            if (map.TestProjects.TryGetValue(proj, out var expectedTarget))
                            {
                                if (!string.Equals(sel.Mode, "full", StringComparison.OrdinalIgnoreCase) &&
                                    !sel.Targets.Contains(expectedTarget, StringComparer.OrdinalIgnoreCase))
                                {
                                    errors.Add($"Linked source '{relCompile}' compiled by '{proj}' is not mapped to target '{expectedTarget}' (got: {string.Join(", ", sel.Targets)}).");
                                }
                            }
                        }
                    }
                }
            }
        }

        // 2) Ensure every test project in GodotPal.sln is registered in map.TestProjects.
        foreach (var proj in staticGraph.Projects)
        {
            if (proj.StartsWith("tests/", StringComparison.OrdinalIgnoreCase) && !map.TestProjects.ContainsKey(proj))
            {
                errors.Add($"Solution test project '{proj}' is missing from TestProjects in {mapPath}.");
            }
        }

        // 3) Verify every game:<category> referenced in map exists in tests/Pal.Game.Tests.
        var repoCategories = GetRepositoryGameCategories(repositoryRoot);
        var smokeCat = string.IsNullOrWhiteSpace(map.SmokeGameCategory) ? "Smoke" : map.SmokeGameCategory;
        if (repoCategories.Count > 0 && !repoCategories.Contains(smokeCat, StringComparer.OrdinalIgnoreCase))
        {
            errors.Add($"SmokeGameCategory '{smokeCat}' does not exist in tests/Pal.Game.Tests (found: {string.Join(", ", repoCategories)}).");
        }

        foreach (var rule in map.Rules)
        {
            if (rule.Targets is null)
            {
                continue;
            }

            foreach (var ts in rule.Targets)
            {
                if (ts.StartsWith("game:", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(ts, "game:*", StringComparison.OrdinalIgnoreCase))
                {
                    var cat = ts[5..];
                    if (repoCategories.Count > 0 && !repoCategories.Contains(cat, StringComparer.OrdinalIgnoreCase))
                    {
                        errors.Add($"Rule '{rule.Name}' references unknown Game TestCategory '{cat}' (found: {string.Join(", ", repoCategories)}).");
                    }
                }
            }
        }

        return new AffectedMapCheckResult(errors.Count == 0, errors, staticGraph.Projects.Count, repoCategories);
    }

    private static XmlDocument ReadSafeXml(string path)
    {
        var xml = new XmlDocument();
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit };
        using var reader = XmlReader.Create(path, settings);
        xml.Load(reader);
        return xml;
    }

    private static string ResolvePathUnderRoot(string root, string relativeOrFullPath)
    {
        var fullRoot = Path.GetFullPath(root);
        var candidate = RepoRootResolver.ResolvePathUnderRoot(
            fullRoot,
            relativeOrFullPath.Replace('/', Path.DirectorySeparatorChar));
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var rootPrefix = fullRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!string.Equals(candidate, fullRoot, cmp) && !candidate.StartsWith(rootPrefix, cmp))
        {
            throw new InvalidOperationException($"Path escapes repository root: {relativeOrFullPath}");
        }

        return candidate;
    }
}
