using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Pal.Build.Testing;

namespace Pal.Build.Arch;

internal sealed class AffectedRules
{
    private static readonly string[] BusinessIds =
    [
        "Menu", "Inventory", "Shop", "Dialogue", "Exploration", "Battle", "Mobile", "Audio", "SaveLoad", "Extract", "BattleSolver", "GAS", "GameplayInventory", "TableData", "Rpg",
    ];
    // These are the executable bindings in TestOrchestrator, not interchangeable target labels.
    private static readonly Dictionary<string, string> ProjectBindings = new(StringComparer.Ordinal)
    {
        ["tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj"] = "core-unit",
        ["tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj"] = "gas-unit",
        ["tests/Pal.Gameplay.GAS.GodotTests/Pal.Gameplay.GAS.GodotTests.csproj"] = "gas-godot",
        ["tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj"] = "inventory-unit",
        ["tests/Pal.Gameplay.TableData.UnitTests/Pal.Gameplay.TableData.UnitTests.csproj"] = "tabledata-unit",
        ["tests/Pal.Rpg.Tests/Pal.Rpg.Tests.csproj"] = "rpg-unit",
        ["tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj"] = "analyzers-unit",
        ["tests/Pal.Build.Tests/Pal.Build.Tests.csproj"] = "build-unit",
        ["tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj"] = "extract-unit",
        ["tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj"] = "extract-integration",
        ["tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj"] = "solver-unit",
        ["tests/Pal.BattleSolver.IntegrationTests/Pal.BattleSolver.IntegrationTests.csproj"] = "solver-integration",
        ["tests/Pal.Prepare.Tests/Pal.Prepare.Tests.csproj"] = "prepare",
        ["tests/Pal.Game.Tests/Pal.Game.Tests.csproj"] = "game:*",
    };
    private static readonly string[] FullTargets = [.. ProjectBindings.Values];

    private static readonly Regex Identifier = new(@"\A[A-Za-z][A-Za-z0-9_-]{0,79}\z");
    private static readonly Regex Attributes = new(@"(?:\[[^\[\]]+\]\s*)+", RegexOptions.NonBacktracking);
    private static readonly Regex Suite = new(@"\bTestSuite(?:Attribute)?\b");
    private static readonly Regex ClassDeclaration = new(@"\G(?:(?:public|internal|private|protected|sealed|abstract|partial|static|new)\s+)*class\s+");
    private static readonly Regex FileNamespace = new(@"\bnamespace\s+(Pal\.Game\.Tests(?:\.\w+)*)\s*;");
    private static readonly Regex PublicSuite = new(@"\G([\p{L}_]\w*Tests)\s*(?=[:{])");
    private static readonly Regex CategoryName = new(@"\bTestCategory(?:Attribute)?\b");
    private static readonly Regex Category = new(@"(?:\[|,)\s*(?:global::)?(?:GdUnit4\.)?TestCategory(?:Attribute)?\s*\(\s*""([^""]+)""\s*\)");

    private readonly AffectedMapConfig map;
    private readonly StaticProjectGraph graph;
    private readonly Dictionary<string, string[]> gameFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]?> publicSuites = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> projectTargets = new(StringComparer.Ordinal);
    private readonly List<(AffectedRuleConfig Rule, Regex Pattern)> patterns = [];
    internal List<AffectedAnalysisException> Errors { get; } = [];
    private readonly List<(string Path, int Rule)> missingSources = [];
    internal bool HasMissingSources => missingSources.Count != 0;
    public string[] Categories { get; }

    internal AffectedRules(string root, AffectedMapConfig map, StaticProjectGraph graph)
    {
        this.map = map;
        this.graph = graph;
        // Preview and shallow checkouts cannot depend on the diff to find newly compiled tests.
        var sources = TestSources(root, "tests/").ToArray();
        foreach (var file in GameSources(sources, graph))
            gameFiles.Add(file, ReadCategories(Path.Combine(root, file), publicSuites));
        Categories = Sorted(gameFiles.Values.SelectMany(categories => categories));
        ValidateMap(root);
        var projects = graph.Projects.Where(ProjectBindings.ContainsKey).ToArray();
        var linked = graph.LinkedInputs.Where(input => ProjectBindings.ContainsKey(input.Project))
            .Select(input => input.File).ToHashSet(StringComparer.Ordinal);
        foreach (var file in sources)
        {
            var project = projects.FirstOrDefault(p => file.StartsWith(ProjectDirectory(p), StringComparison.Ordinal));
            if (project != null) CheckInternalInput(file, project);
            else if (!linked.Contains(file)) Errors.Add(Unowned(file));
        }
        // Preview does not run MSBuild. Check explicit links before even a forced or untrusted full selection.
        foreach (var (file, project) in graph.LinkedInputs) CheckLinkedInput(file, project);
    }

    private const string GameProject = "tests/Pal.Game.Tests/Pal.Game.Tests.csproj";
    private const string GameTestDirectory = "tests/Pal.Game.Tests/Tests/";

    internal static IEnumerable<string> GameSources(string root, StaticProjectGraph graph) =>
        GameSources(TestSources(root, ProjectDirectory(GameProject)), graph).Select(path => Path.Combine(root, path));

    private static IEnumerable<string> GameSources(IEnumerable<string> sources, StaticProjectGraph graph) =>
        sources.Where(file => file.StartsWith(ProjectDirectory(GameProject), StringComparison.Ordinal))
            .Concat(graph.LinkedInputs.Where(input => input.Project == GameProject).Select(input => input.File))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    private static IEnumerable<string> TestSources(string root, string directory)
    {
        var dir = Path.Combine(root, directory);
        if (!Directory.Exists(dir) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) yield break;
        foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            var path = directory + entry.Name;
            if (RepoHygieneChecker.IsTestStagingDirectory(path)) continue;
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            if (entry is DirectoryInfo)
            {
                if (entry.Name is "bin" or "obj" or ".godot" or "TestResults" or ".git" or ".artifacts" ||
                    path is "tests/Pal.Game.Tests/Fixtures/DotnetBoundary" or "tests/Pal.Game.Tests/gdunit4_testadapter_v5" or
                        "tests/Pal.Game.Tests/Assets" or "tests/Pal.Game.Tests/T3Real" or "tests/Pal.Game/Assets" or
                        "tests/Pal.Gameplay.GAS.GodotTests/gdunit4_testadapter_v5" or "tests/Pal.Gameplay.GAS.GodotTests/addons") continue;
                foreach (var file in TestSources(root, path + "/")) yield return file;
            }
            else if (entry.Name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) yield return path;
        }
    }

    private static string SourceId(string path) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..12];

    private static AffectedAnalysisException Unowned(string file) =>
        new("affected.test-owner", $"No registered owner for test source {SourceId(file)}.");

    internal void CheckInternalInput(string file, string project)
    {
        if (!ProjectBindings.TryGetValue(project, out var target) ||
            file.StartsWith("tests/Pal.Game.Tests/gdunit4_testadapter_v5/", StringComparison.Ordinal) ||
            file.StartsWith("tests/Pal.Gameplay.GAS.GodotTests/gdunit4_testadapter_v5/", StringComparison.Ordinal) ||
            file.StartsWith("tests/Pal.Gameplay.GAS.GodotTests/addons/", StringComparison.Ordinal) ||
            file.StartsWith(ProjectDirectory(project) + "TestResults/", StringComparison.Ordinal)) return;
        var matches = Matches(file);
        // Only a whole-project full rule (Build/Analyzers) may omit its own target. A full fallback
        // elsewhere is not evidence that a nested source has an owner.
        if (!matches.Any(r => r.Targets?.Contains(target) == true ||
                r.Action == "full" && r.Paths.Contains(ProjectDirectory(project) + "**")) ||
            project == GameProject && !gameFiles.ContainsKey(file) ||
            file.StartsWith(GameTestDirectory, StringComparison.Ordinal) && !matches.Any(r => r.NarrowGameTestCategory))
            Errors.Add(Unowned(file));
    }

    // Category ownership is per suite, not per file: a second uncategorized suite cannot borrow the first one's tag.
    internal static string[] ReadCategories(string file, Dictionary<string, string[]?>? index = null)
    {
        if (!File.Exists(file) || !file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return [];
        var source = File.ReadAllText(file);
        var text = AttributeView(source);
        var categories = new SortedSet<string>(StringComparer.Ordinal);
        var suites = 0;
        var classLabels = 0;
        var scope = index == null ? null : FileNamespace.Match(text);
        var labels = new List<(string Type, string[]? Names)>();
        AffectedAnalysisException InvalidSuite() => new("affected.test-owner", $"Missing or ambiguous Game suite ownership (source {SourceId(Path.GetFileName(file))}, suite {suites}).");
        foreach (Match attributes in Attributes.Matches(text))
        {
            var count = Suite.Count(attributes.Value);
            if (count == 0) continue;
            suites++;
            var declaration = ClassDeclaration.Match(text, attributes.Index + attributes.Length);
            if (count != 1 || !declaration.Success) throw InvalidSuite();
            var names = Category.Matches(attributes.Value).Select(match => match.Groups[1])
                .Select(group => source.Substring(attributes.Index + group.Index, group.Length)).ToArray();
            if (names.Length == 0 || names.Length != CategoryName.Count(attributes.Value) ||
                names.Any(name => !Identifier.IsMatch(name))) throw InvalidSuite();
            classLabels += names.Length;
            if (names.Contains("RealAssets") || names.Contains("E2E"))
            {
                if (names.Any(name => name is not ("RealAssets" or "E2E")))
                    throw InvalidSuite();
                continue;
            }
            categories.UnionWith(names);
            if (scope is { Success: true } && scope.Index < attributes.Index)
            {
                var name = PublicSuite.Match(text, declaration.Index + declaration.Length);
                var prefix = text.AsSpan(0, attributes.Index);
                if (name.Success && prefix.Count('{') == prefix.Count('}'))
                {
                    var unique = Sorted(names);
                    var simple = Regex.IsMatch(declaration.Value, @"\bpublic\b") && !Regex.IsMatch(declaration.Value, @"\bpartial\b");
                    labels.Add(($"{scope.Groups[1].Value}.{name.Groups[1].Value}", simple && unique.Length == names.Length ? unique : null));
                }
            }
        }
        // Do not project method-level categories onto every case, or borrow a sibling suite's labels.
        if (index != null && labels.Count != 0)
        {
            var classOnly = classLabels == CategoryName.Count(text) && Regex.Count(text, @"\bnamespace\b") == 1;
            foreach (var (type, names) in labels)
                if (!index.TryAdd(type, classOnly ? names : null)) index[type] = null;
        }
        // A marker outside the supported attribute grammar must not disappear beside a valid sibling.
        if (suites != Suite.Count(text) || suites == 0 && (file.EndsWith("Tests.cs", StringComparison.Ordinal) ||
            Regex.IsMatch(text, @"(?:\[|,)\s*(?:global::)?(?:GdUnit4\.)?TestCase(?:Attribute)?\b"))) throw InvalidSuite();
        return [.. categories];
    }

    // Keep offsets for literal category arguments. Comments become whitespace; strings and chars
    // become opaque tokens, so neither embedded attributes nor comment delimiters in them are code.
    private static string AttributeView(string source)
    {
        var view = source.ToCharArray();
        var i = 0;
        char Peek(int offset = 0) => i + offset < source.Length ? source[i + offset] : '\0';
        static AffectedAnalysisException Invalid() => new("affected.test-owner", "Cannot determine Game suite boundaries.");

        bool SkipComment()
        {
            if (Peek() != '/' || Peek(1) is not ('/' or '*')) return false;
            i += 2;
            if (source[i - 1] == '/')
                while (i < source.Length && Peek() is not ('\r' or '\n')) i++;
            else
            {
                var end = source.IndexOf("*/", i, StringComparison.Ordinal);
                if (end < 0) throw Invalid();
                i = end + 2;
            }
            return true;
        }

        bool SkipLiteral(int depth)
        {
            if (depth > 64) throw Invalid();
            var delimiter = Peek();
            if (delimiter is not ('\'' or '"')) return false;
            var verbatim = i > 0 && source[i - 1] == '@' || i > 1 && source[i - 2] == '@' && source[i - 1] == '$';
            var interpolated = i > 0 && source[i - 1] == '$' || i > 1 && source[i - 2] == '$' && source[i - 1] == '@';
            if (!verbatim && delimiter == '"' && Peek(1) == '"' && Peek(2) == '"')
            {
                var start = i;
                while (Peek() == '"') i++;
                var quotes = source[start..i];
                var end = source.IndexOf(quotes, i, StringComparison.Ordinal);
                if (end < 0) throw Invalid();
                i = end + quotes.Length;
                return true;
            }
            i++;
            while (i < source.Length)
            {
                var ch = source[i++];
                if (!verbatim && ch == '\\') i++;
                else if (verbatim && ch == '"' && Peek() == '"') i++;
                else if (ch == delimiter) return true;
                else if (interpolated && ch == '{')
                {
                    if (Peek() == '{') { i++; continue; }
                    var braces = 1;
                    while (braces != 0)
                    {
                        if (i >= source.Length) throw Invalid();
                        if (SkipComment() || SkipLiteral(depth + 1)) continue;
                        if (Peek() == '{') braces++;
                        if (Peek() == '}') braces--;
                        i++;
                    }
                }
            }
            throw Invalid();
        }

        while (i < source.Length)
        {
            var start = i;
            if (SkipComment()) Array.Fill(view, ' ', start, i - start);
            else if (SkipLiteral(0)) Array.Fill(view, '_', start + 1, i - start - 2);
            else i++;
        }
        if (view.AsSpan().Contains('#')) ApplyDebugConditions(view);
        return new string(view);
    }

    // TestOrchestrator runs Game in Debug. Only resolve simple conditions with known values;
    // null means a branch might run. Never infer arbitrary build symbols from the Pal.Build host.
    private static void ApplyDebugConditions(Span<char> remaining)
    {
        var symbols = new Dictionary<string, bool?>(StringComparer.Ordinal)
        {
            ["DEBUG"] = true, ["true"] = true, ["false"] = false,
        };
        bool? Condition(string expression)
        {
            var negate = false;
            while (expression.StartsWith('!') || expression.StartsWith('(') && expression.EndsWith(')'))
            {
                if (expression[0] == '!')
                {
                    negate = !negate;
                    expression = expression[1..].TrimStart();
                }
                else expression = expression[1..^1].Trim();
            }
            var value = symbols.GetValueOrDefault(expression);
            return negate ? !value : value;
        }

        static AffectedAnalysisException Ambiguous() =>
            new("affected.test-owner", "Cannot determine conditional Game suite ownership in Debug.");
        var branches = new Stack<(bool? Parent, bool? Pending, bool HasElse)>();
        bool? active = true;
        while (!remaining.IsEmpty)
        {
            var end = remaining.IndexOfAny('\r', '\n');
            var line = end < 0 ? remaining : remaining[..end];
            remaining = end < 0 ? default : remaining[(end + 1)..];
            var text = line.Trim();
            if (text.IsEmpty) continue;
            if (text[0] != '#')
            {
                if (active == false) line.Fill(' ');
                else if (active == null)
                {
                    if (Suite.IsMatch(text) || CategoryName.IsMatch(text)) throw Ambiguous();
                    // Don't join attributes across unknown code or accept a conditional literal as proof.
                    line.Fill('?');
                }
                continue;
            }

            var directive = Regex.Match(text.ToString(), @"^#\s*(\w+)(.*)$");
            var keyword = directive.Groups[1].Value;
            var argument = directive.Groups[2].Value.Trim();
            line.Fill(' ');
            if (keyword is "define" or "undef")
            {
                if (active != false) symbols[argument] = active == true ? keyword == "define" : null;
                continue;
            }
            if (keyword == "if")
            {
                var condition = Condition(argument);
                branches.Push((active, active & !condition, false));
                active &= condition;
            }
            else if (keyword is "elif" or "else" or "endif")
            {
                if (!branches.TryPop(out var branch)) throw Ambiguous();
                if (keyword == "endif") { active = branch.Parent; continue; }
                if (branch.HasElse) throw Ambiguous();
                var condition = keyword == "else" ? true : Condition(argument);
                active = branch.Pending & condition;
                branches.Push((branch.Parent, branch.Pending & !condition, keyword == "else"));
            }
        }
        if (branches.Count != 0) throw Ambiguous();
    }

    private void ValidateMap(string root)
    {
        if (map.Version != 2 || map.SmokeGameCategory != "Smoke" || !Categories.Contains("Smoke") ||
            !Categories.SequenceEqual(map.GameCategories.Order(StringComparer.Ordinal)) || Categories.Any(c => !Identifier.IsMatch(c)))
            Errors.Add(new("affected.categories", "Affected map version, Smoke or registered Game categories do not match the repository."));

        foreach (var project in graph.Projects.Where(p => p.StartsWith("tests/", StringComparison.Ordinal)))
            if (!map.TestProjects.ContainsKey(project)) Errors.Add(new("affected.project-binding", "Solution test project missing from TestProjects."));
        if (map.TestProjects.Count != ProjectBindings.Count || ProjectBindings.Any(pair =>
            !graph.Reverse.ContainsKey(pair.Key) || !map.TestProjects.TryGetValue(pair.Key, out var target) || target != pair.Value))
            Errors.Add(new("affected.project-binding", "Test project and executable target do not match."));

        var names = new HashSet<string>(StringComparer.Ordinal);
        var previous = new List<(string Glob, AffectedRuleConfig Rule)>();
        var sharedInputs = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < map.Rules.Count; index++)
        {
            var rule = map.Rules[index];
            void InvalidRule(string detail, string code = "affected.rule") => Errors.Add(new(code, $"Rule #{index + 1}: {detail}"));
            if (!Identifier.IsMatch(rule.Name) || !names.Add(rule.Name) || rule.Paths.Count == 0 ||
                rule.Action is not (null or "full" or "none"))
                InvalidRule("Invalid or duplicate affected rule.");
            var targets = rule.Targets ?? [];
            foreach (var target in targets)
            {
                if (FullTargets.Contains(target)) continue;
                if (target.StartsWith("game:", StringComparison.Ordinal) && Identifier.IsMatch(target[5..]))
                {
                    if (!Categories.Contains(target[5..])) InvalidRule($"Unknown Game TestCategory '{target[5..]}'.", "affected.categories");
                }
                else InvalidRule("Unknown test target.");
            }
            if (rule.Modules.Except(BusinessIds).Any() || rule.Sets.Except(rule.Modules).Any() ||
                rule.Modules.Count != rule.Modules.Distinct().Count() || rule.Sets.Count != rule.Sets.Distinct().Count())
                InvalidRule("Invalid module or business set reference.");
            if (rule.Project is { } project)
            {
                if (!graph.Reverse.ContainsKey(project) || map.TestProjects.ContainsKey(project) ||
                    rule.Paths.Any(path => !path.StartsWith(ProjectDirectory(project), StringComparison.Ordinal)))
                    InvalidRule("Unknown or mismatched production project.", "affected.project-binding");
                else
                {
                    if (!projectTargets.TryGetValue(project, out var consumers))
                    {
                        consumers = Sorted(AffectedSelector.GetReverseClosure(graph, project)
                            .Where(map.TestProjects.ContainsKey).Select(p => map.TestProjects[p]));
                        projectTargets.Add(project, consumers);
                    }
                    if (consumers.Length == 0 || consumers.Contains("game:*") && rule.Sets.Count == 0)
                        InvalidRule("Project has no mapped tests or lacks a required Game business set.");
                }
            }
            if (rule.Action == "none" && (targets.Count != 0 || rule.Project != null || rule.Modules.Count != 0 ||
                rule.Paths.Any(path => !IsAllowedDocumentationGlob(path))))
                InvalidRule("Only an explicit documentation scope can be exempt.");
            if (rule.Action == null && rule.Project == null && targets.Count == 0)
                InvalidRule("Empty selection rule.");
            if (rule.NarrowGameTestCategory && (!targets.Contains("game:*") || rule.Paths.Any(p => !p.StartsWith("tests/Pal.Game.Tests/Tests/", StringComparison.Ordinal))))
                InvalidRule("Invalid Game category narrowing.");
            foreach (var glob in rule.Paths)
            {
                if (glob.Contains('\\') || glob.Split('/').Any(p => p is "" or "." or ".." || (p.Contains("**", StringComparison.Ordinal) && p != "**")))
                    throw new AffectedAnalysisException("affected.rule", $"Rule #{index + 1}: invalid glob.");
                if ((glob.StartsWith("src/", StringComparison.Ordinal) || glob.StartsWith("tools/", StringComparison.Ordinal) ||
                    glob.StartsWith("tests/", StringComparison.Ordinal)) && rule.Action != "none" &&
                    glob.IndexOfAny(['*', '?']) < 0 && !MappedFileExists(root, glob))
                    missingSources.Add((glob, index + 1));
                var isStandaloneAddonGlob = glob.StartsWith("addons/", StringComparison.Ordinal) &&
                    rule.Project == null && rule.Modules.Count > 0 && targets.Count > 0 &&
                    targets.All(t => !t.StartsWith("game:", StringComparison.Ordinal));
                var isStandalonePureLibraryGlob = rule.Action == null && rule.Project != null &&
                    (rule.Project.StartsWith("src/Pal.Gameplay.", StringComparison.Ordinal) ||
                     string.Equals(rule.Project, "src/Pal.Rpg/Pal.Rpg.csproj", StringComparison.Ordinal)) &&
                    rule.Modules.Count == 1 &&
                    projectTargets.TryGetValue(rule.Project, out var libConsumers) &&
                    !libConsumers.Contains("game:*") &&
                    glob == ProjectDirectory(rule.Project) + "**/*.cs";
                if (rule.Action == null && !glob.StartsWith("tests/", StringComparison.Ordinal) && !isStandaloneAddonGlob && !isStandalonePureLibraryGlob &&
                    (rule.Project == null || rule.Modules.Count == 0 || glob.Contains('*') || glob.Contains('?')))
                    InvalidRule("Production targeting requires explicit owned files, not a catch-all.", "affected.rule-conflict");
                if (rule.Action == null && glob.StartsWith("tests/", StringComparison.Ordinal) &&
                    !map.TestProjects.Any(pair => glob.StartsWith(ProjectDirectory(pair.Key), StringComparison.Ordinal) && targets.Contains(pair.Value)))
                    InvalidRule("Targeted test rule is missing its owning project target.", "affected.test-owner");
                var pattern = new Regex(AffectedSelector.ConvertGlobToRegex(glob), RegexOptions.NonBacktracking | RegexOptions.Singleline);
                foreach (var (other, owner) in previous)
                {
                    if (owner == rule || owner.Action == "full" && rule.Action == "full") continue;
                    if (Overlap(glob, other))
                        InvalidRule($"Overlaps rule #{map.Rules.IndexOf(owner) + 1}; declare the union in one owner.", "affected.rule-conflict");
                }
                patterns.Add((rule, pattern));
                previous.Add((glob, rule));
            }
            // Risk is additive within a single registered owner; never override competing globs.
            foreach (var file in rule.SharedInputs)
            {
                if (rule.Action != null || !file.StartsWith("tests/", StringComparison.Ordinal) ||
                    !file.EndsWith(".cs", StringComparison.Ordinal) || file.IndexOfAny(['*', '?', '\\', ':']) >= 0 ||
                    file.Split('/').Any(segment => segment is "" or "." or "..") || !sharedInputs.Add(file) ||
                    !patterns.Any(p => p.Rule == rule && p.Pattern.IsMatch(file)))
                    InvalidRule("Shared input must be a unique exact file in its test rule.", "affected.rule-conflict");
                else if (!MappedFileExists(root, file)) missingSources.Add((file, index + 1));
            }
        }
        if (BusinessIds.Except(map.Rules.SelectMany(r => r.Sets)).Any()) Errors.Add(new("affected.rule", "Missing business set registration."));
        if (!GameRegressionSets.MatchesRepository(BusinessIds.Append("Smoke"), map.TestProjects.Values, publicSuites))
            Errors.Add(new("affected.business-set", "Business set has a missing or ambiguous public Game suite or invalid related check."));
    }

    private static bool MappedFileExists(string root, string path)
    {
        if (!File.Exists(Path.Combine(root, path))) return false;
        if (!OperatingSystem.IsWindows()) return true;
        // A valid Windows lookup alone does not prove that the ordinal Git path is spelled correctly.
        var parent = root;
        foreach (var segment in path.Split('/'))
        {
            if (!Directory.EnumerateFileSystemEntries(parent, segment).Any(p => Path.GetFileName(p) == segment)) return false;
            parent = Path.Combine(parent, segment);
        }
        return true;
    }

    internal void CheckMissingSources(GitComparison? comparison)
    {
        foreach (var (path, rule) in missingSources)
            if (comparison?.RemovedPaths.Contains(path, StringComparer.Ordinal) != true)
                Errors.Add(new("affected.source-reference", $"Rule #{rule}: missing mapped input {SourceId(path)}."));
    }

    private static string ProjectDirectory(string project) => project[..(project.LastIndexOf('/') + 1)];

    // Intersect globs even when there is no current file witnessing the overlap. ** consumes whole segments;
    // within one segment * consumes characters. Memoize positions instead of enumerating example paths.
    private static bool Overlap(string left, string right)
    {
        if (left.IndexOfAny(['*', '?']) < 0 && right.IndexOfAny(['*', '?']) < 0) return left == right;
        return Intersects(left.Split('/'), right.Split('/'), "**", (a, b) =>
            Intersects(a.ToCharArray(), b.ToCharArray(), '*', (x, y) => x == '?' || y == '?' || x == y));
    }

    private static bool Intersects<T>(T[] left, T[] right, T star, Func<T, T, bool> match) where T : IEquatable<T>
    {
        var seen = new HashSet<(int, int)>();
        bool Visit(int i, int j)
        {
            if (!seen.Add((i, j))) return false;
            if (i == left.Length && j == right.Length) return true;
            var a = i < left.Length && left[i].Equals(star);
            var b = j < right.Length && right[j].Equals(star);
            if (a && Visit(i + 1, j) || b && Visit(i, j + 1)) return true;
            if (i == left.Length || j == right.Length) return false;
            if (a || b) return Visit(a ? i : i + 1, b ? j : j + 1);
            return match(left[i], right[j]) && Visit(i + 1, j + 1);
        }
        return Visit(0, 0);
    }

    private AffectedRuleConfig[] Matches(string file) => patterns.Where(p => p.Pattern.IsMatch(file))
        .Select(p => p.Rule).Distinct().OrderBy(r => r.Name, StringComparer.Ordinal).ToArray();

    public void CheckLinkedInput(string file, string project)
    {
        var matches = Matches(file);
        if (project == GameProject && !gameFiles.ContainsKey(file) || !matches.Any(r => r.Action == "full") ||
            map.TestProjects.TryGetValue(project, out var target) && !matches.Any(r => r.Targets?.Contains(target) == true))
            Errors.Add(new("affected.linked-input", $"Linked source {SourceId(file)} lacks full-risk or consuming target registration."));
    }

    public AffectedSelectionResult Select(IReadOnlyList<string> files, GitComparison? git, bool forceAll)
    {
        var changed = Sorted(files);
        return Combine(map.Version, changed, changed.Select(Decide).ToArray(), git, forceAll) with
        {
            PublicSuiteCategories = publicSuites,
        };
    }

    private const string ExplicitFull = "Explicit full verification requested.";
    private const string Unmatched = "Unmatched path: unknown production or shared input.";

    // Replay checks consistency of the recorded inputs. It must not load today's map or authorize a real run.
    internal static AffectedSelectionResult ReplayV2(AffectedSelectionResult recorded, bool forceAll)
    {
        var files = recorded.ChangedFiles;
        var decisions = recorded.FileDecisions;
        if (recorded.MapVersion != 2 || recorded.Git is not { } git || files == null || decisions == null ||
            recorded.MandatoryReasons == null || files.Count != decisions.Count || !files.SequenceEqual(Sorted(files)) ||
            git.RemovedPaths == null || !git.RemovedPaths.SequenceEqual(Sorted(git.RemovedPaths)) ||
            git.RemovedPaths.Except(files).Any() || git.TrustFailures == null || git.TrustFailures.Any(string.IsNullOrWhiteSpace) ||
            !git.TrustFailures.SequenceEqual(Sorted(git.TrustFailures)))
            throw new InvalidDataException("Invalid affected comparison evidence.");

        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var decision = decisions[i];
            if (string.IsNullOrEmpty(file) || file.Split('/').Any(part => part is "" or "." or "..") ||
                decision == null || decision.File != file || !ValidDecision(decision))
                throw new InvalidDataException("Invalid affected file decision.");
        }
        return Combine(recorded.MapVersion, files, decisions, git, forceAll || recorded.MandatoryReasons.Contains(ExplicitFull));
    }

    private static bool IsAllowedDocumentationGlob(string path) =>
        path == "*.md" ||
        (path.StartsWith("docs/", StringComparison.Ordinal) && path.EndsWith(".md", StringComparison.Ordinal)) ||
        (path.StartsWith(".agents/", StringComparison.Ordinal) && path.EndsWith(".md", StringComparison.Ordinal)) ||
        path == "tools/Pal.BattleSolver.Cli/README.md";

    private static bool ValidDecision(AffectedFileDecision d)
    {
        if (d.Rules == null || d.Modules == null || d.Sets == null || d.Targets == null ||
            !d.Rules.SequenceEqual(Sorted(d.Rules)) || d.Rules.Any(r => r == null || !Identifier.IsMatch(r)) ||
            !d.Modules.SequenceEqual(Sorted(d.Modules)) || d.Modules.Except(BusinessIds).Any() ||
            !d.Sets.SequenceEqual(Sorted(d.Sets)) || d.Sets.Except(d.Modules).Any() ||
            !d.Targets.SequenceEqual(Sorted(d.Targets)) || d.Targets.Any(t => !FullTargets.Contains(t) &&
                (t == null || !t.StartsWith("game:", StringComparison.Ordinal) || !Identifier.IsMatch(t[5..]) ||
                 t is "game:RealAssets" or "game:E2E"))) return false;
        var targeted = d.Targets.Count != 0 || d.Sets.Length != 0;
        if (d.Rules.Count == 0)
            return d.Action == "full" && d.Reason == Unmatched && !targeted && d.Modules.Length == 0 &&
                !(d.File.StartsWith("tests/", StringComparison.Ordinal) && d.File.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
        return d.Action switch
        {
            "full" => d.Reason == FullReason(d.Rules, false) || d.Reason == FullReason(d.Rules, true),
            "targeted" => targeted && d.Reason == "Mapped impact and reverse dependencies.",
            "none" => !targeted && d.Modules.Length == 0 && d.Reason == "Documentation only." &&
                d.File.EndsWith(".md", StringComparison.Ordinal) && (!d.File.Contains('/') ||
                    d.File.StartsWith("docs/", StringComparison.Ordinal) ||
                    d.File.StartsWith(".agents/", StringComparison.Ordinal) ||
                    d.File == "tools/Pal.BattleSolver.Cli/README.md"),
            _ => false,
        };
    }

    private static AffectedSelectionResult Combine(int mapVersion, IReadOnlyList<string> changed,
        IReadOnlyList<AffectedFileDecision> decisions, GitComparison? git, bool forceAll)
    {
        var reasons = new SortedSet<string>(StringComparer.Ordinal);
        if (git == null) reasons.Add("Git comparison provenance unavailable.");
        else reasons.UnionWith(git.TrustFailures);
        foreach (var decision in decisions.Where(d => d.Action == "full")) reasons.Add(decision.Reason);
        var modules = Sorted(decisions.SelectMany(d => d.Modules));
        var sets = Sorted(decisions.SelectMany(d => d.Sets));
        var targets = Sorted(decisions.SelectMany(d => d.Targets));
        var requiresEngine = sets.Any(GameRegressionSets.HasGameClasses) ||
            targets.Any(t => t is "gas-godot" or "prepare" ||
                (t.StartsWith("game:", StringComparison.Ordinal) && t != "game:Smoke"));
        var level = reasons.Count != 0 ? "L3" :
            requiresEngine ? "L2" :
            targets.Length != 0 || sets.Length != 0 ? "L1" : "L0";
        if (level == "L2")
        {
            targets = Sorted(targets.Append("game:Smoke"));
            sets = Sorted(sets.Append("Smoke"));
        }
        if (forceAll) reasons.Add(ExplicitFull);
        // Only a trusted admission policy may reduce this list. Neither the map nor CLI grants admission.
        if (modules.Length != 0) reasons.Add("Not admitted: " + string.Join(", ", modules) + ".");
        else if (level is "L1" or "L2") reasons.Add("No admitted business scope for these tests.");
        var full = reasons.Count != 0;
        return new AffectedSelectionResult(mapVersion, full ? "full" : "no-op",
            full ? string.Join(' ', reasons) : changed.Count == 0 ? "No changed files detected." : "Only documentation changed; preflight still required.",
            changed, decisions, decisions.Where(d => d.Rules.Count == 0).Select(d => d.File).ToArray(), full ? FullTargets : [])
        {
            Git = git, CandidateLevel = level, CandidateTargets = level == "L3" ? FullTargets : targets,
            Modules = modules, RequiredSets = sets, MandatoryReasons = [.. reasons], UnadmittedModules = modules,
        };
    }

    private static string FullReason(IReadOnlyList<string> names, bool shared) => shared
        ? $"Shared test infrastructure ({string.Join(", ", names)}) requires full verification."
        : $"Mandatory full verification ({string.Join(", ", names)}).";

    private AffectedFileDecision Decide(string file)
    {
        var rules = Matches(file);
        if (rules.Length == 0)
        {
            if (file.StartsWith("tests/", StringComparison.Ordinal) && file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                throw Unowned(file);
            return new(file, [], "full", [], Unmatched);
        }
        var targets = new SortedSet<string>(StringComparer.Ordinal);
        var shared = rules.Any(r => r.SharedInputs.Contains(file));
        var full = shared || rules.Any(r => r.Action == "full");
        foreach (var rule in rules)
        {
            if (rule.Project != null)
            {
                // The Game planner expands the validated business sets, not synthetic TestCategory values.
                targets.UnionWith(projectTargets[rule.Project].Where(target => target != "game:*"));
            }
            foreach (var target in rule.Targets ?? [])
            {
                if (rule.NarrowGameTestCategory && target == "game:*")
                {
                    if (!gameFiles.TryGetValue(file, out var categories) || categories.Length == 0)
                    {
                        full = true; // Deleted test, local-only suite or shared helper.
                        targets.Add(target);
                    }
                    else targets.UnionWith(categories.Select(c => "game:" + c));
                }
                else targets.Add(target);
            }
        }
        var sets = Sorted(rules.SelectMany(r => r.Sets));
        var targeted = targets.Count != 0 || sets.Length != 0;
        if (!full && !targeted && rules.Any(r => r.Action != "none"))
            throw new AffectedAnalysisException("affected.rule", "Affected rule reaches no test target.");
        var names = rules.Select(r => r.Name).ToArray();
        return new AffectedFileDecision(file, names, full ? "full" : targeted ? "targeted" : "none", [.. targets],
            full ? FullReason(names, shared) : targeted ? "Mapped impact and reverse dependencies." : "Documentation only.")
        {
            Modules = Sorted(rules.SelectMany(r => r.Modules)), Sets = sets,
        };
    }

    private static string[] Sorted(IEnumerable<string> items) => items.Distinct().Order(StringComparer.Ordinal).ToArray();
}
