using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Pal.Build.Arch;

public sealed class ProjectGuardrailException : Exception
{
    public ProjectGuardrailException(string code, string message)
        : base($"[guardrail:{code}] {message}")
    {
        Code = code;
    }

    public string Code { get; }
}

public static class ProjectGuardrailChecker
{
    private const string AnalyzerProjectRelPath = "tools/Pal.Analyzers/Pal.Analyzers.csproj";
    private const string BannedApiPackageId = "Microsoft.CodeAnalysis.BannedApiAnalyzers";
    private const string PureDotNetSymbolsFile = "BannedSymbols.PureDotNet.txt";
    private const string TableDataSymbolsFile = "BannedSymbols.TableData.txt";
    private const string CliSymbolsFile = "BannedSymbols.Cli.txt";
    private const string GameSymbolsFile = "BannedSymbols.Game.txt";

    private static readonly Regex VersionRegex = new(@"^\d[\w.+-]*$", RegexOptions.Compiled);
    private static readonly Regex EditorConfigDiagnosticSeverityRegex = new(
        @"^dotnet_diagnostic\.([A-Za-z0-9_]+)\.severity$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex EditorConfigAnalyzerCategorySeverityRegex = new(
        @"^dotnet_analyzer_diagnostic(?:\.category-[A-Za-z0-9_]+)?\.severity$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly string[] RequiredRootErrorDiagnostics =
    [
        "RS0030",
        "RS0031",
        "PAL0001",
        "PAL0002",
        "PAL0003",
        "PAL0015",
        "PAL0017",
    ];

    private static readonly HashSet<string> AllowedPureLibraryPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.CodeAnalysis.BannedApiAnalyzers",
        "Microsoft.Extensions.Logging.Abstractions",
    };

    private static readonly HashSet<string> AllowedPureUnitTestPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.NET.Test.Sdk",
        "xunit",
        "xunit.runner.visualstudio",
        "coverlet.collector",
        "Microsoft.CodeAnalysis.BannedApiAnalyzers",
        "Microsoft.Extensions.Logging.Abstractions",
    };

    private static readonly HashSet<string> AllowedStandaloneGodotSmokeTestPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "gdUnit4.api",
        "gdUnit4.test.adapter",
        "Microsoft.NET.Test.Sdk",
    };

    private readonly record struct PackagePrefixRule(string Prefix, bool AllowBarePrefix = false)
    {
        public bool Matches(string packageId)
            => string.Equals(packageId, Prefix, StringComparison.OrdinalIgnoreCase) ||
               packageId.StartsWith(Prefix + ".", StringComparison.OrdinalIgnoreCase) ||
               (AllowBarePrefix && packageId.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase));
    }

    private readonly record struct EditorConfigEntry(string? Section, string Key, string Value);

    private readonly record struct ProjectReferenceInfo(
        string Include,
        string? ResolvedFullPath,
        bool HasAnalyzerOutputType,
        bool PointsToAnalyzerProject,
        bool HasReferenceOutputAssemblyFalse)
    {
        public bool IsAnalyzerReference => HasAnalyzerOutputType || PointsToAnalyzerProject;

        public bool IsValidAnalyzerMount => PointsToAnalyzerProject && HasAnalyzerOutputType && HasReferenceOutputAssemblyFalse;
    }

    private static readonly PackagePrefixRule[] ForbiddenCliPackageRules =
    [
        new("Godot", AllowBarePrefix: true),
        new("gdUnit4"),
        new("Microsoft.NET.Test.Sdk"),
        new("xunit"),
        new("NUnit", AllowBarePrefix: true),
        new("MSTest"),
        new("coverlet"),
        new("TUnit"),
    ];

    private static readonly PackagePrefixRule[] ForbiddenGameProductionPackageRules =
    [
        new("gdUnit4"),
        new("Microsoft.NET.Test.Sdk"),
        new("xunit"),
        new("NUnit", AllowBarePrefix: true),
        new("MSTest"),
        new("coverlet"),
        new("TUnit"),
    ];

    private static readonly HashSet<string> ForbiddenBuildElements = new(StringComparer.Ordinal)
    {
        "Import",
        "ImportGroup",
        "Sdk",
        "UsingTask",
        "Exec",
        "PreBuildEvent",
        "PostBuildEvent",
        "Choose",
        "When",
        "Otherwise",
        "GlobalAnalyzerConfigFiles",
        "EditorConfigFiles",
    };

    private static readonly HashSet<string> ForbiddenImplicitImportFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Directory.Build.props",
        "Directory.Build.targets",
        "Directory.Packages.props",
    };

    private static readonly string[] ApprovedPureSharedFixtureDirs =
    [
        "tests/Fixtures",
        "tests/Pal.Extract.Tests/Fixtures",
    ];

    private static readonly string[] GovernedRootSubdirectories =
    [
        "addons",
        "src",
        "tools",
        "tests",
    ];

    private static readonly HashSet<string> PrunedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        "bin",
        "obj",
        ".godot",
        ".packages",
        ".artifacts",
        "Assets",
        "T3Real",
        "node_modules",
        "TestResults",
    };

    private enum ProjectTier
    {
        PureLibrary,
        PureUnitTest,
        StandaloneLibraryCore,
        StandaloneLibraryUnitTest,
        StandaloneLibraryGodotSmokeTest,
        TableDataLibrary,
        TableDataUnitTest,
        ConsumerCoreLibrary,
        ConsumerCoreUnitTest,
        CliProduction,
        GameProduction,
        NonPureTest,
    }

    private sealed record GovernedProjectSpec(
        string RelativePath,
        ProjectTier Tier,
        string? ExpectedBannedSymbolsFile,
        string[] ExpectedRuntimeProjectRefs,
        bool IsGodotSdk = false,
        bool IsTestProject = false,
        bool AllowsCliStagingTarget = false,
        bool AllowsStandaloneAddonMirrorTarget = false,
        bool AllowsConditionalRuntimeRefs = false,
        bool AllowsOptionalStandaloneCoreRefs = false);

    private static readonly GovernedProjectSpec[] GovernedProjects =
    [
        // 2 pure .NET production libraries
        new("src/Pal.Core/Pal.Core.csproj", ProjectTier.PureLibrary, PureDotNetSymbolsFile, []),
        new("src/Pal.BattleSolver/Pal.BattleSolver.csproj", ProjectTier.PureLibrary, PureDotNetSymbolsFile, ["src/Pal.Core/Pal.Core.csproj"]),

        // 2 standalone gameplay subsystem libraries (ADR-0023)
        new("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", ProjectTier.StandaloneLibraryCore, PureDotNetSymbolsFile, []),
        new("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", ProjectTier.StandaloneLibraryCore, PureDotNetSymbolsFile, []),

        // 1 table-driven config library (ADR-0023 TableData tier):
        // ExpectedRuntimeProjectRefs lists mandatory refs (none); optional one-way references to any registered
        // StandaloneLibraryCore (currently Pal.Gameplay.GAS) are permitted via AllowsOptionalStandaloneCoreRefs.
        new("src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj", ProjectTier.TableDataLibrary, TableDataSymbolsFile, [], AllowsOptionalStandaloneCoreRefs: true),

        // 1 Release 2.0 consumer-project pure .NET core library:
        // Only one-way references to registered StandaloneLibraryCore & TableDataLibrary (GAS, Inventory, TableData) are permitted;
        // Release 1.0 business projects (Pal.Core, Pal.Game, Pal.BattleSolver, Pal.Extract) and GodotSharp are forbidden.
        new("src/Pal.Rpg/Pal.Rpg.csproj", ProjectTier.ConsumerCoreLibrary, PureDotNetSymbolsFile, []),

        // 3 pure .NET unit test projects
        new("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", ProjectTier.PureUnitTest, PureDotNetSymbolsFile, ["src/Pal.Core/Pal.Core.csproj"], IsTestProject: true),
        new("tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj", ProjectTier.PureUnitTest, PureDotNetSymbolsFile, ["tools/Pal.Extract/Pal.Extract.csproj"], IsTestProject: true),
        new("tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj", ProjectTier.PureUnitTest, PureDotNetSymbolsFile, ["src/Pal.BattleSolver/Pal.BattleSolver.csproj"], IsTestProject: true),

        // 2 standalone gameplay subsystem unit test projects (ADR-0023)
        new("tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj", ProjectTier.StandaloneLibraryUnitTest, PureDotNetSymbolsFile, ["src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj"], IsTestProject: true),
        new("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj", ProjectTier.StandaloneLibraryUnitTest, PureDotNetSymbolsFile, ["src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj"], IsTestProject: true),

        // 1 standalone gameplay subsystem Godot smoke test project (ADR-0027)
        new("tests/Pal.Gameplay.GAS.GodotTests/Pal.Gameplay.GAS.GodotTests.csproj", ProjectTier.StandaloneLibraryGodotSmokeTest, null, ["src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj"], IsGodotSdk: true, IsTestProject: true, AllowsStandaloneAddonMirrorTarget: true),

        // 1 table-driven config unit test project (ADR-0023 TableData tier)
        new("tests/Pal.Gameplay.TableData.UnitTests/Pal.Gameplay.TableData.UnitTests.csproj", ProjectTier.TableDataUnitTest, TableDataSymbolsFile, ["src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj"], IsTestProject: true),

        // 1 Release 2.0 consumer-project pure .NET unit test project
        new("tests/Pal.Rpg.Tests/Pal.Rpg.Tests.csproj", ProjectTier.ConsumerCoreUnitTest, PureDotNetSymbolsFile, ["src/Pal.Rpg/Pal.Rpg.csproj"], IsTestProject: true),

        // 3 production CLI projects
        new("tools/Pal.Extract/Pal.Extract.csproj", ProjectTier.CliProduction, CliSymbolsFile, ["src/Pal.Core/Pal.Core.csproj"]),
        new("tools/Pal.Build/Pal.Build.csproj", ProjectTier.CliProduction, CliSymbolsFile, ["tools/Pal.Extract/Pal.Extract.csproj"]),
        new("tools/Pal.BattleSolver.Cli/Pal.BattleSolver.Cli.csproj", ProjectTier.CliProduction, CliSymbolsFile, ["src/Pal.BattleSolver/Pal.BattleSolver.csproj"]),

        // 1 game production project
        new("src/Pal.Game/Pal.Game.csproj", ProjectTier.GameProduction, GameSymbolsFile, ["src/Pal.Core/Pal.Core.csproj"], IsGodotSdk: true, AllowsConditionalRuntimeRefs: true),

        // 5 non-pure test projects (integration / build / prepare / game)
        new("tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj", ProjectTier.NonPureTest, null, [], IsTestProject: true, AllowsCliStagingTarget: true),
        new("tests/Pal.BattleSolver.IntegrationTests/Pal.BattleSolver.IntegrationTests.csproj", ProjectTier.NonPureTest, null, [], IsTestProject: true, AllowsCliStagingTarget: true),
        new("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", ProjectTier.NonPureTest, null, [], IsTestProject: true, AllowsCliStagingTarget: true),
        new("tests/Pal.Prepare.Tests/Pal.Prepare.Tests.csproj", ProjectTier.NonPureTest, null, [], IsTestProject: true, AllowsCliStagingTarget: true),
        new("tests/Pal.Game.Tests/Pal.Game.Tests.csproj", ProjectTier.NonPureTest, null, [], IsGodotSdk: true, IsTestProject: true),
    ];

    public static void Verify(string repositoryRoot, TextWriter? output = null)
    {
        var writer = output ?? TextWriter.Null;
        if (string.IsNullOrWhiteSpace(repositoryRoot) || !Directory.Exists(repositoryRoot))
        {
            throw new ProjectGuardrailException("project-missing", $"Repository root not found: {repositoryRoot}");
        }

        var root = Path.GetFullPath(repositoryRoot);
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var analyzerProjectFull = Path.GetFullPath(Path.Combine(root, AnalyzerProjectRelPath.Replace('/', Path.DirectorySeparatorChar)));

        if (!File.Exists(analyzerProjectFull))
        {
            throw new ProjectGuardrailException("project-missing", $"Missing analyzer project: {AnalyzerProjectRelPath}");
        }

        ValidateRepositoryWideFiles(root, pathComparer);

        foreach (var spec in GovernedProjects)
        {
            ValidateStandaloneLibrarySpecInvariants(spec);

            var projectPath = Path.GetFullPath(Path.Combine(root, spec.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!File.Exists(projectPath))
            {
                throw new ProjectGuardrailException("project-missing", $"Missing governed project: {spec.RelativePath}");
            }

            var xml = LoadProjectXml(spec.RelativePath, projectPath);
            ValidateProjectSdk(spec, xml);
            ValidateBuildSideEffectsAndConditions(spec, projectPath, xml, analyzerProjectFull, pathComparer);
            ValidateAnalyzerSuppression(spec, xml);
            ValidateTestProjectIdentity(spec, xml);
            ValidateAnalyzerAndBannedSymbolsWiring(root, spec, projectPath, xml, analyzerProjectFull, pathComparer);
            ValidateProjectReferences(root, spec, projectPath, xml, analyzerProjectFull, pathComparer);
            ValidatePackagePolicy(spec, xml);
            ValidateAssemblyAttributes(spec, xml);
            ValidatePureUnitCompileLinks(root, spec, projectPath, xml);
            if (spec.IsTestProject)
            {
                ValidateCiTestDeclarations(root, Path.GetDirectoryName(projectPath)!, spec.IsGodotSdk);
            }
        }

        var analyzersTestsDir = Path.GetFullPath(Path.Combine(root, "tests", "Pal.Analyzers.Tests"));
        if (Directory.Exists(analyzersTestsDir))
        {
            ValidateCiTestDeclarations(root, analyzersTestsDir, isGdUnit: false);
        }

        writer.WriteLine($"PASS project-guardrails: {GovernedProjects.Length} governed projects verified.");
    }

    private static readonly Regex ForbiddenXunitDynamicAttrRegex = new(
        @"(?:\[|,)\s*(?:global::)?(?:Xunit\.)?(MemberData|ClassData)(?:Attribute)?\b",
        RegexOptions.Compiled | RegexOptions.NonBacktracking);

    private static readonly Regex ForbiddenGdUnitDynamicAttrRegex = new(
        @"(?:\[|,)\s*(?:global::)?(?:GdUnit4\.)?(DataPoint)(?:Attribute)?\b",
        RegexOptions.Compiled | RegexOptions.NonBacktracking);

    private static void ValidateCiTestDeclarations(string root, string projectDir, bool isGdUnit)
    {
        if (!Directory.Exists(projectDir)) return;
        var pattern = isGdUnit ? ForbiddenGdUnitDynamicAttrRegex : ForbiddenXunitDynamicAttrRegex;
        var stack = new Stack<string>();
        stack.Push(projectDir);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (entry is DirectoryInfo)
                {
                    if (PrunedDirectoryNames.Contains(entry.Name) ||
                        string.Equals(entry.Name, "gdunit4_testadapter_v5", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(entry.Name, "addons", StringComparison.OrdinalIgnoreCase))
                        continue;
                    stack.Push(entry.FullName);
                    continue;
                }
                if (!entry.Name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue;
                var stripped = StripCommentsAndStrings(File.ReadAllText(entry.FullName, Encoding.UTF8));
                var match = pattern.Match(stripped);
                if (match.Success)
                {
                    var relPath = Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
                    var attr = match.Groups[1].Value;
                    var replacement = isGdUnit ? "[TestCase]" : "[InlineData] or explicit [Fact]";
                    throw new ProjectGuardrailException(
                        "ci-test-declaration",
                        $"{relPath} uses forbidden dynamic test attribute [{attr}]. Replace with {replacement} so ci-gate static row declaration (CiDeclaredRows) does not fail with MissingCollectionProof.");
                }
            }
        }
    }

    private static string StripCommentsAndStrings(string source)
    {
        var sb = new StringBuilder(source.Length);
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            var next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (c == '/' && next == '/')
            {
                i += 2;
                while (i < source.Length && source[i] is not ('\r' or '\n')) i++;
                sb.Append(' ');
                continue;
            }
            if (c == '/' && next == '*')
            {
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? source.Length : end + 2;
                sb.Append(' ');
                continue;
            }
            if (c == '"' && next == '"' && i + 2 < source.Length && source[i + 2] == '"')
            {
                var start = i;
                while (i < source.Length && source[i] == '"') i++;
                var quotes = source[start..i];
                var end = source.IndexOf(quotes, i, StringComparison.Ordinal);
                i = end < 0 ? source.Length : end + quotes.Length;
                sb.Append(' ');
                continue;
            }
            if (c == '@' && next == '"' || (c == '$' && next == '@' && i + 2 < source.Length && source[i + 2] == '"') ||
                (c == '@' && next == '$' && i + 2 < source.Length && source[i + 2] == '"'))
            {
                i += (c == '@' && next == '"') ? 2 : 3;
                while (i < source.Length)
                {
                    if (source[i] == '"')
                    {
                        if (i + 1 < source.Length && source[i + 1] == '"') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                sb.Append(' ');
                continue;
            }
            if (c is '"' or '\'')
            {
                var quote = c;
                i++;
                while (i < source.Length)
                {
                    if (source[i] == '\\') { i += 2; continue; }
                    if (source[i] == quote) { i++; break; }
                    i++;
                }
                sb.Append(' ');
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static XmlDocument LoadProjectXml(string relPath, string fullPath)
    {
        var xml = new XmlDocument();
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit };
            using var reader = XmlReader.Create(fullPath, settings);
            xml.Load(reader);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            throw new ProjectGuardrailException("project-read", $"Cannot read project {relPath}: {ex.Message}");
        }

        return xml;
    }

    private static void ValidateProjectSdk(GovernedProjectSpec spec, XmlDocument xml)
    {
        var docElem = xml.DocumentElement;
        if (docElem is null ||
            !string.Equals(docElem.Name, "Project", StringComparison.Ordinal) ||
            !string.IsNullOrEmpty(docElem.NamespaceURI))
        {
            throw new ProjectGuardrailException("project-sdk", $"{spec.RelativePath} must have a plain <Project> root element");
        }

        var sdk = docElem.GetAttribute("Sdk");
        if (spec.IsGodotSdk)
        {
            if (!sdk.StartsWith("Godot.NET.Sdk/", StringComparison.Ordinal))
            {
                throw new ProjectGuardrailException("project-sdk", $"{spec.RelativePath} must use Godot.NET.Sdk/* (found '{sdk}')");
            }
        }
        else if (!string.Equals(sdk, "Microsoft.NET.Sdk", StringComparison.Ordinal))
        {
            throw new ProjectGuardrailException("project-sdk", $"{spec.RelativePath} must use Microsoft.NET.Sdk (found '{sdk}')");
        }
    }

    private static void ValidateBuildSideEffectsAndConditions(
        GovernedProjectSpec spec,
        string projectPath,
        XmlDocument xml,
        string analyzerProjectFull,
        StringComparer pathComparer)
    {
        var projectDir = Path.GetDirectoryName(projectPath)!;
        var allNodes = xml.SelectNodes("//*");
        if (allNodes is null)
        {
            return;
        }

        foreach (XmlElement node in allNodes)
        {
            if (ForbiddenBuildElements.Contains(node.Name))
            {
                throw new ProjectGuardrailException(
                    "build-side-effect",
                    $"{spec.RelativePath} contains forbidden MSBuild element <{node.Name}>");
            }

            if (string.Equals(node.Name, "Target", StringComparison.Ordinal))
            {
                if (!IsAllowedCliStagingTarget(spec, node) && !IsAllowedStandaloneAddonMirrorTarget(spec, node))
                {
                    throw new ProjectGuardrailException(
                        "build-side-effect",
                        $"{spec.RelativePath} contains forbidden custom <Target Name=\"{node.GetAttribute("Name")}\">");
                }
            }

            if (string.Equals(node.Name, "Copy", StringComparison.Ordinal))
            {
                if (node.ParentNode is not XmlElement parentEl ||
                    !string.Equals(parentEl.Name, "Target", StringComparison.Ordinal) ||
                    (!IsAllowedCliStagingTarget(spec, parentEl) && !IsAllowedStandaloneAddonMirrorTarget(spec, parentEl)))
                {
                    throw new ProjectGuardrailException(
                        "build-side-effect",
                        $"{spec.RelativePath} contains forbidden <Copy> task outside an approved target");
                }
            }

            if (node.Name is "RemoveDir" or "MakeDir")
            {
                if (node.ParentNode is not XmlElement parentEl ||
                    !string.Equals(parentEl.Name, "Target", StringComparison.Ordinal) ||
                    !IsAllowedStandaloneAddonMirrorTarget(spec, parentEl))
                {
                    throw new ProjectGuardrailException(
                        "build-side-effect",
                        $"{spec.RelativePath} contains forbidden <{node.Name}> task outside an approved standalone addon mirror target");
                }
            }

            if (node.HasAttribute("Condition"))
            {
                var isAllowedConditionalRuntimeRef = spec.AllowsConditionalRuntimeRefs &&
                    string.Equals(node.Name, "ProjectReference", StringComparison.Ordinal) &&
                    !ClassifyProjectReference(node, projectDir, analyzerProjectFull, pathComparer).IsAnalyzerReference;
                var isAllowedGameConditionalCompile = spec.Tier == ProjectTier.GameProduction &&
                    string.Equals(node.Name, "Compile", StringComparison.Ordinal);

                if (!isAllowedConditionalRuntimeRef && !isAllowedGameConditionalCompile)
                {
                    throw new ProjectGuardrailException(
                        "build-side-effect",
                        $"{spec.RelativePath} contains forbidden Condition attribute on <{node.Name}>");
                }
            }
        }
    }

    private static bool IsAllowedCliStagingTarget(GovernedProjectSpec spec, XmlElement target)
    {
        if (!spec.AllowsCliStagingTarget)
        {
            return false;
        }

        var name = target.GetAttribute("Name");
        var afterTargets = target.GetAttribute("AfterTargets");
        var beforeTargets = target.GetAttribute("BeforeTargets");
        if (!name.StartsWith("CopyCliFor", StringComparison.Ordinal) ||
            !string.Equals(afterTargets, "Build", StringComparison.Ordinal) ||
            !string.IsNullOrEmpty(beforeTargets) ||
            target.HasAttribute("Condition"))
        {
            return false;
        }

        foreach (XmlNode child in target.ChildNodes)
        {
            if (child is not XmlElement childEl)
            {
                continue;
            }

            if (childEl.Name is not ("ItemGroup" or "Copy"))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAllowedStandaloneAddonMirrorTarget(GovernedProjectSpec spec, XmlElement target)
    {
        if (!spec.AllowsStandaloneAddonMirrorTarget)
        {
            return false;
        }

        var name = target.GetAttribute("Name");
        var beforeTargets = target.GetAttribute("BeforeTargets");
        var afterTargets = target.GetAttribute("AfterTargets");
        if (!string.Equals(name, "SyncStandaloneAddonMirror", StringComparison.Ordinal) ||
            !string.Equals(beforeTargets, "BeforeBuild;CoreCompile", StringComparison.Ordinal) ||
            !string.IsNullOrEmpty(afterTargets) ||
            target.HasAttribute("Condition"))
        {
            return false;
        }

        var hasSourceItem = false;
        var hasCopy = false;
        foreach (XmlNode child in target.ChildNodes)
        {
            if (child is not XmlElement childEl)
            {
                continue;
            }

            switch (childEl.Name)
            {
                case "ItemGroup":
                    foreach (XmlNode itemNode in childEl.ChildNodes)
                    {
                        if (itemNode is not XmlElement itemEl)
                        {
                            continue;
                        }

                        if (string.Equals(itemEl.Name, "_StandaloneAddonSourceFiles", StringComparison.Ordinal))
                        {
                            var include = itemEl.GetAttribute("Include").Replace('\\', '/');
                            if (!include.StartsWith("../../addons/", StringComparison.Ordinal) ||
                                include["../../addons/".Length..].Contains("..", StringComparison.Ordinal))
                            {
                                return false;
                            }

                            hasSourceItem = true;
                        }
                        else if (string.Equals(itemEl.Name, "Compile", StringComparison.Ordinal))
                        {
                            var include = itemEl.GetAttribute("Include").Replace('\\', '/');
                            var remove = itemEl.GetAttribute("Remove").Replace('\\', '/');
                            var value = !string.IsNullOrEmpty(include) ? include : remove;
                            if (string.IsNullOrEmpty(value) ||
                                !value.StartsWith("addons/", StringComparison.Ordinal) ||
                                value.Contains("..", StringComparison.Ordinal))
                            {
                                return false;
                            }
                        }
                        else
                        {
                            return false;
                        }
                    }

                    break;

                case "RemoveDir":
                case "MakeDir":
                    var dirs = childEl.GetAttribute("Directories").Replace('\\', '/');
                    if (!dirs.StartsWith("addons/", StringComparison.Ordinal) ||
                        dirs.Contains("..", StringComparison.Ordinal))
                    {
                        return false;
                    }

                    break;

                case "Copy":
                    var sourceFiles = childEl.GetAttribute("SourceFiles");
                    var destFiles = childEl.GetAttribute("DestinationFiles").Replace('\\', '/');
                    if (!string.Equals(sourceFiles, "@(_StandaloneAddonSourceFiles)", StringComparison.Ordinal) ||
                        !destFiles.StartsWith("@(_StandaloneAddonSourceFiles->'addons/", StringComparison.Ordinal) ||
                        destFiles.Contains("..", StringComparison.Ordinal))
                    {
                        return false;
                    }

                    hasCopy = true;
                    break;

                default:
                    return false;
            }
        }

        return hasSourceItem && hasCopy;
    }

    private static ProjectReferenceInfo ClassifyProjectReference(
        XmlElement node,
        string projectDir,
        string analyzerProjectFull,
        StringComparer pathComparer)
    {
        var include = node.GetAttribute("Include");
        string? resolved = !string.IsNullOrEmpty(include) && !HasWildcardOrProperty(include)
            ? Path.GetFullPath(Path.Combine(projectDir, include))
            : null;
        var hasAnalyzerOutputType = string.Equals(node.GetAttribute("OutputItemType"), "Analyzer", StringComparison.Ordinal);
        var pointsToAnalyzerProject = resolved is not null && pathComparer.Equals(resolved, analyzerProjectFull);
        var hasRefOutFalse = string.Equals(node.GetAttribute("ReferenceOutputAssembly"), "false", StringComparison.Ordinal);
        return new ProjectReferenceInfo(include, resolved, hasAnalyzerOutputType, pointsToAnalyzerProject, hasRefOutFalse);
    }

    private static void ValidateAnalyzerSuppression(GovernedProjectSpec spec, XmlDocument xml)
    {
        foreach (var propName in new[] { "RunAnalyzers", "RunAnalyzersDuringBuild" })
        {
            var nodes = xml.SelectNodes($"//{propName}");
            if (nodes is null)
            {
                continue;
            }

            foreach (XmlElement node in nodes)
            {
                var value = node.InnerText.Trim();
                if (!string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ProjectGuardrailException(
                        "analyzer-suppression",
                        $"{spec.RelativePath} must not disable analyzers via <{propName}>{value}</{propName}>");
                }
            }
        }

        var noWarnNodes = xml.SelectNodes("//NoWarn");
        if (noWarnNodes is null)
        {
            return;
        }

        foreach (XmlElement node in noWarnNodes)
        {
            var tokens = node.InnerText.Split([';', ',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var token in tokens)
            {
                if (IsForbiddenNoWarnToken(token))
                {
                    throw new ProjectGuardrailException(
                        "analyzer-suppression",
                        $"{spec.RelativePath} must not suppress guardrail diagnostic '{token}' in <NoWarn>");
                }
            }
        }
    }

    private static bool IsForbiddenNoWarnToken(string token)
    {
        if (string.Equals(token, "RS0030", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(token, "RS0031", StringComparison.OrdinalIgnoreCase) ||
            token.StartsWith("PAL", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (token.IndexOfAny(['$', '@', '%']) >= 0 &&
            !string.Equals(token, "$(NoWarn)", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static void ValidateRepositoryWideFiles(string root, StringComparer pathComparer)
    {
        var rootEditorConfig = Path.GetFullPath(Path.Combine(root, ".editorconfig"));
        if (!File.Exists(rootEditorConfig))
        {
            throw new ProjectGuardrailException("editorconfig", "Missing root .editorconfig");
        }

        ValidateEditorConfig("Root .editorconfig", rootEditorConfig, isRoot: true);

        foreach (var file in EnumerateGovernedRepositoryFiles(root, pathComparer))
        {
            var fileName = Path.GetFileName(file);
            if (ForbiddenImplicitImportFiles.Contains(fileName))
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                throw new ProjectGuardrailException(
                    "implicit-import",
                    $"Implicit MSBuild import file is forbidden: {rel}");
            }

            if (fileName.EndsWith(".globalconfig", StringComparison.OrdinalIgnoreCase))
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                throw new ProjectGuardrailException(
                    "globalconfig",
                    $"Global analyzer config file is forbidden (use root .editorconfig only): {rel}");
            }

            if (string.Equals(fileName, ".editorconfig", StringComparison.OrdinalIgnoreCase) &&
                !pathComparer.Equals(Path.GetFullPath(file), rootEditorConfig))
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                ValidateEditorConfig($"Subdirectory {rel}", file, isRoot: false);
            }
        }
    }

    private static IEnumerable<EditorConfigEntry> EnumerateEditorConfigEntries(string fullPath)
    {
        string? currentSection = null;
        foreach (var rawLine in File.ReadLines(fullPath, Encoding.UTF8))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';')
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                currentSection = line;
                continue;
            }

            var eqIdx = line.IndexOf('=');
            if (eqIdx <= 0)
            {
                continue;
            }

            yield return new EditorConfigEntry(
                currentSection,
                line[..eqIdx].Trim(),
                line[(eqIdx + 1)..].Trim());
        }
    }

    private static void ValidateEditorConfig(string displayPath, string fullPath, bool isRoot)
    {
        var hasRootTrue = false;
        var globalErrorDiagnostics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in EnumerateEditorConfigEntries(fullPath))
        {
            if (entry.Section is null &&
                string.Equals(entry.Key, "root", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.Value, "true", StringComparison.OrdinalIgnoreCase))
            {
                if (isRoot)
                {
                    hasRootTrue = true;
                    continue;
                }

                throw new ProjectGuardrailException(
                    "editorconfig",
                    $"{displayPath} must not set 'root = true' (would bypass root guardrail severities)");
            }

            var diagMatch = EditorConfigDiagnosticSeverityRegex.Match(entry.Key);
            if (diagMatch.Success)
            {
                var id = diagMatch.Groups[1].Value;
                if (IsProtectedDiagnosticId(id))
                {
                    if (!string.Equals(entry.Value, "error", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ProjectGuardrailException(
                            "editorconfig",
                            $"{displayPath} must keep {id} severity at error (found '{entry.Value}' in section '{entry.Section ?? "<top>"}')");
                    }

                    if (isRoot &&
                        (string.Equals(entry.Section, "[*.cs]", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(entry.Section, "[*]", StringComparison.OrdinalIgnoreCase)))
                    {
                        globalErrorDiagnostics.Add(id);
                    }
                }

                continue;
            }

            if (EditorConfigAnalyzerCategorySeverityRegex.IsMatch(entry.Key) &&
                !string.Equals(entry.Value, "error", StringComparison.OrdinalIgnoreCase))
            {
                throw new ProjectGuardrailException(
                    "editorconfig",
                    $"{displayPath} must not downgrade analyzer severity via {entry.Key} = {entry.Value}");
            }
        }

        if (!isRoot)
        {
            return;
        }

        if (!hasRootTrue)
        {
            throw new ProjectGuardrailException("editorconfig", "Root .editorconfig must declare top-level 'root = true'");
        }

        foreach (var requiredId in RequiredRootErrorDiagnostics)
        {
            if (!globalErrorDiagnostics.Contains(requiredId))
            {
                throw new ProjectGuardrailException(
                    "editorconfig",
                    $"Root .editorconfig must explicitly set dotnet_diagnostic.{requiredId}.severity = error in [*.cs]");
            }
        }
    }

    private static bool IsProtectedDiagnosticId(string id)
        => string.Equals(id, "RS0030", StringComparison.OrdinalIgnoreCase) ||
           string.Equals(id, "RS0031", StringComparison.OrdinalIgnoreCase) ||
           id.StartsWith("PAL", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> EnumerateGovernedRepositoryFiles(string root, StringComparer pathComparer)
    {
        var governedRootDirs = new HashSet<string>(pathComparer);
        foreach (var subdir in GovernedRootSubdirectories)
        {
            governedRootDirs.Add(Path.GetFullPath(Path.Combine(root, subdir)));
        }

        foreach (var spec in GovernedProjects)
        {
            var normalized = spec.RelativePath.Replace('\\', '/');
            var slashIdx = normalized.IndexOf('/');
            if (slashIdx > 0)
            {
                governedRootDirs.Add(Path.GetFullPath(Path.Combine(root, normalized[..slashIdx])));
            }
        }

        // 1. Repository root top-level files only (do not descend into unmanaged/ignored root dirs like .worktrees/).
        foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            if (entry is FileInfo)
            {
                yield return entry.FullName;
            }
        }

        // 2. Governed root subdirectories (src, tools, tests, plus any governed project root ancestor), skipping reparse points & pruned dirs.
        var stack = new Stack<string>();
        foreach (var rootDir in governedRootDirs)
        {
            if (!Directory.Exists(rootDir))
            {
                continue;
            }

            var info = new DirectoryInfo(rootDir);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || PrunedDirectoryNames.Contains(info.Name))
            {
                continue;
            }

            stack.Push(info.FullName);
        }

        while (stack.Count > 0)
        {
            var currentDir = stack.Pop();
            foreach (var entry in new DirectoryInfo(currentDir).EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                if (entry is DirectoryInfo)
                {
                    if (PrunedDirectoryNames.Contains(entry.Name))
                    {
                        continue;
                    }

                    var relSubDir = Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
                    if (string.Equals(relSubDir, "reference/sdlpal", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    stack.Push(entry.FullName);
                }
                else
                {
                    yield return entry.FullName;
                }
            }
        }
    }

    private static void ValidateTestProjectIdentity(GovernedProjectSpec spec, XmlDocument xml)
    {
        if (!spec.IsTestProject)
        {
            return;
        }

        var nodes = xml.SelectNodes("/Project/PropertyGroup/IsTestProject");
        if (nodes is null || nodes.Count != 1)
        {
            throw new ProjectGuardrailException("test-project", $"{spec.RelativePath} requires explicit <IsTestProject>true</IsTestProject> exactly once");
        }

        var node = (XmlElement)nodes[0]!;
        if (!string.Equals(node.InnerText.Trim(), "true", StringComparison.OrdinalIgnoreCase) ||
            HasConditionOnSelfOrAncestor(node))
        {
            throw new ProjectGuardrailException("test-project", $"{spec.RelativePath} requires unconditional <IsTestProject>true</IsTestProject>");
        }
    }

    private static void ValidateAnalyzerAndBannedSymbolsWiring(
        string root,
        GovernedProjectSpec spec,
        string projectPath,
        XmlDocument xml,
        string analyzerProjectFull,
        StringComparer pathComparer)
    {
        var projectDir = Path.GetDirectoryName(projectPath)!;

        // 1. Pal.Analyzers exact mount (required on all 14 governed projects)
        var analyzerMountCount = 0;
        var projRefNodes = xml.SelectNodes("/Project/ItemGroup/ProjectReference");
        if (projRefNodes is not null)
        {
            foreach (XmlElement node in projRefNodes)
            {
                var refInfo = ClassifyProjectReference(node, projectDir, analyzerProjectFull, pathComparer);
                if (refInfo.IsAnalyzerReference)
                {
                    if (!refInfo.IsValidAnalyzerMount || HasConditionOnSelfOrAncestor(node))
                    {
                        throw new ProjectGuardrailException(
                            "analyzer-wiring",
                            $"{spec.RelativePath} has malformed or conditional Pal.Analyzers reference: '{refInfo.Include}'");
                    }

                    analyzerMountCount++;
                }
            }
        }

        if (analyzerMountCount != 1)
        {
            throw new ProjectGuardrailException(
                "analyzer-wiring",
                $"{spec.RelativePath} must mount {AnalyzerProjectRelPath} with OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" exactly once (found {analyzerMountCount})");
        }

        // 2. BannedApiAnalyzers package check
        var bannedApiPkgCount = 0;
        var pkgNodes = xml.SelectNodes("/Project/ItemGroup/PackageReference");
        if (pkgNodes is not null)
        {
            foreach (XmlElement node in pkgNodes)
            {
                var include = node.GetAttribute("Include");
                if (!string.Equals(include, BannedApiPackageId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (HasConditionOnSelfOrAncestor(node))
                {
                    throw new ProjectGuardrailException(
                        "analyzer-wiring",
                        $"{spec.RelativePath} must not gate {BannedApiPackageId} with Condition");
                }

                var excludeAssets = GetAttributeOrChildValue(node, "ExcludeAssets");
                if (!string.IsNullOrEmpty(excludeAssets) &&
                    SplitAssetTokens(excludeAssets).Any(t =>
                        string.Equals(t, "analyzers", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(t, "all", StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ProjectGuardrailException(
                        "analyzer-wiring",
                        $"{spec.RelativePath} must not exclude analyzers on {BannedApiPackageId}");
                }

                var includeAssets = GetAttributeOrChildValue(node, "IncludeAssets");
                if (!string.IsNullOrEmpty(includeAssets) &&
                    !SplitAssetTokens(includeAssets).Any(t =>
                        string.Equals(t, "analyzers", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(t, "all", StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ProjectGuardrailException(
                        "analyzer-wiring",
                        $"{spec.RelativePath} IncludeAssets on {BannedApiPackageId} must include analyzers");
                }

                bannedApiPkgCount++;
            }
        }

        var requiresBannedSymbols = spec.ExpectedBannedSymbolsFile is not null;
        if (requiresBannedSymbols && bannedApiPkgCount != 1)
        {
            throw new ProjectGuardrailException(
                "analyzer-wiring",
                $"{spec.RelativePath} must reference {BannedApiPackageId} exactly once (found {bannedApiPkgCount})");
        }

        // 3. BannedSymbols.*.txt AdditionalFiles check
        var expectedSymbolFull = requiresBannedSymbols
            ? Path.GetFullPath(Path.Combine(root, "tools", "Pal.Analyzers", spec.ExpectedBannedSymbolsFile!))
            : null;
        var pureSymbolFull = Path.GetFullPath(Path.Combine(root, "tools", "Pal.Analyzers", PureDotNetSymbolsFile));

        if (expectedSymbolFull is not null && !File.Exists(expectedSymbolFull))
        {
            throw new ProjectGuardrailException(
                "analyzer-wiring",
                $"Missing required banned symbols table: tools/Pal.Analyzers/{spec.ExpectedBannedSymbolsFile}");
        }

        var matchedExpectedCount = 0;
        var additionalNodes = xml.SelectNodes("//AdditionalFiles");
        if (additionalNodes is not null)
        {
            foreach (XmlElement node in additionalNodes)
            {
                var include = node.GetAttribute("Include");
                if (string.IsNullOrEmpty(include) || HasWildcardOrProperty(include))
                {
                    throw new ProjectGuardrailException(
                        "analyzer-wiring",
                        $"{spec.RelativePath} AdditionalFiles requires a literal path without wildcards or property expressions: '{include}'");
                }

                if (HasConditionOnSelfOrAncestor(node))
                {
                    throw new ProjectGuardrailException(
                        "analyzer-wiring",
                        $"{spec.RelativePath} must not gate AdditionalFiles with Condition: '{include}'");
                }

                var resolved = Path.GetFullPath(Path.Combine(projectDir, include));
                var fileName = Path.GetFileName(resolved);
                var isBannedSymbolsFile = fileName.StartsWith("BannedSymbols", StringComparison.OrdinalIgnoreCase) &&
                    fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);

                if (!requiresBannedSymbols)
                {
                    if (pathComparer.Equals(resolved, pureSymbolFull) || isBannedSymbolsFile)
                    {
                        throw new ProjectGuardrailException(
                            "analyzer-wiring",
                            $"{spec.RelativePath} must not mount BannedSymbols table: '{include}'");
                    }

                    continue;
                }

                if (pathComparer.Equals(resolved, expectedSymbolFull!))
                {
                    matchedExpectedCount++;
                }
                else if (isBannedSymbolsFile)
                {
                    throw new ProjectGuardrailException(
                        "analyzer-wiring",
                        $"{spec.RelativePath} mounts unexpected BannedSymbols table '{include}' (expected tools/Pal.Analyzers/{spec.ExpectedBannedSymbolsFile})");
                }
            }
        }

        if (requiresBannedSymbols && matchedExpectedCount != 1)
        {
            throw new ProjectGuardrailException(
                "analyzer-wiring",
                $"{spec.RelativePath} must mount tools/Pal.Analyzers/{spec.ExpectedBannedSymbolsFile} as AdditionalFiles exactly once (found {matchedExpectedCount})");
        }
    }

    private static void ValidateProjectReferences(
        string root,
        GovernedProjectSpec spec,
        string projectPath,
        XmlDocument xml,
        string analyzerProjectFull,
        StringComparer pathComparer)
    {
        var projectDir = Path.GetDirectoryName(projectPath)!;
        var runtimeRefs = new List<string>();
        var nodes = xml.SelectNodes("//ProjectReference");
        if (nodes is not null)
        {
            foreach (XmlElement node in nodes)
            {
                var refInfo = ClassifyProjectReference(node, projectDir, analyzerProjectFull, pathComparer);
                if (refInfo.ResolvedFullPath is null)
                {
                    throw new ProjectGuardrailException(
                        "project-reference",
                        $"{spec.RelativePath} has nonliteral ProjectReference: '{refInfo.Include}'");
                }

                if (refInfo.HasAnalyzerOutputType && refInfo.PointsToAnalyzerProject)
                {
                    continue;
                }

                if (!spec.AllowsConditionalRuntimeRefs && HasConditionOnSelfOrAncestor(node))
                {
                    throw new ProjectGuardrailException(
                        "project-reference",
                        $"{spec.RelativePath} must not gate ProjectReference with Condition: '{refInfo.Include}'");
                }

                runtimeRefs.Add(refInfo.ResolvedFullPath);
            }
        }

        if (spec.Tier == ProjectTier.NonPureTest)
        {
            return;
        }

        if (spec.Tier == ProjectTier.TableDataLibrary && spec.AllowsOptionalStandaloneCoreRefs)
        {
            var allowedStandaloneCoreFullPaths = GovernedProjects
                .Where(p => p.Tier == ProjectTier.StandaloneLibraryCore)
                .Select(p => Path.GetFullPath(Path.Combine(root, p.RelativePath.Replace('/', Path.DirectorySeparatorChar))))
                .ToArray();

            var seen = new HashSet<string>(pathComparer);
            foreach (var resolved in runtimeRefs)
            {
                if (!allowedStandaloneCoreFullPaths.Any(e => pathComparer.Equals(e, resolved)))
                {
                    throw new ProjectGuardrailException(
                        "project-reference",
                        $"{spec.RelativePath} has unauthorized runtime ProjectReference: {Path.GetRelativePath(root, resolved)} (TableData libraries may only reference standalone Pal.Gameplay.* core libraries one-way)");
                }

                if (!seen.Add(resolved))
                {
                    throw new ProjectGuardrailException(
                        "project-reference",
                        $"{spec.RelativePath} has duplicate runtime ProjectReference: {Path.GetRelativePath(root, resolved)}");
                }
            }

            return;
        }

        if (spec.Tier == ProjectTier.ConsumerCoreLibrary)
        {
            var allowedConsumerCoreDepFullPaths = GovernedProjects
                .Where(p => p.Tier is ProjectTier.StandaloneLibraryCore or ProjectTier.TableDataLibrary)
                .Select(p => Path.GetFullPath(Path.Combine(root, p.RelativePath.Replace('/', Path.DirectorySeparatorChar))))
                .ToArray();

            var seen = new HashSet<string>(pathComparer);
            foreach (var resolved in runtimeRefs)
            {
                if (!allowedConsumerCoreDepFullPaths.Any(e => pathComparer.Equals(e, resolved)))
                {
                    throw new ProjectGuardrailException(
                        "project-reference",
                        $"{spec.RelativePath} has unauthorized runtime ProjectReference: {Path.GetRelativePath(root, resolved)} (Release 2.0 consumer core libraries may only reference standalone Pal.Gameplay.* core and TableData libraries one-way)");
                }

                if (!seen.Add(resolved))
                {
                    throw new ProjectGuardrailException(
                        "project-reference",
                        $"{spec.RelativePath} has duplicate runtime ProjectReference: {Path.GetRelativePath(root, resolved)}");
                }
            }

            return;
        }

        var expectedFullPaths = spec.ExpectedRuntimeProjectRefs
            .Select(r => Path.GetFullPath(Path.Combine(root, r.Replace('/', Path.DirectorySeparatorChar))))
            .ToArray();

        foreach (var resolved in runtimeRefs)
        {
            if (!expectedFullPaths.Any(e => pathComparer.Equals(e, resolved)))
            {
                throw new ProjectGuardrailException(
                    "project-reference",
                    $"{spec.RelativePath} has unauthorized runtime ProjectReference: {Path.GetRelativePath(root, resolved)}");
            }
        }

        if (spec.Tier == ProjectTier.GameProduction)
        {
            if (runtimeRefs.Count == 0)
            {
                throw new ProjectGuardrailException(
                    "project-reference",
                    $"{spec.RelativePath} must reference {string.Join(", ", spec.ExpectedRuntimeProjectRefs)}");
            }

            return;
        }

        if (runtimeRefs.Count != expectedFullPaths.Length ||
            expectedFullPaths.Any(e => runtimeRefs.Count(r => pathComparer.Equals(r, e)) != 1))
        {
            var expectedDesc = spec.ExpectedRuntimeProjectRefs.Length == 0
                ? "no runtime project references"
                : string.Join(", ", spec.ExpectedRuntimeProjectRefs);
            throw new ProjectGuardrailException(
                "project-reference",
                $"{spec.RelativePath} must reference exactly [{expectedDesc}] once each (found {runtimeRefs.Count})");
        }
    }

    private static void ValidatePackagePolicy(GovernedProjectSpec spec, XmlDocument xml)
    {
        var nodes = xml.SelectNodes("//PackageReference");
        if (nodes is null)
        {
            return;
        }

        foreach (XmlElement node in nodes)
        {
            var include = node.GetAttribute("Include");
            var version = GetAttributeOrChildValue(node, "Version");
            if (string.IsNullOrEmpty(include) ||
                HasWildcardOrProperty(include) ||
                string.IsNullOrEmpty(version) ||
                !VersionRegex.IsMatch(version))
            {
                throw new ProjectGuardrailException(
                    "package-policy",
                    $"{spec.RelativePath} has nonliteral or invalid PackageReference: Include='{include}' Version='{version}'");
            }

            switch (spec.Tier)
            {
                case ProjectTier.PureLibrary:
                case ProjectTier.StandaloneLibraryCore:
                case ProjectTier.TableDataLibrary:
                case ProjectTier.ConsumerCoreLibrary:
                    if (!AllowedPureLibraryPackages.Contains(include))
                    {
                        throw new ProjectGuardrailException(
                            "package-policy",
                            $"{spec.RelativePath} unapproved pure library package dependency: {include}");
                    }

                    break;

                case ProjectTier.PureUnitTest:
                case ProjectTier.StandaloneLibraryUnitTest:
                case ProjectTier.TableDataUnitTest:
                case ProjectTier.ConsumerCoreUnitTest:
                    if (!AllowedPureUnitTestPackages.Contains(include))
                    {
                        throw new ProjectGuardrailException(
                            "package-policy",
                            $"{spec.RelativePath} unapproved pure unit test package dependency: {include}");
                    }

                    break;

                case ProjectTier.StandaloneLibraryGodotSmokeTest:
                    if (!AllowedStandaloneGodotSmokeTestPackages.Contains(include))
                    {
                        throw new ProjectGuardrailException(
                            "package-policy",
                            $"{spec.RelativePath} unapproved standalone Godot smoke test package dependency: {include}");
                    }

                    break;

                case ProjectTier.CliProduction:
                    if (MatchesAnyForbiddenPackage(include, ForbiddenCliPackageRules))
                    {
                        throw new ProjectGuardrailException(
                            "package-policy",
                            $"{spec.RelativePath} forbidden CLI package dependency: {include}");
                    }

                    break;

                case ProjectTier.GameProduction:
                    if (MatchesAnyForbiddenPackage(include, ForbiddenGameProductionPackageRules))
                    {
                        throw new ProjectGuardrailException(
                            "package-policy",
                            $"{spec.RelativePath} forbidden test package dependency in game production project: {include}");
                    }

                    break;

                case ProjectTier.NonPureTest:
                    break;
            }
        }
    }

    private static void ValidateAssemblyAttributes(GovernedProjectSpec spec, XmlDocument xml)
    {
        var nodes = xml.SelectNodes("//AssemblyAttribute");
        if (nodes is null)
        {
            return;
        }

        foreach (XmlElement node in nodes)
        {
            var include = node.GetAttribute("Include");
            if (!string.Equals(include, "System.Runtime.CompilerServices.InternalsVisibleToAttribute", StringComparison.Ordinal))
            {
                throw new ProjectGuardrailException(
                    "assembly-attribute",
                    $"{spec.RelativePath} unapproved AssemblyAttribute: {include}");
            }

            var param1 = node.SelectSingleNode("_Parameter1")?.InnerText.Trim() ?? string.Empty;
            if (!string.Equals(spec.RelativePath, "src/Pal.Core/Pal.Core.csproj", StringComparison.Ordinal) ||
                !string.Equals(param1, "Pal.Extract", StringComparison.Ordinal))
            {
                throw new ProjectGuardrailException(
                    "assembly-attribute",
                    $"{spec.RelativePath} unauthorized InternalsVisibleTo friend assembly '{param1}' (only src/Pal.Core/Pal.Core.csproj -> Pal.Extract is allowed)");
            }
        }
    }

    private static void ValidateStandaloneLibrarySpecInvariants(GovernedProjectSpec spec)
    {
        if (spec.Tier == ProjectTier.StandaloneLibraryCore)
        {
            if (spec.IsGodotSdk ||
                spec.ExpectedRuntimeProjectRefs.Length != 0 ||
                !string.Equals(spec.ExpectedBannedSymbolsFile, PureDotNetSymbolsFile, StringComparison.Ordinal))
            {
                throw new ProjectGuardrailException(
                    "project-reference",
                    $"{spec.RelativePath} violates ADR-0023 standalone core library invariants (must be non-Godot pure .NET with zero runtime ProjectReferences and PureDotNet banned symbols).");
            }
        }
        else if (spec.Tier == ProjectTier.StandaloneLibraryUnitTest)
        {
            if (spec.IsGodotSdk ||
                !spec.IsTestProject ||
                spec.ExpectedRuntimeProjectRefs.Length != 1 ||
                !spec.ExpectedRuntimeProjectRefs[0].StartsWith("src/Pal.Gameplay.", StringComparison.Ordinal) ||
                !string.Equals(spec.ExpectedBannedSymbolsFile, PureDotNetSymbolsFile, StringComparison.Ordinal))
            {
                throw new ProjectGuardrailException(
                    "project-reference",
                    $"{spec.RelativePath} violates ADR-0023 standalone unit test invariants (must target exactly one src/Pal.Gameplay.* library with PureDotNet banned symbols).");
            }
        }
        else if (spec.Tier == ProjectTier.TableDataLibrary)
        {
            var standaloneCorePaths = GovernedProjects
                .Where(p => p.Tier == ProjectTier.StandaloneLibraryCore)
                .Select(p => p.RelativePath)
                .ToHashSet(StringComparer.Ordinal);
            if (spec.IsGodotSdk ||
                spec.IsTestProject ||
                !spec.AllowsOptionalStandaloneCoreRefs ||
                spec.ExpectedRuntimeProjectRefs.Any(r => !standaloneCorePaths.Contains(r)) ||
                !string.Equals(spec.ExpectedBannedSymbolsFile, TableDataSymbolsFile, StringComparison.Ordinal))
            {
                throw new ProjectGuardrailException(
                    "project-reference",
                    $"{spec.RelativePath} violates ADR-0023 TableData library invariants (must be non-Godot pure .NET with TableData banned symbols and only one-way standalone Pal.Gameplay.* core references).");
            }
        }
        else if (spec.Tier == ProjectTier.TableDataUnitTest)
        {
            if (spec.IsGodotSdk ||
                !spec.IsTestProject ||
                spec.ExpectedRuntimeProjectRefs.Length != 1 ||
                !string.Equals(spec.ExpectedRuntimeProjectRefs[0], "src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj", StringComparison.Ordinal) ||
                !string.Equals(spec.ExpectedBannedSymbolsFile, TableDataSymbolsFile, StringComparison.Ordinal))
            {
                throw new ProjectGuardrailException(
                    "project-reference",
                    $"{spec.RelativePath} violates ADR-0023 TableData unit test invariants (must target Pal.Gameplay.TableData with TableData banned symbols).");
            }
        }
        else if (spec.Tier == ProjectTier.StandaloneLibraryGodotSmokeTest)
        {
            if (!spec.IsGodotSdk ||
                !spec.IsTestProject ||
                !spec.AllowsStandaloneAddonMirrorTarget ||
                spec.ExpectedBannedSymbolsFile is not null ||
                spec.ExpectedRuntimeProjectRefs.Length != 1 ||
                !spec.ExpectedRuntimeProjectRefs[0].StartsWith("src/Pal.Gameplay.", StringComparison.Ordinal))
            {
                throw new ProjectGuardrailException(
                    "project-reference",
                    $"{spec.RelativePath} violates ADR-0027 standalone Godot smoke test invariants (must use Godot.NET.Sdk, IsTestProject, mirror sync target, and reference exactly one src/Pal.Gameplay.* library).");
            }
        }
        else if (spec.Tier == ProjectTier.ConsumerCoreLibrary)
        {
            var allowedConsumerDeps = GovernedProjects
                .Where(p => p.Tier is ProjectTier.StandaloneLibraryCore or ProjectTier.TableDataLibrary)
                .Select(p => p.RelativePath)
                .ToHashSet(StringComparer.Ordinal);
            if (spec.IsGodotSdk ||
                spec.IsTestProject ||
                spec.ExpectedRuntimeProjectRefs.Any(r => !allowedConsumerDeps.Contains(r)) ||
                !string.Equals(spec.ExpectedBannedSymbolsFile, PureDotNetSymbolsFile, StringComparison.Ordinal))
            {
                throw new ProjectGuardrailException(
                    "project-reference",
                    $"{spec.RelativePath} violates Release 2.0 consumer core library invariants (must be non-Godot pure .NET with PureDotNet banned symbols and only one-way references to standalone Pal.Gameplay.* core/TableData libraries).");
            }
        }
        else if (spec.Tier == ProjectTier.ConsumerCoreUnitTest)
        {
            var consumerCorePaths = GovernedProjects
                .Where(p => p.Tier == ProjectTier.ConsumerCoreLibrary)
                .Select(p => p.RelativePath)
                .ToHashSet(StringComparer.Ordinal);
            if (spec.IsGodotSdk ||
                !spec.IsTestProject ||
                spec.ExpectedRuntimeProjectRefs.Length != 1 ||
                !consumerCorePaths.Contains(spec.ExpectedRuntimeProjectRefs[0]) ||
                !string.Equals(spec.ExpectedBannedSymbolsFile, PureDotNetSymbolsFile, StringComparison.Ordinal))
            {
                throw new ProjectGuardrailException(
                    "project-reference",
                    $"{spec.RelativePath} violates Release 2.0 consumer core unit test invariants (must target a registered consumer core library with PureDotNet banned symbols).");
            }
        }
    }

    private static void ValidatePureUnitCompileLinks(string root, GovernedProjectSpec spec, string projectPath, XmlDocument xml)
    {
        if (spec.Tier == ProjectTier.StandaloneLibraryGodotSmokeTest)
        {
            var topLevelCompiles = xml.SelectNodes("/Project/ItemGroup/Compile");
            if (topLevelCompiles is not null && topLevelCompiles.Count > 0)
            {
                throw new ProjectGuardrailException(
                    "compile-boundary",
                    $"{spec.RelativePath} is a standalone library Godot smoke test project and must not link external source files via top-level <Compile>.");
            }

            return;
        }

        if (spec.Tier != ProjectTier.PureUnitTest &&
            spec.Tier != ProjectTier.StandaloneLibraryUnitTest &&
            spec.Tier != ProjectTier.TableDataUnitTest &&
            spec.Tier != ProjectTier.ConsumerCoreUnitTest)
        {
            return;
        }

        var compileNodes = xml.SelectNodes("//Compile");
        if (compileNodes is null || compileNodes.Count == 0)
        {
            return;
        }

        if (spec.Tier is ProjectTier.StandaloneLibraryUnitTest or ProjectTier.TableDataUnitTest or ProjectTier.ConsumerCoreUnitTest)
        {
            throw new ProjectGuardrailException(
                "compile-boundary",
                $"{spec.RelativePath} is a standalone/TableData/consumer-core library unit test project and must not link external source files via <Compile Include>.");
        }

        var projectDir = Path.GetDirectoryName(projectPath)!;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var approvedPrefixes = ApprovedPureSharedFixtureDirs
            .Select(dir => Path.GetFullPath(Path.Combine(root, dir.Replace('/', Path.DirectorySeparatorChar)))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar)
            .ToArray();

        foreach (XmlElement node in compileNodes)
        {
            var include = node.GetAttribute("Include");
            if (string.IsNullOrEmpty(include) || HasWildcardOrProperty(include))
            {
                throw new ProjectGuardrailException(
                    "compile-boundary",
                    $"{spec.RelativePath} explicit <Compile Include> must be a literal path without wildcards or property expressions: '{include}'");
            }

            var resolved = Path.GetFullPath(Path.Combine(projectDir, include));
            var inApprovedDir = approvedPrefixes.Any(prefix => resolved.StartsWith(prefix, comparison));
            if (!inApprovedDir || !resolved.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                throw new ProjectGuardrailException(
                    "compile-boundary",
                    $"{spec.RelativePath} <Compile Include=\"{include}\"> must point to a .cs file inside approved shared pure fixture directories ({string.Join(", ", ApprovedPureSharedFixtureDirs)})");
            }

            if (!File.Exists(resolved))
            {
                throw new ProjectGuardrailException(
                    "compile-boundary",
                    $"{spec.RelativePath} <Compile Include=\"{include}\"> target file does not exist on disk");
            }
        }
    }

    private static bool MatchesAnyForbiddenPackage(string packageId, PackagePrefixRule[] forbiddenRules)
    {
        foreach (var rule in forbiddenRules)
        {
            if (rule.Matches(packageId))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasConditionOnSelfOrAncestor(XmlElement element)
    {
        for (XmlNode? current = element; current is XmlElement el; current = current.ParentNode)
        {
            if (el.HasAttribute("Condition"))
            {
                return true;
            }
        }

        return false;
    }

    private static string GetAttributeOrChildValue(XmlElement element, string name)
    {
        var attr = element.GetAttribute(name);
        if (!string.IsNullOrEmpty(attr))
        {
            return attr.Trim();
        }

        foreach (XmlNode child in element.ChildNodes)
        {
            if (child is XmlElement childEl && string.Equals(childEl.Name, name, StringComparison.Ordinal))
            {
                return childEl.InnerText.Trim();
            }
        }

        return string.Empty;
    }

    private static IEnumerable<string> SplitAssetTokens(string value)
        => value.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool HasWildcardOrProperty(string value)
        => value.IndexOfAny(['$', '@', '%', '*', '?', ';']) >= 0;
}
