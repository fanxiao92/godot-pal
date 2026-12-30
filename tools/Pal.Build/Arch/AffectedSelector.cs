using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Pal.Build.Core;

namespace Pal.Build.Arch;

public static class AffectedSelector
{
    public const string DefaultMapPath = "tests/affected-map.json";

    private static readonly Regex SlnProjectRegex = new(
        @"Project\(""\{[^""]+\}""\)\s*=\s*""[^""]+"",\s*""([^""]+\.csproj)""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
    };

    public static AffectedMapConfig LoadMap(string repositoryRoot, string mapPath = DefaultMapPath)
    {
        using var stream = File.OpenRead(ResolvePathUnderRoot(repositoryRoot, mapPath));
        return JsonSerializer.Deserialize<AffectedMapConfig>(stream, JsonOptions)
            ?? throw new InvalidDataException("Missing affected map.");
    }

    public static string ConvertGlobToRegex(string glob)
    {
        var norm = glob.Replace('\\', '/');
        if (norm.StartsWith("./", StringComparison.Ordinal)) norm = norm[2..];
        var sb = new StringBuilder(@"\A");
        for (var i = 0; i < norm.Length; i++)
        {
            if (norm[i] == '*' && i + 1 < norm.Length && norm[i + 1] == '*')
            {
                i++;
                if (i + 1 < norm.Length && norm[i + 1] == '/')
                {
                    sb.Append("(?:.*/)?");
                    i++;
                }
                else sb.Append(".*");
            }
            else if (norm[i] == '*') sb.Append("[^/]*");
            else if (norm[i] == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(norm[i].ToString()));
        }
        return sb.Append(@"\z").ToString();
    }

    public static bool IsGlobMatch(string relativePath, string glob)
    {
        var path = relativePath.StartsWith("./", StringComparison.Ordinal) ? relativePath[2..] : relativePath;
        return Regex.IsMatch(path, ConvertGlobToRegex(glob), RegexOptions.Singleline | RegexOptions.NonBacktracking);
    }

    public static IReadOnlyList<string> GetSolutionProjects(string repositoryRoot)
    {
        var slnPath = Path.Combine(repositoryRoot, "GodotPal.sln");
        if (!RepoHygieneChecker.IsScanFile(repositoryRoot, slnPath))
            throw new FileNotFoundException("Solution file not found: GodotPal.sln");

        var content = File.ReadAllText(slnPath, Encoding.UTF8);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var projects = new SortedSet<string>(StringComparer.Ordinal);
        foreach (Match m in SlnProjectRegex.Matches(content))
        {
            var project = m.Groups[1].Value.Replace('\\', '/');
            if (seen.TryGetValue(project, out var existing) && existing != project)
                throw new IOException("Ambiguous solution project casing.");
            if (!seen.Add(project) || !projects.Add(project) || project.Split('/').Any(p => p is "" or "." or ".."))
                throw new InvalidDataException("Invalid solution project path.");
        }
        if (projects.Count == 0) throw new InvalidDataException("Empty solution project graph.");
        return [.. projects];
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
        var forward = projects.ToDictionary(p => p, _ => new List<string>(), StringComparer.Ordinal);
        var reverse = projects.ToDictionary(p => p, _ => new List<string>(), StringComparer.Ordinal);
        var graph = new StaticProjectGraph(projects, forward, reverse);
        foreach (var project in projects)
        {
            var fullPath = CheckedProjectPath(repositoryRoot, project);
            using var reader = XmlReader.Create(fullPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            var xml = XDocument.Load(reader);
            if (xml.Root?.Name.LocalName != "Project") throw new InvalidDataException("Invalid solution project.");
            foreach (var source in xml.Descendants().Where(n => n.Name.LocalName == "Compile" && n.Attribute("Include") != null &&
                n.Ancestors().All(a => a.Name.LocalName != "Target")))
            {
                var include = source.Attribute("Include")!.Value.Replace('\\', '/');
                var path = ResolvePathUnderRoot(repositoryRoot, Path.Combine(Path.GetDirectoryName(fullPath)!, include));
                var relative = RepoRootResolver.ConvertToRepoRelativePath(repositoryRoot, path);
                if (relative.StartsWith(project[..(project.LastIndexOf('/') + 1)], StringComparison.Ordinal)) continue;
                if (!File.Exists(path)) throw new InvalidDataException("Missing linked compile input.");
                graph.LinkedInputs.Add((relative, project));
            }
            foreach (var node in xml.Descendants().Where(n => n.Name.LocalName == "ProjectReference"))
            {
                var include = node.Attribute("Include")?.Value.Replace('\\', '/')
                    ?? throw new InvalidDataException("Missing ProjectReference include.");
                var path = Path.Combine(Path.GetDirectoryName(fullPath)!, include);
                var dependency = RepoRootResolver.ConvertToRepoRelativePath(repositoryRoot, path);
                if (!reverse.TryGetValue(dependency, out var dependents))
                    throw new InvalidDataException("ProjectReference is not registered in the solution.");
                if (forward[project].Contains(dependency)) continue;
                forward[project].Add(dependency);
                dependents.Add(project);
            }
        }
        var remaining = forward.ToDictionary(pair => pair.Key, pair => pair.Value.Count, StringComparer.Ordinal);
        var ready = new Queue<string>(projects.Where(p => remaining[p] == 0));
        while (ready.TryDequeue(out var resolved))
        {
            foreach (var dependent in reverse[resolved])
                if (--remaining[dependent] == 0) ready.Enqueue(dependent);
        }
        if (remaining.Values.Any(count => count != 0)) throw new InvalidDataException("Cyclic solution graph.");
        return graph;
    }

    public static IReadOnlyList<string> GetReverseClosure(StaticProjectGraph graph, string project)
    {
        if (!graph.Reverse.ContainsKey(project)) throw new InvalidDataException("Unknown affected project.");
        var visited = new SortedSet<string>(StringComparer.Ordinal) { project };
        var queue = new Queue<string>();
        queue.Enqueue(project);
        while (queue.TryDequeue(out var current))
        {
            foreach (var dependent in graph.Reverse[current])
                if (visited.Add(dependent)) queue.Enqueue(dependent);
        }
        return [.. visited];
    }

    public static IReadOnlyList<string> GetFileGameTestCategories(string repositoryRoot, string relativePath) =>
        AffectedRules.ReadCategories(ResolvePathUnderRoot(repositoryRoot, relativePath));

    public static IReadOnlyList<string> GetRepositoryGameCategories(string repositoryRoot) =>
        AffectedRules.GameSources(repositoryRoot, GetStaticProjectGraph(repositoryRoot)).SelectMany(file => AffectedRules.ReadCategories(file))
            .Distinct().Order(StringComparer.Ordinal).ToArray();

    public static async Task<GitChangedFilesResult> GetChangedFilesFromGitAsync(
        string repositoryRoot, string? baseRef, CancellationToken cancellationToken = default)
    {
        try
        {
            return await new AffectedGit(repositoryRoot, cancellationToken).CompareAsync(baseRef).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not CheckProcessException)
        {
            throw new AffectedAnalysisException("affected.git", "Cannot read or interpret Git comparison data.");
        }
    }

    public static async Task<AffectedSelectionResult> AnalyzeAsync(
        string repositoryRoot, string? baseRef, bool forceAll = false, CancellationToken cancellationToken = default)
    {
        var comparison = await GetChangedFilesFromGitAsync(repositoryRoot, baseRef, cancellationToken).ConfigureAwait(false);
        return Select(repositoryRoot, comparison.Files, comparison.Git, DefaultMapPath, forceAll);
    }

    public static AffectedSelectionResult ResolveSelection(
        string repositoryRoot, IReadOnlyList<string> changedFiles, string mapPath = DefaultMapPath, bool forceAll = false) =>
        Select(repositoryRoot, changedFiles, (changedFiles as ComparedPaths)?.Git, mapPath, forceAll);

    public static IReadOnlyList<AffectedSelectionResult> ResolveSelections(
        string repositoryRoot,
        IReadOnlyList<IReadOnlyList<string>> changedFileSets,
        string mapPath = DefaultMapPath,
        bool forceAll = false,
        GitComparison? git = null)
    {
        try
        {
            var (rules, _) = ReadRules(repositoryRoot, mapPath);
            var results = new AffectedSelectionResult[changedFileSets.Count];
            for (var i = 0; i < changedFileSets.Count; i++)
            {
                var files = changedFileSets[i];
                var effectiveGit = (files as ComparedPaths)?.Git ?? git;
                rules.CheckMissingSources(effectiveGit);
                if (rules.Errors.Count != 0) throw rules.Errors[0];
                results[i] = rules.Select(files, effectiveGit, forceAll);
            }
            return results;
        }
        catch (Exception ex) when (ex is not AffectedAnalysisException and not OperationCanceledException)
        {
            throw new AffectedAnalysisException("affected.selection", "Cannot compute affected test selection.");
        }
    }

    private static AffectedSelectionResult Select(string repositoryRoot, IReadOnlyList<string> changedFiles,
        GitComparison? git, string mapPath, bool forceAll)
    {
        try
        {
            var (rules, _) = ReadRules(repositoryRoot, mapPath);
            rules.CheckMissingSources(git);
            if (rules.Errors.Count != 0) throw rules.Errors[0];
            return rules.Select(changedFiles, git, forceAll);
        }
        catch (Exception ex) when (ex is not AffectedAnalysisException and not OperationCanceledException)
        {
            throw new AffectedAnalysisException("affected.selection", "Cannot compute affected test selection.");
        }
    }

    private static (AffectedRules Rules, StaticProjectGraph Graph) ReadRules(string root, string mapPath)
    {
        var stage = "affected.map";
        try
        {
            var map = LoadMap(root, mapPath);
            stage = "affected.graph";
            var graph = GetStaticProjectGraph(root);
            stage = "affected.rule";
            return (new AffectedRules(root, map, graph), graph);
        }
        catch (Exception ex) when (ex is not AffectedAnalysisException and not OperationCanceledException)
        {
            throw new AffectedAnalysisException(stage, "Cannot load or validate verification inputs.");
        }
    }

    public static Task<AffectedMapCheckResult> CheckMapIntegrityAsync(
        string repositoryRoot, string mapPath = DefaultMapPath, CancellationToken cancellationToken = default,
        Action<string, int>? processExited = null) =>
        CheckMapIntegrityForComparisonAsync(repositoryRoot, null, mapPath, cancellationToken, processExited);

    public static async Task<AffectedMapCheckResult> CheckMapIntegrityForComparisonAsync(
        string repositoryRoot, GitComparison? comparison, string mapPath = DefaultMapPath,
        CancellationToken cancellationToken = default, Action<string, int>? processExited = null)
    {
        try
        {
            var (rules, graph) = ReadRules(repositoryRoot, mapPath);
            // Standalone check-map has no plan. Only consult Git if an absent source needs a D/R witness.
            if (rules.HasMissingSources && comparison == null && rules.Errors.Count == 0 && Path.Exists(Path.Combine(repositoryRoot, ".git")))
                comparison = (await GetChangedFilesFromGitAsync(repositoryRoot, null, cancellationToken).ConfigureAwait(false)).Git;
            rules.CheckMissingSources(comparison);
            if (rules.Errors.Count == 0 && graph.Projects.Count > 0)
            {
                async Task<(string Project, HashSet<string> References, List<string> Compiles)> EvaluateProjectAsync(string project, CancellationToken ct)
                {
                    var full = ResolvePathUnderRoot(repositoryRoot, project);
                    var result = await ProcessRunner.RunCaptureAsync("dotnet",
                        ["msbuild", full, "-nologo", "-getItem:ProjectReference", "-getItem:Compile"],
                        repositoryRoot, ct).ConfigureAwait(false);
                    processExited?.Invoke("msbuild", result.ExitCode);
                    if (result.ExitCode != 0)
                        throw new CheckProcessException("msbuild", result.ExitCode, $"MSBuild evaluation failed (exit {result.ExitCode}).");
                    var start = result.StdOut.IndexOf('{');
                    if (start < 0) throw new InvalidDataException("MSBuild did not emit JSON.");
                    using var doc = JsonDocument.Parse(result.StdOut[start..]);
                    var items = doc.RootElement.GetProperty("Items");
                    var dir = Path.GetDirectoryName(full)!;
                    string ItemPath(JsonElement item)
                    {
                        var path = item.TryGetProperty("FullPath", out var fp) ? fp.GetString() : item.GetProperty("Identity").GetString();
                        if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("Empty MSBuild path.");
                        return RepoRootResolver.ConvertToRepoRelativePath(repositoryRoot, Path.GetFullPath(path, dir));
                    }
                    var references = items.GetProperty("ProjectReference").EnumerateArray().Select(ItemPath).ToHashSet(StringComparer.Ordinal);
                    var compiles = items.GetProperty("Compile").EnumerateArray().Select(ItemPath).ToList();
                    return (project, references, compiles);
                }

                // Evaluate the first project serially as a fail-fast probe before bounded parallel fan-out.
                var evaluated = new (string Project, HashSet<string> References, List<string> Compiles)[graph.Projects.Count];
                evaluated[0] = await EvaluateProjectAsync(graph.Projects[0], cancellationToken).ConfigureAwait(false);

                if (graph.Projects.Count > 1)
                {
                    var maxParallel = Math.Clamp(Environment.ProcessorCount, 2, 8);
                    using var gate = new SemaphoreSlim(maxParallel, maxParallel);
                    var tasks = new Task[graph.Projects.Count - 1];
                    for (var i = 1; i < graph.Projects.Count; i++)
                    {
                        var idx = i;
                        var proj = graph.Projects[idx];
                        tasks[idx - 1] = Task.Run(async () =>
                        {
                            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                            try
                            {
                                evaluated[idx] = await EvaluateProjectAsync(proj, cancellationToken).ConfigureAwait(false);
                            }
                            finally
                            {
                                gate.Release();
                            }
                        }, cancellationToken);
                    }
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }

                foreach (var (project, references, compiles) in evaluated)
                {
                    if (!references.SetEquals(graph.Forward[project])) rules.Errors.Add(new("affected.graph", "ProjectReference graph drift."));

                    foreach (var file in compiles)
                    {
                        if (file.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(file))
                            throw new AffectedAnalysisException("affected.linked-input", "External compile input.");
                        if (file.Split('/').Any(part => part is "bin" or "obj" or ".godot")) continue;
                        if (file.StartsWith(project[..(project.LastIndexOf('/') + 1)], StringComparison.Ordinal))
                            rules.CheckInternalInput(file, project);
                        else rules.CheckLinkedInput(file, project);
                    }
                }
            }
            return new AffectedMapCheckResult(rules.Errors.Count == 0, rules.Errors.Select(e => e.SafeMessage).Distinct().ToArray(),
                graph.Projects.Count, rules.Categories);
        }
        catch (AffectedAnalysisException ex)
        {
            return new AffectedMapCheckResult(false, [ex.SafeMessage], 0, []);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not CheckProcessException)
        {
            return new AffectedMapCheckResult(false, ["affected.evaluation: Cannot validate MSBuild inputs."], 0, []);
        }
    }

    private static string ResolvePathUnderRoot(string root, string relativeOrFullPath)
    {
        var candidate = RepoRootResolver.ResolvePathUnderRoot(root, relativeOrFullPath);
        var relative = Path.GetRelativePath(root, candidate);
        if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar)[0] == "..")
            throw new InvalidOperationException("Path escapes repository root.");
        return candidate;
    }
}
