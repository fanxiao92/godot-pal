using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Pal.Build.Arch;

public sealed class UnitBoundaryException : Exception
{
    public UnitBoundaryException(string code, string message)
        : base($"[boundary:{code}] {message}")
    {
        Code = code;
    }

    public string Code { get; }
}

public static class UnitBoundaryChecker
{
    private const string BuildProject = "tools/Pal.Build/Pal.Build.csproj";
    private const string ExtractProject = "tools/Pal.Extract/Pal.Extract.csproj";
    private const string GameProject = "src/Pal.Game/Pal.Game.csproj";
    private const string GameTestsProject = "tests/Pal.Game.Tests/Pal.Game.Tests.csproj";
    private const string PrepareTestsProject = "tests/Pal.Prepare.Tests/Pal.Prepare.Tests.csproj";
    private const string AnalyzerProject = "tools/Pal.Analyzers/Pal.Analyzers.csproj";
    private const string CompressionPackage = "ZstdSharp.Port";
    private static readonly string[] DefaultProjects = ["core", "cli-unit", "solver"];

    // Root-level entries are allowlisted: one-off helper scripts accidentally committed at the repository
    // root must fail here instead of riding along in delivery diffs.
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
        "data",
        "docs",
        "reference",
        "src",
        "tests",
        "tools",
    };

    private static readonly Dictionary<string, string> TestIdentities = new(StringComparer.Ordinal)
    {
        ["core"] = "tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj",
        ["cli-unit"] = "tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj",
        ["solver"] = "tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj",
    };

    private static readonly Dictionary<string, string> ProductionProjects = new(StringComparer.Ordinal)
    {
        ["core"] = "src/Pal.Core/Pal.Core.csproj",
        ["cli-unit"] = ExtractProject,
        ["solver"] = "src/Pal.BattleSolver/Pal.BattleSolver.csproj",
    };

    private static readonly HashSet<string> AllowedProperties = new(StringComparer.Ordinal)
    {
        "TargetFramework",
        "ImplicitUsings",
        "Nullable",
        "IsPackable",
        "IsTestProject",
        "OutputType",
    };

    private static readonly HashSet<string> AllowedPurePackages = new(StringComparer.Ordinal)
    {
        "Microsoft.NET.Test.Sdk",
        "xunit",
        "xunit.runner.visualstudio",
        "coverlet.collector",
        "Microsoft.CodeAnalysis.BannedApiAnalyzers",
        "Microsoft.Extensions.Logging.Abstractions",
    };

    // Additional CLI host packages allowed strictly for tools/Pal.Extract/Pal.Extract.csproj (ADR-0018, #711).
    private static readonly HashSet<string> AllowedExtractHostPackages = new(StringComparer.Ordinal)
    {
        "Serilog",
        "Serilog.Extensions.Logging",
        "Serilog.Sinks.Console",
        "Serilog.Sinks.File",
        "Serilog.Settings.Configuration",
        "Microsoft.Extensions.Configuration.Json",
        CompressionPackage,
    };

    // MSBuild properties can redirect implicit imports to arbitrary filenames. Do not evaluate them.
    private static readonly HashSet<string> AllowedGameProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "TargetFramework", "EnableDynamicLoading", "Nullable",
    };

    // An unknown wrapper can itself depend on offline tooling. Review new direct dependencies explicitly.
    private static readonly HashSet<string> AllowedGamePackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "Serilog",
        "Serilog.Extensions.Logging",
        "Serilog.Settings.Configuration",
        "Serilog.Sinks.File",
        "Microsoft.Extensions.Configuration.Json",
        "Microsoft.CodeAnalysis.BannedApiAnalyzers",
    };

    private static readonly HashSet<string> AllowedAssemblyAttributes = new(StringComparer.Ordinal)
    {
        "System.Runtime.CompilerServices.InternalsVisibleToAttribute",
    };

    private static readonly Regex PackageIdRegex = new(@"\A[A-Za-z0-9_.-]+\z", RegexOptions.Compiled);
    private static readonly Regex VersionRegex = new(@"^\d[\w.+-]*$", RegexOptions.Compiled);
    private static readonly Regex BannedSymbolsFileRegex = new(@"^BannedSymbols.*\.txt$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly HashSet<string> UnitOutputDirs = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj" };
    private static readonly Regex LiteralStripRegex = new(
        @"(?s)//[^\r\n]*|/\*.*?\*/|\$*(?<quotes>""{3,}).*?\k<quotes>|\$?@""(?:""""|[^""])*""|\$?""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'",
        RegexOptions.Compiled);
    private static readonly Regex NonNewlineRegex = new(@"[^\r\n]", RegexOptions.Compiled);
    private static readonly Regex FileAttributesAliasRegex = new(
        @"\busing\s+(?:FileAttributes|System)\s*=",
        RegexOptions.Compiled);
    private static readonly Regex AllowedEnumMemberRegex = new(
        @"(?<![.\w]|::)(?<!(?:\.|::)\s+)(?:(?:global\s*::\s*)?System\s*\.\s*IO\s*\.\s*)?FileAttributes\s*\.\s*Directory\b(?!\s*\.)",
        RegexOptions.Compiled);
    private static readonly Regex ForbiddenTokenRegex = new(
        @"\b(?:CliProcess|DirectoryLinkFixture|MkfFixture|CaseSensitiveFileSystemFact(?:Attribute)?|File|Directory|FileInfo|DirectoryInfo|FileStream|FileSystemWatcher|StreamReader|StreamWriter|Process|ProcessStartInfo|Godot|GdUnit4|DllImport|LibraryImport)\b|\bPath\s*\.\s*GetTemp(?:Path|FileName)\s*\(",
        RegexOptions.Compiled);

    public static void Verify(string repositoryRoot, IReadOnlyList<string>? projects = null, TextWriter? output = null)
    {
        try
        {
            VerifyProjects(repositoryRoot, projects ?? DefaultProjects, output ?? TextWriter.Null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new UnitBoundaryException("project-read", "Cannot inspect repository project files.");
        }
    }

    private static void VerifyProjects(string repositoryRoot, IReadOnlyList<string> selected, TextWriter writer)
    {
        if (selected.Count == 0)
        {
            throw new UnitBoundaryException("selection", "Select at least one of core, cli-unit, solver");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in selected)
        {
            if (string.IsNullOrEmpty(name) || !TestIdentities.ContainsKey(name) || !seen.Add(name))
            {
                throw new UnitBoundaryException("selection", "Unknown, empty or duplicate project selection; allowed: core, cli-unit, solver");
            }
        }

        if (string.IsNullOrWhiteSpace(repositoryRoot) ||
            (RepoHygieneChecker.ScanAttributes(repositoryRoot, repositoryRoot) & FileAttributes.Directory) != FileAttributes.Directory)
        {
            throw new UnitBoundaryException("project-missing", "Repository root not found.");
        }

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repositoryRoot));
        CheckRootEntries(root);
        var repositoryProjects = ReadRepositoryProjects(root);

        foreach (var name in selected)
        {
            var projectPath = TestIdentities[name];
            var xml = ValidatePureProject(root, projectPath, repositoryProjects);
            var testIdentityNodes = xml.SelectNodes("/Project/PropertyGroup/IsTestProject");
            if (testIdentityNodes is null || testIdentityNodes.Count != 1 || !string.Equals(testIdentityNodes[0]?.InnerText, "true", StringComparison.OrdinalIgnoreCase))
            {
                throw new UnitBoundaryException("test-project", $"{projectPath} requires explicit IsTestProject=true");
            }

            var expectedProduction = ProductionProjects[name];
            var runtimeRefs = GetRuntimeProjectReferences(xml);
            if (runtimeRefs.Count != 1 || ResolveInclude(root, projectPath, runtimeRefs[0]) != expectedProduction)
            {
                throw new UnitBoundaryException("project-reference", $"{projectPath} must reference exactly {expectedProduction}");
            }

            var productionXml = ValidatePureProject(root, expectedProduction, repositoryProjects);
            var productionRuntimeRefs = GetRuntimeProjectReferences(productionXml);
            foreach (var reference in productionRuntimeRefs)
            {
                if (name == "core" || ResolveInclude(root, expectedProduction, reference) != ProductionProjects["core"])
                {
                    throw new UnitBoundaryException("project-reference", $"{expectedProduction} has an unapproved or nonliteral project reference");
                }
            }

            if (string.Equals(name, "solver", StringComparison.Ordinal))
            {
                if (productionRuntimeRefs.Count != 1)
                {
                    throw new UnitBoundaryException("project-reference", $"{expectedProduction} must reference Pal.Core exactly once");
                }

                const string symbolsPath = "tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt";
                foreach (var (purePath, pureXml) in new[] { (projectPath, xml), (expectedProduction, productionXml) })
                {
                    var tableCount = 0;
                    var additionalNodes = pureXml.SelectNodes("//AdditionalFiles");
                    if (additionalNodes is not null)
                    {
                        foreach (XmlElement node in additionalNodes)
                        {
                            if (string.Equals(ResolveInclude(root, purePath, node), symbolsPath, StringComparison.OrdinalIgnoreCase))
                            {
                                tableCount++;
                            }
                        }
                    }

                    var analyzerCount = 0;
                    var pkgNodes = pureXml.SelectNodes("//PackageReference");
                    if (pkgNodes is not null)
                    {
                        foreach (XmlElement node in pkgNodes)
                        {
                            if (string.Equals(node.GetAttribute("Include"), "Microsoft.CodeAnalysis.BannedApiAnalyzers", StringComparison.Ordinal))
                            {
                                analyzerCount++;
                            }
                        }
                    }

                    if (tableCount != 1 || analyzerCount != 1)
                    {
                        throw new UnitBoundaryException("pure-symbols", $"{purePath} requires the PureDotNet symbol table and BannedApiAnalyzers exactly once");
                    }
                }
            }

            var sourceCount = InspectUnitSources(root, projectPath, xml);
            writer.WriteLine($"PASS unit-boundary: {name} ({sourceCount} sources inspected; explicit production reference checked)");
        }

        if (repositoryProjects.TryGetValue(GameProject, out var game))
        {
            CheckGameProjectBoundary(root, game, writer);
        }

        CheckOfflineOwnership(root, repositoryProjects);
    }

    private static void CheckGameProjectBoundary(string root, XmlDocument xml, TextWriter writer)
    {
        foreach (XmlElement node in xml.SelectNodes("//*")!)
        {
            if (!IsApprovedProperty(GameProject, node))
                throw new UnitBoundaryException("game-package", "Pal.Game has an unapproved build property.");

            string kind = node.LocalName.ToUpperInvariant();
            string include = node.GetAttribute("Include");
            if (kind == "PACKAGEREFERENCE" && HasSingleInclude(node) && AllowedGamePackages.Contains(include)) continue;
            if (kind == "PROJECTREFERENCE")
            {
                var path = ResolveInclude(root, GameProject, node);
                if (path is not null && IsApprovedReference(GameProject, path, node)) continue;
            }

            if (kind is "PACKAGEREFERENCE" or "PROJECTREFERENCE" or "REFERENCE" or "IMPORT")
                throw new UnitBoundaryException("game-package", "Pal.Game has an unapproved or nonliteral dependency.");
        }

        writer.WriteLine("PASS unit-boundary: game-client (declared package and project references checked)");
    }

    // Inspect all groups, including conditional branches and targets, without evaluating MSBuild.
    private static bool IsApprovedProperty(string project, XmlElement node)
    {
        if (node.LocalName.Equals("Output", StringComparison.OrdinalIgnoreCase) &&
            node.Attributes.Cast<XmlAttribute>().Any(a => a.LocalName.Equals("PropertyName", StringComparison.OrdinalIgnoreCase)))
            return false;
        if (node.ParentNode is not XmlElement parent || !parent.LocalName.Equals("PropertyGroup", StringComparison.OrdinalIgnoreCase))
            return true;
        if (HasChildElements(node)) return false;
        var name = node.LocalName;
        if (project == GameProject) return AllowedGameProperties.Contains(name);
        if (AllowedProperties.Contains(name)) return true;
        return project switch
        {
            BuildProject => name is "AssemblyName" or "RootNamespace",
            AnalyzerProject => name is "LangVersion" or "EnforceExtendedAnalyzerRules" or "IsRoslynComponent" or "NoWarn",
            GameTestsProject => name is "EnableDynamicLoading" or "CopyLocalLockFileAssemblies"
                or "NoWarn" or "RunSettingsFilePath" or "DefaultItemExcludes",
            _ => false,
        };
    }

    private static void CheckOfflineOwnership(string root, IReadOnlyDictionary<string, XmlDocument> projects)
    {
        int packages = 0, references = 0;
        foreach (var (project, xml) in projects)
        {
            if (project == GameProject) continue; // The client has a stricter dependency allowlist.
            foreach (XmlElement node in xml.SelectNodes("//*")!)
            {
                if (!IsApprovedProperty(project, node))
                    throw OfflineError(project, "has an unapproved build property");
                var kind = node.LocalName.ToUpperInvariant();
                if (kind == "PACKAGEREFERENCE")
                {
                    var id = node.GetAttribute("Include");
                    if (!PackageIdRegex.IsMatch(id) || !HasSingleInclude(node))
                        throw OfflineError(project, "requires a literal package ID");
                    if (!id.Equals(CompressionPackage, StringComparison.OrdinalIgnoreCase)) continue;

                    if (project != ExtractProject || id != CompressionPackage || node.Name != "PackageReference" ||
                        !IsDirectItem(node) || node.Attributes.Count != 2 || !VersionRegex.IsMatch(node.GetAttribute("Version")))
                        throw OfflineError(project, "only Pal.Extract may declare the offline compression package directly");
                    packages++;
                }
                else if (kind == "PROJECTREFERENCE")
                {
                    var target = ResolveInclude(root, project, node);
                    if (target is null || !IsApprovedReference(project, target, node))
                        throw OfflineError(project, "has an unapproved or nonliteral project reference");
                    if (project != BuildProject)
                    {
                        if (!project.StartsWith("tests/", StringComparison.Ordinal) && target.Equals(ExtractProject, StringComparison.OrdinalIgnoreCase))
                            throw OfflineError(project, "only Pal.Build may consume Pal.Extract in production");
                        continue;
                    }

                    if (target == ExtractProject) references++;
                }
                else if (kind is "IMPORT" or "REFERENCE")
                {
                    throw OfflineError(project, "has an unsupported import or assembly reference");
                }
            }
        }

        // Small pure-unit repositories need not contain the build host.
        if (packages > 1 || (projects.ContainsKey(BuildProject) && (packages != 1 || references != 1)))
            throw OfflineError(BuildProject, "requires exactly one Pal.Extract reference and one compression package in Pal.Extract");
    }

    private static UnitBoundaryException OfflineError(string project, string reason)
        => new("offline-package", $"{DiagnosticProject(project)}: {reason}");

    private static bool IsDirectItem(XmlElement node)
        => node.ParentNode is XmlElement { Name: "ItemGroup", HasAttributes: false } group &&
           group.ParentNode == node.OwnerDocument?.DocumentElement && group.ParentNode?.Name == "Project" &&
           node.NamespaceURI.Length == 0 && !HasChildElements(node);

    // Forwarded MSBuild properties can redirect imports in the referenced project. Accept only
    // the metadata used by repository references, without expanding or unescaping expressions.
    private static bool IsApprovedReference(string project, string target, XmlElement node)
    {
        if (node.Name != "ProjectReference" || !IsDirectItem(node) || !string.IsNullOrWhiteSpace(node.InnerText))
            return false;
        if (target == AnalyzerProject && IsAnalyzerReference(node)) return true;
        if (project == GameProject)
        {
            if (target != ProductionProjects["core"]) return false;
            return (node.Attributes.Count, node.GetAttribute("SetConfiguration"), node.GetAttribute("Condition")) switch
            {
                (1, "", "") => true,
                (3, "Configuration=Debug", "'$(Configuration)' == 'ExportDebug'") => true,
                (3, "Configuration=Release", "'$(Configuration)' == 'ExportRelease'") => true,
                (2, "", "'$(Configuration)' != 'ExportRelease'") => true,
                (2, "", "'$(Configuration)' != 'ExportDebug' and '$(Configuration)' != 'ExportRelease'") => true,
                _ => false,
            };
        }

        if (project == BuildProject && target != ExtractProject) return false;
        return node.Attributes.Cast<XmlAttribute>().All(a => a.Name switch
        {
            "Include" => true,
            "ReferenceOutputAssembly" or "Private" => a.Value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                (project.StartsWith("tests/", StringComparison.Ordinal) && a.Value.Equals("false", StringComparison.OrdinalIgnoreCase)),
            "Condition" => project == PrepareTestsProject && target == BuildProject && a.Value == "'$(PalSkipBuildPalBuild)' != 'true'",
            _ => false,
        });
    }

    private static bool IsAnalyzerReference(XmlElement node)
        => node.Name == "ProjectReference" && node.Attributes.Count == 3 && !HasChildElements(node) &&
           node.GetAttribute("OutputItemType") == "Analyzer" &&
           node.GetAttribute("ReferenceOutputAssembly").Equals("false", StringComparison.OrdinalIgnoreCase);

    private static bool HasSingleInclude(XmlElement node)
        => node.Attributes.Cast<XmlAttribute>().Count(a => a.LocalName.Equals("Include", StringComparison.OrdinalIgnoreCase)) == 1;

    private static string? ResolveInclude(string root, string project, XmlElement node)
    {
        var include = node.GetAttribute("Include");
        if (string.IsNullOrWhiteSpace(include) || include.Length > 1024 || !HasSingleInclude(node) ||
            include.IndexOfAny(['$', '@', '%', '*', '?', ';', ':', '|', '"', '<', '>']) >= 0 || include.Any(char.IsControl))
            return null;

        include = include.Replace('\\', '/');
        if (Path.IsPathRooted(include)) return null;
        try
        {
            var directory = Path.GetDirectoryName(Path.Combine(root, project))!;
            var full = Path.GetFullPath(include, directory);
            var relative = Path.GetRelativePath(root, full).Replace('\\', '/');
            return relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) ? null : relative;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    private static void CheckRootEntries(string root)
    {
        var dirInfo = new DirectoryInfo(root);
        foreach (var entry in dirInfo.EnumerateFileSystemInfos())
        {
            if (string.Equals(entry.Name, ".git", StringComparison.Ordinal))
            {
                continue;
            }

            if (entry is DirectoryInfo)
            {
                if (!AllowedRootDirectories.Contains(entry.Name))
                {
                    throw new UnitBoundaryException(
                        "root-files",
                        $"Unexpected root directory: {DiagnosticName(entry.Name)}");
                }
            }
            else if (!AllowedRootFiles.Contains(entry.Name))
            {
                throw new UnitBoundaryException(
                    "root-files",
                    $"Unexpected root file: {DiagnosticName(entry.Name)}; one-off helper scripts do not belong at the repository root");
            }
        }
    }

    private static string DiagnosticName(string name)
        => name.Length <= 80 && !name.Any(char.IsControl) ? name : "<redacted>";

    private static string DiagnosticProject(string project)
        => project is BuildProject or ExtractProject or GameProject or GameTestsProject or PrepareTestsProject or AnalyzerProject ||
           ProductionProjects.ContainsValue(project) || TestIdentities.ContainsValue(project) ? project : "<project>";

    private static Dictionary<string, XmlDocument> ReadRepositoryProjects(string root)
    {
        // Merge explicit solution entries with shallow discovery. Never walk test staging trees,
        // follow ProjectReference paths, or evaluate MSBuild imports to discover dependencies.
        var projects = new Dictionary<string, XmlDocument>(StringComparer.Ordinal);
        if (RepoHygieneChecker.ScanAttributes(root, Path.Combine(root, "GodotPal.sln")) is not null)
        {
            foreach (var project in AffectedSelector.GetSolutionProjects(root))
                AddProject(project);
        }

        var topOnly = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0, IgnoreInaccessible = false };
        foreach (var area in new[] { "src", "tools", "tests" })
        {
            var parent = new DirectoryInfo(Path.Combine(root, area));
            if (RepoHygieneChecker.ScanAttributes(root, parent.FullName) is null) continue;

            foreach (var folder in parent.EnumerateDirectories(area == "tests" ? "Pal.*" : "*", topOnly))
            {
                if ((folder.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new UnitBoundaryException("project-read", "Linked project directory.");

                foreach (var entry in folder.EnumerateFileSystemInfos("*.csproj", topOnly))
                    AddProject($"{area}/{folder.Name}/{entry.Name}");
            }
        }

        return projects;

        void AddProject(string project)
        {
            if (projects.ContainsKey(project)) return;
            var path = AffectedSelector.CheckedProjectPath(root, project);
            foreach (var canonical in new[] { BuildProject, GameProject, GameTestsProject, ExtractProject })
            {
                if (project != canonical && project.Equals(canonical, StringComparison.OrdinalIgnoreCase))
                    throw new UnitBoundaryException("project-shape", "Noncanonical project path casing");
            }

            CheckImplicitImports(root, project);
            projects.Add(project, ReadProject(path, project));
        }
    }

    private static XmlDocument ReadProject(string path, string project)
    {
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var stream = File.OpenRead(path);
            using var reader = XmlReader.Create(stream, settings);
            var xml = new XmlDocument();
            xml.Load(reader);
            var sdk = project is GameProject or GameTestsProject ? "Godot.NET.Sdk/4.7.2" : "Microsoft.NET.Sdk";
            if (xml.DocumentElement is not { Name: "Project", NamespaceURI: "", Attributes.Count: 1 } element ||
                element.GetAttribute("Sdk") != sdk ||
                xml.GetElementsByTagName("*").Cast<XmlElement>().Any(n => n.LocalName.Equals("Sdk", StringComparison.OrdinalIgnoreCase)))
                throw new UnitBoundaryException("project-shape", $"{DiagnosticProject(project)} requires only the {sdk} SDK.");
            return xml;
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            throw new UnitBoundaryException("project-read", $"Cannot read project {DiagnosticProject(project)}");
        }
    }

    private static void CheckImplicitImports(string root, string project)
    {
        for (var directory = Path.GetDirectoryName(project); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            foreach (var implicitFile in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
            {
                if (RepoHygieneChecker.ScanAttributes(root, Path.Combine(root, directory, implicitFile)) is not null)
                    throw new UnitBoundaryException("project-shape", $"{DiagnosticProject(project)} has unsupported implicit import: {implicitFile}");
            }
        }
    }

    private static XmlDocument ValidatePureProject(string root, string path, IReadOnlyDictionary<string, XmlDocument> projects)
    {
        if (!projects.TryGetValue(path, out var xml))
            throw new UnitBoundaryException("project-missing", $"Missing project: {path}");

        var forbiddenBuildNodes = xml.SelectNodes("//Target | //Copy | //Exec");
        if (forbiddenBuildNodes is not null && forbiddenBuildNodes.Count > 0)
        {
            throw new UnitBoundaryException("build-target", $"{path} contains custom build targets or deployment tasks");
        }

        ValidateProjectShape(root, path, xml);
        return xml;
    }

    private static void ValidateProjectShape(string root, string path, XmlDocument xml)
    {
        var allNodes = xml.SelectNodes("//*");
        if (allNodes is not null)
        {
            foreach (XmlElement node in allNodes)
            {
                var allowedAttributes = node.Name switch
                {
                    "Project" => new[] { "Sdk" },
                    "ProjectReference" => new[] { "Include", "OutputItemType", "ReferenceOutputAssembly" },
                    "PackageReference" => new[] { "Include", "Version" },
                    "AdditionalFiles" => new[] { "Include", "Link" },
                    "Compile" => new[] { "Include", "Link" },
                    "AssemblyAttribute" => new[] { "Include" },
                    _ => Array.Empty<string>(),
                };

                foreach (XmlAttribute attr in node.Attributes)
                {
                    if (!allowedAttributes.Contains(attr.Name, StringComparer.Ordinal) ||
                        attr.Value.Contains('$') ||
                        attr.Value.Contains('@'))
                    {
                        throw new UnitBoundaryException("project-shape", $"{path} has an unsupported attribute");
                    }
                }

                var parentName = node.ParentNode?.Name ?? string.Empty;
                var hasChildElements = HasChildElements(node);
                var innerText = node.InnerText;
                var supported = parentName switch
                {
                    "#document" => string.Equals(node.Name, "Project", StringComparison.Ordinal),
                    "Project" => node.Name is "PropertyGroup" or "ItemGroup",
                    "PropertyGroup" => AllowedProperties.Contains(node.Name) && !string.IsNullOrWhiteSpace(innerText) && !innerText.Contains('$') && !innerText.Contains('@') && !hasChildElements,
                    "ItemGroup" => node.Name is "ProjectReference" or "PackageReference" or "AdditionalFiles" or "Compile" or "AssemblyAttribute",
                    "PackageReference" => node.Name is "PrivateAssets" or "IncludeAssets" && !hasChildElements && !innerText.Contains('$') && !innerText.Contains('@'),
                    "AssemblyAttribute" => string.Equals(node.Name, "_Parameter1", StringComparison.Ordinal) && !hasChildElements && !string.IsNullOrWhiteSpace(innerText) && !innerText.Contains('$') && !innerText.Contains('@'),
                    _ => false,
                };

                if (!supported)
                {
                    throw new UnitBoundaryException("project-shape", $"{path} has an unsupported project element");
                }

                if (string.Equals(node.Name, "PackageReference", StringComparison.Ordinal))
                {
                    var include = node.GetAttribute("Include");
                    var version = node.GetAttribute("Version");
                    var packageAllowed = AllowedPurePackages.Contains(include) ||
                        (path == ExtractProject && AllowedExtractHostPackages.Contains(include));
                    if (!packageAllowed || !VersionRegex.IsMatch(version))
                    {
                        throw new UnitBoundaryException("project-shape", $"{path} has an unapproved package dependency");
                    }
                }

                if (string.Equals(node.Name, "AssemblyAttribute", StringComparison.Ordinal))
                {
                    var include = node.GetAttribute("Include");
                    if (!AllowedAssemblyAttributes.Contains(include))
                    {
                        throw new UnitBoundaryException("project-shape", $"{path} has an unapproved assembly attribute");
                    }

                    var param1 = node.SelectSingleNode("_Parameter1")?.InnerText.Trim() ?? string.Empty;
                    if (path != ProductionProjects["core"] ||
                        !string.Equals(param1, "Pal.Extract", StringComparison.Ordinal))
                    {
                        throw new UnitBoundaryException("project-shape", $"{path} unauthorized InternalsVisibleTo friend assembly (only Pal.Core -> Pal.Extract is allowed)");
                    }
                }

                if (string.Equals(node.Name, "AdditionalFiles", StringComparison.Ordinal))
                {
                    var addInclude = node.GetAttribute("Include");
                    if (ResolveInclude(root, path, node) is null || !BannedSymbolsFileRegex.IsMatch(Path.GetFileName(addInclude)))
                    {
                        throw new UnitBoundaryException("project-shape", $"{path} has an unapproved AdditionalFiles entry");
                    }
                }

                if (string.Equals(node.Name, "ProjectReference", StringComparison.Ordinal))
                {
                    var outType = node.GetAttribute("OutputItemType");
                    var refOut = node.GetAttribute("ReferenceOutputAssembly");
                    if (!string.IsNullOrEmpty(outType) || !string.IsNullOrEmpty(refOut))
                    {
                        if (!IsAnalyzerReference(node) || ResolveInclude(root, path, node) != AnalyzerProject)
                        {
                            throw new UnitBoundaryException("project-shape", $"{path} has unsupported analyzer ProjectReference attributes");
                        }
                    }
                }
            }
        }
    }

    private static List<XmlElement> GetRuntimeProjectReferences(XmlDocument xml)
    {
        var result = new List<XmlElement>();
        var nodes = xml.SelectNodes("//ProjectReference");
        if (nodes is null)
        {
            return result;
        }

        foreach (XmlElement node in nodes)
        {
            if (!string.Equals(node.GetAttribute("OutputItemType"), "Analyzer", StringComparison.Ordinal))
            {
                result.Add(node);
            }
        }

        return result;
    }

    private static int InspectUnitSources(string root, string projectPath, XmlDocument xml)
    {
        var directory = Path.GetDirectoryName(Path.Combine(root, projectPath))!;
        var sources = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        foreach (var file in RepoHygieneChecker.EnumerateFilesPruned(root, directory, f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase), UnitOutputDirs))
        {
            sources.Add(file);
        }

        var allowedLinks = new (string Path, string Link)[]
        {
            (Path.GetFullPath(Path.Combine(root, "tests", "Pal.Extract.Tests", "Fixtures", "Yj2TestData.cs")), "Fixtures/Yj2TestData.cs"),
            (Path.GetFullPath(Path.Combine(root, "tests", "Fixtures", "BattleContextTestFixture.cs")), "BattleContextTestFixture.cs"),
            (Path.GetFullPath(Path.Combine(root, "tests", "Fixtures", "BattleSessionTestDriver.cs")), "BattleSessionTestDriver.cs"),
            (Path.GetFullPath(Path.Combine(root, "tests", "Fixtures", "FakeLoggerFactory.cs")), "FakeLoggerFactory.cs"),
            (Path.GetFullPath(Path.Combine(root, "tests", "Fixtures", "SolverBattleFixture.cs")), "SolverBattleFixture.cs"),
        };

        var compileNodes = xml.SelectNodes("//Compile");
        if (compileNodes is not null)
        {
            foreach (XmlElement compile in compileNodes)
            {
                var include = ResolveInclude(root, projectPath, compile);
                if (include is null)
                {
                    throw new UnitBoundaryException("source-selection", $"{projectPath} requires literal explicit Compile Include");
                }

                var linkedPath = Path.GetFullPath(Path.Combine(root, include));
                var linkAttr = compile.GetAttribute("Link");
                var isAllowed = allowedLinks.Any(a =>
                    string.Equals(a.Path, linkedPath, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(a.Link, linkAttr, StringComparison.Ordinal));
                if (!isAllowed)
                {
                    throw new UnitBoundaryException("source-selection", $"{projectPath} only permits the explicit pure shared fixture links");
                }

                sources.Add(linkedPath);
            }
        }

        if (sources.Count == 0)
        {
            throw new UnitBoundaryException("source-selection", $"{projectPath} has no source files to inspect");
        }

        foreach (var source in sources.OrderBy(s => s, StringComparer.Ordinal))
        {
            if (!RepoHygieneChecker.IsScanFile(root, source))
            {
                throw new UnitBoundaryException("source-selection", $"{projectPath} has a missing Compile source");
            }

            InspectSourceTokens(source);
        }

        return sources.Count;
    }

    private static void InspectSourceTokens(string sourcePath)
    {
        var source = File.ReadAllText(sourcePath, Encoding.UTF8);
        var code = LiteralStripRegex.Replace(source, match =>
        {
            if (match.Value.StartsWith('$'))
            {
                return match.Value;
            }

            return NonNewlineRegex.Replace(match.Value, " ");
        });
        if (!FileAttributesAliasRegex.IsMatch(code))
        {
            code = AllowedEnumMemberRegex.Replace(code, match => NonNewlineRegex.Replace(match.Value, " "));
        }

        var match = ForbiddenTokenRegex.Match(code);
        if (match.Success)
        {
            var line = 1;
            for (var i = 0; i < match.Index; i++)
            {
                if (code[i] == '\n')
                {
                    line++;
                }
            }

            throw new UnitBoundaryException("source-forbidden", $"{DiagnosticName(Path.GetFileName(sourcePath))}:{line} forbidden unit fixture token: {DiagnosticName(match.Value)}");
        }
    }

    private static bool HasChildElements(XmlElement node)
    {
        foreach (XmlNode child in node.ChildNodes)
        {
            if (child.NodeType == XmlNodeType.Element)
            {
                return true;
            }
        }

        return false;
    }
}
