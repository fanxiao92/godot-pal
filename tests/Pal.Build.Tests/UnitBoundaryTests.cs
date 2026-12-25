using Pal.Build.Arch;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class UnitBoundaryTests : IDisposable
{
    private readonly string _root;

    public UnitBoundaryTests()
    {
        _root = Path.Combine(AppContext.BaseDirectory, "unit 边界 godot-pal " + Guid.NewGuid().ToString("N"));
        ResetFixture();
    }

    public void Dispose() => CleanFixture();

    private void CleanFixture()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex)
        {
            throw new AggregateException("Failed to remove unit boundary fixture.", new IOException(ex.GetType().Name));
        }
    }

    private void Put(string relativePath, string content)
    {
        var full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        FakeRepoFixture.WriteFile(full, content);
    }

    private void ResetFixture()
    {
        CleanFixture();
        Directory.CreateDirectory(_root);
        Put("src/Pal.Core/Pal.Core.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        Put("tools/Pal.Extract/Pal.Extract.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        Put("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include=\"../../src/Pal.Core/Pal.Core.csproj\" /><PackageReference Include=\"coverlet.collector\" Version=\"6.0.4\" /></ItemGroup></Project>");
        Put("tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include=\"../../tools/Pal.Extract/Pal.Extract.csproj\" /><Compile Include=\"../Pal.Extract.Tests/Fixtures/Yj2TestData.cs\" Link=\"Fixtures/Yj2TestData.cs\" /></ItemGroup></Project>");
        Put("tests/Pal.Core.UnitTests/人工 Tests.cs", "using System.IO; class Pure { string 中文 = \"File.ReadAllText 不是调用\"; /* Directory.CreateDirectory */ }");
        Put("tests/Pal.Extract.UnitTests/PngTests.cs", "using System.IO; using System.IO.Compression; class Png { void Read() { using var m = new MemoryStream(); using var r = new BinaryReader(m); using var z = new ZLibStream(m, CompressionMode.Decompress); } }");
        Put("tests/Pal.Extract.Tests/Fixtures/Yj2TestData.cs", "class Yj2TestData { static byte[] Data() => new byte[] { 1, 2 }; }");
        Put("tools/Pal.Extract/Program.cs", "class Program { static void Main() { System.IO.File.ReadAllText(\"production I/O is not a unit fixture\"); } }");
        Put("NuGet.Config", "<configuration><packageSources><add key=\"nuget.org\" value=\"https://api.nuget.org/v3/index.json\" /></packageSources></configuration>");
        Put("Makefile", ".PHONY: help\n");
        Put("src/Pal.BattleSolver/Pal.BattleSolver.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><ProjectReference Include=\"../Pal.Core/Pal.Core.csproj\" /><PackageReference Include=\"Microsoft.CodeAnalysis.BannedApiAnalyzers\" Version=\"3.3.4\" /><AdditionalFiles Include=\"../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt\" /></ItemGroup></Project>");
        Put("tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include=\"../../src/Pal.BattleSolver/Pal.BattleSolver.csproj\" /><PackageReference Include=\"Microsoft.CodeAnalysis.BannedApiAnalyzers\" Version=\"3.3.4\" /><AdditionalFiles Include=\"../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt\" /><Compile Include=\"../Fixtures/SolverBattleFixture.cs\" Link=\"SolverBattleFixture.cs\" /></ItemGroup></Project>");
        Put("tests/Pal.BattleSolver.UnitTests/SolverTests.cs", "class SolverTests { int Result = 1; }");
        Put("tests/Fixtures/SolverBattleFixture.cs", "class SolverBattleFixture { int[] State = new int[] { 1 }; }");
    }

    private Task<ProcessRunResult> RunBoundaryAsync(params string[] projects)
    {
        var args = new List<string> { "test", "check-boundary", "--repo-root", _root, "--out", Path.Combine(_root, ".artifacts", "boundary-out") };
        foreach (var project in projects)
        {
            args.Add("--project");
            args.Add(project);
        }

        return PalCliProcessRunner.RunCliAsync(args, workingDirectory: Path.GetTempPath());
    }

    private static string CombinedOutput(ProcessRunResult result) => result.StdOut + "\n" + result.StdErr;

    [Fact]
    public async Task DefaultSelection_PassesPureProjectsWithUnicodePathsAndSolver()
    {
        var result = await RunBoundaryAsync();
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("PASS unit-boundary: core", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("PASS unit-boundary: cli-unit", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("PASS unit-boundary: solver", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LocalPackageCacheAndArtifacts_CoexistWithoutMutation()
    {
        Put(".packages/gdunit/cached.nupkg", "artificial cache bytes: File.ReadAllText is not a unit compilation source");
        Put(".artifacts/pal/run/run-summary.json", "{\"status\":\"passed\"}");
        var cachePath = Path.Combine(_root, ".packages", "gdunit", "cached.nupkg");
        var before = File.ReadAllBytes(cachePath);

        var result = await RunBoundaryAsync();
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(before, File.ReadAllBytes(cachePath));
    }

    [Theory]
    [InlineData("", "[boundary:project-reference]")]
    [InlineData("<ProjectReference Include=\"../Pal.Core/Pal.Core.csproj\" /><ProjectReference Include=\"../Pal.Core/Pal.Core.csproj\" />", "[boundary:project-reference]")]
    [InlineData("<ProjectReference Include=\"../Pal.Game/Pal.Game.csproj\" />", "[boundary:project-reference]")]
    public async Task Solver_MissingDuplicateOrForbiddenReference_Rejected(string refXml, string expectedDiagnostic)
    {
        Put("src/Pal.BattleSolver/Pal.BattleSolver.csproj",
            $"<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup>{refXml}<PackageReference Include=\"Microsoft.CodeAnalysis.BannedApiAnalyzers\" Version=\"3.3.4\" /><AdditionalFiles Include=\"../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt\" /></ItemGroup></Project>");

        var result = await RunBoundaryAsync("solver");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains(expectedDiagnostic, CombinedOutput(result), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("src/Pal.BattleSolver/Pal.BattleSolver.csproj", true)]
    [InlineData("src/Pal.BattleSolver/Pal.BattleSolver.csproj", false)]
    [InlineData("tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj", true)]
    [InlineData("tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj", false)]
    public async Task Solver_MissingPureSymbolTableOrAnalyzer_Rejected(string relativePath, bool removeAdditionalFiles)
    {
        var full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        var content = File.ReadAllText(full);
        content = removeAdditionalFiles
            ? content.Replace("<AdditionalFiles Include=\"../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt\" />", string.Empty, StringComparison.Ordinal)
            : content.Replace("<PackageReference Include=\"Microsoft.CodeAnalysis.BannedApiAnalyzers\" Version=\"3.3.4\" />", string.Empty, StringComparison.Ordinal);
        File.WriteAllText(full, content);

        var result = await RunBoundaryAsync("solver");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("[boundary:pure-symbols]", CombinedOutput(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SharedFixtures_AreInspectedForForbiddenTokens()
    {
        Put("tests/Fixtures/SolverBattleFixture.cs", "class SolverBattleFixture { string Leak = File.ReadAllText(\"fixture\"); }");
        var solverRes = await RunBoundaryAsync("solver");
        Assert.Equal(1, solverRes.ExitCode);
        Assert.Contains("[boundary:source-forbidden]", CombinedOutput(solverRes), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include=\"../../src/Pal.Core/Pal.Core.csproj\" /><Compile Include=\"../Fixtures/BattleSessionTestDriver.cs\" Link=\"BattleSessionTestDriver.cs\" /></ItemGroup></Project>");
        Put("tests/Fixtures/BattleSessionTestDriver.cs", "class BattleSessionTestDriver { int[] State = new int[] { 1 }; }");
        var okRes = await RunBoundaryAsync("core");
        Assert.Equal(0, okRes.ExitCode);

        Put("tests/Fixtures/BattleSessionTestDriver.cs", "class BattleSessionTestDriver { string Leak = File.ReadAllText(\"fixture\"); }");
        var badRes = await RunBoundaryAsync("core");
        Assert.Equal(1, badRes.ExitCode);
        Assert.Contains("[boundary:source-forbidden]", CombinedOutput(badRes), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/Pal.Extract.Tests/Fixtures/Yj2TestData.cs", "class Yj2TestData { static string Leak = File.ReadAllText(\"linked initializer\"); }");
        var yj2Res = await RunBoundaryAsync();
        Assert.Equal(1, yj2Res.ExitCode);
        Assert.Contains("[boundary:source-forbidden]", CombinedOutput(yj2Res), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RootFilesAndDirectories_EnforceAllowlist()
    {
        Put(".packages", "a file cannot impersonate the approved cache directory");
        var spoofRes = await RunBoundaryAsync();
        Assert.Equal(1, spoofRes.ExitCode);
        Assert.Contains("[boundary:root-files] Unexpected root file: .packages", CombinedOutput(spoofRes), StringComparison.Ordinal);

        ResetFixture();
        Put("_pb2.py", "# stray helper");
        var strayRes = await RunBoundaryAsync();
        Assert.Equal(1, strayRes.ExitCode);
        Assert.Contains("[boundary:root-files] Unexpected root file: _pb2.py", CombinedOutput(strayRes), StringComparison.Ordinal);

        ResetFixture();
        Directory.CreateDirectory(Path.Combine(_root, "scratch"));
        var dirRes = await RunBoundaryAsync();
        Assert.Equal(1, dirRes.ExitCode);
        Assert.Contains("[boundary:root-files] Unexpected root directory: scratch", CombinedOutput(dirRes), StringComparison.Ordinal);

        ResetFixture();
        Directory.CreateDirectory(Path.Combine(_root, "samples"));
        var samplesRes = await RunBoundaryAsync();
        Assert.Equal(1, samplesRes.ExitCode);
        Assert.Contains("[boundary:root-files] Unexpected root directory: samples", CombinedOutput(samplesRes), StringComparison.Ordinal);

        ResetFixture();
        Put("Directory.Build.targets", "<Project><Target Name=\"Hidden\"><Exec Command=\"echo deployment\" /></Target></Project>");
        var rootImportRes = await RunBoundaryAsync();
        Assert.Equal(1, rootImportRes.ExitCode);
        Assert.Contains("[boundary:root-files] Unexpected root file: Directory.Build.targets", CombinedOutput(rootImportRes), StringComparison.Ordinal);

        ResetFixture();
        Put("pal.ps1", "# retired\n");
        var retiredPalRes = await RunBoundaryAsync();
        Assert.Equal(1, retiredPalRes.ExitCode);
        Assert.Contains("[boundary:root-files] Unexpected root file: pal.ps1", CombinedOutput(retiredPalRes), StringComparison.Ordinal);

        ResetFixture();
        Directory.CreateDirectory(Path.Combine(_root, "scripts"));
        var retiredScriptsRes = await RunBoundaryAsync();
        Assert.Equal(1, retiredScriptsRes.ExitCode);
        Assert.Contains("[boundary:root-files] Unexpected root directory: scripts", CombinedOutput(retiredScriptsRes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProjectShapeAndTransitiveReferences_EnforceStrictRules()
    {
        Put("tests/forbidden.cs", "class Forbidden { static string Leak = File.ReadAllText(\"outside\"); }");
        Put("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include=\"../../src/Pal.Core/Pal.Core.csproj\" /><compile Include=\"../forbidden.cs\" Link=\"Leak.cs\" /></ItemGroup></Project>");
        Assert.Contains("[boundary:project-shape]", CombinedOutput(await RunBoundaryAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("tools/Pal.Extract/Pal.Extract.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><projectreference Include=\"../../src/Pal.Game/Pal.Game.csproj\" /></ItemGroup></Project>");
        Assert.Contains("[boundary:project-shape]", CombinedOutput(await RunBoundaryAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include=\"../Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj\" /></ItemGroup></Project>");
        Assert.Contains("[boundary:project-reference]", CombinedOutput(await RunBoundaryAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("src/Pal.Core/Pal.Core.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><ProjectReference Include=\"../../src/Pal.Game/Pal.Game.csproj\" /></ItemGroup></Project>");
        Assert.Contains("[boundary:project-reference]", CombinedOutput(await RunBoundaryAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("tools/Pal.Extract/Pal.Extract.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><Target Name=\"Deploy\" AfterTargets=\"Build\"><Copy SourceFiles=\"a\" DestinationFolder=\"cli\" /></Target></Project>");
        Assert.Contains("[boundary:build-target]", CombinedOutput(await RunBoundaryAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("src/Directory.Build.targets", "<Project><Target Name=\"Hidden\"><Exec Command=\"echo deployment\" /></Target></Project>");
        Assert.Contains("[boundary:project-shape]", CombinedOutput(await RunBoundaryAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><ProjectReference Include=\"../../src/Pal.Core/Pal.Core.csproj\" /></ItemGroup></Project>");
        Assert.Contains("[boundary:test-project]", CombinedOutput(await RunBoundaryAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("src/Pal.Core/Pal.Core.csproj", "<Project>");
        Assert.Contains("[boundary:project-read]", CombinedOutput(await RunBoundaryAsync()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<Project Sdk=\"Godot.NET.Sdk/4.7.2\" />")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><Import Project=\"heavy.targets\" /></Project>")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"gdUnit4.api\" Version=\"1\" /></ItemGroup></Project>")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><Reference Include=\"Pal.Extract.IntegrationTests\" /></ItemGroup></Project>")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><PostBuildEvent>echo 部署</PostBuildEvent></PropertyGroup></Project>")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><None Include=\"cli.exe\" CopyToOutputDirectory=\"Always\" /></ItemGroup></Project>")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup Condition=\"true\"><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>")]
    public async Task UnsupportedProjectShapes_Rejected(string xml)
    {
        Put("tools/Pal.Extract/Pal.Extract.csproj", xml);
        var result = await RunBoundaryAsync();
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("[boundary:project-shape]", CombinedOutput(result), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("class C { C() { File.ReadAllText(\"constructor\"); } }")]
    [InlineData("class C { static string x = Directory.GetCurrentDirectory(); }")]
    [InlineData("class C { [CaseSensitiveFileSystemFact] void Test() {} }")]
    [InlineData("class C { static object Data => File.ReadAllBytes(\"provider\"); }")]
    [InlineData("class C { static object Data() { return new ProcessStartInfo(); } }")]
    [InlineData("class C { CliProcess helper; }")]
    [InlineData("class C { DirectoryLinkFixture helper; }")]
    [InlineData("class C { MkfFixture helper; }")]
    [InlineData("using F = System.IO.File; class C { string Data = F.ReadAllText(\"alias\"); }")]
    [InlineData("class C { string Data = $\"{File.ReadAllText(\"interpolated\")}\"; }")]
    public async Task ForbiddenUnitSourceTokens_Rejected(string source)
    {
        Put("tests/Pal.Core.UnitTests/人工 Tests.cs", source);
        var result = await RunBoundaryAsync();
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("[boundary:source-forbidden]", CombinedOutput(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RawAndVerbatimLiterals_AreIgnoredWhileSubsequentCallsAreCaught()
    {
        Put("tests/Pal.Core.UnitTests/人工 Tests.cs",
            "class C { string Data = @\"verbatim \"\"File.ReadAllText\"\"\"; string Raw = \"\"\"File.ReadAllText\"\"\"; }");
        var okRes = await RunBoundaryAsync("core");
        Assert.Equal(0, okRes.ExitCode);

        Put("tests/Pal.Core.UnitTests/人工 Tests.cs",
            "class C { string Pure = \"\"\"\"safe\"\"\"\"; string Leak = File.ReadAllText(\"初始化\"); }");
        var badRes = await RunBoundaryAsync("core");
        Assert.Equal(1, badRes.ExitCode);
        Assert.Contains("人工 Tests.cs:1 forbidden unit fixture token: File", CombinedOutput(badRes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FileAttributesDirectoryEnum_IsAllowedWhileDirectoryCallsAndLookalikesRemainRejected()
    {
        Put("tests/Pal.Core.UnitTests/人工 Tests.cs",
            """
            using System.IO;
            class C
            {
                static FileAttributes A(bool d) => d ? FileAttributes.Directory : FileAttributes.Normal;
                static FileAttributes B => System.IO.FileAttributes.Directory;
                static FileAttributes G => global::System.IO.FileAttributes.Directory;
                static FileAttributes R() { return FileAttributes.Directory; }
                static FileAttributes T(bool d) => d?FileAttributes.Normal:FileAttributes.Directory;
            }
            """);
        var okRes = await RunBoundaryAsync("core");
        Assert.Equal(0, okRes.ExitCode);

        string[] rejected =
        [
            "using System.IO;\nclass C {\n    FileAttributes A = FileAttributes.Directory;\n    bool Leak = Directory.Exists(\"x\");\n}",
            "using FileAttributes = System.IO;\nclass C { bool Leak = FileAttributes.Directory.Exists(\"x\"); }",
            "using FileAttributes = System.IO;\nclass C { bool Leak = FileAttributes.Directory/**/.Exists(\"x\"); }",
            "using FileAttributes = System.IO;\nclass C { object Leak = typeof(FileAttributes.Directory); }",
            "class C { object Leak = FakeFileAttributes.Directory; }",
            "class C { object Leak = Fake.FileAttributes.Directory; }",
            "class C { object Leak = Fake. FileAttributes.Directory; }",
            "class C { object Leak = Fake./**/FileAttributes.Directory; }",
            "class C { object Leak = Fake. System.IO.FileAttributes.Directory; }",
            "class C { object Leak = alias::FileAttributes.Directory; }",
            "class C { object Leak = alias:: FileAttributes.Directory; }",
            "class C { object Leak = alias::/**/FileAttributes.Directory; }",
            "class C { bool Leak = System.IO.Directory.Exists(\"x\"); }",
            "using static System.IO.Directory;\nclass C {}",
        ];
        foreach (var source in rejected)
        {
            Put("tests/Pal.Core.UnitTests/人工 Tests.cs", source);
            var badRes = await RunBoundaryAsync("core");
            Assert.Equal(1, badRes.ExitCode);
            Assert.Contains("[boundary:source-forbidden]", CombinedOutput(badRes), StringComparison.Ordinal);
            Assert.Contains("forbidden unit fixture token: Directory", CombinedOutput(badRes), StringComparison.Ordinal);
        }

        Put("tests/Pal.Core.UnitTests/人工 Tests.cs", rejected[0]);
        var lineRes = await RunBoundaryAsync("core");
        Assert.Contains("人工 Tests.cs:4 forbidden unit fixture token: Directory", CombinedOutput(lineRes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SelectionValidation_AndSourceLinkRules_Enforced()
    {
        Assert.Contains("[boundary:selection]", CombinedOutput(await RunBoundaryAsync("integration")), StringComparison.Ordinal);
        Assert.Contains("[boundary:selection]", CombinedOutput(await RunBoundaryAsync("core", "core")), StringComparison.Ordinal);

        File.Delete(Path.Combine(_root, "tests", "Pal.Core.UnitTests", "Pal.Core.UnitTests.csproj"));
        Assert.Contains("[boundary:project-missing]", CombinedOutput(await RunBoundaryAsync()), StringComparison.Ordinal);

        ResetFixture();
        File.Delete(Path.Combine(_root, "tests", "Pal.Core.UnitTests", "人工 Tests.cs"));
        Assert.Contains("[boundary:source-selection]", CombinedOutput(await RunBoundaryAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include=\"../../tools/Pal.Extract/Pal.Extract.csproj\" /><Compile Include=\"../Pal.Extract.Tests/**/*.cs\" /></ItemGroup></Project>");
        Assert.Contains("[boundary:source-selection]", CombinedOutput(await RunBoundaryAsync()), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include=\"../../tools/Pal.Extract/Pal.Extract.csproj\" /><Compile Include=\"../Pal.Extract.IntegrationTests/CliProcess.cs\" Link=\"Helper.cs\" /></ItemGroup></Project>");
        Put("tests/Pal.Extract.IntegrationTests/CliProcess.cs", "// empty");
        Assert.Contains("[boundary:source-selection]", CombinedOutput(await RunBoundaryAsync()), StringComparison.Ordinal);

        ResetFixture();
        File.Delete(Path.Combine(_root, "tests", "Pal.Extract.Tests", "Fixtures", "Yj2TestData.cs"));
        Assert.Contains("[boundary:source-selection]", CombinedOutput(await RunBoundaryAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnalyzersAndBannedSymbolsAndInternalsVisibleTo_AllowlistEnforced()
    {
        Put(".editorconfig", "root = true");
        Put("ARCHITECTURE.md", "# Architecture");
        Directory.CreateDirectory(Path.Combine(_root, ".agents"));
        Directory.CreateDirectory(Path.Combine(_root, ".claude"));
        Put("src/Pal.Core/Pal.Core.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Microsoft.CodeAnalysis.BannedApiAnalyzers\" Version=\"3.3.4\" /><AdditionalFiles Include=\"../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt\" Link=\"BannedSymbols.PureDotNet.txt\" /><ProjectReference Include=\"../../tools/Pal.Analyzers/Pal.Analyzers.csproj\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" /><AssemblyAttribute Include=\"System.Runtime.CompilerServices.InternalsVisibleToAttribute\"><_Parameter1>Pal.Extract</_Parameter1></AssemblyAttribute></ItemGroup></Project>");
        Assert.Equal(0, (await RunBoundaryAsync("core")).ExitCode);

        Put("src/Pal.Core/Pal.Core.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><AdditionalFiles Include=\"../../tools/Pal.Analyzers/Other.txt\" /></ItemGroup></Project>");
        Assert.Contains("[boundary:project-shape]", CombinedOutput(await RunBoundaryAsync("core")), StringComparison.Ordinal);

        ResetFixture();
        Put("src/Pal.Core/Pal.Core.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"../../tools/Pal.Extract/Pal.Extract.csproj\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" /></ItemGroup></Project>");
        Assert.Contains("[boundary:project-shape]", CombinedOutput(await RunBoundaryAsync("core")), StringComparison.Ordinal);

        ResetFixture();
        Put("src/Pal.Core/Pal.Core.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><AssemblyAttribute Include=\"System.Runtime.CompilerServices.InternalsVisibleToAttribute\"><_Parameter1>Pal.Game</_Parameter1></AssemblyAttribute></ItemGroup></Project>");
        Assert.Contains("[boundary:project-shape]", CombinedOutput(await RunBoundaryAsync("core")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoggingPackages_TwoTierAllowlistEnforced()
    {
        // Tier 1: Pure libraries and unit tests allow Microsoft.Extensions.Logging.Abstractions.
        Put("src/Pal.Core/Pal.Core.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Microsoft.Extensions.Logging.Abstractions\" Version=\"10.0.16\" /></ItemGroup></Project>");
        Put("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include=\"../../src/Pal.Core/Pal.Core.csproj\" /><PackageReference Include=\"Microsoft.Extensions.Logging.Abstractions\" Version=\"10.0.16\" /></ItemGroup></Project>");
        Assert.Equal(0, (await RunBoundaryAsync("core")).ExitCode);

        // Tier 1 rejects Serilog host packages in pure libraries and pure unit tests.
        Put("src/Pal.Core/Pal.Core.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Serilog\" Version=\"4.4.2\" /></ItemGroup></Project>");
        var coreSerilog = await RunBoundaryAsync("core");
        Assert.Equal(1, coreSerilog.ExitCode);
        Assert.Contains("[boundary:project-shape]", CombinedOutput(coreSerilog), StringComparison.Ordinal);

        ResetFixture();
        Put("tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include=\"../../tools/Pal.Extract/Pal.Extract.csproj\" /><PackageReference Include=\"Serilog.Sinks.Console\" Version=\"6.0.0\" /></ItemGroup></Project>");
        var testSerilog = await RunBoundaryAsync("cli-unit");
        Assert.Equal(1, testSerilog.ExitCode);
        Assert.Contains("[boundary:project-shape]", CombinedOutput(testSerilog), StringComparison.Ordinal);

        // Tier 2: tools/Pal.Extract CLI Exe host additionally allows Serilog host packages.
        ResetFixture();
        Put("tools/Pal.Extract/Pal.Extract.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Microsoft.Extensions.Logging.Abstractions\" Version=\"10.0.16\" /><PackageReference Include=\"Serilog\" Version=\"4.4.2\" /><PackageReference Include=\"Serilog.Extensions.Logging\" Version=\"10.0.0\" /><PackageReference Include=\"Serilog.Sinks.Console\" Version=\"6.0.0\" /><PackageReference Include=\"Serilog.Sinks.File\" Version=\"7.0.0\" /><PackageReference Include=\"Serilog.Settings.Configuration\" Version=\"9.0.0\" /><PackageReference Include=\"Microsoft.Extensions.Configuration.Json\" Version=\"10.0.16\" /></ItemGroup></Project>");
        Assert.Equal(0, (await RunBoundaryAsync("cli-unit")).ExitCode);

        // Tier 2 still rejects unapproved logging/DI packages.
        Put("tools/Pal.Extract/Pal.Extract.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Serilog.Sinks.GodotConsole\" Version=\"1.0.0\" /></ItemGroup></Project>");
        var badExtractPkg = await RunBoundaryAsync("cli-unit");
        Assert.Equal(1, badExtractPkg.ExitCode);
        Assert.Contains("[boundary:project-shape]", CombinedOutput(badExtractPkg), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SharedFixtures_AllowFakeLoggerFactoryLink()
    {
        Put("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include=\"../../src/Pal.Core/Pal.Core.csproj\" /><Compile Include=\"../Fixtures/FakeLoggerFactory.cs\" Link=\"FakeLoggerFactory.cs\" /></ItemGroup></Project>");
        Put("tests/Fixtures/FakeLoggerFactory.cs", "class FakeLoggerFactory { }");
        Assert.Equal(0, (await RunBoundaryAsync("core")).ExitCode);

        Put("tests/Fixtures/FakeLoggerFactory.cs", "class FakeLoggerFactory { string Leak = File.ReadAllText(\"x\"); }");
        var badRes = await RunBoundaryAsync("core");
        Assert.Equal(1, badRes.ExitCode);
        Assert.Contains("[boundary:source-forbidden]", CombinedOutput(badRes), StringComparison.Ordinal);
    }

    private const string BuildProject = "tools/Pal.Build/Pal.Build.csproj";
    private const string ExtractProject = "tools/Pal.Extract/Pal.Extract.csproj";
    private const string GameProject = "src/Pal.Game/Pal.Game.csproj";
    private const string GameTestsProject = "tests/Pal.Game.Tests/Pal.Game.Tests.csproj";
    private const string PrepareProject = "tests/Pal.Prepare.Tests/Pal.Prepare.Tests.csproj";
    private const string GameSdk = "Godot.NET.Sdk/4.7.2";
    private const string DotNetSdk = "Microsoft.NET.Sdk";
    private static string ProjectSdk(string path) => path is GameProject or GameTestsProject ? GameSdk : DotNetSdk;
    private const string ExtractReference = "<ProjectReference Include='../Pal.Extract/Pal.Extract.csproj' />";
    private const string CompressionPackage = "<PackageReference Include='ZstdSharp.Port' Version='0.9.1' />";

    private void PutOfflineProjects(string buildItems = ExtractReference, string extractItems = CompressionPackage)
    {
        Put(ExtractProject, $"<Project Sdk='Microsoft.NET.Sdk'><ItemGroup>{extractItems}</ItemGroup></Project>");
        Put(BuildProject, $"<Project Sdk='Microsoft.NET.Sdk'><ItemGroup>{buildItems}</ItemGroup></Project>");
    }

    [Theory]
    [InlineData(BuildProject, CompressionPackage)]
    [InlineData(BuildProject, "<packagereference Include='zStDsHaRp.PoRt' Version='0.9.1' />")]
    [InlineData(BuildProject, "<PackageReference Include='$(Codec)' />")]
    [InlineData("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", CompressionPackage)]
    [InlineData("tools/Pal.Analyzers/Pal.Analyzers.csproj", CompressionPackage)]
    [InlineData("tests/Pal.Prepare.Tests/Pal.Prepare.Tests.csproj", "<PackageReference Include='ZSTDSHARP.PORT' />")]
    public void OfflineOwnership_OnlyExtractMayDeclareCompression(string project, string item)
    {
        PutOfflineProjects();
        UnitBoundaryChecker.Verify(_root);
        string reference = project == BuildProject ? ExtractReference : "";
        Put(project, $"<Project Sdk='Microsoft.NET.Sdk'><ItemGroup>{reference}{item}</ItemGroup></Project>");
        var error = Assert.Throws<UnitBoundaryException>(() => UnitBoundaryChecker.Verify(_root));
        Assert.Equal("offline-package", error.Code);
        Assert.DoesNotContain(_root, error.Message);
    }

    [Theory]
    [InlineData("", CompressionPackage)]
    [InlineData(ExtractReference + ExtractReference, CompressionPackage)]
    [InlineData("<ProjectReference Include='../Pal.Extract/Pal.Extract.csproj' ReferenceOutputAssembly='false' />", CompressionPackage)]
    [InlineData(ExtractReference, CompressionPackage + CompressionPackage)]
    [InlineData(ExtractReference, "")]
    public void OfflineOwnership_BuildRequiresSingleTransitiveDependency(string references, string packages)
    {
        PutOfflineProjects(references, packages);
        var error = Assert.Throws<UnitBoundaryException>(() => UnitBoundaryChecker.Verify(_root));
        Assert.Equal("offline-package", error.Code);
    }

    [Theory]
    [InlineData(GameProject, "AdditionalProperties='DirectoryBuildTargetsPath=PrivateMarker' />")]
    [InlineData(GameProject, "SetConfiguration='Configuration=Debug;CustomAfterMicrosoftCommonTargets=PrivateMarker' />")]
    [InlineData(GameTestsProject, "><AdditionalProperties>DirectoryBuildPropsPath=PrivateMarker</AdditionalProperties></ProjectReference>")]
    [InlineData(PrepareProject, "SetTargetFramework='DirectoryPackagesPropsPath=PrivateMarker' />")]
    [InlineData(PrepareProject, "Properties='CustomBeforeMicrosoftCommonTargets=PrivateMarker' />")]
    [InlineData("tools/Extra/Extra.csproj", "SetConfiguration='Configuration=Release%3BDirectoryBuildTargetsPath=PrivateMarker' />")]
    public void OfflineOwnership_RejectsForwardedProperties(string project, string metadata)
    {
        PutOfflineProjects();
        Put(project, $"<Project Sdk='{ProjectSdk(project)}'><ItemGroup>" +
            $"<ProjectReference Include='../../src/Pal.Core/Pal.Core.csproj' {metadata}</ItemGroup></Project>");
        AssertBoundaryFailure(project == GameProject ? "game-package" : "offline-package");
    }

    [Theory]
    [InlineData("AdditionalProperties='DirectoryBuildPropsPath=PrivateMarker' />")]
    [InlineData("Condition='true' />")]
    [InlineData("SetConfiguration='Configuration=Release' />")]
    [InlineData("><AdditionalProperties>DirectoryBuildTargetsPath=PrivateMarker</AdditionalProperties></ProjectReference>")]
    public void OfflineOwnership_BuildReferenceRemainsUnconditional(string metadata)
    {
        PutOfflineProjects($"<ProjectReference Include='../Pal.Extract/Pal.Extract.csproj' {metadata}");
        AssertBoundaryFailure("offline-package");
    }

    [Fact]
    public void OfflineOwnership_AllowsPrepareAndExportReferences()
    {
        PutOfflineProjects("<ProjectReference Include='../Pal.Extract/Pal.Extract.csproj' Private='true' ReferenceOutputAssembly='true' />");
        Put(GameProject, """
            <Project Sdk="Godot.NET.Sdk/4.7.2"><ItemGroup>
              <ProjectReference Include="../Pal.Core/Pal.Core.csproj" SetConfiguration="Configuration=Debug" Condition="'$(Configuration)' == 'ExportDebug'" />
              <ProjectReference Include="../Pal.Core/Pal.Core.csproj" SetConfiguration="Configuration=Release" Condition="'$(Configuration)' == 'ExportRelease'" />
              <ProjectReference Include="../Pal.Core/Pal.Core.csproj" Condition="'$(Configuration)' != 'ExportDebug' and '$(Configuration)' != 'ExportRelease'" />
            </ItemGroup></Project>
            """);
        Put(GameTestsProject, """
            <Project Sdk="Godot.NET.Sdk/4.7.2"><ItemGroup>
              <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
            </ItemGroup></Project>
            """);
        Put(PrepareProject, """
            <Project Sdk="Microsoft.NET.Sdk"><ItemGroup>
              <ProjectReference Include="../../src/Pal.Game/Pal.Game.csproj" ReferenceOutputAssembly="false" Private="false" />
              <ProjectReference Include="../Pal.Game.Tests/Pal.Game.Tests.csproj" ReferenceOutputAssembly="false" Private="false" />
              <ProjectReference Include="../../tools/Pal.Build/Pal.Build.csproj" ReferenceOutputAssembly="false" Private="false" Condition="'$(PalSkipBuildPalBuild)' != 'true'" />
              <ProjectReference Include="../../tools/Pal.Extract/Pal.Extract.csproj" />
            </ItemGroup></Project>
            """);
        UnitBoundaryChecker.Verify(_root);
    }

    [Theory]
    [InlineData(BuildProject, DotNetSdk + ";PrivateMarker")]
    [InlineData(BuildProject, DotNetSdk, "<Sdk Name='PrivateMarker' />")]
    [InlineData(GameProject, DotNetSdk)]
    [InlineData(GameProject, GameSdk + ";PrivateMarker")]
    [InlineData(GameProject, GameSdk, "<Sdk Name='PrivateMarker' />")]
    [InlineData(GameTestsProject, "Godot.NET.Sdk/4.7.1")]
    [InlineData(PrepareProject, DotNetSdk, "<sDk Name='PrivateMarker' />")]
    [InlineData("tools/Extra/Extra.csproj", GameSdk)]
    public void OfflineOwnership_RejectsUnapprovedSdk(string project, string sdk, string extra = "")
    {
        PutOfflineProjects();
        var reference = project == BuildProject ? ExtractReference : "";
        Put(project, $"<Project Sdk='{sdk}'>{extra}<ItemGroup>{reference}</ItemGroup></Project>");
        AssertBoundaryFailure("project-shape");
    }

    private static string SolutionEntry(string project) =>
        $"Project(\"{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}\") = \"Listed\", \"{project}\", \"{{11111111-1111-1111-1111-111111111111}}\"\nEndProject\n";

    [Theory]
    [InlineData("tools/deep/sub/Extra.csproj", "<ItemGroup>" + CompressionPackage + "</ItemGroup>")]
    [InlineData("tests/Other/Extra.csproj", "<ItemGroup>" + CompressionPackage + "</ItemGroup>")]
    [InlineData("src/deep/sub/Extra.CSPROJ", "<Import Project='PrivateMarker.targets' />")]
    public void OfflineOwnership_InspectsListedProjects(string project, string item)
    {
        PutOfflineProjects();
        Put("GodotPal.sln", SolutionEntry(project.Replace('/', '\\')));
        Put(project, $"<Project Sdk='{DotNetSdk}'>{item}</Project>");
        AssertBoundaryFailure("offline-package");
    }

    [Theory]
    [InlineData("tools/deep/Directory.Build.targets")]
    [InlineData("tools/deep/sub/Directory.Packages.props")]
    public void OfflineOwnership_ListedProjectChecksAncestorImportsWithoutScanningOtherTrees(string import)
    {
        const string project = "tools/deep/sub/Extra.csproj";
        Put("GodotPal.sln", SolutionEntry(project));
        Put(project, $"<Project Sdk='{DotNetSdk}' />");
        Put("tests/temporary/repo/Unlisted.csproj", "not project XML");
        UnitBoundaryChecker.Verify(_root);
        Put(import, "<Project />");
        AssertBoundaryFailure("project-shape");
    }

    [Theory]
    [InlineData("/PrivateMarker/Outside.csproj")]
    [InlineData(@"C:\PrivateMarker\Outside.csproj")]
    [InlineData(@"\\PrivateMarker\Outside.csproj")]
    [InlineData("tools/PrivateMarker/../../src/Pal.Core/Pal.Core.csproj")]
    [InlineData(@"tools\..\PrivateMarker.csproj")]
    [InlineData("tests/PrivateMarker/Missing.csproj")]
    [InlineData("tools/deep/PrivateMarker.csproj:Other.csproj")]
    public void OfflineOwnership_RejectsUnsafeOrMissingSolutionProjects(string project)
    {
        Put("GodotPal.sln", SolutionEntry(project));
        AssertBoundaryFailure("project-read");
    }

    [Fact]
    public async Task OfflineOwnership_RejectsLinkedSolutionProjectAncestorBeforeReading()
    {
        using var fixture = new FixtureDirectory();
        var root = fixture.CreateDirectory("repo");
        var target = fixture.CreateDirectory("target");
        fixture.WriteText("target/Listed.csproj", "<Project Sdk='Microsoft.NET.Sdk' />");
        fixture.WriteText("repo/GodotPal.sln", SolutionEntry("tests/Other/PrivateMarker/Listed.csproj"));
        await fixture.CreateDirectoryLinkAsync(Path.Combine(root, "tests", "Other", "PrivateMarker"), target);
        AssertBoundaryFailure("project-read", root);
    }

    private void AssertBoundaryFailure(string code, string? root = null)
    {
        var error = Assert.Throws<UnitBoundaryException>(() => UnitBoundaryChecker.Verify(root ?? _root));
        Assert.Equal(code, error.Code);
        Assert.DoesNotContain(root ?? _root, error.ToString());
        Assert.DoesNotContain("PrivateMarker", error.ToString());
        Assert.Null(error.InnerException);
    }

    [Theory]
    [InlineData("DirectoryBuildTargetsPath")]
    [InlineData("dIrEcToRyBuIlDtArGeTsPaTh")]
    [InlineData("DirectoryBuildPropsPath")]
    [InlineData("DirectoryPackagesPropsPath")]
    [InlineData("CustomAfterMicrosoftCommonTargets")]
    [InlineData("CustomBeforeMicrosoftCommonTargets")]
    [InlineData("MSBuildProjectExtensionsPath")]
    public void OfflineOwnership_GamePropertyContract_RejectsImportRedirection(string property)
    {
        PutOfflineProjects();
        const string approved = "<TargetFramework>net10.0</TargetFramework><EnableDynamicLoading>true</EnableDynamicLoading><Nullable>enable</Nullable>";
        void Game(string extra) => Put(GameProject, $"<Project Sdk='Godot.NET.Sdk/4.7.2'><PropertyGroup>{approved}{extra}</PropertyGroup></Project>");
        Put("src/Pal.Game/PrivateMarker.targets", $"<Project><ItemGroup>{CompressionPackage}</ItemGroup></Project>");
        Game("");
        UnitBoundaryChecker.Verify(_root);
        Game($"<{property}>$(MSBuildProjectDirectory)/PrivateMarker.targets</{property}>");
        var error = Assert.Throws<UnitBoundaryException>(() => UnitBoundaryChecker.Verify(_root));
        Assert.Equal("game-package", error.Code);
        Assert.DoesNotContain("PrivateMarker", error.ToString());
        Assert.DoesNotContain(_root, error.ToString());
    }

    [Theory]
    [InlineData(BuildProject, "<AssemblyName>Pal.Build</AssemblyName><RootNamespace>Pal.Build</RootNamespace>")]
    [InlineData("tests/Pal.Prepare.Tests/Pal.Prepare.Tests.csproj", "<IsTestProject>true</IsTestProject>")]
    [InlineData("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", "<IsTestProject>true</IsTestProject>")]
    [InlineData("tools/Pal.Analyzers/Pal.Analyzers.csproj", "<IsRoslynComponent>true</IsRoslynComponent><NoWarn>$(NoWarn);RS2008</NoWarn>")]
    [InlineData("tests/Pal.Game.Tests/Pal.Game.Tests.csproj", "<EnableDynamicLoading>true</EnableDynamicLoading>")]
    public void OfflineOwnership_EveryProjectRejectsConditionalImportRedirection(string project, string approved)
    {
        PutOfflineProjects();
        var reference = project == BuildProject ? ExtractReference : "";
        void Write(string extra) => Put(project, $"<Project Sdk='{ProjectSdk(project)}'><PropertyGroup>{approved}</PropertyGroup>" +
            $"<ItemGroup>{reference}</ItemGroup>{extra}</Project>");
        Write("");
        UnitBoundaryChecker.Verify(_root);
        foreach (var property in new[] { "DirectoryBuildTargetsPath", "dIrEcToRyBuIlDtArGeTsPaTh", "DirectoryBuildPropsPath",
                     "DirectoryPackagesPropsPath", "CustomAfterMicrosoftCommonTargets", "CustomBeforeMicrosoftCommonTargets", "MSBuildProjectExtensionsPath" })
        {
            Write($"<Choose><When Condition='false'><PropertyGroup Condition='false'><{property}>PrivateMarker.targets</{property}></PropertyGroup></When></Choose>");
            var error = Assert.Throws<UnitBoundaryException>(() => UnitBoundaryChecker.Verify(_root));
            Assert.Equal("offline-package", error.Code);
            Assert.DoesNotContain("PrivateMarker", error.ToString());
            Assert.DoesNotContain(_root, error.ToString());
        }
    }

    [Theory]
    [InlineData("<pRoPeRtYgRoUp><CustomAfterMicrosoftCommonTargets>PrivateMarker</CustomAfterMicrosoftCommonTargets></pRoPeRtYgRoUp>")]
    [InlineData("<PropertyGroup><Nullable><DirectoryBuildTargetsPath>PrivateMarker</DirectoryBuildTargetsPath></Nullable></PropertyGroup>")]
    [InlineData("<Target Name='T'><Task><Output PropertyName='MSBuildProjectExtensionsPath' TaskParameter='PrivateMarker'/></Task></Target>")]
    public void OfflineOwnership_RejectsIndirectBuildPropertyWrites(string extra)
    {
        PutOfflineProjects();
        Put(BuildProject, $"<Project Sdk='Microsoft.NET.Sdk'><ItemGroup>{ExtractReference}</ItemGroup>{extra}</Project>");
        var error = Assert.Throws<UnitBoundaryException>(() => UnitBoundaryChecker.Verify(_root));
        Assert.Equal("offline-package", error.Code);
        Assert.DoesNotContain("PrivateMarker", error.ToString());
        Assert.DoesNotContain(_root, error.ToString());
    }

    [Theory]
    [InlineData("src/Pal.Game/Directory.Build.props")]
    [InlineData("src/Pal.Game/Directory.Build.targets")]
    [InlineData("src/Pal.Game/Directory.Packages.props")]
    [InlineData("src/Directory.Build.props")]
    [InlineData("tools/Pal.Build/Directory.Build.targets")]
    public void OfflineOwnership_RejectsImplicitImportsUpToRepositoryRoot(string file)
    {
        PutOfflineProjects();
        Put(GameProject, "<Project Sdk='Godot.NET.Sdk/4.7.2' />");
        Put(file, $"<Project><ItemGroup>{CompressionPackage}</ItemGroup></Project>");
        var error = Assert.Throws<UnitBoundaryException>(() => UnitBoundaryChecker.Verify(_root, ["cli-unit"]));
        Assert.Equal("project-shape", error.Code);
        Assert.Contains(Path.GetFileName(file), error.Message);
        Assert.DoesNotContain(_root, error.Message);
    }

    [Theory]
    [InlineData(GameProject)]
    [InlineData(ExtractProject)]
    [InlineData(BuildProject)]
    public void OfflineDiagnostics_RedactXmlErrors(string project)
    {
        Put(project, "<Project><PrivateMarker></Project>");
        var error = Assert.Throws<UnitBoundaryException>(() => UnitBoundaryChecker.Verify(_root));
        Assert.Equal("project-read", error.Code);
        Assert.Contains(project, error.Message);
        Assert.DoesNotContain(_root, error.Message);
        Assert.DoesNotContain("PrivateMarker", error.Message);
        Assert.Null(error.InnerException);
    }

    [Theory]
    [InlineData(GameProject, "ProjectReference", "game-package")]
    [InlineData(GameProject, "PackageReference", "game-package")]
    [InlineData(ExtractProject, "PackageReference", "project-shape")]
    [InlineData(ExtractProject, "ProjectReference", "project-reference")]
    public void OfflineDiagnostics_UntrustedIncludesAreBoundedAndNeverEchoed(string project, string kind, string code)
    {
        var include = "C:/PrivateMarker/" + new string('x', 4096) + "|bad";
        Put(project, $"<Project Sdk='{ProjectSdk(project)}'><ItemGroup><{kind} Include='{include}' /></ItemGroup></Project>");
        var error = Assert.Throws<UnitBoundaryException>(() => UnitBoundaryChecker.Verify(_root));
        Assert.Equal(code, error.Code);
        Assert.DoesNotContain(_root, error.Message);
        Assert.DoesNotContain("PrivateMarker", error.Message);
        Assert.True(error.Message.Length < 256);
    }

    [Fact]
    public void OfflineReader_UsesExtractAssemblyThroughBuild()
    {
        Assert.Equal("Pal.Extract", typeof(Pal.Extract.GodotBinaryResourceReader).Assembly.GetName().Name);
        Assert.Throws<InvalidDataException>(() => Pal.Extract.GodotBinaryResourceReader.Read("invalid"u8));
    }

    [Theory]
    [InlineData("<PackageReference Include='$(OfflinePackage)' />")]
    [InlineData("<PackageReference Include='@(Tools)' />")]
    [InlineData("<PackageReference Include='Offline.Wrapper' />")]
    [InlineData("<Reference Include='ZstdSharp' />")]
    [InlineData("<ProjectReference Include='../../tools/Pal.Build/Pal.Build.csproj' />")]
    [InlineData("<ProjectReference Include='../../tools/Pal.Extract/Pal.Extract.csproj' />")]
    [InlineData("<ProjectReference Include='$(MSBuildProjectDirectory)/../../tools/Pal.Extract/Pal.Extract.csproj' />")]
    [InlineData("<ProjectReference Include='../../tools/*/*.csproj' />")]
    [InlineData("<ProjectReference Include='../Wrapper/Wrapper.csproj' />")]
    [InlineData("<ProjectReference Include='../../tools/Pal.Build/Pal.Build.csproj' OutputItemType='Analyzer' />")]
    public async Task OfflineDependencies_RejectUntrustedGameReferences(string item)
    {
        Put("src/Wrapper/Wrapper.csproj", "<Project Sdk='Microsoft.NET.Sdk'><ItemGroup><ProjectReference Include='../../tools/Pal.Extract/Pal.Extract.csproj' /></ItemGroup></Project>");
        Put("src/Pal.Game/Pal.Game.csproj", $"<Project Sdk='Godot.NET.Sdk/4.7.2'><ItemGroup>{item}</ItemGroup></Project>");
        var result = await RunBoundaryAsync();
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("[boundary:game-package]", CombinedOutput(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OfflineDependencies_AllowConfiguredCoreAndAnalyzer()
    {
        Put("src/Pal.Game/Pal.Game.csproj", """
            <Project Sdk="Godot.NET.Sdk/4.7.2"><ItemGroup>
              <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              <ProjectReference Include="../Pal.Core/Pal.Core.csproj" SetConfiguration="Configuration=Release" Condition="'$(Configuration)' == 'ExportRelease'" />
              <ProjectReference Include="../Pal.Core/Pal.Core.csproj" Condition="'$(Configuration)' != 'ExportRelease'" />
              <PackageReference Include="Serilog" Version="4.4.2" />
            </ItemGroup></Project>
            """);
        Assert.Equal(0, (await RunBoundaryAsync()).ExitCode);
    }

    [Fact]
    public async Task OfflineCompressionPackages_AllowedInExtractHost_RejectedInCoreUnitTestsAndGame()
    {
        // Only the Extract host owns the package (#711).
        Put("tools/Pal.Extract/Pal.Extract.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"ZstdSharp.Port\" Version=\"0.9.1\" /></ItemGroup></Project>");
        Assert.Equal(0, (await RunBoundaryAsync("cli-unit")).ExitCode);

        // Rejected in src/Pal.Core/Pal.Core.csproj.
        ResetFixture();
        Put("src/Pal.Core/Pal.Core.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"ZstdSharp.Port\" Version=\"0.9.1\" /></ItemGroup></Project>");
        var coreRes = await RunBoundaryAsync("core");
        Assert.Equal(1, coreRes.ExitCode);
        Assert.Contains("[boundary:project-shape]", CombinedOutput(coreRes), StringComparison.Ordinal);

        // Rejected in tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj.
        ResetFixture();
        Put("tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include=\"../../tools/Pal.Extract/Pal.Extract.csproj\" /><PackageReference Include=\"ZstdSharp.Port\" Version=\"0.9.1\" /></ItemGroup></Project>");
        var testRes = await RunBoundaryAsync("cli-unit");
        Assert.Equal(1, testRes.ExitCode);
        Assert.Contains("[boundary:project-shape]", CombinedOutput(testRes), StringComparison.Ordinal);

        // Rejected in src/Pal.Game/Pal.Game.csproj (exported client must never pull offline Zstd).
        ResetFixture();
        Put("src/Pal.Game/Pal.Game.csproj",
            "<Project Sdk=\"Godot.NET.Sdk/4.7.2\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"ZstdSharp.Port\" Version=\"0.9.1\" /></ItemGroup></Project>");
        var gameRes = await RunBoundaryAsync();
        Assert.Equal(1, gameRes.ExitCode);
        Assert.Contains("[boundary:game-package]", CombinedOutput(gameRes), StringComparison.Ordinal);
    }
}
