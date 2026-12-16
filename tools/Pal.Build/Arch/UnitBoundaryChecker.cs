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
        ["cli-unit"] = "tools/Pal.Extract/Pal.Extract.csproj",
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

    // Additional Serilog CLI host packages allowed strictly for tools/Pal.Extract/Pal.Extract.csproj (ADR-0018).
    private static readonly HashSet<string> AllowedExtractHostPackages = new(StringComparer.Ordinal)
    {
        "Serilog",
        "Serilog.Extensions.Logging",
        "Serilog.Sinks.Console",
        "Serilog.Sinks.File",
        "Serilog.Settings.Configuration",
        "Microsoft.Extensions.Configuration.Json",
    };

    private static readonly HashSet<string> AllowedAssemblyAttributes = new(StringComparer.Ordinal)
    {
        "System.Runtime.CompilerServices.InternalsVisibleToAttribute",
    };

    private static readonly Regex VersionRegex = new(@"^\d[\w.+-]*$", RegexOptions.Compiled);
    private static readonly Regex BannedSymbolsFileRegex = new(@"^BannedSymbols.*\.txt$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex BinObjSegmentRegex = new(@"(^|[\\/])(bin|obj)([\\/]|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex LiteralStripRegex = new(
        @"(?s)//[^\r\n]*|/\*.*?\*/|\$*(?<quotes>""{3,}).*?\k<quotes>|\$?@""(?:""""|[^""])*""|\$?""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'",
        RegexOptions.Compiled);
    private static readonly Regex NonNewlineRegex = new(@"[^\r\n]", RegexOptions.Compiled);
    private static readonly Regex ForbiddenTokenRegex = new(
        @"\b(?:CliProcess|DirectoryLinkFixture|MkfFixture|CaseSensitiveFileSystemFact(?:Attribute)?|File|Directory|FileInfo|DirectoryInfo|FileStream|FileSystemWatcher|StreamReader|StreamWriter|Process|ProcessStartInfo|Godot|GdUnit4|DllImport|LibraryImport)\b|\bPath\s*\.\s*GetTemp(?:Path|FileName)\s*\(",
        RegexOptions.Compiled);

    public static void Verify(string repositoryRoot, IReadOnlyList<string>? projects = null, TextWriter? output = null)
    {
        var writer = output ?? TextWriter.Null;
        var selected = projects is null ? DefaultProjects : projects;
        if (selected.Count == 0)
        {
            throw new UnitBoundaryException("selection", "Select at least one of core, cli-unit, solver");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in selected)
        {
            if (string.IsNullOrEmpty(name) || !TestIdentities.ContainsKey(name) || !seen.Add(name))
            {
                throw new UnitBoundaryException("selection", $"Unknown, empty or duplicate project selection: '{name}'; allowed: core, cli-unit, solver");
            }
        }

        if (string.IsNullOrWhiteSpace(repositoryRoot) || !Directory.Exists(repositoryRoot))
        {
            throw new UnitBoundaryException("project-missing", $"Repository root not found: {repositoryRoot}");
        }

        var root = Path.GetFullPath(repositoryRoot);
        CheckRootEntries(root);

        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var coreProjFull = Path.GetFullPath(Path.Combine(root, "src", "Pal.Core", "Pal.Core.csproj"));

        foreach (var name in selected)
        {
            var projectPath = Path.GetFullPath(Path.Combine(root, TestIdentities[name]));
            if (!File.Exists(projectPath))
            {
                throw new UnitBoundaryException("project-missing", $"Missing applicable unit project: {projectPath}");
            }

            var xml = ReadAndValidateProject(root, projectPath);
            var testIdentityNodes = xml.SelectNodes("/Project/PropertyGroup/IsTestProject");
            if (testIdentityNodes is null || testIdentityNodes.Count != 1 || !string.Equals(testIdentityNodes[0]?.InnerText, "true", StringComparison.OrdinalIgnoreCase))
            {
                throw new UnitBoundaryException("test-project", $"{projectPath} requires explicit IsTestProject=true");
            }

            var expectedProduction = Path.GetFullPath(Path.Combine(root, ProductionProjects[name]));
            var runtimeRefs = GetRuntimeProjectReferences(xml);
            var projectDir = Path.GetDirectoryName(projectPath)!;
            foreach (var reference in runtimeRefs)
            {
                var include = reference.GetAttribute("Include");
                if (HasWildcardOrProperty(include) ||
                    !pathComparer.Equals(Path.GetFullPath(Path.Combine(projectDir, include)), expectedProduction))
                {
                    throw new UnitBoundaryException("project-reference", $"{projectPath} references forbidden or nonliteral project: {include}");
                }
            }

            if (runtimeRefs.Count != 1)
            {
                throw new UnitBoundaryException("project-reference", $"{projectPath} must reference exactly {expectedProduction}");
            }

            if (!File.Exists(expectedProduction))
            {
                throw new UnitBoundaryException("project-missing", $"Missing production project: {expectedProduction}");
            }

            var productionXml = ReadAndValidateProject(root, expectedProduction);
            var approvedProductionRefs = name switch
            {
                "core" => Array.Empty<string>(),
                "cli-unit" => [coreProjFull],
                "solver" => [coreProjFull],
                _ => Array.Empty<string>(),
            };

            var productionRuntimeRefs = GetRuntimeProjectReferences(productionXml);
            var prodDir = Path.GetDirectoryName(expectedProduction)!;
            foreach (var reference in productionRuntimeRefs)
            {
                var include = reference.GetAttribute("Include");
                if (HasWildcardOrProperty(include))
                {
                    throw new UnitBoundaryException("project-reference", $"{expectedProduction} has a nonliteral production reference: {include}");
                }

                var resolved = Path.GetFullPath(Path.Combine(prodDir, include));
                if (!approvedProductionRefs.Any(a => string.Equals(a, resolved, StringComparison.Ordinal)))
                {
                    throw new UnitBoundaryException("project-reference", $"{expectedProduction} has an unapproved transitive project reference: {include}");
                }
            }

            if (string.Equals(name, "solver", StringComparison.Ordinal))
            {
                if (productionRuntimeRefs.Count != 1)
                {
                    throw new UnitBoundaryException("project-reference", $"{expectedProduction} must reference Pal.Core exactly once");
                }

                var symbolsPath = Path.GetFullPath(Path.Combine(root, "tools", "Pal.Analyzers", "BannedSymbols.PureDotNet.txt"));
                foreach (var (purePath, pureXml) in new[] { (projectPath, xml), (expectedProduction, productionXml) })
                {
                    var pureDir = Path.GetDirectoryName(purePath)!;
                    var tableCount = 0;
                    var additionalNodes = pureXml.SelectNodes("//AdditionalFiles");
                    if (additionalNodes is not null)
                    {
                        foreach (XmlElement node in additionalNodes)
                        {
                            var inc = node.GetAttribute("Include");
                            if (!string.IsNullOrEmpty(inc) &&
                                string.Equals(Path.GetFullPath(Path.Combine(pureDir, inc)), symbolsPath, StringComparison.OrdinalIgnoreCase))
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
                        $"Unexpected root directory: {entry.Name}; allowed: {string.Join(", ", AllowedRootDirectories.OrderBy(x => x, StringComparer.Ordinal))}");
                }
            }
            else if (!AllowedRootFiles.Contains(entry.Name))
            {
                throw new UnitBoundaryException(
                    "root-files",
                    $"Unexpected root file: {entry.Name}; one-off helper scripts do not belong at the repository root (allowed: {string.Join(", ", AllowedRootFiles.OrderBy(x => x, StringComparer.Ordinal))})");
            }
        }
    }

    private static XmlDocument ReadAndValidateProject(string root, string path)
    {
        var xml = new XmlDocument();
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit };
            using var reader = XmlReader.Create(path, settings);
            xml.Load(reader);
        }
        catch (Exception ex)
        {
            throw new UnitBoundaryException("project-read", $"Cannot read project {path}: {ex.Message}");
        }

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
        var docElem = xml.DocumentElement;
        if (docElem is null ||
            !string.Equals(docElem.Name, "Project", StringComparison.Ordinal) ||
            !string.IsNullOrEmpty(docElem.NamespaceURI) ||
            !string.Equals(docElem.GetAttribute("Sdk"), "Microsoft.NET.Sdk", StringComparison.Ordinal))
        {
            throw new UnitBoundaryException("project-shape", $"{path} requires the ordinary Microsoft.NET.Sdk project shape");
        }

        var analyzerProjectFull = Path.GetFullPath(Path.Combine(root, "tools", "Pal.Analyzers", "Pal.Analyzers.csproj"));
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
                        throw new UnitBoundaryException("project-shape", $"{path} unsupported attribute: {node.Name}.{attr.Name}");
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
                    throw new UnitBoundaryException("project-shape", $"{path} unsupported project element: {node.Name}");
                }

                if (string.Equals(node.Name, "PackageReference", StringComparison.Ordinal))
                {
                    var include = node.GetAttribute("Include");
                    var version = node.GetAttribute("Version");
                    var relProj = Path.GetRelativePath(root, path).Replace('\\', '/');
                    var isExtractHost = string.Equals(relProj, "tools/Pal.Extract/Pal.Extract.csproj", StringComparison.Ordinal);
                    var packageAllowed = AllowedPurePackages.Contains(include) ||
                        (isExtractHost && AllowedExtractHostPackages.Contains(include));
                    if (!packageAllowed || !VersionRegex.IsMatch(version))
                    {
                        throw new UnitBoundaryException("project-shape", $"{path} unapproved package dependency: {include}");
                    }
                }

                if (string.Equals(node.Name, "AssemblyAttribute", StringComparison.Ordinal))
                {
                    var include = node.GetAttribute("Include");
                    if (!AllowedAssemblyAttributes.Contains(include))
                    {
                        throw new UnitBoundaryException("project-shape", $"{path} unapproved assembly attribute: {include}");
                    }

                    var relProj = Path.GetRelativePath(root, path).Replace('\\', '/');
                    var param1 = node.SelectSingleNode("_Parameter1")?.InnerText.Trim() ?? string.Empty;
                    if (!string.Equals(relProj, "src/Pal.Core/Pal.Core.csproj", StringComparison.Ordinal) ||
                        !string.Equals(param1, "Pal.Extract", StringComparison.Ordinal))
                    {
                        throw new UnitBoundaryException("project-shape", $"{path} unauthorized InternalsVisibleTo friend assembly '{param1}' (only src/Pal.Core/Pal.Core.csproj -> Pal.Extract is allowed)");
                    }
                }

                if (string.Equals(node.Name, "AdditionalFiles", StringComparison.Ordinal))
                {
                    var addInclude = node.GetAttribute("Include");
                    if (string.IsNullOrEmpty(addInclude) || HasWildcardOrProperty(addInclude) || !BannedSymbolsFileRegex.IsMatch(Path.GetFileName(addInclude)))
                    {
                        throw new UnitBoundaryException("project-shape", $"{path} unapproved AdditionalFiles entry: {addInclude}");
                    }
                }

                if (string.Equals(node.Name, "ProjectReference", StringComparison.Ordinal))
                {
                    var outType = node.GetAttribute("OutputItemType");
                    var refOut = node.GetAttribute("ReferenceOutputAssembly");
                    if (!string.IsNullOrEmpty(outType) || !string.IsNullOrEmpty(refOut))
                    {
                        var inc = node.GetAttribute("Include");
                        var resolvedRef = !string.IsNullOrEmpty(inc) && !HasWildcardOrProperty(inc)
                            ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, inc))
                            : string.Empty;
                        if (!string.Equals(outType, "Analyzer", StringComparison.Ordinal) ||
                            !string.Equals(refOut, "false", StringComparison.Ordinal) ||
                            !string.Equals(resolvedRef, analyzerProjectFull, StringComparison.Ordinal))
                        {
                            throw new UnitBoundaryException("project-shape", $"{path} unsupported analyzer ProjectReference attributes on: {inc}");
                        }
                    }
                }
            }
        }

        var directory = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(directory) && directory.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var implicitFile in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
            {
                if (File.Exists(Path.Combine(directory, implicitFile)))
                {
                    throw new UnitBoundaryException("project-shape", $"{path} has unsupported implicit import: {directory}/{implicitFile}");
                }
            }

            var parent = Path.GetDirectoryName(directory);
            if (string.Equals(parent, directory, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            directory = parent;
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
        var directory = Path.GetDirectoryName(projectPath)!;
        var sources = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(directory, file);
            if (!BinObjSegmentRegex.IsMatch(rel))
            {
                sources.Add(Path.GetFullPath(file));
            }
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
                var include = compile.GetAttribute("Include");
                if (string.IsNullOrEmpty(include) || HasWildcardOrProperty(include))
                {
                    throw new UnitBoundaryException("source-selection", $"{projectPath} requires literal explicit Compile Include");
                }

                var linkedPath = Path.GetFullPath(Path.Combine(directory, include));
                var linkAttr = compile.GetAttribute("Link");
                var isAllowed = allowedLinks.Any(a =>
                    string.Equals(a.Path, linkedPath, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(a.Link, linkAttr, StringComparison.Ordinal));
                if (!isAllowed)
                {
                    throw new UnitBoundaryException("source-selection", $"{projectPath} only permits the explicit pure shared fixture links, not: {include}");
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
            if (!File.Exists(source))
            {
                throw new UnitBoundaryException("source-selection", $"Missing Compile source: {source}");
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

            throw new UnitBoundaryException("source-forbidden", $"{sourcePath}:{line} forbidden unit fixture token: {match.Value}");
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

    private static bool HasWildcardOrProperty(string value)
        => value.IndexOfAny(['$', '*', '?', ';']) >= 0;
}
